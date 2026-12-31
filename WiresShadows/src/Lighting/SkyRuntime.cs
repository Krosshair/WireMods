using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // The light grid as it runs: what stands round the player, the probes, the textures they are
    // baked into, and the pass that puts their light into the picture in place of the flat ambient.
    // Nothing here knows about Valheim, so the offline project runs this same file.
    internal sealed partial class SkyRuntime : IDisposable
    {
        public const int Budget = 16;  // chunks of 512 probes a frame while something changed
        const int Chunk = 8, Slices = 4, Sweeps = 8;
        // A chunk that only reads its rays back costs about a quarter of one that casts them (at this
        // many to one the frames after a change take no longer than one to one), so that many fit in
        // one chunk of the budget, and lights and weather show that much sooner.
        const int Remembered = 4;
        const int HeldSize = 24;       // bytes a probe takes for one colour (Held in WireSkyGrid.compute)

        sealed class Level
        {
            public float cell, spacing;
            public Vector3Int count, cells, lo;
            public int per, firstWord, firstProbe;
            public int Probes => count.x * count.y * count.z;
            // the world is held this many probes past them on every side: a ray's length (WireSkyGrid, Trace)
            public int pad, firstData;
            public Vector3Int data, dataLo;
        }

        public const float FinestCell = 0.25f;
        // the highest point over the player the grid holds whole, before it fades into the sky's value:
        // open air, read as the air below is (the fog is measured against it)
        public float High => 11f * levels[levels.Length - 1].spacing;
        readonly Level[] levels =
        {
            new Level { cell = FinestCell, spacing = 1f, count = new Vector3Int(32, 32, 32) },
            new Level { cell = 0.5f, spacing = 2f, count = new Vector3Int(32, 32, 32) },
            new Level { cell = 1f, spacing = 4f, count = new Vector3Int(32, 32, 32) },
            new Level { cell = 2f, spacing = 8f, count = new Vector3Int(32, 32, 32) },
        };

        readonly RenderTexture open; // which probes each cell sees (WireSkyGrid, Open)
        readonly RenderTexture bare; // the first ring's, past the pieces that have boxes
        // the baked probes per colour, room to spread them, and what was shown when a lamp came on
        readonly RenderTexture[,] volumes = new RenderTexture[3, 3];
        Vector4 size;                                           // the picture, in pixels

        // ---- what stands in the world ----
        sealed class MeshData
        {
            public ComputeBuffer verts, tris;
            public int[] first, count;          // per submesh, in triangles
            public bool ready, dead;
            public int age;                     // which model came first
            public int waiting = 2;
            public byte[] vb, ib;
            public readonly Dictionary<(int sub, bool cut, Material material, bool boxed), Batch> batches = new Dictionary<(int, bool, Material, bool), Batch>();
        }
        sealed class Batch { public MeshData mesh; public int sub, age; public float cover; public bool rock, boxed; public Material material; public readonly List<Instance> instances = new List<Instance>(); public readonly List<Matrix4x4> inside = new List<Matrix4x4>(); }
        sealed class Instance { public Matrix4x4 matrix; public Bounds bounds; public Batch batch; public int at; public Patch patch; public int spot; public bool yours; }
        // What stands in the world by where it stands, so filling a box only looks at what is near it.
        // The bounds hold everything in the patch, however far it reaches out of it.
        sealed class Patch { public (int, int) key; public Bounds bounds; public readonly List<Instance> instances = new List<Instance>(); }
        const float PatchSize = 16f;
        readonly Dictionary<(int, int), Patch> patches = new Dictionary<(int, int), Patch>();
        int models;                     // read so far

        void Place(Instance i)
        {
            Vector3 c = i.bounds.center;
            var key = (Mathf.FloorToInt(c.x / PatchSize), Mathf.FloorToInt(c.z / PatchSize));
            if (!patches.TryGetValue(key, out Patch p)) patches[key] = p = new Patch { key = key, bounds = i.bounds };
            else p.bounds.Encapsulate(i.bounds);
            i.patch = p;
            i.spot = p.instances.Count;
            p.instances.Add(i);
        }

        void Unplace(Instance i)
        {
            var list = i.patch.instances;
            var last = list[list.Count - 1];
            list[i.spot] = last;
            last.spot = i.spot;
            list.RemoveAt(list.Count - 1);
            if (list.Count == 0) patches.Remove(i.patch.key);
            i.patch = null;
        }

        internal sealed class Thing { internal readonly List<object> instances = new List<object>(); internal int Signature; internal BoxShape[] boxes; }

        readonly Dictionary<Mesh, MeshData> meshes = new Dictionary<Mesh, MeshData>();
        readonly Dictionary<Material, float> covers = new Dictionary<Material, float>();
        readonly Dictionary<Material, uint> colours = new Dictionary<Material, uint>();

        // ---- what lights it ----
        readonly ComputeBuffer paint, direct;
        ComputeBuffer lights, tints;
        ComputeBuffer maps;                   // 2 a light: its shadow cube, tier -1 for none
        Texture noMap;
        // the four sizes of cached shadow cubes, asked at each use as they are swapped for bigger ones
        public Func<int, Texture> MapPool;
        readonly ComputeBuffer hits;          // what each probe's rays hit
        // the colour of the leaves or panes round each probe, and what each kept ray's way was left with
        readonly ComputeBuffer passColour, hitTint;

        // the lights that move: their own light at the probes, what that bounces, and the boxes
        // (first probe, size) it was last worked out in
        readonly ComputeBuffer movedLight, movedBounce, flashLight, flashBounce;
        ComputeBuffer movedLights, movedJobs;
        List<Vector3Int>[] movedBoxes = { new List<Vector3Int>(), new List<Vector3Int>() }, movedWas = { new List<Vector3Int>(), new List<Vector3Int>() };
        readonly List<Vector4> movers = new List<Vector4>(), unshadowed = new List<Vector4>();
        int moversHash, moversShown;
        bool shifted;
        // The windows have moved: rays may have ended at their old edges, so chunks are traced again from where
        // they now are. The turns each still has to take, and how many chunks have any.
        int[] stale;
        int staleLeft;
        float movedAt;
        // Filling cells is work for both processors, so it is shared out over frames by columns of
        // probes. A column asked for again before its turn is only widened, never queued twice.
        const int Tile = 16;
        const int FillAFrame = Tile * 32 * Tile;    // probes: a column as tall as the fine window
        readonly Dictionary<(int level, int x, int z), (Vector3Int lo, Vector3Int hi, bool changed)> fills = new Dictionary<(int, int, int), (Vector3Int, Vector3Int, bool)>();
        readonly Queue<(int level, int x, int z)> fillOrder = new Queue<(int, int, int)>();
        bool jumped;                    // the window holds nothing yet: no probe is solved until it's filled
        int[] retrace;                  // passes left that must cast a chunk's rays anew
        int[] turns;                    // a far ring's chunk: turns that have come round to it
        bool show;
        // What the sun and sky are now, and as they were when the texture was last made. The probes hold
        // what comes of a sun and a sky of one, so a new colour, a cloud or the evening only makes the
        // texture again; the rays are read again only once the sun has turned.
        Color ambientNow, sunNow, skyShown, sunShown;

        // the share of the sun that gets past the clouds here, for the bounced light; read back
        // without waiting, and asked for again once they have drifted a metre or the player has moved
        float cloudNow = 1f;
        ComputeBuffer cloudSeen;
        bool cloudAsked;
        Vector4 cloudDrift;
        Vector3Int cloudSpot;

        void Clouds(Vector3 player)
        {
            Vector4 centre = Shader.GetGlobalVector(Id.CloudCentre);
            if (centre.w == 0f) { cloudNow = 1f; return; }
            Vector4 drift = Shader.GetGlobalVector(Id.CloudOffset);
            Vector3Int spot = Vector3Int.FloorToInt(player / 4f);
            // 2500: metres the clouds move per unit of Valheim's drift
            if (cloudAsked || (spot == cloudSpot && ((Vector2)new Vector2(drift.x - cloudDrift.x, drift.z - cloudDrift.z)).magnitude * 2500f < 1f)) return;
            cloudAsked = true;
            cloudDrift = drift;
            cloudSpot = spot;
            if (cloudSeen == null) cloudSeen = new ComputeBuffer(64, 4);
            int k = kClouds;
            foreach (int name in Id.CloudTextures)
                grid.SetTexture(k, name, Shader.GetGlobalTexture(name));
            foreach (int name in Id.CloudVectors)
                grid.SetVector(name, Shader.GetGlobalVector(name));
            grid.SetVector(Id.ToSun, toSunNow);
            grid.SetVector(Id.CloudAt, player);
            grid.SetBuffer(k, Id.CloudSeen, cloudSeen);
            grid.Dispatch(k, 1, 1, 1);
            AsyncGPUReadback.Request(cloudSeen, r =>
            {
                cloudAsked = false;
                if (disposed || r.hasError) return;
                float sum = 0f;
                foreach (float share in r.GetData<float>()) sum += share;
                cloudNow = sum / 64f;
            });
        }
        Vector3 toSunNow = Vector3.up, toSunLit;
        float squareRead;
        int lightCount, lightsNow, lightsLit;
        // the turn of the sun that moves a shadow by one probe across half the window (1 m in 32 m)
        static readonly float SunStep = Mathf.Cos(Mathf.Atan2(1f, 32f));

        readonly ComputeShader grid, filler;
        readonly int kOpen, kPlace, kLight, kProbes, kCopyBack, kBake, kSpread, kMoveClear, kMoveBounce, kClouds, kClear, kEmpty, kSolid, kGround, kLeaf;

        // the shaders' names, looked up once: these are set many times a frame
        static class Id
        {
            static int Of(string name) => Shader.PropertyToID(name);
            static int[] Of(params string[] names) => Array.ConvertAll(names, Shader.PropertyToID);
            public static readonly int Lo = Of("_Lo"), Span = Of("_Span"), Size = Of("_Size"), First = Of("_First"), Cell = Of("_Cell"), Total = Of("_Total"), Base = Of("_Base"),
                Cells = Of("_Cells"), Density = Of("_Density"), Tint = Of("_Tint"), Paint = Of("_Paint"), Per = Of("_Per"), PaintFirst = Of("_PaintFirst"), PaintSize = Of("_PaintSize"), Tints = Of("_Tints"), Heights = Of("_Heights"),
                Verts = Of("_Verts"), Tris = Of("_Tris"), Matrices = Of("_Matrices"), List = Of("_List"), TriFirst = Of("_TriFirst"), TriCount = Of("_TriCount"), VertFirst = Of("_VertFirst"), Cover = Of("_Cover"), Colour = Of("_Colour"), Kind = Of("_Kind"),
                CellLo = Of("_CellLo"), CellSize = Of("_CellSize"), ProbeLo = Of("_ProbeLo"), ProbeCount = Of("_ProbeCount"), Voxels = Of("_Voxels"), Leaves = Of("_Leaves"), Spot = Of("_Spot"), SpotOut = Of("_SpotOut"),
                Lights = Of("_Lights"), LightCount = Of("_LightCount"), Maps = Of("_Maps"), Mapped = Of("_Mapped"), InverseSquare = Of("_WireInverseSquare"), Ambient = Of("_Ambient"), Sun = Of("_Sun"), SunUp = Of("_SunUp"), SunOnly = Of("_SunOnly"), ToSun = Of("_ToSun"), Water = Of("_Water"),
                Level = Of("_Level"), Jobs = Of("_Jobs"), JobList = Of("_JobList"), Slice = Of("_Slice"), Fresh = Of("_Fresh"), Cached = Of("_Cached"), In = Of("_In"), Out = Of("_Out"), Hits = Of("_Hits"), HitTint = Of("_HitTint"), Parts = Of("_Parts"), Direct = Of("_Direct"), DirectOut = Of("_DirectOut"),
                Moved = Of("_Moved"), Moving = Of("_Moving"), MovedLight = Of("_MovedLight"), MovedOut = Of("_MovedOut"), Struck = Of("_Struck"), FlashBounce = Of("_FlashBounce"), FlashNow = Of("_FlashNow"), BakeSize = Of("_BakeSize"), BakeLo = Of("_BakeLo"), BakeSpan = Of("_BakeSpan"),
                Open = Of("_Open"), OpenBare = Of("_OpenBare"), Sees = Of("_Sees"), Part = Of("_Part"), PartLo = Of("_PartLo"), PartHi = Of("_PartHi"), BoxLo = Of("_BoxLo"), Reach = Of("_Reach"), ReachOut = Of("_ReachOut"), Near = Of("_Near"), Live = Of("_Live"), CloudCentre = Of("_WireCloudCentre"), CloudOffset = Of("_CloudOffset"), CloudAt = Of("_CloudAt"), CloudSeen = Of("_CloudSeen");
            public static readonly int[] Pool = Of("_Pool0", "_Pool1", "_Pool2", "_Pool3"), Pools = Of("_WireGiPool0", "_WireGiPool1", "_WireGiPool2", "_WireGiPool3"), BakeTo = Of("_BakeR", "_BakeG", "_BakeB"), Baked = Of("_BakedR", "_BakedG", "_BakedB"), Held = Of("_HeldR", "_HeldG", "_HeldB"),
                CloudTextures = Of("_WireCloudTex", "_WireCloudRainTex", "_WireCloudRefractTex"),
                CloudVectors = Of("_WireCloudCentre", "_WireCloudRadii", "_WireCloudClear", "_WireCloudRain", "_WireCloudRefract", "_CloudOffset", "_Time");
        }

        readonly int[] three = new int[3];
        void Set(ComputeShader to, int id, Vector3Int v) { three[0] = v.x; three[1] = v.y; three[2] = v.z; to.SetInts(id, three); }
        readonly Material apply;
        public delegate void GroundRow(float[] heights, uint[] tints, int at, int count, int first, float cell, float z);
        readonly GroundRow ground;
        // A column's ground is the same for every box of probes stacked over it, so it's kept per tile of
        // each level's window until the ground changes: 3 tiles reach across a window of 2.
        sealed class Columns { public (int, int, int, int) of; public int ground = -1; public float[] heights = new float[0]; public uint[] tints = new uint[0]; }
        const int Across = 5; // tiles the widest ring's world can reach across
        readonly Columns[] kept = new Columns[4 * Across * Across];
        int groundNow;
        public void GroundMoved() => groundNow++;
        readonly ComputeBuffer voxels, leaves, probes, spare, seen, jobs;
        readonly ComputeBuffer spots;         // where each probe stands, worked out when what's round it changes
        readonly ComputeBuffer reach, near;   // the lamps that reach each probe, and those round each block
        ComputeBuffer live;                   // what each lamp shines now
        ComputeBuffer matrices, order, heights;
        bool disposed, placed;
        Vector3 centre;

        readonly List<(int level, Vector3Int offset)> chunks = new List<(int, Vector3Int)>();
        readonly Queue<(int level, Vector3Int lo, Vector3Int span, bool fresh, int slice, bool lit)> entered = new Queue<(int, Vector3Int, Vector3Int, bool, int, bool)>();
        // the ray sets a strip that came in is still to be traced with: its first set stands in for
        // them, so they come a frame after another and not all in the frame the window moved
        readonly Queue<(int level, Vector3Int lo, Vector3Int span, int slice)> later = new Queue<(int, Vector3Int, Vector3Int, int)>();
        int lastMoved;                  // the ring that moved last: one a frame, in turn
        // the probes whose own light is worked out again as a strip comes in: its own and those that
        // look into it for a place to stand
        readonly List<Vector3Int>[] edges = { new List<Vector3Int>(), new List<Vector3Int>(), new List<Vector3Int>(), new List<Vector3Int>() };
        const int Look = 2;             // Where in WireSkyGrid.compute looks 6 cells far, 4 to a probe
        // what changed since the last fill, a box per patch of ground the changes are on
        readonly Dictionary<Vector2Int, Bounds> dirty = new Dictionary<Vector2Int, Bounds>();
        // passes each chunk is still owed, whether its sun and point lights are to be read again, and
        // the ray set it is at
        int cursor, owing;
        int wide;                       // chunk passes left of the last change that touched them all
        int[] owe, turn;
        byte[] relit; // 1: the sun turned; 2: lamps or the world too
        // how far round a changed light the chunks are worked again, in its ranges
        const float Reach = 1f;
        // chunks round what has just changed: they go before the rest of the window, all four ray
        // sets in turn, so the change shows at once and the rounds after carry its bounce on
        readonly Queue<(Vector3Int at, int slice, bool trace)> soon = new Queue<(Vector3Int, int, bool)>();
        readonly HashSet<(Vector3Int, int, bool)> waiting = new HashSet<(Vector3Int, int, bool)>();
        Dictionary<int, Vector4> shining = new Dictionary<int, Vector4>(), shone = new Dictionary<int, Vector4>();

        public bool Idle => WallsIdle && staleLeft == 0 && later.Count == 0 && fillOrder.Count == 0 && entered.Count == 0 && soon.Count == 0 && owing == 0 && dirty.Count == 0;

        public SkyRuntime(ComputeShader grid, ComputeShader filler, Shader apply, GroundRow ground)
        {
            this.grid = grid;
            this.filler = filler;
            this.apply = new Material(apply);
            kPlace = grid.FindKernel("Place"); kLight = grid.FindKernel("Light"); kProbes = grid.FindKernel("Probes"); kCopyBack = grid.FindKernel("CopyBack");
            kBake = grid.FindKernel("Bake"); kSpread = grid.FindKernel("Spread"); kMoveClear = grid.FindKernel("MoveClear"); kMoveBounce = grid.FindKernel("MoveBounce"); kOpen = grid.FindKernel("Open");
            kClouds = grid.FindKernel("Clouds");
            kClear = filler.FindKernel("Clear"); kEmpty = filler.FindKernel("Empty"); kSolid = filler.FindKernel("Solid"); kGround = filler.FindKernel("Ground"); kLeaf = filler.FindKernel("Leaf");
            this.ground = ground;
            int words = 0, total = 0, held = 0;
            foreach (var l in levels)
            {
                l.per = Mathf.RoundToInt(l.spacing / l.cell);
                // (the coarsest has nothing coarser to hand the sun's longer way on to)
                l.pad = Mathf.CeilToInt((l == levels[levels.Length - 1] ? RayLength : RayFar) / l.spacing);
                l.data = l.count + Vector3Int.one * (2 * l.pad);
                l.cells = l.data * l.per;
                l.firstWord = words;
                l.firstProbe = total;
                l.firstData = held;
                words += (l.cells.x * l.cells.y * l.cells.z + 15) / 16;
                total += l.Probes;
                held += l.data.x * l.data.y * l.data.z;
            }
            voxels = new ComputeBuffer(words, 4);
            leaves = new ComputeBuffer(held, 4);
            probes = new ComputeBuffer(total * 3, HeldSize);
            spare = new ComputeBuffer(total * 3, HeldSize);
            direct = new ComputeBuffer(total * 3, 16);
            seen = new ComputeBuffer(total * 3 * (Slices + 1), HeldSize);
            // cleared: probes read their neighbours' here, and new buffers hold whatever the memory last did
            var none = new Stored[total];
            for (int i = 0; i < 3 * (Slices + 1); i++) seen.SetData(none, 0, i * total, total);
            paint = new ComputeBuffer(held, 4);
            paint.SetData(new uint[held]);
            lights = new ComputeBuffer(2, 16);
            reach = new ComputeBuffer(total, 4);
            reach.SetData(new uint[total]);
            near = new ComputeBuffer(nearData.Length, 4);
            near.SetData(nearData);
            live = new ComputeBuffer(1, 16);
            movedLights = new ComputeBuffer(2, 16);
            maps = new ComputeBuffer(2, 16);
            noMap = new CubemapArray(1, 1, TextureFormat.RFloat, false, true);
            movedJobs = new ComputeBuffer(64, 12);
            movedLight = new ComputeBuffer(total * 3, 16);
            movedBounce = new ComputeBuffer(total * 3, 16);
            movedLight.SetData(new Vector4[total * 3]);
            movedBounce.SetData(new Vector4[total * 3]);
            flashLight = new ComputeBuffer(total * 3, 16);
            flashBounce = new ComputeBuffer(total * 3, 16);
            flashBounce.SetData(new Vector4[total * 3]);
            hits = new ComputeBuffer(total * 128, 4);
            passColour = new ComputeBuffer(held, 4);
            passColour.SetData(new uint[held]);
            hitTint = new ComputeBuffer(total * 32, 4); // a byte a ray
            var white = new uint[total];
            for (int i = 0; i < white.Length; i++) white[i] = uint.MaxValue;
            for (int i = 0; i < 32; i++) hitTint.SetData(white, 0, i * total, total);
            spots = new ComputeBuffer(total, 4);
            spots.SetData(new uint[total]);
            voxels.SetData(new uint[words]);
            leaves.SetData(new uint[held]);
            direct.SetData(new Vector4[total * 3]);
            for (int i = levels.Length - 1; i >= 0; i--)
                for (int z = 0; z < levels[i].count.z; z += Chunk)
                    for (int y = 0; y < levels[i].count.y; y += Chunk)
                        for (int x = 0; x < levels[i].count.x; x += Chunk)
                            chunks.Add((i, new Vector3Int(x, y, z)));
            owe = new int[chunks.Count];
            rushed = new int[chunks.Count];
            retrace = new int[chunks.Count];
            turns = new int[chunks.Count];
            stale = new int[chunks.Count];
            turn = new int[chunks.Count];
            relit = new byte[chunks.Count];
            jobs = new ComputeBuffer(chunks.Count * 4, 12);
            var across = levels[0].count;
            for (int i = 0; i < 3; i++)
                for (int c = 0; c < 3; c++)
                {
                    volumes[i, c] = new RenderTexture(across.x, across.y, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                    { dimension = TextureDimension.Tex3D, volumeDepth = across.z * levels.Length, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                    volumes[i, c].Create();
                }
            var cube = levels[0].count * levels[0].per; // the cells among the probes: every ring has as many
            open = new RenderTexture(new RenderTextureDescriptor(cube.x, cube.y, UnityEngine.Experimental.Rendering.GraphicsFormat.R8_UInt, 0)
                { dimension = TextureDimension.Tex3D, volumeDepth = cube.z * levels.Length, enableRandomWrite = true })
            { filterMode = FilterMode.Point };
            open.Create();
            bare = new RenderTexture(new RenderTextureDescriptor(cube.x, cube.y, UnityEngine.Experimental.Rendering.GraphicsFormat.R8_UInt, 0)
                { dimension = TextureDimension.Tex3D, volumeDepth = cube.z, enableRandomWrite = true })
            { filterMode = FilterMode.Point };
            bare.Create();
        }

        public void Dispose()
        {
            cloudSeen?.Release();
            if (disposed) return;
            disposed = true;
            foreach (var m in meshes.Values) { m.dead = true; m.verts?.Release(); m.tris?.Release(); }
            meshes.Clear();
            patches.Clear();
            foreach (var b in new[] { reach, near, live, voxels, leaves, probes, spare, seen, jobs, spots, matrices, order, heights, paint, direct, lights, tints, hits, passColour, hitTint, movedLight, movedBounce, flashLight, flashBounce, movedLights, movedJobs, maps }) b?.Release();
            Destroy(noMap);
            foreach (var t in volumes) if (t) { t.Release(); Destroy(t); }
            if (open) { open.Release(); Destroy(open); }
            if (bare) { bare.Release(); Destroy(bare); }
            DropWalls();
            Destroy(apply);
            DropShine();
        }

        void DropShine() { if (shine) { shine.Release(); Destroy(shine); } }

        static void Destroy(UnityEngine.Object o)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o);
        }

        RenderTexture shine; // what the reflections are multiplied by, written by the light pass

        // ---- things ----
        // natural: a tree, bush or rock rather than a building piece, so cut-out parts are leaves
        // boxes: a building piece's colliders, if they are all boxes; surfaces test the light against them
        public Thing Add(IReadOnlyList<MeshRenderer> renderers, bool natural, BoxShape[] boxes = null, bool yours = false)
        {
            var thing = new Thing { Signature = Signature(renderers) };
            bool hasBoxes = boxes != null && boxes.Length > 0;
            if (hasBoxes) BoxesCame(thing, boxes);
            foreach (var r in renderers)
            {
                var filter = r.GetComponent<MeshFilter>();
                var mesh = filter ? filter.sharedMesh : null;
                if (!mesh) continue;
                var data = DataOf(mesh);
                if (data == null) continue;
                var materials = r.sharedMaterials;
                for (int sub = 0; sub < Mathf.Min(materials.Length, mesh.subMeshCount); sub++)
                {
                    var m = materials[sub];
                    // past 2500 Unity draws see-through. Glass (crystal walls, a lantern's panes) blocks nothing
                    // and gives what passes its colour; water and waterfalls let through only their own colour;
                    // tar and what fills a crate stay solid; the rest (the traders' bubbles) does nothing
                    bool clear = m && m.renderQueue > 2500;
                    bool pane = clear && !natural && m.shader.name == "Standard";
                    bool falls = clear && m.name.StartsWith("waterflow");
                    bool water = falls || clear && m.shader.name == "Custom/Water";
                    bool solid = clear && (m.shader.name == "Custom/Tar" || m.name.StartsWith("Crate_Content"));
                    if (!m || (clear && !pane && !water && !solid) || mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    bool cut = !water && !solid && natural && m.mainTexture && (m.shader.name == "Custom/Vegetation" || m.renderQueue >= 2450 || m.IsKeywordEnabled("_ALPHATEST_ON"));
                    float cover = pane ? 0.5f : water ? 1f : cut ? Cover(m) : 0f; // a pane is drawn with both its faces
                    cut |= pane || water;
                    if (water && !colours.ContainsKey(m)) colours[m] = Pack(m.GetColor(falls ? "_Color" : "_ColorTop"));
                    ReadColour(m);
                    if (!data.batches.TryGetValue((sub, cut, m, hasBoxes), out var batch))
                        data.batches[(sub, cut, m, hasBoxes)] = batch = new Batch { mesh = data, sub = sub, cover = cover, material = m, boxed = hasBoxes, rock = m.shader.name == "Custom/StaticRock", age = data.batches.Count };
                    // from the transform: a renderer just created still says where it was made
                    var matrix = r.transform.localToWorldMatrix;
                    var instance = new Instance { matrix = matrix, bounds = Around(matrix, mesh.bounds), batch = batch, at = batch.instances.Count, yours = yours };
                    batch.instances.Add(instance);
                    Place(instance);
                    thing.instances.Add(instance);
                    if (data.ready) Came(instance.bounds, yours);
                }
            }
            return thing;
        }

        static Bounds Around(Matrix4x4 m, Bounds b)
        {
            Vector3 e = b.extents, reach = Vector3.zero;
            for (int i = 0; i < 3; i++) reach[i] = Mathf.Abs(m[i, 0]) * e.x + Mathf.Abs(m[i, 1]) * e.y + Mathf.Abs(m[i, 2]) * e.z;
            return new Bounds(m.MultiplyPoint3x4(b.center), reach * 2f);
        }

        public void Remove(Thing thing, bool yours = false)
        {
            if (disposed || thing == null) return;
            BoxesWent(thing);
            foreach (Instance i in thing.instances)
            {
                var list = i.batch.instances;
                if (i.at >= list.Count || list[i.at] != i) continue; // its mesh was forgotten
                var last = list[list.Count - 1];
                list[i.at] = last;
                last.at = i.at;
                list.RemoveAt(list.Count - 1);
                Unplace(i);
                if (i.batch.mesh.ready) Came(i.bounds, yours);
            }
            thing.instances.Clear();
        }

        public static int Signature(IReadOnlyList<MeshRenderer> renderers)
        {
            unchecked
            {
                int h = 17;
                foreach (var r in renderers)
                {
                    var f = r.GetComponent<MeshFilter>();
                    h = h * 31 + (f && f.sharedMesh ? f.sharedMesh.GetInstanceID() : 0);
                    h = h * 31 + r.transform.localToWorldMatrix.GetHashCode();
                }
                return h;
            }
        }

        // a mesh whose contents changed is read again the next time something with it is added
        public void Forget(Mesh mesh)
        {
            if (disposed || !mesh || !meshes.TryGetValue(mesh, out var data)) return;
            foreach (var batch in data.batches.Values)
            {
                foreach (var i in batch.instances) { Dirty(i.bounds); Unplace(i); }
                batch.instances.Clear();
            }
            data.dead = true;
            data.verts?.Release();
            data.tris?.Release();
            meshes.Remove(mesh);
        }

        // Valheim's meshes mostly can't be read from memory, so they're read back off the graphics
        // card, once each; what uses one shows up when it arrives.
        // where a model's vertex positions and triangles already lie in memory
        public struct Geometry
        {
            public byte[] Vertices, Indices;
            public int VertexAt, Stride, IndexAt; // the first position, between them, the first index
        }
        public delegate bool Held(Mesh mesh, out Geometry shape);
        public Held Shared;                       // the models batching has read, if any

        MeshData DataOf(Mesh mesh)
        {
            if (meshes.TryGetValue(mesh, out var data)) return data;
            if (mesh.vertexCount == 0 || !mesh.HasVertexAttribute(VertexAttribute.Position)) return null;
            var format = mesh.GetVertexAttributeFormat(VertexAttribute.Position);
            if (format != VertexAttributeFormat.Float32 && format != VertexAttributeFormat.Float16) return null;
            if (Shared != null && Shared(mesh, out Geometry shape))
            {
                data = new MeshData { age = models++ };
                meshes[mesh] = data;
                Build(mesh, data, shape);
                return data;
            }
            int stream = mesh.GetVertexAttributeStream(VertexAttribute.Position);
            GraphicsBuffer vb = mesh.GetVertexBuffer(stream), ib = mesh.GetIndexBuffer();
            if (vb == null || ib == null) { vb?.Dispose(); ib?.Dispose(); return null; }
            data = new MeshData { age = models++ };
            meshes[mesh] = data;
            AsyncGPUReadback.Request(vb, r => Arrived(mesh, data, vb, r, true));
            AsyncGPUReadback.Request(ib, r => Arrived(mesh, data, ib, r, false));
            return data;
        }

        void Arrived(Mesh mesh, MeshData data, GraphicsBuffer buffer, AsyncGPUReadbackRequest r, bool vertices)
        {
            buffer.Dispose();
            if (data.dead || !mesh) return;
            if (r.hasError) { data.dead = true; return; }
            if (vertices) data.vb = r.GetData<byte>().ToArray(); else data.ib = r.GetData<byte>().ToArray();
            if (--data.waiting != 0) return;

            int stream = mesh.GetVertexAttributeStream(VertexAttribute.Position);
            Build(mesh, data, new Geometry
            {
                Vertices = data.vb, VertexAt = mesh.GetVertexAttributeOffset(VertexAttribute.Position),
                Stride = mesh.GetVertexBufferStride(stream), Indices = data.ib
            });
        }

        // Unpacking a big model takes milliseconds, so it's done off the main thread. There its bytes are only copied
        // (those handed over by Shared are batching's own) and, once unpacked, uploaded. A thread of its own: on the
        // pool it would hold up the ground's Parallel.For, which the main thread waits for.
        readonly ConcurrentQueue<Action> toUnpack = new ConcurrentQueue<Action>();
        readonly ConcurrentQueue<(MeshData data, Vector3[] verts, Vector3Int[] tris)> unpacked =
            new ConcurrentQueue<(MeshData, Vector3[], Vector3Int[])>();
        Task unpacker;

        void Unpacking()
        {
            if (unpacker != null && !unpacker.IsCompleted) return;
            unpacker?.GetAwaiter().GetResult(); // (a fault is thrown here, not lost)
            unpacker = Task.Factory.StartNew(() => { while (toUnpack.TryDequeue(out var one)) one(); }, TaskCreationOptions.LongRunning);
        }


        void Build(Mesh mesh, MeshData data, Geometry shape)
        {
            int vertices = mesh.vertexCount, stride = shape.Stride, total = 0, end = 0;
            bool half = mesh.GetVertexAttributeFormat(VertexAttribute.Position) == VertexAttributeFormat.Float16;
            bool wide = mesh.indexFormat == IndexFormat.UInt32;
            var parts = new SubMeshDescriptor[mesh.subMeshCount];
            data.first = new int[parts.Length];
            data.count = new int[parts.Length];
            for (int s = 0; s < parts.Length; s++)
            {
                parts[s] = mesh.GetSubMesh(s);
                data.first[s] = total;
                if (parts[s].topology != MeshTopology.Triangles) continue;
                total += data.count[s] = parts[s].indexCount / 3;
                end = Mathf.Max(end, parts[s].indexStart + parts[s].indexCount);
            }
            data.vb = data.ib = null;
            if (total == 0) { data.dead = true; return; }
            var v = new byte[(vertices - 1) * stride + (half ? 6 : 12)];
            Buffer.BlockCopy(shape.Vertices, shape.VertexAt, v, 0, v.Length);
            var indices = new byte[end * (wide ? 4 : 2)];
            Buffer.BlockCopy(shape.Indices, shape.IndexAt, indices, 0, indices.Length);
            toUnpack.Enqueue(() =>
            {
                var (verts, tris) = Unpack(v, stride, half, indices, wide, parts, total);
                unpacked.Enqueue((data, verts, tris));
            });
            Unpacking();
        }

        static (Vector3[], Vector3Int[]) Unpack(byte[] v, int stride, bool half, byte[] indices, bool wide, SubMeshDescriptor[] parts, int total)
        {
            var verts = new Vector3[(v.Length - (half ? 6 : 12)) / stride + 1];
            for (int i = 0; i < verts.Length; i++)
            {
                int at = i * stride;
                verts[i] = half
                    ? new Vector3(Mathf.HalfToFloat(BitConverter.ToUInt16(v, at)), Mathf.HalfToFloat(BitConverter.ToUInt16(v, at + 2)), Mathf.HalfToFloat(BitConverter.ToUInt16(v, at + 4)))
                    : new Vector3(BitConverter.ToSingle(v, at), BitConverter.ToSingle(v, at + 4), BitConverter.ToSingle(v, at + 8));
            }
            var tris = new Vector3Int[total];
            int n = 0;
            foreach (var part in parts)
            {
                if (part.topology != MeshTopology.Triangles) continue;
                for (int i = part.indexStart; i + 2 < part.indexStart + part.indexCount; i += 3)
                {
                    int Index(int k) => (wide ? (int)BitConverter.ToUInt32(indices, k * 4) : BitConverter.ToUInt16(indices, k * 2)) + part.baseVertex;
                    tris[n++] = new Vector3Int(Index(i), Index(i + 1), Index(i + 2));
                }
            }
            return (verts, tris);
        }

        void Unpacked()
        {
            if (!toUnpack.IsEmpty) Unpacking(); // (one queued as the thread was ending)
            while (unpacked.TryDequeue(out var done))
            {
                var (data, verts, tris) = done;
                if (data.dead) continue;
                data.verts = new ComputeBuffer(verts.Length, 12);
                data.verts.SetData(verts);
                data.tris = new ComputeBuffer(tris.Length, 12);
                data.tris.SetData(tris);
                data.ready = true;
                foreach (var batch in data.batches.Values)
                    foreach (var instance in batch.instances) Came(instance.bounds, instance.yours);
            }
        }

        // The share of a material's texture that isn't cut away, as the grid wants it: 0 for solid. The
        // card is asked for the texture without waiting for it; until it answers this is -1 and what
        // uses the material is left out of the grid, then drawn in.
        float Cover(Material m)
        {
            if (covers.TryGetValue(m, out var c)) return c;
            var t = m.mainTexture; // (only asked for a material that has one, under whatever name)
            var target = RenderTexture.GetTemporary(t.width, t.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Graphics.Blit(t, target);
            float cut = m.HasProperty("_Cutoff") ? m.GetFloat("_Cutoff") : 0.5f;
            covers[m] = -1f;
            AsyncGPUReadback.Request(target, 0, TextureFormat.RGBA32, r =>
            {
                RenderTexture.ReleaseTemporary(target);
                if (disposed || !m) return;
                float share = 0f;
                if (!r.hasError)
                {
                    var texels = r.GetData<Color32>();
                    int opaque = 0;
                    foreach (var p in texels) if (p.a >= cut * 255f) opaque++;
                    share = (float)opaque / texels.Length;
                    if (share >= 1f) share = 0f; // nothing cut away
                }
                covers[m] = share;
                foreach (var data in meshes.Values)
                    foreach (var batch in data.batches.Values)
                        if (batch.material == m && batch.cover < 0f)
                        {
                            batch.cover = share;
                            if (data.ready)
                                foreach (var i in batch.instances) Dirty(i.bounds);
                        }
            });
            return covers[m];
        }

        // a material's mean colour: its texture (cut-away parts left out) times its tint. Mid grey
        // until it arrives, then what uses it is drawn in again.
        void ReadColour(Material m)
        {
            if (colours.ContainsKey(m)) return;
            var tint = m.HasProperty("_Color") ? m.color.linear : Color.white;
            var t = m.HasProperty("_MainTex") ? m.mainTexture : null; // (water has none, and asking logs an error)
            if (!t) { colours[m] = Pack(tint.gamma); return; }
            colours[m] = Pack(new Color32(128, 128, 128, 255));
            var target = RenderTexture.GetTemporary(32, 32, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Graphics.Blit(t, target);
            AsyncGPUReadback.Request(target, 0, TextureFormat.RGBAFloat, r =>
            {
                RenderTexture.ReleaseTemporary(target);
                if (disposed || r.hasError || !m) return;
                Vector3 sum = Vector3.zero;
                float weight = 0f;
                foreach (var p in r.GetData<Color>()) { sum += new Vector3(p.r, p.g, p.b) * p.a; weight += p.a; }
                if (weight <= 0f) return;
                colours[m] = Pack((new Color(sum.x / weight, sum.y / weight, sum.z / weight) * tint).gamma);
                foreach (var data in meshes.Values)
                    if (data.ready)
                        foreach (var batch in data.batches.Values)
                            if (batch.material == m)
                                foreach (var i in batch.instances) Dirty(i.bounds);
            });
        }

        // never 0, which means nothing is there yet
        public static uint Pack(Color32 c) => (uint)(c.r | c.g << 8 | c.b << 16) | 0xff000000u;

        // ---- the light ----
        // What lights the world just now. points holds two per light: position and range, then its
        // colour (linear). shadows holds two per light too: where its shadow cube was drawn from and one
        // over its range; then its cube, tier (-1: none) and how often it has been drawn.
        // The probes are lit again only when something changed enough to show.
        // The lamps' colours this frame, one for each light Lighting was given. The probes hold what
        // the lamps gave at the colours they were lit with; the texture takes it at these (WireSkyGrid,
        // Now). Only the two finest rings: further off a flicker doesn't show.
        const int LiveRings = 2, Near = 32, Blocks = 5;
        readonly uint[] nearData = new uint[LiveRings * Blocks * Blocks * Blocks * (Near + 1)];
        readonly List<Vector4> lampsAt = new List<Vector4>(), liveNow = new List<Vector4>();
        readonly float[] nearFar = new float[LiveRings * Blocks * Blocks * Blocks * Near]; // how far each listed lamp is
        (int, Vector3Int, Vector3Int) nearOf;
        int lampsSet;
        bool flickered, lightsStale;

        public void Live(List<Vector4> now)
        {
            if (now.Count != lightCount || lightCount == 0) return;
            bool same = now.Count == liveNow.Count;
            for (int i = 0; same && i < now.Count; i++) same = now[i] == liveNow[i];
            if (same) return;
            liveNow.Clear();
            liveNow.AddRange(now);
            live.SetData(liveNow);
            flickered = true;
        }

        // the lamps round each block of probes, worked out again as lamps or the window change
        void NearLamps()
        {
            Vector3Int Block(Vector3Int q) => new Vector3Int(q.x - Wrap(q.x, Chunk), q.y - Wrap(q.y, Chunk), q.z - Wrap(q.z, Chunk)) / Chunk;
            var of = (lampsSet, Block(levels[0].lo), Block(levels[1].lo));
            if (of.Equals(nearOf)) return;
            nearOf = of;
            // lamp by lamp into the blocks within twice its range (past its range for what is thrown
            // back), so it costs the same few microseconds however far the window is from them
            for (int ring = 0; ring < LiveRings; ring++)
            {
                float side = Chunk * levels[ring].spacing;
                Vector3Int first = Block(levels[ring].lo);
                int top = ring * Blocks * Blocks * Blocks;
                for (int i = 0; i < Blocks * Blocks * Blocks; i++) nearData[(top + i) * (Near + 1)] = 0;
                for (int n = 0; n < lightCount; n++)
                {
                    Vector4 l = lampsAt[n * 2];
                    float reach = 2f * l.w;
                    int x0 = Mathf.Max(0, Mathf.FloorToInt((l.x - reach) / side) - first.x), x1 = Mathf.Min(Blocks - 1, Mathf.FloorToInt((l.x + reach) / side) - first.x);
                    int y0 = Mathf.Max(0, Mathf.FloorToInt((l.y - reach) / side) - first.y), y1 = Mathf.Min(Blocks - 1, Mathf.FloorToInt((l.y + reach) / side) - first.y);
                    int z0 = Mathf.Max(0, Mathf.FloorToInt((l.z - reach) / side) - first.z), z1 = Mathf.Min(Blocks - 1, Mathf.FloorToInt((l.z + reach) / side) - first.z);
                    for (int z = z0; z <= z1; z++)
                        for (int y = y0; y <= y1; y++)
                            for (int x = x0; x <= x1; x++)
                            {
                                // two at a time: Mathf.Max of three makes a new array every call
                                float dx = Mathf.Max(Mathf.Max((first.x + x) * side - l.x, l.x - (first.x + x + 1) * side), 0f);
                                float dy = Mathf.Max(Mathf.Max((first.y + y) * side - l.y, l.y - (first.y + y + 1) * side), 0f);
                                float dz = Mathf.Max(Mathf.Max((first.z + z) * side - l.z, l.z - (first.z + z + 1) * side), 0f);
                                float far = (dx * dx + dy * dy + dz * dz) / (l.w * l.w);
                                if (far >= 4f) continue;
                                int block = top + x + Blocks * (y + Blocks * z), at = block * (Near + 1), count = (int)nearData[at], into = count;
                                if (count == Near)
                                {
                                    // full: the farthest makes way for a nearer one
                                    into = 0;
                                    for (int k = 1; k < Near; k++) if (nearFar[block * Near + k] > nearFar[block * Near + into]) into = k;
                                    if (nearFar[block * Near + into] <= far) continue;
                                }
                                else nearData[at] = (uint)(count + 1);
                                nearData[at + 1 + into] = (uint)n;
                                nearFar[block * Near + into] = far;
                            }
                }
            }
            near.SetData(nearData);
            flickered = true;
        }

        public void Lighting(Color ambient, Color sun, Vector3 toSun, List<Vector4> points, List<Vector4> shadows = null, bool sameLamps = false)
        {
            ambientNow = ambient.linear;
            sunNow = sun.linear;
            toSunNow = toSun;
            float inverseSquare = Shader.GetGlobalFloat(Id.InverseSquare);
            if (sameLamps && inverseSquare == squareRead) return;
            squareRead = inverseSquare;
            if (shadows == null || shadows.Count != points.Count)
            {
                unshadowed.Clear();
                for (int i = 0; i + 1 < points.Count; i += 2) { unshadowed.Add(Vector4.zero); unshadowed.Add(new Vector4(0f, -1f, 0f, 0f)); }
                shadows = unshadowed;
            }
            unchecked
            {
                int h = 17 + Mathf.RoundToInt(inverseSquare * 100f);
                foreach (var v in points) h = h * 31 + Vector4Int(v);
                foreach (var v in shadows) h = h * 31 + v.GetHashCode();
                lightsNow = h;
            }
            if (lightsNow == lightsLit && lightCount == points.Count / 2) return;
            Changed(points, shadows, inverseSquare);
            if (maps.count < shadows.Count) Grow(ref maps, shadows.Count, 16);
            if (shadows.Count > 0) maps.SetData(shadows);
            mapsHeld.Clear();
            mapsHeld.AddRange(shadows);
            if (lights.count < points.Count) Grow(ref lights, points.Count, 16);
            if (points.Count > 0) lights.SetData(points);
            lightCount = points.Count / 2;
            lampsAt.Clear();
            lampsAt.AddRange(points);
            // until this frame's colours come, each shines as it was lit
            liveNow.Clear();
            for (int i = 1; i < points.Count; i += 2) liveNow.Add(points[i]);
            if (live.count < lightCount) Grow(ref live, lightCount, 16);
            if (lightCount > 0) live.SetData(liveNow);
            lampsSet++;
            lightsStale = true;
        }

        // Where each lamp's shadow cube is now. A cube changes slots between two looks at the lamps, and
        // its old place is soon another lamp's.
        readonly List<Vector4> mapsHeld = new List<Vector4>();
        public void Maps(List<Vector4> now)
        {
            if (lightCount == 0 || now.Count != lightCount * 2) return;
            bool same = now.Count == mapsHeld.Count;
            for (int i = 0; same && i < now.Count; i++) same = now[i] == mapsHeld[i];
            if (same) return;
            mapsHeld.Clear();
            mapsHeld.AddRange(now);
            maps.SetData(now);
        }

        // the lights that have come on, gone out or changed: what is within their range goes first
        void Changed(List<Vector4> points, List<Vector4> shadows, float inverseSquare)
        {
            (shining, shone) = (shone, shining);
            shining.Clear();
            for (int i = 0; i + 1 < points.Count; i += 2)
                unchecked { shining[((Vector4Int(points[i]) * 31 + Vector4Int(points[i + 1])) * 31 + shadows[i + 1].GetHashCode()) * 31 + Mathf.RoundToInt(inverseSquare * 100f)] = points[i]; }
            if (!placed) return;
            foreach (var now in shining) if (!shone.ContainsKey(now.Key)) Around(now.Value);
            foreach (var was in shone) if (!shining.ContainsKey(was.Key)) Around(was.Value);
            void Around(Vector4 l)
            {
                var at = new Vector3(l.x, l.y, l.z);
                Soon(new Bounds(at, Vector3.one * (2f * l.w)), false, int.MaxValue);
                Owe(new Bounds(at, Vector3.one * (2f * Reach * l.w)));
            }
        }

        // the chunks of both grids this box touches, to be lit and passed round again
        void Owe(Bounds box, bool light = true)
        {
            if (light) focus = box.center;
            for (int k = 0; k < chunks.Count; k++)
            {
                var (level, offset) = chunks[k];
                var l = levels[level];
                var lo = (Vector3)(l.lo + offset) * l.spacing;
                if (lo.x >= box.max.x || lo.y >= box.max.y || lo.z >= box.max.z) continue;
                var hi = lo + Vector3.one * (Chunk * l.spacing);
                if (hi.x <= box.min.x || hi.y <= box.min.y || hi.z <= box.min.z) continue;
                Owe(k, light ? 2 : 0);
            }
        }

        void Owe(int k, int light = 2)
        {
            if (owe[k] == 0) owing++;
            // light 0: a neighbour taking on a strip that has just come in. Two sets of rays are enough for
            // that, and more kept every walking frame full
            owe[k] = light > 0 ? Sweeps : Mathf.Max(owe[k], Slices / 2);
            relit[k] = (byte)Mathf.Max(relit[k], light);
            // something was built, broken, lit or put out: in the nearest ring, where you see it, these go
            // first, all four sets of rays at once. Further out they're next in the normal round.
            if (light < 2 || chunks[k].level != 0) return;
            if (rushed[k] == 0) rush.Add(k);
            rushed[k] = Slices;
            resort = true;
        }

        // the chunks a change touched, the nearest to it last so it is the next taken
        readonly List<int> rush = new List<int>();
        int[] rushed;
        bool resort;
        Vector3 focus;
        readonly Plane[] view = new Plane[6]; // what the camera saw last
        bool looked;

        float FromFocus(int k)
        {
            var (level, offset) = chunks[k];
            var l = levels[level];
            Vector3 middle = ((Vector3)(l.lo + offset) + Vector3.one * (Chunk / 2)) * l.spacing;
            float far = (middle - focus).sqrMagnitude;
            // what's in view goes first; what's behind you after all of it
            return looked && !GeometryUtility.TestPlanesAABB(view, new Bounds(middle, Vector3.one * (Chunk * l.spacing))) ? far + 1e9f : far;
        }

        void OweAll(int light = 2)
        {
            for (int k = 0; k < chunks.Count; k++) Owe(k, light);
            wide = chunks.Count * Sweeps;
        }

        // queues the chunks of the first grid this box touches, unless there are more than `most`
        void Soon(Bounds box, bool trace, int most)
        {
            var l = levels[0];
            var a = Vector3Int.Max(Vector3Int.FloorToInt(box.min / l.spacing), l.lo);
            var b = Vector3Int.Min(Vector3Int.FloorToInt(box.max / l.spacing) + Vector3Int.one, l.lo + l.count);
            if (a.x >= b.x || a.y >= b.y || a.z >= b.z) return;
            // counted from the world's origin, so the same chunk isn't queued twice
            int Down(int v) => (v - Wrap(v, Chunk)) / Chunk;
            Vector3Int first = new Vector3Int(Down(a.x), Down(a.y), Down(a.z)), last = new Vector3Int(Down(b.x - 1), Down(b.y - 1), Down(b.z - 1));
            var n = last - first + Vector3Int.one;
            if ((long)n.x * n.y * n.z > most) return;
            for (int slice = 0; slice < Slices; slice++)
                for (int z = first.z; z <= last.z; z++)
                    for (int y = first.y; y <= last.y; y++)
                        for (int x = first.x; x <= last.x; x++)
                        {
                            var e = (new Vector3Int(x, y, z) * Chunk, slice, trace);
                            if (waiting.Add(e)) soon.Enqueue(e);
                        }
        }

        // the lights that move, two entries each as above
        public void Moving(List<Vector4> points)
        {
            unchecked
            {
                int h = 17;
                foreach (var v in points) h = h * 31 + Vector4Int(v);
                moversHash = h;
            }
            movers.Clear();
            movers.AddRange(points);
        }

        // Once the grid has had its share: the moving lights again, if one of them moved or what is
        // round them did. Nothing runs while they and the world stand still.
        bool Bounce(bool world)
        {
            if (moversHash == moversShown && !(world && (movedBoxes[0].Count > 0 || movedBoxes[1].Count > 0 || movers.Count > 0))) return false;
            moversShown = moversHash;
            (movedBoxes, movedWas) = (movedWas, movedBoxes);
            bool any = false;
            // the two finest rings, so a light still bounces past where the first ends
            for (int v = 0; v < 2; v++)
            {
                var l = levels[v];
                var boxes = movedBoxes[v];
                boxes.Clear();
                for (int i = 0; i + 1 < movers.Count; i += 2)
                {
                    Vector4 at = movers[i];
                    var middle = new Vector3(at.x, at.y, at.z);
                    var lo = Vector3Int.Max(Vector3Int.FloorToInt((middle - Vector3.one * at.w) / l.spacing), l.lo);
                    var hi = Vector3Int.Min(Vector3Int.FloorToInt((middle + Vector3.one * at.w) / l.spacing) + Vector3Int.one, l.lo + l.count);
                    for (int z = lo.z; z < hi.z; z += Chunk)
                        for (int y = lo.y; y < hi.y; y += Chunk)
                            for (int x = lo.x; x < hi.x; x += Chunk)
                            {
                                boxes.Add(new Vector3Int(x, y, z));
                                boxes.Add(Vector3Int.Min(hi - new Vector3Int(x, y, z), Vector3Int.one * Chunk));
                            }
                }
                // where they were, then where they are
                if (movedWas[v].Count > 0) { Over(kMoveClear, v, movedWas[v]); any = true; }
                if (boxes.Count == 0) continue;
                any = true;
                if (movedLights.count < movers.Count) Grow(ref movedLights, movers.Count, 16);
                movedLights.SetData(movers);
                Over(kLight, v, boxes);
                Over(kMoveBounce, v, boxes);
            }
            return any;
        }

        // one bounce of lights outside the grid (the moving ones, or lightning) over some chunks of a ring
        void Over(int k, int level, List<Vector3Int> boxes, bool flash = false)
        {
            int n = boxes.Count / 2;
            for (int b = 0; b < boxes.Count; b += 2) Mark(level, boxes[b], boxes[b + 1]);
            if (movedJobs.count < boxes.Count) Grow(ref movedJobs, boxes.Count, 12);
            movedJobs.SetData(boxes);
            Bind(k);
            grid.SetInt(Id.Level, level);
            grid.SetInt(Id.Jobs, n);
            grid.SetBuffer(k, Id.JobList, movedJobs);
            grid.SetBuffer(k, Id.Lights, movedLights);
            grid.SetInt(Id.LightCount, flash ? 0 : movers.Count / 2);
            grid.SetInt(Id.Mapped, 0); // a moving light's map trails it
            grid.SetInt(Id.SunUp, flash ? 1 : 0);
            if (flash) grid.SetVector(Id.ToSun, toFlash);
            grid.SetInt(Id.Struck, flash ? 1 : 0);
            grid.SetInt(Id.Moved, 1);
            var source = flash ? flashLight : movedLight;
            grid.SetBuffer(k, Id.DirectOut, source);
            grid.SetBuffer(k, Id.Direct, source);
            grid.SetBuffer(k, Id.In, probes);
            grid.SetBuffer(k, Id.Hits, hits);
            grid.SetBuffer(k, Id.HitTint, hitTint);
            grid.SetBuffer(k, Id.MovedLight, source);
            grid.SetBuffer(k, Id.MovedOut, flash ? flashBounce : movedBounce);
            // a group a probe for the rays, 512 to a row; else 64 probes a group
            if (k == kMoveBounce) grid.Dispatch(k, 512, n, 1);
            else grid.Dispatch(k, n * 8, 1, 1);
            grid.SetInt(Id.Moved, 0);
            grid.SetInt(Id.Struck, 0);
        }

        // Lightning is a second sun for a couple of seconds, and it lights up the sky as well. The
        // sky's part each probe already holds; the bolt's bounce is worked out once, as it strikes,
        // at unit strength; after that the flicker and fade only scale it, so they show at once.
        Vector3 toFlash;
        Color flashNow, flashShown;
        bool struck;

        public void Strike(Vector3 toFlash) { this.toFlash = toFlash.normalized; struck = true; }

        public void Flashing(Color now) => flashNow = now.linear;

        // whether the texture has to be made again for the flash
        bool Flash()
        {
            if (struck)
            {
                struck = false;
                var boxes = new List<Vector3Int>();
                for (int v = 0; v < 2; v++) // the rings the moving lights bounce in
                {
                    var l = levels[v];
                    boxes.Clear();
                    for (int z = 0; z < l.count.z; z += Chunk)
                        for (int y = 0; y < l.count.y; y += Chunk)
                            for (int x = 0; x < l.count.x; x += Chunk)
                            {
                                boxes.Add(l.lo + new Vector3Int(x, y, z));
                                boxes.Add(Vector3Int.one * Chunk);
                            }
                    Over(kLight, v, boxes, true);
                    Over(kMoveBounce, v, boxes, true);
                }
                flashShown = new Color(-1f, -1f, -1f); // the next test redraws whatever it shines
            }
            if (flashShown.r >= 0f && !Differs(flashNow, flashShown)) return false;
            flashShown = flashNow;
            for (int i = 0; i < levels.Length; i++) baked[i] = false; // the sky lights every ring
            return true;
        }

        // to a quarter metre and a sixteenth, so a flicker doesn't count as a change
        static int Vector4Int(Vector4 v)
        {
            unchecked { return Mathf.RoundToInt(v.x * 4) * 73856093 ^ Mathf.RoundToInt(v.y * 4) * 19349663 ^ Mathf.RoundToInt(v.z * 4) * 83492791 ^ Mathf.RoundToInt(v.w * 16); }
        }

        // a step of one in 255 is the smallest the screen can show
        static bool Differs(Color a, Color b)
        {
            a = a.gamma; b = b.gamma;
            return Mathf.Abs(a.r - b.r) > 1f / 255 || Mathf.Abs(a.g - b.g) > 1f / 255 || Mathf.Abs(a.b - b.b) > 1f / 255;
        }

        void Relight()
        {
            // lights coming on or going out have already marked the chunks round them; the sun
            // waits until its last turn has been worked in, or it would never let it
            lightsLit = lightsNow;
            if (wide > 0) return;
            if (Vector3.Dot(toSunNow, toSunLit) > SunStep) return;
            toSunLit = toSunNow;
            // only the sun moved: the rays already know what they hit, and the lamps' light stands
            OweAll(1);
            lightsStale = true;
        }

        // Valheim's ambient isn't all the sky gives. The part of the sun Valheim lets through shadows
        // comes from the sky here, so only what sees it gets it
        Color SkyNow => ambientNow + SkyPerUp * Mathf.Max(0f, toSunNow.y);

        // the sun or sky has changed enough to see: every ring's texture is made again
        bool Recoloured()
        {
            Color sky = SkyNow, sun = sunNow * cloudNow;
            if (!Differs(sky, skyShown) && !Differs(sun, sunShown)) return false;
            skyShown = sky; sunShown = sun;
            for (int i = 0; i < levels.Length; i++) baked[i] = false;
            return true;
        }

        // something stands differently: every set of rays is traced once more, the rest of the passes
        // carry the bounce round on what they found
        void Retrace()
        {
            focus = centre; // all of it, nearest you first
            OweAll();
            // Each chunk is owed its own sets of rays. Counted as turns taken by all of them together, the chunks
            // that take every other turn came up short and kept what they found before. All of it: the box is everywhere.
            changedBox = new Bounds(Vector3.zero, Vector3.one * 1e7f);
            for (int k = 0; k < chunks.Count; k++) retrace[k] = Slices;
        }

        // ---- the grid ----
        // something in this box changed. Boxes join only when their middles are on the same patch (a
        // fill's tile of the finest grid), so changes far apart don't refill all that lies between.
        public void Dirty(Bounds box)
        {
            float patch = Tile * levels[0].spacing;
            var at = new Vector2Int(Mathf.FloorToInt(box.center.x / patch), Mathf.FloorToInt(box.center.z / patch));
            if (dirty.TryGetValue(at, out var both)) { both.Encapsulate(box); dirty[at] = both; }
            else dirty.Add(at, box);
        }

        // something came or went: your own doing doesn't wait
        void Came(Bounds box, bool yours)
        {
            if (yours) Edited(box); else Dirty(box);
        }

        // ground someone dug, raised or painted, or a piece placed or broken: taken in at once, walking or not
        public void Edited(Bounds box)
        {
            Dirty(box);
            if (edited is Bounds more) { more.Encapsulate(box); edited = more; }
            else edited = box;
        }
        Bounds? edited;

        // once a frame: follow the player, redraw what changed, and give the probes their share
        // Hold: on the way through a portal, things are still arriving: what they change is kept until
        // they're all here, so each patch is filled once. Hidden: nobody can see the view (the loading
        // screen is up), so everything owed is filled at once, not a share a frame.
        public bool Hold, Hidden;
        public float Water = -1e9f;     // the sea's height; far below everything when there's none
        // how far a probe's rays run before they take what the probes there hold
        public float RayFar = 12f;

        public void Tick(Vector3 player)
        {
            Unpacked();
            Move(player);
            Clouds(player);
            Relight();
            if (Hold) return;
            if (dirty.Count > 0)
            {
                // what changed since the last re-casting was finished: only rays that pass it can
                // have met something else (WireSkyGrid, Touched)
                bool done = fillOrder.Count == 0 && soon.Count == 0 && Array.TrueForAll(retrace, left => left == 0);
                foreach (var box in dirty.Values)
                    if (done) { changedBox = box; done = false; }
                    else changedBox.Encapsulate(box);
                foreach (var box in dirty.Values)
                    for (int i = 0; i < levels.Length; i++)
                    {
                        var l = levels[i];
                        // (the fill nudges what it draws a hundredth of a cell down: WireSkyFill, Solid)
                        var a = Vector3Int.Max(Vector3Int.FloorToInt((box.min - Vector3.one * (0.01f * l.cell)) / l.spacing), l.lo - Vector3Int.one * l.pad);
                        var b = Vector3Int.Min(Vector3Int.FloorToInt(box.max / l.spacing) + Vector3Int.one, l.lo + l.count + Vector3Int.one * l.pad);
                        var span = b - a;
                        if (span.x <= 0 || span.y <= 0 || span.z <= 0) continue;
                        QueueFill(i, a, span, true);
                    }
                dirty.Clear();
            }
            // the texture is only made again when something in it may have changed
            FillSome();
            if (fillOrder.Count == 0 && dirty.Count == 0) edited = null;
            // (behind a loading screen nobody sees it: all of it at once)
            if (Hidden && staleLeft > 0 && later.Count == 0 && fillOrder.Count == 0) { System.Array.Clear(stale, 0, stale.Length); staleLeft = 0; Retrace(); }
            bool stepped = !jumped && (Hidden ? Settle() : Step(Budget) && show);
            bool moved = Bounce(stepped || shifted);
            shifted = false;
            // after a jump the texture is made of open sky at once, not left showing the old place
            NearLamps();
            bool recoloured = Recoloured();
            if (flickered) baked[0] = baked[1] = false;
            bool fading = Fading();
            Walls();
            bool flashed = Flash();
            if (recoloured || flickered || fading || flashed || stepped || moved || (jumped && bakedAt[0] != levels[0].lo)) Bake();
            flickered = false;
        }

        // the probes of the fine grid changed since the texture was last made, by place in the world
        readonly Vector3Int[] changedLo = new Vector3Int[4], changedHi = new Vector3Int[4], bakedAt = new Vector3Int[4];
        readonly bool[] changed = new bool[4], baked = new bool[4];
        bool made; // the textures have been made once
        float madeAt = -1f; // when it first showed: it comes in from there, not all at once

        void Mark(int level, Vector3Int lo, Vector3Int span)
        {
            changedLo[level] = changed[level] ? Vector3Int.Min(changedLo[level], lo) : lo;
            changedHi[level] = changed[level] ? Vector3Int.Max(changedHi[level], lo + span) : lo + span;
            changed[level] = true;
        }

        // Makes the texture again where probes changed, a ring's all of it when its window moved.
        // The spreads into solid probes reach a probe further each, so the box grows by that much.
        // A lamp coming on: the picture goes from what was shown to what it is with the lamp, as far as
        // the lamp itself has come. A second one starting on the way carries on from what shows then.
        float come = 1f, came = 1f;
        readonly Vector3Int[] heldAt = new Vector3Int[4]; // where each ring stood when it was held
        public void Coming(float far) => come = far;
        bool Fading()
        {
            if (!made || (come >= 1f && came >= 1f)) return false;
            if (come < came)
            {
                for (int c = 0; c < 3; c++) Graphics.CopyTexture(volumes[0, c], volumes[2, c]);
                for (int i = 0; i < levels.Length; i++) heldAt[i] = bakedAt[i];
            }
            came = come;
            for (int i = 0; i < levels.Length; i++) baked[i] = false; // all made again, then blended
            return true;
        }

        void Bake()
        {
            made = true;
            bool ready = false;
            for (int level = 0; level < levels.Length; level++)
            {
                var size = levels[level].count;
                bool all = !baked[level] || bakedAt[level] != levels[level].lo;
                if (!all && !changed[level]) continue;
                Vector3Int from_ = changedLo[level] - levels[level].lo, to_ = changedHi[level] - levels[level].lo;
                baked[level] = true; bakedAt[level] = levels[level].lo; changed[level] = false;
                void Run(int k, int into, int margin)
                {
                    var lo = all ? Vector3Int.zero : Vector3Int.Max(from_ - Vector3Int.one * margin, Vector3Int.zero);
                    var span = all ? size : Vector3Int.Min(to_ + Vector3Int.one * margin, size) - lo;
                    if (span.x <= 0 || span.y <= 0 || span.z <= 0) return;
                    if (!ready) { Bind(kBake); Bind(kSpread); ready = true; } // the same for every ring
                    grid.SetInt(Id.Level, level);
                    Set(grid, Id.BakeSize, size);
                    Set(grid, Id.BakeLo, lo);
                    Set(grid, Id.BakeSpan, span);
                    for (int c = 0; c < 3; c++) grid.SetTexture(k, Id.BakeTo[c], volumes[into, c]);
                    grid.Dispatch(k, (span.x + 3) / 4, (span.y + 3) / 4, (span.z + 3) / 4);
                }
                grid.SetBuffer(kBake, Id.In, probes);
                grid.SetBuffer(kBake, Id.Moving, movedBounce);
                grid.SetBuffer(kBake, Id.FlashBounce, flashBounce);
                grid.SetVector(Id.FlashNow, (Vector4)flashShown);
                grid.SetBuffer(kBake, Id.Reach, reach);
                grid.SetBuffer(kBake, Id.Near, near);
                grid.SetBuffer(kBake, Id.Live, live);
                Run(kBake, 0, 2);
                for (int i = 0; i < 2; i++)
                {
                    for (int c = 0; c < 3; c++) grid.SetTexture(kSpread, Id.Baked[c], volumes[i, c]);
                    for (int c = 0; c < 3; c++) grid.SetTexture(kSpread, Id.Held[c], volumes[2, c]);
                    // the last pass writes what shows (a ring that has moved since has nothing to come from)
                    grid.SetFloat("_Come", i == 1 && levels[level].lo == heldAt[level] ? came : 1f);
                    Run(kSpread, 1 - i, 1 + i);
                }
            }
        }

        void QueueFill(int level, Vector3Int lo, Vector3Int span, bool changed)
        {
            var hi = lo + span;
            int Down(int v) => (v - Wrap(v, Tile)) / Tile;
            for (int z = Down(lo.z); z <= Down(hi.z - 1); z++)
                for (int x = Down(lo.x); x <= Down(hi.x - 1); x++)
                {
                    var a = new Vector3Int(Mathf.Max(lo.x, x * Tile), lo.y, Mathf.Max(lo.z, z * Tile));
                    var b = new Vector3Int(Mathf.Min(hi.x, x * Tile + Tile), hi.y, Mathf.Min(hi.z, z * Tile + Tile));
                    var key = (level, x, z);
                    if (fills.TryGetValue(key, out var f))
                        fills[key] = (Vector3Int.Min(f.lo, a), Vector3Int.Max(f.hi, b), f.changed || changed);
                    else
                    {
                        fills[key] = (a, b, changed);
                        fillOrder.Enqueue(key);
                    }
                }
        }

        void FillSome()
        {
            for (int done = 0; (Hidden || done < FillAFrame) && fillOrder.Count > 0;)
            {
                var key = fillOrder.Dequeue();
                var f = fills[key];
                fills.Remove(key);
                var l = levels[key.level];
                // the window may have moved since it was asked for
                var lo = Vector3Int.Max(f.lo, l.lo - Vector3Int.one * l.pad);
                var span = Vector3Int.Min(f.hi, l.lo + l.count + Vector3Int.one * l.pad) - lo;
                if (span.x <= 0 || span.y <= 0 || span.z <= 0) continue;
                Fill(l, lo, span);
                done += span.x * span.y * span.z;
                if (!f.changed) continue;
                // something stands differently here
                var box = new Bounds((lo + (Vector3)span * 0.5f) * l.spacing, (Vector3)span * l.spacing);
                Retrace(box);
                var first = Vector3Int.Max(lo, l.lo);
                var among = Vector3Int.Min(lo + span, l.lo + l.count) - first;
                if (among.x <= 0 || among.y <= 0 || among.z <= 0) continue;
                Mark(key.level, first, among);
                Queue(key.level, first, among, false);
                if (key.level == 0) Soon(box, true, Budget);
            }
            if (fillOrder.Count == 0) jumped = false;
        }

        // What arrived while you were walking is traced a little at a time, what the camera looks at, and the
        // rest when you look at it (Step).
        void Stray(Bounds box)
        {
            box.Expand(2f * RayLength);
            for (int k = 0; k < chunks.Count; k++)
            {
                var (level, offset) = chunks[k];
                var l = levels[level];
                var middle = ((Vector3)(l.lo + offset) + Vector3.one * (Chunk / 2)) * l.spacing;
                if (!box.Intersects(new Bounds(middle, Vector3.one * (Chunk * l.spacing)))) continue;
                if (stale[k] == 0) staleLeft++;
                stale[k] = Sweeps;
            }
        }

        bool Looked(int k)
        {
            if (!looked) return true;
            var (level, offset) = chunks[k];
            var l = levels[level];
            Vector3 middle = ((Vector3)(l.lo + offset) + Vector3.one * (Chunk / 2)) * l.spacing;
            return GeometryUtility.TestPlanesAABB(view, new Bounds(middle, Vector3.one * (Chunk * l.spacing)));
        }

        // what can see into this box casts its rays again. Not while you move: things arrive all the time
        // then, the probes right around a change are still done at once (Soon), and what else it can reach
        // follows over the frames after (Stray). What you do yourself, digging, building, breaking,
        // never waits (Edited).
        void Retrace(Bounds box)
        {
            if (!Hidden && Time.realtimeSinceStartup - movedAt <= 1f && !(edited is Bounds now && now.Intersects(box))) { Stray(box); return; }
            focus = box.center;
            box.Expand(2f * RayLength);
            for (int k = 0; k < chunks.Count; k++)
            {
                var (level, offset) = chunks[k];
                var l = levels[level];
                var lo = (Vector3)(l.lo + offset) * l.spacing;
                var hi = lo + Vector3.one * (Chunk * l.spacing);
                if (lo.x >= box.max.x || lo.y >= box.max.y || lo.z >= box.max.z || hi.x <= box.min.x || hi.y <= box.min.y || hi.z <= box.min.z) continue;
                Owe(k);
                retrace[k] = Slices;
            }
        }

        Bounds changedBox;
        const float RayLength = 32f;    // REACH in WireSkyGrid.compute

        void Queue(int level, Vector3Int lo, Vector3Int span, bool lit, int slice = 0)
        {
            for (int z = 0; z < span.z; z += Chunk)
                for (int y = 0; y < span.y; y += Chunk)
                    for (int x = 0; x < span.x; x += Chunk)
                    {
                        var at = new Vector3Int(x, y, z);
                        entered.Enqueue((level, lo + at, Vector3Int.Min(span - at, Vector3Int.one * Chunk), slice == 0, slice, lit));
                    }
        }

        static int Wrap(int a, int n) => (a % n + n) % n;

        Stored[] allSky; // a ring of probes under open sky, what a jump starts from

        void Move(Vector3 to)
        {
            centre = to;
            bool moved = false;
            for (int n = 1; n <= levels.Length; n++)
            {
                int i = (lastMoved + n) % levels.Length;
                var l = levels[i];
                var lo = Vector3Int.FloorToInt(to / l.spacing) - new Vector3Int(l.count.x / 2, l.count.y / 2, l.count.z / 2);
                if (placed && lo == l.lo) continue;
                var d = lo - l.lo;
                bool all = !placed || Mathf.Abs(d.x) >= l.count.x || Mathf.Abs(d.y) >= l.count.y || Mathf.Abs(d.z) >= l.count.z;
                if (moved && !all) continue; // the next frame's
                moved = true;
                if (!all) lastMoved = i;
                movedAt = Time.realtimeSinceStartup;
                if (i == 0) shifted = true; // the moving lights are worked out again in the new window
                var old = all ? lo + l.count * 2 : l.lo;
                l.lo = lo;
                l.dataLo = lo - Vector3Int.one * l.pad;
                if (all)
                {
                    // nothing kept: what's here is from somewhere else, so it starts open
                    if (allSky == null || allSky.Length < l.Probes * 3)
                    {
                        allSky = new Stored[l.Probes * 3];
                        for (int k = 0; k < allSky.Length; k++) allSky[k].x = (uint)Mathf.FloatToHalf(1f) << 16;
                    }
                    probes.SetData(allSky, 0, l.firstProbe * 3, l.Probes * 3);
                    toSunLit = toSunNow; lightsLit = lightsNow;
                }
                // a step's strip is small and filled at once; a whole window is shared out
                foreach (var (a, span) in Slabs(old - Vector3Int.one * l.pad, l.dataLo, l.data))
                    if (all) { QueueFill(i, a, span, false); jumped = true; }
                    else Fill(l, a, span);
                foreach (var (a, span) in Slabs(old, lo, l.count))
                {
                    // (its world was filled a while ago, outside the probes: now it is among them)
                    if (!all) See(i, a, span);
                    // what was kept still holds: only what came in is traced
                    Queue(i, a, span, all);
                    if (!all) Edge(i, a, span);
                    if (!all) for (int slice = 1; slice < Slices; slice++) later.Enqueue((i, a, span, slice));
                }
                if (all) Retrace();
                // moved back: the probes at the far end have left, and the last cells still point to them
                else
                    for (int axis = 0; axis < 3; axis++)
                    {
                        if (d[axis] >= 0) continue;
                        Vector3Int from = l.lo - Vector3Int.one, upTo = l.lo + l.count;
                        from[axis] = upTo[axis] - 1;
                        Open(i, from, upTo);
                    }
            }
            placed = true;
            // their other ray sets, on frames where no ring moved unless they fall behind
            if (moved && later.Count <= levels.Length * (Slices - 1)) return;
            for (int n = (later.Count + Slices - 2) / (Slices - 1); n > 0; n--)
            {
                var s = later.Dequeue();
                Queue(s.level, s.lo, s.span, false, s.slice);
                // whole now: what is round it takes its light on
                if (s.slice == Slices - 1) Owe(new Bounds((s.lo + (Vector3)s.span * 0.5f) * levels[s.level].spacing, (Vector3)s.span * levels[s.level].spacing), false);
            }
        }

        // The strip and Look probes of what was there before, in chunks
        void Edge(int level, Vector3Int lo, Vector3Int span)
        {
            var l = levels[level];
            int axis = span.x < l.count.x ? 0 : span.y < l.count.y ? 1 : 2;
            var hi = lo + span;
            if (lo[axis] > l.lo[axis]) lo[axis] = Mathf.Max(lo[axis] - Look, l.lo[axis]);
            else hi[axis] = Mathf.Min(hi[axis] + Look, l.lo[axis] + l.count[axis]);
            for (int z = lo.z; z < hi.z; z += Chunk)
                for (int y = lo.y; y < hi.y; y += Chunk)
                    for (int x = lo.x; x < hi.x; x += Chunk)
                    {
                        var at = new Vector3Int(x, y, z);
                        edges[level].Add(at);
                        edges[level].Add(Vector3Int.Min(hi - at, Vector3Int.one * Chunk));
                    }
        }

        // Where these probes stand and what the sun and the point lights give them: the rays read it
        void Own(int level, List<Vector3Int> boxes, bool sunOnly = false, bool passing = false)
        {
            int n = boxes.Count / 2;
            jobs.SetData(boxes);
            Bind(kPlace);
            grid.SetInt(Id.Level, level);
            grid.SetInt(Id.Jobs, n);
            grid.SetBuffer(kPlace, Id.JobList, jobs);
            grid.SetBuffer(kPlace, Id.SpotOut, spots);
            grid.Dispatch(kPlace, n * 8, 1, 1);
            Bind(kLight);
            grid.SetInt(Id.Level, level);
            grid.SetInt(Id.Jobs, n);
            grid.SetBuffer(kLight, Id.JobList, jobs);
            grid.SetBuffer(kLight, Id.DirectOut, direct);
            grid.SetInt(Id.SunOnly, sunOnly ? 1 : 0);
            // (not while the sun or the lamps themselves have changed: then all of it is new)
            grid.SetInt(Id.Part, passing && !lightsStale ? 1 : 0);
            if (passing) { grid.SetVector(Id.PartLo, changedBox.min); grid.SetVector(Id.PartHi, changedBox.max); }
            grid.Dispatch(kLight, n * 8, 1, 1);
            grid.SetInt(Id.SunOnly, 0);
        }

        // A strip whose rays of this set are still to come holds the ones of the place its cells were
        // before: a pass that reads rays back stays out of it. Strips lie along the window's edge.
        void KeepOut(int level, int slice, ref Vector3Int lo, ref Vector3Int span)
        {
            foreach (var s in later)
            {
                if (s.level != level || s.slice != slice) continue;
                Vector3Int a = Vector3Int.Max(lo, s.lo), b = Vector3Int.Min(lo + span, s.lo + s.span);
                if (a.x >= b.x || a.y >= b.y || a.z >= b.z) continue;
                int axis = s.span.x <= s.span.y && s.span.x <= s.span.z ? 0 : s.span.y <= s.span.z ? 1 : 2;
                if (a[axis] == lo[axis]) { span[axis] -= b[axis] - lo[axis]; lo[axis] = b[axis]; }
                else span[axis] = a[axis] - lo[axis];
                if (span[axis] <= 0) return;
            }
        }

        // the parts of the new window the old one did not have, in probes
        static IEnumerable<(Vector3Int, Vector3Int)> Slabs(Vector3Int old, Vector3Int now, Vector3Int size)
        {
            var lo = now;
            var hi = now + size;
            for (int axis = 0; axis < 3; axis++)
            {
                int shift = now[axis] - old[axis];
                if (shift == 0) continue;
                int n = Mathf.Min(Mathf.Abs(shift), hi[axis] - lo[axis]);
                var a = lo;
                var span = hi - lo;
                span[axis] = n;
                if (shift > 0) a[axis] = hi[axis] - n;
                yield return (a, span);
                if (shift > 0) hi[axis] -= n; else lo[axis] += n;
                if (hi[axis] <= lo[axis]) yield break;
            }
        }

        static void Grow(ref ComputeBuffer b, int count, int stride)
        {
            if (b != null && b.count >= count) return;
            b?.Release();
            b = new ComputeBuffer(Mathf.NextPowerOfTwo(count), stride);
        }

        void Dispatch(int kernel, long from, long count)
        {
            long end = from + count;
            filler.SetInt(Id.Total, unchecked((int)end));
            for (long at = from; at < end; at += 65535 * 64)
            {
                filler.SetInt(Id.Base, unchecked((int)at));
                filler.Dispatch(kernel, (int)Math.Min(65535, (end - at + 63) / 64), 1, 1);
            }
        }

        readonly List<Batch> filling = new List<Batch>();
        readonly List<Matrix4x4> standing = new List<Matrix4x4>();
        static readonly Comparison<Batch> ByAge = (a, b) => a.mesh != b.mesh ? a.mesh.age.CompareTo(b.mesh.age) : a.age.CompareTo(b.age);

        // empties a box of probes' cells on the graphics card and draws into it whatever stands there
        // Bounds.Intersects turned round, number by number: it works both boxes' ends out as vectors
        static bool Apart(in Bounds b, Vector3 lowest, Vector3 highest)
        {
            Vector3 c = b.center, e = b.extents;
            return c.x - e.x > highest.x || c.x + e.x < lowest.x || c.z - e.z > highest.z || c.z + e.z < lowest.z ||
                c.y - e.y > highest.y || c.y + e.y < lowest.y;
        }

        void Fill(Level l, Vector3Int probeLo, Vector3Int span)
        {
            var lo = probeLo * l.per;
            var cells = span * l.per;
            // (leaves and colours are filed by probe's place over all of the world held)
            var box = new Bounds();
            box.SetMinMax((Vector3)lo * l.cell, (Vector3)(lo + cells) * l.cell);

            // which of each model's instances stand in the box
            filling.Clear();
            // (and a hundredth of a cell further up: what starts just past the top is nudged back in)
            Vector3 lowest = box.min, highest = box.max + Vector3.one * (0.01f * l.cell);
            foreach (Patch p in patches.Values)
            {
                if (Apart(in p.bounds, lowest, highest)) continue;
                foreach (Instance i in p.instances)
                {
                    if (Apart(in i.bounds, lowest, highest)) continue;
                    Batch b = i.batch;
                    if (!b.mesh.ready || b.cover < 0f || b.mesh.count[b.sub] == 0) continue;
                    if (b.inside.Count == 0) filling.Add(b);
                    b.inside.Add(i.matrix);
                }
            }
            // where two materials share a probe the later one's colour stays, so always the same order
            filling.Sort(ByAge);
            standing.Clear();
            foreach (Batch b in filling) standing.AddRange(b.inside);
            if (standing.Count > 0)
            {
                Grow(ref matrices, standing.Count, 64);
                matrices.SetData(standing);
                if (order == null || order.count < standing.Count)
                {
                    Grow(ref order, standing.Count, 4);
                    var n = new uint[order.count];
                    for (uint j = 0; j < n.Length; j++) n[j] = j;
                    order.SetData(n);
                }
            }

            // the leaves go by probes, the rest by cells
            Box(probeLo, span, l.data, l.firstData, l.spacing);
            filler.SetBuffer(kEmpty, Id.Density, leaves);
            filler.SetBuffer(kEmpty, Id.Paint, paint);
            Dispatch(kEmpty, 0, (long)span.x * span.y * span.z);
            filler.SetBuffer(kLeaf, Id.Tint, passColour);
            Draw(kLeaf, true, Id.Density, leaves);

            Box(lo, cells, l.cells, l.firstWord, l.cell);
            filler.SetInt(Id.Per, l.per); // where the level's colours go
            filler.SetInt(Id.PaintFirst, l.firstData);
            Set(filler, Id.PaintSize, l.data);
            filler.SetBuffer(kClear, Id.Cells, voxels);
            Dispatch(kClear, 0, (long)cells.x * cells.y * cells.z);
            filler.SetBuffer(kSolid, Id.Paint, paint);
            Draw(kSolid, false, Id.Cells, voxels);
            foreach (Batch b in filling) b.inside.Clear();

            int area = cells.x * cells.z;
            int tx = Wrap((probeLo.x - Wrap(probeLo.x, Tile)) / Tile, Across), tz = Wrap((probeLo.z - Wrap(probeLo.z, Tile)) / Tile, Across);
            int slot = (System.Array.IndexOf(levels, l) * Across + tx) * Across + tz;
            Columns col = kept[slot] ?? (kept[slot] = new Columns());
            var of = (lo.x, lo.z, cells.x, cells.z);
            if (col.ground != groundNow || col.of != of)
            {
                col.of = of; col.ground = groundNow;
                if (col.heights.Length < area) { col.heights = new float[area]; col.tints = new uint[area]; }
                // only reads of the ground's arrays, which nothing writes while this waits
                Parallel.For(0, cells.z, z => ground(col.heights, col.tints, z * cells.x, cells.x, lo.x, l.cell, (lo.z + z + 0.5f) * l.cell));
            }
            Grow(ref tints, area, 4);
            tints.SetData(col.tints, 0, 0, area);
            Grow(ref heights, area, 4);
            heights.SetData(col.heights, 0, 0, area);
            filler.SetBuffer(kGround, Id.Tints, tints);
            filler.SetBuffer(kGround, Id.Paint, paint);
            filler.SetBuffer(kGround, Id.Cells, voxels);
            filler.SetBuffer(kGround, Id.Heights, heights);
            Dispatch(kGround, 0, area);
            See(Array.IndexOf(levels, l), probeLo, span);
        }

        // what each cell sees of the probes round it, again where the cells have changed, and round there:
        // where a probe stands is judged from cells up to six off it (WireSkyGrid, Where), so a block takes
        // in a change up to three probes on from it and one back
        void See(int level, Vector3Int lo, Vector3Int span)
        {
            var l = levels[level];
            var a = Vector3Int.Max(lo - Vector3Int.one * 3, l.lo - Vector3Int.one);
            var b = Vector3Int.Min(lo + span + Vector3Int.one, l.lo + l.count);
            Open(level, a, b);
        }

        // the blocks from a up to b, worked out again
        void Open(int level, Vector3Int a, Vector3Int b)
        {
            var groups = b - a;
            if (groups.x <= 0 || groups.y <= 0 || groups.z <= 0) return;
            Bind(kOpen);
            grid.SetInt(Id.Level, level);
            Set(grid, Id.BoxLo, a);
            grid.SetTexture(kOpen, Id.Open, open);
            grid.SetTexture(kOpen, Id.OpenBare, bare);
            grid.Dispatch(kOpen, groups.x, groups.y, groups.z);
        }

        void Box(Vector3Int lo, Vector3Int span, Vector3Int size, int first, float cell)
        {
            Set(filler, Id.Lo, lo);
            Set(filler, Id.Span, span);
            Set(filler, Id.Size, size);
            filler.SetInt(Id.First, first);
            filler.SetFloat(Id.Cell, cell);
        }

        // the leaves, or everything solid, of what was found standing in the box
        void Draw(int k, bool leafy, int into, ComputeBuffer target)
        {
            if (standing.Count == 0) return;
            filler.SetBuffer(k, Id.Matrices, matrices);
            filler.SetBuffer(k, Id.List, order);
            filler.SetBuffer(k, into, target);
            filler.SetInt(Id.VertFirst, 0);
            int first = 0;
            foreach (Batch b in filling)
            {
                int n = b.inside.Count, at = first;
                first += n;
                if (b.cover > 0f != leafy) continue;
                MeshData data = b.mesh;
                int count = data.count[b.sub];
                filler.SetBuffer(k, Id.Verts, data.verts);
                filler.SetBuffer(k, Id.Tris, data.tris);
                filler.SetInt(Id.TriFirst, data.first[b.sub]);
                filler.SetInt(Id.TriCount, count);
                if (leafy)
                {
                    filler.SetFloat(Id.Cover, b.cover);
                    // 1: a pane, colour only. 3: water, its colour's darkness too
                    int pane = !b.material || b.material.renderQueue <= 2500 ? 0 : b.material.renderQueue >= 3000 ? 1 << 24 : 3 << 24;
                    filler.SetInt(Id.Colour, unchecked((int)(colours[b.material] & 0xffffffu)) | pane);
                }
                else
                {
                    filler.SetInt(Id.Colour, unchecked((int)colours[b.material]));
                    // 1: a piece with boxes, which the surfaces test for themselves
                    filler.SetInt(Id.Kind, b.boxed && !b.rock ? 1 : 3);
                }
                Dispatch(k, (long)at * count, (long)n * count); // its own stretch of the matrices
            }
        }

        readonly Vector4[] cellLo = new Vector4[4], cellSize = new Vector4[4], probeLo = new Vector4[4], probeCount = new Vector4[4], dataLo = new Vector4[4], dataCount = new Vector4[4];
        static Vector4 V(Vector3Int v, float w) => new Vector4(v.x, v.y, v.z, w);

        void Bind(int k)
        {
            for (int i = 0; i < levels.Length; i++)
            {
                Level l = levels[i];
                l.dataLo = l.lo - Vector3Int.one * l.pad;
                cellLo[i] = V(l.dataLo * l.per, l.cell);
                dataLo[i] = V(l.dataLo, 0);
                dataCount[i] = V(l.data, l.firstData);
                cellSize[i] = V(l.cells, l.firstWord);
                probeLo[i] = V(l.lo, l.spacing);
                probeCount[i] = V(l.count, l.firstProbe);
            }
            grid.SetVectorArray(Id.CellLo, cellLo);
            grid.SetVectorArray(Id.CellSize, cellSize);
            grid.SetVectorArray("_DataLo", dataLo);
            grid.SetVectorArray("_DataCount", dataCount);
            grid.SetFloat("_RayFar", RayFar);
            grid.SetVectorArray(Id.ProbeLo, probeLo);
            grid.SetVectorArray(Id.ProbeCount, probeCount);
            grid.SetBuffer(k, Id.Voxels, voxels);
            grid.SetBuffer(k, Id.Leaves, leaves);
            grid.SetBuffer(k, Id.Tint, passColour);
            grid.SetBuffer(k, Id.Spot, spots);
            grid.SetBuffer(k, Id.Paint, paint);
            grid.SetBuffer(k, Id.Lights, lights);
            grid.SetInt(Id.LightCount, lightCount);
            if (k == kLight) grid.SetBuffer(k, Id.ReachOut, reach);
            grid.SetInt(Id.Part, 0);
            grid.SetInt(Id.Struck, 0);
            if (k == kProbes || k == kMoveBounce) grid.SetTexture(k, Id.Sees, open);
            grid.SetBuffer(k, Id.Maps, maps);
            grid.SetInt(Id.Mapped, 1);
            grid.SetFloat(Id.InverseSquare, Shader.GetGlobalFloat(Id.InverseSquare));
            for (int t = 0; t < 4; t++)
            {
                Texture pool = MapPool?.Invoke(t);
                grid.SetTexture(k, Id.Pool[t], pool != null ? pool : noMap);
            }
            grid.SetVector(Id.Ambient, (Vector4)skyShown);
            grid.SetVector(Id.Sun, (Vector4)sunShown);
            grid.SetInt(Id.SunUp, 1);
            grid.SetVector(Id.ToSun, toSunLit);
            grid.SetFloat(Id.Water, Water);
        }

        readonly Dictionary<(int level, int slice, bool fresh, bool cached, int lit, bool passing), List<Vector3Int>> groups = new Dictionary<(int, int, bool, bool, int, bool), List<Vector3Int>>();

        // Nobody can see: every round that is owed, now. A round builds on the one before, so each
        // takes what is owed once.
        bool Settle()
        {
            bool any = false;
            while (entered.Count > 0 || soon.Count > 0 || owing > 0)
                any |= Step(entered.Count + soon.Count + Mathf.Max(1, owing)) && show;
            return any;
        }

        // One frame's share, in chunks of 512 probes: the ones that just came in first, then round
        // the window. Chunks wanting the same treatment go in one dispatch.
        bool Step(int budget)
        {
            int asked = budget, part = 0, remembered = 0;
            foreach (var g in groups.Values) g.Clear();
            show = false;
            void Add(int level, int slice, bool fresh, bool cached, int lit, Vector3Int lo, Vector3Int span, bool passing = false)
            {
                if (!groups.TryGetValue((level, slice, fresh, cached, lit, passing), out var list)) groups[(level, slice, fresh, cached, lit, passing)] = list = new List<Vector3Int>();
                list.Add(lo);
                list.Add(span);
            }
            for (; budget > 0 && (entered.Count > 0 || soon.Count > 0 || owing > 0); budget--)
            {
                if (entered.Count > 0)
                {
                    var e = entered.Dequeue();
                    var l = levels[e.level];
                    var lo = Vector3Int.Max(e.lo, l.lo);
                    var span = Vector3Int.Min(e.lo + e.span, l.lo + l.count) - lo;
                    if (span.x > 0 && span.y > 0 && span.z > 0) Add(e.level, e.slice, e.fresh, false, e.lit ? 2 : 0, lo, span);
                    // a strip is a fraction of a chunk's work
                    part += span.x * span.y * span.z;
                    if (part < Chunk * Chunk * Chunk) budget++;
                    else part -= Chunk * Chunk * Chunk;
                    show = true;
                    continue;
                }
                if (soon.Count > 0)
                {
                    var s = soon.Dequeue();
                    waiting.Remove(s);
                    var l = levels[0];
                    var lo = Vector3Int.Max(s.at, l.lo);
                    var span = Vector3Int.Min(s.at + Vector3Int.one * Chunk, l.lo + l.count) - lo;
                    // (a probe with rays still to come has none to keep, so it waits its turn)
                    KeepOut(0, s.slice, ref lo, ref span);
                    if (span.x > 0 && span.y > 0 && span.z > 0) Add(0, s.slice, false, !s.trace, s.slice == 0 ? 2 : 0, lo, span, s.trace);
                    if (!s.trace && ++remembered % Remembered != 0) budget++;
                    show = true;
                    continue;
                }
                // what a change touched first, nearest first; the rest round and round
                bool urgent = rush.Count > 0;
                if (urgent && resort) { rush.Sort((a, b) => FromFocus(b).CompareTo(FromFocus(a))); resort = false; }
                if (!urgent) while (owe[cursor] == 0) cursor = (cursor + 1) % chunks.Count;
                int k = urgent ? rush[rush.Count - 1] : cursor;
                var c = chunks[k];
                // the rings further out settle slowly: they take every other turn, their
                // place in the frame's share left empty otherwise, so the first ring is no slower for it
                if (!urgent && c.level > 0 && !Hidden && turns[k]++ % 2 != 0)
                {
                    int after = (cursor + 1) % chunks.Count;
                    while (owe[after] == 0) after = (after + 1) % chunks.Count;
                    if (after <= cursor) show = true;
                    cursor = after;
                    continue;
                }
                // the ray set moves on by one each time round
                int set = turn[k]++ % Slices;
                int lit = relit[k];
                bool cached = retrace[k] == 0;
                Vector3Int at = levels[c.level].lo + c.offset, size = Vector3Int.one * Chunk;
                bool passing = !cached;
                KeepOut(c.level, set, ref at, ref size);
                if (size.x > 0 && size.y > 0 && size.z > 0) Add(c.level, set, false, cached, lit, at, size, passing);
                relit[k] = 0;
                if (cached && ++remembered % Remembered != 0) budget++;
                if (retrace[k] > 0) { retrace[k]--; show = true; }
                if (--owe[k] == 0) owing--;
                if (wide > 0) wide--;
                if (urgent)
                {
                    if (--rushed[k] == 0 || owe[k] == 0) { rushed[k] = 0; rush.RemoveAt(rush.Count - 1); }
                    show = true;
                    continue;
                }
                int next = (cursor + 1) % chunks.Count;
                while (owing > 0 && owe[next] == 0) next = (next + 1) % chunks.Count;
                if (next <= cursor || owing == 0) show = true;
                cursor = next;
            }
            // Stray's chunks, in frames with nothing else to trace: two traced a frame, what a walking step's strip
            // of the first ring costs, so there's no burst to feel. Traced turns first (the sets of rays, with the
            // direct light on the first), then turns reading them back, which carry the bounce round.
            bool settled = false;
            if (staleLeft > 0 && !Hidden && budget == asked && part == 0)
            {
                int room = 2 * Remembered; // in turns that read rays back; a traced one costs Remembered of them
                for (int pass = 0; pass < 2; pass++)
                    for (int k = chunks.Count - 1; k >= 0 && room > 0; k--) // (the list runs from the far ring in)
                    {
                        if (stale[k] == 0 || (stale[k] > Sweeps - Slices) != (pass == 0) || !Looked(k)) continue;
                        var c = chunks[k];
                        while (room > 0 && stale[k] > 0 && (stale[k] > Sweeps - Slices) == (pass == 0))
                        {
                            int set = turn[k]++ % Slices, lit = stale[k] == Sweeps ? 2 : 0;
                            Vector3Int at = levels[c.level].lo + c.offset, size = Vector3Int.one * Chunk;
                            KeepOut(c.level, set, ref at, ref size);
                            if (size.x > 0 && size.y > 0 && size.z > 0) Add(c.level, set, false, pass == 1, lit, at, size);
                            if (--stale[k] == 0) staleLeft--;
                            room -= pass == 0 ? Remembered : 1;
                            settled = show = true;
                        }
                    }
            }
            bool caughtUp = owing == 0 && soon.Count == 0; // once these are lit, no light is old
            for (int level = 0; level < levels.Length; level++)
            {
                var boxes = edges[level];
                // the window can have moved on since, on the frames after a jump
                for (int b = boxes.Count - 2; b >= 0; b -= 2)
                {
                    var lo = Vector3Int.Max(boxes[b], levels[level].lo);
                    var span = Vector3Int.Min(boxes[b] + boxes[b + 1], levels[level].lo + levels[level].count) - lo;
                    if (span.x <= 0 || span.y <= 0 || span.z <= 0) { boxes.RemoveRange(b, 2); continue; }
                    boxes[b] = lo;
                    boxes[b + 1] = span;
                }
                if (boxes.Count == 0) continue;
                Own(level, boxes);
                boxes.Clear();
            }
            // the newly come in first: their first set of rays stands in for all four until the others are traced
            for (int round = 0; round < 2; round++)
            foreach (var g in groups)
            {
                int n = g.Value.Count / 2;
                if (n == 0 || g.Key.fresh != (round == 0)) continue;
                for (int b = 0; b < g.Value.Count; b += 2) Mark(g.Key.level, g.Value[b], g.Value[b + 1]);
                if (g.Key.lit > 0) Own(g.Key.level, g.Value, g.Key.lit == 1, g.Key.passing);
                else jobs.SetData(g.Value);
                for (int copy = 0; copy < 2; copy++)
                {
                    int k = copy == 0 ? kProbes : kCopyBack;
                    Bind(k);
                    grid.SetInt(Id.Level, g.Key.level);
                    grid.SetInt(Id.Slice, g.Key.slice);
                    grid.SetInt(Id.Fresh, g.Key.fresh ? 1 : 0);
                    grid.SetInt(Id.Jobs, n);
                    grid.SetBuffer(k, Id.JobList, jobs);
                    grid.SetBuffer(k, Id.In, k == kProbes ? probes : spare);
                    grid.SetBuffer(k, Id.Out, k == kProbes ? spare : probes);
                    if (k == kProbes) { grid.SetInt(Id.Cached, g.Key.cached ? 1 : 0); grid.SetInt(Id.Part, g.Key.passing ? 1 : 0); grid.SetVector(Id.PartLo, changedBox.min); grid.SetVector(Id.PartHi, changedBox.max); grid.SetBuffer(k, Id.Hits, hits); grid.SetBuffer(k, Id.HitTint, hitTint); grid.SetBuffer(k, Id.Parts, seen); grid.SetBuffer(k, Id.Direct, direct); }
                    // the rays: a group a probe, 512 to a row
                    if (k == kProbes) grid.Dispatch(k, 512, n, 1);
                    else grid.Dispatch(k, n * 8, 1, 1);
                }
            }
            if (caughtUp) lightsStale = false;
            return budget != asked || part > 0 || settled;
        }

        public void WaitForGpu() => AsyncGPUReadback.Request(probes, HeldSize, 0).WaitForCompletion();

        public Vector4[] Read()
        {
            var held = new Stored[probes.count];
            probes.GetData(held);
            var data = new Vector4[held.Length];
            for (int i = 0; i < data.Length; i++)
            {
                Stored h = held[i];
                float sun = sunShown[i % 3], sky = skyShown[i % 3];
                float Mix(uint both, uint lamp) => Mathf.HalfToFloat((ushort)both) * sun + Mathf.HalfToFloat((ushort)(both >> 16)) * sky + Mathf.HalfToFloat((ushort)lamp);
                data[i] = new Vector4(Mix(h.x, h.lampXZ), Mix(h.y, h.lampYW), Mix(h.z, h.lampXZ >> 16), Mix(h.w, h.lampYW >> 16));
            }
            return data;
        }
        struct Stored { public uint x, y, z, w, lampXZ, lampYW; }  // sun and sky, two halves each; lamps

        // ---- the picture ----
        // Ambient light is already in the light buffer once the surfaces are drawn: take out the
        // part the sky can't deliver, before anything else is added to it.
        public CommandBuffer Commands(int width, int height_)
        {
            var cb = new CommandBuffer { name = "Wire sky light" };
            cb.SetGlobalTexture("_WireSkyDepth", BuiltinRenderTextureType.ResolvedDepth);
            cb.SetGlobalTexture("_WireSkyNormal", BuiltinRenderTextureType.GBuffer2);
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            DropShine();
            shine = new RenderTexture(width, height_, 0, RenderTextureFormat.RHalf) { enableRandomWrite = true, filterMode = FilterMode.Point };
            shine.Create();
            cb.SetRandomWriteTarget(1, shine);
            cb.DrawProcedural(Matrix4x4.identity, apply, 0, MeshTopology.Triangles, 3);
            cb.ClearRandomWriteTargets();
            cb.DrawProcedural(Matrix4x4.identity, apply, 1, MeshTopology.Triangles, 3);
            size = new Vector4(width, height_, 0, 0);
            return cb;
        }

        // for CameraEvent.AfterReflections
        public CommandBuffer ShineCommands()
        {
            var cb = new CommandBuffer { name = "Wire sky shine" };
            cb.SetGlobalTexture("_WireSkyDepth", BuiltinRenderTextureType.ResolvedDepth);
            cb.SetGlobalTexture("_WireSkyNormal", BuiltinRenderTextureType.GBuffer2);
            cb.SetGlobalTexture("_WireSkyShine", shine);
            cb.SetGlobalFloat("_WireShineCut", 1f); // for Object SSR (WireScreenReflections.shader)
            cb.SetRenderTarget(BuiltinRenderTextureType.Reflections);
            cb.DrawProcedural(Matrix4x4.identity, apply, 2, MeshTopology.Triangles, 3);
            return cb;
        }

        // just before the camera draws
        // The sun keeps Valheim's colour and gives up `share` of its brightness to the sky, which is
        // what lights the shade. sky: the colour it gives, any brightness. sun and direct: colour x intensity as a light holds it. skyPerUp: linear, times the sun's height.
        public static void Split(Color sun, Color sky, float share, out Color direct, out Color skyPerUp)
        {
            Color s = sun.linear, a = sky.linear;
            float k = Bright(a) > 1e-5f ? share * Bright(s) / Bright(a) : 0f;
            skyPerUp = new Color(a.r * k, a.g * k, a.b * k);
            direct = (s * (1f - share)).gamma;
        }
        public Color SkyPerUp;

        public static float Bright(Color linear) => linear.r * 0.2126f + linear.g * 0.7152f + linear.b * 0.0722f;

        // Valheim's ambient light in the colour of the sky (linear, at a brightness of one; clear: none known)
        public static Color Toned(Color ambient, Color tone)
        {
            if (tone.a <= 0f) return ambient;
            float b = Bright(ambient.linear);
            return new Color(tone.r * b, tone.g * b, tone.b * b).gamma;
        }

        readonly Vector4[] rings = new Vector4[4];

        // particles get Valheim's ambient light again
        public static void Off() => Shader.SetGlobalVector("_WireGiCentre", Vector4.zero);

        // ambient: what Valheim lit the picture with; sky: what takes its place
        public void Frame(Camera camera, Color ambient, float strength, Color? sky = null)
        {
            apply.SetMatrix("_InvViewProj", View.InverseViewProjection(camera));
            View.Planes(camera, view);
            looked = true;
            Matrix4x4 turned = camera.worldToCameraMatrix;
            turned.SetColumn(3, new Vector4(0f, 0f, 0f, 1f));
            apply.SetMatrix("_InvViewProjNear", (GL.GetGPUProjectionMatrix(camera.projectionMatrix, false) * turned).inverse);
            apply.SetVector("_Screen", size);
            apply.SetVector("_Ambient", (Vector4)ambient.linear);
            Shader.SetGlobalVector("_WireGiAmbient", (Vector4)ambient.linear);
            // the rest is for the particles' shaders too (WireGi.cginc)
            // past the grid everything counts as under open sky
            Shader.SetGlobalVector("_WireGiSky", (Vector4)((sky ?? ambient).linear + SkyPerUp * Mathf.Max(0f, toSunNow.y)));
            Shader.SetGlobalTexture("_WireGiR", volumes[0, 0]);
            Shader.SetGlobalTexture("_WireGiG", volumes[0, 1]);
            Shader.SetGlobalTexture("_WireGiB", volumes[0, 2]);
            Shader.SetGlobalTexture("_WireGiOpen", open);
            ShowWalls();
            // fire light on smoke is blocked by the cached shadow cubes too (WireSmoke.shader)
            Shader.SetGlobalBuffer("_WireGiMaps", maps);
            Shader.SetGlobalInt("_WireGiLampCount", lightCount);
            for (int t = 0; t < 4; t++)
            {
                Texture pool = MapPool?.Invoke(t);
                Shader.SetGlobalTexture(Id.Pools[t], pool != null ? pool : noMap);
            }
            // The rings are where the textures were last made for: the window may have moved on since
            // (nothing is made while it waits for a teleport), and would read its neighbour's light.
            for (int i = 0; i < levels.Length; i++) { Vector3 at = (Vector3)bakedAt[i] * levels[i].spacing; rings[i] = new Vector4(at.x, at.y, at.z, levels[i].spacing); }
            Shader.SetGlobalVectorArray("_WireGiRings", rings);
            // (an empty texture is black: until they are made, Valheim's own light)
            if (made && madeAt < 0f) madeAt = Time.unscaledTime;
            float come = made ? Mathf.Clamp01((Time.unscaledTime - madeAt) / Plugin.FadeSeconds) : 0f;
            Shader.SetGlobalVector("_WireGiCentre", new Vector4(centre.x, centre.y, centre.z, strength * come));
        }
    }
}
