using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace WiresShadows
{
    internal sealed partial class Bench
    {
        // ---- numbers ----
        private double Metric(int i, int m)
        {
            double[] s = _stage[i];
            if (m == 0) return _ms[i];
            if (s == null) return double.NaN;
            if (m == 1) return s[0] + s[1] + s[2] + s[3];
            if (m == 2) return s[BenchStages.RenderFinish];
            return GpuBench.Totals.TryGetValue(_blockName[i], out double[] g) ? g.Sum() : double.NaN;
        }
        private static readonly string[] MetricNames = { "frame time", "main thread without the render finish", "render finish (draw submit + GPU wait)", "GPU (timed passes)" };
        private static readonly string[] MetricShort = { "frame", "CPU", "render", "GPU" };

        // what the part costs per pair: the frame with it on minus the frame with it off
        private List<double> Costs(Part p, int m)
        {
            var list = new List<double>();
            foreach (int i in p.Idx)
            {
                double a = Metric(i - 1, m), b = Metric(i + 1, m), v = Metric(i, m);
                double full = (a + b) / 2;
                double c = p.OnInFull ? full - v : v - full;
                if (!double.IsNaN(c)) list.Add(c);
            }
            return list;
        }

        private static string Count(double v) => v >= 1e6 ? (v / 1e6).ToString("0.0") + "M" : v >= 1e3 ? (v / 1e3).ToString("0.0") + "k" : v.ToString("0");

        private const double FrameNoise = .05, GpuNoise = .03; // ms: what a difference must clear to count (from the spread of repeated full-mod runs)
        private static string Signed(double v) => v.ToString("+0.00;-0.00;0.00");
        private static string Cell(List<double> v, double noise)
        {
            if (v.Count == 0) return "n/a";
            double mean = v.Average(), lo = v.Min(), hi = v.Max();
            string range = " (" + Signed(lo) + " to " + Signed(hi) + ")";
            if (Math.Abs(mean) <= noise) return "no difference" + range;
            bool cost = mean > 0;
            bool all = cost ? lo > noise : hi < -noise;
            string what = cost ? "costs " + mean.ToString("0.00") : "saves " + (-mean).ToString("0.00");
            return (all ? what : "leans: " + what) + " ms" + range;
        }

        private string Finish()
        {
            var r = new StringBuilder();
            var screen = new StringBuilder();
            Vector3 pos = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
            r.AppendLine("Wire's Shadows benchmark, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " (mod " + Plugin.Version + ")");
            r.AppendLine("View " + Screen.width + "x" + Screen.height + ", at (" + pos.x.ToString("F0") + ", " + pos.y.ToString("F0") + ", " + pos.z.ToString("F0") + ")" +
                (EnvMan.instance != null ? ", " + EnvMan.instance.GetCurrentBiome() + ", " + EnvMan.instance.GetCurrentEnvironment().m_name : ""));
            r.AppendLine(_steps.Length + " runs of " + Window.ToString("0.0") + " s in " + (Time.realtimeSinceStartup - _runStart).ToString("0") + " s. Each part: " + Pairs +
                " times left out, each between two runs of the full mod. GPU timers on throughout (their overhead is in every run alike).");
            r.AppendLine("A number is cost = frame with the part on minus off; 'saves' = the part makes it faster. Brackets: the " + Pairs + " repeats' lowest and highest.");
            r.AppendLine("'no difference' = under " + FrameNoise.ToString("0.00") + " ms (GPU " + GpuNoise.ToString("0.00") + "); 'leans' = the average counts but a repeat disagrees. Parts' numbers do not add up exactly.");
            r.AppendLine();

            Part van = _parts.First(p => p.Vanilla);
            r.AppendLine("== The mod against Valheim ==");
            screen.AppendLine("Mod against Valheim (" + (van.Idx.Count) + " repeats):");
            for (int m = 0; m < 4; m++)
            {
                var c = Costs(van, m);
                double on = van.Idx.Select(i => (Metric(i - 1, m) + Metric(i + 1, m)) / 2).Where(x => !double.IsNaN(x)).DefaultIfEmpty(double.NaN).Average();
                double off = van.Idx.Select(i => Metric(i, m)).Where(x => !double.IsNaN(x)).DefaultIfEmpty(double.NaN).Average();
                string line = MetricNames[m] + ": mod " + on.ToString("0.00") + " ms, Valheim " + off.ToString("0.00") + " ms: the mod " + Cell(c, m == 3 ? GpuNoise : FrameNoise);
                r.AppendLine("  " + line);
                if (m == 0 || m == 1 || m == 3) screen.AppendLine("  " + MetricShort[m] + ": mod " + on.ToString("0.00") + ", Valheim " + off.ToString("0.00") + ": " + Cell(c, m == 3 ? GpuNoise : FrameNoise));
            }
            r.AppendLine();
            r.AppendLine("  Main thread by Unity stage, ms per frame (mod / Valheim):");
            for (int g = 0; g < BenchStages.Groups.Length; g++)
            {
                double on = van.Idx.Select(i => (_stage[i - 1][g] + _stage[i + 1][g]) / 2).Average(), off = van.Idx.Select(i => _stage[i][g]).Average();
                r.AppendLine("    " + on.ToString("0.00").PadLeft(7) + " / " + off.ToString("0.00").PadLeft(7) + "   " + Signed(on - off).PadLeft(6) + "   " + BenchStages.Groups[g]);
            }
            string[] scopes = GpuBench.ScopeNames;
            if (GpuBench.Totals.Count > 0)
            {
                r.AppendLine("  GPU by pass, ms per frame (mod / Valheim):");
                for (int k = 0; k < scopes.Length; k++)
                {
                    double on = 0, off = 0; int n = 0;
                    foreach (int i in van.Idx)
                        if (GpuBench.Totals.TryGetValue(_blockName[i - 1], out double[] a) && GpuBench.Totals.TryGetValue(_blockName[i + 1], out double[] b) && GpuBench.Totals.TryGetValue(_blockName[i], out double[] v))
                        { on += (a[k] + b[k]) / 2; off += v[k]; n++; }
                    if (n == 0 || (on / n < .002 && off / n < .002)) continue;
                    r.AppendLine("    " + (on / n).ToString("0.000").PadLeft(7) + " / " + (off / n).ToString("0.000").PadLeft(7) + "   " + Signed(on / n - off / n).PadLeft(7) + "   " + scopes[k]);
                    // what the pass was asked to do: primitives, vertex and pixel shader invocations per frame (mod / Valheim)
                    double[] wOn = new double[4], wOff = new double[4]; int wn = 0;
                    foreach (int i in van.Idx)
                        if (GpuBench.Work.TryGetValue(_blockName[i - 1], out double[] a) && GpuBench.Work.TryGetValue(_blockName[i + 1], out double[] b) && GpuBench.Work.TryGetValue(_blockName[i], out double[] v))
                        {
                            for (int j = 0; j < 4; j++) { wOn[j] += (a[k * 4 + j] + b[k * 4 + j]) / 2; wOff[j] += v[k * 4 + j]; }
                            wn++;
                        }
                    if (wn > 0 && (wOn[0] + wOff[0] + wOn[3] + wOff[3]) > 0)
                        r.AppendLine("            primitives " + Count(wOn[0] / wn) + " / " + Count(wOff[0] / wn) + ", vertex shader " + Count(wOn[1] / wn) + " / " + Count(wOff[1] / wn) +
                            ", pixel shader " + Count(wOn[3] / wn) + " / " + Count(wOff[3] / wn));
                }
            }
            r.AppendLine();

            r.AppendLine("== Each part ==");
            screen.AppendLine("Each part (frame | CPU | GPU):");
            foreach (bool saves in new[] { true, false })
            {
                r.AppendLine(saves ? "-- Parts that are there to save time --" : "-- Parts that are there for the look --");
                screen.AppendLine(saves ? "Saving parts:" : "Look parts:");
                double sumF = 0, sumC = 0, sumG = 0;
                foreach (Part p in _parts.Where(x => x.Saves == saves && !x.Vanilla))
                {
                    r.AppendLine(p.Label + (p.Step == Step.Sun || p.Step == Step.Clouds ? (p.OnInFull ? "  (on in your settings)" : "  (off in your settings: shown turned on)") : ""));
                    var cs = new List<double>[4];
                    for (int m = 0; m < 4; m++)
                    {
                        cs[m] = Costs(p, m);
                        r.AppendLine("    " + MetricShort[m].PadRight(7) + Cell(cs[m], m == 3 ? GpuNoise : FrameNoise));
                    }
                    if (cs[0].Count > 0) sumF += cs[0].Average(); if (cs[1].Count > 0) sumC += cs[1].Average(); if (cs[3].Count > 0) sumG += cs[3].Average();
                    screen.AppendLine("  " + p.Label.Split('(')[0].Trim() + ": " + Cell(cs[0], FrameNoise).Split('(')[0].Trim() + " | " + Cell(cs[1], FrameNoise).Split('(')[0].Trim() + " | " + Cell(cs[3], GpuNoise).Split('(')[0].Trim());
                }
                r.AppendLine("  Together (averages added, approximate): frame " + Signed(sumF) + " ms, CPU " + Signed(sumC) + " ms, GPU " + Signed(sumG) + " ms");
                r.AppendLine();
            }
            r.AppendLine("Run order and every run's frame time (ms, median), to see drift:");
            for (int i = 0; i < _steps.Length; i++)
                r.AppendLine("  " + i.ToString().PadLeft(3) + (_warmUp[i] ? " *" : "  ") + "  " + _ms[i].ToString("0.000").PadLeft(8) + "  " + Names[(int)_steps[i]]);

            string text = r.ToString();
            string dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "WiresShadows");
            string file = Path.Combine(dir, "benchmark_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");
            try { Directory.CreateDirectory(dir); File.WriteAllText(file, text); screen.AppendLine("Full report: " + file); }
            catch (Exception e) { Plugin.Log.LogWarning("[bench] couldn't write the report: " + e.Message); }
            Plugin.Log.LogInfo("Benchmark report:\n" + text);
            return screen.ToString();
        }
    }
}
