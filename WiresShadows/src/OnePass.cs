using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // A cached face: the light's casters drawn straight into it (no camera), keeping the nearest
    // surface's distance (min blending), by WireShadowFrontBack. Combine pass 4 copies it into the
    // depth map. Pieces and rocks whose shader moves their surface go in by their own shadow pass
    // (DrawRippled).
    internal sealed partial class ShadowCache
    {
        internal static Shader FrontBackShader;
        private static bool OnePass => FrontBackShader != null && FrontBackShader.isSupported &&
                                       CombineShader != null && CombineShader.passCount >= 6;
        private readonly RenderTexture[] _tierRG = new RenderTexture[TierCount], _tierFlatRG = new RenderTexture[TierCount];
        private readonly RenderTexture[] _tierRipple = new RenderTexture[TierCount]; // depth, for DrawRippled
        private Material _frontBackMat;
        private static readonly int FrontBackId = Shader.PropertyToID("_WireFrontBack");

        private void MakeOnePassFaces()
        {
            ReleaseOnePassFaces();
            if (!OnePass) return;
            for (int k = 0; k < TierCount; k++)
            {
                int r = TierRes(k);
                _tierRG[k] = new RenderTexture(r, r, 16, RenderTextureFormat.RFloat)
                { dimension = TextureDimension.Cube, useMipMap = false, filterMode = FilterMode.Point, name = "WireTierFaceRG" + k };
                _tierRG[k].Create();
                _tierFlatRG[k] = new RenderTexture(r, r, 0, RenderTextureFormat.RFloat)
                { dimension = TextureDimension.Tex2D, useMipMap = false, filterMode = FilterMode.Point, name = "WireTierFlatRG" + k };
                _tierFlatRG[k].Create();
                _tierRipple[k] = new RenderTexture(r, r, 32, RenderTextureFormat.Depth)
                { filterMode = FilterMode.Point, name = "WireTierFaceRipple" + k };
                _tierRipple[k].Create();
            }
        }

        // The materials and meshes made for drawing (cut-out copies, both-sided ripple copies, flattened
        // walls) are made once each and lived on after the cache was gone: a new world made them again.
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
            foreach (var kv in ClipMaterials)
                if (kv.Value != null) Object.Destroy(kv.Value);
            ClipMaterials.Clear();
            foreach (var kv in Sheets)
                if (kv.Value != null) Object.Destroy(kv.Value);
            Sheets.Clear();
            foreach (var kv in ItemCuts)
                if (kv.Value != null) Object.Destroy(kv.Value);
            ItemCuts.Clear();
            ItemCutsOf.Clear();
        }

        private void ReleaseOnePassFaces()
        {
            for (int k = 0; k < TierCount; k++)
            {
                if (_tierRG[k] != null) { _tierRG[k].Release(); _tierRG[k] = null; }
                if (_tierFlatRG[k] != null) { _tierFlatRG[k].Release(); _tierFlatRG[k] = null; }
                if (_tierRipple[k] != null) { _tierRipple[k].Release(); _tierRipple[k] = null; }
            }
        }

        // Valheim draws building pieces and many rocks with their surface moved by several
        // centimetres (the ripple of Custom/Piece and Custom/StaticRock). A shadow drawn from the
        // plain mesh sat beside the surface you see and shaded it in ovals and slanted patches, so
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
                        way = (draw, found);
                    }
                }
                RippleCache[orig] = way;
            }
            pass = way.Pass;
            return way.Draw;
        }

        // Kept for the face's second draw (DrawRippled) if this part's surface moves.
        private static bool TakeRippled(Renderer r, Material orig, int sub)
        {
            Material draw = RippleWay(orig, out int pass);
            if (draw == null) return false;
            s_rippled.Add(new Rippled { Renderer = r, Material = draw, Sub = sub, Pass = pass });
            return true;
        }

        // A cached face's rippled parts.
        private void DrawRippled(CommandBuffer cb, Tracked t, int tier, float range)
        {
            if (s_rippled.Count == 0) return;
            DrawRippledInto(cb, s_rippled, 0, s_rippled.Count, _tierRipple[tier],
                new RenderTargetIdentifier(_tierRG[tier], 0, (CubemapFace)t.Face), t.Face, t.Center, NearPlane(t), range);
        }

        // Rippled parts, drawn into a depth buffer with the slope bias done by the card (as the rest do
        // it in their shaders), then put into the face as distances where nearer (combine pass 5).
        private void DrawRippledInto(CommandBuffer cb, List<Rippled> parts, int start, int count, RenderTexture depth,
            RenderTargetIdentifier target, int face, Vector3 light, float nearCut, float range, Rect? only = null)
        {
            if (_combine == null)
                _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };
            // The near cut is a distance, which a projection can't clip: it clips what is surely inside it
            // (a face's corners reach root 3 times its depth), pass 5 drops the rest.
            float near = Mathf.Max(.05f, nearCut / 1.7320508f);
            // SetViewProjectionMatrices converts to the card's depth itself, flipping y as it does for a
            // render texture: handed this, each pixel looks the same way as the rest of the face's do. The
            // converted matrix is what the depth buffer holds, for pass 5 to undo.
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
            for (int i = start; i < start + count; i++)
            {
                Renderer r = parts[i].Renderer;
                Mesh flat = FlatWall(r) ?? Lowered(r, parts[i].Material);
                if (flat != null && parts[i].Sub < flat.subMeshCount)
                {
                    // the renderer's own settings too (the ground's hide distance, Heightmap.ApplySettings)
                    r.GetPropertyBlock(s_ownProps);
                    cb.DrawMesh(flat, r.localToWorldMatrix, parts[i].Material, parts[i].Sub, parts[i].Pass, s_ownProps);
                }
                else cb.DrawRenderer(r, parts[i].Material, parts[i].Sub, parts[i].Pass);
            }
            cb.SetGlobalDepthBias(0f, 0f);
            cb.DisableShaderKeyword("SHADOWS_DEPTH");
            cb.SetRenderTarget(target);
            if (only.HasValue) cb.EnableScissorRect(only.Value);
            cb.SetGlobalTexture(RippleDepthId, depth, RenderTextureSubElement.Depth); // the depth, not the colour it has none of
            cb.SetGlobalVector(RippleParamsId, new Vector4(held.m23, held.m22, depth.width, 0f));
            cb.SetGlobalFloat(NearCutId, nearCut);
            cb.DrawProcedural(Matrix4x4.identity, _combine, 5, MeshTopology.Triangles, 3);
            if (only.HasValue) cb.DisableScissorRect();
        }

        // ---- Stone walls cast flat ----
        // A stone wall's bumps threw large hard shadows across the wall itself. Into the shadow maps its
        // two faces go flattened, WallDepth from its middle (they sit about 52 cm out, measured with the
        // ripple), still rippled by the wall's material. The rim keeps its shape, as far in as the depth
        // taken off a side: flattened too, a wall's ends and top lit up where they had been dark.
        // The 1x1 and 2x1 walls (the ones measured), and the 4x2: the same material and ripple (0.1), the
        // same face depth from the middle in its mesh (median 0.54 against 0.53, 10% at 0.49 against 0.50).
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
        // the plain mesh missed those bumps, so the dips you see lay behind it and went dark in blocks. Such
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
            if (!r.TryGetComponent(out MeshFilter filter)) return null;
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
        private static readonly List<Rippled> s_movingParts = new List<Rippled>();
        private static readonly List<RippledFace> s_movingFaces = new List<RippledFace>();
        private static readonly Dictionary<Renderer, int> RippledMasks = new Dictionary<Renderer, int>();
        private RenderTexture _movRipple; // depth, the moving maps' size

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
        private static void QueueRippledFace(int slice, int face, Vector3 light, float near, float range, RectInt rect)
        {
            int start = s_movingParts.Count;
            foreach (int k in FaceRenderers)
            {
                Caster c = Casters[k];
                if (c.Rippled == 0) continue;
                c.R.GetSharedMaterials(Materials);
                for (int sub = 0; sub < c.Subs && sub < Materials.Count; sub++)
                {
                    if ((c.Rippled & (1 << sub)) == 0 || Materials[sub] == null) continue;
                    Material draw = RippleWay(Materials[sub], out int pass);
                    if (draw != null) s_movingParts.Add(new Rippled { Renderer = c.R, Material = draw, Sub = sub, Pass = pass });
                }
            }
            if (s_movingParts.Count > start)
                s_movingFaces.Add(new RippledFace { Slice = slice, Face = face, Start = start, Count = s_movingParts.Count - start,
                    Light = light, Near = near, Range = range, Rect = new Rect(rect.x, rect.y, rect.width, rect.height) });
        }

        // The queued faces into the moving scratch cube, after the rest of them is drawn there.
        private void DrawRippledMoving()
        {
            if (s_movingFaces.Count == 0) return;
            if (_movRipple == null || _movRipple.width != _movScratch.width)
            {
                if (_movRipple != null) _movRipple.Release();
                _movRipple = new RenderTexture(_movScratch.width, _movScratch.width, 32, RenderTextureFormat.Depth)
                { filterMode = FilterMode.Point, name = "WireMovingFaceRipple" };
                _movRipple.Create();
            }
            foreach (RippledFace f in s_movingFaces)
                DrawRippledInto(_frameCb, s_movingParts, f.Start, f.Count, _movRipple,
                    new RenderTargetIdentifier(_movScratch, 0, CubemapFace.Unknown, f.Slice), f.Face, f.Light, f.Near, f.Range, f.Rect);
            _frameCb.SetGlobalFloat(NearCutId, 0f);
            s_movingFaces.Clear();
            s_movingParts.Clear();
        }

        // Everything a camera with the replacement shader drew, from the light's own list: each
        // renderer still on and reaching this face, one draw per part (pass 1). The game's passing
        // effects (dust, chips) are never part of a stored map.
        private static readonly HashSet<Renderer> s_effectSkip = new HashSet<Renderer>();
        private static void DrawDirect(CommandBuffer cb, Tracked t, float range)
        {
            s_effectSkip.Clear();
            foreach (Renderer r in Effects) if (r != null) s_effectSkip.Add(r);
            int bit = 1 << t.Face;
            float range2 = range * range;
            for (int i = 0; i < t.Direct.Count; i++)
            {
                Renderer r = t.Direct[i];
                if (r == null || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy || s_effectSkip.Contains(r))
                    continue;
                Bounds b = r.bounds;
                if (b.SqrDistance(t.Center) > range2 || (FacesFor(b.center - t.Center, b.extents.magnitude) & bit) == 0)
                    continue;
                r.GetSharedMaterials(Materials);
                int sub = t.DirectSub[i];
                if (sub >= Materials.Count || Materials[sub] == null || TakeRippled(r, Materials[sub], sub)) continue;
                cb.DrawRenderer(r, ClipMaterial(Materials[sub], FrontBackShader), sub, 1);
            }
        }

        // The rest of a face: renderers without a RenderType tag (pass 1), two-sided sheets (pass 0),
        // colliders only as backs (pass 2).
        private void DrawUntaggedOnePass(CommandBuffer cb, Tracked t)
        {
            if (t.Explicit.Count == 0 && t.ProxyMeshes.Count == 0 && t.Sheets.Count == 0)
                return;
            if (_frontBackMat == null)
                _frontBackMat = new Material(FrontBackShader) { hideFlags = HideFlags.HideAndDontSave };
            if (_proxyProps == null)
            {
                _proxyProps = new MaterialPropertyBlock();
                _proxyProps.SetFloat("_WireProxy", 1f);
                _structProps = new MaterialPropertyBlock();
                _structProps.SetFloat("_WireProxy", 2f);
            }
            foreach (Renderer r in t.Sheets)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                    continue;
                r.GetSharedMaterials(Materials);
                Mesh clothMesh = IsClothRenderer(r) && !r.isPartOfStaticBatch && r.GetComponent<MeshFilter>() is MeshFilter mf
                    ? mf.sharedMesh : null;
                Matrix4x4 pushed = clothMesh != null
                    ? Matrix4x4.Translate((r.bounds.center - t.Center).normalized * ClothPush) * r.localToWorldMatrix
                    : default;
                for (int sub = 0; sub < Materials.Count; sub++)
                    if (Materials[sub] != null)
                    {
                        if (clothMesh != null && sub < clothMesh.subMeshCount)
                            cb.DrawMesh(clothMesh, pushed, ClipMaterial(Materials[sub], FrontBackShader), sub, 0);
                        else
                            cb.DrawRenderer(r, ClipMaterial(Materials[sub], FrontBackShader), sub, 0);
                    }
            }
            for (int i = 0; i < t.ProxyMeshes.Count; i++)
                cb.DrawMesh(t.ProxyMeshes[i], t.ProxyMatrices[i], _frontBackMat, 0, 2, i < t.NearProxies ? _proxyProps : _structProps);
            for (int i = 0; i < t.Explicit.Count; i++)
            {
                Renderer r = t.Explicit[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                    continue;
                r.GetSharedMaterials(Materials);
                int sub = t.ExplicitSub[i];
                Material orig = sub < Materials.Count ? Materials[sub] : null;
                bool item = StandVisuals.Contains(r) || DropVisuals.Contains(r);
                if (!item && orig != null && TakeRippled(r, orig, sub)) continue;
                Material m = orig != null ? ClipMaterial(orig, FrontBackShader, item) : _frontBackMat;
                cb.DrawRenderer(r, m, sub, 1);
            }
        }

        // The face from the one render into the light's cube (combine pass 4).
        private void TierFaceOnePass(Tracked t, int face, bool rendering)
        {
            int tier = rendering ? t.RenderTier : (int)_mapTier[t.Slot];
            int cube = rendering ? t.RenderCube : (int)_mapCube[t.Slot];
            if (tier < 0 || cube < 0) return;
            if (_combine == null)
                _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };
            if (_nativeCopyCb == null)
                _nativeCopyCb = new CommandBuffer { name = "Wire's Shadows native depth conversion" };
            _nativeCopyCb.Clear();
            _nativeCopyCb.SetRenderTarget(new RenderTargetIdentifier(_pool[tier], 0, CubemapFace.Unknown, cube * 6 + face));
            _nativeCopyCb.SetGlobalFloat(NativeInvRangeId, 1f / (rendering ? t.RenderRange : t.NativeCacheRange));
            _nativeCopyCb.SetGlobalTexture(FrontBackId, _tierFlatRG[tier]);
            _nativeCopyCb.DrawProcedural(Matrix4x4.identity, _combine, 4, MeshTopology.Triangles, 3);
            Graphics.ExecuteCommandBuffer(_nativeCopyCb);
        }
    }
}
