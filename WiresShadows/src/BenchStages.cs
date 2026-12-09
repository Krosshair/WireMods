using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.LowLevel;

namespace WiresShadows
{
    // The master benchmark's CPU side without hooks: a timestamp between every step of Unity's player
    // loop (as Wire's Profiler does), so the time between two is what that step took on the main
    // thread. Grouped into what a change can land in: physics and fixed scripts, Update, LateUpdate,
    // the rest of the render phase, and the render finish (draw submission plus waiting for the GPU).
    // In only while the master benchmark runs; Unity's own loop is given back when it ends.
    internal static class BenchStages
    {
        internal static readonly string[] Groups =
            { "FixedUpdate (physics, fixed scripts)", "Update", "LateUpdate", "after LateUpdate (animation end, audio, canvases)", "render finish (draw submit + GPU wait)", "other" };
        internal const int RenderFinish = 4;

        private sealed class Marker { }
        private static PlayerLoopSystem s_original;
        private static bool s_on;
        private static readonly List<int> s_group = new List<int>(256);
        private static long[] s_total = new long[0];
        private static long s_last;
        private static int s_lastK = -1;
        private static int s_frames0;
        internal static bool On => s_on;

        private static int GroupOf(string phase, string step)
        {
            if (phase == "FixedUpdate") return 0;
            if (phase == "PreLateUpdate") return 2;
            if (phase == "PostLateUpdate") return step == "FinishFrameRendering" ? RenderFinish : 3;
            if (phase == "Update" || phase == "EarlyUpdate" || phase == "PreUpdate" || phase == "TimeUpdate" || phase == "Initialization") return 1;
            return 5;
        }

        internal static void Start()
        {
            if (s_on) return;
            s_original = PlayerLoop.GetCurrentPlayerLoop();
            PlayerLoopSystem loop = s_original;
            if (loop.subSystemList == null) return;
            s_group.Clear();
            var phases = new PlayerLoopSystem[loop.subSystemList.Length];
            for (int p = 0; p < phases.Length; p++)
            {
                PlayerLoopSystem phase = loop.subSystemList[p];
                string phaseName = phase.type != null ? phase.type.Name : "?";
                var list = new List<PlayerLoopSystem>();
                if (phase.subSystemList != null)
                    foreach (PlayerLoopSystem step in phase.subSystemList)
                    {
                        list.Add(MakeMarker(GroupOf(phaseName, step.type != null ? step.type.Name : "?")));
                        list.Add(step);
                    }
                list.Add(MakeMarker(5)); // the end of a phase until the next phase's first marker
                phase.subSystemList = list.ToArray();
                phases[p] = phase;
            }
            loop.subSystemList = phases;
            s_total = new long[s_group.Count];
            s_lastK = -1;
            PlayerLoop.SetPlayerLoop(loop);
            s_on = true;
        }

        internal static void Stop()
        {
            if (!s_on) return;
            PlayerLoop.SetPlayerLoop(s_original);
            s_on = false;
        }

        private static PlayerLoopSystem MakeMarker(int group)
        {
            int k = s_group.Count;
            s_group.Add(group);
            return new PlayerLoopSystem { type = typeof(Marker), updateDelegate = () => Mark(k) };
        }

        private static void Mark(int k)
        {
            long now = Stopwatch.GetTimestamp();
            if (s_lastK >= 0 && s_lastK < s_total.Length) s_total[s_lastK] += now - s_last;
            s_last = now;
            s_lastK = k;
        }

        internal static void Begin()
        {
            System.Array.Clear(s_total, 0, s_total.Length);
            s_frames0 = Time.frameCount;
        }

        // ms per frame in each group since Begin (the frame Begin ran in is part-counted, which a
        // window of a hundred frames absorbs)
        internal static double[] End()
        {
            var ms = new double[Groups.Length];
            int frames = Mathf.Max(1, Time.frameCount - s_frames0);
            for (int k = 0; k < s_total.Length; k++) ms[s_group[k]] += s_total[k] * 1000.0 / Stopwatch.Frequency / frames;
            return ms;
        }
    }
}
