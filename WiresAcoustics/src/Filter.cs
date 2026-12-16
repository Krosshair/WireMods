using System.Collections.Generic;
using UnityEngine;

namespace WiresAcoustics
{
    // Per sound, on its own audio (Unity's filter callback, audio thread): occlusion (gain and a
    // one-pole low-pass) and our HRTF. Gain and low-pass glide (about 0.15 s) so nothing jumps or
    // clicks; only a sound that's just starting takes its values at once.
    //
    // The callback only does work while Budget has the sound's processing on: every playing sound
    // with something to do (muffling, air, distance, direction). With the debug log on, every
    // callback is timed for its report.
    //
    // Every change is smooth: values glide, and the callback is only switched off once everything
    // has glided back to untouched (a jump in the signal is a click).
    //
    // Air: the further a sound travels, the more of its highs the air swallows (a fight 60 m away is
    // duller, not just quieter). A low-pass from the ISO 9613-1 absorption: about 14 kHz at 10 m,
    // 7.8 kHz at 30 m, 5.3 kHz at 60 m, 4 kHz at 100 m, 2.7 kHz at 200 m (distance from
    // Directions, 4 times a second).
    //
    // HRTF: Unity's own panning is flattened (spread 180: both ears the same), then each ear gets the
    // measured tone, level and delay of real people's ears for that direction (Ears).
    // The direction comes from the main thread every frame (Room's AudioMan.Update hook).
    public sealed class AcousticFilter : MonoBehaviour
    {
        internal static readonly List<AcousticFilter> Live = new List<AcousticFilter>(256);
        // A cached measured Valheim box panel supports continuous analytic
        // source-disk coverage between geometry jobs, without new raycasts.
        internal BoxCollider AnalyticWall;
        internal Vector3 AnalyticSource;
        internal int AnalyticWorldGen;
        internal float AnalyticLow, AnalyticMid, AnalyticTop;
        internal float AnalyticIndirectGain;
        internal Tone AnalyticIndirectCutoff = 22000f;
        internal float AnalyticBendShare;
        internal Vector3 AnalyticEdgePoint;
        internal bool AnalyticHasPortal, AnalyticActive;
        internal bool AnalyticPoseValid;
        internal Vector3 AnalyticLastEar, AnalyticLastSource;
        internal float AnalyticLastStrength, AnalyticLastIndirect;
        private static volatile int s_rate = 48000;

        // How strong the direction cues are (setting "HRTF strength": 1 as modelled, up to 2).
        private static volatile float s_strength = 1f;
        internal static float Strength
        {
            get => s_strength;
            set
            {
                if (s_strength == value) return;
                s_strength = value;
                NativeAudio.SetFormat(s_rate, value);
            }
        }

        internal static void SyncNativeFormat()
        {
            int rate = AudioSettings.outputSampleRate;
            if (rate > 0) s_rate = rate;
            NativeAudio.SetFormat(s_rate, Strength);
            SyncNativeAir();
        }

        // The HRTF makes two ears' worth of sound: on stereo output only. On surround speakers (5.1,
        // 7.1) Unity's own panning places sounds across them instead (writing two channels there
        // silenced the centre and the rears).
        private static volatile bool s_stereoOut = true;

        // Called by Budget's existing quarter-second main-thread pass.
        internal static void RefreshOutputFormat()
        {
            int rate = AudioSettings.outputSampleRate;
            if (rate > 0 && rate != s_rate)
            {
                s_rate = rate;
                NativeAudio.SetFormat(s_rate, Strength);
                SyncNativeAir();
            }
            SpectralPaths.SetSampleRate(s_rate);
            Ears.Use(s_rate);
            bool stereo = AudioSettings.speakerMode == AudioSpeakerMode.Stereo;
            if (stereo == s_stereoOut) return;
            s_stereoOut = stereo;
            foreach (AcousticFilter f in Live) if (f != null) f.Pan();
        }

        // Shared source binding: the same existing-or-create component
        // lookup for menus, weather, ocean, and proximity voice chat.
        internal static AcousticFilter For(AudioSource source) =>
            EmitterPool.FilterFor(source) ??
            source.gameObject.AddComponent<AcousticFilter>();

        // Audio-thread time spent in these callbacks (Stopwatch ticks), read and reset by Budget.
        // With how many callbacks ran the HRTF.
        private static long s_ticks;
        private static int s_calls, s_hrtfCalls;
        // Aggregated on the audio callback without formatting/logging and
        // only when diagnostics were requested on the main thread.
        private static long s_peakCallbackTicks;
        // Detailed tier counters are collected only while Debug log is on.
        private static volatile bool s_diagnostics;
        internal static bool Diagnostics
        {
            get => s_diagnostics;
            set
            {
                if (s_diagnostics == value) return;
                s_diagnostics = value;
                NativeAudio.SetDiagnostics(Meter, value);
            }
        }
        private static long s_ticksFull, s_ticksPlain;
        private static int s_callsFull, s_callsPlain, s_callsSilent;
        internal static string DiagnosticsSummary()
        {
            long full = System.Threading.Interlocked.Exchange(ref s_ticksFull, 0L);
            long plain = System.Threading.Interlocked.Exchange(ref s_ticksPlain, 0L);
            int a = System.Threading.Interlocked.Exchange(ref s_callsFull, 0);
            int c = System.Threading.Interlocked.Exchange(ref s_callsPlain, 0);
            int silent = System.Threading.Interlocked.Exchange(ref s_callsSilent, 0);
            long peak = System.Threading.Interlocked.Exchange(ref s_peakCallbackTicks, 0L);
            if (NativeAudio.Available)
            {
                NativeAudio.WireTakeDiagnostics(out long nf, out long np, out long nk, out int na, out int nc, out int ns);
                full += nf; plain += np; peak = System.Math.Max(peak, nk); a += na; c += nc; silent += ns;
            }
            double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return "DSP HRTF " + a + "/" + (full * ms).ToString("F1") + "ms, plain " + c + "/" + (plain * ms).ToString("F1") +
                "ms, silent bypasses " + silent + ", worst single callback " + (peak * ms).ToString("F3") + "ms";
        }
        internal static long TakeTicks(out int calls, out int hrtfCalls)
        {
            calls = System.Threading.Interlocked.Exchange(ref s_calls, 0);
            hrtfCalls = System.Threading.Interlocked.Exchange(ref s_hrtfCalls, 0);
            long ticks = System.Threading.Interlocked.Exchange(ref s_ticks, 0L);
            if (NativeAudio.Available)
            {
                ticks += NativeAudio.WireTakeTicks(out int n, out int h);
                calls += n; hrtfCalls += h;
            }
            return ticks;
        }

        private static volatile int s_channels, s_length;
        private volatile float m_targetGain = 1f, m_targetCutoff = 22000f, m_targetTop = 1f;
        private volatile bool m_snap = true;
        private volatile bool m_hrtf;
        internal bool Hrtf
        {
            get => m_hrtf;
            set
            {
                if (ChangeHrtf(value)) Pan();
            }
        }

        private bool ChangeHrtf(bool value)
        {
            if (m_hrtf == value) return false;
            if (value && m_native == null) (m_ears ?? (m_ears = new EarState())).Prepare();
            m_hrtf = value;
            NativeChanged();
            Directions.Want(this);
            return true;
        }
        private volatile float m_dx, m_dy, m_dz = 1f;
        internal float BaseSpread = -1f;
        internal AudioSource Source;
        internal Transform DirectionTransform;
        internal Directions.PoseCache DirectionPose;
        internal bool Voice;       // a voice chat stream: muffled from Room's tick
        internal bool Routed;      // heard through an opening or round a corner: the HRTF places it there
        internal Vector3 RoutePoint;
        internal enum Kinds : byte { Sfx, Voice, Ocean, Other, Menu, Ambient, Outside }
        internal Kinds Kind;
        // Assigned at the actual vanilla producer's ZSFX.Play callsite.
        // Both sounds are parented to AudioMan and share the SAME prefab;
        // transform parent/name alone cannot distinguish spatial lava from
        // abstract biome ambience.
        internal bool WorldRandomAmbient;
        // Vanilla ZSFX only refreshes looping reverb when this authored flag
        // is set. Unflagged loops need our existing batched geometry tick.
        internal bool NativeReverbLoop;
        internal float StartedAt, LastOcc, LastCoverage;
        internal int LastVolumeSamples;
        // Main-thread-only propagation diagnostics: not read on the audio callback.
        internal string AcousticPath = "unmeasured";
        internal int AcousticRouteCount, AcousticGeneration;
        internal float AcousticResolvedAt;
        // The walls between you and it at the last check, and the probe passes kept for them (Corners).
        internal Corners.Walls Walls;
        internal Corners.Record[] Records;
        // Measured barrier data for position-dependent edge propagation.
        internal bool EdgeModelValid, EdgePositionKnown, EdgeCanOverride;
        internal int EdgeModelGen;
        internal float EdgeWallGain;
        internal Tone EdgeWallCutoff;
        internal Vector3 EdgeWallAt, EdgeWallNormal, EdgeModelSource;
        internal Vector3 EdgeLastListener, EdgeLastSource;
        // A playing loop's wall check runs when something changed, not on a clock (Occlusion.WatchLoop):
        // where you and it were at its last check, when, and which world change it had seen.
        internal bool WatchLoop;
        internal Vector3 CheckedFrom, CheckedAt;
        internal float CheckedTime = -1e6f;
        internal int CheckedGen;
        internal float LastDist = 1e6f;            // from the listener (Directions, Occlusion), for Budget
        internal float Doppler = 1f;               // pitch factor from coming and going (Doppler), worked out on the workers
        internal float OtherBase, OtherWritten;    // Doppler.ApplyOther: the pitch before the shift, the one written
        internal bool OtherPitchKnown, NativePitchDriven;
        internal int DopplerCacheId;
        internal int BudgetSlot = -1;              // swap-remove on destruction
        internal bool InBudget => BudgetSlot >= 0;
        internal bool Dormant;                    // stopped ZSFX, retain motion history
        // How wide the game made the source (its own spread, before ours): 0 a point, 1 all around.
        // Wide sources (a waterfall, a shield dome) get less of the HRTF's direction.
        private volatile float m_nativeWidth = 0f;
        internal float Width
        {
            get => m_nativeWidth;
            set { if (m_nativeWidth == value) return; m_nativeWidth = value; NativeChanged(); }
        }
        internal volatile float RouteSpread; // arrival-direction dispersion from multiple paths
        internal bool FastGeometryResponse; // next computed obstruction reflects a world edit promptly
        private Transform m_shapeRoot;
        internal AcousticFilter AreaPrev, AreaNext;
        internal Transform ShapeRoot
        {
            get => m_shapeRoot;
            set
            {
                if (ReferenceEquals(m_shapeRoot, value)) return;
                if (m_liveIndex >= 0) Area.Untrack(this);
                m_shapeRoot = value;
                if (m_liveIndex >= 0) Area.Track(this);
            }
        }
        internal Vector3 ShapeCenter, ShapeHalf;   // its box: centre in its own space, half-size
        internal float AreaRadius;                 // 0: a point; otherwise how wide (Area)
        internal bool AreaKnown;
        internal Vector3 AreaMeasuredScale;
        // True only for a specifically located event (hinge/lid/hand/impact),
        // regardless of whether the AudioSource loops. Do not expand its
        // acoustical emitter to the owning object's complete collider.
        internal bool LocalizedEvent;
        // The visual held weapon itself is the emitter for a weapon sweep.
        // The point hand/impact sounds use LocalizedEvent instead.
        internal bool WeaponSource;
        internal bool Interacted;                  // it comes from what you acted on (Interaction)
        internal Interaction.Touch Touch;          // the point you touched on it: its walls are traced to there while it's in reach
        internal bool MadeByYou;                   // made during one of your actions (Interaction.Acting, set by Follow when made)
        internal float BaseWidth;                  // from the source's own spread; Width adds the area's size
        private volatile bool m_nativeStereo = true;
        internal bool Stereo
        {
            get => m_nativeStereo;
            set { if (m_nativeStereo == value) return; m_nativeStereo = value; NativeChanged(); }
        }
        internal Transform Player;                 // a player's own 2D sound, made placed (PlayerSounds)
        // Reversible conversion snapshots live only as long as this filter.
        internal bool ConvertedPlayer, OldPlayerBypass, SavedAmbientPan;
        internal float OldPlayerBlend, OldPlayerMin, OldPlayerMax, OriginalAmbientPan;
        internal bool Cue;                         // a game cue, not a sound in the world (a skill level-up): left unplaced
        private volatile float m_nativeDistanceGain = 1f;
        internal float DistanceGain
        {
            get => m_nativeDistanceGain;
            set { if (m_nativeDistanceGain == value) return; m_nativeDistanceGain = value; NativeChanged(); }
        }
        internal volatile float AirCutoff = 22000f;   // the air as a cutoff: only for estimates and the debug log
        private volatile float m_nativeAirDistance = 0f;
        internal float AirDistance
        {
            get => m_nativeAirDistance;
            set { if (m_nativeAirDistance == value) return; m_nativeAirDistance = value; NativeChanged(); }
        }
        private volatile float m_nativeGroundDipDb = 0f;
        internal float GroundDipDb
        {
            get => m_nativeGroundDipDb;
            set { if (m_nativeGroundDipDb == value) return; m_nativeGroundDipDb = value; NativeChanged(); }
        }
        private volatile float m_nativeGroundDipHz = 350f;
        internal float GroundDipHz
        {
            get => m_nativeGroundDipHz;
            set { if (m_nativeGroundDipHz == value) return; m_nativeGroundDipHz = value; NativeChanged(); }
        }

        // How much a metre of one air absorbs against a metre of another's, across the octaves where
        // the air does its work (1 to 16 kHz): the least-squares ratio of their ISO 9613-1 curves.
        internal static float AirRatio(float celsius, float humidity, float otherCelsius, float otherHumidity)
        {
            var here = new AirMedium(celsius + 273.15, humidity);
            var other = new AirMedium(otherCelsius + 273.15, otherHumidity);
            double both = 0.0, otherOnly = 0.0;
            for (double hz = 1000.0; hz <= 16000.0; hz *= 2.0)
            {
                double a = here.Absorption(hz), b = other.Absorption(hz);
                both += a * b;
                otherOnly += b * b;
            }
            return otherOnly > 1e-12 ? (float)(both / otherOnly) : 1f;
        }

        internal void SetAir(float dist)
        {
            if (Plugin.DebugLog.Value) AirCutoff = AirAt(dist);
            AirDistance = Plugin.Air.Value ? dist : 0f;
        }

        internal void ClearAir()
        {
            AirCutoff = 22000f;
            AirDistance = 0f;
            GroundDipDb = 0f;
        }
        private bool m_placed;
        internal bool Placed                       // a placed sound: gets the air (Directions)
        {
            get => m_placed;
            set { if (m_placed != value) { m_placed = value; Directions.Want(this); } }
        }

        // Anything for the callback to do; if not, Budget leaves it switched off (no cost at all).
        internal bool NeedsWork =>
            m_hrtf || DspGain < .999f || DspCutoff < 20000f || m_targetGain < .999f || m_targetCutoff < 20000f || m_targetTop < .999f || AirDistance > 1.5f || GroundDipDb > .2f ||
            DistanceGain < .999f || DistanceGain > 1.001f || SourceLevel < .999f || SourceLevel > 1.001f;

        internal static float AirAt(float dist)
        {
            if (!Plugin.Air.Value) return 22000f;
            int key = AirKey;
            if (!Airs.TryGetValue(key, out float[] air)) Airs[key] = air = AirTable(KeyCelsius(key), KeyHumidity(key));
            float x = Mathf.Clamp(dist, 0f, AirMax) / AirStep;
            int i = Mathf.Min((int)x, air.Length - 2);
            return Mathf.Lerp(air[i], air[i + 1], x - i);
        }

        // The air's absorption as ISO 9613-1 gives it, as the frequency it takes 3 dB off at each
        // distance (the low-pass's cutoff), every 2 m to 1 km, per weather (worked out the first time
        // each is needed), per whole degree and 2% of humidity (Climate; at most 1.5 dB off per degree
        // and 2.5 dB per 2% at 16 kHz and 150 m, the worst being hot and dry).
        private static volatile int s_airKey = Key(16, 76);
        internal static int AirKey => s_airKey;
        internal static int Key(int celsius, int humidity) => (celsius + 100) * 64 + humidity / 2;
        private static float KeyCelsius(int key) => key / 64 - 100;
        private static float KeyHumidity(int key) => key % 64 * 2f;
        internal static void SetAirWeather(int celsius, int humidity)
        {
            int key = Key(celsius, humidity);
            if (s_airKey == key) return;
            s_airKey = key;
            SyncNativeAir();
        }
        private const float AirStep = 2f, AirMax = 1000f;
        private static readonly System.Collections.Generic.Dictionary<int, float[]> Airs =
            new System.Collections.Generic.Dictionary<int, float[]>();

        private static float[] AirTable(float celsius, float humidity)
        {
            var medium = new AirMedium(celsius + 273.15, humidity);
            var t = new float[(int)(AirMax / AirStep) + 1];
            for (int i = 0; i < t.Length; i++)
            {
                float d = i * AirStep;
                double lo = 20.0, hi = 22000.0;
                if (medium.Absorption(hi) * d < 3.0) { t[i] = 22000f; continue; }
                for (int k = 0; k < 40; k++)
                {
                    double m = System.Math.Sqrt(lo * hi);
                    if (medium.Absorption(m) * d < 3.0) lo = m; else hi = m;
                }
                t[i] = (float)lo;
            }
            return t;
        }

        // The air as a filter of its own. A low-pass can't follow it: the air's loss grows with the
        // square of the frequency, so the cutoff alone left far sounds' top end (12-16 kHz) up to 25 dB
        // too bright at 150 m. Instead, ISO's curve itself as a short minimum-phase filter (16 taps,
        // within half a dB of ISO out to 150 m), every 2 m to 1 km, per weather and output rate, made
        // on a worker the first time. It runs after the muffling, so a wall and the air add up.
        private const int AirTaps = 16;
        private sealed class AirFilters { internal int Rate; internal float[] Taps; internal byte[] Count; internal float Bypass; }
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, AirFilters> s_airFilters =
            new System.Collections.Concurrent.ConcurrentDictionary<int, AirFilters>();
        private static int s_airMaking;
        private static volatile AirFilters s_airLast;
        private static readonly object s_nativeAirGate = new object();
        private static AirFilters s_nativeAir;
        private static int s_nativeAirRate;

        private static void SyncNativeAir()
        {
            if (!NativeAudio.Available) return;
            lock (s_nativeAirGate)
            {
                AirFilters t = AirFiltersNow();
                int rate = s_rate;
                if (ReferenceEquals(s_nativeAir, t) && s_nativeAirRate == rate) return;
                if (NativeAudio.UploadAir(rate, t?.Bypass ?? 0f, t?.Taps, t?.Count))
                {
                    s_nativeAir = t;
                    s_nativeAirRate = rate;
                }
            }
        }

        private static AirFilters AirFiltersNow()
        {
            int w = AirKey, rate = s_rate;
            if (s_airFilters.TryGetValue(w, out AirFilters t) && t.Rate == rate)
            {
                if (!ReferenceEquals(s_airLast, t)) s_airLast = t;
                return t;
            }
            if (System.Threading.Volatile.Read(ref s_airMaking) == 0 &&
                System.Threading.Interlocked.CompareExchange(ref s_airMaking, 1, 0) == 0)
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { s_airFilters[w] = MakeAirFilters(KeyCelsius(w), KeyHumidity(w), rate); }
                    finally
                    {
                        System.Threading.Interlocked.Exchange(ref s_airMaking, 0);
                        SyncNativeAir();
                    }
                });
            // this temperature's is being made: the last one meanwhile
            AirFilters last = s_airLast;
            return last != null && last.Rate == rate ? last : null;
        }

        private static AirFilters MakeAirFilters(float celsius, float humidity, int rate)
        {
            var medium = new AirMedium(celsius + 273.15, humidity);
            const int size = 1024, half = size / 2;
            var re = new double[size];
            var im = new double[size];
            // One metre of air as a minimum-phase cepstrum. The loss in dB is the distance times the
            // loss per metre, so every distance is this one scaled.
            for (int k = 0; k <= half; k++)
            {
                double v = -medium.Absorption(k * (double)rate / size) / 8.686; // dB to nepers
                re[k] = v;
                if (k > 0 && k < half) re[size - k] = v;
            }
            Ears.Fft(re, im, true);
            var metre = new double[size];
            metre[0] = re[0]; metre[half] = re[half];
            for (int i = 1; i < half; i++) metre[i] = 2.0 * re[i];
            int entries = (int)(AirMax / AirStep) + 1;
            var taps = new float[entries * AirTaps];
            var count = new byte[entries];
            // ISO at 1/12 octaves, 100 Hz to 16 kHz, to see how many taps each distance needs
            int bands = 0;
            var bandLoss = new double[90];
            var bandCos = new double[90 * AirTaps];
            var bandSin = new double[90 * AirTaps];
            for (double f = 100.0; f <= 16001.0 && f < .45 * rate; f *= System.Math.Pow(2.0, 1.0 / 12.0))
            {
                bandLoss[bands] = medium.Absorption(f);
                for (int i = 0; i < AirTaps; i++)
                {
                    bandCos[bands * AirTaps + i] = System.Math.Cos(2.0 * System.Math.PI * f / rate * i);
                    bandSin[bands * AirTaps + i] = System.Math.Sin(2.0 * System.Math.PI * f / rate * i);
                }
                bands++;
            }
            var h = new double[AirTaps];
            var best = new double[AirTaps];
            for (int e = 0; e < entries; e++)
            {
                double d = e * AirStep;
                for (int i = 0; i < size; i++) { re[i] = metre[i] * d; im[i] = 0.0; }
                Ears.Fft(re, im, false);
                for (int i = 0; i < size; i++) { double m = System.Math.Exp(re[i]), p = im[i]; re[i] = m * System.Math.Cos(p); im[i] = m * System.Math.Sin(p); }
                Ears.Fft(re, im, true);
                // Near, the air is a short filter: 4 taps are as close to ISO as 16 up to 20 m in a
                // warm day's air (8 to 80 m). The fewest taps within 0.1 dB of what 16 manage.
                double full = AirShape(re, AirTaps, d, bandCos, bandSin, bandLoss, bands, best);
                int n = AirTaps;
                for (int c = 4; c < AirTaps; c += 4)
                    if (AirShape(re, c, d, bandCos, bandSin, bandLoss, bands, h) <= full + .1) { n = c; System.Array.Copy(h, best, AirTaps); break; }
                count[e] = (byte)n;
                for (int i = 0; i < AirTaps; i++) taps[e * AirTaps + i] = (float)best[i];
            }
            // under half a dB at the top of what can be heard (16 kHz) or played: left alone
            double top = medium.Absorption(System.Math.Min(16000.0, .45 * rate));
            return new AirFilters { Rate = rate, Taps = taps, Count = count, Bypass = (float)(.5 / top) };
        }

        // The first n samples of the minimum-phase response, faded over the last quarter, the lows
        // through untouched (as in the air), into h (zeros after); returns the biggest miss from ISO.
        private static double AirShape(double[] re, int n, double d, double[] bandCos, double[] bandSin, double[] bandLoss, int bands, double[] h)
        {
            int fade = System.Math.Max(1, n / 4);
            double sum = 0.0;
            for (int i = 0; i < AirTaps; i++)
            {
                h[i] = i >= n ? 0.0 : re[i] * (i < n - fade ? 1.0 : .5 + .5 * System.Math.Cos(System.Math.PI * (i - (n - fade) + 1) / (fade + 1)));
                sum += h[i];
            }
            double worst = 0.0;
            for (int i = 0; i < AirTaps; i++) h[i] /= sum;
            for (int b = 0; b < bands; b++)
            {
                double want = -bandLoss[b] * d;
                if (want < -40.0) continue;
                double c = 0.0, s = 0.0;
                for (int i = 0; i < n; i++) { c += h[i] * bandCos[b * AirTaps + i]; s -= h[i] * bandSin[b * AirTaps + i]; }
                worst = System.Math.Max(worst, System.Math.Abs(10.0 * System.Math.Log10(c * c + s * s) - want));
            }
            return worst;
        }

        // ISO 9613-1 (Bass et al. 1995): dB per metre at frequency f.
        private struct AirMedium
        {
            private readonly double frO, frN, thermal, scale, oxygen, nitrogen;
            internal AirMedium(double T, double rh)
            {
                const double T0 = 293.15, T01 = 273.16;
                double h = rh * System.Math.Pow(10.0, -6.8346 * System.Math.Pow(T01 / T, 1.261) + 4.6151);
                frO = 24.0 + 4.04e4 * h * (.02 + h) / (.391 + h);
                frN = System.Math.Pow(T / T0, -.5) * (9.0 + 280.0 * h * System.Math.Exp(-4.170 * (System.Math.Pow(T / T0, -1.0 / 3.0) - 1.0)));
                thermal = 1.84e-11 * System.Math.Pow(T / T0, .5);
                scale = System.Math.Pow(T / T0, -2.5);
                oxygen = .01275 * System.Math.Exp(-2239.1 / T);
                nitrogen = .1068 * System.Math.Exp(-3352.0 / T);
            }
            internal double Absorption(double f) => 8.686 * f * f * (thermal + scale *
                (oxygen / (frO + f * f / frO) + nitrogen / (frN + f * f / frN)));
        }

        // How loud the thing making it is, against how loud the game plays it (amplitude, 1 = as the
        // game has it). The game plays every fire's crackle at the same level, a sconce's as loud as
        // a hearth's, only cut off sooner (Area sets it for fires).
        private volatile float m_nativeSourceLevel = 1f;
        internal float SourceLevel
        {
            get => m_nativeSourceLevel;
            set { if (m_nativeSourceLevel == value) return; m_nativeSourceLevel = value; NativeChanged(); }
        }

        // Takes over the source's panning for the HRTF, remembering how wide it was.
        internal void TakePanning(float ownSpread, bool activate = false)
        {
            if (Source == null) return;
            if (BaseSpread < 0f)
            {
                BaseSpread = ownSpread;
                // A source's spread is how the game's sound designers chose to mix it, not how big it
                // is (most are set 50 to 120 degrees, which took most of the direction away). Only a
                // sound made to come from all around (spread 150 to 180) is treated as wide; a
                // thing's real size comes from its shape (Area).
                BaseWidth = Mathf.Clamp01((ownSpread - 150f) / 30f);
                Width = BaseWidth;
            }
            if (activate) ChangeHrtf(true);
            Pan();
        }

        // Who pans the source: our HRTF while this filter runs (spread 180),
        // Unity at the original spread while inactive.
        internal float OwnReverbMix = -1f; // the source's own reverb send, before the mod set it (put back when it's off)

        private void Pan()
        {
            if (Source == null || BaseSpread < 0f) return;
            float want = m_hrtf && enabled && m_active && s_stereoOut ? 180f : BaseSpread;
            if (Source.spread != want) Source.spread = want;
        }

        private volatile float m_gain = 1f, m_cutoff = 22000f, m_top = 1f;
        // The muffling is two high shelves in a row (SpectralPaths.ShelvesFor): highs fall as far as
        // the path says and then level off, as they do round an edge. 8 channels each.
        private const int MaxChannels = 8;
        private SpectralPaths.Shelves m_shelves;
        private float m_shelfCutoff = -1f, m_shelfTop;
        private int m_shelfRate;
        // One per-emitter allocation, with the original independent state ranges.
        private const int LowState = 2 * MaxChannels;
        private const int AirCoefficients = LowState;
        private const int AirHistory = AirCoefficients + AirTaps;
        private const int AirHistoryCount = MaxChannels * (AirTaps - 1);
        private const int DipCoefficients = AirHistory + AirHistoryCount;
        private const int DipState = DipCoefficients + 5;
        private readonly float[] m_state = new float[DipState + 2 * MaxChannels];

        // The air's filter: the distance it's at glides like the muffling, the taps follow it per buffer.
        private float m_airDist = -1f;
        private bool m_airOn;
        private AirFilters m_airTable;
        private float m_airX;
        private int m_airGroups = 4; // taps in use, in fours
        [System.ThreadStatic] private static float[] t_air;

        // This buffer's air filter into m_airTaps; false when there's too little air to hear.
        private bool AirFilter(float glide, bool restart)
        {
            AirFilters t = AirFiltersNow();
            float target = AirDistance;
            m_airDist = restart || m_airDist < 0f ? target : m_airDist + (target - m_airDist) * glide;
            if (t == null || m_airDist <= t.Bypass) { m_airOn = false; m_airTable = null; return false; }
            if (!m_airOn || restart) { System.Array.Clear(m_state, AirHistory, AirHistoryCount); m_airOn = true; }
            float x = Mathf.Min(m_airDist, AirMax) / AirStep;
            if (ReferenceEquals(m_airTable, t) && m_airX == x) return true;
            m_airTable = t;
            m_airX = x;
            int entries = t.Taps.Length / AirTaps, i = Mathf.Min((int)x, entries - 2);
            float f = x - i;
            float[] taps = t.Taps;
            // back to front: the newest sample meets the first tap (Air)
            for (int k = 0, a = i * AirTaps; k < AirTaps; k++, a++) m_state[AirCoefficients + AirTaps - 1 - k] = taps[a] + (taps[a + AirTaps] - taps[a]) * f;
            m_airGroups = System.Math.Max(t.Count[i], t.Count[i + 1]) / 4;
            return true;
        }

        // The ground's dip: a peaking filter (RBJ cookbook, Q 0.7), its depth and centre gliding like
        // the muffling. Coefficients per buffer, state per channel (transposed direct form II).
        private float m_dipDb, m_dipHz = 350f;
        private bool m_dipOn;
        private int m_dipRate;

        private bool DipFilter(float glide, bool restart)
        {
            float db = GroundDipDb, hz = GroundDipHz, previousDb = m_dipDb, previousHz = m_dipHz;
            bool wasOn = m_dipOn;
            if (restart) { m_dipDb = db; m_dipHz = hz; }
            else { m_dipDb += (db - m_dipDb) * glide; m_dipHz = AcousticMath.LogLerp(m_dipHz, hz, glide); }
            if (m_dipDb < .2f) { m_dipOn = false; return false; }
            if (!m_dipOn || restart) { System.Array.Clear(m_state, DipState, 2 * MaxChannels); m_dipOn = true; }
            int rate = s_rate;
            if (wasOn && m_dipRate == rate && previousDb == m_dipDb && previousHz == m_dipHz) return true;
            m_dipRate = rate;
            float A = Mathf.Pow(10f, -m_dipDb / 40f), w = 2f * Mathf.PI * Mathf.Min(m_dipHz, .45f * rate) / rate;
            float alpha = Mathf.Sin(w) / (2f * .7f), cos = Mathf.Cos(w), a0 = 1f + alpha / A;
            m_state[DipCoefficients] = (1f + alpha * A) / a0; m_state[DipCoefficients + 1] = -2f * cos / a0; m_state[DipCoefficients + 2] = (1f - alpha * A) / a0;
            m_state[DipCoefficients + 3] = -2f * cos / a0; m_state[DipCoefficients + 4] = (1f - alpha / A) / a0;
            return true;
        }

        private static unsafe void Dip(float* x, int stride, int frames, float* c, float* state)
        {
            float b0 = c[0], b1 = c[1], b2 = c[2], a1 = c[3], a2 = c[4], s1 = state[0], s2 = state[1];
            for (int i = 0, k = 0; i < frames; i++, k += stride)
            {
                float v = x[k], y = b0 * v + s1;
                s1 = b1 * v - a1 * y + s2;
                s2 = b2 * v - a2 * y;
                x[k] = y;
            }
            state[0] = s1; state[1] = s2;
        }

        // The air on one channel (every stride-th sample), carrying the last inputs over in history.
        // Taps back to front (r), four at a time (Vector4, which Valheim's Mono runs as SIMD).
        private static unsafe void Air(float* x, int stride, int frames, float* r, float* history, int groups)
        {
            const int H = AirTaps - 1;
            float[] buffer = t_air;
            if (buffer == null || buffer.Length < H + frames) t_air = buffer = new float[H + frames];
            fixed (float* b = buffer)
            {
                for (int i = 0; i < H; i++) b[i] = history[i];
                for (int i = 0; i < frames; i++) b[H + i] = x[i * stride];
                System.Numerics.Vector4 r0 = *(System.Numerics.Vector4*)r, r1 = *(System.Numerics.Vector4*)(r + 4),
                    r2 = *(System.Numerics.Vector4*)(r + 8), r3 = *(System.Numerics.Vector4*)(r + 12);
                // the unused taps are at the front (back to front): only the last groups run
                if (groups <= 1)
                    for (int i = 0; i < frames; i++)
                    {
                        System.Numerics.Vector4 a = r3 * *(System.Numerics.Vector4*)(b + i + 12);
                        x[i * stride] = a.X + a.Y + a.Z + a.W;
                    }
                else if (groups == 2)
                    for (int i = 0; i < frames; i++)
                    {
                        float* p = b + i;
                        System.Numerics.Vector4 a = r2 * *(System.Numerics.Vector4*)(p + 8) + r3 * *(System.Numerics.Vector4*)(p + 12);
                        x[i * stride] = a.X + a.Y + a.Z + a.W;
                    }
                else if (groups == 3)
                    for (int i = 0; i < frames; i++)
                    {
                        float* p = b + i;
                        System.Numerics.Vector4 a = r1 * *(System.Numerics.Vector4*)(p + 4) + r2 * *(System.Numerics.Vector4*)(p + 8) +
                            r3 * *(System.Numerics.Vector4*)(p + 12);
                        x[i * stride] = a.X + a.Y + a.Z + a.W;
                    }
                else
                    for (int i = 0; i < frames; i++)
                    {
                        float* p = b + i;
                        System.Numerics.Vector4 a = r0 * *(System.Numerics.Vector4*)p + r1 * *(System.Numerics.Vector4*)(p + 4) +
                            r2 * *(System.Numerics.Vector4*)(p + 8) + r3 * *(System.Numerics.Vector4*)(p + 12);
                        x[i * stride] = a.X + a.Y + a.Z + a.W;
                    }
                for (int i = 0; i < H; i++) history[i] = b[frames + i];
            }
        }

        private EarState m_ears;
        private volatile bool m_primed;
        private float m_mono, m_side, m_mono2, m_side2;
        [System.ThreadStatic] private static float[] t_mono;

        // Directions' list: where this filter is in it, and whether it should be.
        internal int Slot = -1;
        internal bool Queued;
        private bool m_alive;
        internal bool Alive => m_alive;            // not destroyed: a plain flag, no call into Unity
        internal int OpenFrame = -1;               // Budget.Open's last answer and its frame
        internal float OpenValue;
        private int m_liveIndex = -1;
        internal bool Tracked => m_alive && (m_hrtf || m_placed);

        // Registered for its whole life (Awake to OnDestroy), processing or not: enabling and
        // disabling is only about the audio callback.
        private void Awake()
        {
            int rate = AudioSettings.outputSampleRate;
            if (rate > 0 && rate != s_rate)
            {
                s_rate = rate;
                NativeAudio.SetFormat(s_rate, Strength);
                SyncNativeAir();
            }
            SpectralPaths.SetSampleRate(s_rate);
            Source = EmitterPool.SourceFor(this);
            if(Source!=null)m_hdrRadius=HdrProfiles.RadiusScale(Source.maxDistance,Source.spatialBlend);
            // Added from a prefab (not serialized): a plain source without the game's sound-effect
            // component is one of the other placed sounds.
            if (GetComponent<ZSFX>() == null) Kind = Kinds.Other;
            // (No distance fade: Unity's logarithmic rolloff holds its level past the max distance, it
            // doesn't cut off. Measured in game: a sound 41 m out with a 10 m range still plays. So the
            // game's own range is left exactly as it is.)
            DirectionTransform = transform;
            m_alive = true;
            EmitterPool.Bind(this);
            TryNativeBind();
            m_liveIndex = Live.Count;
            Live.Add(this);
            Area.Track(this);
            Directions.Want(this);
        }

        // Set on the native sound prefab so only a new instance seeks once,
        // never a playing sound to which a filter was attached later.
        [SerializeField] internal bool NativeLoopPhaseOnStart;

        private void Start()
        {
            if (NativeLoopPhaseOnStart && Kind == Kinds.Other)
                Starts.RandomizeNativeLoop(Source);
            RefreshHdr();
        }

        private void OnDestroy()
        {
            m_relayEnabled = false;
            NativeDetach();
            m_alive = false;
            Area.Untrack(this);
            Budget.Forget(this);
            WiresAcoustics.Doppler.Forget(this);
            if (m_liveIndex >= 0 && m_liveIndex < Live.Count && ReferenceEquals(Live[m_liveIndex], this))
            {
                // swap-remove: sounds come and go many times a second
                int last = Live.Count - 1;
                AcousticFilter moved = Live[last];
                Live[m_liveIndex] = moved;
                moved.m_liveIndex = m_liveIndex;
                Live.RemoveAt(last);
            }
            else Live.Remove(this);
            m_liveIndex = -1;
            Directions.Want(this);
        }

        // Processing on or off. The component itself stays enabled: switching a sound's filter on or
        // off makes Unity wait for its audio mixer to finish what it's mixing, up to a few ms each
        // time (measured, many times a second), so it's switched once and this flag says whether the
        // callback does anything. Off, a sound passes straight through.
        private volatile bool m_active = true;
        internal bool Active
        {
            get => m_active;
            set
            {
                if (m_active == value) return;
                m_active = value;
                if (value) { m_primed = false; Dormant = false; }
                NativeChanged(false, value);
                Pan();
            }
        }

        private volatile bool m_relayEnabled = true;

        private void OnEnable()
        {
            m_relayEnabled = true;
            m_primed = false;
            NativeChanged(false, true);
            Pan();
        }

        private void OnDisable()
        {
            m_relayEnabled = false;
            NativeChanged();
            Pan();
        }

        internal bool ToneDiffers(Tone tone) =>
            Mathf.Abs(m_targetCutoff - tone.Cut) > 1f || m_targetTop != tone.Top;

        internal void Set(float gain, Tone tone, bool snap)
        {
            if (Plugin.DebugLog != null && Plugin.DebugLog.Value)
                AcousticTrace.Record(this, m_targetGain, m_targetCutoff, gain, tone.Cut);
            bool changed = m_targetGain != gain || m_targetCutoff != tone.Cut || m_targetTop != tone.Top;
            m_targetGain = gain;
            m_targetCutoff = tone.Cut;
            m_targetTop = tone.Top;
            if (snap) m_snap = true;
            if (changed || snap) NativeChanged(snap);
            // A building change or a door: checked first (Batch), but faded in with the normal
            // smoothing like any other change, not snapped (a door is followed as it swings).
            if (FastGeometryResponse) FastGeometryResponse = false;
        }

        internal float TargetGain => m_targetGain;
        internal float TargetCutoff => m_targetCutoff;
        // Observed DSP state, sampled on the main thread for debug only.
        internal float DspGain => m_native?.Gain ?? m_gain;
        internal float DspCutoff => m_native?.Cutoff ?? m_cutoff;
        internal float EstimatedCompositeGain => m_targetGain * DistanceGain * SourceLevel;
        internal float EstimatedCompositeCutoff => Mathf.Min(m_targetCutoff, AirCutoff);

        internal void SetDirection(Vector3 d)
        {
            if (m_dx == d.x && m_dy == d.y && m_dz == d.z) return;
            m_dx = d.x; m_dy = d.y; m_dz = d.z;
            NativeChanged();
        }

        private float m_hdrRadius=1f;
        private bool m_hdrRoute;
        internal void RefreshHdr()
        {
            var voice=m_native;
            if(voice==null||!m_hdrRoute||Source==null)return;
            float scale=HdrProfiles.ClipScale(Source.clip,out bool cached);
            voice.SetHdrMetadata((Cue?1f:m_hdrRadius)*scale,cached);
        }
        private volatile NativeAudio.Voice m_native;
        private PooledSoundRelay m_nativeRelay;
        // 0: untouched, 1: native state, 2: managed state already used.
        private int m_dspRoute;

        private NativeAudio.Inputs NativeInputs(bool snap, bool prime)
        {
            int flags = m_hrtf ? NativeAudio.Hrtf : 0;
            if (Stereo) flags |= NativeAudio.Stereo;
            if (snap) flags |= NativeAudio.Snap;
            if (prime) flags |= NativeAudio.Prime;
            if (m_active && (ReferenceEquals(m_nativeRelay, null) || (m_relayEnabled && m_nativeRelay.Armed)))
                flags |= NativeAudio.Active;
            return new NativeAudio.Inputs
            {
                Flags = flags, Gain = m_targetGain * DistanceGain * SourceLevel,
                Cutoff = m_targetCutoff, Air = AirDistance, Dip = GroundDipDb, Hz = GroundDipHz,
                X = m_dx, Y = m_dy, Z = m_dz, Width = Width, Top = m_targetTop
            };
        }

        private void TryNativeBind()
        {
            if (!NativeAudio.Available || Source == null ||
                System.Threading.Volatile.Read(ref m_dspRoute) != 0) return;
            Source.TryGetComponent<PooledSoundRelay>(out m_nativeRelay);
            Component owner = ReferenceEquals(m_nativeRelay, null) ? (Component)this : m_nativeRelay;
            bool engineHook=NativeAudio.EngineHookAvailable;
            var group = engineHook ? Source.outputAudioMixerGroup : null;
            m_hdrRoute=group!=null&&group.name=="SFX";
            NativeAudio.Voice voice = NativeAudio.Voice.Create(owner, NativeInputs(m_snap, !m_primed), engineHook ? Source.GetInstanceID() : 0, m_hdrRoute);
            if (voice == null) return;
            m_native = voice;
            if (System.Threading.Interlocked.CompareExchange(ref m_dspRoute, 1, 0) != 0)
            {
                m_native = null; voice.Dispose(); return;
            }
            RefreshHdr();voice.Enable();
        }

        internal void NativeChanged(bool snap = false, bool prime = false)
        {
            NativeAudio.Voice voice = m_native;
            if (voice != null) voice.Publish(NativeInputs(snap, prime));
        }

        internal void NativeDetach()
        {
            NativeAudio.Voice voice = m_native;
            m_native = null;
            if (voice != null) voice.Dispose();
        }

        internal static void DetachNativeAll()
        {
            foreach (AcousticFilter f in Live) if (f != null) f.NativeDetach();
        }

        // HRTF switched off: every live sound gets Unity's own panning back.
        internal static void ReleaseHrtf()
        {
            foreach (AcousticFilter f in Live)
            {
                if (f == null) continue;
                f.Hrtf = false;
                if (f.BaseSpread >= 0f && f.Source != null) f.Source.spread = f.BaseSpread;
                f.BaseSpread = -1f;
            }
        }

        // The mod switched off: every live sound back to untouched, and no callbacks.
        internal static void ReleaseAll()
        {
            ReleaseHrtf();
            foreach (AcousticFilter f in Live)
            {
                if (f == null) continue;
                f.Set(1f, 22000f, false);
                f.DistanceGain = 1f;
                f.ClearAir();
                f.Placed = false;
                f.RouteSpread = 0f;
                f.AnalyticActive = false;
                f.AnalyticPoseValid = false;
                f.AnalyticHasPortal = false;
                f.AnalyticWall = null;
                f.AnalyticIndirectGain = 0f;
                f.Physical(false);
                if (f.OwnReverbMix >= 0f && f.Source != null) { f.Source.reverbZoneMix = f.OwnReverbMix; f.OwnReverbMix = -1f; }
                f.SourceLevel = 1f;
                if (f.enabled) f.enabled = false; // the mod off: no callbacks at all
            }
            Budget.Clear();
        }

        // Debug: what this filter is doing to the sound right now.
        internal string Explain() =>
            "gain " + m_targetGain.ToString("F2") + ", cut " + m_targetCutoff.ToString("F0") + ", air " + AirCutoff.ToString("F0") +
            ", distance " + DistanceGain.ToString("F2") + (SourceLevel < .999f ? ", level " + (20f * Mathf.Log10(Mathf.Max(1e-5f, SourceLevel))).ToString("F0") + " dB" : "") + (m_physical ? " (game's range " + m_origMax.ToString("F0") + " m)" : "") + ", width " + Width.ToString("F2") +
            (Source != null ? ", " + Source.rolloffMode + " " + Source.minDistance.ToString("F0") + "-" + Source.maxDistance.ToString("F0") + " m" : "");

        // Realistic distance: how far a sound carries depends on how loud it is. The game's own range
        // for it is what says that (a sconce's crackle is set to a few metres, a hearth to 10, a troll's
        // roar to 50). Within it, the inverse-distance law (6 dB each time the distance doubles); past
        // it, 6 dB more each doubling (12 in all), so a quiet sound still reaches far, just quietly,
        // instead of being cut off (vanilla) or holding its level for ever. The extra past the range is
        // a choice for the game, not from a source: what the game's range means is "quiet by here".
        // A fire's loop isn't: its level already comes from its range (SourceLevel, Area.FireLevelFromRange),
        // so the extra past it would count the range twice and leave a sconce too quiet.
        internal float PastRange(float dist)
        {
            if (!m_physical || FireLoop || m_origMax <= 0f || dist <= m_origMax) return 1f;
            return m_origMax / dist;
        }

        // Realistic distance (setting): the game's rolloff (linear and custom curves that reach silence
        // within a few metres, logarithmic ones that stop getting quieter at their range) replaced by
        // the inverse-distance law, 6 dB quieter each time the distance doubles, from the game's own
        // full-volume distance, out to 200 times that, as Unity's own fall-off (from the listener, at
        // your character's head as the game has it). Unity's Doppler off (it blipped whenever the
        // listener jumped): ours instead (Doppler.cs). The game's settings are kept and put back.
        private bool m_physical;
        private AudioRolloffMode m_origMode;
        private AnimationCurve m_origCurve;
        private float m_origMin, m_origMax, m_origDoppler;
        // Actual sound range authored in Valheim's AudioSource, even after
        // Realistic distance temporarily expands Unity's maxDistance.
        internal float AuthoredMaxDistance => m_physical ? m_origMax :
            Source != null ? Source.maxDistance : 0f;
        internal bool FireLoop;
        // A line source (the sea along its shore): spreads over a cylinder, not a sphere, so it drops
        // 3 dB per doubling of distance instead of 6 (Hong Kong EPD, noise basics). As Unity's custom
        // fall-off: sqrt(min / r) past the game's full-volume distance.
        private static AnimationCurve s_line;
        private bool m_line;
        private static AnimationCurve Line()
        {
            if (s_line != null) return s_line;
            var keys = new Keyframe[40];
            for (int i = 0; i < keys.Length; i++)
            {
                float x = Mathf.Pow(200f, i / (keys.Length - 1f)) / 200f; // 1/200 .. 1 of the range, log-spaced
                keys[i] = new Keyframe(x, Mathf.Min(1f, Mathf.Sqrt(1f / 200f / x)));
            }
            s_line = new AnimationCurve(keys);
            for (int i = 0; i < keys.Length; i++) s_line.SmoothTangents(i, 0f);
            return s_line;
        }

        internal void Physical(bool on, bool line = false)
        {
            if ((on == m_physical && (!on || line == m_line)) || Source == null) return;
            if (on && m_physical) Physical(false); // switching shape: back to the game's first
            if (on)
            {
                m_origMode = Source.rolloffMode;
                m_origCurve = m_origMode == AudioRolloffMode.Custom ? Source.GetCustomCurve(AudioSourceCurveType.CustomRolloff) : null;
                m_origMin = Source.minDistance;
                m_origMax = Source.maxDistance;
                m_origDoppler = Source.dopplerLevel;
                float min = Mathf.Max(.5f, m_origMin), max = min * 200f;
                if (m_origDoppler != 0f) Source.dopplerLevel = 0f;
                if (m_origMin != min) Source.minDistance = min;
                if (m_origMax != max) Source.maxDistance = max;
                if (line)
                {
                    Source.rolloffMode = AudioRolloffMode.Custom;
                    Source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, Line());
                }
                else if (m_origMode != AudioRolloffMode.Logarithmic) Source.rolloffMode = AudioRolloffMode.Logarithmic;
                m_line = line;
            }
            else
            {
                if (m_origCurve != null) Source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, m_origCurve);
                Source.rolloffMode = m_origMode;
                Source.minDistance = m_origMin;
                Source.maxDistance = m_origMax;
                Source.dopplerLevel = m_origDoppler;
                m_origCurve = null;
                Doppler = 1f;
                if (OtherPitchKnown) { Source.pitch = OtherBase; OtherPitchKnown = false; } // our shift taken back
            }
            m_physical = on;
        }

        internal static string Format()
        {
            if (NativeAudio.Available)
            {
                NativeAudio.WireObservedFormat(out int ch, out int len);
                if (ch > 0) { s_channels = ch; s_length = len; }
            }
            string r = s_channels > 0 ? "filter sees " + s_channels + " channel(s), " + s_length + " samples per buffer at " + s_rate + " Hz" : "filter not run yet";
            return r + ", " + Live.Count + " sounds known";
        }

        // Debug (Budget, with Debug log on): this sound's level going in and coming out, to see
        // what the processing does to loudness. Sums of squares since the last report.
        private static volatile bool s_meter;
        internal static bool Meter
        {
            get => s_meter;
            set
            {
                if (s_meter == value) return;
                s_meter = value;
                NativeAudio.SetDiagnostics(value, Diagnostics);
            }
        }
        private volatile AudioMeterHistory m_meterHistory;
        internal void EnsureMeterHistory()
        {
            NativeAudio.Voice voice = m_native;
            if (voice != null) { voice.EnsureMeter(); return; }
            if (m_meterHistory == null) m_meterHistory = new AudioMeterHistory();
        }
        internal void ReadMeterHistory(out double input, out double output,
                                       out long samples, out long dropped)
        {
            NativeAudio.Voice voice = m_native;
            if (voice != null) { voice.ReadMeter(out input, out output, out samples, out dropped); return; }
            AudioMeterHistory history = m_meterHistory;
            if (history == null) { input = output = 0d; samples = dropped = 0; return; }
            history.Read(out input, out output, out samples, out dropped);
        }
        internal float LastInputRms, LastOutputRms, LastProcessingDb;
        internal long LastDroppedMeterPackets;
        internal long LastMeterSamples;


        private static double Energy(float[] d)
        {
            double e = 0d;
            for (int i = 0; i < d.Length; i++) e += d[i] * d[i];
            return e;
        }

        internal void ReadRelay(float[] data, int channels)
        {
            if (m_relayEnabled) OnAudioFilterRead(data, channels);
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            // Disabling processing must actually leave the original source
            // untouched, rather than applying stale DSP gain/occlusion.
            if (!m_active) return;
            if (NativeAudio.Available)
            {
                int route = System.Threading.Volatile.Read(ref m_dspRoute);
                if (route == 0)
                {
                    int old = System.Threading.Interlocked.CompareExchange(ref m_dspRoute, 2, 0);
                    route = old == 0 ? 2 : old;
                    if (old == 0) NativeAudio.NoteLegacyVoice();
                }
                if (route == 1)
                {
                    // Same native state even on a graph created before the
                    // descriptor hook, or an unsupported native layout.
                    m_native?.Read(data, channels);
                    return;
                }
            }
            AudioMeterHistory meterHistory = m_meterHistory;
            bool meter = Meter && meterHistory != null, diagnostic = Diagnostics;
            bool timed = diagnostic || meter;
            long t0 = timed ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            double beforeEnergy = meter ? Energy(data) : 0d;
            float target = m_targetGain * DistanceGain * SourceLevel;
            bool silent = m_gain < 1e-4f && target < 1e-4f;
            if (silent)
            {
                System.Array.Clear(data, 0, data.Length);
                m_gain = target;
                System.Array.Clear(m_state, 0, LowState);
                m_primed = false;
            }
            else Process(data, channels);
            if (!timed) return;
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (meter) meterHistory.Publish(beforeEnergy, Energy(data), data.Length);
            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (diagnostic)
            {
                long duration = t2 - t0;
                long prior = System.Threading.Interlocked.Read(ref s_peakCallbackTicks);
                while (duration > prior)
                {
                    long observed = System.Threading.Interlocked.CompareExchange(
                        ref s_peakCallbackTicks, duration, prior);
                    if (observed == prior) break;
                    prior = observed;
                }
            }
            System.Threading.Interlocked.Add(ref s_ticks, t2 - t0);
            System.Threading.Interlocked.Increment(ref s_calls);
            bool hrtf = m_hrtf && channels == 2;
            if (hrtf && !silent) System.Threading.Interlocked.Increment(ref s_hrtfCalls);
            if (diagnostic)
            {
                if (silent) System.Threading.Interlocked.Increment(ref s_callsSilent);
                else if (hrtf)
                {
                    System.Threading.Interlocked.Add(ref s_ticksFull, t1 - t0);
                    System.Threading.Interlocked.Increment(ref s_callsFull);
                }
                else
                {
                    System.Threading.Interlocked.Add(ref s_ticksPlain, t1 - t0);
                    System.Threading.Interlocked.Increment(ref s_callsPlain);
                }
            }
        }

        private void Process(float[] data, int channels)
        {
            s_channels = channels;
            s_length = data.Length;
            // Audio callbacks normally contain full frames, but an empty
            // or malformed buffer must never reach 1/frames processing.
            if (channels <= 0 || channels > MaxChannels || data.Length < channels ||
                data.Length % channels != 0) return;
            float tg = m_targetGain * DistanceGain * SourceLevel;
            float tc = m_targetCutoff, tt = m_targetTop;
            bool restartAir = false;
            if (m_snap)
            {
                m_snap = false;
                m_gain = tg; m_cutoff = tc; m_top = tt;
                for (int c = 0; c < LowState; c++) m_state[c] = 0f;
                m_primed = false;
                restartAir = true;
            }

            if (m_hrtf && channels == 2)
            {
                Spatialize(data, channels, tg, tc, tt);
                return;
            }
            int frames = data.Length / channels;
            float glide = Glide(frames);
            bool air = AirFilter(glide, restartAir), dip = DipFilter(glide, restartAir);
            m_primed = false;
            if (!air && !dip && m_gain >= .999f && tg >= .999f && m_cutoff >= 20000f && tc >= 20000f && m_top >= .999f && tt >= .999f)
            {
                // Untouched; the filter state follows the signal so closing it later doesn't click.
                for (int c = 0; c < channels && data.Length >= channels; c++) m_state[c] = m_state[c + MaxChannels] = data[data.Length - channels + c];
                return;
            }
            SmoothOcclusion(glide, tg, tc, tt, out float g0, out float g1, out SpectralPaths.Shelves f);
            float a1 = f.A1, a2 = f.A2, d1 = f.D1, d2 = f.D2;
            float inv = 1f / frames, dg = g1 - g0;
            // Through pointers: Mono checks the bounds of every array access, twice per sample per
            // channel here, and the audio thread runs this for every processed sound.
            unsafe
            {
                fixed (float* d = data, st = m_state)
                {
                    for (int i = 0, k = 0; i < frames; i++)
                    {
                        float g = g0 + dg * i * inv;
                        for (int c = 0; c < channels; c++, k++)
                        {
                            float x = d[k], l1 = st[c] += a1 * (x - st[c]);
                            float y = l1 + d1 * (x - l1);
                            float l2 = st[c + MaxChannels] += a2 * (y - st[c + MaxChannels]);
                            d[k] = (l2 + d2 * (y - l2)) * g;
                        }
                    }
                    if (air)
                        for (int c = 0; c < channels; c++) Air(d + c, channels, frames, st + AirCoefficients, st + AirHistory + c * (AirTaps - 1), m_airGroups);
                    if (dip)
                        for (int c = 0; c < channels; c++) Dip(d + c, channels, frames, st + DipCoefficients, st + DipState + 2 * c);
                }
            }
        }

        // One identical state transition for plain DSP and binaural DSP.
        // Deliberately preserve the published arithmetic and evaluation order:
        // no retuning or alternate smoothing formula is introduced here.
        private void SmoothOcclusion(float glide, float tg, float tc, float tt,
            out float g0, out float g1, out SpectralPaths.Shelves shelves)
        {
            g0 = m_gain;
            g1 = Mathf.Abs(tg - m_gain) < 1e-4f
                ? tg : m_gain + (tg - m_gain) * glide;
            m_cutoff = AcousticMath.LogLerp(m_cutoff, tc, glide);
            m_gain = g1;
            if (m_top != tt) m_top = AcousticMath.LogLerp(Mathf.Max(1e-6f, m_top), Mathf.Max(1e-6f, tt), glide);
            if (m_shelfCutoff != m_cutoff || m_shelfTop != m_top || m_shelfRate != s_rate)
            {
                m_shelfCutoff = m_cutoff; m_shelfTop = m_top; m_shelfRate = s_rate;
                m_shelves = SpectralPaths.ShelvesFor(m_cutoff, m_top, s_rate);
            }
            shelves = m_shelves;
        }

        private void Spatialize(float[] dataArr, int ch, float tg, float tc, float tt)
        {
            int frames = dataArr.Length / ch;
            if (frames == 0) return;

            // Same gain, cutoff and filter-coefficient transition as
            // non-HRTF signals; only the spatial processing afterward differs.
            float glide = Glide(frames);
            SmoothOcclusion(glide, tg, tc, tt, out float g0, out float g1,
                out SpectralPaths.Shelves f);
            float a1 = f.A1, a2 = f.A2, d1 = f.D1, d2 = f.D2;

            Ears ears = Ears.Current;
            if (ears == null) return;
            bool stereo = Stereo, start = !m_primed;
            if (start)
            {
                // Starting (a new sound, or a pooled one played again): everything starts from this
                // buffer's first sample, not from whatever it held when it last ran (old audio read out
                // for the first half millisecond: a tick at the start).
                m_primed = true;
                m_mono = m_mono2 = (dataArr[0] + dataArr[1]) * .5f; // the HRTF only runs on two channels
                m_side = m_side2 = stereo ? (dataArr[0] - dataArr[1]) * .5f : 0f;
            }
            float[] scratch = t_mono;
            if (scratch == null || scratch.Length < 2 * frames) t_mono = scratch = new float[2 * frames];

            // the loop works on locals and pointers (the audio thread's hot path: no field access, no
            // calls, no bounds checks)
            float mono = m_mono, mono2 = m_mono2, sideS = m_side, side2 = m_side2;
            float invF = 1f / frames, dg = g1 - g0;
            unsafe
            {
            fixed (float* data = dataArr, monos = scratch, st = m_state)
            {
                float* sides = monos + frames;
                for (int i = 0, k = 0; i < frames; i++, k += 2)
                {
                    float g = g0 + dg * (i * invF);
                    float m = (data[k] + data[k + 1]) * .5f;
                    mono += a1 * (m - mono);
                    float y = mono + d1 * (m - mono);
                    mono2 += a2 * (y - mono2);
                    monos[i] = (mono2 + d2 * (y - mono2)) * g;
                    // Stereo clips keep their width: the difference between their channels rides on top,
                    // muffled like the rest (mono clips have none).
                    if (!stereo) continue;
                    float side = (data[k] - data[k + 1]) * .5f;
                    sideS += a1 * (side - sideS);
                    y = sideS + d1 * (side - sideS);
                    side2 += a2 * (y - side2);
                    sides[i] = (side2 + d2 * (y - side2)) * g;
                }
                if (AirFilter(glide, start))
                {
                    Air(monos, 1, frames, st + AirCoefficients, st + AirHistory, m_airGroups);
                    if (stereo) Air(sides, 1, frames, st + AirCoefficients, st + AirHistory + AirTaps - 1, m_airGroups);
                }
                if (DipFilter(glide, start))
                {
                    Dip(monos, 1, frames, st + DipCoefficients, st + DipState);
                    if (stereo) Dip(sides, 1, frames, st + DipCoefficients, st + DipState + 2);
                }
                // a wide source gets less direction
                m_ears.Process(ears, monos, stereo ? sides : null, data, frames,
                    Mathf.Clamp(m_dx, -1f, 1f), Mathf.Clamp(m_dy, -1f, 1f), Mathf.Clamp(m_dz, -1f, 1f),
                    Mathf.Clamp01((1f - Width) * Strength), start);
            }
            }
            m_mono = mono; m_mono2 = mono2; m_side = sideS; m_side2 = side2;
        }

        // How far toward the target one buffer moves: a 0.15 s time constant whatever the buffer size.
        [System.ThreadStatic] private static int t_glideFrames, t_glideRate;
        [System.ThreadStatic] private static float t_glide;
        private static float Glide(int frames)
        {
            int rate = s_rate;
            if (t_glideFrames != frames || t_glideRate != rate)
            {
                t_glideFrames = frames; t_glideRate = rate;
                t_glide = 1f - Mathf.Exp(-frames / (.15f * rate));
            }
            return t_glide;
        }
    }
}
