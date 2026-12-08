using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;

namespace WiresAcoustics
{
    // One submission's exact ray ranges. Geometry/priority decisions remain
    // on the main thread. Each entry writes disjoint command/point ranges.
    internal sealed class RayPlan
    {
        internal struct Entry
        {
            internal Vector3 From, To;
            internal SourceVolume.Projection Projection;
            internal int First, Count, PointOwner, Dir;
            internal byte Kind; // 0 triple, 1 volume, 2 probe
        }

        private readonly List<Entry> m_entries = new List<Entry>(128);
        private readonly Dictionary<(Vector3 From, Vector3 To), int> m_triples =
            new Dictionary<(Vector3, Vector3), int>();
        private readonly Dictionary<(Vector3 Eye, Vector3 Center, Vector3 X, Vector3 Y, Vector3 Z, float Radius, int Count),
            (int First, int Owner)> m_volumes =
            new Dictionary<(Vector3, Vector3, Vector3, Vector3, Vector3, float, int), (int, int)>();
        private NativeArray<Entry> m_jobs;
        private NativeArray<SourceVolume.Sample> m_samples;
        internal int Count { get; private set; }
        internal bool Scheduled { get; private set; }
        private bool m_deferred;
        private NativeArray<RaycastCommand> m_commands;
        private NativeArray<Vector3> m_points;
        private QueryParameters m_query;

        internal void Begin(NativeArray<RaycastCommand> commands, NativeArray<Vector3> points,
            QueryParameters q, int requests, int upperBound)
        {
            Clear();
            m_commands = commands; m_points = points; m_query = q;
            // Pure command construction is the same on both paths. Only
            // large plans need the intermediate job entries.
            m_deferred = requests >= 16 && upperBound >= 256;
        }

        private void EnsureSamples()
        {
            if (m_samples.IsCreated) return;
            m_samples = new NativeArray<SourceVolume.Sample>(SourceVolume.MaxSamples, Allocator.Persistent);
            for (int i = 0; i < m_samples.Length; i++) m_samples[i] = SourceVolume.SampleAt(i);
        }

        private void Emit(Entry e)
        {
            if (m_deferred) m_entries.Add(e);
            else Write(e, m_samples, m_commands, m_points, m_query);
        }

        internal void Clear()
        {
            m_entries.Clear(); m_triples.Clear(); m_volumes.Clear(); Count = 0; Scheduled = false;
        }

        internal int Triple(Vector3 from, Vector3 to)
        {
            var key = (from, to);
            if (m_triples.TryGetValue(key, out int first)) return first;
            first = Count;
            m_triples.Add(key, first);
            if (m_deferred) m_entries.Add(new Entry { From = from, To = to, First = first });
            else
            {
                int c = first;
                RayJobs.Cast3(m_commands, from, to, m_query, ref c);
            }
            Count += 3;
            return first;
        }

        internal (int First, int Owner) Volume(Vector3 ear, in SourceVolume.Projection p,
                                                int count, int owner)
        {
            if (count == 0) return (Count, owner);
            var key = SourceVolume.Key(ear, in p, count);
            if (m_volumes.TryGetValue(key, out var previous)) return previous;
            int first = Count;
            m_volumes.Add(key, (first, owner));
            EnsureSamples();
            Emit(new Entry { Kind = 1, From = ear, Projection = p,
                Count = count, PointOwner = owner, First = first });
            Count += count;
            return (first, owner);
        }

        internal int Probe(Vector3 at, Vector3 normal, int dir, int count)
        {
            int first = Count;
            Emit(new Entry { Kind = 2, From = at, To = normal,
                Dir = dir, Count = count, First = first });
            Count += 2 * count;
            return first;
        }

        private struct Build : IJobParallelFor
        {
            [ReadOnly] internal NativeArray<Entry> Entries;
            [ReadOnly] internal NativeArray<SourceVolume.Sample> Samples;
            [NativeDisableParallelForRestriction] internal NativeArray<RaycastCommand> Commands;
            [NativeDisableParallelForRestriction] internal NativeArray<Vector3> Points;
            internal QueryParameters Query;
            public void Execute(int i) => Write(Entries[i], Samples, Commands, Points, Query);
        }

        private static void Write(Entry e, NativeArray<SourceVolume.Sample> samples,
            NativeArray<RaycastCommand> commands, NativeArray<Vector3> points, QueryParameters q)
        {
            int c = e.First;
            if (e.Kind == 0)
            {
                RayJobs.Cast3(commands, e.From, e.To, q, ref c);
            }
            else if (e.Kind == 1)
            {
                for (int v = 0; v < e.Count; v++)
                {
                    Vector3 p = SourceVolume.Point(in e.Projection, samples[v]);
                    points[e.PointOwner * SourceVolume.MaxSamples + v] = p;
                    commands[c++] = Batch.Cast(e.From, p, q);
                }
            }
            else
            {
                Vector3 across = e.To * Occlusion.SameWall;
                Vector3 d = Corners.Dir(e.To, e.Dir), twin = d * Occlusion.Twin;
                for (int i = 0; i < e.Count; i++)
                {
                    Vector3 p = Corners.Probe(e.From, d, i);
                    commands[c++] = Batch.Cast(p + across + twin, p - across + twin, q);
                    commands[c++] = Batch.Cast(p + across - twin, p - across - twin, q);
                }
            }
        }

        internal JobHandle Prepare(NativeArray<RaycastCommand> commands,
            NativeArray<Vector3> points, QueryParameters q)
        {
            if (!m_deferred) return default;
            // Conservative crossover relative to the prior live Unity
            // StartRays measurement (154 rays). Do not schedule tiny plans.
            if (m_entries.Count >= 16 && Count >= 256)
            {
                if (!m_jobs.IsCreated || m_jobs.Length < m_entries.Count)
                {
                    if (m_jobs.IsCreated) m_jobs.Dispose();
                    m_jobs = new NativeArray<Entry>(Mathf.NextPowerOfTwo(m_entries.Count),
                        Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                }
                for (int i = 0; i < m_entries.Count; i++) m_jobs[i] = m_entries[i];
                EnsureSamples();
                Scheduled = true;
                return new Build { Entries = m_jobs, Samples = m_samples,
                    Commands = commands, Points = points, Query = q }.Schedule(m_entries.Count, 4);
            }
            foreach (Entry e in m_entries) Write(e, m_samples, commands, points, q);
            return default;
        }

        // The owning RayJobs.Submit completes all dependencies before
        // returning. No plan or native buffer survives an outstanding job.
        internal void Dispose()
        {
            Clear();
            m_commands = default; m_points = default;
            if (m_jobs.IsCreated) m_jobs.Dispose();
            if (m_samples.IsCreated) m_samples.Dispose();
        }
    }
}
