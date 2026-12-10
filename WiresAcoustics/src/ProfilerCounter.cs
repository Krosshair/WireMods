using System.Diagnostics;
using System.Text;
using UnityEngine;

namespace WiresAcoustics
{
    // TEMPORARY. Counters for Wire's Profiler (it calls ProfilerStart when a capture begins and adds
    // ProfilerReport to the capture): what the audio thread spends in the native filter, which the
    // profiler's own main-thread hooks can't see. Uses the counters the native filter already has
    // (switched on only for the capture). Remove: delete this file.
    internal static class ProfilerCounter
    {
        private static float s_start;
        private static bool s_wasDiagnostics;

        private static void ProfilerStart()
        {
            s_wasDiagnostics = AcousticFilter.Diagnostics;
            AcousticFilter.Diagnostics = true; // the native side times every callback from here on
            AcousticFilter.TakeTicks(out _, out _); // starts the counts from zero
            AcousticFilter.DiagnosticsSummary();
            s_start = Time.realtimeSinceStartup;
        }

        private static string ProfilerReport()
        {
            float secs = Mathf.Max(0.01f, Time.realtimeSinceStartup - s_start);
            long ticks = AcousticFilter.TakeTicks(out int calls, out int hrtfCalls);
            string summary = AcousticFilter.DiagnosticsSummary(); // HRTF / plain / silent bypasses, worst callback
            AcousticFilter.Diagnostics = s_wasDiagnostics;

            double toMs = 1000.0 / Stopwatch.Frequency;
            double ms = ticks * toMs;
            int known = 0, active = 0, hrtf = 0;
            foreach (AcousticFilter f in AcousticFilter.Live)
            {
                if (f == null) continue;
                known++;
                if (f.Active) active++;
                if (f.Hrtf) hrtf++;
            }
            var sb = new StringBuilder();
            sb.Append("audio thread (the native filter), over the capture's " + secs.ToString("F1") + " s: ");
            sb.Append((ms / secs).ToString("F1") + " ms of DSP per second (" + (ms / secs / 10).ToString("F1") + "% of one core), ");
            sb.Append((calls / secs).ToString("F0") + " callbacks per second, ");
            sb.Append(calls > 0 ? (ms * 1000 / calls).ToString("F1") + " us per callback" : "no callbacks");
            sb.Append(", " + hrtfCalls + " of them with HRTF. ");
            sb.Append(summary + ". ");
            sb.Append("Sounds known " + known + ", active " + active + ", HRTF on " + hrtf + ". ");
            int rate = AudioSettings.outputSampleRate;
            sb.Append("(Unity's mixer buffer is " + AudioSettings.GetConfiguration().dspBufferSize + " samples at " + rate + " Hz, " + (AudioSettings.GetConfiguration().dspBufferSize * 1000.0 / rate).ToString("F1") + " ms: every callback has to finish well inside that.)");
            return sb.ToString();
        }
    }
}
