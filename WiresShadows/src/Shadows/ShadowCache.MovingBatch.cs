using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // ---- Moving shadows batched over lights ----
        // Each frame's moving faces, from all lights, each in a scratch slot of its own, then every
        // moving object drawn once for all of them (WireShadowFrontBack "WIREGSBATCH"): a character in
        // reach of a dozen lights would otherwise be a dozen draws per part. The faces are then converted
        // into each light's moving map. Without the pass (no geometry shaders) there are no moving shadows.
        internal const int ScratchCubes = 4; // face slots per batch: 24 (picked); more lights than that: another batch
        private struct Entry { public Matrix4x4 Vp; public Vector4 Center; public Vector4 Extra; } // 96 bytes
        private struct Job { public Tracked T; public int Slice, Cube, Face; public RectInt Touched; }
        private static int s_batchPass = -2;
        private int _slotUsed;
        private readonly int[] _faceSlot = new int[MaxSlots * 6];
        private static Entry[] s_entries = new Entry[512], s_sorted = new Entry[512];
        private static int s_entryCount, s_sortedCount;
        private static ComputeBuffer s_entryBuf;
        private static int[] s_casterListIndex = new int[256];
        private static readonly List<List<int>> s_casterLists = new List<List<int>>();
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
                    if (_casterMaterial == null && CasterShader != null)
                        _casterMaterial = new Material(CasterShader) { hideFlags = HideFlags.HideAndDontSave };
                    s_batchPass = _casterMaterial != null && SystemInfo.supportsGeometryShaders ? _casterMaterial.FindPass("WIREGSBATCH") : -1;
                }
                return s_batchPass >= 0 && _movScratch != null;
            }
        }

        // The scratch slice of a light's face (rectBase = its slot * 6): its batch slot.
        private int FaceSlice(int rectBase, int f) => _faceSlot[rectBase + f];

        private static Matrix4x4 s_faceVp;
        private static Vector4 s_faceCenter;
        private static int s_faceLight, s_faceZero;
        private static readonly Dictionary<int,int> s_faceCounts = new Dictionary<int,int>();

        // A scratch face is assigned once per flush. All entries on it
        // differ only by their machine visibility counter.
        private static void BeginMovingFace(Matrix4x4 vp,Vector4 center,int light)
        {
            s_faceVp=vp;s_faceCenter=center;s_faceLight=light;
            s_faceZero=-1;s_faceCounts.Clear();
        }
        private static int NewFaceEntry(int count)
        {
            if(s_entryCount==s_entries.Length)System.Array.Resize(ref s_entries,s_entries.Length*2);
            int id=s_entryCount++;
            s_entries[id]=new Entry{Vp=s_faceVp,Center=s_faceCenter,Extra=new Vector4(count,s_faceLight,0,0)};
            return id;
        }
        private static void AddEntry(int caster,int count)
        {
            int id;
            if(count==0)
            {
                if(s_faceZero<0)s_faceZero=NewFaceEntry(0);
                id=s_faceZero;
            }
            else if(!s_faceCounts.TryGetValue(count,out id))
            {
                id=NewFaceEntry(count);s_faceCounts.Add(count,id);
            }
            if(caster>=s_casterListIndex.Length)
                System.Array.Resize(ref s_casterListIndex,Mathf.NextPowerOfTwo(caster+1));
            int index=s_casterListIndex[caster]-1;
            if(index<0)
            {
                index=s_casterOrder.Count;
                if(index==s_casterLists.Count)s_casterLists.Add(new List<int>(8));
                s_casterListIndex[caster]=index+1;s_casterOrder.Add(caster);
            }
            s_casterLists[index].Add(id);
        }
        private struct MovingClear { internal int Slice; internal RectInt Rect; }
        private static readonly List<MovingClear> s_movingClears = new List<MovingClear>(24);
        private static readonly Job[] s_directJobs = new Job[ScratchCubes * 6];
        private static readonly float[] s_directInv = new float[ScratchCubes * 6];
        private static readonly Vector4[] s_directRects = new Vector4[ScratchCubes * 6];
        private static readonly int MovingRectsId = Shader.PropertyToID("_WireMovingRects");
        private static int s_depthPass = -2, s_sheetDepthPass = -2, s_rippleDepthPass = -2, s_clearDepthPass = -2;

        private static void QueueMovingClear(int slice, RectInt rect)
        {
            s_movingClears.Add(new MovingClear { Slice = slice, Rect = rect });
        }

        // Every scratch slot must have exactly one native destination and
        // exactly the same published rectangle.
        // False where the device or an incomplete allocation rules this out.
        private bool TryDirectMovingBatch(out RenderTexture target)
        {
            target = null;
            if (s_jobs.Count == 0 || s_jobs.Count != s_movingClears.Count ||
                _nativeMovingFailed || !SystemInfo.usesReversedZBuffer ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
                _casterMaterial == null || _combine == null) return false;
            if (s_depthPass == -2)
            {
                s_depthPass = _casterMaterial.FindPass("WIREGSDEPTH");
                s_sheetDepthPass = _casterMaterial.FindPass("WIRESHEETDEPTH");
                s_rippleDepthPass = _combine.FindPass("WIRE_MOVING_RIPPLE_DEPTH");
                s_clearDepthPass = _combine.FindPass("WIRE_CLEAR_NATIVE_DEPTH");
            }
            if (s_depthPass < 0 || s_sheetDepthPass < 0 || s_rippleDepthPass < 0 || s_clearDepthPass < 0) return false;
            RenderTexture dst = _movingMaps;
            if (dst == null || !dst.IsCreated() || dst.depth != 16 ||
                dst.depthStencilFormat != UnityEngine.Experimental.Rendering.GraphicsFormat.D16_UNorm ||
                dst.dimension != TextureDimension.CubeArray || dst.width != _movScratch.width) return false;
            int mask = 0, size = dst.width;
            for (int index = 0; index < s_jobs.Count; index++)
            {
                Job j = s_jobs[index];
                if (j.Slice < 0 || j.Slice >= s_directJobs.Length ||
                    j.Cube < 0 || j.Face < 0 || j.Face >= 6 || j.Cube * 6 + j.Face >= dst.volumeDepth ||
                    (mask & (1 << j.Slice)) != 0) return false;
                float range = Mathf.Max(1f, Range(j.T));
                if (float.IsNaN(range) || float.IsInfinity(range) || range > 60000f) return false;
                for (int prior = 0; prior < index; prior++)
                    if (s_jobs[prior].Cube == j.Cube && s_jobs[prior].Face == j.Face) return false;
                s_directJobs[j.Slice] = j;
                s_directInv[j.Slice] = 1f / range;
                Rect? only = PartialFaceRegion(j.Touched, size);
                s_directRects[j.Slice] = only.HasValue
                    ? new Vector4(only.Value.xMin, only.Value.yMin, only.Value.xMax, only.Value.yMax)
                    : new Vector4(0, 0, size, size);
                mask |= 1 << j.Slice;
            }
            int clearMask = 0;
            foreach (MovingClear clear in s_movingClears)
            {
                if (clear.Slice < 0 || clear.Slice >= s_directJobs.Length ||
                    (mask & (1 << clear.Slice)) == 0 || (clearMask & (1 << clear.Slice)) != 0 ||
                    !clear.Rect.Equals(s_directJobs[clear.Slice].Touched)) return false;
                clearMask |= 1 << clear.Slice;
            }
            if (clearMask != mask) return false;
            for (int i = 0; i < s_entryCount; i++)
            {
                int slice = (int)s_entries[i].Center.w;
                if (slice < 0 || slice >= s_directJobs.Length || (mask & (1 << slice)) == 0) return false;
            }
            foreach (RippledFace face in s_movingFaces)
                if (face.Slice < 0 || face.Slice >= s_directJobs.Length || (mask & (1 << face.Slice)) == 0) return false;
            target = dst;
            return true;
        }

        private void BeginDirectMovingBatch(RenderTexture target)
        {
            foreach (MovingClear clear in s_movingClears)
            {
                Job j = s_directJobs[clear.Slice];
                _frameCb.SetRenderTarget(new RenderTargetIdentifier(target, 0, CubemapFace.Unknown, j.Cube * 6 + j.Face));
                Rect? only = PartialFaceRegion(clear.Rect, target.width);
                if (only.HasValue)
                {
                    _frameCb.EnableScissorRect(only.Value);
                    _frameCb.DrawProcedural(Matrix4x4.identity, _combine, s_clearDepthPass, MeshTopology.Triangles, 3);
                    _frameCb.DisableScissorRect();
                }
                else _frameCb.ClearRenderTarget(true, false, Color.clear, 1f); // 1 is far: Unity turns it round for reversed depth
            }
            // Entries are still local to this flush; all interning/upload
            // happens later. Preserve every caster, face, counter and order.
            for (int i = 0; i < s_entryCount; i++)
            {
                Entry e = s_entries[i];
                int slice = (int)e.Center.w;
                Job j = s_directJobs[slice];
                e.Center.w = j.Cube * 6 + j.Face;
                e.Extra.z = s_directInv[slice];
                e.Extra.w = slice;
                s_entries[i] = e;
            }
            _frameCb.SetGlobalVectorArray(MovingRectsId, s_directRects);
        }

        private void ClearMovingScratch()
        {
            foreach (MovingClear clear in s_movingClears)
                ClearDistanceFace(_frameCb, new RenderTargetIdentifier(_movScratch, 0, CubemapFace.Unknown, clear.Slice),
                    PartialFaceRegion(clear.Rect, _movScratch.width));
        }

        // Draws what was recorded since the last flush, then converts those faces; the slots are free again.
        private void FlushBatch()
        {
            bool direct = TryDirectMovingBatch(out RenderTexture target);
            if (direct) BeginDirectMovingBatch(target);
            else ClearMovingScratch();
            int batchPass = direct ? s_depthPass : s_batchPass;
            if (s_casterOrder.Count > 0)
            {
                _frameCb.SetRenderTarget(new RenderTargetIdentifier(direct ? target : _movScratch, 0, CubemapFace.Unknown, -1));
                bool counting = s_counting.Count > 0 && s_seenBuf != null;
                if (counting) _frameCb.SetRandomWriteTarget(1, s_seenBuf);
                s_entrySpans.Clear();
                for (int o = 0; o < s_casterOrder.Count; o++)
                {
                    int k = s_casterOrder[o];
                    List<int> list = s_casterLists[o];
                    Caster c = Casters[k];
                    // Preserve the existing restrictions on instance merging.
                    Mesh mesh = c.Chunks == null && c.Sheet == null && c.Rippled == 0
                        ? ShadowMesh(c.R) : null;
                    if (mesh != null && (mesh.subMeshCount != c.Subs || c.R.HasPropertyBlock())) mesh = null;
                    bool itemMaterials = c.Item && c.Sheet == null && c.Chunks == null;
                    if (itemMaterials) PrepareMovingItemMaterials(c.R, c.Subs, c.Rippled, _casterMaterial);
                    for (int at = 0; at < list.Count; at += 6)
                    {
                        int n = Mathf.Min(6, list.Count - at);
                        int first = InternShadowEntries(list, at, n);
                        if (c.Sheet != null || c.Chunks != null)
                        {
                            BindShadowEntries(_frameCb, first, n);
                            if (c.Sheet != null) _frameCb.DrawRenderer(c.R, c.Sheet, 0, direct ? s_sheetDepthPass : s_sheetPass);
                            else DrawChunks(c.Chunks, batchPass);
                            continue;
                        }
                        for (int sub = 0; sub < c.Subs; sub++)
                            if ((c.Rippled & (1 << sub)) == 0)
                                QueueShadowDraw(_frameCb, c.R, mesh, itemMaterials ? s_shadowPartMats[sub] : _casterMaterial, sub, batchPass, first, n);
                    }
                    list.Clear();
                }
                s_shadowPartMats.Clear();
                FlushShadowDraws(_frameCb);
                s_entrySpans.Clear();
                if (counting) _frameCb.ClearRandomWriteTargets();
            }
            foreach(int caster in s_casterOrder)s_casterListIndex[caster]=0;
            s_casterOrder.Clear();
            s_entryCount = 0;
            DrawRippledMoving(direct ? target : null);
            if (!direct)
                foreach (Job j in s_jobs)
                    QueueNativeMovingFace(j.T, _movScratch, j.Slice, j.Cube, j.Face, j.Touched);
            s_jobs.Clear();
            s_movingClears.Clear();
            System.Array.Clear(s_directJobs, 0, s_directJobs.Length);
            _slotUsed = 0;
        }

        private static void PrepareMovingItemMaterials(Renderer r, int subs, int rippled, Material plain)
        {
            s_shadowPartMats.Clear();
            Material[] cuts = null;
            bool read = false;
            for (int sub = 0; sub < subs; sub++)
            {
                if ((rippled & (1 << sub)) != 0) { s_shadowPartMats.Add(null); continue; }
                if (!read) { cuts = ItemCuts(r); read = true; }
                s_shadowPartMats.Add(cuts != null && sub < cuts.Length && cuts[sub] != null ? cuts[sub] : plain);
            }
        }
        private static readonly List<Material> s_shadowPartMats = new List<Material>(8);

        // Equal light-face spans share one GPU upload and draw-queue key.
        // A hash collision can only miss sharing, never substitute geometry.
        // Exact identity of up to six already interned face records.
        // Collisions cannot evict other spans.
        private struct EntrySpan : System.IEquatable<EntrySpan>
        {
            private int n,a,b,c,d,e,f;
            internal EntrySpan(List<int> list,int at,int count)
            {
                n=count;a=list[at];b=count>1?list[at+1]:0;c=count>2?list[at+2]:0;
                d=count>3?list[at+3]:0;e=count>4?list[at+4]:0;f=count>5?list[at+5]:0;
            }
            public bool Equals(EntrySpan o)=>n==o.n&&a==o.a&&b==o.b&&c==o.c&&d==o.d&&e==o.e&&f==o.f;
            public override int GetHashCode()
            {
                unchecked{return ((((((n*31+a)*31+b)*31+c)*31+d)*31+e)*31+f);}
            }
        }
        private static readonly Dictionary<EntrySpan,int> s_entrySpans=new Dictionary<EntrySpan,int>();
        private static int InternShadowEntries(List<int> list,int at,int n)
        {
            var key=new EntrySpan(list,at,n);
            if(s_entrySpans.TryGetValue(key,out int first))return first;
            int start=s_sortedCount;
            if(start+n>s_sorted.Length)System.Array.Resize(ref s_sorted,Mathf.NextPowerOfTwo(start+n));
            for(int i=0;i<n;i++)s_sorted[s_sortedCount++]=s_entries[list[at+i]];
            s_entrySpans.Add(key,start);
            return start;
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



        private static readonly List<LightCaster> FaceRenderers = new List<LightCaster>();
        private static readonly List<RectInt> FaceRects = new List<RectInt>();
        private const int VolatileBit = 1 << 6; // in LightCaster.Mask: the caster's group is redrawn every frame
        // Populated while computing per-light face hashes. Drawing uses the
        // EXACT same frame's membership, eliminating a second spatial pass
        // over all moving groups for every light requiring redraw.
        // Lists grow once per slot and are reused without per-frame allocation.
        private struct MovingGroupFaces { internal int Group, Start, Tested, Faces; }

        // Which sides of each light's cube each moving thing in its reach falls on.
        private readonly List<int> _testSlots = new List<int>(MaxSlots);
        private readonly List<int>[] _testGroups = new List<int>[MaxSlots];
        private readonly Vector3[] _testFrom = new Vector3[MaxSlots];

        private void TestLight(int sl, Vector3 lp, float[] reach, Vector3 centre, float wallRange)
        {
            List<MovingGroupFaces> groupsForLight = _groupsBySlot[sl];
            List<byte> masks = _masksBySlot[sl];
            List<int> groups = _testGroups[sl];
            for (int n = 0; n < groups.Count; n++)
            {
                int g = groups[n];
                Group grp = Groups[g];
                int gf = 0, start = masks.Count;
                for (int k = grp.Start, end = grp.Start + grp.Count; k < end; k++)
                {
                    Caster c = Casters[k];
                    int mask = c.Faces(lp);
                    // behind this light's walls: it changes nothing there
                    if (mask != 0 && reach != null && BehindWalls(reach, c.B.center - centre, c.Radius, wallRange))
                        mask = 0;
                    masks.Add((byte)mask);
                    gf |= mask;
                    if (gf == 63) break; // all cube faces proven covered
                }
                int tested = masks.Count - start;
                if (gf == 0) { masks.RemoveRange(start, tested); continue; }
                groupsForLight.Add(new MovingGroupFaces { Group = g, Start = start, Tested = tested, Faces = gf });
            }
        }
        private readonly List<MovingGroupFaces>[] _groupsBySlot = new List<MovingGroupFaces>[MaxSlots];
        private readonly List<byte>[] _masksBySlot = new List<byte>[MaxSlots];
        // One contiguous membership record rather than parallel caster/mask lists.
        private struct LightCaster
        {
            internal int Index, Mask;
            // Low seven bits retain the original face/volatile mask.
            // MaxPairs is 1024, so the complete machine counter fits above them.
            internal int Counter => Mask >> 7;
            internal LightCaster(int index, int mask, int counter) { Index = index; Mask = mask | (counter << 7); }
        }
        private static readonly List<LightCaster> s_lightCasters = new List<LightCaster>();

        // Moving casters, gathered once a frame: a group per character, loose
        // item, swinging door and the preview, with each renderer's bounds and
        // submesh count, so the lights don't each look them up again.
        private struct Caster
        {
            internal Renderer R;
            internal Bounds B;
            internal int Subs;
            internal float Radius;
            internal Material Sheet;     // a particle system: drawn as cut-out sprites (WIRESHEETBATCH)
            internal int Rippled;        // the parts whose surface moves, a bit each: drawn apart (DrawRippledMoving)
            internal bool Item;          // an item (on a stand, dropped) or a character: its cut-out parts keep their holes (ItemDraw)
            internal Fragment Chunks;    // a broken piece's chunks, all of them as this one caster (DrawChunks)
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
            internal bool Follow; // drawn every frame in the lights it reaches
            // what it is: a machine's group is skipped by a light that saw it hidden (MachineHiddenFrom)
            internal int Kind;
            internal Machine Machine;
            internal Object Owner; // the stand of a mounted item's group: its own light skips it
            internal int Start, Count;
        }

        internal const int KindCharacter = 1, KindSwing = 2, KindMachine = 4, KindDrop = 8, KindStand = 32;
        private static readonly List<Caster> Casters = new List<Caster>();
        private static readonly List<Group> Groups = new List<Group>();
        private static int _groupCount;

        private static readonly ShadowSpatialIndex<int> s_movingIndex = new ShadowSpatialIndex<int>();
        private static readonly List<int> MovingGridQuery = new List<int>(128);
        private static readonly List<int> s_orderedGroups = new List<int>(32);
        private static bool s_gridReady, s_directReady;
        private static void ResetMovingGroupGrid()
        {
            s_gridReady = s_directReady = false;
        }
        private static List<int> MovingGroupCandidates(Vector3 lightPosition, float range)
        {
            if (_groupCount <= 32)
            {
                if (!s_directReady)
                {
                    s_orderedGroups.Clear();
                    for(int g=0;g<_groupCount;g++) s_orderedGroups.Add(g);
                    s_directReady=true;
                }
                return s_orderedGroups;
            }
            if (!s_gridReady)
            {
                s_movingIndex.Clear();
                for(int g=0;g<_groupCount;g++)
                {
                    Group group=Groups[g];
                    s_movingIndex.Add(g,group.Center,group.Radius);
                }
                s_gridReady=true;
            }
            s_movingIndex.Query(lightPosition,range,MovingGridQuery);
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
                int subs = CachedSubCount(renderer, false);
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

        // The next group, holding the casters added since start.
        private static void NewGroup(Vector3 center, float radius, int hash, bool character, bool volatileHash, int kind, Object owner, int start)
        {
            if (_groupCount == Groups.Count) Groups.Add(new Group());
            Group g = Groups[_groupCount++];
            g.Center = center;
            g.Radius = radius;
            g.Hash = hash;
            g.Character = character;
            g.Volatile = volatileHash;
            g.Follow = false;
            g.Kind = kind;
            g.Owner = owner;
            g.Machine = null;
            g.Start = start;
            g.Count = Casters.Count - start;
        }

        private static void AddCachedCasterGroup(Vector3 center, float radius, int hash, Caster[] geometry, int kind = 0)
        {
            if (!LitByAny(center, radius)) return;
            int start = Casters.Count;
            foreach (Caster caster in geometry)
                if (caster.R != null && caster.R.enabled && caster.R.gameObject.activeInHierarchy)
                    Casters.Add(caster);
            if (Casters.Count == start) return;
            NewGroup(center, radius, hash, false, hash == Time.frameCount, kind, null, start);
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
        // the loaded area would be checked each frame for as long as it lay there. Back on the every-frame
        // list once in reach; a second's walk is well inside the 30 m past the shadow distance.
        internal static readonly List<ItemDrop> FarItems = new List<ItemDrop>();
        // Items out of shadow reach come back when the camera has moved far enough for one to be in it.
        private static Vector3 s_farFrom;
        private static float s_farRoom, s_farUsed;

        private static bool FarMayBeNear(Vector3 cam) =>
            Plugin.MovingDistance + 30f != s_farUsed || (cam - s_farFrom).sqrMagnitude > s_farRoom * s_farRoom;

        private static void NoteFar(Vector3 pos, float far) =>
            s_farRoom = Mathf.Min(s_farRoom, Mathf.Max(0f, Vector3.Distance(pos, s_farFrom) - far));

        private static void ReviewFarItems(Vector3 cam)
        {
            float far = s_farUsed = Plugin.MovingDistance + 30f, far2 = far * far;
            s_farFrom = cam;
            s_farRoom = float.MaxValue;
            for (int i = FarItems.Count - 1; i >= 0; i--)
            {
                ItemDrop it = FarItems[i];
                if (it != null && (it.transform.position - cam).sqrMagnitude > far2) { NoteFar(it.transform.position, far); continue; }
                if (it != null) Items.Add(it);
                FarItems[i] = FarItems[FarItems.Count - 1];
                FarItems.RemoveAt(FarItems.Count - 1);
            }
        }

        private void GatherCasters(Vector3 cam, List<Character> characters)
        {
            ResetRippleRanges();
            s_movingRippleDescriptors.Clear();
            Casters.Clear();
            foreach (Group group in s_machineGroups) group.Machine = null;
            s_machineGroups.Clear();
            _groupCount = 0;
            float far = Plugin.MovingDistance + 30f;
            float far2 = far * far;
            foreach (Character c in characters)
            {
                if (c == null || (c.transform.position - cam).sqrMagnitude > far2)
                    continue;
                if (!CharacterRenderers.TryGetValue(c, out Renderer[] rs) || rs == null)
                    CharacterRenderers[c] = rs = System.Array.FindAll(PartsOf(c), r => r != null && !SeeThrough(r));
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
                    // out of shadow reach: looked at again once the camera is close enough (ReviewFarItems)
                    if (FarItems.Count == 0) { s_farFrom = cam; s_farRoom = float.MaxValue; s_farUsed = far; }
                    NoteFar(pos, far);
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
                }
                else if (!d.Stable && Time.time - d.LastMotion >= ItemSettle)
                {
                    d.Stable = true;
                    // Come to rest on the ground: into the cached maps like placed food, off the
                    // every-frame list (on it, it's checked and drawn into the moving maps every frame for
                    // as long as it lies there). Its moving shadow stays till the lights in view have
                    // it (a placement); if it's moved again it comes back (ItemStirred).
                    // Not on its own: a broken build drops dozens that come to rest one after
                    // another, and each one would redraw the same faces of every light in reach. They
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
                {
                    int before = _groupCount;
                    AddGroup(pos, ItemRadius,
                        Quantize(pos, 200f) * 7 + Quantize(tr.eulerAngles, 2f),
                        false, d.Renderers, false, KindDrop);
                    // falling, rolling, just dropped (a broken piece's food or wood): its shadow follows
                    // it every frame in the lights it's in reach of, not on the distant-light cadence
                    if (moving && _groupCount > before) Groups[before].Follow = true;
                }
            }
            FlushSettled();
            foreach (Swing w in Swings)
                AddGroup(w.Center, w.Radius, Time.frameCount, false, w.Renderers, false, KindSwing); // moving every frame of the swing
            // just placed: still, so drawn once into the moving maps, not every frame
            foreach (Placement p in Placements)
                if (p.Root != null && (p.Center - cam).sqrMagnitude <= far2)
                    AddGroup(p.Center, p.Radius, p.Hash, false, p.Renderers, true, KindSwing, placement: true, owner: p.Root);
            AddParticleGroups(cam, far2);
            AddLogGroups(cam, far2);
            AddCorpseGroups(cam, far2);
            // A broken piece's falling chunks, for the few seconds they last: one group per piece (not
            // one per chunk), redrawn every frame only while a chunk still moves, at rest drawn once.
            // Breaking a lot would make dozens of chunk groups, each redrawn every frame in every light.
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
                AddChunkGroup(fr, b, moving ? Time.frameCount : fr.Id);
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
            internal Renderer[] Array; // null: the chunks changed, sorted by model again (SortChunks)
            internal int Frame, Id;
            internal Vector3 At;
            // The chunks by model: one instanced draw per model and part, for up to six light faces.
            internal readonly List<Mesh> Meshes = new List<Mesh>(4);
            internal readonly List<List<Renderer>> ByMesh = new List<List<Renderer>>(4);
            internal readonly List<Matrix4x4[]> Mats = new List<Matrix4x4[]>(4);
            internal int MatFrame = -1;
        }

        // A broken piece's chunks drawn one at a time would make a stone wall falling from above you dozens
        // of draws for every light face it passed, every frame. Chunks are copies of the piece's own
        // few models, so each model is drawn once with all its chunks (GPU instancing).
        private static void SortChunks(Fragment fr)
        {
            fr.Array = fr.Renderers.ToArray();
            fr.Meshes.Clear(); fr.ByMesh.Clear(); fr.Mats.Clear();
            foreach (Renderer r in fr.Renderers)
            {
                if (r.shadowCastingMode == ShadowCastingMode.Off) continue;
                Mesh mesh = r.GetComponent<MeshFilter>() is MeshFilter mf ? mf.sharedMesh : null;
                if (mesh == null) continue;
                int at = fr.Meshes.IndexOf(mesh);
                if (at < 0) { at = fr.Meshes.Count; fr.Meshes.Add(mesh); fr.ByMesh.Add(new List<Renderer>(4)); fr.Mats.Add(null); }
                fr.ByMesh[at].Add(r);
            }
            for (int i = 0; i < fr.Meshes.Count; i++) fr.Mats[i] = new Matrix4x4[fr.ByMesh[i].Count];
            fr.MatFrame = -1;
        }

        private void AddChunkGroup(Fragment fr, Bounds b, int hash)
        {
            float radius = b.extents.magnitude;
            if (!LitByAny(b.center, radius)) return;
            if (fr.Array == null || fr.Array.Length != fr.Renderers.Count) SortChunks(fr);
            if (fr.Meshes.Count == 0) return;
            int start = Casters.Count;
            Casters.Add(new Caster { R = fr.Renderers[0], B = b, Radius = radius, Chunks = fr });
            NewGroup(b.center, radius, hash, false, hash == Time.frameCount, KindDrop, null, start);
        }

        private void DrawChunks(Fragment fr, int pass)
        {
            if (fr.MatFrame != Time.frameCount)
            {
                fr.MatFrame = Time.frameCount;
                for (int i = 0; i < fr.Meshes.Count; i++)
                {
                    List<Renderer> rs = fr.ByMesh[i];
                    Matrix4x4[] m = fr.Mats[i];
                    for (int k = 0; k < rs.Count; k++) m[k] = rs[k] != null ? rs[k].localToWorldMatrix : Matrix4x4.zero;
                }
            }
            if (!_casterMaterial.enableInstancing) _casterMaterial.enableInstancing = true;
            for (int i = 0; i < fr.Meshes.Count; i++)
            {
                Mesh mesh = fr.Meshes[i];
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                    _frameCb.DrawMeshInstanced(mesh, sub, _casterMaterial, pass, fr.Mats[i], Mathf.Min(fr.Mats[i].Length, 1023));
            }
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


        // The dead. A ragdoll is on the "effect" layer, which the cached maps never draw, and it's
        // networked, so it isn't a broken piece's chunk either: into the moving maps, redrawn while
        // any of it still moves.
        private sealed class Corpse
        {
            internal GameObject Go;
            internal Rigidbody[] Bodies;
            internal Renderer[] Renderers;
            internal int Parts;
            internal Vector3 At;
        }
        private static readonly List<Corpse> Corpses = new List<Corpse>(16);

        internal static void CorpseMade(Ragdoll ragdoll)
        {
            if (!ZNetView.m_forceDisableInit)
                Corpses.Add(new Corpse { Go = ragdoll.gameObject, Bodies = ragdoll.GetComponentsInChildren<Rigidbody>() });
        }

        private void AddCorpseGroups(Vector3 cam, float far2)
        {
            for (int i = Corpses.Count - 1; i >= 0; i--)
            {
                Corpse c = Corpses[i];
                if (c.Go == null) { Corpses[i] = Corpses[Corpses.Count - 1]; Corpses.RemoveAt(Corpses.Count - 1); continue; }
                // what it wore is put on it after it appears
                if (c.Go.transform.hierarchyCount != c.Parts)
                {
                    c.Parts = c.Go.transform.hierarchyCount;
                    c.Renderers = System.Array.FindAll(c.Go.GetComponentsInChildren<Renderer>(true), r => !SeeThrough(r));
                }
                Bounds b = default;
                bool any = false;
                foreach (Renderer r in c.Renderers)
                {
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    if (any) b.Encapsulate(r.bounds);
                    else { b = r.bounds; any = true; }
                }
                if (!any || (b.center - cam).sqrMagnitude > far2) continue;
                bool moving = b.center != c.At;
                c.At = b.center;
                foreach (Rigidbody body in c.Bodies)
                    if (body != null && !body.IsSleeping()) { moving = true; break; }
                AddGroup(b.center, b.extents.magnitude, moving ? Time.frameCount : c.Go.GetInstanceID(), true, c.Renderers, true, KindCharacter);
            }
        }

        private void AddStandGroup(StandCaster s)
        {
            int start = Casters.Count;
            foreach (Caster caster in s.Geometry)
                if (caster.R != null && caster.R.enabled &&
                    caster.R.gameObject.activeInHierarchy)
                    Casters.Add(caster);
            if (Casters.Count == start) return;
            NewGroup(s.Center, s.Radius, s.Version, false, false, KindStand, s.Stand, start);
        }

        // Lights the scan below will give moving shadows this frame (same skips: not ready, tiny,
        // off screen). A group none of them reaches would be dropped
        // by Within anyway, so its renderers aren't read at all.
        private static readonly Vector4[] s_gatherLights = new Vector4[MaxSlots];
        private static int s_gatherLightCount;
        private void CollectGatherLights()
        {
            s_gatherLightCount = 0;
            for (int sl = 0; sl < _slots.Length; sl++)
            {
                Tracked t = _slots[sl];
                if (t == null || !t.Ready || t.Light == null || !t.Light.isActiveAndEnabled)
                    continue;
                if (!_mayMove[sl])
                    continue;
                Vector3 lp = !t.FakeFlame ? t.Light.transform.position : t.Center;
                float range = Range(t);
                if (!GeometryUtility.TestPlanesAABB(Frustum, new Bounds(lp, Vector3.one * (range * 2f))))
                    continue;
                s_gatherLights[s_gatherLightCount++] = new Vector4(lp.x, lp.y, lp.z, range);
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
            int count = s_gatherLightCount;
            for (int i = 0; i < count; i++)
            {
                Vector4 l = s_gatherLights[i];
                float dx = c.x - l.x, dy = c.y - l.y, dz = c.z - l.z, r = l.w + radius;
                if (dx * dx + dy * dy + dz * dz <= r * r) return true;
            }
            return false;
        }
        private void AddGroup(Vector3 center, float radius, int hash, bool character, Renderer[] rs, bool checkCasting, int kind = 0, bool placement = false, Object owner = null)
        {
            if (!LitByAny(center, radius))
                return;
            int start = Casters.Count;
            foreach (Renderer r in rs)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || checkCasting && r.shadowCastingMode == ShadowCastingMode.Off)
                    continue;
                int subs = CachedSubCount(r, true);
                Bounds rb = r.bounds;
                // Placed item visuals use the same cutout rule as the cached maps.
                bool item = kind == KindDrop || kind == KindCharacter || (placement && DropVisuals.Contains(r));
                Casters.Add(new Caster { R = r, B = rb, Radius = rb.extents.magnitude, Subs = subs,
                    Rippled = kind == KindSwing && !item ? RippledSubs(r, subs) : 0, Item = item });
            }
            if (Casters.Count == start)
                return;
            NewGroup(center, radius, hash, character, hash == Time.frameCount, kind, owner, start);
        }

        private static RectInt Union(RectInt a, RectInt b)
        {
            if (a.width <= 0) return b;
            if (b.width <= 0) return a;
            int x = Mathf.Min(a.x, b.x), y = Mathf.Min(a.y, b.y);
            return new RectInt(x, y, Mathf.Max(a.xMax, b.xMax) - x, Mathf.Max(a.yMax, b.yMax) - y);
        }

        private static RectInt MirrorFaceRegion(RectInt rect, int size) =>
            rect.width <= 0 ? rect : Union(rect, new RectInt(rect.x, size - rect.yMax, rect.width, rect.height));

        private static Rect? PartialFaceRegion(RectInt rect, int size)
        {
            if (rect.width <= 0 || rect.height <= 0 || rect.x < 0 || rect.y < 0 ||
                rect.xMax > size || rect.yMax > size || (rect.width == size && rect.height == size)) return null;
            return new Rect(rect.x, rect.y, rect.width, rect.height);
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
            // cubemap direction, then hardware bilinear taps adjacent texels. A tighter scissor margin
            // leaves stale depth at a moving silhouette's fringe, so the dirty region is padded to take in the
            // filter footprint without rendering the complete face.
            int pad = Mathf.Max(4, size / 128 + 2);
            int px0 = Mathf.Clamp(Mathf.FloorToInt((x0 * 0.5f + 0.5f) * size) - pad, 0, size);
            int py0 = Mathf.Clamp(Mathf.FloorToInt((y0 * 0.5f + 0.5f) * size) - pad, 0, size);
            int px1 = Mathf.Clamp(Mathf.CeilToInt((x1 * 0.5f + 0.5f) * size) + pad, 0, size);
            int py1 = Mathf.Clamp(Mathf.CeilToInt((y1 * 0.5f + 0.5f) * size) + pad, 0, size);
            return px1 > px0 && py1 > py0 ? new RectInt(px0, py0, px1 - px0, py1 - py0) : default;
        }

        // A position (or angles) as a number that changes once it moves by 1 / scale.
        private static int Quantize(Vector3 v, float scale) =>
            Mathf.RoundToInt(v.x * scale) * 73856093 ^ Mathf.RoundToInt(v.y * scale) * 19349663 ^ Mathf.RoundToInt(v.z * scale) * 83492791;

        // Cube faces (+X -X +Y -Y +Z -Z) a sphere of the given radius at
        // offset d from the light can appear in (a face's sides are 45 degree
        // planes: the sphere reaches past one within radius * sqrt 2).
        private static int FacesFor(Vector3 d, float radius)
        {
            // Written out per axis, no calls: this runs for every light times every caster.
            float x = d.x, y = d.y, z = d.z;
            float ax = x < 0f ? -x : x, ay = y < 0f ? -y : y, az = z < 0f ? -z : z;
            float xOther = ay > az ? ay : az;
            float yOther = az > ax ? az : ax;
            float zOther = ax > ay ? ax : ay;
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
