using BepInEx.Configuration;

namespace WiresStackify.Crafting
{
    internal enum StackifyChestNameHover
    {
        Vanilla,
        CustomName,
        TypeThenCustomName,
        CustomNameThenType
    }

    internal static class StackifyModConfig
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> ShowConnections;

        internal static ConfigEntry<bool> EnableCustomNames;
        internal static ConfigEntry<StackifyChestNameHover> HoverNameFormat;
        internal static ConfigEntry<bool> ShowRenameHint;

        internal static ConfigFile File;
        internal const string MainSection = WiresStackify.StackifyConfigLayout.Crafting;

        internal static void Bind(ConfigFile config)
        {
            File = config;

            Enabled = config.Bind(
                MainSection,
                "Enabled",
                true,
                "Enable crafting and building from correctly named nearby chests.");

            ShowConnections = config.Bind(
                MainSection,
                "Show connections",
                true,
                "Show vanilla-style connection effects for linked chests.");

            EnableCustomNames = config.Bind(
                WiresStackify.StackifyConfigLayout.Names,
                "Enable custom names",
                true,
                "Enable the standalone chest renaming fallback when another compatible chest renamer is not installed.");

            HoverNameFormat = config.Bind(
                WiresStackify.StackifyConfigLayout.Names,
                "Hover name format",
                StackifyChestNameHover.TypeThenCustomName,
                "Chest name format shown in hover when the standalone rename fallback is active.");

            ShowRenameHint = config.Bind(
                WiresStackify.StackifyConfigLayout.Names,
                "Show rename hint in hover",
                true,
                "Show the Shift+Use rename hint when the standalone rename fallback is active.");
        }

        // One line each: the words in a chest's name that connect it, separated by commas.
        internal static ConfigEntry<string> BindStationKeywords(string key, params string[] defaults) =>
            BindNames(WiresStackify.StackifyConfigLayout.Stations, key, defaults,
                "A chest with one of these in its name belongs to this crafting station. A word can only belong to one.");

        internal static ConfigEntry<string> BindToolKeywords(string key, params string[] defaults) =>
            BindNames(WiresStackify.StackifyConfigLayout.Tools, key, defaults,
                "A chest with one of these in its name belongs to this build tool. A word can only belong to one.");

        internal static ConfigEntry<string> BindRefillKeywords(string key, params string[] defaults) =>
            BindNames(WiresStackify.StackifyConfigLayout.Machines, key, defaults,
                "A chest with one of these in its name feeds this machine. A word can only belong to one.");

        internal static ConfigEntry<string> BindSharedKeywords(string key, params string[] defaults) =>
            BindNames(WiresStackify.StackifyConfigLayout.Shared, key, defaults,
                "A chest with one of these in its name belongs to everything in this group.");

        private static ConfigEntry<string> BindNames(string section, string key, string[] defaults, string description) =>
            File.Bind(section, key,
                string.Join(", ", System.Array.FindAll(defaults ?? new string[0], n => !string.IsNullOrEmpty(n))),
                description + " Separate them with commas. Capitals don't matter. Leave empty for none.");

        internal static string[] Split(string names)
        {
            string[] parts = (names ?? "").Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
            return System.Array.FindAll(parts, n => n.Length > 0);
        }
    }
}
