using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;

namespace WiresStackify
{
    // Where each setting lives in the config, and how a file from before gets there.
    internal static class StackifyConfigLayout
    {
        internal const string Clicks = "01 - Pouch Clicks", Stack = "02 - Quick Stacking", Restock = "03 - Restocking",
            Sort = "04 - Sorting", Favorites = "05 - Favorites", Containers = "06 - Containers",
            Crafting = "07 - Crafting From Chests", Names = "08 - Chest Names", Stations = "09 - Station Keywords",
            Tools = "10 - Tool Keywords", Machines = "11 - Machine Keywords", Shared = "12 - Shared Keywords";

        private static readonly Dictionary<string, string> Moved = new Dictionary<string, string>
        {
            ["00 - Controls"] = Clicks, ["01 - Quick Stacking"] = Stack, ["02 - Restocking"] = Restock,
            ["05 - Sorting"] = Sort, ["04 - Favoriting"] = Favorites, ["03 - Nearby Containers"] = Containers,
            ["06 - Crafting From Chests"] = Crafting, ["Chest Renaming"] = Names, ["Station Keywords"] = Stations,
            ["Build Tool Keywords"] = Tools, ["Refill Keywords"] = Machines, ["Shared Keywords"] = Shared
        };

        private static bool Keywords(string section) =>
            section == Stations || section == Tools || section == Machines || section == Shared;

        // Lines in the file that no setting has claimed (yet). A setting bound later
        // takes the value waiting for it here.
        private static Dictionary<ConfigDefinition, string> Waiting(ConfigFile config) =>
            AccessTools.Property(typeof(ConfigFile), "OrphanedEntries")?.GetValue(config, null)
                as Dictionary<ConfigDefinition, string>;

        // Before binding: values move to their new section, and the three keyword
        // lines a station had become one.
        internal static void Carry(ConfigFile config)
        {
            Dictionary<ConfigDefinition, string> waiting = Waiting(config);
            if (waiting == null) return;
            foreach (ConfigDefinition old in new List<ConfigDefinition>(waiting.Keys))
            {
                string section;
                if (!Moved.TryGetValue(old.Section, out section)) continue;
                var now = new ConfigDefinition(section, old.Key);
                if (!waiting.ContainsKey(now)) waiting[now] = waiting[old];
                waiting.Remove(old);
            }

            var names = new Dictionary<ConfigDefinition, string[]>();
            foreach (ConfigDefinition line in new List<ConfigDefinition>(waiting.Keys))
            {
                string key = line.Key;
                int slot = key.Length > 2 && key[key.Length - 2] == ' ' ? key[key.Length - 1] - '1' : -1;
                if (!Keywords(line.Section) || slot < 0 || slot > 2) continue;
                var one = new ConfigDefinition(line.Section, key.Substring(0, key.Length - 2));
                string[] slots;
                if (!names.TryGetValue(one, out slots)) names[one] = slots = new string[3];
                slots[slot] = (waiting[line] ?? "").Trim();
                waiting.Remove(line);
            }
            foreach (KeyValuePair<ConfigDefinition, string[]> pair in names)
                if (!waiting.ContainsKey(pair.Key))
                    waiting[pair.Key] = string.Join(", ",
                        System.Array.FindAll(pair.Value, n => !string.IsNullOrEmpty(n)));
        }

        // After everything is bound: lines from older versions go. Keyword lines stay,
        // stations from other mods are only bound once you come across them.
        internal static void Tidy(ConfigFile config)
        {
            Dictionary<ConfigDefinition, string> waiting = Waiting(config);
            if (waiting == null) return;
            foreach (ConfigDefinition line in new List<ConfigDefinition>(waiting.Keys))
                if (!Keywords(line.Section)) waiting.Remove(line);
            config.Save();
        }
    }
}
