using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using Object = UnityEngine.Object;

namespace WiresShadows
{
    // Test builds only (-p:WireTrace=true): one timing report per shadow change. In a normal
    // build every call to these is compiled away.
    internal static class Trace
    {
        private const string Flag = "WIRETRACE";
        private static readonly StringBuilder s_text = new StringBuilder();
        private static readonly long[] s_start = new long[24];
        private static readonly Queue<string> s_before = new Queue<string>();
        private static readonly FrameTiming[] s_timing = new FrameTiming[1];
        private static int s_last = -1, s_gc, s_report;
        private static bool s_fresh = true;
        private static string Path => System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "wire_shadows_trace.txt");
        private static double Ms(long from) => (Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency;

        [Conditional(Flag)] internal static void Arm(string what)
        {
            if (s_last < 0) foreach (string line in s_before) s_text.AppendLine(line);
            s_last = Time.frameCount;
            Line(what);
        }
        internal static bool On => s_last >= 0;
        [Conditional(Flag)] internal static void Note(string what) { if (s_last >= 0) Line(what); }
        private static void Line(string what) => s_text.Append("f").Append(Time.frameCount).Append("  ").AppendLine(what);
        [Conditional(Flag)] internal static void Begin(int slot) => s_start[slot] = Stopwatch.GetTimestamp();
        [Conditional(Flag)] internal static void End(int slot, string what)
        {
            if (s_last >= 0) Line(what + ": " + Ms(s_start[slot]).ToString("0.000") + " ms");
        }

        // Where a frame's time goes: up to the main camera, its drawing, to the end of the frame, and
        // from there to the next one (presenting, waiting for the card). Plus Unity's own markers.
        private static long s_top, s_cull, s_drawn, s_ended;
        private static readonly string[] s_markers = { "Main Thread", "Render Thread", "Gfx.WaitForPresentOnGfxThread",
            "Gfx.WaitForRenderThread", "Gfx.PresentFrame", "Shader.CreateGPUProgram", "Shader.Parse", "CreateGraphicsPipelineImpl",
            "GC.Collect", "Loading.UpdatePreloading", "UploadManager.AsyncUpload", "Update.ScriptRunBehaviourUpdate",
            "FixedUpdate.ScriptRunBehaviourFixedUpdate", "PreLateUpdate.ScriptRunBehaviourLateUpdate", "FixedUpdate.PhysicsFixedUpdate",
            "Update.ScriptRunDelayedDynamicFrameRate", "PostLateUpdate.PlayerUpdateCanvases", "Canvas.SendWillRenderCanvases" };
        // The chest and inventory path, each call over 1 ms (times include what they call, other mods too).
        private static readonly string[] s_methods = { "Player:Update", "Player:FixedUpdate", "Player:Interact", "Container:Interact",
            "Container:RPC_OpenRespons", "Container:UpdateUseVisual", "InventoryGui:Show", "InventoryGui:Update", "InventoryGui:UpdateContainer",
            "InventoryGui:UpdateCraftingPanel", "InventoryGui:UpdateRecipeList", "InventoryGrid:UpdateInventory", "Hud:Update",
            "MonoUpdaters:FixedUpdate", "MonoUpdaters:Update", "MonoUpdaters:LateUpdate", "MaterialMan:Update" };
        private static readonly StringBuilder s_calls = new StringBuilder();
        private static void CallStart(out long __state) => __state = Stopwatch.GetTimestamp();
        private static void CallEnd(System.Reflection.MethodBase __originalMethod, long __state)
        {
            double ms = Ms(__state);
            if (ms >= 1) s_calls.Append(' ').Append(__originalMethod.DeclaringType.Name).Append('.').Append(__originalMethod.Name).Append(':').Append(ms.ToString("0.0"));
        }
        private static List<KeyValuePair<string, ProfilerRecorder>> s_recorders;
        private sealed class Ender : MonoBehaviour
        {
            private System.Collections.IEnumerator Start()
            {
                var wait = new WaitForEndOfFrame();
                while (true) { yield return wait; s_ended = Stopwatch.GetTimestamp(); }
            }
        }
        private static void Setup()
        {
            s_recorders = new List<KeyValuePair<string, ProfilerRecorder>>();
            var all = new List<ProfilerRecorderHandle>();
            ProfilerRecorderHandle.GetAvailable(all);
            foreach (ProfilerRecorderHandle h in all)
            {
                ProfilerRecorderDescription d = ProfilerRecorderHandle.GetDescription(h);
                if (d.UnitType == ProfilerMarkerDataUnit.TimeNanoseconds && System.Array.IndexOf(s_markers, d.Name) >= 0)
                    s_recorders.Add(new KeyValuePair<string, ProfilerRecorder>(d.Name, ProfilerRecorder.StartNew(d.Category, d.Name)));
            }
            var harmony = new HarmonyLib.Harmony("WireTrace");
            var start = new HarmonyLib.HarmonyMethod(HarmonyLib.AccessTools.Method(typeof(Trace), nameof(CallStart)));
            var end = new HarmonyLib.HarmonyMethod(HarmonyLib.AccessTools.Method(typeof(Trace), nameof(CallEnd)));
            foreach (string name in s_methods)
            {
                var method = HarmonyLib.AccessTools.Method(name);
                if (method != null) harmony.Patch(method, prefix: start, finalizer: end);
            }
            Camera.onPreCull += c => { if (c == Utils.GetMainCamera()) s_cull = Stopwatch.GetTimestamp(); };
            Camera.onPostRender += c => { if (c == Utils.GetMainCamera()) s_drawn = Stopwatch.GetTimestamp(); };
            var go = new GameObject("WireTraceEnd") { hideFlags = HideFlags.HideAndDontSave };
            Object.DontDestroyOnLoad(go);
            go.AddComponent<Ender>();
        }
        private static string Span(long from, long to) =>
            from > 0 && to >= from ? ((to - from) * 1000.0 / Stopwatch.Frequency).ToString("0.0") : "-";
        private static string Stages()
        {
            if (s_recorders == null) Setup();
            long now = Stopwatch.GetTimestamp();
            string s = " [before camera " + Span(s_top, s_cull) + ", camera " + Span(s_cull, s_drawn) +
                       ", to frame end " + Span(s_drawn, s_ended) + ", to next " + Span(s_ended, now) + "]";
            foreach (var r in s_recorders)
                if (r.Value.Valid && r.Value.LastValue > 500000) s += " " + r.Key + "=" + (r.Value.LastValue / 1e6).ToString("0.0");
            s_top = now;
            s += s_calls.ToString();
            s_calls.Length = 0;
            return s;
        }

        // Once a frame: how long the last one took, and the report once things have settled.
        [Conditional(Flag)] internal static void Frame()
        {
            FrameTimingManager.CaptureFrameTimings();
            string stages = Stages();
            string line = "FRAME " + (Time.frameCount - 1) + " took " + (Time.unscaledDeltaTime * 1000f).ToString("0.0") + " ms";
            if (FrameTimingManager.GetLatestTimings(1, s_timing) > 0 && s_timing[0].gpuFrameTime > 0)
                line += " (latest cpu " + s_timing[0].cpuFrameTime.ToString("0.0") + ", gpu " + s_timing[0].gpuFrameTime.ToString("0.0") + ")";
            int gc = System.GC.CollectionCount(0);
            if (gc != s_gc) line += " GC ran";
            line += stages;
            s_gc = gc;
            if (s_last < 0)
            {
                s_before.Enqueue(line);
                while (s_before.Count > 5) s_before.Dequeue();
                return;
            }
            s_text.AppendLine(line);
            if (Time.frameCount - s_last < 12) return;
            string head = "=== report " + ++s_report + " at " + System.DateTime.Now.ToString("HH:mm:ss") + " ===\n";
            if (s_fresh) File.WriteAllText(Path, head + s_text); else File.AppendAllText(Path, head + s_text);
            s_fresh = false;
            s_text.Length = 0;
            s_before.Clear();
            s_last = -1;
        }
    }
}
