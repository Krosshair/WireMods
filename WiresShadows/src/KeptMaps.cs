using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // A light that loses its slot keeps its map (its cube stays in the pool) for when it gets a slot
    // again: then that map is shown at once instead of drawn anew, as long as nothing round it changed
    // and the light is where it was. In a big base the slots go round: each light that came back used
    // to cost a whole map (six faces, ~5 ms of CPU each, measured). A kept map only uses room the
    // pool has anyway: it gives its cube up to the first new map that finds no free one.
    internal sealed partial class ShadowCache
    {
        // The last changes to what's round the lights (a piece placed or broken, a door, food, an item
        // on a stand): where, and how far. A kept map near one is out of date.
        private struct Change { internal Vector3 Center; internal float Radius; }
        private static readonly Change[] s_changes = new Change[256];
        private static int s_changeCount; // all ever noted; the array holds the last 256
        private readonly List<Tracked> _kept = new List<Tracked>();

        private static void NoteChange(Vector3 center, float radius)
        {
            s_changes[s_changeCount & (s_changes.Length - 1)] = new Change { Center = center, Radius = radius };
            s_changeCount++;
        }

        // Release: keep the map instead of freeing it, if it's a finished one with nothing waiting on it.
        private bool KeepMap(Tracked t)
        {
            int sl = t.Slot;
            if (sl < 0 || sl >= MaxSlots || _mapTier[sl] < 0f || t.Light == null || !t.Ready || t.Dirty || t.Staged ||
                t.DirtyFaces != 0 || t.Tiny || Movable(t) ||
                !ByLight.TryGetValue(t.Light, out Tracked own) || own != t) // a promotion's stand-in: never taken again
                return false;
            DropKept(t);
            t.KeptTier = (int)_mapTier[sl];
            t.KeptCube = (int)_mapCube[sl];
            t.KeptChange = s_changeCount;
            _mapTier[sl] = -1f;
            _mapCube[sl] = -1f;
            _kept.Add(t);
            return true;
        }

        // Take: its kept map onto the new slot, if it still shows what's there.
        private bool ReuseKept(Tracked t, int slot)
        {
            if (t.KeptCube < 0) return false;
            float range = Range(t);
            bool good = s_changeCount - t.KeptChange <= s_changes.Length && t.Light != null &&
                RestingPosition(t.Light).Equals(t.CacheCenter) && Mathf.Abs(Mathf.Max(1f, range) - t.NativeCacheRange) < 0.01f;
            for (int i = t.KeptChange; good && i < s_changeCount; i++)
            {
                Change c = s_changes[i & (s_changes.Length - 1)];
                float reach = range + c.Radius;
                if ((c.Center - t.CacheCenter).sqrMagnitude <= reach * reach) good = false;
            }
            if (!good) { DropKept(t); return false; }
            t.Center = t.CacheCenter;
            _mapTier[slot] = t.KeptTier;
            _mapCube[slot] = t.KeptCube;
            t.KeptTier = t.KeptCube = -1;
            _kept.Remove(t);
            return true;
        }

        private void DropKept(Tracked t)
        {
            if (t == null || t.KeptCube < 0) return;
            FreeCube(t.KeptTier, t.KeptCube);
            t.KeptTier = t.KeptCube = -1;
            _kept.Remove(t);
        }

        private void DropAllKept()
        {
            foreach (Tracked t in _kept)
            {
                FreeCube(t.KeptTier, t.KeptCube);
                t.KeptTier = t.KeptCube = -1;
            }
            _kept.Clear();
        }

        // A new map with no free cube of its size: the oldest kept map of that size gives its own.
        private int TakeKeptCube(int tier)
        {
            for (int i = 0; i < _kept.Count; i++)
            {
                Tracked o = _kept[i];
                if (o.KeptTier != tier) continue;
                int cube = o.KeptCube;
                o.KeptTier = o.KeptCube = -1;
                _kept.RemoveAt(i);
                return cube; // still marked used: it's the new map's now
            }
            return -1;
        }
    }
}

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // Ground dug, raised or levelled, or scenery chopped or mined: whatever stood or lay in this
        // box changed. The same path as a building piece, redrawing only that patch, at once.
        internal static void AreaChanged(Bounds box)
        {
            if (Instance == null || !Instance._active) return;
            Notify(ChangeKind.Area, null, box.center, null, box);
        }
    }

    // Which pieces of ground have an edit waiting for their new mesh.
    internal static class TerrainEdits
    {
        private static readonly System.Collections.Generic.Dictionary<Heightmap, (Vector3 Pos, float Radius)> Waiting =
            new System.Collections.Generic.Dictionary<Heightmap, (Vector3, float)>();

        internal static void Note(Heightmap ground, Vector3 pos, float radius)
        {
            if (ground != null) Waiting[ground] = (pos, radius);
        }

        // The ground's lowest and highest point round the edit, as its mesh is now.
        private static bool Heights(Heightmap ground, Vector3 pos, float radius, ref Bounds box, ref bool any)
        {
            if (!ground.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) return false;
            Matrix4x4 m = filter.transform.localToWorldMatrix;
            foreach (Vector3 v in filter.sharedMesh.vertices)
            {
                Vector3 w = m.MultiplyPoint3x4(v);
                if (Mathf.Abs(w.x - pos.x) > radius || Mathf.Abs(w.z - pos.z) > radius) continue;
                if (any) box.Encapsulate(w); else { box = new Bounds(w, Vector3.zero); any = true; }
            }
            return any;
        }

        [HarmonyLib.HarmonyPatch(typeof(Heightmap), "RebuildRenderMesh")]
        private static class Rebuilt
        {
            private static void Prefix(Heightmap __instance, out (Bounds Box, bool Any) __state)
            {
                __state = default;
                if (Waiting.TryGetValue(__instance, out var edit))
                    Heights(__instance, edit.Pos, edit.Radius, ref __state.Box, ref __state.Any);
            }

            private static void Postfix(Heightmap __instance, (Bounds Box, bool Any) __state)
            {
                // Valheim rebuilds the ground in the same mesh: its lowered copy (OnePass.Lowered) is out of date.
                if (__instance.TryGetComponent(out MeshFilter filter)) ShadowCache.GroundChanged(filter.sharedMesh);
                if (!Waiting.TryGetValue(__instance, out var edit)) return;
                Waiting.Remove(__instance);
                Bounds box = __state.Box;
                bool any = __state.Any;
                if (!Heights(__instance, edit.Pos, edit.Radius, ref box, ref any)) return;
                // the surface drawn sits up to its material's Displacement off the mesh
                if (__instance.TryGetComponent(out MeshRenderer r) && r.sharedMaterial != null &&
                    r.sharedMaterial.HasProperty("_Displacement"))
                    box.Expand(2f * r.sharedMaterial.GetFloat("_Displacement"));
                ShadowCache.AreaChanged(box);
            }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(TerrainComp), "DoOperation")]
    internal static class TerrainEdited
    {
        private static void Postfix(Heightmap ___m_hmap, Vector3 pos, TerrainOp.Settings modifier)
        {
            if (modifier == null || (!modifier.m_level && !modifier.m_raise && !modifier.m_smooth)) return; // paint only: same shape
            TerrainEdits.Note(___m_hmap, pos, modifier.GetRadius() + 1f);
        }
    }

    // Someone else's edit, arriving here.
    [HarmonyLib.HarmonyPatch(typeof(TerrainComp), "Load")]
    internal static class TerrainReceived
    {
        private static void Prefix(int ___m_operations, out int __state) => __state = ___m_operations;

        private static void Postfix(bool __result, int __state, Heightmap ___m_hmap, int ___m_operations,
            Vector3 ___m_lastOpPoint, float ___m_lastOpRadius)
        {
            if (__result && ___m_operations == __state + 1)
                TerrainEdits.Note(___m_hmap, ___m_lastOpPoint, ___m_lastOpRadius + 1f);
        }
    }

    // ...or unloads it, mesh, material and all.
    [HarmonyLib.HarmonyPatch(typeof(Heightmap), "OnDestroy")]
    internal static class GroundUnloaded
    {
        private static void Prefix(Heightmap __instance)
        {
            ShadowCache.GroundGone(__instance);
        }
    }
}
