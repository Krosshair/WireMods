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
                !ByLight.TryGetValue(t.Light, out Tracked own) || own != t) // no longer registered: never taken again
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
            HiddenPairs.Forget(t);
        }

        private void DropAllKept()
        {
            foreach (Tracked t in _kept)
            {
                FreeCube(t.KeptTier, t.KeptCube);
                t.KeptTier = t.KeptCube = -1;
                HiddenPairs.Forget(t);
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
                HiddenPairs.Forget(o);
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

    // Ground with an edit waiting for its new mesh. What moved is read off the mesh itself, so it doesn't
    // matter how many edits arrive together, whose they are or where.
    internal static class TerrainEdits
    {
        private static readonly HashSet<Heightmap> Waiting = new HashSet<Heightmap>();
        private static readonly List<Vector3> Before = new List<Vector3>(), After = new List<Vector3>();

        internal static void Note(Heightmap ground)
        {
            if (ground != null) Waiting.Add(ground);
        }

        internal static void Forget(Heightmap ground) => Waiting.Remove(ground);

        private static void Read(Heightmap ground, List<Vector3> points)
        {
            points.Clear();
            if (ground.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null) filter.sharedMesh.GetVertices(points);
        }

        // The box round every point that moved, where it was and where it is. Two points further out as
        // well: the ones next to a moved point get a new normal, which lowers their copy (OnePass.Lowered)
        // differently, and that tilts the ground up to the next ones.
        private static bool Moved(List<Vector3> before, List<Vector3> after, int row, out Bounds box)
        {
            box = default;
            if (after.Count != before.Count || after.Count != row * row) return false;
            bool any = false;
            for (int i = 0; i < after.Count; i++)
            {
                if (before[i].Equals(after[i])) continue;
                int x = i % row, z = i / row;
                if (!any) { box = new Bounds(after[i], Vector3.zero); any = true; }
                for (int nz = Mathf.Max(0, z - 2); nz <= Mathf.Min(row - 1, z + 2); nz++)
                    for (int nx = Mathf.Max(0, x - 2); nx <= Mathf.Min(row - 1, x + 2); nx++)
                    {
                        box.Encapsulate(before[nz * row + nx]);
                        box.Encapsulate(after[nz * row + nx]);
                    }
            }
            return any;
        }

        [HarmonyLib.HarmonyPatch(typeof(Heightmap), "RebuildRenderMesh")]
        private static class Rebuilt
        {
            private static void Prefix(Heightmap __instance)
            {
                if (Waiting.Contains(__instance)) Read(__instance, Before);
            }

            private static void Postfix(Heightmap __instance)
            {
                // Valheim rebuilds the ground in the same mesh: its lowered copy (OnePass.Lowered) is out of date.
                if (__instance.TryGetComponent(out MeshFilter filter)) ShadowCache.GroundChanged(filter.sharedMesh);
                if (!Waiting.Remove(__instance)) return;
                Read(__instance, After);
                if (!Moved(Before, After, __instance.m_width + 1, out Bounds box)) return;
                box.center += __instance.transform.position; // Valheim's ground is never turned or scaled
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
        private static void Postfix(Heightmap ___m_hmap, TerrainOp.Settings modifier)
        {
            if (modifier == null || (!modifier.m_level && !modifier.m_raise && !modifier.m_smooth)) return; // paint only: same shape
            TerrainEdits.Note(___m_hmap);
        }
    }

    // Someone else's edits, arriving here. The first load is usually old edits coming in with their zone,
    // which the lights there wait for anyway (AreaWait), unless it's the ground's very first edit.
    [HarmonyLib.HarmonyPatch(typeof(TerrainComp), "Load")]
    internal static class TerrainReceived
    {
        private static void Prefix(uint ___m_lastDataRevision, out bool __state) => __state = ___m_lastDataRevision == uint.MaxValue;

        private static void Postfix(bool __result, bool __state, Heightmap ___m_hmap, int ___m_operations)
        {
            if (__result && (!__state || ___m_operations == 1)) TerrainEdits.Note(___m_hmap);
        }
    }

    // Valheim unloads a piece of ground, mesh, material and all.
    [HarmonyLib.HarmonyPatch(typeof(Heightmap), "OnDestroy")]
    internal static class GroundUnloaded
    {
        private static void Prefix(Heightmap __instance)
        {
            ShadowCache.GroundGone(__instance);
            TerrainEdits.Forget(__instance);
        }
    }
}
