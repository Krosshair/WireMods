using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{
    // FarLands draws far parts of a base itself and hides Valheim's renderers of those pieces
    // (PieceHider: forceRenderingOff, the same switch the batches use). Its hide skips a renderer
    // that's already off, so a batched piece would be drawn twice: by FarLands and by its batch.
    // Here the batches follow FarLands' hiding: a hidden part leaves its batch until FarLands
    // gives it back.
    internal static class FarLandsLink
    {
        private static readonly HashSet<Renderer> s_hidden = new HashSet<Renderer>();
        private static readonly List<Renderer> s_before = new List<Renderer>();
        private static FieldInfo s_off;

        // FarLands hides this one now
        internal static bool Hides(Renderer r) => s_hidden.Count > 0 && r != null && s_hidden.Contains(r);

        internal static void Hook(Harmony harmony)
        {
            if (!Chainloader.PluginInfos.TryGetValue("ru.ivest.farlands", out var info) || info.Instance == null) return;
            Type hider = info.Instance.GetType().Assembly.GetType("FarLands.PieceHider");
            Type zone = hider?.GetNestedType("Zone", BindingFlags.NonPublic);
            MethodInfo switchOff = hider != null ? AccessTools.Method(hider, "SwitchOff") : null;
            MethodInfo restore = hider != null ? AccessTools.Method(hider, "RestoreSome") : null;
            s_off = zone != null ? AccessTools.Field(zone, "Off") : null;
            if (switchOff == null || restore == null || s_off == null)
            {
                Plugin.Log.LogWarning("FarLands changed: batched pieces may draw over its far buildings.");
                return;
            }
            harmony.Patch(switchOff, prefix: new HarmonyMethod(typeof(FarLandsLink), nameof(SwitchOffPrefix)));
            harmony.Patch(restore, prefix: new HarmonyMethod(typeof(FarLandsLink), nameof(RestorePrefix)),
                postfix: new HarmonyMethod(typeof(FarLandsLink), nameof(RestorePostfix)));
        }

        private static void SwitchOffPrefix(Renderer r)
        {
            if (r == null) return;
            // a batched part is already off: switch it back on so FarLands takes it as its own
            if (r.forceRenderingOff && Instancing.Owns(r)) r.forceRenderingOff = false;
            if (r.forceRenderingOff) return; // someone else's, FarLands leaves it alone too
            if (s_hidden.Add(r)) Instancing.FarLandsChanged(r);
        }

        private static void RestorePrefix(object zone)
        {
            s_before.Clear();
            if (s_off.GetValue(zone) is List<Renderer> off) s_before.AddRange(off);
        }

        // RestoreSome gives back the end of the zone's list
        private static void RestorePostfix(object zone)
        {
            int left = s_off.GetValue(zone) is List<Renderer> off ? off.Count : s_before.Count;
            for (int i = left; i < s_before.Count; i++)
            {
                Renderer r = s_before[i];
                if (r != null && s_hidden.Remove(r)) Instancing.FarLandsChanged(r);
            }
            s_before.Clear();
            if (left == 0) s_hidden.RemoveWhere(x => x == null); // a zone given back whole: forget destroyed ones
        }
    }
}
