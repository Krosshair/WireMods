using System;
using System.Diagnostics;
using UnityEngine;

namespace WiresAcoustics
{
    // One timing packet per existing AudioMan.Update, no extra Unity component.
    // Unity's unscaledDeltaTime describes the frame interval ending at this update.
    internal static class FrameProbe
    {
        private static long s_begin, s_post;
        private static int s_gc = -1;
        internal static float Step, Schedule, Batch, Rays;

        internal static void Begin()
        {
            s_begin = NativeAudio.TraceClock();
            s_post = 0;
            Step = Schedule = Batch = Rays = 0f;
            if (s_begin == 0) s_gc = -1;
        }
        internal static void Postfix()
        {
            if (s_begin != 0) s_post = Stopwatch.GetTimestamp();
        }
        internal static float Elapsed(long start) =>
            start == 0 ? 0f : NativeAudio.TraceMs(Stopwatch.GetTimestamp() - start);
        internal static void End()
        {
            if (s_begin == 0 || s_post == 0 || !NativeAudio.TraceActive) return;
            long end = Stopwatch.GetTimestamp();
            int gc = GC.CollectionCount(0);
            int delta = s_gc < 0 ? 0 : gc - s_gc;
            s_gc = gc;
            NativeAudio.WireTraceFrame(Time.frameCount, Time.unscaledDeltaTime * 1000f,
                NativeAudio.TraceMs(s_post - s_begin), NativeAudio.TraceMs(end - s_post),
                Step, Schedule, Batch, Rays, delta);
            s_begin = s_post = 0;
        }
    }
}
