using System.Collections.Generic;
using System;
using System.Linq;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Swaps Valheim's deferred lighting shader for a rebuilt copy that reads
    // cached shadow maps (ShadowCache) for the nearest point lights.
    [BepInPlugin(Guid, Name, Version)]
    [BepInProcess("valheim.exe")]
    [BepInDependency("ru.ivest.farlands", BepInDependency.DependencyFlags.SoftDependency)] // loaded first, so FarLandsLink finds it
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "wire.valheim.shadows";
        public const string Name = "Wire's Shadows";
        public const string Version = "1.2.3";

        private const string BundleResource = "wiresshadows.bundle"; // the shaders, built into the DLL

        internal static ManualLogSource Log;
        // Wire's Bench switches the next three by name to compare; in play they stay as set here.
        // The cached shadow path.
        internal static bool CachedShadows = true;
        // Kept maps: not drawn from and not freed, so the full mod after a Valheim phase goes on with them
        // instead of drawing every light again.
        internal static bool BenchKeepMaps = false;
        // Nothing moving is drawn into the lights' maps.
        internal static bool BenchNoMoving = false;
        // How near a light has to be for a shadow map, and a moving thing for its shadows.
        internal const float LightDistance = 150f, MovingDistance = 60f;
        // How long a lamp and its shadows take to fade in or out (Valheim's: a second).
        internal const float FadeSeconds = 0.15f;

        internal static ConfigEntry<bool> ImprovedGI;
        internal static ConfigEntry<bool> ModAO;
        internal static ConfigEntry<bool> BurleyDiffuse;
        internal static ConfigEntry<bool> SmoothShading;
        internal static ConfigEntry<int> InverseSquare;
        internal static ConfigEntry<bool> ContactShadowsOn;
        internal static ConfigEntry<bool> CloudShadowsOn;
        internal enum ShadowMode { All, Limited, Vanilla }
        internal static ConfigEntry<ShadowMode> Shadows;
        private static readonly int BurleyId = Shader.PropertyToID("_WireBurley");
        
        internal static ConfigEntry<bool> FlickerCulling;
        internal static ConfigEntry<float> FlickerDistance;

        internal static ConfigEntry<bool> UseShader;
        internal static ConfigEntry<bool> InstancingOn;

        private Shader _original;
        private BuiltinShaderMode _originalMode;
        private Shader _shader;
        private Harmony _harmony;

        // Shudnal/BepInEx ConfigurationManager identifies these public
        // attributes by NAME via reflection. No dependency on its DLL.
        public sealed class ConfigurationManagerAttributes
        {
            public int? Order { get; set; }
            public bool? ReadOnly { get; set; }
            public bool? Browsable { get; set; }
        }

        private int _order = 1000;

        internal ConfigEntry<T> Setting<T>(string section, string name, T value, string help) =>
            Setting(section, name, value, new ConfigDescription(help));

        // The looks are filed under what light does there.
        internal const string General = "1 - General", Blocked = "2 - Occlusion", Reflection = "3 - Reflection", Refraction = "4 - Refraction",
            Interreflection = "5 - Interreflection", Diffusion = "6 - Diffusion", Scattering = "7 - Scattering", Attenuation = "7.1 - Attenuation",
            Speed = "8 - Performance";
        // where settings were before, oldest first
        private static readonly string[] OldSections = { "General", "1 - General", "2 - Look", "2.1 - Light Falloff", "2.2 - Improved GI",
            "2.2 - Global Illumination", "2.3 - Reflections", "3 - Performance", "4 - Testing" };

        // names a setting had before, newest first
        private static readonly Dictionary<string, string[]> OldNames = new Dictionary<string, string[]>
        {
            { "Instancing and indirect rendering", new[] { "Instancing and indirect rendering (do NOT turn off on its own)" } },
            { "Point light shadows", new[] { "Shadows" } },
            { "Coloured GTAO", new[] { "Colored GTAO", "Multi-bounce AO", "Bounce colour", "Improved AO" } },
            { "Depth-based refraction", new[] { "Refraction" } },
            { "Burley diffuse", new[] { "Enhanced shading", "Diffuse lighting" } },
            { "Remove toon ramp", new[] { "Smooth shading" } },
            { "Screen space contact shadows", new[] { "Contact shadows" } },
            { "Real-time water sky reflection", new[] { "Live sky in water" } },
            { "Flicker culling distance", new[] { "Flicker distance" } },
            { "Water SSR", new[] { "Reflect the scenery" } },
        };

        // In-game menu: listed in the order bound here, the sections by their number.
        internal ConfigEntry<T> Setting<T>(string section, string name, T value, ConfigDescription description)
        {
            var a = new ConfigurationManagerAttributes { Order = _order-- };
            ConfigEntry<T> entry = Config.Bind(section, name, value,
                new ConfigDescription(description.Description, description.AcceptableValues, a));
            if (!OldNames.TryGetValue(name, out string[] was)) was = System.Array.Empty<string>();
            foreach (string old in OldSections)
            {
                foreach (string before in was) KeepOldValue(entry, old, before);
                if (old != section) KeepOldValue(entry, old, name);
            }
            foreach (string before in was) KeepOldValue(entry, section, before);
            return entry;
        }

        // Settings have moved sections and some had other names. A value someone
        // set there is carried over to the setting's new place once, then the old line is dropped.
        // Only at startup.
        private static readonly System.Reflection.PropertyInfo Orphans = AccessTools.Property(typeof(ConfigFile), "OrphanedEntries");
        private void KeepOldValue(ConfigEntryBase entry, string section, string name)
        {
            if (!(Orphans?.GetValue(Config) is Dictionary<ConfigDefinition, string> orphans)) return;
            var old = new ConfigDefinition(section, name);
            if (!orphans.TryGetValue(old, out string value)) return;
            entry.SetSerializedValue(value);
            orphans.Remove(old);
            Config.Save();
        }

        // Settings that became one, or changed what they hold, are rewritten in the file's lines before anything is
        // read from them (KeepOldValue sees to new sections and names). Only at startup, and once: the old lines go.
        private void Migrate()
        {
            if (!(Orphans?.GetValue(Config) is Dictionary<ConfigDefinition, string> old)) return;
            int Age(ConfigDefinition d) => System.Array.IndexOf(OldSections, d.Section);
            // the value under any of these names, the newest section's if there are several; all of them removed
            string Take(params string[] names)
            {
                string found = null;
                foreach (string name in names)
                    foreach (ConfigDefinition d in old.Keys.Where(d => d.Key == name).OrderBy(d => Age(d) < 0 ? 0 : OldSections.Length - Age(d)).ToList())
                    {
                        if (found == null) found = old[d];
                        old.Remove(d);
                    }
                return found;
            }
            bool Switch(params string[] names) => old.Any(e => names.Contains(e.Key.Key) && (e.Value == "true" || e.Value == "false"));
            void Put(string section, string name, string value) => old[new ConfigDefinition(section, name)] = value;

            foreach (ConfigDefinition d in old.Keys.Where(d => (d.Key == "Point light shadows" || d.Key == "Shadows") && old[d] == "Off").ToList())
                old[d] = "Vanilla";
            // the falloff's switch and strength are one number now, 0 for off
            if (Switch("Inverse-square falloff", "Light falloff"))
            {
                bool on = Take("Inverse-square falloff", "Light falloff") == "true";
                string amount = Take("Inverse-square strength", "Falloff strength") ?? "50";
                Put(Attenuation, "Inverse-square falloff", on ? amount : "0");
            }
            // these are switches; some had a strength next to them, or were one with 0 for off
            void Toggle(string section, string name, string was, params string[] amounts)
            {
                string value = Take(name, was), amount = Take(amounts);
                if (value == null) return;
                bool on = value == "true" ? amount != "0"
                    : float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float n) && n > 0f;
                Put(section, name, on ? "true" : "false");
            }
            Toggle(Interreflection, "Global illumination", "Improved GI", "GI strength", "Strength");
            Toggle(Scattering, "Rain streak variation", "Rain streak variation", "Rain streak variation amount");
            Toggle(Refraction, "Caustics", "Caustics");
            Take("Water reflection strength");
            Take("Water SSR ray steps", "Water ray steps");
            Take("Reflection capture key");
        }

        private static void ApplyFalloff() =>
            Shader.SetGlobalFloat("_WireInverseSquare", InverseSquare.Value / 100f);
        private static void ApplySmooth(bool smooth)
        {
            if (smooth) Shader.EnableKeyword("WIRE_SMOOTH_ALL"); else Shader.DisableKeyword("WIRE_SMOOTH_ALL");
        }
        private void Awake()
        {
            Log = Logger;
            Migrate();
            UseShader = Setting(General, "Enabled", true,
                "Master switch.");
            Presets.Bind(this);
            Shadows = Setting(Blocked, "Point light shadows", ShadowMode.All,
                "All: virtually every point light casts a shadow.\nLimited: the mod's cached and moving shadows, but only on point lights that already cast shadows in Valheim.\nVanilla: completely vanilla shadow behaviour (please don't).\n\nThis option SIGNIFICANTLY INCREASES CPU and GPU performance and has a MAJOR improvement to visuals.");
            Shadows.SettingChanged += (_, __) => ShadowCache.ShadowsSettingChanged();
            Config.SettingChanged += (_, __) => ShadowCache.RankAgain(); // any of them may move a light up or down
            ContactShadowsOn = Setting(Blocked, "Screen space contact shadows", true,
                "Short sun and moon shadows too fine for Valheim's shadow map.\n\nThis option VERY SLIGHTLY DECREASES GPU performance and has a SIGNIFICANT improvement to visuals.");
            ContactShadowsOn.SettingChanged += (_, __) => ContactShadows.Apply();
            CloudShadowsOn = Setting(Blocked, "Cloud shadows", true,
                "Valheim's clouds cast shadows.\n\nThis option DOES NOT IMPACT performance and has a SIGNIFICANT improvement to visuals.");
            CloudShadowsOn.SettingChanged += (_, __) => CloudShadows.Apply();
            ModAO = Setting(Blocked, "Coloured GTAO", true,
                "Valheim's ambient occlusion, with bright and coloured surfaces darkening less and keeping their colour. Works whether or not Valheim's GTAO is on (with it off, this costs what GTAO does). Off: Valheim's, as its GTAO setting says.\n\nThis option DOES NOT IMPACT performance with SSAO on and has a MODERATE improvement to visuals.");
            ModAO.SettingChanged += (_, __) => { AmbientOcclusion.Apply(); AmbientOcclusion.Follow(); };

            Reflections.Settings.Bind(this);

            SkyRuntime.Unbound();
            ImprovedGI = Setting(Interreflection, "Global illumination", false,
                "Ambient light only reaches where the sky can; sun, sky and lamp light bounce in the colour of what they hit. Rooms get darker and warmer. Includes its own ambient occlusion. Costs GPU time and video memory.\n\nThis option MODERATELY DECREASES CPU and GPU performance and has a MAJOR improvement to visuals.");
            ImprovedGI.SettingChanged += (_, __) => { Sky.Apply(); AmbientOcclusion.Follow(); };

            BurleyDiffuse = Setting(Diffusion, "Burley diffuse", true,
                "Burley (Disney) diffuse instead of Valheim's Lambert diffuse BRDF.\n\nThis option DOES NOT IMPACT performance and has a MODERATE improvement to visuals.");
            Shader.SetGlobalFloat(BurleyId, BurleyDiffuse.Value ? 1f : 0f);
            BurleyDiffuse.SettingChanged += (_, __) => Shader.SetGlobalFloat(BurleyId, BurleyDiffuse.Value ? 1f : 0f);
            SmoothShading = Setting(Diffusion, "Remove toon ramp", false,
                "Light fades smoothly from lit to unlit instead of in Valheim's steps.\n\nThis option DOES NOT IMPACT performance and has a MODERATE improvement to visuals.");
            ApplySmooth(SmoothShading.Value);
            SmoothShading.SettingChanged += (_, __) => ApplySmooth(SmoothShading.Value);

            Reflections.Settings.BindRain(this, Scattering);

            InverseSquare = Setting(Attenuation, "Inverse-square falloff", 0,
                new ConfigDescription("Realistic light falloff. Recommended value: 50 (100 is purely real life, looks horrible). 0 is Valheim's.\n\nThis option DOES NOT IMPACT performance and has a SIGNIFICANT improvement to visuals.",
                    new AcceptableValueRange<int>(0, 100)));
            ApplyFalloff();
            InverseSquare.SettingChanged += (_, __) => ApplyFalloff();

            InstancingOn = Setting(Speed, "Instancing and indirect rendering", true,
                "Repeated models are drawn in batches that the graphics card sorts itself. \"Point light shadows\" and \"Global illumination\" need it.\n\nThis option SIGNIFICANTLY INCREASES CPU and GPU performance and has NO EFFECT on visuals.");
            FlickerCulling = Setting(Speed, "Flicker culling", true,
                "Lights far away or off screen stop flickering.\n\nThis option SLIGHTLY INCREASES CPU performance and has NO NOTICEABLE EFFECT on visuals.");
            FlickerDistance = Setting(Speed, "Flicker culling distance", 15f,
                new ConfigDescription("How far away (metres) a light still flickers. It also has to light something on screen.",
                    new AcceptableValueRange<float>(0f, 250f)));
            Greyed.Bind(this);
            Presets.Watch(this);
            Greyed.Watch();

            AssetBundle bundle = null;
            using (Stream stream = typeof(Plugin).Assembly.GetManifestResourceStream(BundleResource))
                if (stream != null)
                {
                    using (var reader = new BinaryReader(stream))
                    {
                        byte[] bytes = reader.ReadBytes(checked((int)stream.Length));
                        if (bytes.Length == stream.Length) bundle = AssetBundle.LoadFromMemory(bytes);
                    }
                }
            if (bundle != null)
            {
                foreach (Shader s in bundle.LoadAllAssets<Shader>())
                {
                    if (s.name == "Hidden/WireToonDeferredShading") _shader = s;
                    else if (s.name == "Hidden/WireShadowCaster") ShadowCache.CasterShader = s;
                    else if (s.name == "Hidden/WireShadowCombine") ShadowCache.CombineShader = s;
                    else if (s.name == "Hidden/WireAOApply") AmbientOcclusion.BounceShader = s;
                    else if (s.name == "Hidden/WireTiledLights") ShadowCache.TiledShader = s;
                    else if (s.name == "Wire/LitParticles") ShadowCache.LitParticlesShader = s;
                    else if (s.name == "Wire/Smoke") GiParticles.Smoke = s;
                    else if (s.name == "Wire/Splash") GiParticles.Splash = s;
                    else if (s.name == "Hidden/WireContactApply") ContactShadows.ApplyShader = s;
                    else if (s.name == "Hidden/WirePiece") Instancing.PieceShader = s;
                    else if (s.name == "Hidden/WireRock") Instancing.RockShader = s;
                    else if (s.name == "Hidden/WireVegetation") Instancing.VegShader = s;
                    else if (s.name == "Hidden/WireCreature") Instancing.CreatureShader = s;
                    else if (s.name == "Hidden/WireRug") Instancing.RugShader = s;
                    else if (s.name == "Hidden/WireTwoSided") Instancing.TwoSidedShader = s;
                    else if (s.name == "Hidden/WireGrass") Instancing.GrassShader = s;
                    else if (s.name == "Hidden/WireFlow") Instancing.FlowShader = s;
                    else if (s.name == "Hidden/WireOcclusionMask") Occlusion.MaskShader = s;
                    else if (s.name == "Hidden/WireSunProjection") Instancing.SunProjectionShader = s;
                    else if (s.name == "Hidden/WireRainMask") Instancing.RainMaskShader = s;
                }
                foreach (ComputeShader cs in bundle.LoadAllAssets<ComputeShader>())
                    if (cs.name == "WireTiledLights") ShadowCache.TiledCompute = cs;
                    else if (cs.name == "WireContactShadows") ContactShadows.Compute = cs;
                    else if (cs.name == "WirePieceCull") Instancing.CullCompute = cs;
                    else if (cs.name == "WireOcclusion") Occlusion.Compute = cs;
                    else if (cs.name == "WireShadowReach") ShadowCache.ReachCompute = cs;
            }
            if (_shader == null || !_shader.isSupported || ShadowCache.CasterShader == null ||
                ShadowCache.CombineShader == null)
            {
                Logger.LogError("Shaders not found or not supported. The game's own lighting stays.");
                return;
            }

            ShadowCache.LightingShader = _shader;
            _original = GraphicsSettings.GetCustomShader(BuiltinShaderType.DeferredShading);
            _originalMode = GraphicsSettings.GetShaderMode(BuiltinShaderType.DeferredShading);

            _harmony = new Harmony(Guid);
            foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
            {
                try { _harmony.CreateClassProcessor(type).Patch(); }
                catch (Exception e) { Logger.LogError("Couldn't patch " + type.Name + ": " + e.Message); }
            }
            Instancing.VerifyTextureHooks(Guid);
            try { FarLandsLink.Hook(_harmony); }
            catch (Exception e) { Logger.LogError("Couldn't hook FarLands: " + e.Message); }

            // One-time transpiler; check that the existing vanilla flicker
            // method is actually patched. No per-frame monitoring.
            var flickerInfo = Harmony.GetPatchInfo(
                AccessTools.Method(typeof(LightFlicker), nameof(LightFlicker.CustomUpdate)));
            bool positionalJitterDisabled = false;
            if (flickerInfo != null)
                foreach (var patch in flickerInfo.Transpilers)
                    if (patch.owner == Guid)
                        positionalJitterDisabled = true;
            if (!positionalJitterDisabled)
                Logger.LogError("[firelight] Could not verify LightFlicker positional-jitter patch; some fire shadows may still wobble.");


            gameObject.AddComponent<ShadowCache>();
            UseShader.SettingChanged += (_, __) =>
            {
                Apply(); AmbientOcclusion.Apply(); ContactShadows.Apply(); CloudShadows.Apply(); Sky.Apply(); Reflections.Host.Apply(); if (!UseShader.Value) { Occlusion.Disable(); if (!Instancing.BenchVanilla) Instancing.Disable(); }
                // the weather's materials back to the game's shader, or to ours (the benchmark's
                // vanilla phase turns Enabled off too)
                ShadowCache.LitSettingChanged();
                if (UseShader.Value) Streaming.SwitchedOn();
                ShadowCache.ShadowsSettingChanged(); // the lights now, not at the next look (the game may be paused)
            };
            Apply();
            ContactShadows.Apply();
            CloudShadows.Apply();
            Sky.Apply();
            Reflections.Host.Init();
        }

        // every plugin is loaded by now
        private void Start()
        {
            if (_harmony == null) return;
            try { ShadowCache.HookEditingModes(_harmony); }
            catch (Exception e) { Logger.LogError("Couldn't hook an editing mode: " + e.Message); }
        }

        private void Update()
        {
            LampDistance.Tick(); // (before anything reads the lamps this frame)
            if (_shader != null) Reflections.Host.Tick();
        }


        private void Apply()
        {
            if (UseShader.Value)
            {
                GraphicsSettings.SetShaderMode(BuiltinShaderType.DeferredShading, BuiltinShaderMode.UseCustom);
                GraphicsSettings.SetCustomShader(BuiltinShaderType.DeferredShading, _shader);
            }
            else
            {
                GraphicsSettings.SetCustomShader(BuiltinShaderType.DeferredShading, _original);
                GraphicsSettings.SetShaderMode(BuiltinShaderType.DeferredShading, _originalMode);
            }
        }

        private void OnDestroy()
        {
            Sky.Stop();
            if (_shader != null) Reflections.Host.Stop();
            _harmony?.UnpatchSelf();
            if (_shader == null)
                return;
            GraphicsSettings.SetCustomShader(BuiltinShaderType.DeferredShading, _original);
            GraphicsSettings.SetShaderMode(BuiltinShaderType.DeferredShading, _originalMode);
        }
    }
}

