using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Something you just placed can only add shadow. So it alone is drawn onto the faces a light
    // already has, keeping whichever is nearer: nothing else is sent to the card again, and it's
    // there the frame you place it.
    internal sealed partial class ShadowCache
    {
        private struct Addition { internal Tracked T; internal Piece Piece; internal int Faces; }
        private static readonly List<Addition> s_additions = new List<Addition>(64);
        private static readonly List<Rippled> s_newParts = new List<Rippled>(32);
        private static readonly List<Material> s_newMaterials = new List<Material>(4);
        private static readonly Dictionary<Material, (Material Draw, int Pass)> AddCasters =
            new Dictionary<Material, (Material, int)>();
        private CommandBuffer _addCb;

        // A finished map on screen with nothing of its own waiting on those faces.
        private static bool CanAdd(Tracked t, int faces) =>
            t.Ready && !t.Dirty && t.Face < 0 && t.RenderCube < 0 &&
            t.ListsReady && (t.DirtyFaces & faces) == 0;

        // The new piece's models, each with its material's own shadow pass. False: something in it
        // is drawn some other way (cloth, sheets, food), so its lights redraw as for any change.
        private static bool NewParts(Piece piece)
        {
            s_newParts.Clear();
            if (piece.GetComponent<ItemDrop>() != null) return false;
            LODGroup[] groups = piece.GetComponentsInChildren<LODGroup>();
            if (groups.Length > 1) return false; // each with its own levels: redrawn as for any change
            LODGroup lods = groups.Length > 0 ? groups[0] : null;
            Renderer[] renderers = lods != null && lods.lodCount > 0
                ? lods.GetLODs()[0].renderers : piece.GetComponentsInChildren<Renderer>();
            foreach (Renderer r in renderers)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || r is ParticleSystemRenderer ||
                    r.shadowCastingMode == ShadowCastingMode.Off || SeeThrough(r)) continue;
                if (Sheet(r) || IsClothRenderer(r)) return false;
                r.GetSharedMaterials(s_newMaterials);
                for (int sub = 0; sub < s_newMaterials.Count; sub++)
                {
                    Material orig = s_newMaterials[sub];
                    if (orig == null) continue;
                    if (Tessellated(orig)) return false;
                    if (!AddCasters.TryGetValue(orig, out var way) || way.Draw == null)
                    {
                        way = (orig, orig.FindPass("ShadowCaster"));
                        if (way.Pass < 0) return false;
                        // from both sides, as every caster here is
                        if (orig.HasProperty(CullId))
                        {
                            way.Draw = new Material(orig) { hideFlags = HideFlags.HideAndDontSave };
                            way.Draw.SetFloat(CullId, 0f);
                        }
                        AddCasters[orig] = way;
                    }
                    s_newParts.Add(new Rippled { Renderer = r, Material = way.Draw, Sub = sub, Pass = way.Pass });
                }
            }
            return true;
        }

        private void DrawAdditions()
        {
            if (_addCb == null) _addCb = new CommandBuffer { name = "Wire's Shadows new piece" };
            if (_combine == null) _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };
            int keepNearer = _combine.FindPass("WIRE_MOVING_RIPPLE_DEPTH");
            Piece built = null;
            bool drawable = false;
            foreach (Addition a in s_additions)
            {
                Tracked t = a.T;
                // a full redraw on the way has it in its lists already
                if (t.Light == null || a.Piece == null || !t.Ready || t.Dirty || t.Face >= 0) continue;
                if (a.Piece != built) { built = a.Piece; drawable = NewParts(built); }
                int tier = t.Slot >= 0 ? (int)_mapTier[t.Slot] : -1;
                if (!drawable || keepNearer < 0 || tier < 0 || !RestingPosition(t.Light).Equals(t.CacheCenter))
                {
                    QueueFullFaces(t, a.Faces);
                    t.Interact = true;
                    WakeRenders();
                    continue;
                }
                int cube = (int)_mapCube[t.Slot];
                for (int face = 0; face < 6; face++)
                {
                    if ((a.Faces & (1 << face)) == 0) continue;
                    _addCb.Clear();
                    DrawRippledInto(_addCb, s_newParts, 0, s_newParts.Count, _tierRipple[tier], CacheScratch(tier),
                        face, t.CacheCenter, NearCut, t.NativeCacheRange, deferCombine: true);
                    _addCb.SetRenderTarget(new RenderTargetIdentifier(_pool[tier], 0, CubemapFace.Unknown, cube * 6 + face));
                    _addCb.SetGlobalTexture(RippleDepthId, _tierRipple[tier], RenderTextureSubElement.Depth);
                    _addCb.SetGlobalFloat(NativeInvRangeId, 1f / t.NativeCacheRange);
                    _addCb.DrawProcedural(Matrix4x4.identity, _combine, keepNearer, MeshTopology.Triangles, 3);
                    _addCb.SetGlobalFloat(NearCutId, 0f);
                    Graphics.ExecuteCommandBuffer(_addCb);
                }
            }
            s_additions.Clear();
        }
    }
}
