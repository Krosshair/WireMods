using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{
    // Trees, rocks and bushes are drawn into the cached maps like buildings. One that's chopped down,
    // broken or picked left its shadow there; now the lights reaching it are redrawn, the way edited
    // ground does it (TerrainChanged). Felled logs roll and get pushed, so they're in the moving maps.
    internal sealed partial class ShadowCache
    {
        // A networked object is really gone (not unloaded with its zone, which doesn't come through
        // here). Its renderers' own models are read: a felled tree is switched off by now, and a
        // switched-off renderer's bounds sit at the world's origin.
        internal static void SceneryGone(ZNetView nv)
        {
            ShadowCache c = Instance;
            if (c == null || !c._active || nv == null || !nv.m_persistent || nv.GetZDO() == null) return;
            GameObject go = nv.gameObject;
            if (go.GetComponent<Piece>() != null || go.GetComponent<TreeLog>() != null ||
                go.GetComponent<ItemDrop>() != null || go.GetComponent<Character>() != null) return;
            Bounds all = default;
            bool any = false;
            go.GetComponentsInChildren(true, ChangedPieceRenderers);
            foreach (Renderer r in ChangedPieceRenderers)
            {
                if (!r.enabled || r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off ||
                    (StaticLayerMask & (1 << r.gameObject.layer)) == 0) continue;
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                Vector3 s = r.transform.lossyScale;
                float scale = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
                Bounds m = mf.sharedMesh.bounds;
                var b = new Bounds(r.transform.TransformPoint(m.center), Vector3.one * (2f * scale * m.extents.magnitude));
                if (any) all.Encapsulate(b);
                else { all = b; any = true; }
            }
            ChangedPieceRenderers.Clear();
            if (any) TerrainChanged(all.center, all.extents.x);
        }

        // Part of a deposit mined away.
        internal static void ScenerySplit(Collider part)
        {
            if (part == null || !part.gameObject.activeInHierarchy) return;
            Bounds b = part.bounds;
            TerrainChanged(b.center, b.extents.magnitude);
        }

        // ---- Scenery without a collider ----
        // A light's casters are found through colliders in its reach (FindCasters). Some scenery has
        // none at all (a plain bush, small shrubs, vines): kept here as it spawns, checked once per
        // kind of object, and taken in by the lights it's near.

        private static readonly Dictionary<int, bool> s_colliderless = new Dictionary<int, bool>();
        private static readonly List<Transform> Colliderless = new List<Transform>(256);

        internal static void Spawned(ZNetView nv)
        {
            ZDO zdo = nv != null ? nv.GetZDO() : null;
            if (zdo == null || !nv.m_persistent) return; // kept in the world: not a passing effect
            int prefab = zdo.GetPrefab();
            if (!s_colliderless.TryGetValue(prefab, out bool none))
            {
                GameObject go = nv.gameObject;
                none = go.GetComponentInChildren<Collider>(true) == null && go.GetComponentInChildren<MeshRenderer>(true) != null &&
                       go.GetComponent<Character>() == null && go.GetComponent<ItemDrop>() == null;
                s_colliderless[prefab] = none;
            }
            if (none) Colliderless.Add(nv.transform);
        }

        private static void AddColliderless(Vector3 center, float range)
        {
            float reach = range + 4f; // a bush's middle can be a few metres from its leaves (picked; each part is checked again as drawn)
            for (int i = Colliderless.Count - 1; i >= 0; i--)
            {
                Transform tr = Colliderless[i];
                if (tr == null) { Colliderless[i] = Colliderless[Colliderless.Count - 1]; Colliderless.RemoveAt(Colliderless.Count - 1); continue; }
                if ((tr.position - center).sqrMagnitude <= reach * reach) Roots.Add(tr);
            }
        }

        // ---- Logs ----

        private sealed class Log
        {
            internal TreeLog Of;
            internal Renderer[] Renderers;
            internal ZNetView View;
            internal Rigidbody Body;
            internal bool InBatch;
            internal Vector3 Position;
            internal Quaternion Rotation;
        }
        private static readonly List<Log> Logs = new List<Log>(16);
        private static readonly HashSet<Renderer> LogHidden = new HashSet<Renderer>();

        internal static void LogMade(TreeLog log)
        {
            if (ZNetView.m_forceDisableInit) return;
            var made = new Log
            {
                Of = log, Renderers = log.GetComponentsInChildren<Renderer>(true),
                View = log.GetComponent<ZNetView>(), Body = log.GetComponent<Rigidbody>()
            };
            foreach (Renderer r in made.Renderers) LogHidden.Add(r);
            Logs.Add(made);
            if (!SettledLog(made.Of, made.View, made.Body))
                foreach (Renderer r in made.Renderers)
                    if (r is MeshRenderer mr) Instancing.RigidRegisterRenderer(mr);
            // a light near it finds its casters anew before its next face, so the log stays out of it
            ShadowCache c = Instance;
            if (c == null || !c._active) return;
            foreach (Tracked t in c._slots)
            {
                if (t == null || t.Light == null) continue;
                float reach = Range(t) + 4f;
                foreach (Renderer r in made.Renderers)
                    if (r.bounds.SqrDistance(t.Center) < reach * reach) { t.DoorPrepared = false; break; }
            }
        }

        // Lying still they're drawn once: the pose is the hash, as for a dropped item.
        internal static bool SettledLog(TreeLog log, ZNetView view, Rigidbody body) =>
            log != null && log.isActiveAndEnabled && body != null && body.IsSleeping() &&
            view != null && view.IsValid() && view.IsOwner() && log.transform.parent == null;

        internal static void RegisterRigidLogs()
        {
            foreach (Log log in Logs)
                if (log.Of != null && !SettledLog(log.Of, log.View, log.Body))
                    foreach (Renderer r in log.Renderers)
                        if (r is MeshRenderer mr) Instancing.RigidRegisterRenderer(mr);
        }

        internal static void ResetLogBatches()
        {
            foreach (Log log in Logs) log.InBatch = false;
        }

        // Unity physics can wake a log through a collision without a Valheim event.
        internal static void SyncLogBatches()
        {
            for (int i = Logs.Count - 1; i >= 0; i--)
            {
                Log log = Logs[i];
                if (log.Of == null) { RemoveLog(i, log); continue; }
                bool settled = SettledLog(log.Of, log.View, log.Body);
                if (!settled && !log.InBatch) continue;
                if (settled)
                {
                    Transform tr = log.Of.transform;
                    Vector3 pos = tr.position;
                    Quaternion rot = tr.rotation;
                    if (log.InBatch && log.Position.Equals(pos) && log.Rotation.Equals(rot)) continue;
                    log.Position = pos;
                    log.Rotation = rot;
                }
                log.InBatch = settled;
                Instancing.Changed(log.View);
            }
        }

        private static void RemoveLog(int index, Log log)
        {
            foreach (Renderer renderer in log.Renderers)
            {
                Instancing.RigidRemoveRenderer(renderer);
                LogHidden.Remove(renderer);
            }
            Logs[index] = Logs[Logs.Count - 1];
            Logs.RemoveAt(Logs.Count - 1);
        }

        private void AddLogGroups(Vector3 cam, float far2)
        {
            for (int i = Logs.Count - 1; i >= 0; i--)
            {
                Log l = Logs[i];
                if (l.Of == null) { RemoveLog(i, l); continue; }
                Transform tr = l.Of.transform;
                Vector3 pos = tr.position;
                if ((pos - cam).sqrMagnitude > far2) continue;
                Bounds b = default;
                bool any = false;
                foreach (Renderer r in l.Renderers)
                {
                    if (r == null || !CastsHere(r)) continue;
                    if (any) b.Encapsulate(r.bounds);
                    else { b = r.bounds; any = true; }
                }
                if (any)
                    AddGroup(b.center, b.extents.magnitude, Quantize(pos, 200f) * 7 + Quantize(tr.eulerAngles, 2f),
                        false, l.Renderers, true, KindDrop);
            }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.Destroy))]
    internal static class SceneryDestroyed
    {
        private static void Prefix(GameObject go)
        {
            if (go == null) return;
            ZNetView nv = go.GetComponent<ZNetView>();
            ShadowCache.RecordPieceRemoval(go.GetComponent<Piece>());
            // Retire the batch when the network object is removed, not at
            // Unity's deferred OnDestroy. This includes harvested wild plants.
            Instancing.StillGone(nv);
            if (nv != null) Instancing.Gone(nv.GetComponent<Piece>());
            ShadowCache.SceneryGone(nv);
        }
    }

    // the same, destroyed by another player's game
    [HarmonyPatch(typeof(ZNetScene), "OnZDODestroyed")]
    internal static class SceneryDestroyedElsewhere
    {
        private static void Prefix(ZNetScene __instance, ZDO zdo)
        {
            ZNetView nv = __instance.FindInstance(zdo);
            if (nv != null) ShadowCache.RecordPieceRemoval(nv.GetComponent<Piece>());
            Instancing.StillGone(nv);
            if (nv != null) Instancing.Gone(nv.GetComponent<Piece>());
            ShadowCache.SceneryGone(nv);
        }
    }

    [HarmonyPatch(typeof(MineRock5), "RPC_SetAreaHealth")]
    internal static class DepositMined
    {
        private static readonly System.Reflection.FieldInfo Areas = AccessTools.Field(typeof(MineRock5), "m_hitAreas");
        private static System.Reflection.FieldInfo s_collider;

        private static void Prefix(MineRock5 __instance, int index, float health)
        {
            if (health > 0f || !(Areas?.GetValue(__instance) is IList areas) || index < 0 || index >= areas.Count) return;
            object area = areas[index];
            if (area == null) return;
            if (s_collider == null) s_collider = AccessTools.Field(area.GetType(), "m_collider");
            ShadowCache.ScenerySplit(s_collider?.GetValue(area) as Collider);
        }
    }

    [HarmonyPatch(typeof(MineRock), "RPC_Hide")]
    internal static class OreMined
    {
        private static readonly AccessTools.FieldRef<MineRock, Collider[]> Areas = AccessTools.FieldRefAccess<MineRock, Collider[]>("m_hitAreas");

        private static void Prefix(MineRock __instance, int index)
        {
            Collider[] areas = Areas(__instance);
            if (areas != null && index >= 0 && index < areas.Length) ShadowCache.ScenerySplit(areas[index]);
        }
    }

    [HarmonyPatch(typeof(ZNetView), "Awake")]
    internal static class SceneSpawned
    {
        private static void Postfix(ZNetView __instance) => ShadowCache.Spawned(__instance);
    }

    [HarmonyPatch(typeof(TreeLog), "Awake")]
    internal static class LogMade
    {
        private static void Postfix(TreeLog __instance) => ShadowCache.LogMade(__instance);
    }
}
