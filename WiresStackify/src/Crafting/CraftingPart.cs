using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace WiresStackify.Crafting
{
    // Crafting from named chests, once a mod of its own and now part of Stackify.
    // It keeps its own component.
    internal sealed class StackifyCraftingPlugin : MonoBehaviour
    {
        internal const string HarmonyId = "kajetan.valheim.stackify.crafting";
        // The standalone Balanced Craft mod: detected, and its settings carried over.
        internal const string OldModGuid = "wire.valheim.balancedcraftfromnearbychests";

        internal static StackifyCraftingPlugin Instance;
        internal static ManualLogSource Log;
        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;
            Log = WiresStackify.StackifyPlugin.Log;
            ConfigFile config = WiresStackify.StackifyPlugin.Instance.Config;

            try { CarryOverSettings(config); }
            catch (System.Exception e) { Log.LogWarning("Couldn't carry over the Balanced Craft settings: " + e.Message); }
            WiresStackify.StackifyConfigLayout.Carry(config);
            StackifyModConfig.Bind(config);
            StackifyRouteRegistry.SeedKnownRoutes();
            StackifySharedRouteRegistry.SeedKnownGroups();
            WiresStackify.StackifyConfigLayout.Tidy(config);

            _harmony = new Harmony(HarmonyId);
            // One class at a time: a patch broken by a game update only
            // switches off its own part.
            foreach (System.Type type in AccessTools.GetTypesFromAssembly(typeof(StackifyCraftingPlugin).Assembly))
            {
                if (type.Namespace != typeof(StackifyCraftingPlugin).Namespace) continue;
                try { _harmony.CreateClassProcessor(type).Patch(); }
                catch (System.Exception e) { Log.LogError("Patch failed for " + type.FullName + ": " + e.Message); }
            }
        }

        // The first time, the settings from the standalone mod's file come along:
        // BepInEx gives a setting bound later the value waiting for it here.
        private static void CarryOverSettings(ConfigFile config)
        {
            string old = Path.Combine(Paths.ConfigPath, OldModGuid + ".cfg");
            if (!File.Exists(old) || !File.Exists(config.ConfigFilePath) ||
                File.ReadAllText(config.ConfigFilePath).Contains("[Shared Keywords]") ||
                File.ReadAllText(config.ConfigFilePath).Contains("[" + WiresStackify.StackifyConfigLayout.Shared + "]")) return;
            var orphans = AccessTools.Property(typeof(ConfigFile), "OrphanedEntries")
                ?.GetValue(config) as Dictionary<ConfigDefinition, string>;
            if (orphans == null) return;
            string section = "";
            foreach (string raw in File.ReadAllLines(old))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    section = line.Substring(1, line.Length - 2);
                    if (section == "General" || section == "Visuals") section = StackifyModConfig.MainSection;
                    continue;
                }
                int equals = line.IndexOf('=');
                if (equals > 0)
                    orphans[new ConfigDefinition(section, line.Substring(0, equals).Trim())] = line.Substring(equals + 1).Trim();
            }
        }

        // Hover/context events come from vanilla Player.UpdateHover, with
        // no independent 80ms hover polling. One known chest is reconciled
        // every 0.25s for remote-player title changes that have no local event.
        private void Start()
        {
            InvokeRepeating(nameof(ReconcileRemoteChestNames), 0.25f, 0.25f);
        }

        private void ReconcileRemoteChestNames()
        {
            StackifyContainerRegistry.TickReconcile();
        }

        internal static void Wake()
        {
            if (Instance != null && !Instance.enabled)
                Instance.enabled = true;
        }

        private static bool Busy =>
            StackifyMultiUserChestCompat.NeedsUpdate ||
            StackifyConnectionVisuals.Busy ||
            StackifyVanillaConnectionFade.Busy ||
            StackifyContainerRegistry.Busy;

        private void Update()
        {
            StackifyMultiUserChestCompat.Update();
            StackifyContainerRegistry.TickPending();
            StackifyConnectionVisuals.Update();
            StackifyVanillaConnectionFade.Tick();
            if (!Busy)
                enabled = false;
        }

        private void OnDestroy()
        {
            StackifyConnectionVisuals.Cleanup();
            StackifyVanillaConnectionFade.Cleanup();
            StackifyRefillTargetRegistry.Clear();
            StackifyContainerRegistry.Clear();
            StackifyKeywordSync.Reset();
            StackifyMultiUserChestCompat.Reset();

            if (_harmony != null)
                _harmony.UnpatchSelf();

            Log = null;
            Instance = null;
        }
    }
}
