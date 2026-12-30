using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace WiresShadows
{
    // Building pieces' colliders as boxes, listed for every cube of eight probes in the first ring, so
    // a surface can tell which of the eight a wall stands between (WireGi.cginc).
    internal sealed partial class SkyRuntime
    {
        // reach: half sides of the box round it, along the world's axes
        public struct BoxShape { public Vector3 centre, x, y, z, half, reach; }

        public static BoxShape BoxOf(Transform t, Vector3 centre, Vector3 size)
        {
            Vector3 s = Vector3.Scale(size, t.lossyScale) * 0.5f;
            Quaternion r = t.rotation;
            var b = new BoxShape { centre = t.TransformPoint(centre), x = r * Vector3.right, y = r * Vector3.up, z = r * Vector3.forward,
                half = new Vector3(Mathf.Max(0.02f, Mathf.Abs(s.x)), Mathf.Max(0.02f, Mathf.Abs(s.y)), Mathf.Max(0.02f, Mathf.Abs(s.z))) };
            b.reach = new Vector3(
                Mathf.Abs(b.x.x) * b.half.x + Mathf.Abs(b.y.x) * b.half.y + Mathf.Abs(b.z.x) * b.half.z,
                Mathf.Abs(b.x.y) * b.half.x + Mathf.Abs(b.y.y) * b.half.y + Mathf.Abs(b.z.y) * b.half.z,
                Mathf.Abs(b.x.z) * b.half.x + Mathf.Abs(b.y.z) * b.half.y + Mathf.Abs(b.z.z) * b.half.z);
            return b;
        }

        // A mesh collider as boxes, for curves, arches and stairs: columns along the mesh's up axis no wider
        // than a metre, as the probes are apart (walls only have to stop leaks), filled where the mesh is,
        // like neighbours joined. Once a mesh and
        // size. Null: a mesh that can't be read, or that closes round nothing.
        static readonly Dictionary<(Mesh, Vector3), (Vector3 centre, Vector3 size)[]> filled =
            new Dictionary<(Mesh, Vector3), (Vector3 centre, Vector3 size)[]>();

        public static (Vector3 centre, Vector3 size)[] Fill(Mesh mesh, Vector3 scale)
        {
            if (!mesh || !mesh.isReadable || scale.x == 0 || scale.y == 0 || scale.z == 0) return null;
            if (!filled.TryGetValue((mesh, scale), out var found)) filled[(mesh, scale)] = found = Filled(mesh.vertices, mesh.triangles, scale);
            return found;
        }

        static (Vector3 centre, Vector3 size)[] Filled(Vector3[] v, int[] triangles, Vector3 scale)
        {
            bool mirrored = scale.x * scale.y * scale.z < 0; // turns the faces inside out
            var min = Vector3.positiveInfinity;
            var max = Vector3.negativeInfinity;
            for (int i = 0; i < v.Length; i++)
            {
                v[i] = Vector3.Scale(v[i], scale);
                min = Vector3.Min(min, v[i]);
                max = Vector3.Max(max, v[i]);
            }
            // (a centimetre's grace: a mesh 2 m wide is often a hair over)
            int across = Mathf.Max(1, Mathf.CeilToInt(max.x - min.x - 0.01f)), deep = Mathf.Max(1, Mathf.CeilToInt(max.z - min.z - 0.01f));
            float dx = (max.x - min.x) / across, dz = (max.z - min.z) / deep;
            var entries = new List<float>();
            var spans = new List<(float low, float high)>();
            var runs = new List<(float low, float high)>();
            var boxes = new List<(int x0, int x1, int z0, int z1, float low, float high)>();
            var hits = new List<(float y, bool enters)>();
            for (int x = 0; x < across; x++)
                for (int z = 0; z < deep; z++)
                {
                    // a hair off the middle, so the line runs along no edge
                    float px = min.x + (x + 0.5001f) * dx, pz = min.z + (z + 0.5002f) * dz;
                    hits.Clear();
                    for (int t = 0; t + 2 < triangles.Length; t += 3)
                    {
                        Vector3 a = v[triangles[t]], b = v[triangles[t + 1]], c = v[triangles[t + 2]];
                        float area = (b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z);
                        if (area == 0) continue;
                        float s = ((px - a.x) * (c.z - a.z) - (c.x - a.x) * (pz - a.z)) / area;
                        float u = ((b.x - a.x) * (pz - a.z) - (px - a.x) * (b.z - a.z)) / area;
                        if (s >= 0 && u >= 0 && s + u <= 1) hits.Add((a.y + s * (b.y - a.y) + u * (c.y - a.y), area > 0 != mirrored));
                    }
                    // each face out closes the last face in (where parts touch, in comes first): a face with no
                    // partner, as under a stair, fills nothing
                    hits.Sort((h, j) => h.y != j.y ? h.y.CompareTo(j.y) : j.enters.CompareTo(h.enters));
                    entries.Clear();
                    spans.Clear();
                    foreach (var (y, enters) in hits)
                        if (enters) entries.Add(y);
                        else if (entries.Count > 0) { spans.Add((entries[entries.Count - 1], y)); entries.RemoveAt(entries.Count - 1); }
                    spans.Sort((h, j) => h.low.CompareTo(j.low));
                    runs.Clear();
                    foreach (var (bottom, top) in spans)
                        if (runs.Count > 0 && bottom - runs[runs.Count - 1].high < 1e-4f) runs[runs.Count - 1] = (runs[runs.Count - 1].low, Mathf.Max(runs[runs.Count - 1].high, top));
                        else runs.Add((bottom, top));
                    foreach (var (bottom, top) in runs)
                    {
                        int k = boxes.FindIndex(q => q.x0 == x && q.z1 == z - 1 && Mathf.Abs(q.low - bottom) < 0.01f && Mathf.Abs(q.high - top) < 0.01f);
                        if (k < 0) boxes.Add((x, x, z, z, bottom, top));
                        else boxes[k] = (x, x, boxes[k].z0, z, boxes[k].low, boxes[k].high);
                    }
                }
            // and across (they came in by x, so one pass joins them)
            for (int i = 1; i < boxes.Count; i++)
            {
                var q = boxes[i];
                int k = boxes.FindIndex(0, i, p => p.x1 == q.x0 - 1 && p.z0 == q.z0 && p.z1 == q.z1 && Mathf.Abs(p.low - q.low) < 0.01f && Mathf.Abs(p.high - q.high) < 0.01f);
                if (k < 0) continue;
                boxes[k] = (boxes[k].x0, q.x1, q.z0, q.z1, boxes[k].low, boxes[k].high);
                boxes.RemoveAt(i--);
            }
            if (boxes.Count == 0) return null;
            var made = new (Vector3 centre, Vector3 size)[boxes.Count];
            for (int i = 0; i < made.Length; i++)
            {
                var q = boxes[i];
                var from = new Vector3(min.x + q.x0 * dx, q.low, min.z + q.z0 * dz);
                var to = new Vector3(min.x + (q.x1 + 1) * dx, q.high, min.z + (q.z1 + 1) * dz);
                // back to the mesh's own size: BoxOf puts the object's on again
                made[i] = (Vector3.Scale((from + to) * 0.5f, new Vector3(1 / scale.x, 1 / scale.y, 1 / scale.z)),
                    Vector3.Scale(to - from, new Vector3(1 / scale.x, 1 / scale.y, 1 / scale.z)));
            }
            return made;
        }

        const int Cubes = 31; // between the first ring's 32 probes, a metre apart

        // Pieces' boxes as they come and go (null: gone), for the list's worker. The main thread only says
        // what changed: gathering thousands of boxes there every metre walked cost frames.
        readonly ConcurrentQueue<(Thing thing, BoxShape[] boxes)> boxChanges = new ConcurrentQueue<(Thing, BoxShape[])>();
        int boxedThings;
        bool wallsStale = true; // a box came or went where the list looks
        Vector3Int wallsFor;    // the ring's corner of the list last asked for
        Task building;

        // the worker's own, one at a time, and kept from one list to the next: nothing to clean up after
        readonly Dictionary<Thing, BoxShape[]> held = new Dictionary<Thing, BoxShape[]>();
        readonly List<BoxShape> boxNear = new List<BoxShape>();
        readonly List<(int cube, int box)> cubeFound = new List<(int, int)>();
        readonly int[] cubeStart = new int[Cubes * Cubes * Cubes + 1], cubeAt = new int[Cubes * Cubes * Cubes * 2];
        Vector4[] wallData = new Vector4[4];
        int[] listData = new int[1];
        int wallCount, listCount;

        ComputeBuffer walls, wallAt, wallList, none16, none8, none4;
        Vector4 wallLo;

        bool WallsIdle => building == null && (boxedThings == 0 || !wallsStale && wallsFor == levels[0].lo);

        void BoxesCame(Thing thing, BoxShape[] boxes)
        {
            thing.boxes = boxes;
            boxedThings++;
            boxChanges.Enqueue((thing, boxes));
            wallsStale |= InWindow(boxes, wallsFor);
        }

        void BoxesWent(Thing thing)
        {
            if (thing.boxes == null) return;
            boxedThings--;
            boxChanges.Enqueue((thing, null));
            wallsStale |= InWindow(thing.boxes, wallsFor);
            thing.boxes = null;
        }

        static bool InWindow(in BoxShape b, Vector3 middle)
        {
            Vector3 d = b.centre - middle;
            return Mathf.Abs(d.x) < b.reach.x + 16f && Mathf.Abs(d.y) < b.reach.y + 16f && Mathf.Abs(d.z) < b.reach.z + 16f;
        }

        static bool InWindow(BoxShape[] boxes, Vector3Int lo)
        {
            Vector3 middle = lo + Vector3.one * 16f;
            foreach (BoxShape b in boxes)
                if (InWindow(b, middle)) return true;
            return false;
        }

        // listed again off the main thread when a box came or went nearby or the ring moved on
        void Walls()
        {
            if (building != null)
            {
                if (!building.IsCompleted) return;
                building.GetAwaiter().GetResult(); // (a fault is thrown here, not lost)
                building = null;
                Grow(ref walls, wallCount * 4, 16);
                walls.SetData(wallData, 0, 0, wallCount * 4);
                Grow(ref wallAt, Cubes * Cubes * Cubes, 8);
                wallAt.SetData(cubeAt);
                Grow(ref wallList, listCount, 4);
                wallList.SetData(listData, 0, 0, listCount);
                wallLo = new Vector4(wallsFor.x + 0.5f, wallsFor.y + 0.5f, wallsFor.z + 0.5f, 1f);
            }
            Vector3Int lo = levels[0].lo;
            if (!wallsStale && lo == wallsFor) return;
            wallsStale = false;
            wallsFor = lo;
            building = Task.Run(() => ListWalls(lo));
        }

        void ListWalls(Vector3Int lo)
        {
            while (boxChanges.TryDequeue(out var change))
                if (change.boxes == null) held.Remove(change.thing);
                else held[change.thing] = change.boxes;
            Vector3 zero = (Vector3)lo + Vector3.one * 0.5f, middle = (Vector3)lo + Vector3.one * 16f;
            boxNear.Clear();
            foreach (BoxShape[] boxes in held.Values)
                foreach (BoxShape b in boxes)
                    if (InWindow(b, middle)) boxNear.Add(b);
            wallCount = Mathf.Max(1, boxNear.Count);
            if (wallData.Length < wallCount * 4) wallData = new Vector4[Mathf.NextPowerOfTwo(wallCount * 4)];
            cubeFound.Clear();
            System.Array.Clear(cubeStart, 0, cubeStart.Length);
            for (int id = 0; id < boxNear.Count; id++)
            {
                BoxShape b = boxNear[id];
                wallData[id * 4] = new Vector4(b.x.x, b.x.y, b.x.z, -Vector3.Dot(b.x, b.centre));
                wallData[id * 4 + 1] = new Vector4(b.y.x, b.y.y, b.y.z, -Vector3.Dot(b.y, b.centre));
                wallData[id * 4 + 2] = new Vector4(b.z.x, b.z.y, b.z.z, -Vector3.Dot(b.z, b.centre));
                wallData[id * 4 + 3] = b.half;
                Vector3Int from = Vector3Int.Max(Vector3Int.FloorToInt(b.centre - b.reach - zero), Vector3Int.zero);
                Vector3Int to = Vector3Int.Min(Vector3Int.FloorToInt(b.centre + b.reach - zero), Vector3Int.one * (Cubes - 1));
                // and seen along the box's own axes: a turned one fills little of the box round it
                float Spare(Vector3 axis, float half) => half + 0.5f * (Mathf.Abs(axis.x) + Mathf.Abs(axis.y) + Mathf.Abs(axis.z));
                float sx = Spare(b.x, b.half.x), sy = Spare(b.y, b.half.y), sz = Spare(b.z, b.half.z);
                for (int k = from.z; k <= to.z; k++)
                    for (int j = from.y; j <= to.y; j++)
                        for (int i = from.x; i <= to.x; i++)
                        {
                            Vector3 off = zero + new Vector3(i + 0.5f, j + 0.5f, k + 0.5f) - b.centre;
                            if (Mathf.Abs(Vector3.Dot(off, b.x)) > sx || Mathf.Abs(Vector3.Dot(off, b.y)) > sy || Mathf.Abs(Vector3.Dot(off, b.z)) > sz) continue;
                            int cube = i + Cubes * (j + Cubes * k);
                            cubeFound.Add((cube, id));
                            cubeStart[cube + 1]++;
                        }
            }
            for (int i = 1; i < cubeStart.Length; i++) cubeStart[i] += cubeStart[i - 1];
            listCount = Mathf.Max(1, cubeFound.Count);
            if (listData.Length < listCount) listData = new int[Mathf.NextPowerOfTwo(listCount)];
            for (int i = 0; i + 1 < cubeStart.Length; i++) { cubeAt[2 * i] = cubeStart[i]; cubeAt[2 * i + 1] = cubeStart[i + 1] - cubeStart[i]; }
            foreach (var (cube, id) in cubeFound) listData[cubeStart[cube]++] = id;
        }

        // bound every frame: a shader with a buffer missing is not drawn
        void ShowWalls()
        {
            if (none16 == null) { none16 = new ComputeBuffer(4, 16); none8 = new ComputeBuffer(1, 8); none4 = new ComputeBuffer(1, 4); }
            Shader.SetGlobalBuffer("_WireWalls", walls ?? none16);
            Shader.SetGlobalBuffer("_WireWallAt", wallAt ?? none8);
            Shader.SetGlobalBuffer("_WireWallList", wallList ?? none4);
            Shader.SetGlobalTexture("_WireGiBare", bare);
            Shader.SetGlobalVector("_WireWall", wallLo);
        }

        void DropWalls()
        {
            building?.Wait();
            building = null;
            foreach (var b in new[] { walls, wallAt, wallList, none16, none8, none4 }) b?.Release();
        }
    }
}
