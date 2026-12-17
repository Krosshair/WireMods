using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Batched pieces into a cached face in one draw per shared model (vertex layout) and texture, where
    // every batch needed its own, whether or not any of its copies reached the face's rectangle. The
    // card cuts what it kept into clusters (WirePieceCull, FaceExpand) and draws them all at once.
    internal static partial class Instancing
    {
        private const int ClusterIndices = 192; // 64 triangles (WirePieceCull and WireShadowFrontBack)
        private static int s_kExpand = -1;
        private static uint[] s_poolJobs = new uint[64], s_poolArgs = new uint[16];
        private static bool[] s_pooled = new bool[64];
        private static GraphicsBuffer s_poolJobsBuf, s_clusterBuf, s_poolArgsBuf;
        private static MaterialPropertyBlock s_poolProps;
        private sealed class PoolDraw { internal Pool Pool; internal Material Material; internal int FirstCluster; internal readonly List<int> Jobs = new List<int>(); }
        private static readonly List<PoolDraw> s_poolDraws = new List<PoolDraw>();
        private static readonly Dictionary<(int, Material), int> s_poolGroups = new Dictionary<(int, Material), int>();
        private static readonly int PoolJobsId = Shader.PropertyToID("_WirePoolJobs"),
            PoolFirstJobId = Shader.PropertyToID("_WirePoolFirstJob"), PoolJobCountId = Shader.PropertyToID("_WirePoolJobCount"),
            PoolFirstClusterId = Shader.PropertyToID("_WirePoolFirstCluster"), PoolArgsId = Shader.PropertyToID("_WirePoolArgs"),
            PoolArgsRwId = Shader.PropertyToID("_WirePoolArgsRW"), ClustersId = Shader.PropertyToID("_WireClusters"),
            PoolVbId = Shader.PropertyToID("_WirePoolVB"), PoolIbId = Shader.PropertyToID("_WirePoolIB"),
            PoolStrideId = Shader.PropertyToID("_WirePoolStride"), PoolPosId = Shader.PropertyToID("_WirePoolPos"),
            PoolShortId = Shader.PropertyToID("_WirePoolShort"),
            PoolUvId = Shader.PropertyToID("_WirePoolUv"), PoolUvHalfId = Shader.PropertyToID("_WirePoolUvHalf");

        // Draws those of ids[from..from+count] that go through the caster shader, one draw per shared
        // model and caster material (texture and cutoff); s_pooled says which.
        private static void DrawPooled(CommandBuffer cb, List<int> ids, int from, int count)
        {
            int end = Mathf.Min(from + count, s_faceCount);
            if (s_pooled.Length < end) s_pooled = new bool[Mathf.NextPowerOfTwo(end)];
            System.Array.Clear(s_pooled, 0, s_pooled.Length);
            ComputeShader cs = CullCompute;
            int pass = ShadowCache.CachedPoolPass;
            if (pass < 0 || cs == null || ShadowCache.CachedFlatPass == 2) return; // 2: no depth this face
            if (s_kExpand < 0)
            {
                if (!cs.HasKernel("FaceExpand")) return;
                s_kExpand = cs.FindKernel("FaceExpand");
            }
            s_poolGroups.Clear();
            int groups = 0, jobs = 0;
            for (int k = from; k < end; k++)
            {
                int id = ids[k];
                Batch b = id < s_batchList.Count ? s_batchList[id] : null;
                if (b == null || b.G == null || b.G.P.PositionAt < 0 || b.G.P.UvAt < 0) continue;
                Material draw = b.Key.FaceOnly ? b.Key.Mat : ShadowCache.FlatCaster(b.Key.Mat);
                if (draw == null || draw.shader != ShadowCache.CasterShader) continue;
                var key = (b.G.P.Id, draw);
                if (!s_poolGroups.TryGetValue(key, out int g))
                {
                    s_poolGroups.Add(key, g = groups++);
                    if (s_poolDraws.Count <= g) s_poolDraws.Add(new PoolDraw());
                    s_poolDraws[g].Pool = b.G.P;
                    s_poolDraws[g].Material = draw;
                    s_poolDraws[g].Jobs.Clear();
                }
                s_poolDraws[g].Jobs.Add(k);
                s_pooled[k] = true;
                jobs++;
            }
            if (jobs == 0) return;

            if (s_poolJobs.Length < jobs) s_poolJobs = new uint[Mathf.NextPowerOfTwo(jobs)];
            if (s_poolArgs.Length < groups * 4) s_poolArgs = new uint[Mathf.NextPowerOfTwo(groups * 4)];
            // room for every copy of every listed batch: the card keeps some of them
            long clusters = 0;
            int at = 0;
            for (int g = 0; g < groups; g++)
            {
                PoolDraw d = s_poolDraws[g];
                s_poolArgs[g * 4] = ClusterIndices;
                s_poolArgs[g * 4 + 1] = s_poolArgs[g * 4 + 2] = s_poolArgs[g * 4 + 3] = 0;
                d.FirstCluster = (int)clusters;
                foreach (int k in d.Jobs)
                {
                    s_poolJobs[at++] = (uint)k;
                    GpuBatch data = s_batchData[ids[k]];
                    if (data.ArgShown != Free)
                        clusters += data.Count * (long)((s_args[data.ArgShown].indexCountPerInstance + ClusterIndices - 1) / ClusterIndices);
                }
            }
            if (s_poolJobsBuf == null || s_poolJobsBuf.count < jobs)
            {
                s_poolJobsBuf?.Release();
                s_poolJobsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(Mathf.Max(jobs, 64)), 4);
            }
            if (s_poolArgsBuf == null || s_poolArgsBuf.count < s_poolArgs.Length)
            {
                s_poolArgsBuf?.Release();
                s_poolArgsBuf = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, s_poolArgs.Length, 4); // the card writes it raw; adding Raw here fails
            }
            if (s_clusterBuf == null || s_clusterBuf.count < clusters)
            {
                s_clusterBuf?.Release();
                s_clusterBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo((int)System.Math.Max(clusters, 4096)), 16);
            }
            cb.SetBufferData(s_poolJobsBuf, s_poolJobs, 0, 0, jobs);
            cb.SetBufferData(s_poolArgsBuf, s_poolArgs, 0, 0, groups * 4);
            cb.SetComputeBufferParam(cs, s_kExpand, PoolJobsId, s_poolJobsBuf);
            cb.SetComputeBufferParam(cs, s_kExpand, FaceArgsId, s_faceArgsBuf);
            cb.SetComputeBufferParam(cs, s_kExpand, FaceListRwId, s_faceListBuf);
            cb.SetComputeBufferParam(cs, s_kExpand, ClustersId, s_clusterBuf);
            cb.SetComputeBufferParam(cs, s_kExpand, PoolArgsRwId, s_poolArgsBuf);

            if (s_poolProps == null) s_poolProps = new MaterialPropertyBlock();
            int firstJob = 0;
            for (int g = 0; g < groups; g++)
            {
                PoolDraw d = s_poolDraws[g];
                cb.SetComputeIntParam(cs, PoolFirstJobId, firstJob);
                cb.SetComputeIntParam(cs, PoolJobCountId, d.Jobs.Count);
                cb.SetComputeIntParam(cs, PoolFirstClusterId, d.FirstCluster);
                cb.SetComputeIntParam(cs, PoolArgsId, g * 16);
                cb.DispatchCompute(cs, s_kExpand, (d.Jobs.Count + 63) / 64, 1, 1);

                Pool pool = d.Pool;
                if (pool.ViewOf != pool.M)
                {
                    pool.ReleaseViews();
                    pool.VbView = pool.M.GetVertexBuffer(0);
                    pool.IbView = pool.M.GetIndexBuffer();
                    pool.ViewOf = pool.M;
                }
                s_poolProps.Clear();
                s_poolProps.SetBuffer(ClustersId, s_clusterBuf);
                s_poolProps.SetBuffer(PoolVbId, pool.VbView);
                s_poolProps.SetBuffer(PoolIbId, pool.IbView);
                s_poolProps.SetInt(PoolStrideId, pool.Stride);
                s_poolProps.SetInt(PoolPosId, pool.PositionAt);
                s_poolProps.SetInt(PoolUvId, pool.UvAt);
                s_poolProps.SetInt(PoolUvHalfId, pool.UvHalf ? 1 : 0);
                s_poolProps.SetInt(PoolShortId, pool.Fmt == IndexFormat.UInt16 ? 1 : 0);
                s_poolProps.SetInt(PoolFirstClusterId, d.FirstCluster);
                cb.DrawProceduralIndirect(Matrix4x4.identity, d.Material, pass, MeshTopology.Triangles, s_poolArgsBuf, g * 16, s_poolProps);
                firstJob += d.Jobs.Count;
            }
        }

        private static void ReleaseOneDraw()
        {
            s_poolJobsBuf?.Release(); s_clusterBuf?.Release(); s_poolArgsBuf?.Release();
            s_poolJobsBuf = s_clusterBuf = s_poolArgsBuf = null;
            foreach (Pool p in s_poolList) p.ReleaseViews();
            s_poolGroups.Clear(); s_poolDraws.Clear();
            s_kExpand = -1;
        }
    }
}
