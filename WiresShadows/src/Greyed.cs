using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;

namespace WiresShadows
{
    // What does nothing while something it needs is off is greyed out in the menu, and reads as off so it
    // doesn't pass for merely locked. What it was set to is kept in the config, so a restart doesn't lose
    // it, and comes back with what it needs.
    internal static class Greyed
    {
        private static ConfigFile s_file;
        private static ConfigEntry<string> s_saved;
        private static readonly Dictionary<string, string> s_held = new Dictionary<string, string>();
        private static bool s_busy;

        // Before the presets look: they ask what a setting is meant to be.
        internal static void Bind(Plugin p)
        {
            s_file = p.Config;
            s_saved = s_file.Bind(Plugin.General, "Values of greyed settings", "", new ConfigDescription(
                "What the greyed-out settings go back to. Kept by the mod.", null, new Plugin.ConfigurationManagerAttributes { Browsable = false }));
            s_held.Clear();
            foreach (string pair in s_saved.Value.Split(';'))
            {
                int at = pair.IndexOf('=');
                if (at > 0) s_held[pair.Substring(0, at)] = pair.Substring(at + 1);
            }
        }

        // Once every setting is bound.
        internal static void Watch()
        {
            s_file.SettingChanged += (_, __) => Apply();
            Apply();
        }

        // what a setting is set to, greyed out or not
        internal static object Meant(ConfigEntryBase entry) =>
            s_held.TryGetValue(entry.Definition.Key, out string was) ? TomlTypeConverter.ConvertToValue(was, entry.SettingType) : entry.BoxedValue;

        // a preset is about to set it: what was held for it no longer counts
        internal static void Forget(ConfigEntryBase entry) => s_held.Remove(entry.Definition.Key);

        private static bool Idle(ConfigEntryBase entry) => entry != Plugin.UseShader && (!Plugin.UseShader.Value
            || entry == Plugin.FlickerDistance && !Plugin.FlickerCulling.Value
            || Reflections.Settings.Under(entry) && !Reflections.Settings.On.Value
            || (entry == Plugin.Shadows || entry == Plugin.ImprovedGI) && !Plugin.InstancingOn.Value);

        // null: a value rather than something to switch off
        private static object Off(ConfigEntryBase entry)
        {
            if (entry.SettingType == typeof(bool)) return false;
            if (entry == Plugin.Shadows) return Plugin.ShadowMode.Vanilla;
            if (entry == Plugin.InverseSquare) return 0;
            return null;
        }

        internal static void Apply()
        {
            if (s_busy) return;
            s_busy = true;
            bool save = s_file.SaveOnConfigSet, changed = false, again;
            s_file.SaveOnConfigSet = false;
            try
            {
                ConfigEntryBase[] all = s_file.Keys.ToList().Select(d => s_file[d]).Where(e => e != s_saved).ToArray();
                // again after a change: what one switch needs may itself have just come back or gone
                do
                {
                    again = false;
                    foreach (ConfigEntryBase entry in all)
                    {
                        bool idle = Idle(entry);
                        foreach (object tag in entry.Description.Tags)
                            if (tag is Plugin.ConfigurationManagerAttributes shown) shown.ReadOnly = idle;
                        object off = Off(entry);
                        // the benchmark turns Enabled off and on again to time Valheim: values stay put for that
                        if (off == null || Instancing.BenchVanilla) continue;
                        if (idle && !Equals(entry.BoxedValue, off))
                        {
                            s_held[entry.Definition.Key] = entry.GetSerializedValue();
                            entry.BoxedValue = off;
                            again = changed = true;
                        }
                        else if (!idle && s_held.TryGetValue(entry.Definition.Key, out string was))
                        {
                            s_held.Remove(entry.Definition.Key);
                            entry.SetSerializedValue(was);
                            again = changed = true;
                        }
                    }
                }
                while (again);
                string kept = string.Join(";", s_held.Select(h => h.Key + "=" + h.Value));
                if (kept != s_saved.Value) { s_saved.Value = kept; changed = true; }
            }
            finally
            {
                s_file.SaveOnConfigSet = save;
                s_busy = false;
            }
            if (save && changed) s_file.Save();
        }
    }
}
