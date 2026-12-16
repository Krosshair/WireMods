using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace WiresAcoustics
{
    // New sounds use worker raycasts consumed in the submitting update,
    // with an initial occlusion result before playback. Open-air placement
    // may require an additional pass. Travel uses the physical speed of
    // sound (Doppler.Speed), less the time already spent preparing the sound.
    // Your own sounds (nothing between your head and your body) start at once.
    internal static class Starts
    {
        private const int MaxHits = Occlusion.MaxHits;
        // Travel time has no artificial maximum.

        private struct Req
        {
            internal ZSFX Z;
            internal AudioSource Src;
            internal AcousticFilter Filter;
            internal Vector3 Eye, To;
            internal Vector3 Origin; // where the sound was when asked (To can be the point you touched instead)
            internal bool Air, Aimed;
            internal Vector3 Away; // Air: the way out from you
            internal float Asked;
            internal long AskedTicks;
            internal int First, VolumeFirst, VolumeOwner, Generation, MoveRetries, VolumeN;
        }
        private static readonly List<Req> Queue = new List<Req>(32);
        private static readonly Dictionary<(Vector3 Eye, Vector3 To), int> DirectCommands =
            new Dictionary<(Vector3, Vector3), int>();
        // Only projections that produce exactly the same world sample points
        // share volume rays. Each source still interprets its own owner.
        private static readonly Dictionary<(Vector3 Eye, Vector3 Center, Vector3 X, Vector3 Y, Vector3 Z, float Radius, int Count),
            (int First, int Owner)> VolumeCommands = new Dictionary<(Vector3, Vector3, Vector3, Vector3, Vector3, float, int), (int, int)>();
        private static NativeArray<StartRays.Entry> s_rayEntries;
        private static NativeArray<SourceVolume.Sample> s_raySamples;
        private static Req[] s_flight = new Req[32];
        private static NativeArray<Vector3> s_volumePoints;
        private static int s_flightCount;
        private static NativeArray<RaycastCommand> s_cmds;
        private static NativeArray<RaycastHit> s_hits;
        private static bool s_pending;
        private static int s_geometryRetries, s_motionRetries, s_volumeRays;
        internal static string Summary()
        {
            string report = "new-sound rechecks geometry " + s_geometryRetries +
                ", large movement " + s_motionRetries +
                ", initial volume rays " + s_volumeRays;
            s_geometryRetries = s_motionRetries = s_volumeRays = 0;
            return report;
        }
        private static readonly RaycastHit[] Down = new RaycastHit[MaxHits];

        private static ZSFX s_hold; // the sound whose start is being held (UpdateReverb inside Play)
        private static AudioSource s_holdSource;
        private static bool s_nativeDeferred;
        private static readonly HashSet<AudioSource> DirectDelayed = new HashSet<AudioSource>();

        // Valheim chooses a single nearest looping source when a prefab's
        // m_maxConcurrentSources == 0 (AudioMan.UpdateLoopingConcurrency
        // compares the loop index against zero). The losing AudioSources
        // still play but ZSFX fades their volume to zero. Each real-world
        // emitter must instead play at its own position and phase.
        private static readonly AccessTools.FieldRef<ZSFX, AudioSource> ZsfxSource =
            AccessTools.FieldRefAccess<ZSFX, AudioSource>("m_audioSource");
        private static bool IndependentWorldLoop(ZSFX z, AudioSource source = null)
        {
            if (!Plugin.Enabled.Value || z == null) return false;
            if (source == null) source = ZsfxSource(z);
            if (source == null || !source.loop || source.spatialBlend < .5f) return false;
            AcousticFilter f = z.GetComponent<AcousticFilter>();
            return WorldLoopFilter(f);
        }

        private static bool WorldLoopFilter(AcousticFilter f) =>
            f == null || !(f.Cue || f.Voice || f.WorldRandomAmbient ||
                f.Kind == AcousticFilter.Kinds.Ambient ||
                f.Kind == AcousticFilter.Kinds.Outside ||
                f.Kind == AcousticFilter.Kinds.Menu);

        private static void AllowWorldLoop(ZSFX z, AudioSource source = null)
        {
            if (IndependentWorldLoop(z, source)) z.ConcurrencyEnable();
        }

        // Patch the actual caller, not the tiny ConcurrencyDisable setter:
        // the latter can be inlined by Unity's Mono JIT and evade Harmony.
        // No additional update loop: vanilla already runs this selection
        // every 16 frames. Its 2D/ambient concurrency remains untouched.
        [HarmonyPatch(typeof(AudioMan), "UpdateLoopingConcurrency")]
        private static class KeepWorldLoopsAudible
        {
            private static void Postfix(List<ZSFX> ___m_loopingSfx)
            {
                if (!Plugin.Enabled.Value || Time.frameCount % 16 != 0 ||
                    ___m_loopingSfx == null) return;
                foreach (ZSFX z in ___m_loopingSfx) AllowWorldLoop(z);
            }
        }

        // From Occlusion.Run, inside the sound's Play: check its walls first, start it after.
        // aimed: "to" is the point of the thing you touched (Interaction), not the sound's own spot.
        internal static void Hold(ZSFX z, AudioSource src, Vector3 to, bool aimed, AcousticFilter filter)
        {
            Hold(new Req { Z = z, Src = src, Filter = filter, Eye = Hearing.At, To = to, Origin = z.transform.position, Aimed = aimed, Asked = Time.time });
        }

        // A random call: its open-air spot first (six rays down, Occlusion.InOpenAir's), then its walls.
        internal static void HoldAir(ZSFX z, AudioSource src, AcousticFilter filter)
        {
            Vector3 at = z.transform.position, away = at - Hearing.At; away.y = 0f;
            away = away.sqrMagnitude > 1e-4f ? away.normalized : Vector3.forward;
            Hold(new Req { Z = z, Src = src, Filter = filter, To = at, Origin = at, Air = true, Away = away, Asked = Time.time });
        }

        private static void Hold(Req request)
        {
            request.AskedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            NativeAudio.NoteStart(request.Src,0f,15);
            Queue.Add(request);
            s_hold = request.Z;
            s_holdSource = request.Src;
            s_nativeDeferred = false;
        }

        // Let the game choose its clip, pitch, volume and concurrency as usual.
        // A held source should only enter the mixer once, when its first rays are ready.
        // Starting it here and stopping it at Play's end made three mixer calls instead of one.
        internal static bool PlaySiteReady;

        private static void PlayPrepared(AudioSource src, ZSFX z)
        {
            if (ReferenceEquals(s_holdSource, src))
            {
                s_nativeDeferred = true;
                return;
            }
            // A new one-shot whose clip is already loaded can go straight
            // to its scheduled time. Restarts, streams, paused listeners,
            // and controller sounds keep Valheim's original play path.
            if (Plugin.Enabled.Value && Plugin.TravelTime.Value && !z.m_useVibration &&
                !z.m_playThroughController && !src.loop && src.spatialBlend >= .5f)
            {
                float delay = DelayFor(z, null, 0f);
                if (delay >= .001f && src.isActiveAndEnabled && !src.isPlaying && !AudioListener.pause)
                {
                    AudioClip clip = src.clip;
                    if (clip != null && clip.loadState == AudioDataLoadState.Loaded &&
                        clip.loadType != AudioClipLoadType.Streaming)
                    {
                        EmitterPool.PlayDelayed(src, delay);
                        RememberTravel(z.transform, src, delay);
                        DirectDelayed.Add(src);
                        return;
                    }
                }
            }
            EmitterPool.Play(src);
        }

        // At the end of Play: unheld one-offs still get their usual travel time.
        [HarmonyPatch(typeof(ZSFX), nameof(ZSFX.Play))]
        private static class PlayEnd
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = new List<CodeInstruction>(instructions);
                MethodInfo play = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.Play), System.Type.EmptyTypes);
                int count = 0;
                foreach (CodeInstruction ins in code)
                    if (ins.Calls(play)) count++;
                // If another version or mod changes the call, keep the old stop-and-resume path.
                PlaySiteReady = false;
                if (count != 1) return code;
                MethodInfo prepared = AccessTools.Method(typeof(Starts), nameof(PlayPrepared));
                for (int i = 0; i < code.Count; i++)
                {
                    CodeInstruction ins = code[i];
                    if (!ins.Calls(play)) continue;
                    if (ins.blocks.Count != 0) return code;
                    var owner = new CodeInstruction(OpCodes.Ldarg_0);
                    owner.labels.AddRange(ins.labels);
                    ins.labels.Clear();
                    ins.opcode = OpCodes.Call;
                    ins.operand = prepared;
                    code.Insert(i, owner);
                    PlaySiteReady = true;
                    break;
                }
                return code;
            }

            private static void Postfix(ZSFX __instance, AudioSource ___m_audioSource)
            {
                AudioSource src = ___m_audioSource;
                if (src == null) return;
                // Undo initial suppression from AudioMan.RegisterLoopingSound
                // before the loop begins (the periodic selection also keeps
                // all positional emitters enabled thereafter).
                AllowWorldLoop(__instance, src);
                bool alreadyDelayed = DirectDelayed.Remove(src);
                if (ReferenceEquals(s_hold, __instance))
                {
                    bool deferred = s_nativeDeferred;
                    s_hold = null;
                    s_holdSource = null;
                    s_nativeDeferred = false;
                    if (!deferred) src.Stop();
                    return;
                }
                if (alreadyDelayed || !Plugin.Enabled.Value || !src.isPlaying) return;
                Travel(__instance, src, 0f);
            }

            private static void Finalizer(System.Exception __exception, AudioSource ___m_audioSource)
            {
                if (__exception != null && !ReferenceEquals(___m_audioSource, null))
                    DirectDelayed.Remove(___m_audioSource);
            }
        }

        // Give every independently playing world loop a different sample
        // starting position. This avoids synchronized, repeated recordings;
        // it does NOT replace the separate vanilla concurrency fix above.
        // Apply to normal and deferred Play paths.
        private static void RandomizeLoop(ZSFX z, AudioSource src, AcousticFilter existing)
        {
            if (!Plugin.RandomLoopPhase.Value || !src.loop || src.spatialBlend < .5f) return;
            AudioClip clip = src.clip;
            if (clip == null || clip.length < .75f) return;
            int samples = clip.samples;
            if (samples < 64) return;
            AcousticFilter f = existing != null ? existing : z.GetComponent<AcousticFilter>();
            if (!WorldLoopFilter(f)) return;
            src.timeSamples = UnityEngine.Random.Range(0, samples);
        }

        private static readonly System.Random NativePhase = new System.Random();

        // Native play-on-awake loops do not enter ZSFX.Play. At the new
        // instance's Start the native voice already exists, including virtual
        // voices. Set its phase once; do not stop, replay, or share emitters.
        internal static void RandomizeNativeLoop(AudioSource src)
        {
            if (!Plugin.Enabled.Value || !Plugin.RandomLoopPhase.Value || src == null ||
                !src.playOnAwake || !src.loop || !src.isPlaying || src.spatialBlend < .5f) return;
            AudioClip clip = src.clip;
            if (clip == null || clip.length < .75f || clip.loadState != AudioDataLoadState.Loaded ||
                clip.loadType == AudioClipLoadType.Streaming) return;
            int samples = clip.samples;
            if (samples >= 64) src.timeSamples = NativePhase.Next(samples);
        }

        // Held back by its distance from your character's head, less what it already waited.
        private static void Travel(ZSFX z, AudioSource src, float waited, AcousticFilter existing = null)
        {
            // Unity warns when a deferred sound is played after its owner
            // was disabled while its propagation job was in flight.
            if (src == null || !src.isActiveAndEnabled || z == null) return;
            if (src.loop)
            {
                if (!src.isPlaying) EmitterPool.Play(src);
                RandomizeLoop(z, src, existing);
                return;
            }
            if (src.spatialBlend < .5f) { if (!src.isPlaying) EmitterPool.Play(src); return; }
            float delay = DelayFor(z, existing, waited);
            if (delay < .001f) { if (!src.isPlaying) EmitterPool.Play(src); return; } // under a millisecond: now
            if (src.isPlaying) src.Stop();
            EmitterPool.PlayDelayed(src, delay);
            RememberTravel(z.transform, src, delay);
        }

        // Only natural timer expiry is deferred. Do not retain effects across
        // explicit destruction, disabling, network removal or world shutdown.
        private sealed class Arrival
        {
            internal AudioSource Source;
            internal AudioClip Clip;
            internal double Deadline;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TimedDestruction, List<Arrival>> Arrivals =
            new System.Runtime.CompilerServices.ConditionalWeakTable<TimedDestruction, List<Arrival>>();

        private static void RememberTravel(Transform origin, AudioSource source, float delay)
        {
            if (source == null || source.clip == null || source.loop ||
                !(delay > 0f) || float.IsInfinity(delay)) return;
            var timer = origin.GetComponentInParent<TimedDestruction>();
            if (timer == null) return;
            var entries = Arrivals.GetOrCreateValue(timer);
            double deadline = AudioSettings.dspTime + delay;
            for (int i = 0; i < entries.Count; i++)
                if (ReferenceEquals(entries[i].Source, source))
                {
                    entries[i].Clip = source.clip;
                    entries[i].Deadline = deadline;
                    return;
                }
            entries.Add(new Arrival { Source = source, Clip = source.clip, Deadline = deadline });
        }

        [HarmonyPatch(typeof(TimedDestruction), "DestroyNow")]
        private static class FinishDelayedSound
        {
            private static bool Prefix(TimedDestruction __instance)
            {
                if (!Arrivals.TryGetValue(__instance, out var entries)) return true;
                double clock = AudioSettings.dspTime;
                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    var a = entries[i];
                    var src = a.Source;
                    if (src == null || !src.isActiveAndEnabled || src.loop ||
                        src.clip != a.Clip || !src.transform.IsChildOf(__instance.transform) ||
                        (clock >= a.Deadline && !src.isPlaying))
                        entries.RemoveAt(i);
                }
                if (entries.Count != 0) return false;
                Arrivals.Remove(__instance);
                return true;
            }
        }

        private static float DelayFor(ZSFX z, AcousticFilter existing, float waited)
        {
            if (!Plugin.TravelTime.Value) return 0f;
            AcousticFilter f = existing != null ? existing : z.GetComponent<AcousticFilter>();
            return f != null && f.Cue ? 0f :
                (z.transform.position - Hearing.At).magnitude / Doppler.Speed - waited;
        }

        // Consume completed start checks. Schedule also calls Step directly
        // after the physics batch completes, allowing same-update playback.
        internal static void Step()
        {
            if (!s_pending) return;
            s_pending = false;
            float now = Time.time;
            Occlusion.BeginStartRidges();
            try { ResumeReady(now); }
            finally { Occlusion.EndStartRidges(); Occlusion.Own = null; }
        }

        // A completed worker batch can be consumed in the submitting frame.
        // Use the physical elapsed time for travel, not the quantized frame clock.
        // Paused audio uses the game clock.
        private static float Waited(in Req r, float now)
        {
            if (r.AskedTicks == 0L || AudioListener.pause)
                return now - r.Asked;
            return (float)((System.Diagnostics.Stopwatch.GetTimestamp() - r.AskedTicks) /
                (double)System.Diagnostics.Stopwatch.Frequency);
        }

        private static void ResumeReady(float now)
        {
            for (int i = 0; i < s_flightCount; i++)
            {
                Req r = s_flight[i];
                s_flight[i].Z = null; s_flight[i].Src = null; s_flight[i].Filter = null;
                if (r.Z == null || r.Src == null) continue;
                // A wall can be placed, a door closed or the source moved
                // while the initial sound rays are executing. Do not start
                // audio using a geometry result from the old world state.
                Vector3 current = r.Z.transform.position;
                bool geometryChanged = r.Generation != Occlusion.WorldGen &&
                    Occlusion.ChangedNear(r.Generation,
                        r.Air ? r.To : r.Eye, r.To,
                        Corners.Reach + Occlusion.SameWall);
                bool listenerMoved = !r.Air &&
                    (r.Eye - Hearing.At).sqrMagnitude > .25f * .25f;
                bool sourceMoved = !r.Air &&
                    (r.Origin - current).sqrMagnitude > .25f * .25f;
                // Allow one extra check for rapid movement, then start it:
                // perpetual movement must never starve a moving sound.
                if (geometryChanged || ((listenerMoved || sourceMoved) && r.MoveRetries < 1))
                {
                    if (geometryChanged) s_geometryRetries++;
                    else { s_motionRetries++; r.MoveRetries++; }
                    r.Eye = Hearing.At;
                    r.Origin = current;
                    if (!r.Aimed) r.To = current;
                    Queue.Add(r); // resubmitted with the current scene, still silent
                    continue;
                }
                if (r.Air)
                {
                    PlaceInOpenAir(r);
                    if (!Plugin.Occlusion.Value) { AcousticFilter ready = Occlusion.Resume(r.Z, r.Src, 0f, Occlusion.Block.Clear, r.Filter); Travel(r.Z, r.Src, Waited(r, now), ready); continue; }
                    // its walls from the new spot, next
                    r.Air = false;
                    r.To = r.Origin = r.Z.transform.position;
                    r.Eye = Hearing.At;
                    Queue.Add(r);
                    continue;
                }
                AcousticFilter f = r.Filter != null ? r.Filter : r.Z.GetComponent<AcousticFilter>();
                Occlusion.Block block = Occlusion.Block.Clear;
                float occ, gain, coverage;
                Tone cutoff;
                if (ClearStart(r))
                {
                    // All submitted rays returned no collider. The clear
                    // block has unit energy in both bands; retain the exact
                    // original floating-point averaging for volume samples.
                    occ = coverage = 0f;
                    if (r.VolumeN == 0) { gain = 1f; cutoff = 22000f; }
                    else
                    {
                        float energy = (r.VolumeN + 1f) * (1f / (r.VolumeN + 1f));
                        SpectralPaths.Decode(energy, energy, energy, out gain, out cutoff);
                    }
                }
                else
                {
                    Occlusion.Own = f != null && f.ShapeRoot != null ? f.ShapeRoot.root : null;
                    occ = Batch.DirectWalls(s_cmds, s_hits, r.First, r.To,
                        ref block, out gain, out cutoff, out coverage);
                    if (r.VolumeN > 0)
                        Batch.AccumulateVolume(s_cmds, s_hits, s_volumePoints,
                            r.VolumeFirst, r.VolumeOwner * SourceVolume.MaxSamples, r.VolumeN,
                            ref block, ref occ, ref gain, ref cutoff, ref coverage, true);
                }
                Occlusion.Own = null;
                if (f != null) f.LastVolumeSamples = r.VolumeN;
                f = Occlusion.Resume(r.Z, r.Src, occ, block,
                                 gain, cutoff, coverage, f);
                // First-play sources use the same continuous wall coverage
                // as playing loops, rather than switching on the first
                // follow-up propagation batch. No additional scene casts.
                if (block.Walls <= 1 && !block.Terrain &&
                    block.Soft <= 0f && block.FirstBox != null)
                {
                    if (f != null)
                    {
                        AnalyticOcclusion.Bind(f,
                            block.FirstBox.C as BoxCollider, block.FirstBox, r.To);
                        if (AnalyticOcclusion.Evaluate(f, r.Eye, r.To,
                            out float firstGain, out Tone firstCut,
                            out float firstCovered))
                        {
                            f.AnalyticActive = true;
                            f.AnalyticIndirectGain = 0f;
                            f.LastCoverage = firstCovered;
                            f.LastOcc = firstCovered;
                            f.AcousticPath = "start/analytic-box";
                            AnalyticOcclusion.Route(f, r.To);
                            f.Set(firstGain, firstCut, true);
                        }
                    }
                }
                Travel(r.Z, r.Src, Waited(r, now), f);
            }
            s_flightCount = 0;
        }

        // Unity writes an empty first collider ID for a ray with no hits.
        // Every requested sample is still cast; avoid interpreting empty arrays.
        private static bool ClearStart(in Req r)
        {
            for (int i = 0; i < 3; i++)
                if (s_hits[(r.First + i) * MaxHits].colliderInstanceID != 0) return false;
            for (int i = 0; i < r.VolumeN; i++)
                if (s_hits[(r.VolumeFirst + i) * MaxHits].colliderInstanceID != 0) return false;
            return true;
        }

        // Every frame from the game's audio update, last: this frame's new sounds' rays to the workers.
        internal static void Schedule()
        {
            if (s_pending || Queue.Count == 0) return;
            // Destroyed objects cannot be resumed. Compact once before
            // sizing commands rather than sending abandoned casts to PhysX.
            int live = 0;
            for (int i = 0; i < Queue.Count; i++)
            {
                Req r = Queue[i];
                if (r.Z == null || r.Src == null) continue;
                if (live != i) Queue[live] = r;
                live++;
            }
            if (live < Queue.Count) Queue.RemoveRange(live, Queue.Count - live);
            if (live == 0) return;
            long buildCost = Cost.Start();
            int n = live, c = 0;
            EnsureRayEntries(n);
            DirectCommands.Clear();
            VolumeCommands.Clear();
            int volumeLimit = Plugin.Occlusion.Value ? Plugin.VolumetricRays.Value : 0;
            int generation = Occlusion.WorldGen;
            for (int i = 0; i < n; i++)
            {
                Req r = Queue[i];
                r.First = c;
                r.Generation = generation;
                r.VolumeN = 0;
                r.VolumeOwner = i;
                var e = new StartRays.Entry { Eye = r.Eye, To = r.To, Away = r.Away, Air = r.Air, First = c };
                if (r.Air) c += 6;
                else
                {
                    if (DirectCommands.TryGetValue((r.Eye, r.To), out int first))
                        r.First = first;
                    else
                    {
                        DirectCommands.Add((r.Eye, r.To), c);
                        e.BuildDirect = true;
                        c += 3;
                    }
                    e.First = r.First;
                    if (volumeLimit > 0)
                    {
                        AcousticFilter f = r.Filter != null ? r.Filter : r.Z.GetComponent<AcousticFilter>();
                        r.Filter = f;
                        r.VolumeN = SourceVolume.Count(f, r.Eye, r.To, volumeLimit, out e.Projection);
                    }
                    r.VolumeFirst = c;
                    if (r.VolumeN > 0)
                    {
                        var p = e.Projection;
                        var key = SourceVolume.Key(r.Eye, in p, r.VolumeN);
                        if (VolumeCommands.TryGetValue(key, out var previous))
                        {
                            r.VolumeFirst = previous.First;
                            r.VolumeOwner = previous.Owner;
                        }
                        else
                        {
                            VolumeCommands.Add(key, (c, i));
                            e.VolumeFirst = c;
                            e.VolumeN = r.VolumeN;
                            c += r.VolumeN;
                            s_volumeRays += r.VolumeN;
                        }
                    }
                }
                s_rayEntries[i] = e;
                s_flight[i] = r;
            }
            RayJobs.Ensure(ref s_cmds, ref s_hits, c, MaxHits);
            var build = new StartRays { Entries = s_rayEntries, Samples = s_raySamples,
                Commands = s_cmds, Points = s_volumePoints, Query = RayJobs.Query(Room.Mask) };
            // The crossover measured in Unity was 16 mixed sources / 154
            // rays. Small batches avoid another job; bursts build on workers.
            var commands = s_cmds.GetSubArray(0, c);
            var hits = s_hits.GetSubArray(0, c * MaxHits);
            JobHandle prepared = default;
            if (n >= 16 && c >= 154) prepared = build.Schedule(n, 4);
            else for (int i = 0; i < n; i++) build.Execute(i);
            s_flightCount = n;
            Queue.Clear();
            Cost.Add(ref Cost.RayBuild, buildCost);
            RayJobs.Submit(commands, hits, 4, MaxHits, prepared);
            s_pending = true;
            // RayJobs.Submit already completed every dependency and physics ray.
            // No second frame fence is needed. Retry/air-placement requests still
            // enter Queue and will be scheduled by the next normal update.
            Step();
        }

        private static void EnsureRayEntries(int n)
        {
            if (!s_raySamples.IsCreated)
            {
                s_raySamples = new NativeArray<SourceVolume.Sample>(SourceVolume.MaxSamples, Allocator.Persistent);
                for (int i = 0; i < s_raySamples.Length; i++) s_raySamples[i] = SourceVolume.SampleAt(i);
            }
            if (s_rayEntries.IsCreated && s_rayEntries.Length >= n) return;
            int size = Mathf.NextPowerOfTwo(Mathf.Max(32, n));
            if (s_rayEntries.IsCreated) { s_rayEntries.Dispose(); s_volumePoints.Dispose(); }
            s_rayEntries = new NativeArray<StartRays.Entry>(size, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            s_volumePoints = new NativeArray<Vector3>(size * SourceVolume.MaxSamples, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            if (s_flight.Length < size) System.Array.Resize(ref s_flight, size);
        }

        // Occlusion.InOpenAir's choice, from the rays' hits: on top of whatever is there, 1 m up, not
        // on a building right by you.
        private static void PlaceInOpenAir(Req r)
        {
            Transform t = r.Z.transform;
            Vector3 p = r.To, last = p;
            bool any = false;
            for (int s = 0; s < 6; s++, p += r.Away * Occlusion.CallStep)
            {
                int cmd = r.First + s;
                int n = RayJobs.ReadHits(s_hits, cmd, MaxHits, Down);
                float highest = float.MinValue;
                int top = -1;
                for (int i = 0; i < n; i++)
                    if (Down[i].point.y > highest) { highest = Down[i].point.y; top = i; }
                // An empty sample says nothing about the next candidate:
                // the first column may be over a steep drop or a void while
                // another of the six samples has usable terrain.
                if (top < 0) continue;
                float sea = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : highest;
                last = new Vector3(p.x, Mathf.Max(highest, sea) + Occlusion.CallHeight, p.z);
                any = true;
                Vector3 flat = p - Hearing.At; flat.y = 0f;
                if (flat.sqrMagnitude < Occlusion.NotOver * Occlusion.NotOver && (Solids.Of(Down[top])?.Built ?? false)) continue;
                t.position = last;
                return;
            }
            if (any) t.position = last;
        }

        // Switched off: what's waiting starts now as the game would.
        // A logical owner can be removed while its first check is pending.
        // Never retire its graph into the pool while a start still owns it.
        internal static bool HasPending(ZSFX z)
        {
            if (ReferenceEquals(s_hold, z)) return true;
            foreach (Req r in Queue) if (ReferenceEquals(r.Z, z)) return true;
            for (int i = 0; i < s_flightCount; i++)
                if (ReferenceEquals(s_flight[i].Z, z)) return true;
            return false;
        }

        internal static void Flush()
        {
            s_pending = false;
            for (int i = 0; i < s_flightCount; i++)
            {
                Req r = s_flight[i];
                if (r.Z != null && r.Src != null && r.Src.isActiveAndEnabled &&
                    !r.Src.isPlaying) EmitterPool.Play(r.Src);
                s_flight[i].Z = null;
                s_flight[i].Src = null;
                s_flight[i].Filter = null;
            }
            foreach (Req r in Queue)
                if (r.Z != null && r.Src != null && r.Src.isActiveAndEnabled &&
                    !r.Src.isPlaying) EmitterPool.Play(r.Src);
            s_flightCount = 0;
            Queue.Clear();
            DirectDelayed.Clear();
            s_hold = null;
            s_holdSource = null;
            s_nativeDeferred = false;
        }

        internal static void Shutdown()
        {
            Flush();
            RayJobs.Dispose(ref s_cmds, ref s_hits);
            if (s_rayEntries.IsCreated) { s_rayEntries.Dispose(); s_volumePoints.Dispose(); }
            if (s_raySamples.IsCreated) s_raySamples.Dispose();
            DirectCommands.Clear(); VolumeCommands.Clear();
        }
    }
}
