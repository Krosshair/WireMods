using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace WiresAcoustics
{
    // Where each sound is relative to your head (the HRTF) and how far (distance fade, air, wind): read
    // from a snapshot of source positions, with direction and Doppler math on a worker job.
    // The main thread copies the direction into the filters every frame, the rest 4 times a second.
    //
    // The list of sounds changes in place: a sound starting or ending is one add or one swap-remove,
    // applied between jobs (sounds start and end many times a second, so the list is never rebuilt).
    internal static class Directions
    {
        private static NativeArray<Vector3> s_dirs; // source world position
        private static NativeArray<Vector4> s_ears; // direction from the sound to your character's head, distance
        private static readonly List<AcousticFilter> List = new List<AcousticFilter>(256);
        private static readonly List<AcousticFilter> Changed = new List<AcousticFilter>(64);
        private static JobHandle s_job;
        private static bool s_pending;
        private const float SlowEvery = .25f;
        private static float s_slowNext;
        private static Vector3 s_jobEar; // your head when the job was scheduled: the sounds' positions are worked back from it

        private static NativeArray<Vector2> s_dop; // per sound: last distance (-1: none yet), smoothed speed away from you (Doppler)
        private static Vector3 s_lastEar;
        private static float s_lastAt = -1f;

        private static Vector3 s_cameraPosition;
        private static Quaternion s_cameraInverse;
        private static ulong s_cameraEpoch;
        private static bool s_cameraKnown;
        internal struct PoseCache
        {
            internal ulong Epoch;
            internal Vector3 Source, Heard, Local;
            internal float Distance;
            internal bool HasLocal;
        }

        // Reuse only results of the ORIGINAL Unity arithmetic, never
        // approximately equal poses. No changed timing or angular threshold.
        private static unsafe bool Same(Vector3 a, Vector3 b) =>
            *(int*)&a.x == *(int*)&b.x && *(int*)&a.y == *(int*)&b.y &&
            *(int*)&a.z == *(int*)&b.z;
        private static unsafe bool Same(Quaternion a, Quaternion b) =>
            *(int*)&a.x == *(int*)&b.x && *(int*)&a.y == *(int*)&b.y &&
            *(int*)&a.z == *(int*)&b.z && *(int*)&a.w == *(int*)&b.w;

        private static bool CameraUnchanged(Vector3 p, Quaternion q)
        {
            if (s_cameraKnown && Same(s_cameraPosition,p) && Same(s_cameraInverse,q)) return true;
            s_cameraPosition=p; s_cameraInverse=q;
            s_cameraKnown=true; ++s_cameraEpoch;
            return false;
        }

        private static Vector3 LocalDirection(Vector3 source, float distance, Vector3 heard,
                                               Vector3 lp, Quaternion inv)
        {
            Vector3 toHeard = heard - lp;
            return heard != Vector3.zero && toHeard.sqrMagnitude > 1e-4f ? inv * toHeard.normalized :
                distance > .01f ? inv * (source / distance) : Vector3.forward;
        }

        private struct Job : IJobParallelFor
        {
            public Vector3 Ear;
            public float Dt, Response; // common Doppler smoothing for this job
            [ReadOnly] public NativeArray<Vector3> Dirs;
            public NativeArray<Vector4> Ears;
            public NativeArray<Vector2> Dop;

            public void Execute(int i)
            {
                Vector3 p = Dirs[i];
                // Store the source's actual world position. Applying the
                // previous frame's camera rotation here would make direct
                // and routed sounds use different temporal reference frames.
                // The main thread transforms it against the CURRENT camera.
                Vector3 e = Ear - p;
                float me = e.magnitude;
                Vector3 toEar = me > .01f ? e / me : Vector3.up;
                Ears[i] = new Vector4(toEar.x, toEar.y, toEar.z, me);
                // Doppler: how fast it's moving away from your head, smoothed over a few frames
                Vector2 dp = Dop[i];
                if (dp.x >= 0f && Dt > 1e-4f)
                {
                    float v = Mathf.Clamp((me - dp.x) / Dt, -Doppler.MaxSpeed, Doppler.MaxSpeed);
                    // At 60 Hz this matches the earlier .2 smoothing factor, but
                    // now its time constant is independent of frame rate.
                    dp.y += (v - dp.y) * Response;
                }
                dp.x = me;
                Dop[i] = dp;
            }
        }

        // From the filter, whenever it may need tracking or no longer does (applied at the next Step).
        internal static void Want(AcousticFilter f)
        {
            if (f.Queued || (f.Slot < 0 && !f.Tracked)) return;
            f.Queued = true;
            Changed.Add(f);
        }

        // Every frame, from the game's audio update.
        internal static void Step(Transform listener)
        {
            AnalyticWorker.CompleteReady();
            if (s_pending)
            {
                // If physics or
                // other workers are busy, keep the previous spatial state
                // instead of forcing a main-thread job completion stall.
                if (!s_job.IsCompleted) return;
                s_job.Complete();
                s_pending = false;
                Vector3 lp = listener.position;
                Quaternion inv = Quaternion.Inverse(listener.rotation);
                bool sameCamera = CameraUnchanged(lp, inv);
                // Wind carries sound: downwind of a sound it reaches further, upwind less (the wind
                // bends it down toward you or up over you). Grows with distance: nothing up close.
                // Only the direction (the camera turns every frame) needs every frame; the rest changes
                // slowly and glides in the filter anyway, so it's worked out 4 times a second. How far
                // and how loud are from your character's head (Hearing), the direction from the camera.
                float now = Time.time;
                bool slow = now >= s_slowNext;
                if (slow) s_slowNext = now + SlowEvery;
                Vector3 wind = Vector3.zero;
                if (slow && EnvMan.instance != null) wind = EnvMan.instance.GetWindDir() * EnvMan.instance.GetWindIntensity();
                bool real = Plugin.RealDistance.Value, doppler = real && Plugin.DopplerOn.Value;
                if (slow) Climate.Step();
                // the temperature bends sound like a wind from every side would
                float thermal = real ? Climate.ThermalWind : 0f;
                bool carry = slow && (Plugin.Wind.Value || thermal != 0f);
                if (!Plugin.Wind.Value) wind = Vector3.zero;
                float exposure = carry && Plugin.Occlusion.Value ? Ambience.WindExposure : 1f;
                float hr = Room.GroundReceiverHeight, porous = Room.GroundPorous, softness = Room.GroundSoftness;
                GroundTerms receiver = slow && real && !(porous <= .01f) ? GroundTerms.At(hr) : default;
                for (int i = 0; i < List.Count; i++)
                {
                    AcousticFilter f = List[i];
                    if (f == null) continue;
                    Vector4 er = s_ears[i];
                    f.LastDist = er.w;
                    f.Doppler = f.Placed && doppler ? Doppler.Speed / (Doppler.Speed + s_dop[i].y) : 1f;
                    if (f.Kind == AcousticFilter.Kinds.Other && !f.NativePitchDriven && (f.Doppler != 1f || f.OtherPitchKnown)) Doppler.ApplyOther(f);
                    Vector3 worldSource = s_dirs[i];
                    if (slow && f.Placed)
                    {
                        float carryDb = carry ? WindCarryDb(12f * Vector3.Dot(wind,
                            new Vector3(er.x, er.y, er.z)) + thermal, er.w, exposure, softness, hr, true) : 0f;
                        f.DistanceGain = f.PastRange(er.w) * (carryDb == 0f ? 1f : Mathf.Pow(10f, carryDb / 20f));
                        f.SetAir(Plugin.Air.Value ? Climate.PathLength(er.w, !f.Walls.Near) : er.w);
                        Ground(f, worldSource, real, hr, porous, receiver);
                    }
                    // a playing loop: its wall check again if you or it moved, or a building changed
                    if (f.Active && (f.WatchLoop || f.AnalyticActive))
                    {
                        Vector3 physicalSource = s_jobEar - new Vector3(er.x, er.y, er.z) * er.w;
                        if (f.WatchLoop)
                        {
                            if (f.EdgeModelValid && f.EdgeCanOverride)
                                ContinuousEdges.Evaluate(f, Hearing.At, physicalSource);
                            if (Occlusion.LoopDue(f, now))
                                Occlusion.WatchLoop(f, physicalSource, Hearing.At, now);
                        }
                        // This also covers moving, longer one-shot effects.
                        if (f.AnalyticActive)
                            AnalyticWorker.Request(f, Hearing.At, physicalSource);
                    }
                    // Keep the worker's distance and Doppler history even
                    // while stopped. A new ZSFX start sets its direction before
                    // playback, so an inactive one needs no direction publish.
                    if (!f.Hrtf) continue;
                    bool publish = f.Kind != AcousticFilter.Kinds.Ambient && !(f.Dormant && !f.Active);
                    bool width = f.Placed && (f.Kind == AcousticFilter.Kinds.Sfx ||
                        f.Kind == AcousticFilter.Kinds.Other || f.Kind == AcousticFilter.Kinds.Voice);
                    if (!width && !publish) continue;
                    Vector3 direction = worldSource - lp;
                    ref PoseCache cache = ref f.DirectionPose;
                    bool sameSource = sameCamera && cache.Epoch == s_cameraEpoch &&
                                      Same(cache.Source, worldSource);
                    float currentDist = sameSource ? cache.Distance : direction.magnitude;
                    // During camera motion don't populate or read the cache.
                    if (sameCamera && !sameSource)
                    {
                        cache.Epoch = s_cameraEpoch;
                        cache.Source = worldSource;
                        cache.Distance = currentDist;
                        cache.HasLocal = false;
                    }
                    if (width)
                    {
                        float physicalWidth = !f.LocalizedEvent && f.AreaRadius > 0f
                            ? Area.WidthAt(f.AreaRadius, currentDist) : 0f;
                        f.Width = Mathf.Max(f.BaseWidth, Mathf.Max(physicalWidth, Mathf.Max(f.RouteSpread, f.Around)));
                    }
                    if (publish)
                    {
                        Vector3 heard = f.Routed ? f.RoutePoint : Vector3.zero;
                        Vector3 local;
                        if (sameSource && cache.HasLocal && Same(cache.Heard, heard)) local = cache.Local;
                        else
                        {
                            local = LocalDirection(direction, currentDist, heard, lp, inv);
                            if (sameCamera)
                            {
                                cache.Heard = heard; cache.Local = local; cache.HasLocal = true;
                            }
                        }
                        // Another subsystem can have published a different
                        // direction since our last step; keep the setter.
                        f.SetDirection(local);
                    }
                }
                AnalyticWorker.Submit();
            }
            Apply();
            if (List.Count == 0) return;
            s_jobEar = Hearing.At;
            float t = Time.time;
            // a jump of your head (a teleport, a portal): no speed from it
            float dt = s_lastAt >= 0f && (Hearing.At - s_lastEar).sqrMagnitude < Doppler.Jump * Doppler.Jump ? t - s_lastAt : 0f;
            s_lastEar = Hearing.At; s_lastAt = t;
            // Read positions before scheduling; a live TransformAccessArray read
            // fences writes and destruction of tracked objects in Unity, even
            // when the job is marked read-only.
            for (int i = 0; i < List.Count; i++)
            {
                AcousticFilter f = List[i];
                s_dirs[i] = f != null ? f.DirectionTransform.position : default;
            }
            s_job = new Job { Ear = Hearing.At, Dt = dt,
                              Response = dt > 1e-4f ? 1f - Mathf.Exp(-dt / .07469f) : 0f,
                              Dirs = s_dirs, Ears = s_ears, Dop = s_dop }.Schedule(List.Count, 16);
            JobHandle.ScheduleBatchedJobs();
            s_pending = true;
        }

        // The 0.6.0 +3/-10 fixed caps are replaced with ground/height/
        // distance/wind-dependent FHWA measurements (WindPropagation).
        // Room exposure still attenuates the wind effect while sheltered.
        // All per-source work remains inside the existing 4 Hz spatial pass.
        internal static float WindCarryDb(float speed, float distance,
            float exposure, float groundSoftness, float receiverHeight, bool windEnabled)
        {
            return windEnabled ? WindPropagation.Correction(speed, distance,
                exposure, groundSoftness, receiverHeight) : 0f;
        }

        // The ground between a sound and you (ISO 9613-2, table 3): over porous ground the wave
        // bouncing off it cancels part of the direct one at 250 to 500 Hz, more the farther and the
        // lower the two are (6 to 8 dB at 30 m over grass). Heard against how it is at the sound's
        // full-volume distance, where the game set its level, so hard ground changes nothing and
        // nothing changes near a sound. The ground is taken as flat at the height under you, of the
        // kind round you (Room). Fitted as one dip (a peaking filter, Q 0.7: on average within
        // 0.7 dB of the table's bands, at most 3.4; ISO itself states 3 dB).
        private static readonly float[] GroundBandLogs = { Mathf.Log(125f), Mathf.Log(250f), Mathf.Log(500f), Mathf.Log(1000f) };
        private static readonly float[] s_ground = new float[4], s_groundNear = new float[4];

        private static void Ground(AcousticFilter f, Vector3 source, bool real, float hr, float G, GroundTerms receiver)
        {
            if (!real || G <= .01f || f.Source == null) { f.GroundDipDb = 0f; return; }
            float hs = Mathf.Max(0f, source.y - (Hearing.At.y - hr));
            Vector3 flat = source - Hearing.At; flat.y = 0f;
            float dp = flat.magnitude, near = Mathf.Max(1f, f.Source.minDistance);
            if (dp <= near) { f.GroundDipDb = 0f; return; }
            GroundTables(hs == hr ? receiver : GroundTerms.At(hs), receiver, dp, near, G, s_ground, s_groundNear);
            // the band dips against near the sound; centre where they're deepest
            float deepest = 0f, weight = 0f, logSum = 0f;
            for (int i = 0; i < 4; i++)
            {
                float dip = s_ground[i] - s_groundNear[i];
                if (dip <= 0f) continue;
                if (dip > deepest) deepest = dip;
                weight += dip * dip;
                logSum += dip * dip * GroundBandLogs[i];
            }
            f.GroundDipDb = deepest;
            if (weight > 0f) f.GroundDipHz = Mathf.Exp(logSum / weight);
        }

        // As + Ar at 125, 250, 500 and 1000 Hz (dB); the middle region only touches hard ground and
        // the bands above 1 kHz are the same at every distance.
        private struct GroundTerms
        {
            internal float A, B, C, D, E;
            internal static GroundTerms At(float h)
            {
                float h2 = h * h, e09 = Mathf.Exp(-.09f * h2);
                return new GroundTerms {
                    A = 3f * Mathf.Exp(-.12f * (h - 5f) * (h - 5f)),
                    B = 5.7f * e09, C = 8.6f * e09,
                    D = 14f * Mathf.Exp(-.46f * h2), E = 5f * Mathf.Exp(-.9f * h2)
                };
            }
        }

        private static void GroundTables(GroundTerms emitter, GroundTerms receiver,
            float dp, float reference, float G, float[] o, float[] nearO)
        {
            for (int i = 0; i < 4; i++) o[i] = nearO[i] = 0f;
            float far = 1f - Mathf.Exp(-dp / 50f), near = 1f - Mathf.Exp(-reference / 50f);
            float farDecay = 1f - Mathf.Exp(-2.8e-6f * dp * dp);
            float nearDecay = 1f - Mathf.Exp(-2.8e-6f * reference * reference);
            for (int side = 0; side < 2; side++)
            {
                GroundTerms h = side == 0 ? emitter : receiver;
                o[0] += G * (1.5f + h.A * far + h.B * farDecay);
                o[1] += G * (1.5f + h.C * far);
                o[2] += G * (1.5f + h.D * far);
                o[3] += G * (1.5f + h.E * far);
                nearO[0] += G * (1.5f + h.A * near + h.B * nearDecay);
                nearO[1] += G * (1.5f + h.C * near);
                nearO[2] += G * (1.5f + h.D * near);
                nearO[3] += G * (1.5f + h.E * near);
            }
        }

        private static void Apply()
        {
            if (Changed.Count == 0) return;
            int needed = List.Count;
            foreach (AcousticFilter f in Changed)
                if (!ReferenceEquals(f, null) && f.Tracked && f.Slot < 0) needed++;
            if (needed > 0)
            {
                Grow(needed);
                if (List.Capacity < needed) List.Capacity = Mathf.NextPowerOfTwo(needed);
            }
            foreach (AcousticFilter f in Changed)
            {
                if (ReferenceEquals(f, null)) continue;
                f.Queued = false;
                bool want = f != null && f.Tracked;
                if (want && f.Slot < 0)
                {
                    f.Slot = List.Count;
                    List.Add(f);
                    s_dop[f.Slot] = new Vector2(-1f, 0f); // no speed till it has a distance
                }
                else if (!want && f.Slot >= 0)
                {
                    int i = f.Slot, last = List.Count - 1;
                    AcousticFilter moved = List[last];
                    List[i] = moved;
                    if (!ReferenceEquals(moved, null)) moved.Slot = i;
                    s_dop[i] = s_dop[last]; // its Doppler state moves with it
                    List.RemoveAt(last);
                    f.Slot = -1;
                    f.Doppler = 1f;
                }
            }
            Changed.Clear();
        }

        private static void Grow(int count)
        {
            if (s_dirs.IsCreated && s_dirs.Length >= count) return;
            int cap = Mathf.NextPowerOfTwo(Mathf.Max(256, count));
            var dop = new NativeArray<Vector2>(cap, Allocator.Persistent);
            if (s_dop.IsCreated) { NativeArray<Vector2>.Copy(s_dop, dop, s_dop.Length); s_dop.Dispose(); }
            s_dop = dop;
            if (s_dirs.IsCreated) { s_dirs.Dispose(); s_ears.Dispose(); }
            s_dirs = new NativeArray<Vector3>(cap, Allocator.Persistent);
            s_ears = new NativeArray<Vector4>(cap, Allocator.Persistent);
        }

        // The mod switched off: no jobs, but sounds coming and going still update the list.
        internal static void Idle()
        {
            Flush();
            Apply();
        }

        // Pending directions dropped (HRTF switched off).
        internal static void Flush()
        {
            if (s_pending) { s_job.Complete(); s_pending = false; }
            AnalyticWorker.Flush();
        }

        internal static void Shutdown()
        {
            Flush();
            foreach (AcousticFilter f in List) if (!ReferenceEquals(f, null)) f.Slot = -1;
            foreach (AcousticFilter f in Changed) if (!ReferenceEquals(f, null)) f.Queued = false;
            List.Clear();
            Changed.Clear();
            if (s_dirs.IsCreated) { s_dirs.Dispose(); s_ears.Dispose(); }
            if (s_dop.IsCreated) s_dop.Dispose();
        }
    }
}
