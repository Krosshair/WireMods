using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Walls hide moving things from lights. A light's cached shadow already says how far its walls
    // are every way, so a coarse copy of that is read back (once per finished map, only for lights
    // with something moving in reach), and what's wholly behind those walls isn't drawn into the
    // light's moving map: it would only shade what the wall already shades.
    internal sealed partial class ShadowCache
    {
        internal static ComputeShader ReachCompute;

        private const int ReachCells = 32; // a face's side, as in WireShadowReach.compute
        private ComputeBuffer _reachBuffer;

        // The cells of this light's map on screen, or null while there are none yet (then nothing
        // is skipped). Asks for them when the map has changed.
        private float[] ReachOf(Tracked t, int sl)
        {
            // fading in, the walls' shadow isn't full yet
            if (ReachCompute == null || t.Fade < 1f || _mapTier[sl] < 0f) return null;
            int tier = (int)_mapTier[sl], cube = (int)_mapCube[sl];
            long map = (long)t.MapStamp << 24 | (long)tier << 16 | (long)cube;
            if (t.WallsMap == map) return t.Walls;
            if (t.WallsAsked != map) AskReach(t, map, tier, cube);
            return null;
        }

        // On its own because of what it hands the readback: that would be made anew on every call
        // of ReachOf, and it's called for every light every frame.
        private void AskReach(Tracked t, long map, int tier, int cube)
        {
            t.WallsAsked = map;
            if (_reachBuffer == null) _reachBuffer = new ComputeBuffer(6 * ReachCells * ReachCells, 4);
            ReachCompute.SetTexture(0, "_WireReachMap", _pool[tier]);
            ReachCompute.SetBuffer(0, "_WireReach", _reachBuffer);
            ReachCompute.SetFloat("_WireReachCube", cube);
            ReachCompute.SetInt("_WireReachRes", _pool[tier].width);
            ReachCompute.Dispatch(0, 6 * ReachCells * ReachCells / 64, 1, 1);
            AsyncGPUReadback.Request(_reachBuffer, r =>
            {
                if (r.hasError || t.WallsAsked != map) return;
                if (t.Walls == null) t.Walls = new float[6 * ReachCells * ReachCells];
                r.GetData<float>().CopyTo(t.Walls);
                t.WallsMap = map;
            });
        }

        // The same test the moving shadows use: a change wholly behind what this light already has
        // stored can't show in its map, so nothing is redrawn for it.
        private bool Unseen(Tracked t, Bounds changed)
        {
            if (t.Slot < 0) return false;
            float[] walls = ReachOf(t, t.Slot);
            return walls != null && BehindWalls(walls, changed.center - t.CacheCenter, changed.extents.magnitude, t.NativeCacheRange);
        }

        // The copy is asked for as soon as a map is finished, so it's there before anything changes.
        private void KeepWalls()
        {
            if (!_active) return;
            foreach (Tracked t in _slots)
                if (t != null && t.Ready && !t.Dirty && t.Face < 0 && t.DirtyFaces == 0 && t.Slot >= 0)
                    ReachOf(t, t.Slot);
        }

        private void ReleaseReach()
        {
            _reachBuffer?.Release();
            _reachBuffer = null;
        }

        // Whether a ball at 'to' from the light is behind walls whichever way you look at it.
        private static bool BehindWalls(float[] reach, Vector3 to, float radius, float range)
        {
            float nearest = to.magnitude - radius;
            if (nearest <= 0f) return false;
            float beyond = nearest / range;
            float x = to.x, y = to.y, z = to.z;
            // only the faces it falls on: on the others it covers no cell
            int on = FacesFor(to, radius);
            return ((on & 1) == 0 || Hidden(reach, 0, x, -z, -y, radius, beyond)) && ((on & 2) == 0 || Hidden(reach, 1, -x, z, -y, radius, beyond)) &&
                   ((on & 4) == 0 || Hidden(reach, 2, y, x, z, radius, beyond)) && ((on & 8) == 0 || Hidden(reach, 3, -y, x, -z, radius, beyond)) &&
                   ((on & 16) == 0 || Hidden(reach, 4, z, x, -y, radius, beyond)) && ((on & 32) == 0 || Hidden(reach, 5, -z, -x, -y, radius, beyond));
        }

        // One face of that: true if every cell the ball covers on it has its wall nearer than
        // the ball (also if it covers none). m: along the face's axis; s, t: across it.
        private static bool Hidden(float[] reach, int face, float m, float s, float t, float radius, float beyond)
        {
            if (m <= -radius) return true;
            if (!Span(s, m, radius, out int x0, out int x1) || !Span(t, m, radius, out int y0, out int y1)) return true;
            for (int y = y0; y <= y1; y++)
                for (int x = x0, row = face * ReachCells * ReachCells + y * ReachCells; x <= x1; x++)
                    if (reach[row + x] >= beyond) return false;
            return true;
        }

        // The cells along one side that the ball covers, and one more each way (the shadow's edge
        // is filtered from the texels round a point).
        private static bool Span(float across, float along, float radius, out int from, out int to)
        {
            // how far across the face its two edges are, -1 to 1: the slopes of the lines from the
            // light that just touch the ball, for the side it leans to and turned over for the other
            float low = -1f, high = 1f, side = Mathf.Abs(across), past = side * side + along * along - radius * radius;
            from = to = 0;
            if (past > 0f)
            {
                float q = Mathf.Sqrt(past);
                float x = along * q + side * radius, y = side * q - along * radius;
                if (y > x) return false; // all of it past the face's edge
                low = y <= -x ? -1f : y / x;
                x = along * q - side * radius; y = side * q + along * radius;
                high = x > 0f && y < x ? y / x : 1f;
                if (across < 0f) { float turned = -high; high = -low; low = turned; }
            }
            from = Mathf.Max(0, (int)((low + 1f) * (ReachCells / 2)) - 1);
            to = Mathf.Min(ReachCells - 1, (int)((high + 1f) * (ReachCells / 2)) + 1);
            return true;
        }
    }
}
