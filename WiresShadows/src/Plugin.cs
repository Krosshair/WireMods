using System.Collections.Generic;
using System;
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
        public const string Version = "0.9.0";

        private const string BundleResource = "wiresshadows.bundle"; // the shaders, built into the DLL

        internal static ManualLogSource Log;
        // Benchmark temporarily turns the cached path off; normal play always uses it.
        internal static bool CachedShadows = true;
        // The benchmark's Valheim and light-shadow phases: the maps are kept (not drawn from, not freed), so
        // the full mod after them goes on with them instead of drawing every light again.
        internal static bool BenchKeepMaps;
        internal const int Slots = 24;
        internal const int FarSlots = 40;
        internal const int UltraSlots = 24;
        internal const float UltraDistance = 150f;
        internal const int FarMovingLights = 8;

        internal const float Distance = 60f;
        internal static ConfigEntry<bool> Benchmark;
        internal static ConfigEntry<bool> SunCascadeSelection;
        // Kajetan's testing tools, only with BepInExconfigwire.valheim.shadows.dev present: the switches
        // below. Without it they keep their
        // defaults in memory and nothing of them is written to the config.
        internal static bool Dev;

        internal static ConfigEntry<bool> TiledLights, CacheDepthRejection;
        internal static ConfigEntry<bool> LitParticles;
        internal static ConfigEntry<bool> ModAO;
        internal static ConfigEntry<bool> OcclusionCulling;
        internal static ConfigEntry<bool> BatchPieces, BatchRocks, BatchTrees;
        internal static ConfigEntry<bool> BurleyDiffuse;
        internal static ConfigEntry<bool> SmoothShading;
        internal static ConfigEntry<int> InverseSquare;
        internal static ConfigEntry<bool> FalloffOn;
        internal static ConfigEntry<bool> WeatherFacing;
        internal static ConfigEntry<bool> ContactShadowsOn;
        internal static ConfigEntry<bool> CloudShadowsOn;
        internal enum ShadowMode { All, Limited, Off }
        internal static ConfigEntry<ShadowMode> Shadows;
        private static readonly int BurleyId = Shader.PropertyToID("_WireBurley");
        
        internal static ConfigEntry<bool> FlickerCulling;
        internal static ConfigEntry<float> FlickerDistance;
        internal static bool BenchRunning; // the log is on while the benchmark runs

        internal static ConfigEntry<bool> UseShader;

        private Shader _original;
        private BuiltinShaderMode _originalMode;
        private Shader _shader;
        private Harmony _harmony;

        // Shudnal/BepInEx ConfigurationManager identifies these public
        // attributes by NAME via reflection. No dependency on its DLL.
        public sealed class ConfigurationManagerAttributes
        {
            public int? Order { get; set; }
        }

        private int _order = 1000;

        private ConfigEntry<T> Setting<T>(string section, string name, T value, string help) =>
            Setting(section, name, value, new ConfigDescription(help));

        private ConfigFile _hidden;
        private ConfigEntry<bool> DevSetting(string section, string name, bool value, string help)
        {
            if (Dev) return Setting(section, name, value, help);
            if (_hidden == null)
                _hidden = new ConfigFile(Path.Combine(Paths.ConfigPath, Guid + ".dev.cfg"), false) { SaveOnConfigSet = false };
            return _hidden.Bind(section, name, value, help);
        }

        private const string General = "1 - General", Look = "2 - Look", Falloff = "2.1 - Light Falloff", Speed = "3 - Performance", Testing = "4 - Testing";

        // In-game menu: listed in the order bound here, the sections by their number.
        private ConfigEntry<T> Setting<T>(string section, string name, T value, ConfigDescription description, string was = null)
        {
            var a = new ConfigurationManagerAttributes { Order = _order-- };
            ConfigEntry<T> entry = Config.Bind(section, name, value,
                new ConfigDescription(description.Description, description.AcceptableValues, a));
            KeepOldValue(entry, "General", name);
            if (was != null) { KeepOldValue(entry, "General", was); KeepOldValue(entry, section, was); }
            return entry;
        }

        // Up to 0.3.6 every setting was under [General], and some had other names. A value someone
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

        private static void ApplyFalloff() =>
            Shader.SetGlobalFloat("_WireInverseSquare", FalloffOn.Value ? InverseSquare.Value / 100f : 0f);
        private static void ApplySmooth(bool smooth)
        {
            if (smooth) Shader.EnableKeyword("WIRE_SMOOTH_ALL"); else Shader.DisableKeyword("WIRE_SMOOTH_ALL");
        }
        private void Awake()
        {
            Log = Logger;
            Dev = File.Exists(Path.Combine(Paths.ConfigPath, Guid + ".dev"));
            UseShader = Setting(General, "Enabled", true,
                "Master switch for Wire's Shadows. Off restores Valheim's lighting and shadows.");
            Shadows = Setting(General, "Shadows", ShadowMode.All,
                "Which placed lights cast shadows. All: every light. Limited (not recommended): only the lights Valheim gives shadows (fires, braziers, hearths, lanterns); sconces, standing torches and the like get none. It only saves fps when many creatures are inside your lights' reach, and it saves video memory. Off: no shadows from placed lights. Passing effects (spells, a boss's fire) get none from the mod in any mode. Valheim's Point light shadows setting isn't used for placed lights.");
            Shadows.SettingChanged += (_, __) => ShadowCache.ShadowsSettingChanged();
            // All rendering quality and capacity choices now use the working
            // built-in defaults. They are not user-facing configuration toggles.
            // Existing shadow fallbacks handle unsupported GPU formats.

            BurleyDiffuse = Setting(Look, "Enhanced shading", true,
                new ConfigDescription("More natural shading from every light (Burley's diffuse, the one in Unity's Standard shader): rough surfaces such as ground, rock, wood and foliage brighten a little when the light is behind you, smooth ones darken a little at their edges. Looks softer and more believable. Off: Valheim's look. Needs Enabled on."),
                "Diffuse lighting");
            Shader.SetGlobalFloat(BurleyId, BurleyDiffuse.Value ? 1f : 0f);
            BurleyDiffuse.SettingChanged += (_, __) => Shader.SetGlobalFloat(BurleyId, BurleyDiffuse.Value ? 1f : 0f);
            SmoothShading = Setting(Look, "Smooth shading", false,
                "Light fades smoothly from lit to unlit instead of in Valheim's toon steps, for the sun, moon and every light. Just as bright overall. Off: Valheim's steps. Needs Enabled on.");
            ApplySmooth(SmoothShading.Value);
            SmoothShading.SettingChanged += (_, __) => ApplySmooth(SmoothShading.Value);
            ModAO = Setting(Look, "Improved AO", true,
                new ConfigDescription("Improves Valheim's ambient occlusion (the shade in corners and creases): light bouncing between surfaces is taken into account, so bright surfaces darken less and coloured ones keep their colour instead of going grey. Looks warmer and less dirty. Steady from frame to frame. Off: Valheim's. Needs Enabled on."),
                "Ambient occlusion");
            ModAO.SettingChanged += (_, __) => { AmbientOcclusion.Apply(); };
            WeatherFacing = Setting(Look, "Weather catches light", true,
                "Rain and snow are lit by which way each flake faces the light, so flakes turned toward a fire or the moon catch it and those turned away stay dark, instead of flat white specks. Off: Valheim's look. Needs Enabled on.");
            WeatherFacing.SettingChanged += (_, __) => ShadowCache.FacingSettingChanged();
            ContactShadowsOn = Setting(Look, "Contact shadows", true,
                "Short sun and moon shadows Valheim's shadow map is too coarse for: stones on the ground, plank edges, the foot of a post, traced on screen toward the sun (Bend Studio's screen-space shadows). Only direct sunlight and moonlight is darkened. Off: Valheim's sun and moon shadows alone. Needs Enabled on.");
            ContactShadowsOn.SettingChanged += (_, __) => ContactShadows.Apply();
            CloudShadowsOn = Setting(Look, "Cloud shadows", true,
                "Valheim's clouds shade the land under them, drifting as they do.");
            CloudShadowsOn.SettingChanged += (_, __) => CloudShadows.Apply();

            // Light falloff: its own group under Look. Off by default (it is a matter of taste).
            FalloffOn = Setting(Falloff, "Light falloff", false,
                "Placed lights and torches fade the way real light does: brighter right by the flame, about the same half way out, a little darker at the edge of their reach. Off: Valheim's fade. Needs Enabled on.");
            InverseSquare = Setting(Falloff, "Falloff strength", 50,
                new ConfigDescription("How far toward real light's fade it goes. 0: Valheim's fade. 100: all the way. Does nothing while Light falloff is off.",
                    new AcceptableValueRange<int>(0, 100)));
            ApplyFalloff();
            FalloffOn.SettingChanged += (_, __) => ApplyFalloff();
            InverseSquare.SettingChanged += (_, __) => ApplyFalloff();
            LitParticles = DevSetting(Speed, "Weather lit in one pass", true,
                "Rain, snow, mist and wind dust lit by every nearby point light in one draw, instead of Valheim drawing them again for each light (one more draw call per light per weather effect). Same look. Off: Valheim's way.");
            LitParticles.SettingChanged += (_, __) => ShadowCache.LitSettingChanged();
            FlickerCulling = Setting(Speed, "Flicker culling", true,
                "Lights far away or fully off screen stop flickering, where nobody sees it. Lights that fade out still do.");
            FlickerDistance = Setting(Speed, "Flicker distance", 15f,
                new ConfigDescription("How far away (metres) a light still flickers. It also has to light something on screen.",
                    new AcceptableValueRange<float>(0f, 250f)));
            CacheDepthRejection = DevSetting(Speed, "Cached depth rejection", true, "D3D11: use conservative hardware depth rejection for cached flat casters. Original distance minimum, bias and resolution retained. Off: original min-blend path.");
            TiledLights = DevSetting(Speed, "Lights in one pass", true,
                "Every point light in one pass instead of one pass each. Off: Valheim's way, one at a time.");
            OcclusionCulling = DevSetting(Speed, "Occlusion culling", true,
                "Batched pieces and rocks fully hidden behind others (the rooms upstairs from the basement, the inside of a house from outside) aren't drawn; their shadows stay. Works with Batch pieces and Batch rocks. Off: Valheim's way.");
            OcclusionCulling.SettingChanged += (_, __) => { if (!OcclusionCulling.Value) Occlusion.Disable(); };
            BatchPieces = DevSetting(Speed, "Batch pieces", true,
                "Build pieces sharing a material are drawn together, every model in one go, and the graphics card picks which ones need drawing, so the processor does far less. Same look, each piece keeps its own colour variation. Off: Valheim's way.");
            BatchRocks = DevSetting(Speed, "Batch rocks", true,
                "Rocks and other still world objects of rock material are drawn together like pieces. Off: Valheim's way.");
            // any of them changed: every batch is dropped and built again with the new choice (next frame)
            System.EventHandler rebatch = (_, __) => Instancing.Disable();
            BatchPieces.SettingChanged += rebatch;
            BatchRocks.SettingChanged += rebatch;
            BatchTrees = DevSetting(Speed, "Batch trees", true, "Batch compatible vegetation. Off restores original vegetation renderers for diagnosis.");
            BatchTrees.SettingChanged += rebatch;

            Benchmark = Setting(Testing, "Benchmark", false,
                "Measures your frame rate with the mod on and with it off where you stand, with the 1% low (under a minute at 40 fps or more). Stand still and keep the same view meanwhile. Resets itself.");
            SunCascadeSelection = DevSetting(Speed, "Sun cascade selection", true, "D3D11 per-cascade indirect selection: each sun cascade draws only the casters that can shadow the view. Keeps original range, resolution, LODs, fades and shader cascade guard. Benchmark each part tests the opposite setting.");
            SunCascadeSelection.SettingChanged += (_, __) => Instancing.SunSettingChanged();
            Benchmark.SettingChanged += (_, __) => { if (Benchmark.Value && GetComponent<Bench>() == null) gameObject.AddComponent<Bench>(); };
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
                Apply(); AmbientOcclusion.Apply(); ContactShadows.Apply(); CloudShadows.Apply(); if (!UseShader.Value) { Occlusion.Disable(); if (!Instancing.BenchVanilla) Instancing.Disable(); }
                // the weather's materials back to the game's shader and values, or to ours (the benchmark's
                // vanilla phase turns Enabled off too)
                ShadowCache.LitSettingChanged(); ShadowCache.FacingSettingChanged();
            };
            Apply();
            ContactShadows.Apply();
            CloudShadows.Apply();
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
            _harmony?.UnpatchSelf();
            if (_shader == null)
                return;
            GraphicsSettings.SetCustomShader(BuiltinShaderType.DeferredShading, _original);
            GraphicsSettings.SetShaderMode(BuiltinShaderType.DeferredShading, _originalMode);
        }
    }
}

