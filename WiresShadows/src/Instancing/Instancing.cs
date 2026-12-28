using System.Collections.Generic;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Batched pieces: build pieces are drawn many at a time, picked on the GPU, instead of Unity
    // culling, sorting and drawing every piece on its own.
    // - The mod's own copy of Valheim's piece shader (Hidden/WirePiece) reads each piece's position
    //   from a buffer. It's Valheim's compiled shader written out op for op, so every piece keeps its
    //   exact look, its colour variation included (worked out from that piece's own position).
    // - A compute pass picks the pieces each frame: Unity's LOD rule and crossfade, the camera's view
    //   and occlusion culling. It runs only when the camera or a piece changed, a new depth pyramid came, or while a crossfade
    //   lasts. Nothing is sent per piece.
    // - Piece models are copied once (read back from the graphics card, most aren't readable on the
    //   CPU) into one shared model per vertex layout. That lets one draw call cover every model that
    //   uses a material: a command per model part, each command's startInstance is where its piece
    //   list starts. A piece whose models are still being copied draws the usual way until then.
    // - One group per material and renderer settings: a screen draw (the pieces in view) and a
    //   shadow draw (every piece in LOD range: the sun sees what the camera doesn't).
    // - The originals stay where they are and only stop being drawn on screen (forceRenderingOff).
    //   The mod's own point-light maps still draw them directly.
    // - Valheim's rain and snow mask camera and its reflection probe see the originals: they are
    //   switched back on for those renders only.
    // Left as they are: anything that moves or swaps parts we aren't told about, pieces with a
    // property block that changes their look (highlighted, burning), two-sided shadow casters.
    internal static partial class Instancing
    {
        internal static Shader PieceShader, RockShader, VegShader, CreatureShader, RugShader, TwoSidedShader, GrassShader, FlowShader;
        internal static ComputeShader CullCompute;

        private static bool Wanted =>
            Plugin.InstancingOn.Value && (Plugin.UseShader.Value || BenchVanilla) &&
            PieceShader != null && PieceShader.isSupported && CullCompute != null && SystemInfo.supportsComputeShaders;

        private static bool s_active;
        private static int s_gen; // bumped on Disable: copies still in flight from before are dropped
        private static Camera s_cam;
        private static float s_fov = -1f, s_bias = -1f;
        private static int s_maxLod;

        // ---- What the GPU gets ----
        // One piece part: its matrices, read by the piece shader. Unity's mirrored-piece sign rides in
        // the last element (world-to-object's unused corner), as the shader expects.
        [StructLayout(LayoutKind.Sequential)]
        private struct GpuInst { public Matrix4x4 O2W, W2O; }

        // What the cull pass needs to know about it. Flags: 1 on screen, 2 casts, 8 LOD, 16 cached maps, 32 crossfades (4 unused).
        [StructLayout(LayoutKind.Sequential)]
        private struct GpuItem
        {
            public Vector3 Center; public uint Batch;
            public Vector3 Extents; public uint Flags;
            public Vector3 LodPoint; public uint Lod;
            public uint Mask, Pad0, Gen, Pad2; // Gen: new for each part a slot gets (its crossfade starts over)
        }

        // Where a batch's two lists start and which draw commands count them.
        [StructLayout(LayoutKind.Sequential)]
        private struct GpuBatch { public uint Shown, Shadow, ArgShown, ArgShadow, Members, Count, Pad0, Pad1; }

        private const uint Free = 0xFFFFFFFF;
        private const int InstStride = 128, ItemStride = 64, BatchStride = 32;

        private static GpuInst[] s_inst = new GpuInst[256];
        private static Vector4[] s_uvOffsets = new Vector4[256];
        private static GraphicsBuffer s_uvBuf;
        private static readonly DirtySlots s_uvDirty = new DirtySlots();
        private static readonly int UvId = Shader.PropertyToID("_UVOffset"), UvBufId = Shader.PropertyToID("_WireUVOffsets");
        private static GpuItem[] s_items = new GpuItem[256];
        private static GraphicsBuffer.IndirectDrawIndexedArgs[] s_args = new GraphicsBuffer.IndirectDrawIndexedArgs[64];
        private static int s_argCount;
        private static GpuBatch[] s_batchData = new GpuBatch[32];
        private static readonly List<float> s_lodDist = new List<float>();
        private static int s_slots, s_liveEnd; // high water for storage; final live slot + 1 for culling
        private static readonly Stack<int> s_freeSlots = new Stack<int>();
        private sealed class DirtySlots
        {
            private readonly List<int> slots = new List<int>();
            private bool[] marked = new bool[256];
            private bool ordered = true;
            private readonly List<(int Start,int Count)> ranges = new List<(int,int)>();
            private GraphicsBuffer scatterIds, scatterRows;
            private uint[] indices;
            private System.Array packed;
            private int scatterKernel = -1, scatterSourceId, scatterDestId;
            private bool scatterChecked;
            private static readonly int ScatterCountId = Shader.PropertyToID("_WireScatterCount"),
                ScatterWidthId = Shader.PropertyToID("_WireScatterWidth"),
                ScatterIdsId = Shader.PropertyToID("_WireScatterIds");

            internal void Release()
            {
                scatterIds?.Release(); scatterRows?.Release();
                scatterIds = scatterRows = null;
                indices = null; packed = null; scatterChecked = false; scatterKernel = -1;
                ranges.Clear(); Clear();
            }

            internal int Count => slots.Count;
            internal void Add(int slot)
            {
                if (slot >= marked.Length) System.Array.Resize(ref marked, Mathf.NextPowerOfTwo(slot + 1));
                if (marked[slot]) return;
                if (slots.Count != 0 && slot < slots[slots.Count - 1]) ordered = false;
                marked[slot] = true;
                slots.Add(slot);
            }
            internal void Clear()
            {
                foreach (int slot in slots) marked[slot] = false;
                slots.Clear(); ordered = true;
            }
            internal void Send<T>(GraphicsBuffer buffer, T[] data) where T : struct
            {
                if (slots.Count == 0) return;
                if (!ordered)
                {
                    if (slots.Count >= 128 && SendDense(buffer, data)) { Clear(); return; }
                    slots.Sort();
                }
                int start = slots[0], end = start;
                int gap = 8192 / buffer.stride;
                int lastSlot=slots[slots.Count-1];
                // If even all missing slots together fit the merge gap,
                // no individual gap can split the upload.
                if(lastSlot-start+1-slots.Count<=gap)
                {
                    buffer.SetData(data,start,start,lastSlot-start+1);
                    Clear();return;
                }
                ranges.Clear();
                for (int i = 1; i < slots.Count; i++)
                {
                    int slot = slots[i];
                    // Measured DX11 upload crossover: merging an 8 KiB gap was
                    // faster than two native calls for both 64- and 128-byte items.
                    if (slot - end - 1 <= gap) { end = slot; continue; }
                    ranges.Add((start,end-start+1));
                    start = end = slot;
                }
                ranges.Add((start,end-start+1));
                SendRanges(buffer,data);
                Clear();
            }
            // Dense, unordered touches (streaming/removal) already have an
            // exact membership bitmap. Walk its occupied interval rather
            // than sorting the same slot IDs again. Sparse touches still sort.
            private bool SendDense<T>(GraphicsBuffer buffer,T[] data) where T:struct
            {
                int first=int.MaxValue,last=-1;
                int limit=(int)System.Math.Min(int.MaxValue,(long)slots.Count*4);
                foreach(int slot in slots)
                {
                    if(slot<first)first=slot;if(slot>last)last=slot;
                    if(last-first>=limit)return false;
                }
                int gap=8192/buffer.stride;
                if(last-first+1-slots.Count<=gap)
                {
                    buffer.SetData(data,first,first,last-first+1);
                    return true;
                }
                ranges.Clear();
                int start=first,end=first;
                for(int slot=first+1;slot<=last;slot++)
                {
                    if(!marked[slot])continue;
                    if(slot-end-1<=gap){end=slot;continue;}
                    ranges.Add((start,end-start+1));
                    start=end=slot;
                }
                ranges.Add((start,end-start+1));
                SendRanges(buffer,data);
                return true;
            }
            private void SendRanges<T>(GraphicsBuffer buffer,T[] data) where T:struct
            {
                long covered=0;
                foreach(var range in ranges) covered+=range.Count;
                // Cost model measured on D3D11: a small SetData ~2 us,
                // scatter setup ~10 us, packing ~20 ns/row plus transfer.
                // Keep direct spans when their estimated cost is lower.
                long spanNs=2000L*ranges.Count+covered*buffer.stride/10;
                long scatterNs=10000L+slots.Count*(20L+(buffer.stride+4)/10);
                // Require a twofold predicted win: the near-crossover cases
                // varied by driver synchronization in the alternating tests.
                if (spanNs>2*scatterNs && Scatter(buffer,data)) return;
                foreach(var range in ranges)buffer.SetData(data,range.Start,range.Start,range.Count);
            }

            private bool Scatter<T>(GraphicsBuffer buffer,T[] data) where T:struct
            {
                // Direct3D 11 only, where those costs hold; elsewhere the spans go up directly.
                if (!scatterChecked)
                {
                    scatterChecked=true;
                    if(SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D11 && CullCompute!=null)
                    {
                        string name="Scatter"+buffer.stride;
                        if(CullCompute.HasKernel(name))
                        {
                            scatterKernel=CullCompute.FindKernel(name);
                            scatterSourceId=Shader.PropertyToID("_WireScatterSource"+buffer.stride);
                            scatterDestId=Shader.PropertyToID("_WireScatterDest"+buffer.stride);
                        }
                    }
                }
                if(scatterKernel<0)return false;
                int count=slots.Count;
                if(scatterRows==null || scatterRows.count<count)
                {
                    scatterIds?.Release();scatterRows?.Release();
                    int capacity=Mathf.NextPowerOfTwo(count);
                    scatterIds=new GraphicsBuffer(GraphicsBuffer.Target.Structured,capacity,4);
                    scatterRows=new GraphicsBuffer(GraphicsBuffer.Target.Structured,capacity,buffer.stride);
                    indices=new uint[capacity];packed=new T[capacity];
                }
                var rows=(T[])packed;
                for(int i=0;i<count;i++){int slot=slots[i];indices[i]=(uint)slot;rows[i]=data[slot];}
                scatterIds.SetData(indices,0,0,count);
                scatterRows.SetData(rows,0,0,count);
                var cs=CullCompute;
                int groups=(count+63)/64,width=Mathf.Min(groups,65535);
                cs.SetInt(ScatterCountId,count);cs.SetInt(ScatterWidthId,width);
                cs.SetBuffer(scatterKernel,ScatterIdsId,scatterIds);
                cs.SetBuffer(scatterKernel,scatterSourceId,scatterRows);
                cs.SetBuffer(scatterKernel,scatterDestId,buffer);
                cs.Dispatch(scatterKernel,width,(groups+width-1)/width,1);
                return true;
            }
        }
        private static readonly DirtySlots s_matrixDirty = new DirtySlots(), s_itemDirty = new DirtySlots();
        private static bool s_layout, s_lodSend, s_cull = true;
        private static int s_listSize, s_shownListSize;
        private static uint[] s_members = new uint[256]; // each batch's pieces in a fixed order, batch after batch
        private static int s_memberCount;
        private static readonly List<Batch> s_dirty = new List<Batch>(); // batches whose members changed, nothing else
        private static readonly BatchUploadRanges s_memberUploads = new BatchUploadRanges(), s_batchUploads = new BatchUploadRanges();

        private static GraphicsBuffer s_instBuf, s_itemBuf, s_argsBuf, s_batchBuf, s_listBuf, s_lodBuf, s_visBuf, s_memberBuf;
        // LOD crossfades (WirePieceCull): each part's state and what the piece shader dithers by. Unity
        // moves a fade on every frame for LODGroup.crossFadeAnimationDuration after it starts, and one can
        // only start when the camera or the pieces changed: the cull runs every frame for that long after.
        private static GraphicsBuffer s_fadeStateBuf, s_fadeBuf;
        private static int s_fadeParts; // parts whose LOD group crossfades
        private static bool s_fadeOpen;
        private static float s_changeTime, s_lastCullTime = -1f;
        private static readonly int FadeStateId = Shader.PropertyToID("_WireFadeState"), FadeRwId = Shader.PropertyToID("_WireFadeRW"),
            FadeId = Shader.PropertyToID("_WireFade"), FadeStepId = Shader.PropertyToID("_WireFadeStep");
        private static int s_kCull = -1, s_kCompact;
        private static readonly Plane[] s_planes = new Plane[6];
        private static readonly Vector4[] s_planeVec = new Vector4[6];
        private static Matrix4x4 s_lastView, s_lastProj;
        private static readonly int HiZId = Shader.PropertyToID("_HiZ"), HiZVpId = Shader.PropertyToID("_WireHiZVP"), HiZCamId = Shader.PropertyToID("_WireHiZCam"),
            ZbId = Shader.PropertyToID("_ZB"), HiZInfoId = Shader.PropertyToID("_HiZInfo"), ReversedId = Shader.PropertyToID("_Reversed");
        private static readonly int[] s_hizInfo = new int[4];
        private static int s_hizFrame; // the pyramid the last cull tested against, 0: none

        private static readonly int InstId = Shader.PropertyToID("_WireInst");
        private static readonly int ListId = Shader.PropertyToID("_WireList");
        private static readonly int ListRwId = Shader.PropertyToID("_WireListRW");
        private static readonly int ItemsId = Shader.PropertyToID("_WireItems");
        private static readonly int BatchesId = Shader.PropertyToID("_WireBatches");
        private static readonly int LodDistId = Shader.PropertyToID("_WireLodDist");
        private static readonly int ArgsId = Shader.PropertyToID("_WireArgs");
        private static readonly int ItemCountId = Shader.PropertyToID("_WireItemCount");
        private static readonly int VisId = Shader.PropertyToID("_WireVis");
        private static readonly int MembersId = Shader.PropertyToID("_WireMembers");
        private static readonly int MaxLodId = Shader.PropertyToID("_WireMaxLod");
        private static readonly int EyeId = Shader.PropertyToID("_WireEye");
        private static readonly int PlanesId = Shader.PropertyToID("_WirePlanes");

        // ---- Shared models ----
        // Every piece model with one vertex layout, one after another. CPU copy kept so it can grow.
        private sealed class Pool
        {
            internal int Id;
            internal VertexAttributeDescriptor[] Attrs;
            internal IndexFormat Fmt;
            internal Mesh M;
            internal int Stride;
            internal int[] To, Lengths; // where each attribute goes and its byte width
            internal int AttributeBytes;
            internal byte[] Vb = new byte[0], Ib = new byte[0];
            internal int VbLen, IbLen, Verts, Indices;
            internal int CapV, CapI, SentV, SentI;
            internal bool UploadQueued;
            internal int PositionAt = -1; // where a vertex's position is, if it is three floats
            internal int UvAt = -1; // its texture coordinates, floats or half floats
            internal bool UvHalf;
            internal GraphicsBuffer VbView, IbView; // the shared model, for drawing from it (OneDraw)
            internal Mesh ViewOf;
            internal void ReleaseViews() { VbView?.Release(); IbView?.Release(); VbView = IbView = null; ViewOf = null; }
            internal readonly Dictionary<ulong, List<Spot>> Geometry = new Dictionary<ulong, List<Spot>>();
            internal readonly List<Spot> Tail = new List<Spot>();
            internal readonly Dictionary<(int, int), List<Spot>> Holes = new Dictionary<(int, int), List<Spot>>();
            internal readonly BatchUploadRanges ReusedV = new BatchUploadRanges(), ReusedI = new BatchUploadRanges();
            internal bool Reused;
        }

        // One model's place in its pool. Waiting: being read back, these pieces wait for it.
        private sealed class Spot
        {
            internal Pool P;
            internal int V, I, Id, VertexCount, IndexBytes;
            internal Spot Geometry;
            // Counts belong to the canonical geometry record only.
            internal int Aliases, BatchRefs, PoolIndex;
            internal int HoleIndex = -1;
            internal ulong Fingerprint;
            internal Bounds LocalBounds;
            internal SubMeshDescriptor[] Parts;
            internal bool Ready, Bad;
            internal byte[] Vb, Ib; // read back, not yet in the pool
            internal int Got;

        }

        // The layout's identity: ordered attribute, format, dimension and index format, not stream.
        private readonly struct GeometryLayoutKey : System.IEquatable<GeometryLayoutKey>
        {
            private readonly VertexAttributeDescriptor[] _attrs;
            private readonly IndexFormat _format;
            private readonly int _hash;

            internal GeometryLayoutKey(VertexAttributeDescriptor[] attrs, IndexFormat format)
            {
                _attrs = attrs; _format = format;
                unchecked
                {
                    int h = (int)format * 397 + attrs.Length;
                    foreach (VertexAttributeDescriptor a in attrs)
                    {
                        h = h * 31 + (int)a.attribute;
                        h = h * 31 + (int)a.format;
                        h = h * 31 + a.dimension;
                    }
                    _hash = h;
                }
            }

            public bool Equals(GeometryLayoutKey other)
            {
                if (_attrs == null || other._attrs == null) return _attrs == other._attrs && _format == other._format;
                if (_hash != other._hash || _format != other._format ||
                    _attrs.Length != other._attrs.Length) return false;
                for (int i = 0; i < _attrs.Length; i++)
                {
                    VertexAttributeDescriptor a = _attrs[i], b = other._attrs[i];
                    if (a.attribute != b.attribute || a.format != b.format || a.dimension != b.dimension) return false;
                }
                return true;
            }

            public override bool Equals(object obj) => obj is GeometryLayoutKey key && Equals(key);
            public override int GetHashCode() => _hash;
        }

        private static readonly Dictionary<GeometryLayoutKey, Pool> s_pools = new Dictionary<GeometryLayoutKey, Pool>();
        private static readonly List<Pool> s_poolList = new List<Pool>();
        private static readonly List<Pool> s_poolUploads = new List<Pool>();
        private static readonly Dictionary<Mesh, Spot> s_spots = new Dictionary<Mesh, Spot>();
        private static int s_nextSpotId;
        private static readonly MeshWaitQueue<Component,Spot> s_meshWait = new MeshWaitQueue<Component,Spot>();
        private static readonly System.Action<Component> s_meshReady = Changed;

        private static readonly HashSet<Pool> s_poolReclaims = new HashSet<Pool>();
        private static readonly HashSet<Spot> s_geometryReclaims = new HashSet<Spot>();

        private static void MaybeReclaim(Spot spot)
        {
            if (spot != null && spot.Aliases == 0 && spot.BatchRefs == 0)
                s_geometryReclaims.Add(spot);
        }

        private static (int, int) HoleKey(Spot spot) =>
            (spot.VertexCount, (spot.IndexBytes + 3) & ~3);

        private static void RemoveHole(Pool p, Spot spot)
        {
            var key = HoleKey(spot);
            List<Spot> list = p.Holes[key];
            int last = list.Count - 1;
            Spot moved = list[last];
            list[spot.HoleIndex] = moved;
            moved.HoleIndex = spot.HoleIndex;
            list.RemoveAt(last);
            if (list.Count == 0) p.Holes.Remove(key);
            spot.HoleIndex = -1;
        }

        // Reuse only an exact paired allocation. No surviving draw offset changes.
        private static bool TryReuseGeometry(Pool p, Spot spot, int padded, int isz,
            out int vAt, out int iAt)
        {
            vAt = p.VbLen; iAt = p.IbLen;
            if (!p.Holes.TryGetValue((spot.VertexCount, padded), out List<Spot> list)) return false;
            Spot hole = list[list.Count - 1];
            RemoveHole(p, hole);
            spot.V = hole.V; spot.I = hole.I; spot.PoolIndex = hole.PoolIndex;
            p.Tail[spot.PoolIndex] = spot;
            vAt = spot.V * p.Stride; iAt = spot.I * isz;
            int vb = spot.VertexCount * p.Stride;
            // Keep the append path's zero padding, including unused index bytes.
            System.Array.Clear(p.Vb, vAt, vb);
            System.Array.Clear(p.Ib, iAt, padded);
            p.ReusedV.Add(vAt, vAt + vb - 1);
            p.ReusedI.Add(iAt, iAt + padded - 1);
            p.Reused = true;
            return true;
        }

        // Layout rebuild, after empty batches and pending uploads.
        private static void ReclaimGeometryTails()
        {
            foreach (Spot spot in s_geometryReclaims)
            {
                if (spot.Aliases != 0 || spot.BatchRefs != 0 || spot.HoleIndex >= 0) continue;
                Pool p = spot.P;
                List<Spot> bucket = p.Geometry[spot.Fingerprint];
                bucket.Remove(spot);
                if (bucket.Count == 0) p.Geometry.Remove(spot.Fingerprint);
                var key = HoleKey(spot);
                if (!p.Holes.TryGetValue(key, out List<Spot> list))
                    p.Holes.Add(key, list = new List<Spot>(1));
                spot.HoleIndex = list.Count;
                list.Add(spot);
                s_poolReclaims.Add(p);
            }
            s_geometryReclaims.Clear();
            foreach (Pool p in s_poolReclaims)
            {
                int oldV = p.VbLen, oldI = p.IbLen;
                int isz = p.Fmt == IndexFormat.UInt16 ? 2 : 4;
                while (p.Tail.Count != 0)
                {
                    Spot last = p.Tail[p.Tail.Count - 1];
                    if (last.HoleIndex < 0) break;
                    RemoveHole(p, last);
                    p.Tail.RemoveAt(p.Tail.Count - 1);
                    p.Verts = last.V;
                    p.Indices = last.I;
                }
                p.VbLen = p.Verts * p.Stride;
                p.IbLen = p.Indices * isz;
                if (oldV == p.VbLen && oldI == p.IbLen) continue;
                if (p.Tail.Count == 0)
                {
                    if (p.M != null) Object.Destroy(p.M);
                    p.M = null;
                    p.Vb = System.Array.Empty<byte>(); p.Ib = System.Array.Empty<byte>();
                    p.CapV = p.CapI = p.SentV = p.SentI = 0;
                }
                else
                {
                    System.Array.Clear(p.Vb, p.VbLen, oldV - p.VbLen);
                    System.Array.Clear(p.Ib, p.IbLen, oldI - p.IbLen);
                    p.SentV = Mathf.Min(p.SentV, p.VbLen);
                    p.SentI = Mathf.Min(p.SentI, p.IbLen);
                }
            }
            s_poolReclaims.Clear();
        }

        private static void ForgetMesh(Mesh mesh)
        {
            if (ReferenceEquals(mesh, null) || !s_spots.TryGetValue(mesh, out Spot spot)) return;
            s_spots.Remove(mesh);
            // Other aliases and batches retain the canonical geometry.
            if (spot.Geometry != null)
            {
                spot.Geometry.Aliases--;
                MaybeReclaim(spot.Geometry);
            }
            s_meshWait.Complete(spot,s_meshReady,true);
        }

        // ---- What's drawn ----
        private struct BatchKey : System.IEquatable<BatchKey>
        {
            internal Spot Mesh; internal int Sub; internal Material Mat; internal int Layer;
            internal ShadowCastingMode Cast; internal bool Receive; internal LightProbeUsage Probes;
            internal ReflectionProbeUsage Reflect; internal MotionVectorGenerationMode Motion;
            internal bool FaceOnly; // drawn by Valheim as before, only the cached maps take it from here
            internal bool VariedUV, Dynamic, Merged;

            public bool Equals(BatchKey o) =>
                Mesh == o.Mesh && Sub == o.Sub && Mat == o.Mat && Layer == o.Layer && Cast == o.Cast && Receive == o.Receive &&
                Probes == o.Probes && Reflect == o.Reflect && Motion == o.Motion && FaceOnly == o.FaceOnly && VariedUV == o.VariedUV && Dynamic == o.Dynamic && Merged == o.Merged;
            public override bool Equals(object o) => o is BatchKey k && Equals(k);
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Mesh == null ? 0 : Mesh.Id;
                    h = h * 31 + Sub; h = h * 31 + Mat.GetInstanceID(); h = h * 31 + Layer; h = h * 31 + (int)Cast;
                    h = h * 31 + (Receive ? 1 : 0); h = h * 31 + (int)Probes; h = h * 31 + (int)Reflect; h = h * 31 + (int)Motion;
                    return (((h * 2 + (FaceOnly ? 1 : 0)) * 2 + (VariedUV ? 1 : 0)) * 2 + (Dynamic ? 1 : 0)) * 2 + (Merged ? 1 : 0);
                }
            }
        }

        // One model part with one material: a command in its group's draws.
        private sealed class Batch
        {
            internal BatchKey Key;
            internal int Id; // where in s_batchData, what its items point at

            internal Group G;
            internal int InGroup; // where in G.Batches
            internal Spot S;
            internal readonly List<Inst> Members = new List<Inst>();
            internal int Cap; // room in each of its lists, and its members' room in s_members
            internal int MemberAt; // where its members start in s_members
            internal bool Dirty; // members or count changed before the next cull
            internal int FirstDirty = int.MaxValue, LastDirty = -1;
            internal int FaceItems; // members the cached maps draw from here
            internal Bounds FaceBox; // round them, for a light to find the batch by its reach
            internal bool FaceBoxDirty, FaceFlat;
            internal int PatchMark;
            internal bool Rug;
        }

        // Everything one material draws from one pool: two draw calls.
        // Key: the batch key with no model, Sub = the pool.
        private sealed class Group
        {
            internal BatchKey Key;
            internal Pool P;
            internal int Index; // where in s_groupList
            internal readonly List<Batch> Batches = new List<Batch>();
            internal int FirstShown, FirstShadow; // its commands in s_args
            internal RenderParams Rp, RpShadow;
            internal bool Screen, Casts, BoundsDirty, HasBox;
            internal int FadeParts, ScreenParts, ShadowParts;
        }

        private sealed class Inst
        {
            internal Renderer R;
            internal Batch B;
            internal int Index; // where in B.Members
            internal int Slot; // where in the GPU buffers
            internal int MaterialRow;
            internal Owned O;
            internal Inst NextRenderer;
            internal Bounds Box;
            internal bool Face; // the point lights' cached maps draw it from here (FaceCull)
            internal bool OwnShape; // a wall's flattened copy: comes and goes with its screen entry, never rechecked
            internal bool FaceFlat; // as a model (WireShadowFrontBack pass 3), not by its shadow pass
            internal bool Fades; // its LOD group crossfades (Unity's animated crossfade, done in the cull pass)
        }

        private sealed class Owned
        {
            internal Component Root; // its piece, or the world object's ZNetView
            internal readonly List<Renderer> Renderers = new List<Renderer>();
            internal readonly List<Renderer> FaceRenderers = new List<Renderer>(); // Valheim's still, in the cached maps from here
            internal readonly List<Inst> Insts = new List<Inst>();
            internal bool NothingLeft; // a light sorting it found every part in batches or left out (ShadowCache.SortRoot)
            internal readonly List<Animator> Animators = new List<Animator>(1); // a door's: its parts move with them (Instancing.Doors.cs)
            internal readonly List<Inst> Moving = new List<Inst>(4);
            internal bool Following;
            internal float Until;
        }

        // A LOD group shape (size and transition heights): where its distances sit in _WireLodDist.
        private sealed class LodType
        {
            internal float Size;
            internal float[] Heights;
            internal LodType Next;
            internal int First;
        }

        private static readonly Dictionary<BatchKey, Batch> s_batches = new Dictionary<BatchKey, Batch>();
        private static readonly List<Batch> s_batchList = new List<Batch>();
        private static readonly Stack<int> s_freeIds = new Stack<int>();
        private static int s_ids;
        private static readonly Dictionary<BatchKey, Group> s_groups = new Dictionary<BatchKey, Group>();
        private static readonly List<Group> s_groupList = new List<Group>();
        private static readonly List<Group> s_boundsDirty = new List<Group>();
        private static readonly Dictionary<int, LodType> s_types = new Dictionary<int, LodType>();
        private static readonly List<LodType> s_typeList = new List<LodType>();
        private static readonly Dictionary<(Material, bool), Material> s_mats = new Dictionary<(Material, bool), Material>();
        private static readonly Dictionary<Piece, Owned> s_byPiece = new Dictionary<Piece, Owned>();
        private static readonly Dictionary<Renderer, Inst> s_byRenderer = new Dictionary<Renderer, Inst>();
        private static readonly Dictionary<Renderer, Inst> s_faceBy = new Dictionary<Renderer, Inst>(); // Valheim draws them, the cached maps take them from here
        private static readonly List<Component> s_pending = new List<Component>(); // pieces and world objects (ZNetView)
        private static readonly HashSet<Component> s_pendingSet = new HashSet<Component>();

        private static bool s_paused; // the benchmarks: Valheim's renderers draw, the batches wait
        private static readonly System.Reflection.FieldInfo AllPieces = AccessTools.Field(typeof(Piece), "s_allPieces");

        internal static bool Owns(Renderer r) => s_active && r != null && (s_byRenderer.ContainsKey(r) || RigidOwns(r));

        // ---- The benchmarks ----
        internal static bool Active => s_active;
        internal static bool Busy => s_active && (s_pending.Count > 0 || s_reading > 0); // pieces still being taken over

        private static int s_reading; // models being read back

        // Paused: every piece drawn by its own renderer as in Valheim, no batches, no culling.
        // Nothing is let go, so switching either way takes one frame.
        // The benchmark's Valheim phase: paused, not let go, so the full mod after it needn't take every
        // piece and model over again (and the lights redraw their maps once, not twice).
        internal static bool BenchVanilla = false;

        internal static void Pause(bool paused)
        {
            if (!s_active || s_paused == paused) return;
            s_paused = paused;
            if(paused){ SunInvalidate(); DepthDetach(); }
            RigidPause();
            bool off = !paused;
            foreach (Renderer r in s_byRenderer.Keys) if (r != null) r.forceRenderingOff = off || FarLandsLink.Hides(r);
            s_cull = true;
        }

        // ---- Each frame (ShadowCache.RunFrame, main camera, before it's culled) ----
        private static int s_queuedFrame; // this frame's screen draws are queued against the layout
        internal static void Frame(Camera cam)
        {
            if (!Wanted) { if (s_active) Disable(); return; }
            if (s_active && Solid.Outdated) { bool paused = s_paused; Disable(); s_preparedFor = null; Enable(); if (paused) Pause(true); } // finer textures than the ones looked at
            if (s_active && (s_bakedProbes != (LightmapSettings.lightProbes != null && LightmapSettings.lightProbes.count > 0) || !RefreshTextureArrays()))
            {
                bool paused=s_paused; Disable(); Enable(); if(paused)Pause(true);
            }
            if (!s_active) Enable();
            if (!ReferenceEquals(s_preparedFor, ZNetScene.instance)) Prepare();
            if (s_cam != cam) { s_cam = cam; s_cull = true; }

            float fov = cam.fieldOfView, bias = QualitySettings.lodBias;
            int maxLod = QualitySettings.maximumLODLevel;
            if (fov != s_fov || bias != s_bias || maxLod != s_maxLod)
            {
                s_fov = fov; s_bias = bias; s_maxLod = maxLod;
                foreach (LodType t in s_typeList) SetDistances(t);
                s_lodSend = s_cull = true;
            }

            if (!s_paused) ShadowCache.SyncLogBatches();
            HoldsDue();
            if (s_pending.Count > 0) RegisterPending();
            foreach (Container chest in s_lids) if (chest != null) ShadowCache.LidFlipped(chest);
            s_lids.Clear();
            RigidFrame(cam);
            if (s_swinging.Count > 0) DoorsFollow();
            if (!s_paused) SortFrame(cam.transform.position);
            for (int i = 0; i < s_boundsDirty.Count; i++) SetBounds(s_boundsDirty[i]);
            s_boundsDirty.Clear();

            if (s_groups.Count == 0) { DepthDetach(); return; }
            Send(); // also while Valheim's renderers draw: the cached maps take pieces from here (FaceCull)
            if (s_paused) return; // Valheim's renderers draw

            // a newer pyramid to test against (every other frame), or none any more
            Matrix4x4 view = cam.worldToCameraMatrix, proj = cam.projectionMatrix;
            bool changed = s_cull || view != s_lastView || proj != s_lastProj;
            // a new pyramid only re-tests what's hidden: no level changes, so no crossfade starts from it
            bool hiz = Occlusion.Latest(out Occlusion.Pyramid latest,out Texture hizTex);
            bool pyramid = hiz ? latest.Frame != s_hizFrame : s_hizFrame != 0;
            bool culled=changed || pyramid || (s_fadeOpen && Time.time != s_lastCullTime);
            if (culled)
            {
                s_cull = false; s_lastView = view; s_lastProj = proj;
                Cull(cam, changed, hiz, latest, hizTex);
            }

            DepthFrame(cam);
            bool sun=SunPrepare(cam); // shadows drawn by commands on the lights themselves
            s_queuedFrame = Time.frameCount;
            for (int i = 0; i < s_groupList.Count; i++)
            {
                Group g = s_groupList[i];
                if (!g.HasBox) continue;
                int n = g.Batches.Count;
                if (g.Screen && g.ScreenParts!=0)
                {
                    g.Rp.camera = cam;
                    Graphics.RenderMeshIndirect(g.Rp, g.P.M, s_argsBuf, n, g.FirstShown);
                }
                if (g.Casts && g.ShadowParts!=0 && !sun)
                {
                    g.RpShadow.camera = cam;
                    Graphics.RenderMeshIndirect(g.RpShadow, g.P.M, s_argsBuf, n, g.FirstShadow);
                }
            }
        }

        private static void Cull(Camera cam, bool changed, bool hiz, Occlusion.Pyramid pyr, Texture hizTex)
        {
            float now = Time.time, length = Mathf.Max(LODGroup.crossFadeAnimationDuration, 0.0001f);
            if (changed) { s_changeTime = now; s_fadeOpen = s_fadeParts > 0; }
            else if (now - s_changeTime >= length) s_fadeOpen = false; // this cull ends every fade
            CullCompute.SetFloat(FadeStepId, s_lastCullTime < 0f ? 0f : (now - s_lastCullTime) / length);
            s_lastCullTime = now;
            View.Planes(cam, s_planes);
            for (int i = 0; i < 6; i++) s_planeVec[i] = new Vector4(s_planes[i].normal.x, s_planes[i].normal.y, s_planes[i].normal.z, s_planes[i].distance);
            ComputeShader cs = CullCompute;
            cs.SetVectorArray(PlanesId, s_planeVec);
            Vector3 eye = cam.transform.position;
            cs.SetVector(EyeId, new Vector4(eye.x, eye.y, eye.z, 0f));
            cs.SetInt(MaxLodId, s_maxLod);
            cs.SetInt(ItemCountId, s_liveEnd);
            // what hid behind others on the last screen occlusion culling drew a pyramid of

            s_hizFrame = hiz ? pyr.Frame : 0;
            if (Occlusion.Compute != null) cs.SetTexture(s_kCull, HiZId, hiz ? hizTex : Texture2D.whiteTexture); // a bundle without it has no test either
            if (hiz)
            {
                cs.SetMatrix(HiZVpId, pyr.VP);
                cs.SetVector(ZbId, pyr.ZB);
                s_hizInfo[0] = pyr.W; s_hizInfo[1] = pyr.H; s_hizInfo[2] = pyr.Levels; s_hizInfo[3] = pyr.Frame;
                cs.SetInts(HiZInfoId, s_hizInfo);
                cs.SetFloat(ReversedId, SystemInfo.usesReversedZBuffer ? 1f : 0f);
            }
            cs.SetVector(HiZCamId, hiz ? new Vector4(pyr.Focal.x, pyr.Focal.y, (eye - pyr.Cam).magnitude, 1f) : Vector4.zero);
            cs.SetBuffer(s_kCull, ItemsId, s_itemBuf);
            cs.SetBuffer(s_kCull, LodDistId, s_lodBuf);
            cs.SetBuffer(s_kCull, VisId, s_visBuf);
            cs.SetBuffer(s_kCull, FadeStateId, s_fadeStateBuf);
            cs.SetBuffer(s_kCull, FadeRwId, s_fadeBuf);
            if (s_liveEnd > 0) cs.Dispatch(s_kCull, (s_liveEnd + 63) / 64, 1, 1);
            CompactVisible(cs);
        }

        // What changed since last frame goes to the GPU, and only that.
        private static void Send()
        {
            for (int i = 0; i < s_poolUploads.Count; i++)
            {
                Pool p = s_poolUploads[i];
                Upload(p);
                p.UploadQueued = false;
            }
            s_poolUploads.Clear();
            SendMaterialRows();
            bool rebind = false;
            if(s_layout || s_instBuf==null || s_instBuf.count<s_inst.Length){ SunInvalidate(); s_depthDirty=true; }
            if (s_instBuf == null || s_instBuf.count < s_inst.Length)
            {
                s_instBuf?.Release(); s_itemBuf?.Release();
                s_visBuf?.Release();
                s_instBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, s_inst.Length, InstStride);
                s_itemBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, s_items.Length, ItemStride);
                s_visBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, s_items.Length, 4);
                s_fadeStateBuf?.Release(); s_fadeBuf?.Release();
                s_fadeStateBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, s_items.Length, 16);
                s_fadeBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, s_items.Length, 4);
                if (s_slots > 0)
                {
                    s_instBuf.SetData(s_inst, 0, 0, s_slots);
                    s_itemBuf.SetData(s_items, 0, 0, s_slots);
                }
                s_matrixDirty.Clear(); s_itemDirty.Clear();
                s_cull = true;
                rebind = true;
            }
            if (s_matrixDirty.Count != 0 || s_itemDirty.Count != 0)
            {
                s_matrixDirty.Send(s_instBuf, s_inst);
                s_itemDirty.Send(s_itemBuf, s_items);
                s_cull = true;
            }
            if (s_uvDirty.Count != 0 || s_uvBuf != null && s_uvBuf.count < s_uvOffsets.Length)
            {
                if (s_uvBuf == null || s_uvBuf.count < s_uvOffsets.Length)
                {
                    s_uvBuf?.Release();
                    s_uvBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, s_uvOffsets.Length, 16);
                    if (s_slots > 0) s_uvBuf.SetData(s_uvOffsets, 0, 0, s_slots);
                    Shader.SetGlobalBuffer(UvBufId, s_uvBuf);
                    s_uvDirty.Clear();
                }
                else s_uvDirty.Send(s_uvBuf, s_uvOffsets);
            }
            if (s_layout)
            {
                s_layout = false;
                Layout(out int memberFirst, out int memberLast);
                if (s_argsBuf == null || s_argsBuf.count < s_args.Length * 5)
                {
                    s_argsBuf?.Release();
                    s_argsBuf = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, s_args.Length * 5, 4); // raw: some drivers misread structured indirect args
                }
                s_argsBuf.SetData(s_args, 0, 0, s_argCount);
                if (s_batchBuf == null || s_batchBuf.count < s_batchData.Length)
                {
                    s_batchBuf?.Release();
                    s_batchBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, s_batchData.Length, BatchStride);
                }
                s_batchBuf.SetData(s_batchData, 0, 0, s_ids);
                if (s_memberBuf == null || s_memberBuf.count < s_members.Length)
                {
                    s_memberBuf?.Release();
                    s_memberBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, s_members.Length, 4);
                    if (s_memberCount > 0) s_memberBuf.SetData(s_members, 0, 0, s_memberCount);
                }
                else if (memberFirst <= memberLast)
                    s_memberBuf.SetData(s_members, memberFirst, memberFirst, memberLast - memberFirst + 1);
                if (s_listBuf == null || s_listBuf.count < s_listSize)
                {
                    s_listBuf?.Release();
                    s_listBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(Mathf.Max(s_listSize, 1024)), 4);
                    rebind = true;
                }
                s_cull = true;
            }
            else if (s_dirty.Count > 0)
            {
                // Both buffers are read-only to GPU kernels. Coalescing
                // adjacent dirty spans can therefore include unchanged data.
                foreach (Batch b in s_dirty)
                {
                    int c = b.Members.Count;
                    int first = b.FirstDirty, last = Mathf.Min(b.LastDirty, c - 1);
                    int changedFirst = int.MaxValue, changedLast = -1;
                    for (int k = first; k <= last; k++)
                    {
                        int at = b.MemberAt + k;
                        uint slot = (uint)b.Members[k].Slot;
                        if(s_members[at]==slot)continue;
                        s_members[at]=slot;
                        if(changedFirst==int.MaxValue)changedFirst=at;
                        changedLast=at;
                    }
                    if(changedFirst<=changedLast)s_memberUploads.Add(changedFirst,changedLast);
                    if(s_batchData[b.Id].Count!=(uint)c)
                    {
                        if(!b.Key.FaceOnly && TileCount((int)s_batchData[b.Id].Count)!=TileCount(c))s_compactDirty=true;
                        s_batchData[b.Id].Count=(uint)c;
                        s_batchUploads.Add(b.Id,b.Id);
                    }
                    ClearDirty(b);
                }
                s_memberUploads.Send(s_memberBuf,s_members);
                s_batchUploads.Send(s_batchBuf,s_batchData);
                s_dirty.Clear();
                s_cull = true;
            }
            if (s_lodSend || s_lodBuf == null)
            {
                s_lodSend = false;
                int n = Mathf.Max(s_lodDist.Count, 1);
                if (s_lodBuf == null || s_lodBuf.count < n)
                {
                    s_lodBuf?.Release();
                    s_lodBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(Mathf.Max(n, 64)), 4);
                }
                if (s_lodDist.Count > 0) s_lodBuf.SetData(s_lodDist);
                s_cull = true;
            }
            if (rebind)
            {
                Shader.SetGlobalBuffer(InstId, s_instBuf);
                Shader.SetGlobalBuffer(ItemsId, s_itemBuf); // the sun's cascades leave out what's outside them (WireBatch.cginc)
                Shader.SetGlobalBuffer(ListId, s_listBuf);
                Shader.SetGlobalBuffer(FadeId, s_fadeBuf);
            }
        }

        // Each group's commands side by side (screen ones, then shadow ones), each batch's two lists
        // one after another with room for all its pieces, its members in their fixed order.
        // Runs when a batch or group comes or goes, or a batch outgrows its room; a piece joining or
        // leaving otherwise only rewrites its own batch (Send).
        private static void Layout(out int memberFirst, out int memberLast)
        {
            memberFirst = int.MaxValue; memberLast = -1;
            s_compactDirty=true;
            // Reclaim empty batches only when a new batch or capacity already needs a layout.
            for (int i = 0; i < s_batchList.Count; i++)
            {
                Batch b = s_batchList[i];
                if (b != null && b.Members.Count == 0) RemoveEmptyBatch(b);
            }
            ReclaimGeometryTails();
            int need = 0, members = 0;
            for (int i = 0; i < s_groupList.Count; i++)
            {
                need += s_groupList[i].Batches.Count * 2;
                foreach (Batch b in s_groupList[i].Batches) members += b.Cap;
            }
            if (need > s_args.Length) System.Array.Resize(ref s_args, Mathf.NextPowerOfTwo(need));
            if (members > s_members.Length) System.Array.Resize(ref s_members, Mathf.NextPowerOfTwo(members));
            for (int i = 0; i < s_ids; i++) s_batchData[i] = new GpuBatch { ArgShown = Free, ArgShadow = Free }; // free ids: skipped
            // All screen/cached spans precede the directional-only spans.
            // Non-casting batches never emit shadow visibility bits.
            uint at = 0, shadowAt = (uint)members;
            int n = 0, m = 0;
            for (int i = 0; i < s_groupList.Count; i++)
            {
                Group g = s_groupList[i];
                g.FirstShown = n;
                foreach (Batch b in g.Batches)
                {
                    s_batchData[b.Id] = new GpuBatch
                    {
                        Shown = at, Shadow = g.Casts ? shadowAt : at, ArgShown = (uint)n, ArgShadow = Free,
                        Members = (uint)m, Count = (uint)b.Members.Count,
                    };
                    WriteLayoutMembers(b, m, s_members, ref memberFirst, ref memberLast);
                    m += b.Cap; // room to join without laying everything out again
                    s_args[n++] = Command(b, at);
                    at += (uint)b.Cap;
                    if (g.Casts) shadowAt += (uint)b.Cap;
                }
                g.FirstShadow = n;
                if (!g.Casts) continue;
                foreach (Batch b in g.Batches)
                {
                    s_batchData[b.Id].ArgShadow = (uint)n;
                    s_args[n++] = Command(b, s_batchData[b.Id].Shadow);
                }
            }
            s_argCount = n;
            s_shownListSize = (int)at;
            s_listSize = (int)shadowAt;
            s_memberCount = m;
            foreach (Batch b in s_dirty) ClearDirty(b);
            s_dirty.Clear();
        }

        private static void WriteLayoutMembers(Batch b, int at, uint[] members, ref int firstChanged, ref int lastChanged)
        {
            bool moved = b.MemberAt != at;
            int first = moved ? 0 : b.FirstDirty;
            int last = moved ? b.Members.Count - 1 : System.Math.Min(b.LastDirty, b.Members.Count - 1);
            b.MemberAt = at;
            if (first > last) return;
            for (int k = first; k <= last; k++) members[at + k] = (uint)b.Members[k].Slot;
            if (at + first < firstChanged) firstChanged = at + first;
            if (at + last > lastChanged) lastChanged = at + last;
        }

        private static GraphicsBuffer.IndirectDrawIndexedArgs Command(Batch b, uint list)
        {
            Spot m = b.S;
            int sub = b.Key.Sub;
            return new GraphicsBuffer.IndirectDrawIndexedArgs
            {
                indexCountPerInstance = (uint)m.Parts[sub].indexCount,
                startIndex = (uint)b.S.I + (uint)m.Parts[sub].indexStart,
                baseVertexIndex = (uint)(b.S.V + m.Parts[sub].baseVertex),
                startInstance = list,
            };
        }

        private static void Enable()
        {
            s_active = true; s_bakedProbes = LightmapSettings.lightProbes != null && LightmapSettings.lightProbes.count > 0;
            RigidEnable();
            ShadowCache.ResetLogBatches();
            Camera.onPreCull -= ProbeDraw; Camera.onPreCull += ProbeDraw;
            s_fov = s_bias = -1f;
            s_kCompact = CullCompute.FindKernel("CompactTiles"); s_kCompactPack = CullCompute.FindKernel("CompactPack");
            s_kCull = CullCompute.FindKernel("Cull");
            s_cull = true;
            if (AllPieces?.GetValue(null) is List<Piece> all)
                foreach (Piece p in all) Changed(p);
            if (ZNetScene.instance != null && WorldObjects(ZNetScene.instance) is Dictionary<ZDO, ZNetView> world)
                foreach (ZNetView nv in world.Values) if (nv != null && nv.GetComponent<Piece>() == null) Changed(nv);
        }

        internal static void Disable()
        {
            if (!s_active) return;
            SunShutdown();
            DepthShutdown();
            RigidDisable();
            SortReset();
            if (FacesByReach) ShadowCache.BatchesGone();
            foreach (Owned o in new List<Owned>(s_byPiece.Values)) Release(o);
            s_byPiece.Clear(); s_byRenderer.Clear(); s_faceBy.Clear(); StillOff();
            ClearFaceNeighborhood(); s_staticFaces.Clear(true); NearClear(); s_staticCheckFree.Clear();
            s_batches.Clear(); s_batchList.Clear(); s_freeIds.Clear(); s_ids = 0;
            s_groups.Clear(); s_groupList.Clear(); s_boundsDirty.Clear(); s_argCount = s_listSize = s_shownListSize = 0;
            s_types.Clear(); s_typeList.Clear(); s_lodDist.Clear();
            s_skipType.Clear(); s_batchShader.Clear(); s_worldType.Clear(); Parts.Forget();
            foreach (Material m in s_mats.Values) if (m != null) Object.Destroy(m);
            s_mats.Clear(); ClearMaterialRows(); ClearDynamicMaterials();
            ReleaseOneDraw(); // before the pools are forgotten
            foreach (Pool p in s_poolList) if (p.M != null) Object.Destroy(p.M);
            s_pools.Clear(); s_poolList.Clear(); s_poolUploads.Clear(); s_poolReclaims.Clear(); s_geometryReclaims.Clear(); s_spots.Clear(); s_nextSpotId = 0;
            s_gen++; s_reading = 0; s_meshWait.Clear();
            s_pending.Clear(); s_pendingSet.Clear();
            s_freeSlots.Clear(); s_slots = s_liveEnd = 0; s_matrixDirty.Release(); s_itemDirty.Release(); s_uvDirty.Release();
            s_uvBuf?.Release(); s_uvBuf = null;
            foreach (GraphicsBuffer g in new[] { s_instBuf, s_itemBuf, s_argsBuf, s_batchBuf, s_listBuf, s_lodBuf, s_visBuf, s_memberBuf, s_faceIdBuf, s_faceArgsBuf, s_faceListBuf, s_fadeStateBuf, s_fadeBuf }) g?.Release();
            ClearCompactTiles();
            s_fadeStateBuf = s_fadeBuf = null; s_fadeParts = 0; s_fadeOpen = false; s_lastCullTime = -1f;
            s_instBuf = s_itemBuf = s_argsBuf = s_batchBuf = s_listBuf = s_lodBuf = s_visBuf = s_memberBuf = s_faceIdBuf = s_faceArgsBuf = s_faceListBuf = null;
            foreach (Material m in s_faceMats.Values) if (m != null) Object.Destroy(m);
            s_faceMats.Clear(); s_faceCount = 0; s_kFace = s_castPass = -1;
            foreach (Material m in s_maskMats.Values) if (m != null) Object.Destroy(m);
            s_maskMats.Clear(); s_maskGroups.Clear(); s_maskCb?.Release(); s_maskCb = null;
            s_faceJobsBuf?.Release(); s_faceCountsBuf?.Release(); s_faceTempBuf?.Release();
            s_faceJobsBuf = s_faceCountsBuf = s_faceTempBuf = null;
            s_faceTilesUploaded = s_faceTilesRecorded = false;
            s_faceTileLayoutCount = -1;
            s_faceIdCount = -1;
            s_faceIdsUploaded = s_faceIdsRecorded = false;
            s_kFaceTile = s_kFacePack = -1;
            s_layout = s_lodSend = false; s_cull = true; s_dirty.Clear(); s_memberUploads.Clear(); s_batchUploads.Clear();
            s_cam = null; s_paused = false;
            Camera.onPreCull -= ProbeDraw;
            s_active = false;
        }

        // ---- Shared models ----
        // Where this model sits in its pool. Not there yet: it's read back from the graphics card
        // (once per model) and the piece waits.
        private static Spot SpotOf(Mesh mesh)
        {
            if (s_spots.TryGetValue(mesh, out Spot s)) return s;
            s = new Spot { Id = s_nextSpotId++ };
            s_spots[mesh] = s;
            bool ok = mesh.vertexBufferCount == 1 && mesh.vertexCount > 0;
            for (int k = 0; ok && k < mesh.subMeshCount; k++) ok = mesh.GetTopology(k) == MeshTopology.Triangles;
            if (!ok) { s.Bad = true; return s; }
            GraphicsBuffer vb = null, ib = null;
            try
            {
                vb = mesh.GetVertexBuffer(0);
                ib = mesh.GetIndexBuffer();
            }
            catch (System.Exception) { }
            if (vb == null || ib == null) { vb?.Dispose(); ib?.Dispose(); s.Bad = true; return s; }
            int gen = s_gen;
            s_reading++;
            AsyncGPUReadback.Request(vb, r => Arrived(mesh, s, gen, vb, r, true));
            AsyncGPUReadback.Request(ib, r => Arrived(mesh, s, gen, ib, r, false));
            return s;
        }

        private static void Arrived(Mesh mesh, Spot s, int gen, GraphicsBuffer buf, AsyncGPUReadbackRequest r, bool vertices)
        {
            buf.Dispose();
            if (gen != s_gen) return;
            if (mesh == null || !s_spots.TryGetValue(mesh, out Spot live) || !ReferenceEquals(live, s))
            {
                if (++s.Got == 2) { s_reading--; s.Vb = s.Ib = null; s_meshWait.Complete(s,s_meshReady,true); }
                return;
            }
            if (r.hasError) s.Bad = true;
            else if (vertices) s.Vb = r.GetData<byte>().ToArray();
            else s.Ib = r.GetData<byte>().ToArray();
            if (++s.Got < 2) return;
            s_reading--;
            if (!s.Bad && mesh != null) Place(mesh, s);
            else s.Bad = true;
            s.Vb = s.Ib = null;
            if (!s.Bad) s.Ready = true;
            s_meshWait.Complete(s,s_meshReady);

        }

        private static SubMeshDescriptor[] ReadMeshParts(Mesh mesh, out int icount)
        {
            var parts = new SubMeshDescriptor[mesh.subMeshCount];
            icount = 0;
            for (int k = 0; k < parts.Length; k++)
            {
                SubMeshDescriptor part = parts[k] = mesh.GetSubMesh(k);
                icount = System.Math.Max(icount, unchecked((int)((uint)part.indexStart + (uint)part.indexCount)));
            }
            return parts;
        }

        private static void Place(Mesh mesh, Spot s)
        {
            VertexAttributeDescriptor[] attrs = mesh.GetVertexAttributes();
            IndexFormat format = mesh.indexFormat;
            var key = new GeometryLayoutKey(attrs, format);
            if (!s_pools.TryGetValue(key, out Pool p))
            {
                p = new Pool { Id = s_poolList.Count, Attrs = attrs, Fmt = format };
                // the layout Unity gives the shared model: where each attribute lands
                var probe = new Mesh();
                probe.SetVertexBufferParams(1, attrs);
                p.Stride = probe.GetVertexBufferStride(0);
                p.To = new int[attrs.Length];
                p.Lengths = new int[attrs.Length];
                for (int a = 0; a < attrs.Length; a++)
                {
                    p.To[a] = probe.GetVertexAttributeOffset(attrs[a].attribute);
                    p.Lengths[a] = Size(attrs[a]);
                    p.AttributeBytes += p.Lengths[a];
                    if (attrs[a].attribute == VertexAttribute.Position && attrs[a].format == VertexAttributeFormat.Float32 && attrs[a].dimension == 3)
                        p.PositionAt = p.To[a];
                            if (attrs[a].attribute == VertexAttribute.TexCoord0 && attrs[a].dimension >= 2 &&
                                (attrs[a].format == VertexAttributeFormat.Float32 || attrs[a].format == VertexAttributeFormat.Float16))
                            { p.UvAt = p.To[a]; p.UvHalf = attrs[a].format == VertexAttributeFormat.Float16; }
                }
                Object.Destroy(probe);
                s_pools[key] = p;
                s_poolList.Add(p);
            }

            // the same attributes can sit at different offsets from model to model: repacked
            int verts = mesh.vertexCount, from = mesh.GetVertexBufferStride(0);
            if (s.Vb.Length < verts * from) { s.Bad = true; return; }
            int isz = format == IndexFormat.UInt16 ? 2 : 4;
            SubMeshDescriptor[] parts = ReadMeshParts(mesh, out int icount);
            if (s.Ib.Length < icount * isz) { s.Bad = true; return; }

            int ibytes = icount * isz;
            s.VertexCount = verts; s.IndexBytes = ibytes; s.LocalBounds = mesh.bounds;
            s.Parts = parts;
            int[] offsets = new int[attrs.Length], lengths = p.Lengths;
            bool packed = from == p.Stride && p.AttributeBytes == from;
            for (int a = 0; a < attrs.Length; a++)
            {
                offsets[a] = mesh.GetVertexAttributeOffset(attrs[a].attribute);

                packed &= offsets[a] == p.To[a];
            }
            ulong hash = GeometryFingerprint(s, from, offsets, lengths);
            int runCount = 0;
            VertexRun[] runs = null;
            if (!packed)
            {
                // Avoid even the extra allocation for layouts with no adjacent runs.
                for (int a = 1; a < offsets.Length; a++)
                    if (offsets[a - 1] + lengths[a - 1] == offsets[a] &&
                        p.To[a - 1] + lengths[a - 1] == p.To[a])
                    {
                        runs = VertexRuns(offsets, lengths, p.To, out runCount);
                        break;
                    }
            }
            if (p.Geometry.TryGetValue(hash, out List<Spot> candidates))
            {
                foreach (Spot candidate in candidates)
                    if (SameGeometry(p, candidate, s, from, offsets, lengths, runs, runCount, packed))
                    {
                        s.P = p; s.V = candidate.V; s.I = candidate.I;
                        s.Geometry = candidate;
                        candidate.Aliases++;
                        // Metadata is identical; only one copy retained.
                        s.Parts = candidate.Parts;
                        return;
                    }
            }
            else { candidates = new List<Spot>(1); p.Geometry.Add(hash, candidates); }

            int padded = (ibytes + 3) & ~3;
            bool reused = TryReuseGeometry(p, s, padded, isz, out int vAt, out int iAt);
            Grow(ref p.Vb, vAt + verts * p.Stride);
            if (packed)
                System.Buffer.BlockCopy(s.Vb, 0, p.Vb, vAt, verts * from);
            else if (runs != null)
                CopyVertexRuns(s.Vb, from, p.Vb, vAt, p.Stride, verts, runs, runCount);
            else
                for (int a = 0; a < attrs.Length; a++)
                    for (int v = 0; v < verts; v++)
                        System.Buffer.BlockCopy(s.Vb, v * from + offsets[a], p.Vb, vAt + v * p.Stride + p.To[a], lengths[a]);
            Grow(ref p.Ib, iAt + padded);
            System.Buffer.BlockCopy(s.Ib, 0, p.Ib, iAt, ibytes);
            s.P = p; s.Geometry = s;
            if (!reused)
            {
                s.V = p.Verts; s.I = p.Indices;
                s.PoolIndex = p.Tail.Count;
                p.Tail.Add(s);
                p.Verts += verts; p.Indices += padded / isz;
                p.VbLen = vAt + verts * p.Stride; p.IbLen = iAt + padded;
            }
            s.Fingerprint = hash;
            s.Aliases = 1;
            candidates.Add(s);
            if (!p.UploadQueued) { p.UploadQueued = true; s_poolUploads.Add(p); }
        }

        // A cheap bounded fingerprint chooses candidates. Equality never
        // depends on the fingerprint: compare every used byte and draw range.
        private static ulong GeometryFingerprint(Spot s, int stride, int[] offsets, int[] lengths)
        {
            ulong h = 14695981039346656037UL;
            void Mix(uint value) { h = unchecked((h ^ value) * 1099511628211UL); }
            Mix((uint)s.VertexCount); Mix((uint)s.IndexBytes); Mix((uint)s.Parts.Length);
            foreach (SubMeshDescriptor part in s.Parts)
            { Mix((uint)part.indexStart); Mix((uint)part.indexCount); Mix((uint)part.baseVertex); }

            // Increment the integer quotient and remainder rather than doing
            // a 64-bit divide per sample. Identical floor(i * (n-1)/(k-1)).
            int samples = System.Math.Min(16, s.VertexCount);
            int divisor = System.Math.Max(1, samples - 1);
            int step = (s.VertexCount - 1) / divisor, remStep = (s.VertexCount - 1) % divisor;
            int v = 0, rem = 0;
            byte[] vertices = s.Vb;
            for (int sample = 0; sample < samples; sample++)
            {
                int at = v * stride;
                for (int a = 0; a < offsets.Length; a++)
                {
                    int end = at + offsets[a] + lengths[a];
                    for (int k = at + offsets[a]; k < end; k++)
                        h = unchecked((h ^ vertices[k]) * 1099511628211UL);
                }
                v += step; rem += remStep;
                if (rem >= divisor) { v++; rem -= divisor; }
            }
            samples = System.Math.Min(32, s.IndexBytes);
            divisor = System.Math.Max(1, samples - 1);
            step = (s.IndexBytes - 1) / divisor; remStep = (s.IndexBytes - 1) % divisor;
            int index = 0; rem = 0;
            byte[] indices = s.Ib;
            for (int sample = 0; sample < samples; sample++)
            {
                h = unchecked((h ^ indices[index]) * 1099511628211UL);
                index += step; rem += remStep;
                if (rem >= divisor) { index++; rem -= divisor; }
            }
            return h;
        }

        private static bool SameGeometry(Pool p, Spot old, Spot next, int stride, int[] offsets, int[] lengths, VertexRun[] runs, int runCount, bool packed)
        {
            if (old.VertexCount != next.VertexCount || old.IndexBytes != next.IndexBytes ||
                old.Parts.Length != next.Parts.Length || !old.LocalBounds.Equals(next.LocalBounds)) return false;
            for (int i = 0; i < old.Parts.Length; i++)
            {
                SubMeshDescriptor a = old.Parts[i], b = next.Parts[i];
                if (a.indexStart != b.indexStart || a.indexCount != b.indexCount ||
                    a.baseVertex != b.baseVertex || a.topology != b.topology) return false;
            }
            int vAt = old.V * p.Stride, iAt = old.I * (p.Fmt == IndexFormat.UInt16 ? 2 : 4);
            if (!SameBytes(p.Ib, iAt, next.Ib, 0, next.IndexBytes)) return false;
            if (packed)
                return SameBytes(p.Vb, vAt, next.Vb, 0, next.VertexCount * stride);
            if (runs != null)
                return SameVertexRuns(next.Vb, stride, p.Vb, vAt, p.Stride, next.VertexCount, runs, runCount);
            for (int v = 0; v < next.VertexCount; v++)
                for (int a = 0; a < offsets.Length; a++)
                    if (!SameBytes(p.Vb, vAt + v * p.Stride + p.To[a],
                        next.Vb, v * stride + offsets[a], lengths[a])) return false;
            return true;
        }

        private struct VertexRun
        {
            internal int From, To, Length;
        }

        private static VertexRun[] VertexRuns(int[] offsets, int[] lengths, int[] to, out int count)
        {
            var runs = new VertexRun[offsets.Length];
            count = 0;
            for (int a = 0; a < offsets.Length; a++)
            {
                if (count != 0 && runs[count - 1].From + runs[count - 1].Length == offsets[a] &&
                    runs[count - 1].To + runs[count - 1].Length == to[a])
                    runs[count - 1].Length += lengths[a];
                else
                    runs[count++] = new VertexRun { From = offsets[a], To = to[a], Length = lengths[a] };
            }
            return runs;
        }

        private static void CopyVertexRuns(byte[] source, int stride, byte[] dest, int at, int destStride,
            int verts, VertexRun[] runs, int count)
        {
            for (int a = 0; a < count; a++)
            {
                VertexRun run = runs[a];
                int src = run.From, dst = at + run.To;
                for (int v = 0; v < verts; v++, src += stride, dst += destStride)
                    System.Buffer.BlockCopy(source, src, dest, dst, run.Length);
            }
        }

        private static bool SameVertexRuns(byte[] source, int stride, byte[] dest, int at, int destStride,
            int verts, VertexRun[] runs, int count)
        {
            for (int v = 0; v < verts; v++)
                for (int a = 0; a < count; a++)
                {
                    VertexRun run = runs[a];
                    if (!SameBytes(dest, at + v * destStride + run.To, source, v * stride + run.From, run.Length))
                        return false;
                }
            return true;
        }

        private static bool SameBytes(byte[] a, int at, byte[] b, int bt, int count)
        {
            int k = 0;
            for (; k <= count - 8; k += 8)
                if (System.BitConverter.ToUInt64(a, at + k) != System.BitConverter.ToUInt64(b, bt + k)) return false;
            for (; k < count; k++)
                if (a[at + k] != b[bt + k]) return false;
            return true;
        }
        // a model's vertices and triangles as the pools hold them, for the bounced light
        // (SkyRuntime.cs) to use without reading the model back a second time
        internal static bool Shape(Mesh mesh, out SkyRuntime.Geometry shape)
        {
            shape = default;
            if (!s_active || !s_spots.TryGetValue(mesh, out Spot s) || !s.Ready || s.Bad || s.VertexCount != mesh.vertexCount) return false;
            Pool p = s.P;
            for (int a = 0; a < p.Attrs.Length; a++)
            {
                if (p.Attrs[a].attribute != VertexAttribute.Position) continue;
                shape = new SkyRuntime.Geometry
                {
                    Vertices = p.Vb, VertexAt = s.V * p.Stride + p.To[a], Stride = p.Stride,
                    Indices = p.Ib, IndexAt = s.I * (p.Fmt == IndexFormat.UInt16 ? 2 : 4)
                };
                return true;
            }
            return false;
        }

        private static int Size(VertexAttributeDescriptor a)
        {
            switch (a.format)
            {
                case VertexAttributeFormat.Float32: case VertexAttributeFormat.UInt32: case VertexAttributeFormat.SInt32: return 4 * a.dimension;
                case VertexAttributeFormat.UNorm8: case VertexAttributeFormat.SNorm8: case VertexAttributeFormat.UInt8: case VertexAttributeFormat.SInt8: return a.dimension;
                default: return 2 * a.dimension;
            }
        }

        private static void Grow(ref byte[] a, int need)
        {
            if (a.Length >= need) return;
            System.Array.Resize(ref a, Mathf.NextPowerOfTwo(Mathf.Max(need, 64 * 1024)));
        }

        // New models to the graphics card. Out of room: a bigger shared model, all of it sent again.
        private static void Upload(Pool p)
        {
            if (!p.Reused && p.SentV == p.VbLen && p.SentI == p.IbLen && p.M != null) return;
            if (p.M == null || p.Verts > p.CapV || p.Indices > p.CapI)
            {
                if (p.M != null) { Object.Destroy(p.M); SunInvalidate(); s_depthDirty = true; } // recorded draws hold the old one
                p.CapV = Mathf.NextPowerOfTwo(Mathf.Max(p.Verts, 4096));
                p.CapI = Mathf.NextPowerOfTwo(Mathf.Max(p.Indices, 16384));
                var m = new Mesh { name = "Wire's batched pieces" };
                m.vertexBufferTarget |= GraphicsBuffer.Target.Raw; // read by shaders too (OneDraw)
                m.indexBufferTarget |= GraphicsBuffer.Target.Raw;
                m.SetVertexBufferParams(p.CapV, p.Attrs);
                m.SetIndexBufferParams(p.CapI, p.Fmt);
                m.SetSubMesh(0, new SubMeshDescriptor(0, 0), MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers);
                m.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
                m.UploadMeshData(true);
                p.M = m;

                p.SentV = p.SentI = 0;
                // The full upload below includes every reused allocation.
                p.ReusedV.Clear(); p.ReusedI.Clear(); p.Reused = false;
            }
            if (p.Reused || p.SentV < p.VbLen)
                using (GraphicsBuffer vb = p.M.GetVertexBuffer(0))
                {
                    if (p.Reused) p.ReusedV.Send(vb, p.Vb);
                    if (p.SentV < p.VbLen) vb.SetData(p.Vb, p.SentV, p.SentV, p.VbLen - p.SentV);
                }
            if (p.Reused || p.SentI < p.IbLen)
                using (GraphicsBuffer ib = p.M.GetIndexBuffer())
                {
                    if (p.Reused) p.ReusedI.Send(ib, p.Ib);
                    if (p.SentI < p.IbLen) ib.SetData(p.Ib, p.SentI, p.SentI, p.IbLen - p.SentI);
                }
            p.Reused = false;
            p.SentV = p.VbLen; p.SentI = p.IbLen;
        }

        // ---- Pieces ----
        // Something about this piece or world object changed (placed, loaded, parts switched, property
        // block, moved): it's looked at again before the next frame is drawn.
        internal static void Changed(Component who)
        {
            if (!s_active || who == null) return;
            Component c = who as Piece ?? who.GetComponentInParent<Piece>();
            if (c == null) c = who as ZNetView ?? who.GetComponentInParent<ZNetView>();
            if (c != null && s_pendingSet.Add(c)) s_pending.Add(c);
        }

        // A lid flip: the lights hear of it once the chest's batch shows the new lid. Redrawn any
        // sooner, a face would keep the old lid's shadow next to the new one.
        private static readonly List<Container> s_lids = new List<Container>();
        internal static void LidChanged(Container chest)
        {
            if (!s_active) { ShadowCache.LidFlipped(chest); return; }
            Changed(chest);
            s_lids.Add(chest);
        }

        // All of them, the frame they come. Valheim itself makes what's around you a little at a time
        // (ZNetScene.CreateObjects: a hundredth of what's waiting a frame, at least 10), so that's all
        // that's new in a frame while you play, and the batches are laid out once for it. Spread over
        // frames, a base would be laid out again every frame and only partly batched meanwhile.
        // Batch pieces switched on while playing: the whole base at once, a moment's hitch.
        private static void RegisterPending()
        {
            int done = 0;
            for (; done < s_pending.Count; done++)
            {
                Component c = s_pending[done];
                s_pendingSet.Remove(c);
                s_meshWait.Cancel(c);
                if (c == null) continue;
                // one object that can't be read must not hold up the rest, or this frame's draws
                try
                {
                    Piece p = c as Piece;
                    ZNetView nv = p == null ? c as ZNetView : null;
                    Owned old = null;
                    if (p != null) { if (s_byPiece.TryGetValue(p, out old)) s_byPiece.Remove(p); }
                    else if (nv != null && s_still.TryGetValue(nv, out old)) s_still.Remove(nv);
                    s_wasFace.Clear();
                    if (old != null)
                    {
                        foreach (Inst i in old.Insts) if (i.Face && i.R != null) s_wasFace.Add(i.R);
                        Release(old);
                    }
                    Owned now = null;
                    if (p != null)
                    {
                        now = RegisterPiece(p);
                    }
                    else if (nv != null && nv.IsValid() && !s_hold.ContainsKey(nv))
                    {
                        int type = nv.GetZDO().GetPrefab();
                        if (nv.TryGetComponent<TreeLog>(out var log))
                        {
                            bool settled = ShadowCache.SettledLog(log, nv, log.GetComponent<Rigidbody>());
                            if (settled)
                            {
                                nv.GetComponentsInChildren(true, s_rigidFound);
                                foreach (MeshRenderer r in s_rigidFound) RigidRemoveRenderer(r);
                                s_rigidFound.Clear();
                                now = Register(nv, type, true, StillKey(nv), false);
                            }
                            else
                            {
                                nv.GetComponentsInChildren(true, s_rigidFound);
                                foreach (MeshRenderer r in s_rigidFound) RigidRegisterRenderer(r);
                                s_rigidFound.Clear();
                            }
                        }
                        else if (World(nv, out bool harvestable, out bool mutable))
                        {
                            now = Register(nv, type, harvestable || mutable, StillKey(nv), !harvestable && !mutable, knownMutableWorld: mutable);
                        }
                    }
                    if (now != null) { if (p != null) s_byPiece[p] = now; else s_still[nv] = now; }
                    // a part the lights took from its batch, drawn by its own renderer now: the lights near
                    // it sort the object into their lists again
                    if (s_wasFace.Count > 0 && FacesByReach && !StillFace(now)) ShadowCache.PartsSwapped(c);
                }
                catch (System.Exception e) { Plugin.Log.LogError(e); }
            }
            s_pending.RemoveRange(0, done);
        }

        private static readonly List<Renderer> s_wasFace = new List<Renderer>();
        private static bool StillFace(Owned now)
        {
            foreach (Renderer r in s_wasFace)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                bool face = false;
                if (now != null) foreach (Inst i in now.Insts) if (i.R == r && i.Face) { face = true; break; }
                if (!face) return false;
            }
            return true;
        }

        // Answers that are the same for every copy of a piece type, worked out once:
        // whether the type is left alone, which materials are piece materials, LOD group shapes.
        private static readonly Dictionary<int, bool> s_skipType = new Dictionary<int, bool>();
        // Types whose parts come and go as other objects (a cooking station's food, a fermenter's barrel
        // contents): none of theirs go into the cached maps' batches, as a part gone would stay there.
        private static readonly Dictionary<int, bool> s_noFaceType = new Dictionary<int, bool>();
        private static readonly Dictionary<Material, Shader> s_batchShader = new Dictionary<Material, Shader>();

        // The shader that draws this material's batches, or null: Valheim's renderer draws it.
        // Rocks with a fresnel rim (black ice, the hateful blood) aren't in WireRock, the one plant with a metal
        // map isn't in WireVegetation.
        private static Shader BatchShader(Material m)
        {
            if (m == null) return null;
            if (!s_batchShader.TryGetValue(m, out Shader s))
            {
                string name = m.shader != null ? m.shader.name : null;
                s = name == "Custom/Piece" ? PieceShader
                    : name == "Custom/StaticRock" ? (RockShader != null && RockShader.isSupported && !m.IsKeywordEnabled("_FRESNEL_ON") ? RockShader : null)
                    : name == "Custom/Vegetation" ? (VegShader != null && VegShader.isSupported && !m.IsKeywordEnabled("_USEMETALMAP_ON") ? VegShader : null)
                    : name == "Custom/Grass" ? (GrassShader != null && GrassShader.isSupported ? GrassShader : null)
                    : name == "Custom/FlowOpaque" ? (FlowShader != null && FlowShader.isSupported ? FlowShader : null)
                    : name == "Custom/Creature" ? (CreatureShader != null && CreatureShader.isSupported && CreatureBatchable(m) ? CreatureShader : null)
                    : name == "Custom/Rug" ? (RugShader != null && RugShader.isSupported ? RugShader : null)
                    : name == "Standard TwoSided" ? (TwoSidedCutout(m) ? TwoSidedShader : null)
                    : IsStandard(name) ? (StandardBatchable(m) ? TwoSidedShader : null)
                    : null;
                s_batchShader[m] = s;
            }
            return s;
        }

        // WireCreature leaves out the noise glow, styles, snow cover and the hue/saturation/value shift:
        // a material that uses one of them stays Valheim's. At 0 they change nothing (see the shader).
        private static bool CreatureBatchable(Material m)
        {
            if (m.IsKeywordEnabled("NOISEGLOW")) return false;
            foreach (string name in s_creatureOff)
                if (m.HasFloat(name) && m.GetFloat(name) != 0f) return false;
            return true;
        }
        private static readonly string[] s_creatureOff = { "_UseStyles", "_SnowCover", "_Hue", "_Saturation", "_Value" };

        // WireTwoSided has the cutout look with an optional normal map and emission: anything else
        // (metal/gloss map, parallax, detail, blended modes) stays with Valheim's renderer.
        private static bool TwoSidedCutout(Material m)
        {
            if (TwoSidedShader == null || !TwoSidedShader.isSupported || !m.IsKeywordEnabled("_ALPHATEST_ON")) return false;
            foreach (string k in m.shaderKeywords)
                if (k != "_ALPHATEST_ON" && k != "_NORMALMAP" && k != "_EMISSION") return false;
            return true;
        }

        private const string StandardName = "Standard", SpecularName = "Standard (Specular setup)";
        private static bool IsStandard(string shader) => shader == StandardName || shader == SpecularName;

        // Unity's Standard shader (both setups), opaque or cutout, drawn by the same WireTwoSided with its back
        // faces left out. Blended modes, parallax, specular maps, detail on the second UVs and switched-off
        // highlights or reflections stay Valheim's.
        private static bool StandardBatchable(Material m)
        {
            if (TwoSidedShader == null || !TwoSidedShader.isSupported || TwoSidedShader.FindPropertyIndex("_WireOneSided") < 0 || m.renderQueue >= 3000) return false;
            bool specular = m.shader.name == SpecularName;
            foreach (string k in m.shaderKeywords)
                if (k == "_DETAIL_MULX2") { if (m.GetFloat("_UVSec") != 0f) return false; }
                else if (k != "_ALPHATEST_ON" && k != "_NORMALMAP" && k != "_EMISSION" && (specular || k != "_METALLICGLOSSMAP") && k != "_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A") return false;
            return true;
        }

        private static readonly List<MeshRenderer> s_found = new List<MeshRenderer>(32);
        // A model on its way into the batches
        private struct Take
        {
            internal MeshRenderer R;
            internal Mesh Mesh;
            internal Spot Spot;
            internal Matrix4x4 O2W;
            internal ShadowCastingMode Cast;
            internal int At, MaterialAt, Materials; // its place in the type's list, its materials in s_takeMaterials
            internal Spot Wall; // a stone wall's flattened shape, for the cached maps
            internal bool FaceOnly, Varied; // FaceOnly: Valheim draws it, only the cached maps take it from here
            internal Vector4 Uv;
        }
        private static readonly List<Take> s_take = new List<Take>(32);

        // The batches a model went into, kept with its type (Parts.cs): the next copy joins the same ones
        // when everything that picks a batch is the same, without looking each of them up again.
        private sealed class Join
        {
            internal BatchKey Key; // without part and material
            internal bool Asked;   // whether the cached maps were to take it from a batch
            internal Material[] Materials;
            internal Batch[] Batches;
            internal int[] Rows;
            internal bool[] Face, Flat;

            internal bool Fits(in BatchKey key, bool asked, int materialAt, int count)
            {
                if (Asked != asked || Materials.Length != count || !ReferenceEquals(Key.Mesh, key.Mesh) ||
                    Key.Layer != key.Layer || Key.Cast != key.Cast || Key.Receive != key.Receive || Key.Probes != key.Probes ||
                    Key.Reflect != key.Reflect || Key.Motion != key.Motion || Key.VariedUV != key.VariedUV) return false;
                for (int k = 0; k < count; k++)
                    if (!ReferenceEquals(Materials[k], s_takeMaterials[materialAt + k]) ||
                        Batches[k].Id >= s_batchList.Count || !ReferenceEquals(s_batchList[Batches[k].Id], Batches[k])) return false; // emptied and given up meanwhile
                return true;
            }
        }
        private static readonly List<Material> s_takeMaterials = new List<Material>(64);
        private static readonly List<LODGroup> s_lodGroups = new List<LODGroup>(4);
        private static readonly List<Material> s_matList = new List<Material>(4);
        // the object's LOD groups. Other: one we don't follow (SpeedTree, a fade by width), its models are left alone
        private static readonly List<(LodType type, Vector3 at, bool fades, bool other)> s_lodNow = new List<(LodType, Vector3, bool, bool)>();
        private static uint s_itemGen; // GpuItem.Gen
        private static MaterialPropertyBlock s_block;

        private static readonly int WindmillPrefab = "windmill".GetStableHashCode();

        private static Owned RegisterPiece(Piece p)
        {
            if (p.transform.parent != null) return null; // on a ship, a cart, another mod's moving thing
            ZNetView nv = p.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid()) return null; // the build preview, or not a real piece yet
            // Placeable food has Piece even while it is a loose physics item.
            // MakePiece enables WearNTear immediately, but destroys its body
            // at the end of the frame. Only the placed form is static.
            if (p.TryGetComponent<ItemDrop>(out var item) && !item.IsPiece() &&
                !(p.TryGetComponent<WearNTear>(out var placedWear) && placedWear.enabled)) return null;
            int type = nv.GetZDO().GetPrefab();
            if (type == WindmillPrefab && p.TryGetComponent<WearNTear>(out var wear))
            {
                GameObject housing = wear.m_new;
                if (housing != null && housing.activeInHierarchy && housing.transform.parent == p.transform)
                    return Register(p, type, true, PieceKey(p), true, housing.transform);
                return null;
            }
            // Only authored stationary, individually parity-checked housing subtrees.
            Transform fixedHousing = FixedMachineHousing(p, type);
            if (fixedHousing != null)
                return Register(p, type, true, PieceKey(p), true, fixedHousing, true);
            if (!s_skipType.TryGetValue(type, out bool skip))
                s_skipType[type] = skip =
                    p.GetComponentInChildren<Ship>(true) || p.GetComponentInChildren<Vagon>(true) ||
                    p.GetComponentInChildren<Windmill>(true) || p.GetComponentInChildren<Turret>(true) || AnimatorBesidesDoors(p) ||
                    p.GetComponentInChildren<Smelter>(true) || p.GetComponentInChildren<ItemStand>(true) || p.GetComponentInChildren<ArmorStand>(true) ||
                    p.GetComponentInChildren<MaterialVariation>(true) || UnsupportedVariation(p) ||
                    p.GetComponentInChildren<ShieldGenerator>(true) || p.GetComponentInChildren<TeleportWorld>(true);
            if (skip) return null; // parts that move, swap or get their look set later
            if (IsDoorType(p, type)) return RegisterDoor(p, type);
            if (!s_noFaceType.TryGetValue(type, out bool noFace))
                s_noFaceType[type] = noFace = p.GetComponentInChildren<CookingStation>(true) || p.GetComponentInChildren<Fermenter>(true);
            bool harvestable = Harvestable(p);
            return Register(p, type, noFace || harvestable, PieceKey(p), !harvestable);
        }

        private static readonly int SmelterPrefab = "smelter".GetStableHashCode(),
            ItemStandPrefab = "itemstand".GetStableHashCode(), ItemStandHPrefab = "itemstandh".GetStableHashCode(),
            TurretPrefab = "piece_turret".GetStableHashCode(), FulingTurretPrefab = "fuling_turret".GetStableHashCode(),
            ShieldPrefab = "piece_shieldgenerator".GetStableHashCode();
        // Machines with a still part and no script, body or animator in it (checked per prefab): the whole "New"
        // housing, or the named child of it where the rest moves. Their lava, doors, water and logs sit outside
        // it and stay with Valheim's renderer.
        private static readonly Dictionary<int, string> HousingTypes = new Dictionary<int, string>
        {
            { SmelterPrefab, "" }, { ItemStandPrefab, "" }, { ItemStandHPrefab, "" },
            { TurretPrefab, "Base" }, { FulingTurretPrefab, "Base" },
            { "charcoal_kiln".GetStableHashCode(), "" }, { "piece_FrostKiln".GetStableHashCode(), "" },
            { "piece_bathtub".GetStableHashCode(), "" }, { "piece_oven".GetStableHashCode(), "" },
            { "ArmorStand".GetStableHashCode(), "" }, { "incinerator".GetStableHashCode(), "" },
            { "blastfurnace".GetStableHashCode(), "low" }, { "eitrrefinery".GetStableHashCode(), "default_low" },
            { "piece_artisanstation".GetStableHashCode(), "low" }, { "piece_Lavalantern".GetStableHashCode(), "low" },
            { "piece_spinningwheel".GetStableHashCode(), "low" },
        };

        private static readonly List<Rigidbody> s_housingBodies = new List<Rigidbody>(8);
        private static readonly List<RandomMaterialValues> s_variations = new List<RandomMaterialValues>(4);
        private static Transform FixedMachineHousing(Piece p, int type)
        {
            Transform root = null;
            if (type == ShieldPrefab && p.TryGetComponent<ShieldGenerator>(out var shield))
            {
                if (shield.m_disabledObject != null && shield.m_disabledObject.activeInHierarchy &&
                    shield.m_disabledObject.transform.parent == p.transform)
                    root = shield.m_disabledObject.transform;
            }
            else if (HousingTypes.TryGetValue(type, out string part) &&
                     p.TryGetComponent<WearNTear>(out var wear) && wear.m_new != null &&
                     wear.m_new.activeInHierarchy && wear.m_new.transform.parent == p.transform)
            {
                root = wear.m_new.transform;
                if (part.Length != 0) root = root.Find(part);
            }
            if (root != null && p.TryGetComponent<ItemStand>(out var stand) && stand.m_attachOther != null &&
                stand.m_attachOther.IsChildOf(root)) return null;
            if (root == null || root.GetComponentInChildren<Animator>(true) != null ||
                root.GetComponentInParent<Animator>(true) != null) return null;
            root.GetComponentsInChildren(true, s_housingBodies);
            foreach (Rigidbody rb in s_housingBodies)
                if (!rb.isKinematic) return null;
            return root;
        }

        private static bool UnsupportedVariation(Piece piece)
        {
            piece.GetComponentsInChildren(true, s_variations);
            foreach (RandomMaterialValues variation in s_variations)
                foreach (var property in variation.m_vectorProperties)
                    foreach (string name in property.m_propertyNames)
                        if (name != "_UVOffset") return true;
            return false;
        }

        // A piece's or world object's parts into the batches. own: the key a light on it leaves out.
        private static Owned Register(Component root, int type, bool noFace, uint own, bool batchCachedFaces = true, Transform subtree = null, bool fixedMachine = false, bool? knownMutableWorld = null)
        {
            if (s_block == null) s_block = new MaterialPropertyBlock();

            // the renderers we can take, and whether their models are in the shared ones yet
            bool wait = false;
            MineRock5 combinedOre = root as MineRock5 ?? root.GetComponent<MineRock5>();
            bool mutableWorld = knownMutableWorld ?? (root is ZNetView mutableView && MutableWorld(mutableView));
            s_take.Clear(); s_takeMaterials.Clear();
            // the object's models and LOD groups, shared with the bounced light (Parts.cs); a housing
            // takes its own subtree's models and the whole object's groups
            if (subtree == null) Parts.Of(root.gameObject, s_found, s_lodGroups);
            else
            {
                subtree.GetComponentsInChildren(true, s_found);
                root.GetComponentsInChildren(true, s_lodGroups);
            }
            // where each is in the LODs, from the type's list (Parts.cs)
            Parts.Recipe recipe = Parts.LodsOf(combinedOre != null ? 0 : type, subtree == null, s_found, s_lodGroups);
            for (int at = 0; at < s_found.Count; at++)
            {
                MeshRenderer r = s_found[at];
                if (!r.enabled || !r.gameObject.activeInHierarchy || r.isPartOfStaticBatch || (r.forceRenderingOff && !FarLandsLink.Hides(r))) continue;
                if (combinedOre != null && r != OreCombinedRenderer(combinedOre)) continue;
                if (mutableWorld && r.GetComponentInParent<ZNetView>() != root) continue;
                if (mutableWorld && combinedOre == null &&
                    r.GetComponentInParent<StaticPhysics>(true) is StaticPhysics physics &&
                    physics.transform != root.transform) continue;
                MeshFilter mf = r.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null) continue;
                if (!Parts.Same(recipe, at, mesh)) recipe = Parts.Read(s_found, s_lodGroups);
                r.GetSharedMaterials(s_matList);
                if (s_matList.Count == 0 || s_matList.Count > mesh.subMeshCount) continue;
                if (fixedMachine && s_matList.Exists(m => m == null || m.shader.name != "Custom/Piece" && m.shader.name != "Custom/FlowOpaque" && !IsStandard(m.shader.name))) continue;
                // A mirrored part needs its culling flipped. Unity does that for its own draws, not for an
                // indirect one, so it stays Valheim's (WireTwoSided sorts out its own back faces).
                Matrix4x4 o2w = r.localToWorldMatrix;
                if (o2w.determinant < 0f && s_matList.Exists(m => BatchShader(m) != TwoSidedShader)) continue;
                ShadowCastingMode cast = r.shadowCastingMode;
                bool ok = cast != ShadowCastingMode.TwoSided;
                foreach (Material m in s_matList)
                    if (BatchShader(m) == null) { ok = false; break; }
                // Another shader (Grausten stone, a feast, candles), or both sides: Valheim's renderer still
                // draws it, the cached maps take it from a batch where it goes in as a plain model
                bool faceOnly = false;
                if (!ok)
                {
                    if (noFace || cast == ShadowCastingMode.Off) continue;
                    if (ShadowCache.FromBatches(r, mesh, s_matList, recipe, at))
                        foreach (Material m in s_matList)
                            if (ShadowCache.FromBatches(m, out bool flat) && flat) { faceOnly = true; break; }
                    if (!faceOnly) continue;
                }
                bool varied = false, unsupported = false;
                Vector4 uv = default;
                if (r.HasPropertyBlock())
                {
                    r.GetPropertyBlock(s_block);
                    if (!s_block.isEmpty && (faceOnly || !Block.ChangesNothing(r)))
                    {
                        if (faceOnly ||!PieceShader.keywordSpace.FindKeyword("WIRE_UV_INSTANCE").isValid || !Block.OnlyUV(r) || !s_block.HasVector(UvId)) continue;
                        foreach (Material m in s_matList) if (BatchShader(m) != PieceShader) { unsupported = true; break; }
                        if (unsupported) continue;
                        varied = true; uv = s_block.GetVector(UvId);
                    }
                    // A per-material block overrides the renderer-wide block.
                    for (int sub = 0; sub < s_matList.Count; sub++)
                    {
                        r.GetPropertyBlock(s_block, sub);
                        if (!s_block.isEmpty) { unsupported = true; break; }
                    }
                    if (unsupported) continue;
                }
                Spot spot = SpotOf(mesh);
                if (spot.Bad) continue;
                if (!spot.Ready)
                {
                    s_meshWait.Wait(root,spot);
                    wait = true;
                    continue;
                }
                Spot wall = null;
                if (!faceOnly && batchCachedFaces && cast != ShadowCastingMode.Off && ShadowCache.WallShape(r) is Mesh shape)
                {
                    wall = SpotOf(shape);
                    if (wall.Bad) wall = null;
                    else if (!wall.Ready) { s_meshWait.Wait(root, wall); wait = true; continue; }
                }
                int materialAt=s_takeMaterials.Count; if(!faceOnly)s_takeMaterials.AddRange(s_matList); 
                s_take.Add(new Take
                {
                    R = r, Mesh = mesh, Spot = spot, O2W = o2w, Cast = cast, At = at, MaterialAt = materialAt, Materials = s_matList.Count,
                    FaceOnly = faceOnly, Varied = varied, Uv = uv, Wall = wall,
                });
            }
            s_matList.Clear();
            if (wait || s_take.Count == 0) { s_found.Clear(); s_take.Clear(); s_takeMaterials.Clear(); return null; }

            // this object's LOD groups: on or off, and how big it stands
            s_lodNow.Clear();
            if (recipe.Sizes == null) { recipe.Sizes = new object[s_lodGroups.Count]; recipe.Scales = new Vector3[s_lodGroups.Count]; }
            for (int gi = 0; gi < s_lodGroups.Count; gi++)
            {
                LODGroup g = s_lodGroups[gi];
                int levels = recipe.Lods[gi];
                bool fades = recipe.Fade[gi] == LODFadeMode.CrossFade && recipe.CrossFades[gi];
                bool other = recipe.Fade[gi] != LODFadeMode.None && !fades || levels > 30;
                if (!g.enabled || other || levels == 0) // switched off: its renderers draw at every distance
                {
                    s_lodNow.Add((null, default, false, g.enabled && other));
                    continue;
                }
                Vector3 scale = g.transform.lossyScale;
                var t = recipe.Sizes[gi] as LodType;
                if (t == null || recipe.Scales[gi] != scale)
                {
                    recipe.Sizes[gi] = t = TypeFor(g, g.GetLODs());
                    recipe.Scales[gi] = scale;
                }
                s_lodNow.Add((t, g.transform.TransformPoint(g.localReferencePoint), fades, false));
            }
            s_lodGroups.Clear();

            Owned o = null;
            if (recipe.Joined == null) recipe.Joined = new object[s_found.Count];
            foreach (Take take in s_take)
            {
                MeshRenderer r = take.R;
                int at = take.At;
                (LodType, Vector3, int) lod = default;
                bool lodFades = false, lodOther = false;
                if (recipe.In[at] != null)
                    foreach ((int group, int mask) in recipe.In[at])
                    {
                        var now = s_lodNow[group];
                        lodOther |= now.other;
                        if (now.type == null) continue;
                        lodFades |= now.fades;
                        lod = (now.type, now.at, (lod.Item1 == now.type ? lod.Item3 : 0) | mask);
                    }
                if (lodOther) continue;
                if (take.FaceOnly) { o = TakeFaceOnly(root, o, r, take.Spot, own); continue; }

                if (o == null) o = new Owned { Root = root };
                var key = new BatchKey
                {
                    Layer = r.gameObject.layer, Cast = take.Cast, Receive = r.receiveShadows, Probes = r.lightProbeUsage,
                    Reflect = r.reflectionProbeUsage, Mesh = take.Spot.Geometry, VariedUV = take.Varied,
                    // Pieces stand still: camera motion, as Unity gives a still renderer. Per-object
                    // motion would make Unity draw the batches into the motion vectors without the
                    // pieces' positions (wrong vectors: flicker with DLAA and other upscalers).
                    Motion = r.motionVectorGenerationMode == MotionVectorGenerationMode.ForceNoMotion ? MotionVectorGenerationMode.ForceNoMotion : MotionVectorGenerationMode.Camera,
                };
                bool inLod = lod.Item1 != null;
                var gi = new GpuInst { O2W = take.O2W, W2O = r.worldToLocalMatrix };
                gi.W2O.m33 = gi.O2W.determinant < 0f ? -1f : 1f;
                Bounds box = r.bounds;
                var join = recipe.Joined[at] as Join;
                bool asked = batchCachedFaces && take.Cast != ShadowCastingMode.Off;
                if (join == null || !join.Fits(key, asked, take.MaterialAt, take.Materials))
                    recipe.Joined[at] = join = JoinFor(key, asked, take, recipe);
                else if (asked) ShadowCache.TellFar(r, recipe, at);
                int rendererStart = o.Insts.Count;
                for (int sub = 0; sub < take.Materials; sub++)
                {
                    var inst = new Inst { R = r, O = o, Box = box, Fades = inLod && lodFades,
                        Face = join.Face[sub], FaceFlat = join.Flat[sub], MaterialRow = join.Rows[sub] };
                    AddTo(join.Batches[sub], inst);
                    inst.Slot = TakeSlot();
                    s_inst[inst.Slot] = gi;
                    if (take.Varied) { s_uvOffsets[inst.Slot] = take.Uv; s_uvDirty.Add(inst.Slot); }
                    s_items[inst.Slot] = new GpuItem
                    {
                        Center = box.center, Extents = box.extents, Batch = (uint)inst.B.Id,
                        LodPoint = inLod ? lod.Item2 : Vector3.zero,
                        Lod = inLod ? (uint)lod.Item1.First | ((uint)lod.Item1.Heights.Length << 16) : 0u,
                        Mask = inLod ? (uint)lod.Item3 : 0u, Pad0 = own, // a light leaves out its own piece
                        Gen = ++s_itemGen, Pad2 = (uint)inst.MaterialRow,
                    };
                    if (inst.Fades) s_fadeParts++;
                    SetFlags(inst);
                    o.Insts.Add(inst);
                }
                if (take.Wall != null) AddWallFaces(o, r, take, gi, box, own);
                o.Renderers.Add(r);
                RegisterRendererParts(s_byRenderer, r, o, rendererStart);
                r.forceRenderingOff = !s_paused || FarLandsLink.Hides(r);
            }
            s_found.Clear(); s_take.Clear(); s_takeMaterials.Clear(); s_matList.Clear();

            return o == null || o.Insts.Count == 0 ? null : o;
        }

        // The batches this model's parts belong in, made where there's none yet
        private static Join JoinFor(BatchKey key, bool asked, in Take take, Parts.Recipe recipe)
        {
            int count = take.Materials;
            var join = new Join
            {
                Key = key, Asked = asked, Materials = new Material[count], Batches = new Batch[count],
                Rows = new int[count], Face = new bool[count], Flat = new bool[count],
            };
            s_matList.Clear();
            for (int k = 0; k < count; k++) s_matList.Add(join.Materials[k] = s_takeMaterials[take.MaterialAt + k]);
            bool face = asked && ShadowCache.FromBatches(take.R, take.Mesh, s_matList, recipe, take.At);
            for (int sub = 0; sub < count; sub++)
            {
                key.Sub = sub; key.Mat = join.Materials[sub];
                join.Face[sub] = face && ShadowCache.FromBatches(key.Mat, out join.Flat[sub]);
                join.Batches[sub] = BatchFor(key, take.Spot, join.Face[sub] && join.Flat[sub], out join.Rows[sub]);
            }
            return join;
        }

        // A part Valheim keeps drawing: its plain-model parts into batches the cached maps alone draw from.
        private static Owned TakeFaceOnly(Component root, Owned o, MeshRenderer r, Spot spot, uint own)
        {
            r.GetSharedMaterials(s_matList);
            var gi = new GpuInst { O2W = r.localToWorldMatrix, W2O = r.worldToLocalMatrix };
            gi.W2O.m33 = gi.O2W.determinant < 0f ? -1f : 1f;
            Bounds box = r.bounds;
            // one key for the rest: the maps draw it however it casts
            var key = new BatchKey { Mesh = spot.Geometry, Cast = ShadowCastingMode.On, FaceOnly = true };
            bool any = false;
            int rendererStart = o?.Insts.Count ?? 0;
            for (int sub = 0; sub < s_matList.Count; sub++)
            {
                if (!ShadowCache.FromBatches(r, s_matList[sub], out bool flat) || !flat) continue;
                if (o == null) o = new Owned { Root = root };
                key.Sub = sub; key.Mat = ShadowCache.FlatCaster(s_matList[sub]);
                var inst = new Inst { R = r, O = o, Box = box, Face = true, FaceFlat = true };
                Add(inst, key, spot);
                inst.Slot = TakeSlot();
                s_inst[inst.Slot] = gi;
                s_items[inst.Slot] = new GpuItem
                {
                    Center = box.center, Extents = box.extents, Batch = (uint)inst.B.Id, Pad0 = own,
                };
                SetFlags(inst);
                o.Insts.Add(inst);
                any = true;
            }
            if (any) { o.FaceRenderers.Add(r); RegisterRendererParts(s_faceBy, r, o, rendererStart); }
            s_matList.Clear();
            return o;
        }

        // A stone wall casts from a flattened copy of itself (ShadowCache.FlatWall): the cached maps take
        // that from batches of its own, never drawn on screen.
        private static void AddWallFaces(Owned o, MeshRenderer r, in Take take, in GpuInst gi, Bounds box, uint own)
        {
            for (int sub = 0; sub < take.Materials; sub++)
            {
                Material m = s_takeMaterials[take.MaterialAt + sub];
                if (!ShadowCache.WallMaterial(m, out bool flat)) continue;
                var key = new BatchKey
                {
                    Layer = r.gameObject.layer, Mesh = take.Wall.Geometry, Sub = sub, Cast = ShadowCastingMode.On, FaceOnly = true,
                    Mat = flat ? ShadowCache.FlatCaster(m) : m,
                };
                var inst = new Inst { R = r, O = o, Box = box, Face = true, FaceFlat = flat, OwnShape = true };
                Add(inst, key, take.Wall);
                inst.Slot = TakeSlot();
                s_inst[inst.Slot] = gi;
                s_items[inst.Slot] = new GpuItem
                {
                    Center = box.center, Extents = box.extents, Batch = (uint)inst.B.Id, Pad0 = own,
                    Gen = ++s_itemGen, Pad2 = (uint)inst.MaterialRow,
                };
                SetFlags(inst);
                o.Insts.Add(inst);
            }
        }

        private static void RegisterRendererParts(Dictionary<Renderer, Inst> map, Renderer r, Owned o, int start)
        {
            Inst first = o.Insts[start];
            for (int k = start + 1; k < o.Insts.Count; k++)
                o.Insts[k - 1].NextRenderer = o.Insts[k];
            if (map.TryGetValue(r, out Inst previous) && ReferenceEquals(previous.O, o))
            {
                while (previous.NextRenderer != null) previous = previous.NextRenderer;
                previous.NextRenderer = first;
            }
            else map[r] = first;
        }

        private static void SetFlags(Inst i)
        {
            uint f = 0;
            if (!FarLandsLink.Hides(i.R))
            {
                if (i.B.Key.FaceOnly) f = 16;
                else
                {
                    ShadowCastingMode cast = i.B.Key.Cast;
                    if (cast != ShadowCastingMode.ShadowsOnly) f |= 1;
                    if (cast == ShadowCastingMode.On && !i.B.Rug) f |= 2; // a rug has no shadow pass: its group has no shadow list (JoinGroup)
                    if (s_items[i.Slot].Lod != 0) { f |= 8; if (i.Fades) f |= 32; }
                    if (i.Face) f |= 16;
                    if (i.B.Key.Dynamic) f |= 64;
                }
            }
            uint old=s_items[i.Slot].Flags; if(old==f)return; ChangeGroupFlags(i.B.G,old,f);
            s_items[i.Slot].Flags=f;
            Touch(i.Slot);
        }
        private static void ChangeGroupFlags(Group g,uint old,uint next)
        {
            g.ScreenParts+=(int)(next&1)-(int)(old&1);
            g.ShadowParts+=(int)((next>>1)&1)-(int)((old>>1)&1);
        }
        private static void SlotTaken(int slot)
        {
            if(slot>=s_liveEnd)s_liveEnd=slot+1;
        }
        private static void SlotFreed(int slot)
        {
            if(slot!=s_liveEnd-1)return;
            while(s_liveEnd>0 && s_items[s_liveEnd-1].Batch==Free)s_liveEnd--;
        }
        private static int TakeSlot()
        {
            int s;
            if (s_freeSlots.Count > 0) s = s_freeSlots.Pop();
            else
            {
                s = s_slots++;
                if (s >= s_inst.Length)
                {
                    int cap = s_inst.Length * 2;
                    System.Array.Resize(ref s_inst, cap);
                    System.Array.Resize(ref s_items, cap);
                    System.Array.Resize(ref s_uvOffsets, cap);
                }
            }
            SlotTaken(s); s_matrixDirty.Add(s);
            s_itemDirty.Add(s);
            return s;
        }

        private static void Touch(int slot) => s_itemDirty.Add(slot);

        // Back to a normal renderer.
        private static void Release(Owned o)
        {
            StopFollowing(o);
            foreach (Inst i in o.Insts) Remove(i);
            foreach (Renderer r in o.Renderers)
            {
                // Destroyed Unity objects still have managed dictionary keys.
                if (ReferenceEquals(r, null)) continue;
                s_byRenderer.Remove(r);
                if (r == null) continue;
                r.forceRenderingOff = FarLandsLink.Hides(r); // FarLands still has it hidden
            }
            foreach (Renderer r in o.FaceRenderers) if (!ReferenceEquals(r, null)) s_faceBy.Remove(r);
        }

        internal static void Gone(Piece p)
        {
            if (!s_active || ReferenceEquals(p, null)) return;
            if (s_byPiece.TryGetValue(p, out Owned o)) { Release(o); s_byPiece.Remove(p); }
            
            s_meshWait.Cancel(p);
            if (s_pendingSet.Remove(p)) s_pending.Remove(p);
        }

        // FarLands hid this renderer or gave it back (FarLandsLink): its parts leave or rejoin the lists.
        internal static void FarLandsChanged(Renderer r)
        {
            if (!s_active) return;
            SortAgain(r.transform.root); // FarLands hid or showed a part: lights go through it again
            bool hidden = FarLandsLink.Hides(r);
            if (s_rigidByRenderer.TryGetValue(r, out RigidSource rigid) && rigid.Owned) { RigidSetOwned(rigid, true); if (rigid.Packed != null) foreach (Inst i in rigid.Packed.Insts) if (i.B != null) SetFlags(i); s_cull = true; }
            if (s_byRenderer.TryGetValue(r, out Inst first))
            {
                for (Inst i = first; i != null; i = i.NextRenderer) if (i.R == r && i.B != null) SetFlags(i);
                if (!hidden) r.forceRenderingOff = !s_paused;
                s_cull = true;
            }
            if (s_faceBy.TryGetValue(r, out Inst faceFirst))
                for (Inst i = faceFirst; i != null; i = i.NextRenderer) if (i.R == r && i.B != null) SetFlags(i);
        }

        // ---- Point lights' cached maps ----
        // One draw per piece near the light (ShadowCache.DrawDirect) is about 3 ms a face at a base,
        // redrawn after each placement or break. So the batches a cube face touches are drawn instead,
        // the card picking their pieces that reach the face (FaceCull), into the same depth pass and with
        // the same shadow pass the pieces' own renderers have (ShadowCache.DrawRippledInto).
        private static GraphicsBuffer s_faceIdBuf, s_faceArgsBuf, s_faceListBuf;
        private static uint[] s_faceIdArr = new uint[64];
        private static int s_faceCount, s_kFace = -1, s_castPass = -1;
        private static int s_kFaceTile = -1, s_kFacePack = -1;

        [StructLayout(LayoutKind.Sequential)]
        private struct FaceTileJob { public uint Draw, Tile, First, Count; }
        private static FaceTileJob[] s_faceJobs = new FaceTileJob[64];
        private static GraphicsBuffer s_faceJobsBuf, s_faceCountsBuf, s_faceTempBuf;
        private static readonly int FaceTilesId = Shader.PropertyToID("_WireFaceTiles"),
            FaceTileCountsId = Shader.PropertyToID("_WireFaceTileCounts"),
            FaceTempId = Shader.PropertyToID("_WireFaceTemp");

        private static readonly Dictionary<Material, Material> s_faceMats = new Dictionary<Material, Material>();
        private static MaterialPropertyBlock s_faceProps;
        private static readonly int FaceIdsId = Shader.PropertyToID("_WireFaceIds"), ArgsInId = Shader.PropertyToID("_WireArgsIn"),
            FaceArgsId = Shader.PropertyToID("_WireFaceArgs"), FaceListRwId = Shader.PropertyToID("_WireFaceListRW"),
            LightId = Shader.PropertyToID("_WireLight"), FaceBitId = Shader.PropertyToID("_WireFaceBit"), SkipId = Shader.PropertyToID("_WireSkip"),
            DrawArgsId = Shader.PropertyToID("unity_IndirectDrawArgs"), CommandId = Shader.PropertyToID("unity_BaseCommandID");

        // How far a batched part reaches with its ripple, for redrawing only that patch of a face.
        // False: not known, the whole face is redrawn.
        internal static bool TryBoundRippledFacePart(Renderer r, int sub, out Bounds box)
        {
            box = default;
            if (!s_active || r == null) return false;
            if (!s_byRenderer.TryGetValue(r, out Inst first) && !s_faceBy.TryGetValue(r, out first)) return false;
            for (Inst i = first; i != null; i = i.NextRenderer)
            {
                Batch b = i.B;
                if (i.R != r || b == null || b.Key.Sub != sub || !i.Face || i.FaceFlat) continue;
                if (b.G == null || b.Key.Mesh == null) return false;
                Material mine = b.G.Rp.material;
                if (mine == null || (mine.shader != PieceShader && mine.shader != RockShader)) return false;
                if (s_faceMats.TryGetValue(mine, out Material draw) && draw != null) mine = draw;
                if (!mine.HasProperty("_RippleDistance")) return false;
                float displacement = Mathf.Abs(mine.GetFloat("_RippleDistance"));
                GpuInst gpu = s_inst[i.Slot];
                // Both shipped ripple shaders multiply three bounded sine
                // products by RippleDistance, then by W2O and O2W. Piece's
                // 0.4 y factor only narrows this conservative component box.
                if (!ShadowCache.TryBoundMesh(gpu.O2W, gpu.W2O, b.S.LocalBounds, displacement, out box))
                    return false;
                box.Encapsulate(i.Box);
                return true;
            }
            return false;
        }
        internal static int FaceBatch(Renderer r, int sub, out bool flat)
        {
            flat = false;
            if (!s_active || r == null) return -1;
            if (!s_byRenderer.TryGetValue(r, out Inst first))
            {
                if (!s_faceBy.TryGetValue(r, out first)) return -1;
                // Valheim switched it off since (a fire's logs, a feast eaten): out of its batch now, before
                // the face's cull, and the piece looked at again
                if (!r.enabled || !r.gameObject.activeInHierarchy) { DropFaceOnly(r, first.O); return -1; }
            }
            for (Inst i = first; i != null; i = i.NextRenderer)
                if (i.R == r && i.B != null && i.B.Key.Sub == sub)
                {
                    if (!i.Face) continue; // a wall's screen entry: its shadow one follows
                    flat = i.FaceFlat;
                    return i.B.Id;
                }
            return -1;
        }

        // A cached face takes the batches by the light's reach (OnePass.DrawDirect): their pieces were left
        // out of its lists (SortRoot), FaceCull picks the ones that reach the face.
        internal static bool FacesByReach => s_active;

        private static readonly List<Renderer> s_gone = new List<Renderer>();
        private static readonly ShadowSpatialIndex<Inst> s_staticFaces = new ShadowSpatialIndex<Inst>();
        private static readonly List<Inst> s_staticCandidates = new List<Inst>(128);
        private static readonly Dictionary<Batch, List<Inst>> s_staticChecks = new Dictionary<Batch, List<Inst>>();
        private static readonly Stack<List<Inst>> s_staticCheckFree = new Stack<List<Inst>>();
        private static uint[] s_staticCheckBits = new uint[32];
        private static readonly int[] s_lowBit = { 0,1,28,2,29,14,24,3,30,22,20,15,25,17,4,8,
            31,27,13,23,21,19,16,7,26,12,18,6,11,5,10,9 };
        private static int LowBitIndex(uint value) =>
            s_lowBit[unchecked((value & (0u - value)) * 0x077CB531u) >> 27];

        private static void CollectGoneFaceMembers(Batch batch, List<Inst> candidates)
        {
            // Visit exactly the original member order without a comparison
            // sort or walking the whole batch. Previous removals can swap
            // indices, so build the bitset from their current indices.
            int words = (batch.Members.Count + 31) >> 5;
            if (s_staticCheckBits.Length < words) System.Array.Resize(ref s_staticCheckBits, Mathf.NextPowerOfTwo(words));
            System.Array.Clear(s_staticCheckBits, 0, words);
            foreach (Inst i in candidates)
                if (i.B == batch) s_staticCheckBits[i.Index >> 5] |= 1u << (i.Index & 31);
            s_gone.Clear();
            for (int w = 0; w < words; w++)
            {
                uint bits = s_staticCheckBits[w];
                while (bits != 0)
                {
                    Inst i = batch.Members[(w << 5) + LowBitIndex(bits)];
                    bits &= bits - 1;
                    if ((i.R == null || !i.R.enabled || !i.R.gameObject.activeInHierarchy) && !s_gone.Contains(i.R))
                        s_gone.Add(i.R);
                }
            }
        }

        internal static ulong FaceMembershipRevision { get; private set; }

        private static readonly List<Batch> s_faceAccepted = new List<Batch>();
        private static bool s_faceNeighborhoodValid;
        private static ulong s_faceNeighborhoodRevision;
        private static Vector3 s_faceNeighborhoodCenter;
        private static float s_faceNeighborhoodRange;

        private static void ClearFaceNeighborhood()
        {
            s_faceNeighborhoodValid = false;
            foreach (List<Inst> list in s_staticChecks.Values) { list.Clear(); s_staticCheckFree.Push(list); }
            s_staticChecks.Clear(); s_staticCandidates.Clear(); s_faceAccepted.Clear();
        }

        internal static void NearBatches(Vector3 c, float range, List<int> ids, List<bool> flats, List<Bounds> boxes, bool retain)
        {
            float range2 = range * range;
            ulong revision = FaceMembershipRevision;
            bool hadNeighborhood = s_faceNeighborhoodValid;
            bool reuse = hadNeighborhood && revision == s_faceNeighborhoodRevision &&
                s_faceNeighborhoodCenter.Equals(c) && s_faceNeighborhoodRange.Equals(range);
            s_faceNeighborhoodValid = false;
            try
            {
                if (!reuse)
                {
                    if (hadNeighborhood) ClearFaceNeighborhood();
                    s_staticFaces.Query(c, range, s_staticCandidates);
                    foreach (Inst i in s_staticCandidates)
                    {
                        Batch b = i.B;
                        if (b == null || i.Box.SqrDistance(c) > range2) continue;
                        if (!s_staticChecks.TryGetValue(b, out List<Inst> list))
                        {
                            list = s_staticCheckFree.Count != 0 ? s_staticCheckFree.Pop() : new List<Inst>(8);
                            s_staticChecks.Add(b, list);
                        }
                        list.Add(i);
                    }
                    s_staticCandidates.Clear();
                }
                int resume = 0;
                if (reuse)
                {
                    foreach (Batch b in s_faceAccepted)
                    {
                        // Renderer visibility can change without membership events.
                        if (b.Key.FaceOnly && s_staticChecks.TryGetValue(b, out List<Inst> list))
                        {
                            CollectGoneFaceMembers(b, list);
                            foreach (Renderer r in s_gone)
                                if (r != null && s_faceBy.TryGetValue(r, out Inst first)) DropFaceOnly(r, first.O);
                        }
                        if (b.G != null && b.FaceItems > 0)
                        {
                            ids.Add(b.Id); flats.Add(b.FaceFlat); boxes.Add(b.FaceBox);
                        }
                        resume = b.Id + 1;
                        // Removal can affect a later batch's box or members. Resume
                        // the original ordered traversal at the next ID, not a stale set.
                        if (revision != FaceMembershipRevision) break;
                    }
                    if (revision == FaceMembershipRevision) resume = s_batchList.Count;
                }
                for (int k = resume; k < s_batchList.Count; k++)
                {
                    Batch b = s_batchList[k];
                    if (b == null || b.G == null || b.FaceItems <= 0) continue;
                    if (b.FaceBoxDirty)
                    {
                        b.FaceBoxDirty = false;
                        bool any = false;
                        foreach (Inst i in b.Members)
                            if (i.Face) { if (any) b.FaceBox.Encapsulate(i.Box); else { b.FaceBox = i.Box; any = true; } }
                    }
                    if (b.FaceBox.SqrDistance(c) > range2) continue;
                    if (b.Key.FaceOnly && s_staticChecks.TryGetValue(b, out List<Inst> list))
                    {
                        CollectGoneFaceMembers(b, list);
                        foreach (Renderer r in s_gone)
                            if (r != null && s_faceBy.TryGetValue(r, out Inst first)) DropFaceOnly(r, first.O);
                        if (b.G == null || b.FaceItems <= 0) continue;
                    }
                    ids.Add(b.Id); flats.Add(b.FaceFlat); boxes.Add(b.FaceBox);
                    if (!reuse && retain) s_faceAccepted.Add(b);
                }
                if (retain && revision == FaceMembershipRevision)
                {
                    s_faceNeighborhoodRevision = revision;
                    s_faceNeighborhoodCenter = c;
                    s_faceNeighborhoodRange = range;
                    s_faceNeighborhoodValid = true;
                }
            }
            finally
            {
                if (!s_faceNeighborhoodValid) ClearFaceNeighborhood();
                s_gone.Clear();
            }
        }
        // ---- Lights sorting objects into their lists (ShadowCache.SortRoot) ----
        // An object whose every part is in batches gives a light nothing to sort: the light takes it by
        // reach (OnePass.DrawDirect). Once one light found that, the others skip going through its parts,
        // until it changes: taken over again (a new Owned), its look changed (Resort), a part dropped.
        private static Owned OwnedOf(Transform root)
        {
            Piece p = root.GetComponent<Piece>();
            if (p != null) return s_byPiece.TryGetValue(p, out Owned o) && !s_pendingSet.Contains(p) ? o : null;
            ZNetView nv = root.GetComponent<ZNetView>();
            return nv != null && s_still.TryGetValue(nv, out Owned s) && !s_pendingSet.Contains(nv) ? s : null;
        }

        internal static bool NothingToSort(Transform root)
        {
            if (!FacesByReach) return false;
            Owned o = OwnedOf(root);
            return o != null && o.NothingLeft;
        }

        internal static void SortedNothing(Transform root)
        {
            if (!FacesByReach) return;
            Owned o = OwnedOf(root);
            // a door's parts leave a light's lists while it swings, so a sort that found nothing then says nothing later
            if (o != null && o.Moving.Count == 0) o.NothingLeft = true;
        }

        internal static void SortAgain(Transform root)
        {
            Owned o = OwnedOf(root);
            if (o != null) o.NothingLeft = false;
        }
        private static void DropFaceOnly(Renderer r, Owned o)
        {
            for (int k = o.Insts.Count - 1; k >= 0; k--)
                if (o.Insts[k].R == r) { Remove(o.Insts[k]); o.Insts.RemoveAt(k); }
            o.FaceRenderers.Remove(r);
            o.NothingLeft = false; // sorted again when it's back
            s_faceBy.Remove(r);
            if (o.Root != null) Changed(o.Root);
        }

        // The key FaceCull leaves out (a light's own piece), 0 for none.
        internal static uint PieceKey(Piece p) => p != null ? (uint)p.GetInstanceID() : 0u;

        // Picks the listed batches' pieces that reach this face. Recorded before the face's depth pass.
        private static readonly int FacePatchedId = Shader.PropertyToID("_WireFacePatched"),
            FacePatchId = Shader.PropertyToID("_WireFacePatch"), FacePatchReachId = Shader.PropertyToID("_WireFacePatchReach");
        internal static bool FaceCull(CommandBuffer cb, List<int> ids, Vector3 light, float range, int face, uint skip,
            Vector4[] patch, float patchReach)
        {
            s_faceCount = 0;
            if (!s_active || ids.Count == 0 || s_groups.Count == 0) return false;
            Send(); // what changed since the frame's own (a piece broken last frame)
            if (s_itemBuf == null || s_batchBuf == null || s_argsBuf == null || s_listBuf == null) return false;

            int n = ids.Count;
            PrepareFaceIds(ids);
            if (s_faceIdBuf == null || s_faceIdBuf.count < n)
            {
                s_faceIdsUploaded = false;
                s_faceIdBuf?.Release(); s_faceArgsBuf?.Release();
                int cap = Mathf.NextPowerOfTwo(Mathf.Max(n, 64));
                s_faceIdBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, 4);
                s_faceArgsBuf = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, cap * 5, 4);
            }
            int faceCapacity = Mathf.NextPowerOfTwo(Mathf.Max(s_shownListSize, 1024));
            if (s_faceListBuf == null || s_faceListBuf.count < faceCapacity)
            {
                s_faceListBuf?.Release();
                s_faceListBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, faceCapacity, 4);
            }
            if (!s_faceIdsUploaded)
            {
                cb.SetBufferData(s_faceIdBuf, s_faceIdArr, 0, 0, n);
                s_faceIdsRecorded = true;
            }
            ComputeShader cs = CullCompute;
            cb.SetComputeVectorParam(cs, LightId, new Vector4(light.x, light.y, light.z, range));
            cb.SetComputeIntParam(cs, FaceBitId, 1 << face);
            cb.SetComputeIntParam(cs, SkipId, unchecked((int)skip));
            cb.SetComputeIntParam(cs, FacePatchedId, patch != null ? 1 : 0);
            if (patch != null)
            {
                cb.SetComputeVectorArrayParam(cs, FacePatchId, patch);
                cb.SetComputeFloatParam(cs, FacePatchReachId, patchReach);
            }
            if (!TryFaceTiles(cb, cs, ids))
            {
                // The hardware's limit on a dispatch.
                if (s_kFace < 0) s_kFace = cs.FindKernel("FaceCull");
                cb.SetComputeBufferParam(cs, s_kFace, FaceIdsId, s_faceIdBuf);
                cb.SetComputeBufferParam(cs, s_kFace, BatchesId, s_batchBuf);
                cb.SetComputeBufferParam(cs, s_kFace, MembersId, s_memberBuf);
                cb.SetComputeBufferParam(cs, s_kFace, ItemsId, s_itemBuf);
                cb.SetComputeBufferParam(cs, s_kFace, ArgsInId, s_argsBuf);
                cb.SetComputeBufferParam(cs, s_kFace, FaceArgsId, s_faceArgsBuf);
                cb.SetComputeBufferParam(cs, s_kFace, FaceListRwId, s_faceListBuf);
                cb.DispatchCompute(cs, s_kFace, n, 1, 1);
            }
            s_faceCount = n;
            return true;
        }

        // FaceCull's pieces (ids[from..from+count]) into the face: by their shadow pass into the depth pass,
        // from both sides as the face's other casters, or (flat) as DrawDirect's models (WireShadowFrontBack pass 3).
        private static int[] s_faceTileCounts = new int[64], s_faceTileScratch = new int[64];
        private static int s_faceTileLayoutCount = -1, s_faceTileMulti;
        private static bool s_faceTilesUploaded, s_faceTilesRecorded;

        private static int s_faceIdCount = -1;
        private static bool s_faceIdsUploaded, s_faceIdsRecorded;
        private static void PrepareFaceIds(List<int> ids)
        {
            int n = ids.Count;
            if (s_faceIdArr.Length < n) System.Array.Resize(ref s_faceIdArr, Mathf.NextPowerOfTwo(n));
            int first = 0;
            if (s_faceIdCount == n)
            {
                while (first < n && s_faceIdArr[first] == (uint)ids[first]) first++;
                if (first == n) return;
            }
            s_faceIdsUploaded = false;
            for (int k = first; k < n; k++) s_faceIdArr[k] = (uint)ids[k];
            s_faceIdCount = n;
        }

        internal static void BeginFaceTileSubmission()
        {
            s_faceTilesRecorded = s_faceIdsRecorded = false;
        }
        internal static void CommitFaceTileSubmission()
        {
            if (s_faceTilesRecorded) s_faceTilesUploaded = true;
            if (s_faceIdsRecorded) s_faceIdsUploaded = true;
            s_faceTilesRecorded = s_faceIdsRecorded = false;
        }

        private static bool PrepareFaceTileLayout(List<int> ids, out int jobs, out int multi)
        {
            jobs = multi = 0;
            int n = ids.Count;
            if (s_faceTileScratch.Length < n)
                System.Array.Resize(ref s_faceTileScratch, Mathf.NextPowerOfTwo(n));
            bool same = s_faceTileLayoutCount == n;
            for (int k = 0; k < n; k++)
            {
                int id = ids[k];
                if (id < 0 || id >= s_batchList.Count || s_batchList[id] == null) return false;
                int count = Mathf.Max(1, (s_batchList[id].Members.Count + 255) / 256);
                jobs += count;
                if (jobs > 65535) return false;
                s_faceTileScratch[k] = count;
                if (same && s_faceTileCounts[k] != count) same = false;
            }
            if (same)
            {
                multi = s_faceTileMulti;
                return true;
            }
            if (s_faceJobs.Length < jobs) System.Array.Resize(ref s_faceJobs, Mathf.NextPowerOfTwo(jobs));
            int next = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                for (int k = 0; k < n; k++)
                {
                    int count = s_faceTileScratch[k];
                    if ((count == 1) != (pass == 1)) continue;
                    int first = next;
                    for (int j = 0; j < count; j++)
                        s_faceJobs[next++] = new FaceTileJob { Draw = (uint)k, Tile = (uint)j, First = (uint)first, Count = (uint)count };
                }
                if (pass == 0) multi = next;
            }
            int[] old = s_faceTileCounts; s_faceTileCounts = s_faceTileScratch; s_faceTileScratch = old;
            s_faceTileLayoutCount = n; s_faceTileMulti = multi;
            s_faceTilesUploaded = false;
            return true;
        }

        private static bool TryFaceTiles(CommandBuffer cb, ComputeShader cs, List<int> ids)
        {
            if (s_kFaceTile < 0)
            {
                s_kFaceTile = cs.FindKernel("FaceTileCull");
                s_kFacePack = cs.FindKernel("FaceTilePack");
            }
            if (!PrepareFaceTileLayout(ids, out int jobs, out int multi)) return false;
            if (s_faceJobsBuf == null || s_faceJobsBuf.count < jobs)
            {
                s_faceTilesUploaded = false;
                s_faceJobsBuf?.Release(); s_faceCountsBuf?.Release();
                int cap = Mathf.NextPowerOfTwo(Mathf.Max(jobs, 64));
                s_faceJobsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, 16);
                s_faceCountsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, 4);
            }
            int tempSize = multi == 0 ? 1 : s_faceListBuf.count;
            if (s_faceTempBuf == null || s_faceTempBuf.count < tempSize)
            {
                s_faceTempBuf?.Release();
                s_faceTempBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, tempSize, 4);
            }
            if (!s_faceTilesUploaded)
            {
                cb.SetBufferData(s_faceJobsBuf, s_faceJobs, 0, 0, jobs);
                s_faceTilesRecorded = true;
            }
            int k0 = s_kFaceTile, k1 = s_kFacePack;
            cb.SetComputeBufferParam(cs, k0, FaceIdsId, s_faceIdBuf);
            cb.SetComputeBufferParam(cs, k0, BatchesId, s_batchBuf);
            cb.SetComputeBufferParam(cs, k0, MembersId, s_memberBuf);
            cb.SetComputeBufferParam(cs, k0, ItemsId, s_itemBuf);
            cb.SetComputeBufferParam(cs, k0, FaceTilesId, s_faceJobsBuf);
            cb.SetComputeBufferParam(cs, k0, FaceTileCountsId, s_faceCountsBuf);
            cb.SetComputeBufferParam(cs, k0, FaceTempId, s_faceTempBuf);
            cb.SetComputeBufferParam(cs, k0, ArgsInId, s_argsBuf);
            cb.SetComputeBufferParam(cs, k0, FaceArgsId, s_faceArgsBuf);
            cb.SetComputeBufferParam(cs, k0, FaceListRwId, s_faceListBuf);
            cb.DispatchCompute(cs, k0, jobs, 1, 1);
            if (multi == 0) return true;
            cb.SetComputeBufferParam(cs, k1, FaceIdsId, s_faceIdBuf);
            cb.SetComputeBufferParam(cs, k1, BatchesId, s_batchBuf);
            cb.SetComputeBufferParam(cs, k1, ArgsInId, s_argsBuf);
            cb.SetComputeBufferParam(cs, k1, FaceArgsId, s_faceArgsBuf);
            cb.SetComputeBufferParam(cs, k1, FaceListRwId, s_faceListBuf);
            cb.SetComputeBufferParam(cs, k1, FaceTilesId, s_faceJobsBuf);
            cb.SetComputeBufferParam(cs, k1, FaceTileCountsId, s_faceCountsBuf);
            cb.SetComputeBufferParam(cs, k1, FaceTempId, s_faceTempBuf);
            cb.DispatchCompute(cs, k1, multi, 1, 1);
            return true;
        }

        internal static void FaceDraw(CommandBuffer cb, List<int> ids, int from, int count, bool flat)
        {
            if (flat) DrawPooled(cb, ids, from, count);
            if (s_faceProps == null) s_faceProps = new MaterialPropertyBlock();
            s_faceProps.Clear();
            s_faceProps.SetBuffer(ListId, s_faceListBuf);
            s_faceProps.SetBuffer(DrawArgsId, s_faceArgsBuf);
            for (int k = from; k < from + count && k < s_faceCount; k++)
            {
                if (flat && s_pooled.Length > k && s_pooled[k]) continue;
                int id = ids[k];
                Batch b = id < s_batchList.Count ? s_batchList[id] : null;
                if (b == null || b.G == null) continue;
                Material draw;
                int pass;
                if (flat)
                {
                    draw = b.Key.FaceOnly ? b.Key.Mat : ShadowCache.FlatCaster(b.Key.Mat);
                    pass = ShadowCache.CachedFlatPass;
                }
                else
                {
                    Material mine = b.G.Rp.material;
                    if (!s_faceMats.TryGetValue(mine, out draw) || draw == null)
                    {
                        draw = new Material(mine) { name = mine.name + " (both sides)", hideFlags = HideFlags.HideAndDontSave };
                        draw.SetFloat("_Cull", 0f);
                        draw.SetFloat("_WireNoFade", 1f); // LOD 0 whole, no crossfade
                        s_faceMats[mine] = draw;
                        if (s_castPass < 0) s_castPass = draw.FindPass("ShadowCaster");
                    }
                    pass = s_castPass;
                }
                s_faceProps.SetInt(CommandId, k);
                cb.DrawMeshInstancedIndirect(b.G.P.M, 0, draw, pass, s_faceArgsBuf, k * 20, s_faceProps);
            }
        }

        // ---- Batches and groups ----
        private static void Add(Inst i, BatchKey key, Spot spot) =>
            AddTo(BatchFor(key, spot, i.Face && i.FaceFlat, out i.MaterialRow), i);

        // flat: the cached maps take it as a plain model
        private static Batch BatchFor(BatchKey key, Spot spot, bool flat, out int row)
        {
            row = 0;
            MaterialEntry material = null;
            if (!key.FaceOnly || !flat)
            {
                material = MaterialEntryOf(key.Mat,key.VariedUV);
                row = material.Row;
                // Flat cached maps have their own exact cutoff/material
                // path. Other parts can also merge identical geometry
                // across different visible-material rows into one command.
                if (!flat)
                {
                    key.Mat = material.Family.Representative;
                    key.Merged = true;
                }
            }
            if (!s_batches.TryGetValue(key, out Batch b))
            {
                int id = s_freeIds.Count > 0 ? s_freeIds.Pop() : s_ids++;
                b = new Batch { Key = key, Id = id, S = spot.Geometry, Rug = !key.FaceOnly && BatchShader(key.Mat) == RugShader };
                b.S.BatchRefs++;
                if (id >= s_batchData.Length) System.Array.Resize(ref s_batchData, Mathf.NextPowerOfTwo(id + 1));
                while (s_batchList.Count <= id) s_batchList.Add(null);
                s_batchList[id] = b;
                s_batches[key] = b;
                JoinGroup(b,material);
            }
            return b;
        }

        private static void AddTo(Batch b, Inst i)
        {
            i.B = b;
            i.Index = b.Members.Count;
            b.Members.Add(i);
            NearCount(b, i.Box, 1);
            if (b.Key.FaceOnly && !i.OwnShape) s_staticFaces.Add(i, i.Box.center, i.Box.extents.magnitude);
            if (i.Face)
            {
                FaceMembershipRevision++;
                if (b.FaceItems++ == 0) { b.FaceBox = i.Box; b.FaceBoxDirty = false; }
                else if (!b.FaceBoxDirty) b.FaceBox.Encapsulate(i.Box);
                b.FaceFlat = i.FaceFlat; // by its material, the same for every member
            }
            Dirty(b, i.Index);
            if (b.Members.Count > b.Cap)
            {
                b.Cap = Mathf.NextPowerOfTwo(Mathf.Max(b.Members.Count, 16));
                s_layout = true;
            }
            if(i.Fades && b.G.FadeParts++==0)GroupFade(b.G,true);
            GrowBounds(b.G, i.Box);
        }

        private static void Dirty(Batch b, int index)
        {
            b.FirstDirty = Mathf.Min(b.FirstDirty, index);
            b.LastDirty = Mathf.Max(b.LastDirty, index);
            if (b.Dirty) return;
            b.Dirty = true;
            s_dirty.Add(b);
        }

        private static void ClearDirty(Batch b)
        {
            b.Dirty = false;
            b.FirstDirty = int.MaxValue;
            b.LastDirty = -1;
        }

        private static void JoinGroup(Batch b, MaterialEntry material)
        {
            BatchKey gk = b.Key;
            gk.Mesh = null; gk.Sub = b.S.P.Id;
            gk.Merged = false;
            if (material != null) gk.Mat = material.Family.Representative;
            if (!s_groups.TryGetValue(gk, out Group g))
            {
                if (gk.FaceOnly)
                {
                    // nothing on screen or in the sun's shadows: Valheim's renderers still draw these
                    g = new Group { Key = gk, P = b.S.P, Index = s_groupList.Count };
                    if (material != null) g.Rp = new RenderParams(material.Family.Draw) { layer = gk.Layer }; // rippled: drawn with it
                    s_groups[gk] = g;
                    s_groupList.Add(g);
                }
                else
                {
                    Material mine = material.Family.Draw;
                    g = new Group
                    {
                        Key = gk, P = b.S.P, Index = s_groupList.Count,
                        Screen = gk.Cast != ShadowCastingMode.ShadowsOnly, Casts = gk.Cast == ShadowCastingMode.On && mine.shader != RugShader, // Valheim's rug has no shadow pass
                    };
                    g.Rp = new RenderParams(mine)
                    {
                        layer = gk.Layer, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = gk.Receive, lightProbeUsage = gk.Probes,
                        reflectionProbeUsage = gk.Reflect, motionVectorMode = gk.Motion,
                    };
                    g.RpShadow = g.Rp;
                    g.RpShadow.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                    GroupFade(g,false);
                    s_groups[gk] = g;
                    s_groupList.Add(g);
                }
            }
            b.G = g;
            b.InGroup = g.Batches.Count;
            g.Batches.Add(b);
            s_layout = true;
        }

        private static void Remove(Inst i)
        {
            Batch b = i.B;
            if (b == null) return;
            int last = b.Members.Count - 1;
            Inst moved = b.Members[last];
            b.Members[i.Index] = moved;
            moved.Index = i.Index;
            b.Members.RemoveAt(last);
            NearCount(b, i.Box, -1);
            if (b.Key.FaceOnly && !i.OwnShape) s_staticFaces.Remove(i, i.Box.center, i.Box.extents.magnitude);
            i.B = null;
            if (i.Fades) { s_fadeParts--; if(--b.G.FadeParts==0)GroupFade(b.G,false); }
            if (i.Face)
            {
                FaceMembershipRevision++;
                b.FaceItems--;
                if (b.FaceItems == 0 || TouchesBounds(i.Box, b.FaceBox)) b.FaceBoxDirty = true;
            }
            ChangeGroupFlags(b.G,s_items[i.Slot].Flags,0); s_items[i.Slot].Batch = Free; SlotFreed(i.Slot);
            Touch(i.Slot);
            s_freeSlots.Push(i.Slot);
            Dirty(b, i.Index);
            Group g = b.G;
            if (g.HasBox && TouchesBounds(i.Box, g.Rp.worldBounds)) MarkBounds(g);
        }

        private static bool TouchesBounds(Bounds inner, Bounds outer)
        {
            Vector3 lo = inner.min, hi = inner.max, min = outer.min, max = outer.max;
            return lo.x <= min.x || lo.y <= min.y || lo.z <= min.z ||
                   hi.x >= max.x || hi.y >= max.y || hi.z >= max.z;
        }

        private static void RemoveEmptyBatch(Batch b)
        {
            s_batches.Remove(b.Key);
            b.S.BatchRefs--;
            MaybeReclaim(b.S);
            s_batchList[b.Id] = null;
            s_freeIds.Push(b.Id);
            Group g = b.G;
            Batch last = g.Batches[g.Batches.Count - 1];
            g.Batches[b.InGroup] = last;
            last.InGroup = b.InGroup;
            g.Batches.RemoveAt(g.Batches.Count - 1);
            if (g.Batches.Count != 0) return;

            s_groups.Remove(g.Key);
            Group tail = s_groupList[s_groupList.Count - 1];
            s_groupList[g.Index] = tail;
            tail.Index = g.Index;
            s_groupList.RemoveAt(s_groupList.Count - 1);
        }

        private static MaterialPropertyBlock s_noFadeProps;
        private static void GroupFade(Group g,bool fades)
        {
            if(!g.Screen && !g.Casts)return;
            if(s_noFadeProps==null)
            {
                s_noFadeProps=new MaterialPropertyBlock();
                s_noFadeProps.SetFloat("_WireNoFade",1f);
            }
            g.Rp.matProps=g.RpShadow.matProps=fades?null:s_noFadeProps;
        }
        private static void MarkBounds(Group g)
        {
            if (g.BoundsDirty || !g.Screen && !g.Casts) return; // only the cached maps: no draw of Unity's to cull
            g.BoundsDirty = true;
            s_boundsDirty.Add(g);
        }

        // A part joining: the box grows round it (a part leaving measures them all again, MarkBounds).
        private static void GrowBounds(Group g, Bounds box)
        {
            if (!g.Screen && !g.Casts) return;
            if (g.BoundsDirty || !g.HasBox) { MarkBounds(g); return; }
            Bounds all = g.Rp.worldBounds;
            all.Encapsulate(box);
            g.Rp.worldBounds = all;
            g.RpShadow.worldBounds = all;
        }

        // The box Unity culls each draw by, for the screen and for every sun cascade and light.
        private static void SetBounds(Group g)
        {
            g.BoundsDirty = false;
            // the ends as six numbers: a Bounds grown part by part works its centre and size out each time
            float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
            bool any = false;
            foreach (Batch b in g.Batches)
                foreach (Inst i in b.Members)
                {
                    Vector3 c = i.Box.center, e = i.Box.extents;
                    any = true;
                    if (c.x - e.x < x0) x0 = c.x - e.x;
                    if (c.y - e.y < y0) y0 = c.y - e.y;
                    if (c.z - e.z < z0) z0 = c.z - e.z;
                    if (c.x + e.x > x1) x1 = c.x + e.x;
                    if (c.y + e.y > y1) y1 = c.y + e.y;
                    if (c.z + e.z > z1) z1 = c.z + e.z;
                }
            g.HasBox = any;
            if (!any) return;
            Bounds all = default;
            all.SetMinMax(new Vector3(x0, y0, z0), new Vector3(x1, y1, z1));
            g.Rp.worldBounds = all;
            g.RpShadow.worldBounds = all;
        }

        // ---- LOD ----
        private static LodType TypeFor(LODGroup g, LOD[] lods)
        {
            Vector3 s = g.transform.lossyScale;
            float size = g.size * Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
            int id = unchecked(size.GetHashCode() * 31 + lods.Length);
            foreach (LOD l in lods) id = unchecked(id * 31 + l.screenRelativeTransitionHeight.GetHashCode());
            s_types.TryGetValue(id, out LodType first);
            for (LodType candidate = first; candidate != null; candidate = candidate.Next)
            {
                if (!candidate.Size.Equals(size) || candidate.Heights.Length != lods.Length) continue;
                bool same = true;
                for (int k = 0; k < lods.Length; k++)
                    if (!candidate.Heights[k].Equals(lods[k].screenRelativeTransitionHeight)) { same = false; break; }
                if (same) return candidate;
            }
            LodType t = new LodType { Size = size, Heights = new float[lods.Length], First = s_lodDist.Count, Next = first };
            for (int k = 0; k < lods.Length; k++) { t.Heights[k] = lods[k].screenRelativeTransitionHeight; s_lodDist.Add(0f); }
            SetDistances(t);
            s_types[id] = t;
            s_typeList.Add(t);
            s_lodSend = true;
            return t;
        }

        // Unity's LOD rule: LOD k while size / (distance * 2 tan(fov / 2) / LOD bias) >= its height.
        private static void SetDistances(LodType t)
        {
            float metric = 2f * Mathf.Tan(Mathf.Max(s_fov, 1f) * 0.5f * Mathf.Deg2Rad) / Mathf.Max(s_bias, 0.0001f);
            float prev = 0f;
            for (int k = 0; k < t.Heights.Length; k++)
            {
                float h = t.Heights[k];
                float d = h > 0f ? t.Size / (metric * h) : 1e30f;
                d = Mathf.Max(d, prev); // kept in order, the cull pass counts the ones passed
                s_lodDist[t.First + k] = prev = d;
            }
        }

        // ---- Valheim's other renders of the pieces ----
        // The rain and snow mask (DepthCamera, once a second, 100 m around the player from above, a
        // replacement shader). Building and rock batches are drawn into it after Valheim's render, from
        // their shadow lists (every casting piece in LOD range). The rest need their originals: switched
        // on for that render only, in its square.
        internal static Shader RainMaskShader;
        private static readonly Stack<List<Renderer>> s_maskLoanPool=new Stack<List<Renderer>>();
        private static readonly List<Group> s_maskGroups = new List<Group>();
        private static readonly Dictionary<Material, Material> s_maskMats = new Dictionary<Material, Material>();
        private static MaterialPropertyBlock s_maskProps;
        private static CommandBuffer s_maskCb;

        private static bool MaskFromBatches(Group g)
        {
            if (RainMaskShader == null || !RainMaskShader.isSupported || s_argsBuf == null || s_listBuf == null) return false;
            if (g.Key.Dynamic || !g.Casts) return false;
            Shader s = g.Rp.material != null ? g.Rp.material.shader : null;
            return s != null && (s == PieceShader || s == RockShader);
        }

        private static void DrawMask(DepthCamera depth)
        {
            if (s_maskGroups.Count == 0 || depth.m_texture == null) return;
            Camera mask = depth.GetComponent<Camera>();
            if (s_maskCb == null) s_maskCb = new CommandBuffer { name = "Wire: batches in the rain mask" };
            if (s_maskProps == null) s_maskProps = new MaterialPropertyBlock();
            s_maskProps.SetBuffer(ListId, s_listBuf);
            s_maskProps.SetBuffer(DrawArgsId, s_argsBuf);
            s_maskCb.Clear();
            s_maskCb.SetRenderTarget(depth.m_texture);
            s_maskCb.SetViewProjectionMatrices(mask.worldToCameraMatrix, mask.projectionMatrix);
            foreach (Group g in s_maskGroups)
            {
                Material mine = g.Rp.material;
                if (!s_maskMats.TryGetValue(mine, out Material draw) || draw == null)
                    s_maskMats[mine] = draw = new Material(RainMaskShader) { hideFlags = HideFlags.HideAndDontSave };
                draw.CopyPropertiesFromMaterial(mine); // texture arrays can have grown since last time
                draw.SetFloat("_WireNoClip", mine.shader == RockShader ? 1f : 0f);
                for (int k = 0; k < g.Batches.Count; k++)
                {
                    int command = g.FirstShadow + k;
                    s_maskProps.SetInt(CommandId, command);
                    s_maskCb.DrawMeshInstancedIndirect(g.P.M, 0, draw, 0, s_argsBuf, command * 20, s_maskProps);
                }
            }
            RenderTexture before = RenderTexture.active;
            Graphics.ExecuteCommandBuffer(s_maskCb);
            RenderTexture.active = before;
        }

        [HarmonyPatch(typeof(DepthCamera), "RenderDepth")]
        private static class SkyMask
        {
            private static void Prefix(DepthCamera __instance, out List<Renderer> __state)
            {
                __state=null;
                if (!s_active || s_paused || s_byRenderer.Count == 0) return;
                Camera mask = __instance.GetComponent<Camera>();
                Camera main = Utils.GetMainCamera();
                if (mask == null || main == null) return;
                __state=s_maskLoanPool.Count==0?new List<Renderer>(256):s_maskLoanPool.Pop();
                Vector3 c = Player.m_localPlayer ? Player.m_localPlayer.transform.position : main.transform.position;
                float half = mask.orthographic ? mask.orthographicSize * Mathf.Max(1f, mask.aspect) + 1f : 1e6f;
                s_maskGroups.Clear();
                foreach (Group g in s_groupList)
                {
                    Bounds box = g.Rp.worldBounds;
                    if (box.max.x < c.x - half || box.min.x > c.x + half || box.max.z < c.z - half || box.min.z > c.z + half) continue;
                    // What Valheim's mask leaves out: other layers, anything but opaque shaders, shadow-only parts
                    if (g.Key.Mat != null && !g.Key.Dynamic && ((mask.cullingMask & (1 << g.Key.Layer)) == 0 ||
                        !g.Screen || g.Key.Mat.GetTag("RenderType", true, "") != "Opaque")) continue;
                    if (g.Key.Mat != null && MaskFromBatches(g))
                    {
                        if (g.ShadowParts > 0) s_maskGroups.Add(g);
                        continue;
                    }
                    foreach (Batch b in g.Batches)
                        foreach (Inst i in b.Members)
                        {
                            Bounds ib = i.Box;
                            if (ib.max.x < c.x - half || ib.min.x > c.x + half || ib.max.z < c.z - half || ib.min.z > c.z + half) continue;
                            Renderer r=i.R;
                            if(r==null || !r.forceRenderingOff || !Owns(r) || FarLandsLink.Hides(r))continue;
                            __state.Add(r);
                            r.forceRenderingOff=false;
                        }
                }
            }

            private static void Postfix(DepthCamera __instance, List<Renderer> __state)
            {
                if (__state != null) DrawMask(__instance);
            }

            private static System.Exception Finalizer(List<Renderer> __state,System.Exception __exception)
            {
                if(__state==null)return __exception;
                foreach(Renderer r in __state)
                    if(r!=null)r.forceRenderingOff=true;
                __state.Clear();s_maskLoanPool.Push(__state);
                return __exception;
            }
        }
        // The reflection probe (every 3 s, around the player, one face a frame: Valheim's ReflectionUpdate
        // waits for it to finish): each face's camera draws the batches too, their shadow lists, which
        // hold every casting piece in LOD range whatever the main camera sees.
        private static void ProbeDraw(Camera c)
        {
            if (!s_active || s_paused || c.cameraType != CameraType.Reflection || s_argsBuf == null) return;
            int mask = c.cullingMask;
            if (mask == 0) return;
            for (int i = 0; i < s_groupList.Count; i++)
            {
                Group g = s_groupList[i];
                if (g.Key.Dynamic || !g.HasBox || !g.Screen || !g.Casts || g.ShadowParts==0 ||
                    (mask & (1 << g.Rp.layer)) == 0) continue;
                RenderParams rp = g.Rp;
                rp.camera = c;
                Graphics.RenderMeshIndirect(rp, g.P.M, s_argsBuf, g.Batches.Count, g.FirstShadow);
            }
        }

        // MaterialMan blocks the batches can stand in for: UVOffset (the UV variant), and values that change
        // nothing on a batched material. No program of Custom/Piece reads _SnowLevel (only the snow layer's
        // shader does, and that one isn't batched), and _TakingAshlandsDamage only counts above 0.5; Valheim
        // sets it back to 0 after a burn but leaves the block. Highlight and unknown blocks keep Valheim's renderer.
        [HarmonyPatch]
        private static class Block
        {
            private static readonly System.Type Container = AccessTools.Inner(typeof(MaterialMan), "PropertyContainer");
            private static readonly AccessTools.FieldRef<object, List<Renderer>> Assigned =
                AccessTools.FieldRefAccess<List<Renderer>>(Container, "m_assignedRenderers");

            private static readonly System.Reflection.FieldInfo Properties = AccessTools.Field(Container, "m_shaderProperties");
            // What a renderer's block asks for. No entry: it never had one, same as Nothing.
            private sealed class State { internal Kind Kind; internal Vector4 Uv; }
            private enum Kind { Nothing, Uv, Other }
            private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Renderer, State> States =
                new System.Runtime.CompilerServices.ConditionalWeakTable<Renderer, State>();
            private static readonly int SnowId = Shader.PropertyToID("_SnowLevel"), AshId = Shader.PropertyToID("_TakingAshlandsDamage");
            private static MaterialPropertyBlock s_peek;
            internal static bool OnlyUV(Renderer r) => States.TryGetValue(r, out State s) && s.Kind == Kind.Uv;
            // A block that changes nothing on a batched material
            internal static bool ChangesNothing(Renderer r) => States.TryGetValue(r, out State s) && s.Kind == Kind.Nothing;
            private static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(Container, "UpdateBlock");

            private static void Postfix(object __instance)
            {
                List<Renderer> list = Assigned(__instance);
                if (list == null) return;
                Renderer first = null;
                foreach (Renderer r in list)
                    if (r != null) { first = r; break; }
                if (first == null) return;

                // every renderer in the list was just given the same block
                if (s_peek == null) s_peek = new MaterialPropertyBlock();
                first.GetPropertyBlock(s_peek);
                var properties = Properties.GetValue(__instance) as System.Collections.IDictionary;
                Kind kind = Kind.Other;
                Vector4 uv = default;
                if (properties != null)
                {
                    int matter = properties.Count;
                    if (properties.Contains(SnowId)) matter--;
                    if (properties.Contains(AshId) && s_peek.GetFloat(AshId) <= .5f) matter--;
                    if (matter == 0) kind = Kind.Nothing;
                    else if (matter == 1 && properties.Contains(UvId)) { kind = Kind.Uv; uv = s_peek.GetVector(UvId); }
                }

                // Snow building up updates the block again and again: the piece is only looked at again
                // when what it asks for changed. A part only taken for cached maps can't have a block.
                bool changed = false;
                foreach (Renderer r in list)
                {
                    if (r == null) continue;
                    if (!States.TryGetValue(r, out State s)) States.Add(r, s = new State());
                    // (the hammer's highlight sets its block every frame: nothing new for the batches after the first)
                    if (s.Kind != kind || s.Uv != uv || s_faceBy.ContainsKey(r))
                        changed = true;
                    s.Kind = kind; s.Uv = uv;
                }
                if (s_active && changed) Changed(first); // one piece per container
            }
        }

        [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.UpdateSnowVisual))]
        private static class Snow
        {
            private static int Bit(MeshRenderer r,int bit) => r!=null && r.gameObject.activeSelf?bit:0; private static int Look(WearNTear w) => Bit(w.m_snow,1)|Bit(w.m_snowWorn,2)|Bit(w.m_snowBroken,4);
            private static void Prefix(WearNTear __instance,out int __state) =>
                __state=s_active && __instance.m_snow!=null?Look(__instance):-1;
            private static void Postfix(WearNTear __instance,int __state)
            {
                if(__state<0)return;
                if(__state!=Look(__instance))Changed(__instance);
                
            }
        }
    }
}
