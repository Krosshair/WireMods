using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // Both nearest-distance renderers submit their ordinary meshes here.
        // EntryStart/Count describe the moving pass's exact light/face set;
        // cached faces use -1/0 and their already bound face projection.
        private struct ShadowDrawKey : System.IEquatable<ShadowDrawKey>
        {
            internal Mesh Mesh; internal Material Mat;
            internal int Sub, Pass, EntryStart, EntryCount;
            public bool Equals(ShadowDrawKey o) => Mesh == o.Mesh && Mat == o.Mat &&
                Sub == o.Sub && Pass == o.Pass && EntryStart == o.EntryStart && EntryCount == o.EntryCount;
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Mesh.GetInstanceID() * 397 ^ Mat.GetInstanceID();
                    h = h * 31 + Sub; h = h * 31 + Pass;
                    return (h * 31 + EntryStart) * 31 + EntryCount;
                }
            }
        }
        private sealed class ShadowDrawGroup
        {
            internal Renderer First;
            internal readonly List<Matrix4x4[]> Blocks = new List<Matrix4x4[]>(1);
            internal int Count;
            internal void Add(Matrix4x4 matrix)
            {
                int block = Count / 1023, offset = Count % 1023;
                if (block == Blocks.Count) Blocks.Add(new Matrix4x4[8]);
                Matrix4x4[] data = Blocks[block];
                if (offset == data.Length)
                {
                    System.Array.Resize(ref data, System.Math.Min(1023, data.Length * 2));
                    Blocks[block] = data;
                }
                data[offset] = matrix;
                Count++;
            }
        }
        private static readonly Dictionary<ShadowDrawKey, ShadowDrawGroup> s_shadowDraws =
            new Dictionary<ShadowDrawKey, ShadowDrawGroup>();
        private static readonly Stack<ShadowDrawGroup> s_shadowDrawFree = new Stack<ShadowDrawGroup>();


        // Cache the component, not a stale mesh. A mod swapping sharedMesh
        // retains the original renderer and therefore still gets the new mesh.
        private static readonly Dictionary<Renderer, MeshFilter> s_shadowFilters =
            new Dictionary<Renderer, MeshFilter>();

        // Share the component, not the mesh or its live material/transform state.
        // Never cache a missing component; a destroyed component is looked up again.
        private static MeshFilter RendererFilter(Renderer r)
        {
            if (!s_shadowFilters.TryGetValue(r, out MeshFilter mf) || mf == null)
            {
                if (s_shadowFilters.Count > 8192) s_shadowFilters.Clear();
                mf = r.GetComponent<MeshFilter>();
                if (mf == null) return null;
                s_shadowFilters[r] = mf;
            }
            return mf;
        }

        private static Mesh ShadowMesh(Renderer r)
        {
            if (!(r is MeshRenderer) || r.isPartOfStaticBatch) return null;
            MeshFilter mf = RendererFilter(r);
            return mf != null ? mf.sharedMesh : null;
        }

        private static int ReadSubCount(Renderer r, bool includeSkinned)
        {
            Mesh mesh = includeSkinned && r is SkinnedMeshRenderer smr ? smr.sharedMesh : null;
            if (mesh == null)
            {
                MeshFilter mf = RendererFilter(r);
                if (mf != null) mesh = mf.sharedMesh;
            }
            return mesh != null ? mesh.subMeshCount : 1;
        }

        // Preserve the existing moving-count cache lifetime and first-use policy.
        private static int CachedSubCount(Renderer r, bool includeSkinned)
        {
            if (!SubCounts.TryGetValue(r, out int subs))
            {
                if (SubCounts.Count > 8192) SubCounts.Clear();
                subs = ReadSubCount(r, includeSkinned);
                SubCounts[r] = subs;
            }
            return subs;
        }

        private void ClearDistanceFace(CommandBuffer cb, RenderTargetIdentifier target, Rect? region)
        {
            if (_combine == null) _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };
            cb.SetRenderTarget(target);
            if (region.HasValue)
            {
                cb.EnableScissorRect(region.Value);
                cb.DrawProcedural(Matrix4x4.identity, _combine, 0, MeshTopology.Triangles, 3);
                cb.DisableScissorRect();
            }
            else cb.ClearRenderTarget(false, true, new Color(60000f, 60000f, 0f, 0f));
        }
        private void PublishFaceDepth(CommandBuffer cb, RenderTexture destination, int slice,
            float invRange, RenderTexture source, int sourceSlice, Rect? region = null,int pass=1,RenderTexture ripple=null)
        {
            if (_combine == null) _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };
            cb.SetRenderTarget(new RenderTargetIdentifier(destination, 0, CubemapFace.Unknown, slice));
            cb.SetGlobalFloat(NativeInvRangeId, invRange);
            cb.SetGlobalTexture(FaceDistancesId, source);
            cb.SetGlobalInt(FaceSourceSliceId, sourceSlice);
            if(ripple!=null)cb.SetGlobalTexture(RippleDepthId,ripple,RenderTextureSubElement.Depth);
            if (region.HasValue) cb.EnableScissorRect(region.Value);
            cb.DrawProcedural(Matrix4x4.identity, _combine, pass, MeshTopology.Triangles, 3);
            if (region.HasValue) cb.DisableScissorRect();
        }
        private static void BindShadowEntries(CommandBuffer cb, int start, int count)
        {
            if (start < 0) return;
            cb.SetGlobalFloat(EntryStartId, start);
            cb.SetGlobalFloat(EntryCountId, count);
        }

        private static bool s_warnedDestroyed;
        // Another mod (usually a batching mod) removed a renderer we still had cached.
        internal static void NoteDestroyedRenderer()
        {
            if (s_warnedDestroyed) return;
            s_warnedDestroyed = true;
            Plugin.Log.LogWarning("A building piece's renderer was removed by another mod, probably a batching mod. " +
                "Wire's Shadows skipped it. Batching mods like Valheim Build Optimization or PieceBatcher can conflict with Wire's Shadows.");
        }

        private static void QueueShadowDraw(CommandBuffer cb, Renderer r, Mesh mesh, Material mat,
            int sub, int pass, int entryStart = -1, int entryCount = 0)
        {
            if (r == null) { NoteDestroyedRenderer(); return; }
            if (mesh == null || mat == null || sub >= mesh.subMeshCount)
            {
                BindShadowEntries(cb, entryStart, entryCount);
                cb.DrawRenderer(r, mat, sub, pass);
                return;
            }
            var key = new ShadowDrawKey { Mesh = mesh, Mat = mat, Sub = sub, Pass = pass,
                EntryStart = entryStart, EntryCount = entryCount };
            if (!s_shadowDraws.TryGetValue(key, out ShadowDrawGroup group))
            {
                group = s_shadowDrawFree.Count != 0 ? s_shadowDrawFree.Pop() : new ShadowDrawGroup();
                group.First = r;
                s_shadowDraws.Add(key, group);
                return;
            }
            if (group.Count == 0)
            {
                if (group.First == null) { group.First = r; return; }
                group.Add(group.First.localToWorldMatrix);
            }
            group.Add(r.localToWorldMatrix);
        }

        private static void FlushShadowDraws(CommandBuffer cb)
        {
            int boundStart = -1, boundCount = 0;
            foreach (var kv in s_shadowDraws)
            {
                ShadowDrawKey key = kv.Key; ShadowDrawGroup group = kv.Value;
                if (key.EntryStart != boundStart || key.EntryCount != boundCount)
                {
                    BindShadowEntries(cb, key.EntryStart, key.EntryCount);
                    boundStart = key.EntryStart; boundCount = key.EntryCount;
                }
                if (group.Count == 0)
                {
                    if (group.First != null) cb.DrawRenderer(group.First, key.Mat, key.Sub, key.Pass);
                    else NoteDestroyedRenderer();
                }
                else
                {
                    if (!key.Mat.enableInstancing) key.Mat.enableInstancing = true;
                    int remaining = group.Count;
                    for (int block = 0; remaining > 0; block++)
                    {
                        int n = Mathf.Min(1023, remaining);
                        cb.DrawMeshInstanced(key.Mesh, key.Sub, key.Mat, key.Pass, group.Blocks[block], n);
                        remaining -= n;
                    }
                }
                group.First = null;
                group.Count = 0;
                s_shadowDrawFree.Push(group);
            }
            s_shadowDraws.Clear();
        }
    }
}
