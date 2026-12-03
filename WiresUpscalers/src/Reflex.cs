using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace WiresUpscalers
{
    // NVIDIA Reflex on Valheim's D3D11 device, through NVAPI in the native part.
    // While it's on, four steps join Unity's player loop:
    //   - the sleep, first in the frame, ahead of TimeUpdate (where Unity waits for the last frame to be
    //     shown and reads the time) and of EarlyUpdate/PreUpdate (where input reaches the game)
    //   - simulation end, first in PostLateUpdate, after every Update and LateUpdate
    //   - render submit start, before FinishFrameRendering (where the cameras and UI are drawn)
    //   - present start before PresentAfterDraw, present end after it
    // The last three run on Unity's render thread, in order with its rendering. Off removes all four.
    internal static class Reflex
    {
        internal const int Off = 0, On = 1, Boost = 2;
        private const int MarkSubmitStart = 1, MarkPresentStart = 2, MarkPresentEnd = 3;

        private struct Sleep { }
        private struct SimulationEnd { }
        private struct SubmitStart { }
        private struct PresentStart { }
        private struct PresentEnd { }

        private static readonly PlayerLoopSystem.UpdateFunction OnSleep = DoSleep, OnSimEnd = DoSimEnd,
            OnSubmit = () => Mark(MarkSubmitStart), OnPresentStart = () => Mark(MarkPresentStart), OnPresentEnd = () => Mark(MarkPresentEnd);

        private static bool s_available, s_checked, s_installed, s_slept;
        private static int s_mode = -1;
        private static ulong s_frame;
        private static IntPtr s_marker;

        internal static bool Available
        {
            get
            {
                if (s_checked) return s_available;
                s_checked = true;
                try { s_available = Native.Loaded && Native.WU_ReflexAvailable() != 0; }
                catch (Exception e) { Plugin.Warn("Reflex unavailable: " + e.Message); }
                return s_available;
            }
        }

        internal static int Mode => Mathf.Clamp(Plugin.ReflexConfig.Value, Off, Boost);

        // The configured mode to the driver, and the player loop steps in or out.
        internal static void Apply()
        {
            int mode = Available ? Mode : Off;
            if (mode == s_mode) return;
            if (s_mode >= 0 || mode != Off)
            {
                int r = Native.WU_ReflexMode(mode);
                if (r != 0) { Plugin.Warn("NVIDIA Reflex mode not set (NVAPI " + r + ")."); mode = Off; }
            }
            s_mode = mode;
            if (s_marker == IntPtr.Zero && mode != Off) s_marker = Native.WU_MarkerFunc();
            SetLoop(mode != Off);
            Plugin.Log("NVIDIA Reflex: " + (s_mode == Off ? "off" : s_mode == On ? "on" : "on + boost"));
        }

        private static void DoSleep()
        {
            s_frame++;
            s_slept = true;
            Native.WU_ReflexSleep(s_frame);
        }

        private static void DoSimEnd()
        {
            if (s_slept) Native.WU_ReflexSimulationEnd(s_frame);
        }

        // frame number in the event ID's upper bits, the native side rebuilds it
        private static void Mark(int kind)
        {
            if (s_slept) GL.IssuePluginEvent(s_marker, (int)((s_frame & 0x3FFFFFF) << 4) | kind);
        }

        private static void SetLoop(bool on)
        {
            if (on == s_installed) return;
            PlayerLoopSystem root = PlayerLoop.GetCurrentPlayerLoop();
            if (root.subSystemList == null) return;
            var top = new List<PlayerLoopSystem>(root.subSystemList);
            top.RemoveAll(s => s.type == typeof(Sleep));
            if (on) top.Insert(0, new PlayerLoopSystem { type = typeof(Sleep), updateDelegate = OnSleep });
            for (int i = 0; i < top.Count; i++)
            {
                if (top[i].type != typeof(PostLateUpdate) || top[i].subSystemList == null) continue;
                PlayerLoopSystem late = top[i];
                var steps = new List<PlayerLoopSystem>(late.subSystemList);
                steps.RemoveAll(s => s.type == typeof(SimulationEnd) || s.type == typeof(SubmitStart) ||
                    s.type == typeof(PresentStart) || s.type == typeof(PresentEnd));
                if (on)
                {
                    int render = steps.FindIndex(s => s.type == typeof(PostLateUpdate.FinishFrameRendering));
                    int present = steps.FindIndex(s => s.type == typeof(PostLateUpdate.PresentAfterDraw));
                    if (render < 0 || present < render) { Plugin.Warn("Unity's player loop isn't as expected; Reflex stays off."); on = false; }
                    else
                    {
                        steps.Insert(present + 1, new PlayerLoopSystem { type = typeof(PresentEnd), updateDelegate = OnPresentEnd });
                        steps.Insert(present, new PlayerLoopSystem { type = typeof(PresentStart), updateDelegate = OnPresentStart });
                        steps.Insert(render, new PlayerLoopSystem { type = typeof(SubmitStart), updateDelegate = OnSubmit });
                        steps.Insert(0, new PlayerLoopSystem { type = typeof(SimulationEnd), updateDelegate = OnSimEnd });
                    }
                }
                late.subSystemList = steps.ToArray();
                top[i] = late;
            }
            if (!on) top.RemoveAll(s => s.type == typeof(Sleep));
            root.subSystemList = top.ToArray();
            PlayerLoop.SetPlayerLoop(root);
            s_installed = on;
            s_slept = false;
            if (!on && s_mode != Off) { Native.WU_ReflexMode(Off); s_mode = Off; }
        }
    }
}
