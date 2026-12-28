using System.Collections.Generic;
using BepInEx.Configuration;

namespace WiresShadows
{
    // Ready-made sets of the settings. The Preset line shows which one the settings match, Custom if none.
    internal static class Presets
    {
        private const string Custom = "Custom";
        private static readonly string[] Names = { "Pure performance", "Performance+", "Default", "Default+", "Full" };
        private static ConfigEntry<string> s_choice, s_shown;
        // a setting, and what each of the presets has it at, in the order of Names
        private static (ConfigEntryBase Entry, object[] Values)[] s_table;
        private static bool s_busy;

        internal static void Bind(Plugin p)
        {
            var choices = new List<string> { Custom };
            choices.AddRange(Names);
            s_choice = p.Setting(Plugin.General, "Preset", "Default", new ConfigDescription(
                "Pure performance: only what makes it faster (the mod's shadows and instancing).\nPerformance+: adds what costs nothing and is simply better than Valheim's.\nDefault: what the mod has always had on.\nDefault+: adds the newer things that cost nothing.\nFull: nearly everything, with global illumination and reflections.\nCustom: your own. Shown when your settings match none of these.",
                new AcceptableValueList<string>(choices.ToArray())));
            // what the mod itself last put on the Preset line: one picked with the game closed differs from it
            s_shown = p.Config.Bind(Plugin.General, "Preset last shown", "", new ConfigDescription(
                "Kept by the mod.", null, new Plugin.ConfigurationManagerAttributes { Browsable = false }));
        }

        // Once every setting is bound.
        internal static void Watch(Plugin p)
        {
            s_table = new[]
            {
                //  setting, Pure performance, Performance+, Default, Default+, Full
                Row(Plugin.InstancingOn, true, true, true, true, true),
                Row(Plugin.Shadows, Plugin.ShadowMode.All, Plugin.ShadowMode.All, Plugin.ShadowMode.All, Plugin.ShadowMode.All, Plugin.ShadowMode.All),
                Row(Plugin.ContactShadowsOn, false, false, true, true, true),
                Row(Plugin.CloudShadowsOn, false, false, true, true, true),
                Row(Plugin.ModAO, false, false, true, true, true),
                Row(Reflections.Settings.On, false, false, false, false, true),
                // under "Reflections": on in every set, so that switching it on brings them all
                Row(Reflections.Settings.WaterTrace, true, true, true, true, true),
                Row(Reflections.Settings.ObjectTrace, true, true, true, true, true),
                Row(Reflections.Settings.Live, true, true, true, true, true),
                Row(Reflections.Settings.Specular, true, true, true, true, true),
                Row(Reflections.Settings.RainRipples, true, true, true, true, true),
                Row(Reflections.Settings.Refraction, false, false, false, false, true),
                Row(Reflections.Settings.Caustics, false, true, false, true, true),
                Row(Plugin.ImprovedGI, false, false, false, false, true),
                Row(Plugin.BurleyDiffuse, false, true, true, true, true),
                Row(Plugin.SmoothShading, false, false, false, false, false),
                Row(Reflections.Settings.RainVariation, false, true, false, true, true),
                Row(Plugin.InverseSquare, 0, 0, 0, 0, 50),
                Row(Plugin.FlickerCulling, true, true, true, true, true),
            };
            p.Config.SettingChanged += (_, e) =>
            {
                if (s_busy) return;
                if (e.ChangedSetting == s_choice)
                {
                    Use(p.Config, System.Array.IndexOf(Names, s_choice.Value));
                    Shown(s_choice.Value);
                }
                else if (System.Array.Exists(s_table, row => row.Entry == e.ChangedSetting)) Show();
            };
            // a preset picked with the game closed, in a mod manager's config editor, is applied
            if (s_shown.Value != "" && s_choice.Value != s_shown.Value) Use(p.Config, System.Array.IndexOf(Names, s_choice.Value));
            Show();
        }

        private static void Shown(string name)
        {
            s_busy = true;
            s_shown.Value = name;
            s_busy = false;
        }

        private static (ConfigEntryBase, object[]) Row<T>(ConfigEntry<T> entry, T pure, T performance, T normal, T more, T full) =>
            (entry, new object[] { pure, performance, normal, more, full });

        private static void Use(ConfigFile file, int preset)
        {
            if (preset < 0) return; // Custom: leave them as they are
            bool save = file.SaveOnConfigSet;
            s_busy = true;
            file.SaveOnConfigSet = false;
            try
            {
                foreach (var row in s_table) Greyed.Forget(row.Entry);
                foreach (var row in s_table) row.Entry.BoxedValue = row.Values[preset];
                Greyed.Apply();
            }
            finally
            {
                file.SaveOnConfigSet = save;
                s_busy = false;
            }
            if (save) file.Save();
        }

        private static void Show()
        {
            string match = Custom;
            for (int i = 0; i < Names.Length; i++)
                if (System.Array.TrueForAll(s_table, row => Equals(Greyed.Meant(row.Entry), row.Values[i]))) { match = Names[i]; break; }
            s_busy = true;
            s_choice.Value = match;
            s_busy = false;
            Shown(match);
        }
    }
}
