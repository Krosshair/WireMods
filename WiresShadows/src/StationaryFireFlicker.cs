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
    // Covers all LightFlicker instances, including character-held torches
    // whose genuine spatial shadows are handled by the game, not this mod.
    [HarmonyPatch(typeof(LightFlicker), nameof(LightFlicker.CustomUpdate))]
    internal static class StationaryFireFlicker
    {
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> RemovePositionalFlicker(
            IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo brightness = AccessTools.PropertySetter(typeof(Light), nameof(Light.intensity));

            int found = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                yield return instruction;
                if (instruction.Calls(brightness))
                {
                    yield return new CodeInstruction(OpCodes.Ret);
                    found++;
                }
            }
            if (found != 1)
                throw new InvalidOperationException(
                    "Unexpected LightFlicker.CustomUpdate IL: expected one " +
                    "brightness write, found " + found + ".");
        }
    }
}
