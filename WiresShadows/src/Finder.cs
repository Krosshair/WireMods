using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // ---- The change finder ----
    // One place notices that a standing thing in the world shows other models than before, whatever
    // made it so. Valheim says when to look: an object turns up, or its saved data changes (this game's
    // or another player's). A different look retakes it for instancing and sky light, and if what casts
    // differs, the lights round it redraw. (Turning up and being taken away reach the lights by their
    // own hooks; ground edits and swinging doors are movement and terrain, not looks.) What changes with
    // nothing saved tells us itself, so nothing is looked over to find it: a crop turning, a rock or
    // bush settling, and a piece being moved in an editing mode (Perfect Placement's, ValheimPlus's).
    internal sealed partial class ShadowCache
    {
        // Valheim brings a look up to date on timers: a door's every 0.2 s is the quickest, a crop's
        // every 10 s the slowest
        private const float LookFirst = 0.2f, LookFor = 10f;

        private sealed class Seen
        {
            internal ZNetView View;
            internal Renderer[] Parts;
            internal MeshFilter[] Filters;
            internal int Nodes, Born;
            internal long Casts, All;
            internal bool Signed, Appeared, Watched;
            internal float Since, Next;
            internal Vector3 At;       // where it stood when last looked at
            internal Quaternion Turned;
        }

        private static readonly Dictionary<ZNetView, Seen> s_seen = new Dictionary<ZNetView, Seen>();
        private static readonly List<Seen> s_watched = new List<Seen>(512);
        private static readonly Dictionary<int, bool> s_standing = new Dictionary<int, bool>();
        private static readonly List<Renderer> SeenRenderers = new List<Renderer>(64);
        // Stays where it is put: not a creature, an item lying about, a falling log, a loose body or
        // a thing Valheim sends the position of, like a wisp (the moving shadows have those). Asked once
        // per kind of object.
        private static bool Standing(ZNetView nv, int prefab)
        {
            if (!s_standing.TryGetValue(prefab, out bool standing))
            {
                GameObject go = nv.gameObject;
                standing = go.GetComponent<Character>() == null && go.GetComponent<TreeLog>() == null &&
                    (go.GetComponent<ItemDrop>() == null || go.GetComponent<Piece>() != null) &&
                    (go.GetComponent<ZSyncTransform>() == null || go.GetComponent<Piece>() != null) &&
                    go.GetComponentInChildren<Renderer>(true) != null;
                if (standing)
                    foreach (Rigidbody body in go.GetComponentsInChildren<Rigidbody>(true))
                        if (!body.isKinematic) { standing = false; break; }
                s_standing[prefab] = standing;
            }
            return standing;
        }

        // Valheim says something about this object: look at it, now and as its timers catch up
        internal static void Signal(ZNetView nv, bool appeared)
        {
            if (Instance == null || !Instance._active || nv == null) return;
            if (!s_seen.TryGetValue(nv, out Seen s))
            {
                ZDO zdo = nv.GetZDO();
                if (zdo == null || !nv.m_persistent || !Standing(nv, zdo.GetPrefab())) return;
                s_seen.Add(nv, s = new Seen { View = nv, Born = Time.frameCount });
            }
            // (its data can be written while it is still being made, before it is told as new)
            if (appeared && !s.Signed) s.Appeared = true;
            s.Since = Time.time;
            s.Next = Time.time;
            if (!s.Watched) { s.Watched = true; s_watched.Add(s); }
        }

        internal static void Forget(ZNetView nv)
        {
            if (!ReferenceEquals(nv, null) && s_seen.TryGetValue(nv, out Seen s)) { s.View = null; s_seen.Remove(nv); }
        }

        // Before the frame draws
        private static void FindChanges()
        {
            float now = Time.time;
            int frame = Time.frameCount;
            for (int i = 0; i < s_watched.Count; i++)
            {
                Seen s = s_watched[i];
                if (s.View != null)
                {
                    // (a new one a frame later: what made it has set its size by then)
                    if (s.Next > now || !s.Signed && s.Born == frame && s.Appeared) continue;
                    Look(s);
                    float age = now - s.Since;
                    if (age < LookFor) { s.Next = now + Mathf.Max(LookFirst, age); continue; }
                    s.Watched = false;
                }
                s_watched[i--] = s_watched[s_watched.Count - 1];
                s_watched.RemoveAt(s_watched.Count - 1);
            }
        }

        // Those editing modes move the piece themselves, in methods of their own: told there.
        internal static void HookEditingModes(Harmony harmony)
        {
            var told = new HarmonyMethod(typeof(ShadowCache), nameof(Edited));
            foreach (Assembly assembly in System.AppDomain.CurrentDomain.GetAssemblies())
                foreach (string name in new[] { "PerfectPlacement.Patches.AEM", "ValheimPlus.AEM" })
                {
                    System.Type mode = assembly.GetType(name);
                    if (mode == null) continue;
                    harmony.Patch(AccessTools.Method(mode, "listenToHotKeysAndDoWork"), postfix: told);
                    harmony.Patch(AccessTools.Method(mode, "resetObjectTransform"), postfix: told);
                }
        }

        private static void Edited(MethodBase __originalMethod) =>
            Moved(AccessTools.Field(__originalMethod.DeclaringType, "HitPiece").GetValue(null) as Piece);

        // A built piece that moved: Unity draws it where it is now until it stays put (Look then takes
        // it for instancing again), and the lights round both places redraw.
        private static void Moved(Piece piece)
        {
            if (Instance == null || !Instance._active || piece == null || !piece.TryGetComponent(out ZNetView nv) ||
                !s_seen.TryGetValue(nv, out Seen s) || !s.Signed) return;
            Transform t = piece.transform;
            if (t.localPosition.Equals(s.At) && t.localRotation.Equals(s.Turned)) return;
            Matrix4x4 was = Matrix4x4.TRS(s.At, s.Turned, t.localScale);
            if (t.parent != null) was = t.parent.localToWorldMatrix * was;
            s.At = t.localPosition; s.Turned = t.localRotation;
            s.All = s.Casts = 0; // to be taken again once it stops, even back where it was
            s.Since = Time.time; s.Next = s.Since + LookFirst;
            if (!s.Watched) { s.Watched = true; s_watched.Add(s); }
            Instancing.Gone(piece);
            PartsSwapped(nv, was * t.worldToLocalMatrix);
        }

        private static void Look(Seen s)
        {
            if (!s.View.IsValid()) return;
            Read(s, out long casts, out long all);
            bool cast = casts != s.Casts, any = all != s.All, first = !s.Signed;
            s.Casts = casts; s.All = all; s.Signed = true;
            if (first)
            {
                // New in the world: taken in by the lights round it, as a placed piece is (pieces have
                // their own hook). One that was here before it was ever looked at, and now has news,
                // counts as changed.
                if (s.Appeared)
                {
                    if (s.View.GetComponent<Piece>() == null)
                        Notify(ChangeKind.Placed, s.View.transform.root, s.View.transform.position, s.View);
                    return;
                }
                cast = any = true;
            }
            if (!any) return;
            Instancing.Changed(s.View);
            Sky.Changed(s.View);
            if (cast) { Occlusion.LookChanged(s.View); PartsSwapped(s.View); }
        }

        // Which models it shows, and where it stands. (The mod hides originals by forceRenderingOff,
        // which isn't read here.)
        private static void Read(Seen s, out long casts, out long all)
        {
            Transform t = s.View.transform;
            s.At = t.localPosition; s.Turned = t.localRotation;
            // (a model swapped for another leaves the count as it was, and a destroyed one in the list)
            if (s.Parts == null || s.Nodes != t.hierarchyCount || System.Array.Exists(s.Parts, p => p == null))
            {
                s.Nodes = t.hierarchyCount;
                t.GetComponentsInChildren(true, SeenRenderers);
                for (int i = SeenRenderers.Count - 1; i >= 0; i--)
                    if (!(SeenRenderers[i] is MeshRenderer || SeenRenderers[i] is SkinnedMeshRenderer)) SeenRenderers.RemoveAt(i);
                s.Parts = SeenRenderers.ToArray();
                s.Filters = new MeshFilter[s.Parts.Length];
                for (int i = 0; i < s.Parts.Length; i++) s.Parts[i].TryGetComponent(out s.Filters[i]);
                SeenRenderers.Clear();
            }
            unchecked
            {
                all = (t.position.GetHashCode() * 1000003L + t.rotation.GetHashCode()) * 1000003L + t.localScale.GetHashCode();
                casts = all;
                for (int i = 0; i < s.Parts.Length; i++)
                {
                    Renderer r = s.Parts[i];
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    Mesh mesh = s.Filters[i] != null ? s.Filters[i].sharedMesh : r is SkinnedMeshRenderer k ? k.sharedMesh : null;
                    Material material = r.sharedMaterial;
                    long part = i + 1;
                    if (mesh != null) part = (part * 1000003L + mesh.GetInstanceID()) * 1000003L + mesh.vertexCount;
                    if (material != null) part = part * 1000003L + material.GetInstanceID();
                    all = all * 1000003L + part;
                    if (r.shadowCastingMode != ShadowCastingMode.Off && !SeeThrough(r)) casts = casts * 1000003L + part;
                }
            }
        }
    }

    // Crops turn healthy, unhealthy or grown on Valheim's own timer with nothing saved
    [HarmonyPatch(typeof(Plant), nameof(Plant.SUpdate))]
    internal static class CropTurns
    {
        // the four looks, one shown at a time (private fields)
        private static readonly AccessTools.FieldRef<Plant, GameObject>[] Looks =
        {
            AccessTools.FieldRefAccess<Plant, GameObject>("m_healthy"), AccessTools.FieldRefAccess<Plant, GameObject>("m_unhealthy"),
            AccessTools.FieldRefAccess<Plant, GameObject>("m_healthyGrown"), AccessTools.FieldRefAccess<Plant, GameObject>("m_unhealthyGrown"),
        };

        private static int Shown(Plant p)
        {
            int shown = 0;
            for (int i = 0; i < Looks.Length; i++)
            {
                GameObject model = Looks[i](p);
                if (model != null && model.activeSelf) shown |= 1 << i;
            }
            return shown;
        }

        private static void Prefix(Plant __instance, out int __state) => __state = Shown(__instance);

        private static void Postfix(Plant __instance, int __state)
        {
            if (Shown(__instance) != __state && __instance.TryGetComponent(out ZNetView nv)) ShadowCache.Signal(nv, false);
        }
    }

    // Rocks, bushes and the like lifted out of the ground or dropped onto it, on the same timer
    [HarmonyPatch(typeof(StaticPhysics))]
    internal static class SceneryMoves
    {
        [HarmonyPatch("PushUp"), HarmonyPrefix]
        private static void Was(StaticPhysics __instance, out float __state) => __state = __instance.transform.position.y;

        [HarmonyPatch("PushUp"), HarmonyPostfix]
        private static void Lifted(StaticPhysics __instance, float __state)
        {
            if (__instance.transform.position.y != __state) Landed(__instance);
        }

        [HarmonyPatch("StopFalling"), HarmonyPostfix]
        private static void Landed(StaticPhysics __instance)
        {
            if (__instance.TryGetComponent(out ZNetView nv)) ShadowCache.Signal(nv, false);
        }
    }

    // Every change to an object's saved data goes through one of these two
    [HarmonyPatch]
    internal static class SavedDataChanged
    {
        [HarmonyPatch(typeof(ZDO), "IncreaseDataRevision")]
        [HarmonyPostfix]
        private static void Here(ZDO __instance) => Tell(__instance);

        [HarmonyPatch(typeof(ZDO), nameof(ZDO.Deserialize))]
        [HarmonyPostfix]
        private static void FromOthers(ZDO __instance) => Tell(__instance);

        private static void Tell(ZDO zdo)
        {
            if (ZNetScene.instance == null) return;
            ZNetView nv = ZNetScene.instance.FindInstance(zdo);
            if (nv != null) ShadowCache.Signal(nv, false);
        }
    }

    // ---- Built, taken away, opened, mined ----
    // Each of Valheim's moments is caught here once, and everything that cares is told from here.

    [HarmonyPatch(typeof(Piece), "Awake")]
    internal static class PieceBuilt
    {
        private static void Postfix(Piece __instance)
        {
            ShadowCache.PieceAwake(__instance);
            Instancing.Changed(__instance);
        }
    }

    [HarmonyPatch(typeof(Piece), "OnDestroy")]
    internal static class PieceLeaves
    {
        private static void Prefix(Piece __instance)
        {
            ShadowCache.PieceGone(__instance);
            Instancing.Gone(__instance);
            Occlusion.PieceGone(__instance);
        }
    }

    // anything networked turning up: grown, spawned, built by anyone, or streamed in
    [HarmonyPatch(typeof(ZNetView), "Awake")]
    internal static class ObjectAppears
    {
        private static void Postfix(ZNetView __instance)
        {
            Sky.Appeared(__instance);
            Instancing.Appeared(__instance);
            ShadowCache.Spawned(__instance);
        }
    }

    [HarmonyPatch(typeof(ZNetView), "OnDestroy")]
    internal static class ObjectLeaves
    {
        private static void Prefix(ZNetView __instance)
        {
            Instancing.StillGone(__instance);
            ShadowCache.Forget(__instance);
        }
    }

    // destroyed for good, by this game or another player's (not just out of range)
    [HarmonyPatch]
    internal static class ObjectDestroyed
    {
        [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.Destroy))]
        [HarmonyPrefix]
        private static void Here(GameObject go)
        {
            if (go != null) Tell(go.GetComponent<ZNetView>(), go.GetComponent<Piece>());
        }

        [HarmonyPatch(typeof(ZNetScene), "OnZDODestroyed")]
        [HarmonyPrefix]
        private static void Elsewhere(ZNetScene __instance, ZDO zdo)
        {
            ZNetView nv = __instance.FindInstance(zdo);
            Tell(nv, nv != null ? nv.GetComponent<Piece>() : null);
        }

        // Batches let go now, not at Unity's deferred OnDestroy
        private static void Tell(ZNetView nv, Piece piece)
        {
            ShadowCache.RecordPieceRemoval(piece);
            Instancing.StillGone(nv);
            if (piece != null) Instancing.Gone(piece);
            ShadowCache.SceneryGone(nv);
        }
    }

    [HarmonyPatch(typeof(TreeLog), "Awake")]
    internal static class LogAppears
    {
        private static void Postfix(TreeLog __instance) => ShadowCache.LogMade(__instance);
    }

    [HarmonyPatch(typeof(Ship), "Awake")]
    internal static class ShipAppears
    {
        private static void Postfix(Ship __instance) => ShadowCache.VehicleMade(__instance);
    }

    // carts, sleds and siege engines
    [HarmonyPatch(typeof(Vagon), "Awake")]
    internal static class CartAppears
    {
        private static void Postfix(Vagon __instance) => ShadowCache.VehicleMade(__instance);
    }

    [HarmonyPatch(typeof(Ragdoll), "Awake")]
    internal static class CorpseAppears
    {
        private static void Postfix(Ragdoll __instance) => ShadowCache.CorpseMade(__instance);
    }

    [HarmonyPatch(typeof(Door), "SetState")]
    internal static class DoorOpened
    {
        private static readonly AccessTools.FieldRef<Door, Animator> AnimatorOf = AccessTools.FieldRefAccess<Door, Animator>("m_animator");

        // SetState runs on every data change; only a real open or close counts
        private static void Prefix(Door __instance, int state, out bool __state)
        {
            Animator a = AnimatorOf(__instance);
            __state = a != null && a.GetInteger("state") != state;
            if (__state) Occlusion.DoorOpens(__instance);
        }

        private static void Postfix(Door __instance, bool __state)
        {
            if (__state) { ShadowCache.DoorMoved(__instance); Instancing.DoorMoved(__instance); Sky.Swung(__instance); }
        }
    }

    // part of a deposit mined away (its colliders say which part)
    [HarmonyPatch(typeof(MineRock5), "RPC_SetAreaHealth")]
    internal static class DepositPartMined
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
    internal static class OrePartMined
    {
        private static readonly AccessTools.FieldRef<MineRock, Collider[]> Areas = AccessTools.FieldRefAccess<MineRock, Collider[]>("m_hitAreas");

        private static void Prefix(MineRock __instance, int index)
        {
            Collider[] areas = Areas(__instance);
            if (areas != null && index >= 0 && index < areas.Length) ShadowCache.ScenerySplit(areas[index]);
        }
    }
}
