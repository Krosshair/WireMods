using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;

namespace WiresSmoothUI
{
    // Valheim joins the time left on each food to "m" or "s" again on every frame. The same text is
    // made once and handed out again, so there is nothing for the garbage collector to clear.
    [HarmonyPatch(typeof(Hud), "UpdateFood")]
    internal static class FoodTimerText
    {
        private static readonly Dictionary<(string, string), string> s_joined = new Dictionary<(string, string), string>();

        private static string Number(ref int value) => value.ToFastString();

        private static string Joined(string a, string b)
        {
            if (!s_joined.TryGetValue((a, b), out string both)) s_joined[(a, b)] = both = a + b;
            return both;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var number = AccessTools.Method(typeof(int), nameof(int.ToString), System.Type.EmptyTypes);
            var concat = AccessTools.Method(typeof(string), nameof(string.Concat), new[] { typeof(string), typeof(string) });
            foreach (CodeInstruction line in code)
            {
                if (line.Calls(number)) line.operand = AccessTools.Method(typeof(FoodTimerText), nameof(Number));
                else if (line.Calls(concat)) line.operand = AccessTools.Method(typeof(FoodTimerText), nameof(Joined));
                yield return line;
            }
        }
    }

    // the eight hotbar keys, asked for by name every frame: the names are made once
    [HarmonyPatch(typeof(Player), "Update")]
    internal static class HotbarKeyNames
    {
        private static readonly Dictionary<(string, int), string> s_keys = new Dictionary<(string, int), string>();

        private static string Key(string format, int slot)
        {
            if (!s_keys.TryGetValue((format, slot), out string key)) s_keys[(format, slot)] = key = string.Format(format, slot);
            return key;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var all = new List<CodeInstruction>(code);
            var format = AccessTools.Method(typeof(string), nameof(string.Format), new[] { typeof(string), typeof(object) });
            var key = AccessTools.Method(typeof(HotbarKeyNames), nameof(Key), new[] { typeof(string), typeof(int) });
            for (int i = 0; i + 3 < all.Count; i++)
            {
                if (all[i].opcode != OpCodes.Ldstr || !(all[i].operand is string s) || !s.StartsWith("Hotbar")) continue;
                if (all[i + 2].opcode != OpCodes.Box || !all[i + 3].Calls(format)) continue;
                all[i + 2].opcode = OpCodes.Nop;
                all[i + 2].operand = null;
                all[i + 3].operand = key;
            }
            return all;
        }
    }
}
