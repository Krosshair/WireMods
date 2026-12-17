using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace WiresStackify.Crafting
{
    internal sealed class StackifySharedRouteGroup
    {
        internal string Id;
        internal string ConfigKey;
        internal string[] RouteIds;
        internal ConfigEntry<string> KeywordEntry;
        // Optional: every station route this accepts, including ones found later.
        internal Func<StackifyRouteDefinition, bool> Includes;

        internal string SyncId
        {
            get { return "shared:" + Id; }
        }

        private string _raw;
        private string[] _local;

        internal string[] Keywords
        {
            get
            {
                string raw = KeywordEntry != null ? KeywordEntry.Value ?? "" : "";
                if (_local == null || raw != _raw) _local = StackifyModConfig.Split(_raw = raw);
                return StackifyKeywordSync.GetKeywords(SyncId, _local);
            }
        }
    }

    internal static class StackifySharedRouteRegistry
    {
        private static readonly List<StackifySharedRouteGroup> Groups =
            new List<StackifySharedRouteGroup>();

        internal static IEnumerable<StackifySharedRouteGroup> All
        {
            get { return Groups; }
        }

        internal static void SeedKnownGroups()
        {
            if (Groups.Count > 0)
                return;

            Seed(
                "smelting",
                "Smelting",
                new[]
                {
                    "refill:smelter",
                    "refill:blastfurnace",
                    "refill:charcoalkiln"
                },
                "Smelting", "", "");

            Seed(
                "kitchen",
                "Kitchen",
                new[]
                {
                    "station:$piece_cauldron",
                    "station:$piece_preptable",
                    "station:$piece_meadcauldron"
                },
                "Kitchen", "", "");

            // Every station whose crafts raise the Crafting skill
            // (workbench, forge, black forge, galdr table, stonecutter,
            // artisan table, modded crafting stations), never Cooking.
            // Replaces the 0.1.8 Forging group; "Forging" chests keep working.
            StackifySharedRouteGroup crafting = Seed(
                "crafting",
                "Crafting",
                new string[0],
                "Crafting", "Forging", "");
            crafting.Includes = route => route.Kind == StackifyRouteKind.Station && route.CraftingSkill;
            MigrateForgingKeywords(crafting);

            Seed(
                "plainsprocessing",
                "Plains Processing",
                new[]
                {
                    "refill:windmill",
                    "refill:spinningwheel"
                },
                "Plains Processing", "", "");

            Seed(
                "frostprocessing",
                "Frost Processing",
                new[]
                {
                    "refill:frostkiln",
                    "refill:frostfoundry"
                },
                "Frost Processing", "", "");

            Seed(
                "siege",
                "Siege",
                new[]
                {
                    "refill:ballista",
                    "refill:catapult"
                },
                "Siege", "", "");
        }

        // Custom 0.1.8 Forging keywords move into free Crafting slots.
        private static void MigrateForgingKeywords(StackifySharedRouteGroup crafting)
        {
            var orphans = HarmonyLib.AccessTools.Property(typeof(ConfigFile), "OrphanedEntries")
                ?.GetValue(StackifyModConfig.File) as Dictionary<ConfigDefinition, string>;
            if (orphans == null) return;
            var old = new ConfigDefinition(WiresStackify.StackifyConfigLayout.Shared, "Forging");
            string value;
            if (!orphans.TryGetValue(old, out value)) return;
            orphans.Remove(old);
            var names = new List<string>(StackifyModConfig.Split(crafting.KeywordEntry.Value));
            foreach (string name in StackifyModConfig.Split(value))
                if (!names.Exists(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) names.Add(name);
            crafting.KeywordEntry.Value = string.Join(", ", names.ToArray());
        }

        private static StackifySharedRouteGroup Seed(
            string id,
            string configKey,
            string[] routeIds,
            params string[] defaultKeywords)
        {
            ConfigEntry<string> entry =
                StackifyModConfig.BindSharedKeywords(
                    configKey,
                    defaultKeywords);

            var group = new StackifySharedRouteGroup
            {
                Id = id,
                ConfigKey = configKey,
                RouteIds = routeIds,
                KeywordEntry = entry
            };

            Groups.Add(group);
            AttachKeywordHandlers(group);
            return group;
        }

        internal static void AddMatchingRoutes(
            string title,
            HashSet<string> routeIds)
        {
            if (string.IsNullOrEmpty(title) ||
                routeIds == null)
                return;

            for (int g = 0; g < Groups.Count; g++)
            {
                StackifySharedRouteGroup group = Groups[g];
                string[] keywords = group.Keywords;
                bool matches = false;

                for (int i = 0; i < keywords.Length; i++)
                {
                    string keyword =
                        (keywords[i] ?? "").Trim();

                    if (keyword.Length == 0)
                        continue;

                    if (title.IndexOf(
                            keyword,
                            StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matches = true;
                        break;
                    }
                }

                if (!matches)
                    continue;

                for (int i = 0; i < group.RouteIds.Length; i++)
                {
                    string routeId = group.RouteIds[i];

                    if (StackifyRouteRegistry.Get(routeId) != null)
                        routeIds.Add(routeId);
                }

                if (group.Includes != null)
                    foreach (StackifyRouteDefinition route in StackifyRouteRegistry.All)
                        if (route != null && group.Includes(route))
                            routeIds.Add(route.Id);
            }
        }

        private static void AttachKeywordHandlers(
            StackifySharedRouteGroup group)
        {
            if (group == null ||
                group.KeywordEntry == null)
                return;

            group.KeywordEntry.SettingChanged += delegate
            {
                StackifyContainerRegistry.ReindexAll();
                StackifyKeywordSync.NotifyLocalKeywordChanged();
            };
        }
    }
}
