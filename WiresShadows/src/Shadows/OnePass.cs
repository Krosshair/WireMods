using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // A cached face: the light's casters drawn straight into it (no camera), keeping the nearest
    // surface's distance (min blending), by WireShadowFrontBack. Combine pass 1 copies it into the
    // depth map. Pieces and rocks whose shader moves their surface go in by their own shadow pass
    // (DrawRippled).
    internal sealed partial class ShadowCache
    {

        private static bool OnePass => CasterShader != null && CasterShader.isSupported &&
                                       CombineShader != null && CombineShader.passCount >= 3;
        private readonly RenderTexture[] _tierFlatRG = new RenderTexture[TierCount];
        private readonly RenderTexture[] _tierRipple = new RenderTexture[TierCount]; // depth, for DrawRippled

        private static readonly int FaceDistancesId = Shader.PropertyToID("_WireFaceDistances"),
            FaceSourceSliceId = Shader.PropertyToID("_WireFaceSourceSlice");
        private static int CacheScratchSlice(int tier) => tier == FullTier ? ScratchCubes * 6 : 0;
        private static int FaceSlices(int tier) => CacheScratchSlice(tier) + 1; // the moving batch's slots, then the cached face
        private RenderTargetIdentifier CacheScratch(int tier) =>
            new RenderTargetIdentifier(_tierFlatRG[tier], 0, CubemapFace.Unknown, CacheScratchSlice(tier));

        private static int s_cachedSurfacePass=0,s_cachedBackPass=1;
        internal static int CachedFlatPass { get; private set; }=2;
        internal static int CachedPoolPass { get; private set; }=-1;
        private int _cacheDepthSurface=-2,_cacheDepthBack=-1,_cacheDepthFlat=-1;
        private static readonly int CacheDepthParamsId=Shader.PropertyToID("_WireCacheDepthParams");
        private static void ResetCacheDepthPasses()
        {
            s_cachedSurfacePass=0;s_cachedBackPass=1;CachedFlatPass=2;
        }

        private void BeginCacheDepth(CommandBuffer cb,int tier,Matrix4x4 projection,float range)
        {
            ResetCacheDepthPasses();
            if(
                SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D11 ||
                !SystemInfo.usesReversedZBuffer || SystemInfo.graphicsShaderLevel<50 ||
                !(range<30000f) || _tierRipple[tier]==null || !_tierRipple[tier].IsCreated())return;
            if(_cacheDepthSurface==-2)
            {
                if(_casterMaterial==null)_casterMaterial=new Material(CasterShader){hideFlags=HideFlags.HideAndDontSave};
                _cacheDepthSurface=_casterMaterial.FindPass("WIRE_CACHE_DEPTH_SURFACE");
                _cacheDepthBack=_casterMaterial.FindPass("WIRE_CACHE_DEPTH_BACK");
                _cacheDepthFlat=_casterMaterial.FindPass("WIRE_CACHE_DEPTH_FLAT");
                CachedPoolPass=_casterMaterial.FindPass("WIRE_CACHE_DEPTH_POOL");
            }
            if(_cacheDepthSurface<0 || _cacheDepthBack<0 || _cacheDepthFlat<0)return;
            float focal=Mathf.Abs(projection.m00);
            if(!(focal>0f) || !Mathf.Abs(projection.m11).Equals(focal) ||
                !(projection.m23>0f) || projection.m22<0f ||
                projection.m32!=-1f || projection.m33!=0f)return;
            // Flat color and the existing per-tier ripple depth scratch are
            // different resources. The latter is cleared again by DrawRippled.
            // No new persistent depth allocation and no change to publication.
            cb.SetRenderTarget(CacheScratch(tier),new RenderTargetIdentifier(_tierRipple[tier]));
            cb.ClearRenderTarget(true,false,Color.clear);
            cb.SetGlobalVector(CacheDepthParamsId,new Vector4(projection.m23,projection.m22,
                1f/_tierRipple[tier].width,1f/focal));
            s_cachedSurfacePass=_cacheDepthSurface;s_cachedBackPass=_cacheDepthBack;CachedFlatPass=_cacheDepthFlat;
        }

        private bool? _sharedFacePass;
        private bool SharedFacePass()
        {
            if (!_sharedFacePass.HasValue)
            {
                if (_combine == null) _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };
                _sharedFacePass = _combine.FindPass("WIRE_FACE_DEPTH") == 1;
            }
            return _sharedFacePass.Value;
        }
        private bool MakeOnePassFaces()
        {
            ReleaseOnePassFaces();
            if (!OnePass) return false;
            for (int k = 0; k < TierCount; k++)
            {
                int r = TierRes(k);
                _tierFlatRG[k] = new RenderTexture(r, r, 0, RenderTextureFormat.RFloat)
                { dimension = TextureDimension.Tex2DArray, volumeDepth = FaceSlices(k), useMipMap = false, filterMode = FilterMode.Point, name = "WireFaceDistances" + k };
                if (!_tierFlatRG[k].Create()) { ReleaseOnePassFaces(); return false; }
                _tierRipple[k] = new RenderTexture(r, r, 32, RenderTextureFormat.Depth)
                { filterMode = FilterMode.Point, name = "WireTierFaceRipple" + k };
                if (!_tierRipple[k].Create()) { ReleaseOnePassFaces(); return false; }
            }
            return true;
        }

        // The materials and meshes made for drawing (cut-out copies, both-sided ripple copies, flattened
        // walls) are made once each and destroyed with the cache, or a new world would make them again.
        private static void DestroyDrawCopies()
        {
            foreach (var kv in RippleCache)
                if (kv.Value.Draw != null && kv.Value.Draw != kv.Key) Object.Destroy(kv.Value.Draw);
            RippleCache.Clear();
            foreach (var kv in FlatMeshes)
                if (kv.Value != null) Object.Destroy(kv.Value);
            FlatMeshes.Clear();
            WallOfRenderer.Clear();
            RippledMasks.Clear();
            s_movingPartIndices.Clear();
            s_movingFaces.Clear();
            s_movingRippleDescriptors.Clear();
            s_movingClears.Clear();
            System.Array.Clear(s_directJobs, 0, s_directJobs.Length);
            ResetRippleRanges();
            foreach (var kv in AddCasters)
                if (kv.Value.Draw != null && kv.Value.Draw != kv.Key) Object.Destroy(kv.Value.Draw);
            AddCasters.Clear();
            s_additions.Clear();
            foreach (var kv in SharedClipMaterials)
                if (kv.Value != null) Object.Destroy(kv.Value);
            ClipMaterials.Clear(); SharedClipMaterials.Clear();
            foreach (var kv in Sheets)
                if (kv.Value != null) Object.Destroy(kv.Value);
            Sheets.Clear();
            ItemCutsOf.Clear();
        }

        private void ReleaseOnePassFaces()
        {
            _movScratch = null;
            for (int k = 0; k < TierCount; k++)
            {

                if (_tierFlatRG[k] != null) { _tierFlatRG[k].Release(); Destroy(_tierFlatRG[k]); _tierFlatRG[k] = null; }
                if (_tierRipple[k] != null) { _tierRipple[k].Release(); Destroy(_tierRipple[k]); _tierRipple[k] = null; }
            }
        }

        // Valheim draws building pieces and many rocks with their surface moved by several
        // centimetres (the ripple of Custom/Piece and Custom/StaticRock). A shadow drawn from the
        // plain mesh would sit beside the surface you see and shade it in ovals and slanted patches, so
        // these cast through their own material's shadow pass, which moves them the same way.
        private struct Rippled { internal Renderer Renderer; internal Material Material; internal int Sub, Pass; }
        private static readonly List<Rippled> s_rippled = new List<Rippled>();
        // per material: what to draw it with, or null where its surface stays put
        private static readonly Dictionary<Material, (Material Draw, int Pass)> RippleCache = new Dictionary<Material, (Material, int)>();
        private static readonly int RippleDistanceId = Shader.PropertyToID("_RippleDistance"), CullId = Shader.PropertyToID("_Cull"),
            RippleDepthId = Shader.PropertyToID("_WireRippleDepth"), RippleParamsId = Shader.PropertyToID("_WireRippleParams"),
            ShadowBiasId = Shader.PropertyToID("unity_LightShadowBias");

        // The material to draw a part with and its shadow pass, if its surface moves; else null.
        private static Material RippleWay(Material orig, out int pass)
        {
            if (!RippleCache.TryGetValue(orig, out var way) || (way.Draw == null && way.Pass >= 0))
            {
                way = (null, -1);
                string shader = orig.shader.name;
                if ((shader == "Custom/Piece" || shader == "Custom/StaticRock") && orig.HasProperty(RippleDistanceId) &&
                    orig.GetFloat(RippleDistanceId) > 0f || Tessellated(orig))
                {
                    int found = orig.FindPass("ShadowCaster");
                    if (found >= 0)
                    {
                        // from both sides, as every caster here is
                        Material draw = orig;
                        if (orig.HasProperty(CullId)) { draw = new Material(orig) { hideFlags = HideFlags.HideAndDontSave }; draw.SetFloat(CullId, 0f); }
                        if (Tessellated(orig)) s_rippleReach = Mathf.Max(s_rippleReach, orig.GetFloat(DisplacementId));
                        if (orig.HasProperty(RippleDistanceId)) s_rippleReach = Mathf.Max(s_rippleReach, orig.GetFloat(RippleDistanceId));
                        way = (draw, found);
                    }
                }
                RippleCache[orig] = way;
            }
            pass = way.Pass;
            return way.Draw;
        }

        // ---- Batched pieces (Instancing) ----
        // A cached face takes batched piece parts from their batches, one draw per batch (Instancing.FaceCull),
        // all those the face's lists hold an entry of, sorted into the lists as any other. Parts whose surface
        // moves go in by their own shadow pass (DrawRippled), the rest as DrawDirect's models (DrawFlatBatches).
        private static readonly List<int> s_faceFlat = new List<int>(), s_faceRippled = new List<int>();
        private static readonly List<int> s_faceBatches = new List<int>(); // both, flat first: FaceCull's order
        private static int s_flatCount;
        private static bool s_faceCulled;
        private static int[] s_faceSeen = new int[64];
        private static int s_faceStamp = 1;

        private static void ClearFaceBatches()
        {
            s_faceFlat.Clear(); s_faceRippled.Clear(); s_faceBatches.Clear();
            s_flatCount = 0; s_faceCulled = false;
            if (++s_faceStamp == int.MaxValue) { System.Array.Clear(s_faceSeen, 0, s_faceSeen.Length); s_faceStamp = 1; }
        }

        private static void TakeBatch(int id, bool flat)
        {
            if (id >= s_faceSeen.Length) System.Array.Resize(ref s_faceSeen, Mathf.NextPowerOfTwo(id + 1));
            if (s_faceSeen[id] == s_faceStamp) return;
            s_faceSeen[id] = s_faceStamp;
            (flat ? s_faceFlat : s_faceRippled).Add(id);
        }

        // Whether a cached face draws this part from its batch; flat: as a model (pass 1), else by its shadow pass.
        internal static bool FromBatches(Renderer r, Material m, out bool flat)
        {
            flat = false;
            if (StaticLayerMask == 0) StaticLayerMask = StaticMask();
            if (m == null || Tessellated(m) || (StaticLayerMask & (1 << r.gameObject.layer)) == 0 ||
                IsRug(r.transform.root.name) || Sheet(r) || FarLod(r) || FlatWall(r) != null) return false;
            flat = RippleWay(m, out _) == null;
            return true;
        }

        // The same for an object being taken into the batches, asked once per model. What its type
        // decides (its name, which models are only for far away) is kept with the type's list.
        internal static bool FromBatches(MeshRenderer r, Mesh mesh, List<Material> mats, Parts.Recipe type, int at)
        {
            if (type.Far == null)
            {
                string name = r.transform.root.name;
                type.Rug = IsRug(name);
                type.Wall = name.StartsWith("stone_wall_", System.StringComparison.Ordinal);
                type.Far = new bool?[type.In.Length];
            }
            if (type.Far[at].HasValue) TellFar(r, type, at);
            else type.Far[at] = FarLod(r);
            if (StaticLayerMask == 0) StaticLayerMask = StaticMask();
            return (StaticLayerMask & (1 << r.gameObject.layer)) != 0 && !type.Rug && !type.Far[at].Value &&
                !Sheet(mesh, mats) && (!type.Wall || FlatWall(r) == null);
        }

        // the lights ask about it later (FarLod)
        internal static void TellFar(MeshRenderer r, Parts.Recipe type, int at)
        {
            if (type.Far == null || !type.Far[at].HasValue) return;
            if (FarLods.Count >= 1 << 16) FarLods.Clear();
            FarLods[r.GetInstanceID()] = type.Far[at].Value;
        }

        // ... and once per material of it
        internal static bool FromBatches(Material m, out bool flat)
        {
            flat = false;
            if (m == null || Tessellated(m)) return false;
            flat = RippleWay(m, out _) == null;
            return true;
        }

        // The material DrawDirect draws a part of this material with (pass 1; the batches' pass 3).
        internal static float RippleReach => s_rippleReach;
        internal static Material FlatCaster(Material orig) => ClipMaterial(orig, flatBatch: true);

        // A stone wall's flattened shape for the batches the cached maps draw from (FlatWall), where
        // it would otherwise be drawn one by one with it. Null: not such a wall.
        internal static Mesh WallShape(Renderer r)
        {
            if (StaticLayerMask == 0) StaticLayerMask = StaticMask();
            return (StaticLayerMask & (1 << r.gameObject.layer)) != 0 && !FarLod(r) ? FlatWall(r) : null;
        }

        // A material the cached maps can take that shape with, and whether as a plain model
        internal static bool WallMaterial(Material m, out bool flat)
        {
            flat = false;
            if (m == null || Tessellated(m)) return false;
            flat = RippleWay(m, out _) == null;
            return true;
        }

        // The redrawn patch as four planes through the light, for the card to drop each batched copy
        // that's outside it (WirePieceCull). Null: the whole face.
        private static readonly Vector4[] s_patchSides = new Vector4[4];
        private static Vector4[] PatchSides()
        {
            if (!s_only.HasValue) return null;
            PatchSides(s_only.Value, s_onlySize, s_onlyVp, s_patchSides);
            return s_patchSides;
        }
        private static void PatchSides(Rect r, int size, Matrix4x4 vp, Vector4[] into)
        {
            float x0 = r.xMin / size * 2f - 1f, x1 = r.xMax / size * 2f - 1f;
            float y0 = r.yMin / size * 2f - 1f, y1 = r.yMax / size * 2f - 1f;
            Vector4 x = vp.GetRow(0), y = vp.GetRow(1), w = vp.GetRow(3);
            into[0] = x - w * x0;
            into[1] = w * x1 - x;
            into[2] = y - w * y0;
            into[3] = w * y1 - y;
        }

        // One cull for both kinds, then the flat ones into the face, as DrawDirect's.
        private static void DrawFlatBatches(CommandBuffer cb, Tracked t, float range)
        {
            if (s_faceFlat.Count == 0 && s_faceRippled.Count == 0) return;
            s_faceBatches.AddRange(s_faceFlat);
            s_faceBatches.AddRange(s_faceRippled);
            s_flatCount = s_faceFlat.Count;
            s_faceCulled = Instancing.FaceCull(cb, s_faceBatches, t.Center, range, t.Face, OwnKey(t), PatchSides(), s_rippleReach);
            if (s_faceCulled && s_flatCount > 0) Instancing.FaceDraw(cb, s_faceBatches, 0, s_flatCount, true);
        }

        // The light's own piece or object, which FaceCull leaves out as End takes it out of the lists.
        private static uint OwnKey(Tracked t)
        {
            Component own = OwnPart(t);
            if (own == null) return 0u;
            Piece p = own as Piece ?? own.GetComponent<Piece>();
            if (p != null) return Instancing.PieceKey(p);
            // a world torch's own object, as still objects are keyed (Instancing.StillKey)
            return Instancing.StillKey(own as ZNetView ?? own.GetComponentInParent<ZNetView>());
        }

        // A cached face's rippled parts.
        private int _fusedCachePass=-2;
        private int DrawRippled(CommandBuffer cb, Tracked t, int tier, float range, Rect? region)
        {
            bool batches = s_faceCulled && s_faceBatches.Count > s_flatCount;
            if (s_rippled.Count == 0 && !batches) return 1;
            if(_fusedCachePass==-2)
            {
                if(_combine==null)_combine=new Material(CombineShader){hideFlags=HideFlags.HideAndDontSave};
                _fusedCachePass=SystemInfo.graphicsDeviceType==GraphicsDeviceType.Direct3D11?_combine.FindPass("WIRE_CACHE_FUSED_DEPTH"):-1;
            }
            bool fused=_fusedCachePass>=0;
            DrawRippledInto(cb, s_rippled, 0, s_rippled.Count, _tierRipple[tier],
                CacheScratch(tier), t.Face, t.Center, NearCut, range, region, batches,fused);
            return fused?_fusedCachePass:1;
        }

        // Rippled parts, drawn into a depth buffer with the slope bias done by the card (as the rest do
        // it in their shaders), then put into the face as distances where nearer (combine pass 2).
        private void DrawRippledInto(CommandBuffer cb, List<Rippled> parts, int start, int count, RenderTexture depth,
            RenderTargetIdentifier target, int face, Vector3 light, float nearCut, float range, Rect? only = null, bool fromBatches = false,bool deferCombine=false,List<int> indices=null)
        {
            if (_combine == null)
                _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };
            // The near cut is a distance, which a projection can't clip: it clips what is surely inside it
            // (a face's corners reach root 3 times its depth), combine pass 2 drops the rest.
            float near = Mathf.Max(.05f, nearCut / 1.7320508f);
            // SetViewProjectionMatrices converts to the card's depth itself, flipping y as it does for a
            // render texture: handed this, each pixel looks the same way as the rest of the face's do. The
            // converted matrix is what the depth buffer holds, for combine pass 2 to undo.
            Matrix4x4 proj = Matrix4x4.Scale(new Vector3(-1f, 1f, 1f)) * Matrix4x4.Perspective(90f, 1f, near, range);
            Matrix4x4 held = GL.GetGPUProjectionMatrix(proj, true);
            cb.SetRenderTarget(depth);
            cb.ClearRenderTarget(true, false, Color.clear);
            cb.SetViewProjectionMatrices(FaceViewBasis[face] * Matrix4x4.Translate(-light), proj);
            cb.SetGlobalVector(ShadowBiasId, Vector4.zero);
            cb.EnableShaderKeyword("SHADOWS_DEPTH");
            // the filter's reach is 1.5 texels (WireFiltered); the card counts only the larger of the two
            // steps the shaders add up, so twice that
            cb.SetGlobalDepthBias(0f, 3f);
            if (only.HasValue) cb.EnableScissorRect(only.Value);
            for (int i = start; i < start + count; i++)
            {
                Rippled part = parts[indices != null ? indices[i] : i];
                Renderer r = part.Renderer;
                Mesh flat = FlatWall(r) ?? Lowered(r, part.Material);
                if (flat != null && part.Sub < flat.subMeshCount)
                {
                    // the renderer's own settings too (the ground's hide distance, Heightmap.ApplySettings)
                    r.GetPropertyBlock(s_ownProps);
                    cb.DrawMesh(flat, r.localToWorldMatrix, part.Material, part.Sub, part.Pass, s_ownProps);
                }
                else cb.DrawRenderer(r, part.Material, part.Sub, part.Pass);
            }
            if (fromBatches) Instancing.FaceDraw(cb, s_faceBatches, s_flatCount, s_faceBatches.Count - s_flatCount, false);
            if (only.HasValue) cb.DisableScissorRect();
            cb.SetGlobalDepthBias(0f, 0f);
            cb.DisableShaderKeyword("SHADOWS_DEPTH");
            if(!deferCombine)
            {
                cb.SetRenderTarget(target);
                if (only.HasValue) cb.EnableScissorRect(only.Value);
            }
            if(!deferCombine)cb.SetGlobalTexture(RippleDepthId, depth, RenderTextureSubElement.Depth); // the depth, not the colour it has none of
            cb.SetGlobalVector(RippleParamsId, new Vector4(held.m23, held.m22, depth.width, 0f));
            cb.SetGlobalFloat(NearCutId, nearCut);
            if(!deferCombine)
            {
                cb.DrawProcedural(Matrix4x4.identity, _combine, 2, MeshTopology.Triangles, 3);
                if (only.HasValue) cb.DisableScissorRect();
            }
        }

        // ---- Stone walls cast flat ----
        // A stone wall's bumps would throw large hard shadows across the wall itself. Into the shadow maps
        // its two faces go flattened, WallDepth from its middle (they sit about 52 cm out, ripple included),
        // still rippled by the wall's material. The rim keeps its shape, as far in as the depth taken off a
        // side: flattened too, a wall's ends and top would light up where they belong in the dark.
        // The 1x1, 2x1 and 4x2 walls: the same material and ripple (0.1), and the same face depth from the
        // middle in their meshes (median 0.54 against 0.53, 10% at 0.49 against 0.50).
        private const float WallDepth = 0.4f;
        private static readonly Dictionary<int, Mesh> WallOfRenderer = new Dictionary<int, Mesh>(); // null: drawn as it is
        private static readonly Dictionary<Mesh, Mesh> FlatMeshes = new Dictionary<Mesh, Mesh>();

        private static Mesh FlatWall(Renderer r)
        {
            int id = r.GetInstanceID();
            if (WallOfRenderer.TryGetValue(id, out Mesh known) && (ReferenceEquals(known, null) || known != null)) return known;
            if (WallOfRenderer.Count > 16384) WallOfRenderer.Clear();
            Mesh flat = null;
            Piece piece = r.GetComponentInParent<Piece>();
            string name = piece != null ? piece.name : r.transform.root.name;
            if ((name.StartsWith("stone_wall_1x1", System.StringComparison.Ordinal) || name.StartsWith("stone_wall_2x1", System.StringComparison.Ordinal) ||
                name.StartsWith("stone_wall_4x2", System.StringComparison.Ordinal)) &&
                !r.isPartOfStaticBatch && r.TryGetComponent(out MeshFilter filter))
                flat = Flattened(filter.sharedMesh);
            WallOfRenderer[id] = flat;
            return flat;
        }

        // The wall's mesh with its faces flattened, made once per mesh; null if it can't be or needn't be.
        private static Mesh Flattened(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable) return null;
            if (FlatMeshes.TryGetValue(mesh, out Mesh flat) && flat != null) return flat;
            Bounds b = mesh.bounds; // x along the wall, y up, z through it
            float rim = b.extents.z - WallDepth;
            if (rim <= 0f) return null;
            Vector3[] v = mesh.vertices;
            for (int i = 0; i < v.Length; i++)
                if (v[i].x >= b.min.x + rim && v[i].x <= b.max.x - rim && v[i].y >= b.min.y + rim && v[i].y <= b.max.y - rim)
                    v[i].z = Mathf.Clamp(v[i].z, -WallDepth, WallDepth);
            flat = Object.Instantiate(mesh);
            flat.hideFlags = HideFlags.HideAndDontSave;
            flat.vertices = v;
            flat.RecalculateBounds();
            FlatMeshes[mesh] = flat;
            return flat;
        }

        // ---- Tessellated surfaces cast from below their bumps ----
        // Valheim's ground (Custom/Heightmap) is cut finer on the card and its new points pushed along the
        // normals, by up to its material's Displacement (0.05 near you, 0.2 on the distant ground). A map of
        // the plain mesh misses those bumps, so the dips you see would lie behind it and go dark in blocks. Such
        // a surface casts through its own shadow pass (RippleWay), which cuts and pushes it the same way,
        // from a copy lowered along its normals by that Displacement, as the stone walls cast from inside
        // their bumps: all of what you see stays in front of its own shadow. Shaders with Tessellation and
        // Displacement only (water has no Displacement; its waves move anyway).
        private static readonly int TessId = Shader.PropertyToID("_Tess"), DisplacementId = Shader.PropertyToID("_Displacement");
        private static readonly Dictionary<Mesh, Mesh> LoweredMeshes = new Dictionary<Mesh, Mesh>();
        private static readonly Dictionary<Vector3, Vector3> s_weld = new Dictionary<Vector3, Vector3>();
        private static readonly MaterialPropertyBlock s_ownProps = new MaterialPropertyBlock();

        private static bool Tessellated(Material m) =>
            m.HasProperty(TessId) && m.HasProperty(DisplacementId) && m.GetFloat(DisplacementId) > 0f;

        // The lowered copy to draw this part with, or null to draw it as it is.
        private static Mesh Lowered(Renderer r, Material m)
        {
            if (m == null || !Tessellated(m) || r.isPartOfStaticBatch) return null;
            float depth = m.GetFloat(DisplacementId);
            MeshFilter filter = RendererFilter(r);
            if (filter == null) return null;
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || !mesh.isReadable) return null;
            if (LoweredMeshes.TryGetValue(mesh, out Mesh low) && low != null) return low;
            Vector3[] v = mesh.vertices, n = mesh.normals;
            if (n.Length != v.Length) return null;
            // one direction per point, so a seam where normals split doesn't open a gap
            s_weld.Clear();
            for (int i = 0; i < v.Length; i++)
                s_weld[v[i]] = s_weld.TryGetValue(v[i], out Vector3 sum) ? sum + n[i] : n[i];
            for (int i = 0; i < v.Length; i++)
                v[i] -= s_weld[v[i]].normalized * depth;
            s_weld.Clear();
            low = Object.Instantiate(mesh);
            low.hideFlags = HideFlags.HideAndDontSave;
            low.vertices = v;
            low.RecalculateBounds();
            LoweredMeshes[mesh] = low;
            return low;
        }

        // A piece of ground rebuilt (dug, levelled) or unloaded: its copy goes, made again when next drawn.
        internal static void GroundChanged(Mesh mesh)
        {
            if (mesh == null || !LoweredMeshes.TryGetValue(mesh, out Mesh low)) return;
            if (low != null) Object.Destroy(low);
            LoweredMeshes.Remove(mesh);
        }

        // Unloaded: each piece of ground has a material of its own, gone with it.
        internal static void GroundGone(Heightmap ground)
        {
            if (ground.TryGetComponent(out MeshFilter filter)) GroundChanged(filter.sharedMesh);
            if (!ground.TryGetComponent(out MeshRenderer r) || r.sharedMaterial == null) return;
            if (RippleCache.TryGetValue(r.sharedMaterial, out var way) && way.Draw != null && way.Draw != r.sharedMaterial)
                Object.Destroy(way.Draw);
            RippleCache.Remove(r.sharedMaterial);
        }


        // ---- The same for moving maps: a swinging door, a piece just placed ----
        private struct RippledFace { internal int Slice, Face, Start, Count; internal Vector3 Light; internal float Near, Range; internal Rect Rect; }
         // Each face stores indices into the per-frame shared descriptors, never copied object references.
        private static readonly List<int> s_movingPartIndices = new List<int>();
        private static readonly List<RippledFace> s_movingFaces = new List<RippledFace>();
        private static readonly Dictionary<Renderer, int> RippledMasks = new Dictionary<Renderer, int>();


        // Which of a renderer's parts move their surface, a bit each.
        private static int RippledSubs(Renderer r, int subs)
        {
            if (RippledMasks.TryGetValue(r, out int mask)) return mask;
            if (RippledMasks.Count > 8192) RippledMasks.Clear();
            r.GetSharedMaterials(Materials);
            for (int sub = 0; sub < subs && sub < Materials.Count && sub < 31; sub++)
                if (Materials[sub] != null && RippleWay(Materials[sub], out _) != null) mask |= 1 << sub;
            RippledMasks[r] = mask;
            return mask;
        }

        // Notes a moving face's rippled parts (from FaceRenderers) for DrawRippledMoving.
        private struct RippleRange
        {
            internal int Epoch, Start, Count;
        }
        private static RippleRange[] s_movingRippleRanges = new RippleRange[256];
        private static int s_rippleRangeEpoch = 1;

        private static void ResetRippleRanges()
        {
            if (++s_rippleRangeEpoch == int.MaxValue)
            {
                System.Array.Clear(s_movingRippleRanges, 0, s_movingRippleRanges.Length);
                s_rippleRangeEpoch = 1;
            }
        }

        private static bool TryRippleRange(int k, out RippleRange range)
        {
            if (k >= s_movingRippleRanges.Length)
                System.Array.Resize(ref s_movingRippleRanges, Mathf.NextPowerOfTwo(k + 1));
            range = s_movingRippleRanges[k];
            return range.Epoch == s_rippleRangeEpoch;
        }

        private static RippleRange SaveRippleRange(int k, int start, int count)
        {
            var range = new RippleRange { Epoch = s_rippleRangeEpoch, Start = start, Count = count };
            s_movingRippleRanges[k] = range;
            return range;
        }
        private static readonly List<Rippled> s_movingRippleDescriptors = new List<Rippled>();

        private static void QueueRippledFace(int slice, int face, Vector3 light, float near, float range, RectInt rect)
        {
            int start = s_movingPartIndices.Count;
            foreach (LightCaster entry in FaceRenderers)
            {
                int k = entry.Index;
                Caster c = Casters[k];
                if (c.Rippled == 0) continue;
                if (!TryRippleRange(k, out var span))
                {
                    int first = s_movingRippleDescriptors.Count;
                    c.R.GetSharedMaterials(Materials);
                    for (int sub = 0; sub < c.Subs && sub < Materials.Count; sub++)
                    {
                        if ((c.Rippled & (1 << sub)) == 0 || Materials[sub] == null) continue;
                        Material draw = RippleWay(Materials[sub], out int pass);
                        if (draw != null) s_movingRippleDescriptors.Add(new Rippled { Renderer = c.R, Material = draw, Sub = sub, Pass = pass });
                    }
                    span = SaveRippleRange(k, first, s_movingRippleDescriptors.Count - first);
                }
                for (int i = 0; i < span.Count; i++) s_movingPartIndices.Add(span.Start + i);
            }
            if (s_movingPartIndices.Count > start)
                s_movingFaces.Add(new RippledFace { Slice = slice, Face = face, Start = start, Count = s_movingPartIndices.Count - start,
                    Light = light, Near = near, Range = range, Rect = new Rect(rect.x, rect.y, rect.width, rect.height) });
        }

        // The queued faces into the moving scratch cube, after the rest of them is drawn there.
        private void DrawRippledMoving(RenderTexture direct = null)
        {
            if (s_movingFaces.Count == 0) return;
            foreach (RippledFace f in s_movingFaces)
            {
                if (direct == null)
                    DrawRippledInto(_frameCb, s_movingRippleDescriptors, f.Start, f.Count, _tierRipple[FullTier],
                        new RenderTargetIdentifier(_movScratch, 0, CubemapFace.Unknown, f.Slice), f.Face, f.Light, f.Near, f.Range, f.Rect, indices: s_movingPartIndices);
                else
                {
                    Job j = s_directJobs[f.Slice];
                    var target = new RenderTargetIdentifier(direct, 0, CubemapFace.Unknown, j.Cube * 6 + j.Face);
                    DrawRippledInto(_frameCb, s_movingRippleDescriptors, f.Start, f.Count, _tierRipple[FullTier],
                        target, f.Face, f.Light, f.Near, f.Range, f.Rect, deferCombine: true, indices: s_movingPartIndices);
                    _frameCb.SetRenderTarget(target);
                    _frameCb.SetGlobalTexture(RippleDepthId, _tierRipple[FullTier], RenderTextureSubElement.Depth);
                    _frameCb.SetGlobalFloat(NativeInvRangeId, s_directInv[f.Slice]);
                    _frameCb.EnableScissorRect(f.Rect);
                    _frameCb.DrawProcedural(Matrix4x4.identity, _combine, s_rippleDepthPass, MeshTopology.Triangles, 3);
                    _frameCb.DisableScissorRect();
                }
            }
            _frameCb.SetGlobalFloat(NearCutId, 0f);
            s_movingFaces.Clear();
            s_movingPartIndices.Clear();
        }

        // Everything a camera with the replacement shader drew, from the light's own list: each
        // renderer still on and reaching this face, one draw per part (pass 1). The game's passing
        // effects (dust, chips) are never part of a stored map.
        private static readonly HashSet<Renderer> s_effectSkip = new HashSet<Renderer>();
        private static readonly List<Material> s_directSnapshot = new List<Material>();
        private static readonly List<int> s_nearIds = new List<int>();
        private static readonly List<bool> s_nearFlats = new List<bool>();
        private static readonly List<Bounds> s_nearBoxes = new List<Bounds>();
        private static readonly List<int> s_nearMasks = new List<int>();
        private static bool s_nearReusable;
        private static Vector3 s_nearCenter;
        private static float s_nearRange;
        private static ulong s_nearRevision;

        private static float s_rippleReach; // the furthest any material's wave moves a surface
        private static void GatherFaceBatches(Tracked t, float range, int bit)
        {
            ulong revision = Instancing.FaceMembershipRevision;
            if (!(_renderingNow || s_keepWalk) || !s_nearReusable || revision != s_nearRevision ||
                !s_nearCenter.Equals(t.Center) || !s_nearRange.Equals(range))
            {
                s_nearIds.Clear(); s_nearFlats.Clear(); s_nearBoxes.Clear(); s_nearMasks.Clear();
                // The scheduler normally drains a selected light's pending
                // faces in priority order. Reuse its neighborhood until the
                // final face; revision and live face-only checks still apply.
                bool moreFaces = (t.DirtyFaces & (t.DirtyFaces - 1)) != 0;
                Instancing.NearBatches(t.Center, range, s_nearIds, s_nearFlats, s_nearBoxes, t.RenderCube >= 0 || moreFaces);
                for (int k = 0; k < s_nearIds.Count; k++)
                {
                    Bounds nb = s_nearBoxes[k];
                    s_nearMasks.Add(FacesFor(nb.center - t.Center, nb.extents.magnitude));
                }
                s_nearRevision = Instancing.FaceMembershipRevision;
                s_nearReusable = (_renderingNow || s_keepWalk) && revision == s_nearRevision;
                s_nearCenter = t.Center;
                s_nearRange = range;
            }
            Vector4[] sides = PatchSides();
            if (sides != null) Instancing.MarkNearPatch(t.Center, range, sides, s_rippleReach);
            for (int k = 0; k < s_nearIds.Count; k++)
                {
                    if ((s_nearMasks[k] & bit) == 0) continue;
                    // a redraw of one patch: a group with nothing near it isn't sent at all. Room left for the
                    // wavy surfaces, which stand out from a piece's own box.
                    if (sides != null && (!Instancing.NearPatch(s_nearIds[k]) ||
                        Instancing.Outside(sides, s_nearBoxes[k].center, s_nearBoxes[k].extents + Vector3.one * s_rippleReach))) continue;
                    TakeBatch(s_nearIds[k], s_nearFlats[k]);
                }
        }
        // A patch's redraw leaves out what can't reach it: the card would clip it away anyway,
        // after the processor had sent it. Same picture, far fewer draws.
        private static Rect? s_only;
        private static Matrix4x4 s_onlyVp;
        private static int s_onlySize;
        // the four sides of what the light sees through a patch, and which faces have one
        private static readonly Vector4[][] s_faceSides = { new Vector4[4], new Vector4[4], new Vector4[4], new Vector4[4], new Vector4[4], new Vector4[4] };
        private static int s_facesPatched;
        private static void FindPatches(Tracked t, float range, int wanted)
        {
            s_facesPatched = 0;
            if ((t.BoundedFaces & wanted) == 0 || t.RenderCube >= 0 || t.Slot < 0) return;
            ShadowCache cache = Instance;
            int tier = (int)cache._mapTier[t.Slot], size = cache.TierRes(tier);
            for (int f = 0; f < 6; f++)
            {
                if ((wanted & (1 << f)) == 0) continue;
                Rect? patch = cache.CachedDamageRegion(t, tier, f, range);
                if (!patch.HasValue) continue;
                PatchSides(patch.Value, size, FaceVp(t, f, range), s_faceSides[f]);
                s_facesPatched |= 1 << f;
            }
        }
        // the faces a box can show on, without those whose patch it stays clear of
        private static int NarrowFaces(int faces, Bounds box)
        {
            if ((faces & s_facesPatched) == 0) return faces;
            Vector3 c = box.center, e = box.extents;
            float room = s_rippleReach;
            e.x += room; e.y += room; e.z += room;
            for (int f = 0; f < 6; f++)
                if ((faces & s_facesPatched & (1 << f)) != 0 && Instancing.Outside(s_faceSides[f], c, e)) faces &= ~(1 << f);
            return faces;
        }

        // One light's own lists, gone through once: the batches they name, and each loose part with the
        // faces it can show on. A change redraws several faces of a light at once (RedrawNow), and
        // going through hundreds of objects again for each of them would be a large part of that frame.
        private struct Walked
        {
            public Renderer R;
            public Mesh Mesh;
            public Material Draw, Ripple; // one or the other
            public int Sub, Pass, Faces;
        }
        private sealed class Walk
        {
            public readonly List<Walked> Parts = new List<Walked>();
            public readonly List<(int Id, bool Flat)> Batches = new List<(int, bool)>();
            private readonly HashSet<int> _named = new HashSet<int>();
            private Tracked _of;
            private ulong _revision;
            private int _narrowed; // faces only gone through for their patch

            public bool Kept(Tracked t) => s_keepWalk && _of == t && _revision == Instancing.FaceMembershipRevision &&
                (s_only.HasValue || (_narrowed & (1 << t.Face)) == 0);
            public void Start() { Forget(); _revision = Instancing.FaceMembershipRevision; }
            public void Done(Tracked t) { _of = t; _narrowed = s_facesPatched; }
            public void Name(int batch, bool flat) { if (_named.Add(batch)) Batches.Add((batch, flat)); }
            public void Forget() { Parts.Clear(); Batches.Clear(); _named.Clear(); _of = null; }

            public void Emit(CommandBuffer cb, int bit)
            {
                foreach (var b in Batches) TakeBatch(b.Id, b.Flat);
                foreach (Walked p in Parts)
                {
                    if ((p.Faces & bit) == 0) continue;
                    if (p.R == null) { NoteDestroyedRenderer(); continue; }
                    if (p.Ripple != null)
                    {
                        s_rippled.Add(new Rippled { Renderer = p.R, Material = p.Ripple, Sub = p.Sub, Pass = p.Pass });
                        continue;
                    }
                    QueueShadowDraw(cb, p.R, p.Mesh, p.Draw, p.Sub, s_cachedSurfacePass);
                }
            }
        }
        private static bool s_keepWalk; // several faces of each light, drawn right after one another
        private static readonly Walk s_directWalk = new Walk(), s_explicitWalk = new Walk();

        private static void DrawDirect(CommandBuffer cb, Tracked t, float range)
        {
            int bit = 1 << t.Face;
            // batched pieces by the light's reach, not one by one from its lists (AddUntagged leaves them out)
            if (Instancing.FacesByReach)
            {
                GatherFaceBatches(t, range, bit);
            }
            if (!s_directWalk.Kept(t)) WalkDirect(t, range, s_keepWalk ? t.DirtyFaces | bit : bit);
            s_directWalk.Emit(cb, bit);
        }

        private static void WalkDirect(Tracked t, float range, int wanted)
        {
            s_directWalk.Start();
            FindPatches(t, range, wanted);
            s_effectSkip.Clear();
            foreach (Renderer r in Effects) if (r != null) s_effectSkip.Add(r);
            float range2 = range * range;
            Renderer last = null;
            bool visible = false;
            int faces = 0;
            Mesh mesh = null;
            for (int i = 0; i < t.Direct.Count; i++)
            {
                Renderer r = t.Direct[i];
                int batch = Instancing.FaceBatch(r, t.DirectSub[i], out bool flat);
                if (batch >= 0) { s_directWalk.Name(batch, flat); continue; }
                if ((object)r != last) // the same object, asked without going to Unity
                {
                    last = r;
                    visible = r != null;
                    if (visible)
                    {
                        // where it is first: that leaves most of them out
                        Bounds box = r.bounds;
                        faces = box.SqrDistance(t.Center) <= range2 ? NarrowFaces(FacesFor(box.center - t.Center, box.extents.magnitude) & wanted, box) : 0;
                        visible = faces != 0 && r.enabled && (!r.forceRenderingOff || Instancing.Owns(r) && !FarLandsLink.Hides(r)) &&
                            r.gameObject.activeInHierarchy && !s_effectSkip.Contains(r);
                        if (visible) { r.GetSharedMaterials(s_directSnapshot); mesh = r.HasPropertyBlock() ? null : ShadowMesh(r); }
                    }
                }
                if (!visible) continue;
                int sub = t.DirectSub[i];
                if (sub >= s_directSnapshot.Count || s_directSnapshot[sub] == null) continue;
                Material ripple = RippleWay(s_directSnapshot[sub], out int pass);
                s_directWalk.Parts.Add(new Walked { R = r, Sub = sub, Faces = faces, Ripple = ripple, Pass = pass, Mesh = mesh,
                    Draw = ripple == null ? ClipMaterial(s_directSnapshot[sub], flatBatch: mesh != null) : null });
            }
            s_directWalk.Done(t);
        }

        // The rest of a face: renderers without a RenderType tag and sheets (pass 0),
        // colliders only as backs (pass 1).
        private static readonly List<Material> s_explicitSnapshot = new List<Material>(4);
        private void DrawUntaggedOnePass(CommandBuffer cb, Tracked t, float range)
        {
            if (t.Explicit.Count == 0 && t.Sheets.Count == 0)
                return;
            if (_casterMaterial == null)
                _casterMaterial = new Material(CasterShader) { hideFlags = HideFlags.HideAndDontSave };
            foreach (Renderer r in t.Sheets)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                    continue;
                Bounds at = r.bounds; // only the face it can show on
                if ((FacesFor(at.center - t.Center, at.extents.magnitude) & 1 << t.Face) == 0)
                    continue;
                r.GetSharedMaterials(Materials);
                Mesh clothMesh = IsClothRenderer(r) && !r.isPartOfStaticBatch && RendererFilter(r) is MeshFilter mf
                    ? mf.sharedMesh : null;
                Mesh sheetMesh = clothMesh == null && !r.HasPropertyBlock() ? ShadowMesh(r) : null;
                Matrix4x4 pushed = clothMesh != null
                    ? Matrix4x4.Translate((at.center - t.Center).normalized * ClothPush) * r.localToWorldMatrix
                    : default;
                for (int sub = 0; sub < Materials.Count; sub++)
                    if (Materials[sub] != null)
                    {
                        if (clothMesh != null && sub < clothMesh.subMeshCount)
                            cb.DrawMesh(clothMesh, pushed, ClipMaterial(Materials[sub], flatBatch: true), sub, s_cachedSurfacePass);
                        else
                            QueueShadowDraw(cb, r, sheetMesh, ClipMaterial(Materials[sub], flatBatch: sheetMesh != null), sub, s_cachedSurfacePass);
                    }
            }
            if (!s_explicitWalk.Kept(t)) WalkExplicit(t, range);
            s_explicitWalk.Emit(cb, 1 << t.Face);
        }

        private void WalkExplicit(Tracked t, float range)
        {
            s_explicitWalk.Start();
            FindPatches(t, range, s_keepWalk ? t.DirtyFaces | 1 << t.Face : 1 << t.Face);
            Renderer last = null;
            bool visible = false, item = false;
            int faces = 63;
            Mesh mesh = null;
            for (int i = 0; i < t.Explicit.Count; i++)
            {
                Renderer r = t.Explicit[i];
                int batch = Instancing.FaceBatch(r, t.ExplicitSub[i], out bool flat);
                if (batch >= 0) { s_explicitWalk.Name(batch, flat); continue; }
                if (r != last)
                {
                    last = r;
                    visible = r != null;
                    if (visible)
                    {
                        Bounds box = r.bounds;
                        faces = NarrowFaces(FacesFor(box.center - t.Center, box.extents.magnitude), box);
                        visible = faces != 0 && r.enabled && r.gameObject.activeInHierarchy;
                    }
                    if (visible)
                    {
                        r.GetSharedMaterials(s_explicitSnapshot);
                        mesh = r.HasPropertyBlock() ? null : ShadowMesh(r);
                        item = StandVisuals.Contains(r) || DropVisuals.Contains(r);
                    }
                }
                if (!visible) continue;
                int sub = t.ExplicitSub[i];
                Material orig = sub < s_explicitSnapshot.Count ? s_explicitSnapshot[sub] : null;
                int pass = -1;
                Material ripple = !item && orig != null ? RippleWay(orig, out pass) : null;
                s_explicitWalk.Parts.Add(new Walked { R = r, Sub = sub, Faces = faces, Ripple = ripple, Pass = pass, Mesh = mesh,
                    Draw = ripple != null ? null : orig != null ? ClipMaterial(orig, item, flatBatch: mesh != null) : _casterMaterial });
            }
            s_explicitWalk.Done(t);
        }

        // The face from the one render into the light's cube (combine pass 1).
        private void TierFaceOnePass(CommandBuffer cb, Tracked t, int face, bool rendering, Rect? region = null,int publishPass=1)
        {
            int tier = rendering ? t.RenderTier : (int)_mapTier[t.Slot];
            int cube = rendering ? t.RenderCube : (int)_mapCube[t.Slot];
            if (tier < 0 || cube < 0) return;
            if (_combine == null)
                _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };

            PublishFaceDepth(cb, _pool[tier], cube * 6 + face, 1f / (rendering ? t.RenderRange : t.NativeCacheRange), _tierFlatRG[tier], CacheScratchSlice(tier), region,publishPass,publishPass==1?null:_tierRipple[tier]);

        }
    }
}
