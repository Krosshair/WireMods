using System;
using System.Threading;
using UnityEngine;

namespace WiresAcoustics
{
    // Pure, single-wall analytic visibility runs on a .NET worker. Only the
    // main thread reads Unity objects, captures transforms, and updates filters.
    // Work is submitted by the existing Directions update; no new frame hook,
    // polling timer, per-source task or gameplay-thread wait is introduced.
    internal static class AnalyticWorker
    {
        private struct Input
        {
            internal AnalyticOcclusion.Snapshot Space;
            internal Vector3 Size, Scale, Listener, Source;
            internal float Radius, WallLow, WallMid, WallTop, Strength;
        }
        private struct Meta
        {
            internal AcousticFilter Filter;
            internal BoxCollider Box;
            internal Vector3 Listener, Source, BoundSource;
            internal int Generation;
            internal float WallLow, WallMid, WallTop, Strength;
        }
        private struct Output
        {
            internal bool Valid, Failed;
            internal float Covered, Bend, Low, High, Top;
            internal Vector3 Edge;
        }
        private static Input[] s_inputs = new Input[128];
        private static Meta[] s_meta = new Meta[128];
        private static Output[] s_outputs = new Output[128];
        private static int s_count;
        // 0 = available, 1 = running, 2 = completed. Volatile publishes
        // the worker's result array before it becomes visible to Unity.
        private static int s_state;
        private static readonly WaitCallback WorkCallback = _ => Work();
        private static bool s_initialized;

        internal static void Request(AcousticFilter f, Vector3 listener, Vector3 source)
        {
            if (Volatile.Read(ref s_state) != 0 || !AnalyticOcclusion.Ready(f)) return;
            float strength = AcousticMath.OcclusionStrength;
            if (AnalyticOcclusion.SamePose(f, listener, source, strength)) return;
            if (Occlusion.ChangedNear(f.AnalyticWorldGen, listener, source, Corners.Reach))
            {
                f.AnalyticWall = null;
                f.AnalyticActive = false;
                f.AnalyticPoseValid = false;
                return;
            }
            BoxCollider wall = f.AnalyticWall;
            if (wall == null || !wall.enabled || !wall.gameObject.activeInHierarchy)
            {
                f.AnalyticActive = false;
                f.AnalyticPoseValid = false;
                return;
            }
            SourceVolume.CenterRadius(f, source, out Vector3 center, out float radius);
            if (s_count == s_inputs.Length)
            {
                int n = s_inputs.Length * 2;
                Array.Resize(ref s_inputs, n);
                Array.Resize(ref s_meta, n);
                Array.Resize(ref s_outputs, n);
            }
            Transform t = wall.transform;
            s_inputs[s_count] = new Input
            {
                Space = new AnalyticOcclusion.Snapshot { World = t.localToWorldMatrix,
                    Inverted = t.worldToLocalMatrix, Rotation = t.rotation, Center = wall.center },
                Size = wall.size,
                Scale = t.lossyScale, Listener = listener,
                Source = center, Radius = radius,
                WallLow = f.AnalyticLow, WallMid = f.AnalyticMid, WallTop = f.AnalyticTop,
                Strength = strength
            };
            s_meta[s_count] = new Meta
            {
                Filter = f, Box = wall, Listener = listener, Source = source,
                BoundSource = f.AnalyticSource, Generation = f.AnalyticWorldGen,
                WallLow = f.AnalyticLow, WallMid = f.AnalyticMid, WallTop = f.AnalyticTop,
                Strength = strength
            };
            s_count++;
        }

        internal static void Submit()
        {
            if (s_count == 0 || Volatile.Read(ref s_state) != 0) return;
            // Initialize the immutable Fresnel table on Unity's main thread,
            // never on the audio callback or at a random worker startup.
            if (!s_initialized)
            {
                FresnelEdge.Field(0f, out _, out _);
                s_initialized = true;
            }
            Volatile.Write(ref s_state, 1);
            bool queued = false;
            try { queued = ThreadPool.QueueUserWorkItem(WorkCallback); }
            catch (NotSupportedException) { }
            if (!queued)
            {
                Volatile.Write(ref s_state, 0);
                for (int i = 0; i < s_count; i++)
                    AnalyticOcclusion.Refresh(s_meta[i].Filter,
                        s_meta[i].Listener, s_meta[i].Source);
                s_count = 0;
            }
        }

        private static void Work()
        {
            int count = s_count;
            for (int i = 0; i < count; i++)
            {
                try { s_outputs[i] = Compute(s_inputs[i]); }
                catch (Exception) { s_outputs[i] = new Output { Failed = true }; }
            }
            Volatile.Write(ref s_state, 2);
        }

        // This method reads ONLY value-type data. No Collider, Transform,
        // MonoBehaviour, AudioSource, configuration or Unity scene access.
        private static Output Compute(Input s)
        {
            Output result = new Output { Edge = s.Source, Low = 1f, High = 1f, Top = 1f };
            result.Valid = AnalyticOcclusion.Coverage(s.Space, s.Size, s.Scale, s.Listener,
                s.Source, s.Radius, out float covered, out float clearance, out float d1, out float d2,
                out Vector3 edge);
            if (!result.Valid || (d1 == 0f && d2 == 0f)) return result;
            result.Covered = covered;
            result.Edge = edge;
            AnalyticOcclusion.Transmission(covered, clearance, d1, d2, s.WallLow, s.WallMid, s.WallTop,
                s.Strength, out result.Bend, out result.Low, out result.High, out result.Top);
            return result;
        }

        internal static void CompleteReady()
        {
            if (Volatile.Read(ref s_state) != 2) return;
            for (int i = 0; i < s_count; i++)
            {
                Meta m = s_meta[i];
                AcousticFilter f = m.Filter;
                if (f == null || !f.AnalyticActive || !f.Active || !f.Placed ||
                    f.Source == null || !f.Source.isPlaying || f.AnalyticWall != m.Box ||
                    f.AnalyticWorldGen != m.Generation ||
                    // Unrelated world edits must not invalidate a cached
                    // wall solution for this source indefinitely.
                    Occlusion.ChangedNear(m.Generation, m.Listener,
                        m.Source, Corners.Reach) ||
                    f.AnalyticSource != m.BoundSource ||
                    Mathf.Abs(f.AnalyticLow - m.WallLow) > 1e-5f ||
                    Mathf.Abs(f.AnalyticMid - m.WallMid) > 1e-5f ||
                    Mathf.Abs(f.AnalyticTop - m.WallTop) > 1e-5f ||
                    Mathf.Abs(AcousticMath.OcclusionStrength - m.Strength) > 1e-5f ||
                    (Hearing.At - m.Listener).sqrMagnitude > 1f ||
                    (f.transform.position - m.Source).sqrMagnitude > 1f)
                    continue;
                Output r = s_outputs[i];
                if (r.Failed)
                {
                    // The worker has no Unity API access. If its pure
                    // calculation fails, recover using the proven synchronous
                    // path for this source only, rather than dropping audio.
                    f.AnalyticPoseValid = false;
                    AnalyticOcclusion.Refresh(f, m.Listener, m.Source);
                    continue;
                }
                if (!r.Valid)
                {
                    f.AnalyticPoseValid = false;
                    f.AnalyticActive = false;
                    continue;
                }
                f.AnalyticEdgePoint = r.Edge;
                f.AnalyticBendShare = r.Bend;
                SpectralPaths.Decode(r.Low, r.High, r.Top, out float gain, out Tone cutoff);
                AnalyticOcclusion.Apply(f, m.Listener, m.Source, m.Strength, gain, cutoff, r.Covered);
            }
            s_count = 0;
            Volatile.Write(ref s_state, 0);
        }

        // Flush is only used on an explicit mode change or shutdown, never
        // in the normal frame path. Do not reuse worker-owned arrays early.
        internal static void Flush()
        {
            while (Volatile.Read(ref s_state) == 1) Thread.Yield();
            s_count = 0;
            Volatile.Write(ref s_state, 0);
        }
    }
}
