using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // The benchmark (Testing -> Benchmark): frame time where you stand with the mod on, then off, off, on.
    // The world keeps running, so stand still and keep the same view. The two halves show how far to
    // trust the result.
    // The 1% low is the average of the slowest 1% of frames.
    internal sealed class Bench : MonoBehaviour
    {
        private enum Step { Full, Vanilla }

        private const float Window = 1.2f, Settle = .4f;
        private const int MinFrames = 500; // a run: on and off then have 1000 each, so 1% is 10 frames
        private const float CachedSettle = 1.5f; // lights take a change of shadows at the next 1 s ranking (Reassign), then a little
        private const float MaxWait = 30f; // s a phase waits for batching or shadow maps at most
        private const float Quiet = 1.25f; // no map drawn for longer than one 1 s ranking: all drawn

        private bool _wasShader, _wasCached;
        private float _start, _settleNow, _drawingAt, _doneAt, _sampleStart;
        private int _phase;
        private Step[] _steps;
        private double[] _ms;
        private readonly List<float> _frameMs = new List<float>(1024);
        private readonly List<float> _on = new List<float>(2048), _off = new List<float>(2048); // every frame measured
        private string _result;
        private GUIStyle _style;
        private bool _restored, _waitMaps, _waitBatches, _sampling;
        private Step Now => _steps[_phase];
        private string PhaseName => Now == Step.Full ? "Shadows ON" : "Shadows OFF";

        private void Start()
        {
            Plugin.BenchRunning = true;
            _wasShader = Plugin.UseShader.Value; _wasCached = Plugin.CachedShadows;
            _steps = new[] { Step.Full, Step.Vanilla, Step.Vanilla, Step.Full };
            _ms = new double[_steps.Length];
            Begin(0);
        }

        private static void Set(BepInEx.Configuration.ConfigEntry<bool> e, bool v) { if (e != null && e.Value != v) e.Value = v; }

        // Everything back as the player has it.
        private void Normal()
        {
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
            _waitMaps = !same && Now == Step.Full && was == Step.Vanilla;
            _waitBatches = !same && Now == Step.Full && (phase == 0 || was == Step.Vanilla);
            if (!same)
            {
                Normal();
                if (Now == Step.Vanilla)
                {
                    Instancing.BenchVanilla = true; Instancing.Pause(true);
                    Plugin.BenchKeepMaps = true; Plugin.CachedShadows = false; Plugin.UseShader.Value = false;
                }
            }
            bool maps = !same;
            if (maps) ShadowCache.ReassignNow();
            _settleNow = maps ? CachedSettle : Settle;
            _start = Time.realtimeSinceStartup; _drawingAt = _start;
            _frameMs.Clear();
        }

        private void Update()
        {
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
            if (!_sampling) { _sampling = true; _sampleStart = t; }
            _frameMs.Add(Time.unscaledDeltaTime * 1000f);
            if (t < _sampleStart + Window || _frameMs.Count < MinFrames) return;
            (Now == Step.Full ? _on : _off).AddRange(_frameMs);
            _frameMs.Sort();
            _ms[_phase] = _frameMs[_frameMs.Count / 2];
            if (_phase < _steps.Length - 1) { Begin(_phase + 1); return; }
            _result = Result(); _doneAt = Time.realtimeSinceStartup; Restore();
        }

        private static string Ms(double ms) => ms.ToString("0.00") + " ms (" + (1000 / ms).ToString("0") + " fps)";

        // fps over the slowest share of the frames; sorted: fastest first
        private static string Low(List<float> sorted, float share)
        {
            int n = Mathf.Max(1, Mathf.CeilToInt(sorted.Count * share));
            double sum = 0;
            for (int i = sorted.Count - n; i < sorted.Count; i++) sum += sorted[i];
            return (1000 * n / sum).ToString("0") + " fps";
        }

        private static string Lows(List<float> frames)
        {
            frames.Sort();
            return ", 1% low " + Low(frames, .01f);
        }

        // the mod on (first and last run) against off (the two in the middle)
        private string Result()
        {
            double on = (_ms[0] + _ms[3]) / 2, off = (_ms[1] + _ms[2]) / 2, saved = off - on;
            string verdict = System.Math.Abs(saved) < 0.05 ? "no difference" : saved > 0 ? "the mod saves " + saved.ToString("0.00") + " ms" : "the mod costs " + (-saved).ToString("0.00") + " ms";
            return "Shadows ON: " + Ms(on) + Lows(_on) +
                "\nShadows OFF: " + Ms(off) + Lows(_off) +
                "\nOn average " + verdict +
                "\nRuns: " + _ms[0].ToString("0.00") + ", " + _ms[1].ToString("0.00") + ", " + _ms[2].ToString("0.00") + ", " + _ms[3].ToString("0.00") + " ms (on, off, off, on)";
        }

        // Also on quitting or turning the benchmark off midway.
        private void OnDestroy() => Restore();

        private void Restore()
        {
            if (_restored) return;
            _restored = true;
            Plugin.BenchRunning = false;
            Normal();
            Plugin.Benchmark.Value = false;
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
                float frame = Time.smoothDeltaTime, run = Mathf.Max(Window, MinFrames * frame);
                float here = _sampling ? Mathf.Max(_sampleStart + Window - t, (MinFrames - _frameMs.Count) * frame) : Mathf.Max(0f, _settleNow - t) + run;
                float remaining = Mathf.Max(0f, here) + (_steps.Length - _phase - 1) * (Settle + run + .3f);
                text = "Wire's Shadows benchmark: " + PhaseName + " (run " + (_phase + 1) + "/" + _steps.Length + "), " + stage +
                       "\nAbout " + Mathf.CeilToInt(remaining) + " s left. Keep the same view and position.";
            }
            GUI.Box(new Rect(20, 20, 760, _result != null ? 200 : 95), text, _style);
        }
    }
}
