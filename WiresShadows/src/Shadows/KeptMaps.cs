using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // A light that loses its slot keeps its map (its cube stays in the pool) for when it gets a slot
    // again: then that map is shown at once instead of drawn anew, as long as the light is where it was.
    // In a big base the slots go round, and drawing a returning light's map anew is six faces (about
    // 5 ms of CPU each). A kept map only uses room the pool has anyway: it gives its cube up
    // to the first new map that finds no free one. Its list of what's round it is kept with it, and a
    // change near it is put in like a light in use: the list edited, the faces it shows on marked, to be
    // drawn when it has a slot again.
    internal sealed partial class ShadowCache
    {
        private readonly List<Tracked> _kept = new List<Tracked>();

        // A piece placed or broken, something swapped or gone: what Touch does for a light in use
        private void EditKept(in Hit hit, ref SwapPatch patch)
        {
            for (int i = _kept.Count - 1; i >= 0; i--) EditKept(_kept[i], hit, ref patch);
        }

        private void EditKept(Tracked t, in Hit hit, ref SwapPatch patch)
        {
            if (t.Light == null) { DropKept(t); return; }
            float reach = Range(t) + (s_change == ChangeKind.Swapped || s_change == ChangeKind.Area ? 0f : 4f);
            Vector3 nearest = hit.HasBounds ? hit.Affected.ClosestPoint(t.CacheCenter) : hit.Position;
            if ((t.CacheCenter - nearest).sqrMagnitude >= reach * reach) return;
            int faces = FacesFor(hit.Center - t.CacheCenter, hit.Radius);
            if (faces == 0) return;
            if (hit.Bounded && t.KeptLists) QueueBoundedFaces(t, faces, hit.Damage);
            else QueueFullFaces(t, faces);
            if (!t.KeptLists) return;
            t.ListsReady = true;
            t.KeptLists = PatchLists(t, ref patch); // false: searched again when it's drawn
            t.ListsReady = false;
        }

        // A door, an item dropped or put on a stand: what RedrawAround does for a light in use
        private void EditKeptAround(Vector3 center, float radius, System.Action<Tracked> patch)
        {
            for (int i = _kept.Count - 1; i >= 0; i--)
            {
                Tracked t = _kept[i];
                if (t.Light == null) { DropKept(t); continue; }
                if (!Reaches(t, center, radius)) continue;
                QueueFullFaces(t, FacesFor(center - t.CacheCenter, radius));
                if (patch == null) t.KeptLists = false;
                else if (t.KeptLists) { t.ListsReady = true; patch(t); t.ListsReady = false; }
            }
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
            t.KeptLists = t.ListsReady;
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
            bool good = t.Light != null &&
                RestingPosition(t.Light).Equals(t.CacheCenter) && Mathf.Abs(Mathf.Max(1f, range) - t.NativeCacheRange) < 0.01f;
            if (!good) { DropKept(t); return false; }
            t.Center = t.CacheCenter;
            _mapTier[slot] = t.KeptTier;
            _mapCube[slot] = t.KeptCube;
            t.KeptTier = t.KeptCube = -1;
            _kept.Remove(t);
            t.ListsReady = t.KeptLists;
            if (t.DirtyFaces != 0) WakeAt(Time.frameCount + 1); // what changed while it had no slot
            return true;
        }

        private void DropKept(Tracked t)
        {
            if (t == null || t.KeptCube < 0) return;
            FreeCube(t.KeptTier, t.KeptCube);
            t.KeptTier = t.KeptCube = -1;
            ClearDirtyFaces(t);
            _kept.Remove(t);
            HiddenPairs.Forget(t);
        }

        private void DropAllKept()
        {
            foreach (Tracked t in _kept)
            {
                FreeCube(t.KeptTier, t.KeptCube);
                t.KeptTier = t.KeptCube = -1;
                ClearDirtyFaces(t);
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
                ClearDirtyFaces(o);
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
