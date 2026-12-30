using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{
    // ---- Valheim's still objects in the cached maps ----
    // Trees, rocks, bushes and the world's props near a light would each be a draw into its cached map
    // on every face redraw (DrawDirect), so they go into face-only batches, as pieces of other shaders
    // do (TakeFaceOnly): Valheim still draws them on screen, a light takes them by reach. Taken when a
    // light sorts them into its lists, let go when their object is. Left out is anything that moves or
    // swaps its model: characters, items, animated things, physics bodies (ships, carts, logs) and
    // mineable rocks that rebuild their model (MineRock5).
    internal static partial class Instancing
    {
        private static readonly Dictionary<ZNetView, Owned> s_still = new Dictionary<ZNetView, Owned>();
        private static readonly Dictionary<ZNetView, bool> s_stillOk = new Dictionary<ZNetView, bool>();

        // Takes this renderer into the batches if it's still; true when this part is drawn from there now.
        internal static bool TakeStill(Renderer r, int sub)
        {
            if (!FacesByReach || !(r is MeshRenderer mr) || !r.enabled || r.isPartOfStaticBatch ||
                s_byRenderer.ContainsKey(r) || s_faceBy.ContainsKey(r)) return false;
            // a new batch lays everything out again with nothing counted yet: once the frame's draws are queued, that
            // would empty them for a frame, so the light draws it itself until its next sort
            if (s_queuedFrame == Time.frameCount) return false;
            ZNetView nv = r.GetComponentInParent<ZNetView>();
            if (nv == null || !nv.IsValid() || !Still(nv)) return false;
            if (r.HasPropertyBlock())
            {
                if (s_block == null) s_block = new MaterialPropertyBlock();
                r.GetPropertyBlock(s_block);
                if (!s_block.isEmpty) return false;
            }
            MeshFilter mf = r.GetComponent<MeshFilter>();
            Mesh mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null) return false;
            r.GetSharedMaterials(s_matList);
            bool fits = s_matList.Count > 0 && s_matList.Count <= mesh.subMeshCount;
            s_matList.Clear();
            if (!fits) return false;
            // the model is read once; until then the light draws it itself (taken at its next sort)
            Spot spot = SpotOf(mesh);
            if (spot.Bad || !spot.Ready) return false;
            s_still.TryGetValue(nv, out Owned o);
            o = TakeFaceOnly(nv, o, mr, spot, StillKey(nv));
            if (o != null) s_still[nv] = o;
            return FaceBatch(r, sub, out _) >= 0;
        }

        // The key FaceCull leaves out for a light whose own object this is (OnePass.OwnKey).
        internal static uint StillKey(ZNetView nv) => nv != null ? (uint)nv.GetInstanceID() : 0u;

        private static bool Still(ZNetView nv)
        {
            if (s_stillOk.TryGetValue(nv, out bool ok)) return ok;
            GameObject g = nv.gameObject;
            ok = g.GetComponent<Piece>() == null && g.GetComponentInChildren<Character>(true) == null &&
                g.GetComponentInChildren<ItemDrop>(true) == null && g.GetComponentInChildren<Animator>(true) == null &&
                g.GetComponentInChildren<MineRock5>(true) == null && !MutableWorld(nv);
            if (ok)
                foreach (Rigidbody rb in g.GetComponentsInChildren<Rigidbody>(true))
                    if (!rb.isKinematic) { ok = false; break; }
            s_stillOk[nv] = ok;
            return ok;
        }

        internal static void StillGone(ZNetView nv)
        {
            if (!s_active || ReferenceEquals(nv, null)) return;
            ForgetGeneratedOre(nv);
            s_stillOk.Remove(nv);
            if (s_still.TryGetValue(nv, out Owned o)) { Release(o); s_still.Remove(nv); }
            s_meshWait.Cancel(nv); if (s_pendingSet.Remove(nv)) s_pending.Remove(nv);
            s_hold.Remove(nv); s_holdFrame.Remove(nv);
        }

        // Their renderers draw again
        private static void StillOff()
        {
            foreach (Owned o in s_still.Values) Release(o);
            s_still.Clear(); s_stillOk.Clear(); s_hold.Clear(); s_holdFrame.Clear();
        }

        // ---- Valheim's still world objects on screen ----
        // Rocks and other world objects of the batch shaders' materials are drawn from the batches as
        // pieces are. Only objects made of nothing but these scripts: none of them moves, swaps or tints
        // a part, except StaticPhysics, LodFadeInOut and TreeBase (told below) and GlobalWind (only when it
        // turns no model).
        private static readonly HashSet<System.Type> s_worldScripts = new HashSet<System.Type>
        {
            typeof(ZNetView), typeof(Destructible), typeof(DropOnDestroyed), typeof(LodFadeInOut), typeof(StaticPhysics),
            typeof(TerrainModifier), typeof(HoverText), typeof(TimedDestruction), typeof(EffectArea), typeof(ZSFX),
            typeof(CreatureSpawner), typeof(SpawnArea), typeof(GuidePoint), typeof(RuneStone), typeof(Vegvisir),
            typeof(MusicLocation), typeof(MusicVolume), typeof(CamShaker), typeof(Mister), typeof(AutoJumpLedge), typeof(ImpactEffect),
            typeof(TreeBase), typeof(GlobalWind),
        };
        private static readonly HashSet<int> s_lightOnlyScenery = new HashSet<int>
        {
            "Spawner_CharredStone".GetStableHashCode(),
            "Spawner_CharredStone_Elite".GetStableHashCode(),
            "Spawner_CharredStone_event".GetStableHashCode(),
        };
        private static readonly Dictionary<int, bool> s_worldType = new Dictionary<int, bool>();
        private static readonly List<MonoBehaviour> s_scripts = new List<MonoBehaviour>(8);
        private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>> WorldObjects =
            AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances");

        private static bool Harvestable(Component root) =>
            root.TryGetComponent<Plant>(out _) || root.TryGetComponent<Pickable>(out _) ||
            root.TryGetComponent<PickableItem>(out _);

        private static bool MutableWorld(ZNetView nv) =>
            nv.TryGetComponent<MineRock>(out _) || nv.TryGetComponent<MineRock5>(out _) ||
            nv.TryGetComponent<WearNTear>(out _);

        private static bool World(ZNetView nv, out bool harvestable, out bool mutable)
        {
            harvestable=mutable=false;
            if (nv.transform.parent != null || !nv.IsValid()) return false;
            int type = nv.GetZDO().GetPrefab();
            bool dynamicItem = nv.TryGetComponent<PickableItem>(out _);
            bool ok;
            if (!dynamicItem && s_worldType.TryGetValue(type, out ok))
            {
                if(ok){harvestable=Harvestable(nv);mutable=MutableWorld(nv);}
                return ok;
            }
            GameObject g = nv.gameObject;
            harvestable = Harvestable(nv);
            mutable = MutableWorld(nv);
            ok = g.GetComponent<Piece>() == null && g.GetComponentInChildren<Animator>(true) == null && g.GetComponentInChildren<Animation>(true) == null;
            if (ok)
                foreach (Rigidbody rb in g.GetComponentsInChildren<Rigidbody>(true))
                    if (!rb.isKinematic) { ok = false; break; }
            if (ok)
            {
                g.GetComponentsInChildren(true, s_scripts);
                foreach (MonoBehaviour mb in s_scripts)
                    if (mb != null && (!s_worldScripts.Contains(mb.GetType()) &&
                                                !(mb is LightLod && s_lightOnlyScenery.Contains(type)) &&
                                                !(mutable && mb.gameObject == g &&
                                                  (mb is MineRock || mb is MineRock5 || mb is WearNTear)) &&
                        !(harvestable && (mb.GetType() == typeof(StaticTarget) ||
                            mb.gameObject == g && (mb is Pickable || mb is Plant || mb is PickableItem))) ||
                        mb is GlobalWind gw && gw.m_alignToWindDirection && gw.GetComponentInChildren<MeshRenderer>(true) != null)) { ok = false; break; }
                s_scripts.Clear();
            }
            if (!dynamicItem) s_worldType[type] = ok;
            return ok;
        }

        internal static void Appeared(ZNetView view)
        {
            if (s_active && view.GetComponent<Piece>() == null) Changed(view);
        }

        // LodFadeInOut hides a far object's detail (its LOD point far away) and brings it back a moment
        // later: the parts get their LOD point back in place, so the cull pass fades them in as Unity does.
        [HarmonyPatch(typeof(LodFadeInOut), "FadeIn")]
        private static class LodFadeIn
        {
            private static void Postfix(LodFadeInOut __instance)
            {
                if (!s_active) return;
                LODGroup g = __instance.GetComponent<LODGroup>();
                if (g == null) return;
                Vector3 at = g.transform.TransformPoint(g.localReferencePoint);
                foreach (LOD l in g.GetLODs())
                    foreach (Renderer r in l.renderers)
                        if (r != null && s_byRenderer.TryGetValue(r, out Inst first))
                            for (Inst i = first; i != null; i = i.NextRenderer)
                                if (i.R == r && i.B != null && s_items[i.Slot].Lod != 0) { s_items[i.Slot].LodPoint = at; Touch(i.Slot); }
            }
        }

        // StaticPhysics drops a floating rock to the ground or pushes a sunken one up: taken again where
        // it is now, and the lights near it redraw it.
        private static void Moved(StaticPhysics sp)
        {
            if (!s_active) return;
            ZNetView nv = sp.GetComponent<ZNetView>();
            if (nv == null || !s_still.ContainsKey(nv)) return;
            Changed(nv);
            ShadowCache.PartsSwapped(nv);
        }

        [HarmonyPatch(typeof(StaticPhysics), "FallUpdate")]
        private static class Fall
        {
            private static void Postfix(StaticPhysics __instance) => Moved(__instance);
        }

        [HarmonyPatch(typeof(StaticPhysics), "PushUp")]
        private static class PushUp
        {
            private static void Prefix(StaticPhysics __instance, out Vector3 __state) => __state = __instance.transform.position;
            private static void Postfix(StaticPhysics __instance, Vector3 __state)
            {
                if (__instance.transform.position != __state) Moved(__instance);
            }
        }

        // ---- Trees that move ----
        // TreeBase shakes its trunk for a second when hit, and regrows through an animated copy for
        // 0.3 s. Batches can't follow either, so the tree goes back to Valheim until it's still again.
        // The regrow copy is removed with Object.Destroy, which waits for the end of the frame, so a
        // tree whose trunk is back is taken one frame later (s_holdFrame), when the copy is gone.
        static readonly Dictionary<ZNetView, float> s_hold = new Dictionary<ZNetView, float>();
        static readonly Dictionary<ZNetView, int> s_holdFrame = new Dictionary<ZNetView, int>();
        static readonly List<ZNetView> s_holdDone = new List<ZNetView>();

        static void Hold(Component c, float seconds)
        {
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv == null || !s_active) return;
            s_hold[nv] = Time.time + seconds;
            s_holdFrame.Remove(nv);
            Changed(nv);
        }

        static void HoldsDue()
        {
            if (s_hold.Count == 0) return;
            float now = Time.time;
            int frame = Time.frameCount;
            foreach (KeyValuePair<ZNetView, float> h in s_hold)
            {
                ZNetView nv = h.Key;
                if (nv == null) { s_holdDone.Add(nv); continue; }
                if (s_holdFrame.TryGetValue(nv, out int seen)) { if (frame > seen) s_holdDone.Add(nv); continue; }
                if (now < h.Value) continue;
                TreeBase tb = nv.GetComponent<TreeBase>();
                if (tb == null || tb.m_trunk == null || tb.m_trunk.activeSelf) s_holdFrame[nv] = frame;
            }
            if (s_holdDone.Count == 0) return;
            foreach (ZNetView nv in s_holdDone)
            {
                s_hold.Remove(nv);
                s_holdFrame.Remove(nv);
                if (nv != null) Changed(nv);
            }
            s_holdDone.Clear();
        }

        [HarmonyPatch(typeof(TreeBase), "RPC_Shake")]
        static class TreeShake
        {
            static void Postfix(TreeBase __instance) => Hold(__instance, 1f);
        }

        [HarmonyPatch(typeof(TreeBase), "RPC_Grow")]
        static class TreeGrow
        {
            static void Postfix(TreeBase __instance) => Hold(__instance, 0.3f);
        }

        // ---- Break chunks ----
        // Destructible.CreateFragments makes chunks only of parts Unity calls visible, and a part drawn
        // from a batch never is: such a part counts when the batches show it at its distance (the cull
        // pass's LOD rule, without the view test).
        internal static bool Seen(Renderer r)
        {
            if (r.isVisible) return true;
            if (!s_active || s_paused || s_cam == null || !s_byRenderer.TryGetValue(r, out Inst firstPart)) return false;
            for (Inst i = firstPart; i != null; i = i.NextRenderer)
            {
                if (i.R != r || i.B == null) continue;
                GpuItem it = s_items[i.Slot];
                if (it.Lod == 0) return true;
                int first = (int)(it.Lod & 0xFFFF), count = (int)(it.Lod >> 16), band = 0;
                float d = Vector3.Distance(s_cam.transform.position, it.LodPoint);
                while (band < count && d >= s_lodDist[first + band]) band++;
                if (band < count) band = Mathf.Max(band, s_maxLod);
                return band < count && (it.Mask & (1u << band)) != 0;
            }
            return false;
        }

        // The question stays where it is and ours is asked on top of the answer: other mods rewrite the
        // same question (SteadyFrame) and give up if it's gone. First in line, so it's there for them.
        internal static bool SeenToo(Renderer r, bool already) => already || Seen(r);

        [HarmonyPatch(typeof(Destructible), nameof(Destructible.CreateFragments))]
        private static class Chunks
        {
            [HarmonyPriority(Priority.VeryHigh)]
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
            {
                System.Reflection.MethodInfo visible = AccessTools.PropertyGetter(typeof(Renderer), nameof(Renderer.isVisible));
                System.Reflection.MethodInfo too = AccessTools.Method(typeof(Instancing), nameof(SeenToo));
                foreach (CodeInstruction c in code)
                {
                    if (!c.Calls(visible)) { yield return c; continue; }
                    var again = new CodeInstruction(System.Reflection.Emit.OpCodes.Dup);
                    again.MoveLabelsFrom(c);
                    yield return again;
                    yield return c;
                    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, too);
                }
            }
        }
    }
}
