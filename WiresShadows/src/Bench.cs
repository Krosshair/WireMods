using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // The benchmark (Testing -> Benchmark): frame time where you stand, with each part of the mod left
    // out for a moment and the whole mod against Valheim's lighting. The world keeps running, so stand
    // still and keep the same view. Each part is left out three times, always between two runs of the
    // full mod, so a frame time that drifts cancels out and the three differences show how far the
    // result can be trusted. Every run records the frame, the main thread by Unity stage (BenchStages)
    // and the GPU by pass (GpuBench); Bench.Report sets them out.
    internal sealed partial class Bench : MonoBehaviour
    {
        private enum Step { Full, Moving, Batching, Hidden, Tiled, Lit, Flicker, Cached, Vanilla, Sun, AO, Contact, Shading, Clouds }
        private static readonly string[] Names = {
            "Shadows ON", "moving shadows left out", "batching off", "Occlusion culling off",
            "Lights in one pass off", "Weather lit in one pass off", "Flicker culling off",
            "light shadows on Valheim's", "Shadows OFF", "Sun cascade selection flipped",
            "AO left out", "contact shadows left out", "enhanced shading left out", "cloud shadows flipped" };
        private static readonly string[] Labels = {
            "", "Moving shadows", "Batching (on screen and in the sun's shadows)", "Occlusion culling",
            "Lights in one pass", "Weather lit in one pass", "Flicker culling", "Light shadows, against Valheim's", "",
            "Sun cascade selection", "Ambient occlusion", "Contact shadows", "Enhanced shading (Burley diffuse, weather facing)", "Cloud shadows" };

        private sealed class Part
        {
            internal Step Step; internal string Label; internal bool Saves, OnInFull, Vanilla;
            internal readonly List<int> Idx = new List<int>();
        }
        private const int Pairs = 3;
        private const float Window = 1.2f, Settle = .4f;
        private const float CachedSettle = 1.5f; // lights take a change of shadows at the next 1 s ranking (Reassign), then a little
        private const float MaxWait = 30f; // s a phase waits for batching or shadow maps at most
        private const float Quiet = 1.25f; // no map drawn for longer than one 1 s ranking: all drawn

        private bool _wasClouds, _full;
        private bool _wasShader, _wasCached, _wasAO, _wasContact, _wasBurley, _wasFacing, _wasHidden, _wasTiled, _wasLit, _wasFlicker, _wasSun;
        private float _start, _settleNow, _drawingAt, _doneAt, _runStart, _collectAt;
        private int _phase;
        private Step[] _steps;
        private bool[] _warmUp;
        private List<Part> _parts;
        private double[] _ms;
        private double[][] _stage;
        private string[] _blockName;
        private readonly List<float> _frameMs = new List<float>(512);
        private string _result;
        private GUIStyle _style;
        private bool _restored, _waitMaps, _waitBatches, _collecting, _sampling;
        private float _sampleStart;
        private Step Now => _steps[_phase];
        private string PhaseName => "[" + _phase + "] " + Names[(int)Now];

        private void Start()
        {
            Plugin.BenchRunning = true;
            _wasShader = Plugin.UseShader.Value; _wasCached = Plugin.CachedShadows;
            _wasAO = Plugin.ModAO.Value; _wasContact = Plugin.ContactShadowsOn.Value; _wasBurley = Plugin.BurleyDiffuse.Value;
            _wasFacing = Plugin.WeatherFacing.Value; _wasHidden = Plugin.OcclusionCulling.Value; _wasTiled = Plugin.TiledLights.Value;
            _wasLit = Plugin.LitParticles.Value; _wasFlicker = Plugin.FlickerCulling.Value;
            _wasSun = Plugin.SunCascadeSelection.Value;
            _wasClouds = Plugin.CloudShadowsOn.Value;
            _full = Plugin.FullBenchmark.Value;
            if (_full)
            {
                Plan();
                GpuBench.Totals.Clear(); GpuBench.Work.Clear();
                BenchStages.Start();
                GpuBench.Start();
            }
            else PlanQuick();
            _ms = new double[_steps.Length];
            _runStart = Time.realtimeSinceStartup;
            Begin(0);
        }

        // The quick one: the mod on, off, off, on. The same view, so the two halves show how far to trust it.
        private void PlanQuick()
        {
            _steps = new[] { Step.Full, Step.Vanilla, Step.Vanilla, Step.Full };
            _warmUp = new bool[_steps.Length];
        }

        // what is left out, in order, each between two full runs
        private void Plan()
        {
            _parts = new List<Part>();
            void Add(Step s, bool saves, bool on, bool include = true)
            { if (include) _parts.Add(new Part { Step = s, Label = Labels[(int)s], Saves = saves, OnInFull = on }); }
            Add(Step.AO, false, true, _wasAO);
            Add(Step.Contact, false, true, _wasContact);
            Add(Step.Shading, false, true, _wasBurley || _wasFacing);
            Add(Step.Clouds, false, _wasClouds);
            Add(Step.Batching, true, true);
            Add(Step.Hidden, true, true, _wasHidden);
            Add(Step.Sun, true, _wasSun);
            Add(Step.Moving, false, true);
            Add(Step.Tiled, true, true, _wasTiled);
            Add(Step.Lit, true, true, _wasLit);
            Add(Step.Flicker, true, true, _wasFlicker);
            Add(Step.Cached, true, true);
            _parts.Add(new Part { Step = Step.Vanilla, Label = "The whole mod, against Valheim's lighting", Saves = true, OnInFull = true, Vanilla = true });

            var steps = new List<Step>(); var warm = new List<bool>();
            void Block(Step s, bool w) { steps.Add(s); warm.Add(w); }
            Block(Step.Full, true); // settles the first batches and maps; not counted
            Block(Step.Full, false);
            foreach (Part part in _parts)
                for (int k = 0; k < Pairs; k++)
                {
                    part.Idx.Add(steps.Count);
                    Block(part.Step, false);
                    Block(Step.Full, false);
                }
            _steps = steps.ToArray(); _warmUp = warm.ToArray();
            _stage = new double[_steps.Length][]; _blockName = new string[_steps.Length];
        }

        private static void Set(BepInEx.Configuration.ConfigEntry<bool> e, bool v) { if (e != null && e.Value != v) e.Value = v; }

        // Everything back as the player has it.
        private void Normal()
        {
            Set(Plugin.ModAO, _wasAO); Set(Plugin.ContactShadowsOn, _wasContact); Set(Plugin.BurleyDiffuse, _wasBurley); Set(Plugin.WeatherFacing, _wasFacing);
            Set(Plugin.SunCascadeSelection, _wasSun); Set(Plugin.OcclusionCulling, _wasHidden); Set(Plugin.TiledLights, _wasTiled); Set(Plugin.LitParticles, _wasLit);
            Set(Plugin.FlickerCulling, _wasFlicker); Set(Plugin.CloudShadowsOn, _wasClouds);
            if (Plugin.BenchNoMoving) { Plugin.BenchNoMoving = false; ShadowCache.BenchmarkMovingBack(); }
            Instancing.BenchVanilla = false; Instancing.Pause(false);
            Plugin.CachedShadows = _wasCached; Plugin.BenchKeepMaps = false;
            if (Plugin.UseShader.Value != _wasShader) Plugin.UseShader.Value = _wasShader;
        }

        private void Begin(int phase)
        {
            Step was = phase > 0 ? _steps[phase - 1] : Step.Full;
            _phase = phase;
            _sampling = false;
            _sampleStart = 0f;
            bool same = phase > 0 && Now == was;
            _waitMaps = !same && Now == Step.Full && (was == Step.Cached || was == Step.Vanilla);
            _waitBatches = !same && Now == Step.Full && (phase == 0 || was == Step.Vanilla || was == Step.Batching);
            if (!same)
            {
                Normal();
                switch (Now)
                {
                    case Step.AO: Set(Plugin.ModAO, false); break;
                    case Step.Contact: Set(Plugin.ContactShadowsOn, false); break;
                    case Step.Shading: Set(Plugin.BurleyDiffuse, false); Set(Plugin.WeatherFacing, false); break;
                    case Step.Clouds: Set(Plugin.CloudShadowsOn, !_wasClouds); break;
                    case Step.Moving: Plugin.BenchNoMoving = true; break;
                    case Step.Batching: Instancing.Pause(true); break; // Valheim draws them, the lights still take them from the batches
                    case Step.Hidden: Set(Plugin.OcclusionCulling, false); break;
                    case Step.Sun: Set(Plugin.SunCascadeSelection, !_wasSun); break;
                    case Step.Tiled: Set(Plugin.TiledLights, false); break;
                    case Step.Lit: Set(Plugin.LitParticles, false); break;
                    case Step.Flicker: Set(Plugin.FlickerCulling, false); break;
                    case Step.Cached: Plugin.BenchKeepMaps = true; Plugin.CachedShadows = false; break;
                    case Step.Vanilla:
                        Instancing.BenchVanilla = true; Instancing.Pause(true);
                        Plugin.BenchKeepMaps = true; Plugin.CachedShadows = false; Plugin.UseShader.Value = false; break;
                }
            }
            bool maps = !same && (Now == Step.Cached || Now == Step.Vanilla || was == Step.Cached || was == Step.Vanilla);
            if (!same && (maps || Now == Step.Moving || was == Step.Moving || Now == Step.Flicker || was == Step.Flicker)) ShadowCache.ReassignNow();
            _settleNow = maps ? CachedSettle : Settle;
            _start = Time.realtimeSinceStartup; _drawingAt = _start;
            _frameMs.Clear();
        }

        private void Update()
        {
            GpuBench.Tick();
            if (_collecting) { Collect(); return; }
            if (_result != null)
            {
                if (Time.realtimeSinceStartup - _doneAt > 15f) Destroy(this);
                return;
            }
            float t = Time.realtimeSinceStartup - _start;
            if (ShadowCache.Drawing) _drawingAt = Time.realtimeSinceStartup;
            if (t < _settleNow) return;
            if (!_sampling && t < MaxWait)
            {
                // every piece taken over before the batches are measured, and every map drawn again
                bool batches = _waitBatches && Instancing.Busy;
                bool maps = _waitMaps && (Time.realtimeSinceStartup - _drawingAt < Quiet);
                if (batches || maps) { _settleNow = t; return; }
            }
            if (!_sampling)
            {
                _sampling = true;
                _sampleStart = t;
                if (_full) { BenchStages.Begin(); GpuBench.BeginWindow(PhaseName + " measured"); }
            }
            _frameMs.Add(Time.unscaledDeltaTime * 1000f);
            if (t < _sampleStart + Window) return;
            if (_full)
            {
                _stage[_phase] = BenchStages.End();
                _blockName[_phase] = PhaseName + " measured";
                GpuBench.EndWindow();
            }
            _frameMs.Sort();
            _ms[_phase] = _frameMs[_frameMs.Count / 2];
            if (_phase < _steps.Length - 1) { Begin(_phase + 1); return; }
            if (!_full) { _result = QuickResult(); _doneAt = Time.realtimeSinceStartup; Restore(); return; }
            _collecting = true; _collectAt = Time.realtimeSinceStartup; // the GPU numbers of the last window arrive a little later
        }

        private static string Ms(double ms) => ms.ToString("0.00") + " ms (" + (1000 / ms).ToString("0") + " fps)";

        // the mod on (first and last run) against off (the two in the middle)
        private string QuickResult()
        {
            double on = (_ms[0] + _ms[3]) / 2, off = (_ms[1] + _ms[2]) / 2, saved = off - on;
            string verdict = System.Math.Abs(saved) < 0.05 ? "no difference" : saved > 0 ? "the mod saves " + saved.ToString("0.00") + " ms" : "the mod costs " + (-saved).ToString("0.00") + " ms";
            return "Shadows ON " + Ms(on) + ", Shadows OFF " + Ms(off) + ": " + verdict +
                "\nRuns: " + _ms[0].ToString("0.00") + ", " + _ms[1].ToString("0.00") + ", " + _ms[2].ToString("0.00") + ", " + _ms[3].ToString("0.00") + " ms (on, off, off, on)";
        }

        private void Collect()
        {
            bool got = GpuBench.Totals.ContainsKey(_blockName[_steps.Length - 1]) || !GpuBench.Active;
            if (!got && Time.realtimeSinceStartup - _collectAt <= 4f) return;
            _collecting = false;
            _result = Finish();
            _doneAt = Time.realtimeSinceStartup;
            Restore();
        }

        // Also on quitting or turning the benchmark off midway.
        private void OnDestroy() => Restore();

        private void Restore()
        {
            if (_restored) return;
            _restored = true;
            if (_full) { GpuBench.Stop(); BenchStages.Stop(); }
            Plugin.BenchRunning = false;
            Normal();
            Plugin.Benchmark.Value = false;
            Plugin.FullBenchmark.Value = false;
        }

        private void OnGUI()
        {
            if (_style == null)
                _style = new GUIStyle(GUI.skin.box) { fontSize = 18, alignment = TextAnchor.MiddleLeft, wordWrap = true, padding = new RectOffset(12, 12, 8, 8) };
            string text;
            if (_result != null) text = "Wire's Shadows benchmark done\n" + _result;
            else
            {
                float t = Time.realtimeSinceStartup - _start;
                string stage = !_sampling ? "settling" : "measuring";
                float remaining = Mathf.Max(0f, _settleNow + Window - t) + (_steps.Length - _phase - 1) * (Settle + Window + .3f);
                text = "Wire's Shadows benchmark: " + PhaseName + " (run " + (_phase + 1) + "/" + _steps.Length + "), " + stage +
                       "\nAbout " + Mathf.CeilToInt(remaining) + " s left. Keep the same view and position.";
            }
            GUI.Box(new Rect(20, 20, 760, _result != null ? (_full ? 640 : 170) : 95), text, _style);
        }
    }
}
