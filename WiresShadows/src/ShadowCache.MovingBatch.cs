using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // ---- Moving shadows batched over lights ----
        // Each frame's moving faces, from all lights, each in a scratch slot of its own, then every
        // moving object drawn once for all of them (WireShadowDistance "WIREGSBATCH"): a character in
        // reach of a dozen lights was a dozen draws per part, now one. The faces are then converted
        // into each light's moving map as before. Falls back to one light at a time without the pass.
        internal const int ScratchCubes = 4; // face slots per batch: 24 (picked); more lights than that: another batch
        private struct Entry { public Matrix4x4 Vp; public Vector4 Center; public Vector4 Extra; } // 96 bytes
        private struct Job { public Tracked T; public int Slice, Cube, Face; public RectInt Touched; }
        private static int s_batchPass = -2;
        private int _slotUsed;
        private readonly int[] _faceSlot = new int[MaxSlots * 6];
        private static Entry[] s_entries = new Entry[512], s_sorted = new Entry[512];
        private static int s_entryCount, s_sortedCount;
        private static ComputeBuffer s_entryBuf;
        private static readonly Dictionary<int, List<int>> s_byCaster = new Dictionary<int, List<int>>();
        private static readonly List<int> s_casterOrder = new List<int>();
        private static readonly List<Job> s_jobs = new List<Job>();
        private static readonly int EntriesId = Shader.PropertyToID("_WireEntries"), EntryStartId = Shader.PropertyToID("_WireEntryStart"),
            EntryCountId = Shader.PropertyToID("_WireEntryCount");

        private bool Batching
        {
            get
            {
                if (s_batchPass == -2)
                {
                    if (_distMaterial == null && DistanceShader != null)
                        _distMaterial = new Material(DistanceShader) { hideFlags = HideFlags.HideAndDontSave };
                    s_batchPass = _distMaterial != null && SystemInfo.supportsGeometryShaders ? _distMaterial.FindPass("WIREGSBATCH") : -1;
                    Plugin.Note("[moving] " + (s_batchPass >= 0 ? "every light's moving shadows in one draw per object" : "one light at a time"));
                }
                return s_batchPass >= 0 && _movScratch != null && _movScratch.volumeDepth > 6;
            }
        }

        // The scratch slice of a light's face (rectBase = its slot * 6): its batch slot, or the face of the one scratch cube.
        private int FaceSlice(int rectBase, int f) => Batching ? _faceSlot[rectBase + f] : f;

        private static void AddEntry(int caster, Matrix4x4 vp, Vector4 center, Vector4 extra)
        {
            if (s_entryCount == s_entries.Length) System.Array.Resize(ref s_entries, s_entries.Length * 2);
            s_entries[s_entryCount] = new Entry { Vp = vp, Center = center, Extra = extra };
            if (!s_byCaster.TryGetValue(caster, out List<int> list)) { s_byCaster[caster] = list = new List<int>(8); s_casterOrder.Add(caster); }
            list.Add(s_entryCount++);
        }

        // A particle sprite: its own pass, one face at a time (rare).
        private void SheetFace(Caster c, RenderTexture maps, int slice, Matrix4x4 view, Matrix4x4 proj)
        {
            if (s_sheetPass < 0) return;
            _frameCb.SetRenderTarget(new RenderTargetIdentifier(maps, 0, CubemapFace.Unknown, slice));
            _frameCb.SetViewProjectionMatrices(view, proj);
            _frameCb.DrawRenderer(c.R, c.Sheet, 0, s_sheetPass);
        }

        // Draws what was recorded since the last flush, then converts those faces; the slots are free again.
        private void FlushBatch()
        {
            if (s_casterOrder.Count > 0)
            {
                _frameCb.SetRenderTarget(new RenderTargetIdentifier(_movScratch, 0, CubemapFace.Unknown, -1));
                bool counting = s_counting.Count > 0 && s_seenBuf != null;
                if (counting) _frameCb.SetRandomWriteTarget(1, s_seenBuf);
                foreach (int k in s_casterOrder)
                {
                    List<int> list = s_byCaster[k];
                    Caster c = Casters[k];
                    for (int at = 0; at < list.Count; at += 6)
                    {
                        int n = Mathf.Min(6, list.Count - at); // as the pass: 6 entries a draw
                        if (s_sortedCount + n > s_sorted.Length) System.Array.Resize(ref s_sorted, Mathf.NextPowerOfTwo(s_sortedCount + n));
                        _frameCb.SetGlobalFloat(EntryStartId, s_sortedCount);
                        _frameCb.SetGlobalFloat(EntryCountId, n);
                        for (int e = 0; e < n; e++) s_sorted[s_sortedCount++] = s_entries[list[at + e]];
                        for (int sub = 0; sub < c.Subs; sub++)
                            if ((c.Rippled & (1 << sub)) == 0)
                                _frameCb.DrawRenderer(c.R, c.Item ? ItemDraw(c.R, sub, _distMaterial) : _distMaterial, sub, s_batchPass);
                        if (_benchSampling) _benchDraws++;
                    }
                    list.Clear();
                }
                if (counting) _frameCb.ClearRandomWriteTargets();
            }
            s_byCaster.Clear();
            s_casterOrder.Clear();
            s_entryCount = 0;
            DrawRippledMoving();
            foreach (Job j in s_jobs)
                QueueNativeMovingFace(j.T, _movScratch, j.Slice, j.Cube, j.Face, j.Touched);
            s_jobs.Clear();
            _slotUsed = 0;
        }

        // The frame's entries to the GPU, before the frame's command buffer runs (RunFrame).
        private static void UploadEntries()
        {
            if (s_sortedCount == 0) return;
            if (s_entryBuf == null || s_entryBuf.count < s_sortedCount)
            {
                s_entryBuf?.Release();
                s_entryBuf = new ComputeBuffer(Mathf.NextPowerOfTwo(Mathf.Max(256, s_sortedCount)), 96);
            }
            s_entryBuf.SetData(s_sorted, 0, 0, s_sortedCount);
            Shader.SetGlobalBuffer(EntriesId, s_entryBuf);
            s_sortedCount = 0;
        }



        private static readonly List<int> FaceRenderers = new List<int>();
        private static readonly List<RectInt> FaceRects = new List<RectInt>();
        private const int VolatileBit = 1 << 6; // in LightCasterFaces: the caster's group is redrawn every frame
        // Populated while computing per-light face hashes. Drawing uses the
        // EXACT same frame's membership, eliminating a second spatial pass
        // over all moving groups for every light requiring redraw.
        // Lists grow once per slot and are reused without per-frame allocation.
        private readonly List<int>[] _groupsBySlot = new List<int>[MaxSlots];
        private static readonly List<int> LightCasters = new List<int>();
        private static readonly List<int> LightCasterFaces = new List<int>();

        // Moving casters, gathered once a frame: a group per character, loose
        // item, swinging door and the preview, with each renderer's bounds and
        // submesh count, so the lights don't each look them up again.
        private struct Caster
        {
            internal Renderer R;
            internal Bounds B;
            internal int Subs;
            internal float Radius;
            internal Material Sheet;     // a particle system: drawn as cut-out sprites (WIRESHEET)
            internal int Rippled;        // the parts whose surface moves, a bit each: drawn apart (DrawRippledMoving)
            internal bool Item;          // an item (on a stand, dropped) or a character: its cut-out parts keep their holes (ItemDraw)
            // Bounding radius is identical for all lights in this frame.
            internal int Faces(Vector3 lp) => FacesFor(B.center - lp, Radius);
        }

        private sealed class Group
        {
            internal Vector3 Center;
            internal float Radius;
            internal int Hash;
            internal bool Character;
            // Redrawn every frame (a character, a swinging door, a turning machine: hash = frame).
            // Only these change a moving face from one frame to the next without it being redrawn
            // whole (Partial).
            internal bool Volatile;
            // Diagnostic classification only. Does not participate in hashes,
            // face culling, drawing, or cache invalidation.
            internal int Kind;
            internal Object Owner; // the stand of a mounted item's group: its own light skips it
            internal int Start, Count;
        }

        // Only used for benchmark attribution. Overlap is not proof that a
        // particular caster CAUSED the invalidation; counters label which
        // types are present in each dirty cubemap face.
        internal const int KindCharacter = 1, KindSwing = 2, KindMachine = 4,
            KindDrop = 8, KindGhost = 16, KindStand = 32;
        private static readonly int[] FaceKindsNow = new int[6];
        private static readonly int[] DynFaceKinds = new int[MaxSlots * 6];
        private static readonly int[] DynFaceReasons = new int[MaxSlots * 6];
        private static readonly List<Caster> Casters = new List<Caster>();
        private static readonly List<Group> Groups = new List<Group>();
        private static int _groupCount;

        // Opt-in scope timing inside the EXISTING four-mode benchmark only.
        // It observes the hot paths without adding Update, timers, allocations
        // or profiling overhead to normal play. GPU cost comes separately
        // from the benchmark's full-vs-skip-moving submission comparison.
        private static bool _benchSampling;
        private static long _benchGatherTicks, _benchHashTicks;
        private static int _benchSamples, _benchGroups, _benchCandidates, _benchFaces;
        private static int _benchCharacterFaces, _benchSwingFaces, _benchMachineFaces,
            _benchDropFaces, _benchGhostFaces, _benchStandFaces;
        private static int _benchChangedHashFaces, _benchNewFaces, _benchMovingLightFaces,
            _benchPickupFaces;
        private static long _benchCpuTicks; // all of the mod's per-frame CPU work (LateUpdate + before render)
        private static int _benchCoarseExtraFaceLinks, _benchPreciseAddedFaceLinks, _benchPartialFaces, _benchFullFaces, _benchDraws;
        internal static void BeginBenchmarkSampling()
        {
            _benchSampling = true;
            _benchGatherTicks = _benchHashTicks = 0;
            _benchSamples = _benchGroups = _benchCandidates = _benchFaces = 0;
            _benchCharacterFaces = _benchSwingFaces = _benchMachineFaces =
                _benchDropFaces = _benchGhostFaces = _benchStandFaces = 0;
            _benchChangedHashFaces = _benchNewFaces = _benchMovingLightFaces =
                _benchPickupFaces = 0;
            _benchCoarseExtraFaceLinks = _benchPreciseAddedFaceLinks = 0;
            _benchPartialFaces = _benchFullFaces = _benchDraws = 0;
            _benchCpuTicks = 0;
        }
        internal static double LastCpuMs; // the mod's CPU time per frame in the phase just ended (Bench)
        internal static string EndBenchmarkSampling()
        {
            _benchSampling = false;
            double scale = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            int n = System.Math.Max(1, _benchSamples);
            LastCpuMs = _benchCpuTicks * scale / n;
            ShadowCache c = Instance;
            int near = c != null ? c._dynNearCapacity : 0;
            int far = c != null ? c._dynFarCapacity : 0;
            return "CPU gather " + (_benchGatherTicks * scale / n).ToString("F3") +
                "ms/frame, face grouping " + (_benchHashTicks * scale / n).ToString("F3") +
                "ms/frame, groups " + ((double)_benchGroups / n).ToString("F1") +
                ", updated cubes " + ((double)_benchCandidates / n).ToString("F2") +
                ", dirty faces planned " + ((double)_benchFaces / n).ToString("F2") +
                "/frame; dirty face overlaps character/swing/machine/drop/ghost/stand " +
                _benchCharacterFaces + "/" + _benchSwingFaces + "/" +
                _benchMachineFaces + "/" + _benchDropFaces + "/" +
                _benchGhostFaces + "/" + _benchStandFaces +
                "; hash/new/light/pickup face triggers " +
                _benchChangedHashFaces + "/" + _benchNewFaces + "/" +
                _benchMovingLightFaces + "/" + _benchPickupFaces +
                "; group-face links avoided/added vs coarse " +
                _benchCoarseExtraFaceLinks + "/" + _benchPreciseAddedFaceLinks +
                "; sparse capacities near/far " + near + "/" + far +
                "; faces redrawn in part/whole " + _benchPartialFaces + "/" + _benchFullFaces +
                ", caster draws " + ((double)_benchDraws / n).ToString("F1") + "/frame" +
                ", mod CPU " + (_benchCpuTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / n).ToString("F2") + " ms/frame";
        }

        // Broadphase for dense encounters. Fixed camera-relative cells ensure
        // long world travel cannot grow a persistent dictionary indefinitely.
        // All lists are reused, and only touched cells are cleared each frame.
        // Objects are bucketed by CENTER; the query widens by the largest
        // group radius, so even huge objects remain conservatively included.
        private const int MovingGridWidth = 16;
        private const float MovingGridSize = 24f;
        private const float MovingGridHalf = MovingGridWidth * MovingGridSize * 0.5f;
        private static readonly List<int>[] MovingGrid = new List<int>[MovingGridWidth * MovingGridWidth];
        private static readonly List<int> MovingGridTouched = new List<int>(64);
        private static readonly List<int> MovingGridOverflow = new List<int>(16);
        private static readonly List<int> MovingGridQuery = new List<int>(128);
        private static float MovingGridX, MovingGridZ, MovingGridMaxRadius;

        private static void BuildMovingGroupGrid(Vector3 cameraPosition)
        {
            if (_groupCount <= 64) return; // Linear scan wins for small encounters.
            foreach (int index in MovingGridTouched)
                MovingGrid[index].Clear();
            MovingGridTouched.Clear();
            MovingGridOverflow.Clear();
            MovingGridX = cameraPosition.x - MovingGridHalf;
            MovingGridZ = cameraPosition.z - MovingGridHalf;
            MovingGridMaxRadius = 0f;
            for (int g = 0; g < _groupCount; g++)
            {
                Group group = Groups[g];
                // Oversized groups go into overflow for every light, never enlarge ordinary grid queries.
                bool oversized = group.Radius > MovingGridSize;
                if (!oversized) MovingGridMaxRadius = Mathf.Max(MovingGridMaxRadius, group.Radius);
                int x = Mathf.FloorToInt((group.Center.x - MovingGridX) / MovingGridSize);
                int z = Mathf.FloorToInt((group.Center.z - MovingGridZ) / MovingGridSize);
                if (oversized || x < 0 || x >= MovingGridWidth || z < 0 || z >= MovingGridWidth)
                {
                    MovingGridOverflow.Add(g);
                    continue;
                }
                int index = z * MovingGridWidth + x;
                List<int> cell = MovingGrid[index];
                if (cell == null) MovingGrid[index] = cell = new List<int>(8);
                if (cell.Count == 0) MovingGridTouched.Add(index);
                cell.Add(g);
            }
        }

        private static List<int> MovingGroupCandidates(Vector3 lightPosition, float range)
        {
            float radius = range + MovingGridMaxRadius;
            int x0 = Mathf.FloorToInt((lightPosition.x - radius - MovingGridX) / MovingGridSize);
            int x1 = Mathf.FloorToInt((lightPosition.x + radius - MovingGridX) / MovingGridSize);
            int z0 = Mathf.FloorToInt((lightPosition.z - radius - MovingGridZ) / MovingGridSize);
            int z1 = Mathf.FloorToInt((lightPosition.z + radius - MovingGridZ) / MovingGridSize);
            // When nearly every cell can contribute, avoid sorting a large
            // candidate set and just use the original sequential traversal.
            if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) >= MovingGridWidth * MovingGridWidth)
                return null;
            MovingGridQuery.Clear();
            x0 = Mathf.Max(0, x0); x1 = Mathf.Min(MovingGridWidth - 1, x1);
            z0 = Mathf.Max(0, z0); z1 = Mathf.Min(MovingGridWidth - 1, z1);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    List<int> cell = MovingGrid[z * MovingGridWidth + x];
                    if (cell != null)
                        MovingGridQuery.AddRange(cell);
                }
            MovingGridQuery.AddRange(MovingGridOverflow);
            if (MovingGridQuery.Count >= _groupCount * 3 / 4)
                return null;
            // The exact original group order is essential: face hash = hash
            // * 31 + group.Hash, so an unordered grid changes the hash.
            MovingGridQuery.Sort();
            return MovingGridQuery;
        }
        private static readonly Dictionary<Renderer, int> SubCounts = new Dictionary<Renderer, int>();

        // Build once when a rigid, unanimated dropped item settles. The
        // renderer still gets rechecked for activation on every group insert.
        // Animated, skinned or moving items use the original live bounds path.
        private static int DropGeometryVisibility(Renderer[] renderers)
        {
            int hash = 17;
            foreach (Renderer renderer in renderers)
                hash = unchecked(hash * 31 +
                    (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy ? 1 : 0));
            return hash;
        }

        private static void CacheDropGeometry(DropCaster d, Transform tr, Vector3 pos)
        {
            var geometry = new Caster[d.Renderers.Length];
            for (int i = 0; i < geometry.Length; i++)
            {
                Renderer renderer = d.Renderers[i];
                if (renderer == null) { d.CachedGeometry = null; return; }
                if (!SubCounts.TryGetValue(renderer, out int subs))
                {
                    if (SubCounts.Count > 8192) SubCounts.Clear();
                    MeshFilter mf = renderer.GetComponent<MeshFilter>();
                    subs = mf != null && mf.sharedMesh != null ? mf.sharedMesh.subMeshCount : 1;
                    SubCounts[renderer] = subs;
                }
                Bounds b = renderer.bounds;
                geometry[i] = new Caster { R = renderer, B = b,
                    Radius = b.extents.magnitude, Subs = subs, Item = true };
            }
            d.CachedGeometry = geometry;
            d.GeometryPosition = pos;
            d.GeometryRotation = tr.rotation;
            d.GeometryScale = tr.lossyScale;
            d.GeometryVisibility = DropGeometryVisibility(d.Renderers);
            // An enabling/disabling subrenderer is a genuine geometry change.
            // Fold it into the face hash so the cached shadow redraws.
            d.GeometryHash = (Quantize(pos, 200f) * 7 + Quantize(tr.eulerAngles, 2f)) ^
                d.GeometryVisibility;
        }

        private static void AddCachedCasterGroup(Vector3 center, float radius, int hash, Caster[] geometry, int kind = 0)
        {
            if (!LitByAny(center, radius)) return;
            int start = Casters.Count;
            foreach (Caster caster in geometry)
                if (caster.R != null && caster.R.enabled && caster.R.gameObject.activeInHierarchy)
                    Casters.Add(caster);
            if (Casters.Count == start) return;
            if (_groupCount == Groups.Count) Groups.Add(new Group());
            Group g = Groups[_groupCount++];
            g.Center = center;
            g.Radius = radius;
            g.Hash = hash;
            g.Character = false;
            g.Volatile = hash == Time.frameCount;
            g.Kind = kind;
            g.Owner = null;
            g.Start = start;
            g.Count = Casters.Count - start;
        }

        // In reach of the light. A character only while it's well inside:
        // out near the edge the light is too dim to show its shadow.
        private static bool Within(Group g, Vector3 lp, float range)
        {
            float r = g.Character ? range : range + g.Radius;
            return (g.Center - lp).sqrMagnitude <= r * r;
        }

        // Where a moving thing's shadow from this light can fall: the thing itself and everything
        // behind it away from the light, out to the light's reach (no light, no shadow past
        // that), widening the way a shadow does. None of it in the camera's view: nothing to
        // draw. A face it leaves is redrawn without it (its face mask changes), so nothing stale stays.
        private static bool ShadowOnScreen(Plane[] view, Vector3 center, float radius, Vector3 lp, float range)
        {
            Vector3 d = center - lp;
            float dist = d.magnitude;
            Bounds b = new Bounds(center, Vector3.one * (2f * radius));
            if (dist > .01f && dist < range)
            {
                float spread = radius * range / Mathf.Max(dist, radius);
                b.Encapsulate(new Bounds(lp + d * (range / dist), Vector3.one * (2f * spread)));
            }
            return GeometryUtility.TestPlanesAABB(view, b);
        }

        // Characters cast moving shadows out to the light's whole range.
        // The fainter the light where the moving things are, the less often their shadows are
        // redrawn: every frame within half its range, then every 2nd, 3rd and 4th frame out to its
        // edge (by the nearest moving thing). No source: judgement values.
        private static int FaintEvery(float share) => share < .5f ? 1 : share < .7f ? 2 : share < .85f ? 3 : 4;

        // Dropped items come to rest, waiting to go into the cached maps together: once none has
        // come to rest for as long as resting takes (ItemSettle), or the first has waited as long as
        // a placed piece's moving shadow is kept (PlacementSeconds). In one frame, every face they
        // cover is redrawn once, not once an item.
        private static readonly List<DropCaster> SettleQueue = new List<DropCaster>();
        private static float _firstSettleQueued, _lastSettleQueued;
        private static void FlushSettled()
        {
            if (SettleQueue.Count == 0 ||
                Time.time - _lastSettleQueued < ItemSettle && Time.time - _firstSettleQueued < PlacementSeconds)
                return;
            foreach (DropCaster d in SettleQueue)
            {
                // moved again, taken or gone since: not now (it comes back when it rests again)
                if (d.Item == null || !d.Stable || d.Placed || d.Mounted || d.Body == null)
                    continue;
                if (!d.Body.IsSleeping()) { d.Stable = false; d.LastMotion = Time.time; continue; } // woken: it rests again first
                d.Loose = true;
                PlaceDrop(d);
                BridgeDrop(d); // the resting branch takes it off the every-frame list next frame
            }
            SettleQueue.Clear();
        }

        // Items farther than moving shadows reach (Distance + 30 m, as GatherCasters): every item in
        // the loaded area was checked each frame for as long as it lay there. Back on the every-frame
        // list once in reach; a second's walk is well inside the 30 m past the shadow distance.
        internal static readonly List<ItemDrop> FarItems = new List<ItemDrop>();
        private static void ReviewFarItems(Vector3 cam)
        {
            float far = Plugin.Distance + 30f, far2 = far * far;
            for (int i = FarItems.Count - 1; i >= 0; i--)
            {
                ItemDrop it = FarItems[i];
                if (it != null && (it.transform.position - cam).sqrMagnitude > far2) continue;
                if (it != null) Items.Add(it);
                FarItems[i] = FarItems[FarItems.Count - 1];
                FarItems.RemoveAt(FarItems.Count - 1);
            }
        }

        private void GatherCasters(Vector3 cam, List<Character> characters)
        {
            Casters.Clear();
            System.Array.Clear(s_casterMachine, 0, s_casterMachine.Length);
            _groupCount = 0;
            float far = Plugin.Distance + 30f;
            float far2 = far * far;
            foreach (Character c in characters)
            {
                if (c == null || (c.transform.position - cam).sqrMagnitude > far2)
                    continue;
                if (!CharacterRenderers.TryGetValue(c, out Renderer[] rs) || rs == null)
                    CharacterRenderers[c] = rs = System.Array.FindAll(c.GetComponentsInChildren<Renderer>(true), r => !SeeThrough(r));
                // Animated every frame: always redrawn (a pose check misses arms and legs).
                AddGroup(c.transform.position + Vector3.up, 1.2f, Time.frameCount, true, rs, true, KindCharacter);
            }
            for (int i = 0; i < Items.Count; i++)
            {
                ItemDrop it = Items[i];
                if (it == null || !it.isActiveAndEnabled) continue;
                Transform tr = it.transform;
                Vector3 pos = tr.position;
                if ((pos - cam).sqrMagnitude > far2)
                {
                    // out of shadow reach: looked at once a second (ReviewFarItems), not every frame
                    FarItems.Add(it);
                    Items[i] = Items[Items.Count - 1];
                    Items.RemoveAt(Items.Count - 1);
                    i--;
                    continue;
                }
                DropCaster d = GetDrop(it, pos);
                if (!d.Mounted && !d.Placed && it.IsPiece()) PlaceDrop(d);
                if (d.Mounted || d.Placed)
                {
                    // resting for good: off the every-frame list
                    d.CurrentPosition = pos;
                    Resting.Add(it);
                    Items[i] = Items[Items.Count - 1];
                    Items.RemoveAt(Items.Count - 1);
                    i--;
                    continue;
                }
                // Sleeping bodies may also move via ZDO/mod updates. Compare
                // against the LAST observed pose (even during transitions),
                // so continuously network-moved items never falsely settle.
                bool movedPose =
                    (pos - d.CurrentPosition).sqrMagnitude > 0.0004f ||
                    Quaternion.Angle(tr.rotation, d.CurrentRotation) > 0.5f;
                bool moving = (d.Body != null && !d.Body.IsSleeping()) || movedPose;
                // Moving-map cubemap faces are persistent: a settled item stays
                // present but its unchanged hash skips GPU re-rendering.
                // On pickup, the missing group invalidates its face instantly.
                if (moving)
                {
                    d.LastMotion = Time.time;
                    d.Stable = false;
                    d.CachedGeometry = null;
                    // falling, rolling, just dropped (a broken piece's food or wood): its shadow
                    // follows it every frame, not on the distant-light cadence, till it settles
                    _dropChangedFrame = Time.frameCount;
                }
                else if (!d.Stable && Time.time - d.LastMotion >= ItemSettle)
                {
                    d.Stable = true;
                    d.StaticPosition = pos;
                    d.StaticRotation = tr.rotation;
                    // Come to rest on the ground: into the cached maps like placed food, off the
                    // every-frame list (it was checked and drawn into the moving maps every frame for
                    // as long as it lay there). Its moving shadow stays till the lights in view have
                    // it (a placement); if it's moved again it comes back (ReviewResting).
                    // Not on its own: a broken build drops dozens that come to rest one after
                    // another, and each one redrew the same faces of every light in reach. They
                    // wait together (FlushSettled), keeping their moving shadow meanwhile.
                    if (!d.Mounted && d.Body != null && d.Body.IsSleeping())
                    {
                        if (SettleQueue.Count == 0) _firstSettleQueued = Time.time;
                        _lastSettleQueued = Time.time;
                        SettleQueue.Add(d);
                    }
                }
                d.CurrentPosition = pos;
                d.CurrentRotation = tr.rotation;
                // Fixed, settled dropped meshes keep exactly the same world
                // bounds and submesh counts. Cache them once, not every frame.
                // Exact pose/scale comparisons bypass caching for any change.
                if (d.Stable && d.CanCacheGeometry &&
                    (d.CachedGeometry == null || d.GeometryPosition != pos ||
                     d.GeometryRotation != tr.rotation || d.GeometryScale != tr.lossyScale ||
                     d.GeometryVisibility != DropGeometryVisibility(d.Renderers)))
                    CacheDropGeometry(d, tr, pos);
                if (d.Stable && d.CachedGeometry != null)
                    AddCachedCasterGroup(pos, ItemRadius, d.GeometryHash, d.CachedGeometry, KindDrop);
                else
                    AddGroup(pos, ItemRadius,
                        Quantize(pos, 200f) * 7 + Quantize(tr.eulerAngles, 2f),
                        false, d.Renderers, false, KindDrop);
            }
            FlushSettled();
            foreach (Swing w in Swings)
                AddGroup(w.Center, w.Radius, Time.frameCount, false, w.Renderers, false, KindSwing); // moving every frame of the swing
            // just placed: still, so drawn once into the moving maps, not every frame
            foreach (Placement p in Placements)
                if (p.Root != null && (p.Center - cam).sqrMagnitude <= far2)
                    AddGroup(p.Center, p.Radius, p.Hash, false, p.Renderers, true, KindSwing);
            AddParticleGroups(cam, far2);
            AddLogGroups(cam, far2);
            // A broken piece's falling chunks, for the few seconds they last: one group per piece (not
            // one per chunk), redrawn every frame only while a chunk still moves, at rest drawn once.
            // Breaking a lot made dozens of chunk groups, each redrawn every frame in every light.
            for (int i = Fragments.Count - 1; i >= 0; i--)
            {
                Fragment fr = Fragments[i];
                for (int k = fr.Renderers.Count - 1; k >= 0; k--)
                    if (fr.Renderers[k] == null) { fr.Renderers.RemoveAt(k); fr.Bodies.RemoveAt(k); fr.Array = null; }
                if (fr.Renderers.Count == 0) { Fragments[i] = Fragments[Fragments.Count - 1]; Fragments.RemoveAt(Fragments.Count - 1); continue; }
                Bounds b = fr.Renderers[0].bounds;
                bool moving = false;
                for (int k = 0; k < fr.Renderers.Count; k++)
                {
                    if (k > 0) b.Encapsulate(fr.Renderers[k].bounds);
                    Rigidbody body = fr.Bodies[k];
                    if (body != null && !body.IsSleeping()) moving = true;
                }
                if ((b.center - cam).sqrMagnitude > far2) continue;
                if (fr.Array == null || fr.Array.Length != fr.Renderers.Count) fr.Array = fr.Renderers.ToArray();
                AddGroup(b.center, b.extents.magnitude, moving ? Time.frameCount : fr.Id, false, fr.Array, true, KindDrop);
            }
            AddMachineGroups(cam, far);
            // A mounted item participates in the moving map ONLY during
            // the short static-cache handoff, like a closing gate.
            foreach (StandCaster s in PendingStands)
                if (s.Handoff && s.Stand != null && s.Stand.gameObject.activeInHierarchy &&
                    s.Geometry != null && s.Geometry.Length > 0 &&
                    (s.Center - cam).sqrMagnitude <
                        (far + s.Radius) * (far + s.Radius))
                    AddStandGroup(s);
        }

        // The chunks a broken piece falls apart into (Destructible.CreateFragments): copies of its
        // own models with its materials and a physics body, on the "effect" layer (which the static
        // maps never draw), each given 2 to 4 s (TimedDestruction). Vanilla Unity shadows them, so the
        // moving maps do too while they fall.
        private sealed class Fragment
        {
            internal readonly List<Renderer> Renderers = new List<Renderer>(8);
            internal readonly List<Rigidbody> Bodies = new List<Rigidbody>(8);
            internal Renderer[] Array;
            internal int Frame, Id;
            internal Vector3 At;
        }
        private static readonly List<Fragment> Fragments = new List<Fragment>(32);
        private static readonly int EffectLayer = LayerMask.NameToLayer("effect");

        internal static void Timed(TimedDestruction td)
        {
            GameObject go = td.gameObject;
            if (go.layer != EffectLayer || go.GetComponent<ZNetView>() != null || go.GetComponent<Rigidbody>() == null) return;
            MeshRenderer r = go.GetComponent<MeshRenderer>();
            if (r == null) return;
            // the chunks of one piece come in the same frame, close together: one group
            Vector3 at = go.transform.position;
            Fragment last = Fragments.Count > 0 ? Fragments[Fragments.Count - 1] : null;
            if (last == null || last.Frame != Time.frameCount || (last.At - at).sqrMagnitude > 9f)
            {
                last = new Fragment { Frame = Time.frameCount, Id = go.GetInstanceID(), At = at };
                Fragments.Add(last);
            }
            last.Renderers.Add(r);
            last.Bodies.Add(go.GetComponent<Rigidbody>());
        }

        private void AddStandGroup(StandCaster s)
        {
            int start = Casters.Count;
            foreach (Caster caster in s.Geometry)
                if (caster.R != null && caster.R.enabled &&
                    caster.R.gameObject.activeInHierarchy)
                    Casters.Add(caster);
            if (Casters.Count == start) return;
            if (_groupCount == Groups.Count) Groups.Add(new Group());
            Group g = Groups[_groupCount++];
            g.Center = s.Center;
            g.Radius = s.Radius;
            g.Hash = s.Version;
            g.Character = false;
            g.Volatile = false;
            g.Kind = KindStand;
            g.Owner = s.Stand;
            g.Start = start;
            g.Count = Casters.Count - start;
        }

        // Lights the scan below will give moving shadows this frame (same skips: not ready, tiny,
        // ultra tier, far over the cap, off screen). A group none of them reaches would be dropped
        // by Within anyway, so its renderers aren't read at all.
        private static readonly List<Vector4> GatherLights = new List<Vector4>(64);
        private void CollectGatherLights(Vector3 cam, float farMovingCut)
        {
            GatherLights.Clear();
            for (int sl = 0; sl < _slots.Length; sl++)
            {
                Tracked t = _slots[sl];
                if (t == null || !t.Ready || t.Light == null || !t.Light.isActiveAndEnabled)
                    continue;
                if (t.Tiny || sl >= UltraStart || sl >= _near && (t.Center - cam).sqrMagnitude > farMovingCut)
                    continue;
                Vector3 lp = !t.FakeFlame ? t.Light.transform.position : t.Center;
                float range = Range(t);
                if (!GeometryUtility.TestPlanesAABB(Frustum, new Bounds(lp, Vector3.one * (range * 2f))))
                    continue;
                GatherLights.Add(new Vector4(lp.x, lp.y, lp.z, range));
            }
        }

        // Lights on something with a body can be moved (a dropped torch, a ship's, a carried one);
        // a built piece's can't. Looked up once per light.
        private static bool Movable(Tracked t)
        {
            if (t.CanMove < 0)
                t.CanMove = (sbyte)(t.Body != null || t.Light.GetComponentInParent<Rigidbody>() != null ? 1 : 0);
            return t.CanMove == 1;
        }

        // Every moving shadow still up taken down, as a light with nothing moving in reach does it
        // in the moving pass. True if there was one.
        private bool TakeDownMoving()
        {
            bool any = false;
            for (int sl = 0; sl < _slots.Length; sl++)
            {
                if (_dynFacesLast[sl] == 0 && _dynActive[sl] <= 0.5f) continue;
                _dynFacesLast[sl] = 0;
                _dynActive[sl] = 0f;
                _nativeMovingActive[sl] = 0f;
                if (!_framePending) FreeDynSlot(sl);
                _pickupInvalidFaces[sl] = 0;
                any = true;
            }
            return any;
        }

        private static bool LitByAny(Vector3 c, float radius)
        {
            for (int i = 0; i < GatherLights.Count; i++)
            {
                Vector4 l = GatherLights[i];
                float dx = c.x - l.x, dy = c.y - l.y, dz = c.z - l.z, r = l.w + radius;
                if (dx * dx + dy * dy + dz * dz <= r * r) return true;
            }
            return false;
        }

        private void AddGroup(Vector3 center, float radius, int hash, bool character, Renderer[] rs, bool checkCasting, int kind = 0)
        {
            if (!LitByAny(center, radius))
                return;
            int start = Casters.Count;
            foreach (Renderer r in rs)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || checkCasting && r.shadowCastingMode == ShadowCastingMode.Off)
                    continue;
                if (!SubCounts.TryGetValue(r, out int subs))
                {
                    if (SubCounts.Count > 8192)
                        SubCounts.Clear();
                    subs = r is SkinnedMeshRenderer smr && smr.sharedMesh != null ? smr.sharedMesh.subMeshCount
                        : r.GetComponent<MeshFilter>() is MeshFilter mf && mf.sharedMesh != null ? mf.sharedMesh.subMeshCount : 1;
                    SubCounts[r] = subs;
                }
                Bounds rb = r.bounds;
                // swinging doors and pieces just placed: drawn as the cached maps draw them
                Casters.Add(new Caster { R = r, B = rb, Radius = rb.extents.magnitude, Subs = subs,
                    Rippled = kind == KindSwing ? RippledSubs(r, subs) : 0, Item = kind == KindDrop || kind == KindCharacter });
            }
            if (Casters.Count == start)
                return;
            if (_groupCount == Groups.Count)
                Groups.Add(new Group());
            Group g = Groups[_groupCount++];
            g.Center = center;
            g.Radius = radius;
            g.Hash = hash;
            g.Character = character;
            g.Volatile = hash == Time.frameCount;
            g.Kind = kind;
            g.Owner = null;
            g.Start = start;
            g.Count = Casters.Count - start;
        }

        private static RectInt Union(RectInt a, RectInt b)
        {
            if (a.width <= 0) return b;
            if (b.width <= 0) return a;
            int x = Mathf.Min(a.x, b.x), y = Mathf.Min(a.y, b.y);
            return new RectInt(x, y, Mathf.Max(a.xMax, b.xMax) - x, Mathf.Max(a.yMax, b.yMax) - y);
        }

        // Pixels of a face a box covers, 2 px padded; all of it if the box
        // reaches behind the light.
        private static RectInt ScreenRect(Matrix4x4 vp, Vector4 axisX, Vector4 axisY, Vector4 axisZ, Bounds b, int size)
        {
            float x0 = 1f, y0 = 1f, x1 = -1f, y1 = -1f;
            Vector3 c = b.center, e = b.extents;
            bool anyFront = false, crossesCameraPlane = false;
            // The projection is linear: each corner is the centre's projection plus or minus the
            // three axis columns times the extents. One full multiply instead of eight (this runs
            // for every moving caster, light and face, every frame); the same numbers.
            Vector4 pc = vp * new Vector4(c.x, c.y, c.z, 1f);
            // Only X, Y and homogeneous W affect this screen rectangle.
            // Avoid eight Vector4 corner constructions and unused Z math;
            // all eight AABB corners and the conservative plane test remain.
            float exx = axisX.x * e.x, exy = axisX.y * e.x, exw = axisX.w * e.x;
            float eyx = axisY.x * e.y, eyy = axisY.y * e.y, eyw = axisY.w * e.y;
            float ezx = axisZ.x * e.z, ezy = axisZ.y * e.z, ezw = axisZ.w * e.z;
            for (int i = 0; i < 8; i++)
            {
                float sx = (i & 1) != 0 ? 1f : -1f;
                float sy = (i & 2) != 0 ? 1f : -1f;
                float sz = (i & 4) != 0 ? 1f : -1f;
                float w = pc.w + sx * exw + sy * eyw + sz * ezw;
                if (w <= 0.01f)
                {
                    crossesCameraPlane = true;
                    continue;
                }
                anyFront = true;
                float invW = 1f / w;
                float x = (pc.x + sx * exx + sy * eyx + sz * ezx) * invW;
                float y = (pc.y + sx * exy + sy * eyy + sz * ezy) * invW;
                x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x);
                y0 = Mathf.Min(y0, y); y1 = Mathf.Max(y1, y);
            }
            // Perspective w is affine over the convex AABB. If ALL corners
            // are behind the camera, the whole box is behind it: zero pixels.
            // A box crossing the camera plane is still conservatively FULL.
            if (!anyFront)
                return default;
            if (crossesCameraPlane)
                return new RectInt(0, 0, size, size);
            // Four native moving PCF comparisons sample +/- 1/128 in
            // cubemap direction, then hardware bilinear taps adjacent texels.
            // The old 2-pixel scissor margin could leave stale depth at a
            // moving silhouette fringe. Pad the dirty region to include the
            // filter footprint without rendering the complete face.
            int pad = Mathf.Max(4, size / 128 + 2);
            int px0 = Mathf.Clamp(Mathf.FloorToInt((x0 * 0.5f + 0.5f) * size) - pad, 0, size);
            int py0 = Mathf.Clamp(Mathf.FloorToInt((y0 * 0.5f + 0.5f) * size) - pad, 0, size);
            int px1 = Mathf.Clamp(Mathf.CeilToInt((x1 * 0.5f + 0.5f) * size) + pad, 0, size);
            int py1 = Mathf.Clamp(Mathf.CeilToInt((y1 * 0.5f + 0.5f) * size) + pad, 0, size);
            return px1 > px0 && py1 > py0 ? new RectInt(px0, py0, px1 - px0, py1 - py0) : default;
        }

        // Reporting piggybacks on the already-existing LateUpdate -> Stats call.
        private static int Quantize(Vector3 v, float scale) =>
            Mathf.RoundToInt(v.x * scale) * 73856093 ^ Mathf.RoundToInt(v.y * scale) * 19349663 ^ Mathf.RoundToInt(v.z * scale) * 83492791;

        // Cube faces (+X -X +Y -Y +Z -Z) a sphere of the given radius at
        // offset d from the light can appear in (a face's sides are 45 degree
        // planes: the sphere reaches past one within radius * sqrt 2).
        private static int FacesFor(Vector3 d, float radius)
        {
            // Same six half-space tests as before, without Vector3
            // indexer/modulo operations in the light x caster hot path.
            float x = d.x, y = d.y, z = d.z;
            float ax = Mathf.Abs(x), ay = Mathf.Abs(y), az = Mathf.Abs(z);
            float xOther = Mathf.Max(ay, az);
            float yOther = Mathf.Max(az, ax);
            float zOther = Mathf.Max(ax, ay);
            float margin = radius * 1.4143f;
            int faces = 0;
            if (x + radius > 0f && x + margin >= xOther) faces |= 1;
            if (x - radius < 0f && -x + margin >= xOther) faces |= 2;
            if (y + radius > 0f && y + margin >= yOther) faces |= 4;
            if (y - radius < 0f && -y + margin >= yOther) faces |= 8;
            if (z + radius > 0f && z + margin >= zOther) faces |= 16;
            if (z - radius < 0f && -z + margin >= zOther) faces |= 32;
            return faces;
        }

    }
}
