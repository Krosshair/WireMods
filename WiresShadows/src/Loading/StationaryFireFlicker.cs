using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{
    // Flames flicker in brightness but stay put, so their shadows don't wobble.
    // Vanilla's update sets the brightness first and only then works out and writes the
    // position: it returns right after the brightness, so the movement costs nothing.
    // Vanilla's intensity, fade, TTL and accessibility logic are unchanged.
    // Covers every LightFlicker, held torches too (their shadows: ShadowCache.MovingLight).
    [HarmonyPatch(typeof(LightFlicker), nameof(LightFlicker.CustomUpdate))]
    internal static class StationaryFireFlicker
    {
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> RemovePositionalFlicker(
            IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            MethodInfo brightness = AccessTools.PropertySetter(typeof(Light), nameof(Light.intensity));

            MethodInfo still = AccessTools.Method(typeof(StationaryFireFlicker), nameof(Still));
            int found = 0;
            Label? sway = null;
            foreach (CodeInstruction instruction in instructions)
            {
                if (sway is Label on) { instruction.labels.Add(on); sway = null; }
                yield return instruction;
                if (instruction.Calls(brightness))
                {
                    Label on2 = il.DefineLabel();
                    yield return new CodeInstruction(OpCodes.Call, still);
                    yield return new CodeInstruction(OpCodes.Brfalse, on2);
                    yield return new CodeInstruction(OpCodes.Ret);
                    sway = on2;
                    found++;
                }
            }
            if (found != 1)
                throw new InvalidOperationException(
                    "Unexpected LightFlicker.CustomUpdate IL: expected one " +
                    "brightness write, found " + found + ".");
        }

        // with the mod off, or shadows Valheim's, they sway as Valheim has them
        private static bool Still() => Plugin.UseShader.Value && Plugin.Shadows.Value != Plugin.ShadowMode.Vanilla;
    }
}
