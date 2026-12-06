using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;

namespace WiresAcoustics
{
    // Geometry is measured on the game thread. The numeric construction of
    // independent ray ranges needs no access to the live Unity scene.
    internal struct StartRays : IJobParallelFor
    {
        internal struct Entry
        {
            internal Vector3 Eye, To, Away;
            internal SourceVolume.Projection Projection;
            internal int First, VolumeFirst, VolumeN;
            internal bool Air, BuildDirect;
        }

        [ReadOnly] internal NativeArray<Entry> Entries;
        [ReadOnly] internal NativeArray<SourceVolume.Sample> Samples;
        // The layout reserves disjoint ranges for each entry. A shared
        // direct range is written only by its first owner.
        [NativeDisableParallelForRestriction] internal NativeArray<RaycastCommand> Commands;
        [NativeDisableParallelForRestriction] internal NativeArray<Vector3> Points;
        internal QueryParameters Query;

        public void Execute(int i)
        {
            Entry e = Entries[i];
            int c = e.First;
            if (e.Air)
            {
                Vector3 p = e.To;
                for (int s = 0; s < 6; s++, p += e.Away * Occlusion.CallStep)
                    Commands[c++] = new RaycastCommand(new Vector3(p.x, p.y + 150f, p.z), Vector3.down, Query, 300f);
                return;
            }
            if (e.BuildDirect) RayJobs.Cast3(Commands, e.Eye, e.To, Query, ref c);
            c = e.VolumeFirst;
            for (int v = 0; v < e.VolumeN; v++)
            {
                Vector3 p = SourceVolume.Point(in e.Projection, Samples[v]);
                Points[i * SourceVolume.MaxSamples + v] = p;
                Commands[c++] = Batch.Cast(e.Eye, p, Query);
            }
        }
    }
}