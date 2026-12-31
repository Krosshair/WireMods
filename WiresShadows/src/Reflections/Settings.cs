using System.Threading;
using BepInEx.Configuration;
using UnityEngine;

namespace WiresShadows.Reflections
{
    // ConfigurationManager recognises BepInEx ranges as sliders. Changes
    // are applied before the main camera culls, not inside a render callback.
    internal static class Settings
    {
        private const string Section = Plugin.Reflection, Through = Plugin.Refraction;

        internal static ConfigEntry<bool> On, WaterTrace, ObjectTrace, Live, Specular, RainRipples, Refraction, Caustics, RainVariation;
        private static int pending;

        internal static void Bind(Plugin p)
        {
            On = p.Setting(Section, "Reflections", false, "The switch for the reflection settings below. On, Valheim's reflection probes stop rendering and these take their place. Off, reflections are Valheim's, and nothing below costs anything.");
            WaterTrace = p.Setting(Section, "Water SSR", true, "Screen space reflections on water: the sea, lakes, forge coolers and bathtubs reflect what is on screen sharply.\n\nThis option DECREASES GPU performance and has a MAJOR improvement to visuals.");
            ObjectTrace = p.Setting(Section, "Object SSR", true, "Screen space reflections on everything else: surfaces reflect what is round them on screen.\n\nThis option VERY SLIGHTLY DECREASES GPU performance and has a MODERATE improvement to visuals.");
            Live = p.Setting(Section, "Real-time water sky reflection", true, "The sky, clouds and Yggdrasil in the water as they are right now.\n\nThis option VERY SLIGHTLY DECREASES GPU performance and has a MODERATE improvement to visuals.");
            Specular = p.Setting(Section, "Better celestial specular reflection", true,
                "In Valheim the sun or moon being occluded (by an object, a cloud, whatever) doesn't dim its specular reflection, so it shows even in shade. On: it only shows where their light reaches the water.\n\nThis option MIGHT VERY SLIGHTLY DECREASE GPU performance and has a SIGNIFICANT improvement to visuals.");
            RainRipples = p.Setting(Section, "Rain ripples", true, "Ripples on the water during rain.\n\nThis option VERY SLIGHTLY DECREASES CPU and GPU performance and has a MODERATE improvement to visuals.");
            Refraction = p.Setting(Through, "Depth-based refraction", false, "What you see through water bends by how deep it is, less in the shallow water.\n\nThis option VERY SLIGHTLY DECREASES GPU performance and has a MAJOR improvement to visuals.");
            Caustics = p.Setting(Through, "Caustics", false, "The wavering light on the bottom under water.\n\nThis option DOES NOT IMPACT performance and has a MAJOR improvement to visuals.");
            WaterTrace.SettingChanged += (_, __) => Host.Apply();
            ObjectTrace.SettingChanged += (_, __) => Host.Apply();
            Live.SettingChanged += (_, __) => Host.Apply();
            Specular.SettingChanged += (_, __) => Host.Apply();
            RainRipples.SettingChanged += (_, __) => Host.Apply();
            Caustics.SettingChanged += (_, __) => Host.Apply();
            Refraction.SettingChanged += (_, __) => Host.Apply();
        }

        // what the "Reflections" switch is over (Greyed)
        internal static bool Under(ConfigEntryBase entry) =>
            entry == WaterTrace || entry == ObjectTrace || entry == Live || entry == Specular || entry == RainRipples;

        // the rain's look belongs with the other looks
        internal static void BindRain(Plugin p, string section)
        {
            RainVariation = p.Setting(section, "Rain streak variation", false, "Rain streaks differ in size and brightness.\n\nThis option DOES NOT IMPACT performance and has a MINOR improvement to visuals.");
            RainVariation.SettingChanged += (_, __) => RainStyle.Changed();
        }

        internal static void Start()
        {
            foreach (var entry in Own) entry.SettingChanged += Changed;
            Camera.onPreCull += BeforeCull;
            Interlocked.Exchange(ref pending, 1);
        }

        internal static void Stop()
        {
            Camera.onPreCull -= BeforeCull;
            foreach (var entry in Own) entry.SettingChanged -= Changed;
        }

        private static ConfigEntry<bool>[] Own => new[] { WaterTrace, ObjectTrace, Live, Specular, RainRipples, Refraction, Caustics };

        private static void Changed(object sender, System.EventArgs e)
        {
            Interlocked.Exchange(ref pending, 1);
        }

        private static void BeforeCull(Camera cam)
        {
            if (cam != Utils.GetMainCamera()) return;
            if (Interlocked.Exchange(ref pending, 0) == 0) return;
            Reflect.Reset();
            ApplyShader();
        }

        private static void ApplyShader()
        {
            Shader.SetGlobalVector("_WireLustreStrength", new Vector4(1f, 1f, Specular.Value ? 1f : 0f, 0f));
            Shader.SetGlobalVector("_WireRainTuning", new Vector4(1f, 1f, 1f, 0f));
            Shader.SetGlobalVector("_WireLustreQuality", new Vector4(0, 64f, .92f, Caustics.Value ? 1f : 0f));
        }
    }
}
