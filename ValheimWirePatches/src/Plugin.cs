using System;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

namespace ValheimWirePatches
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency(VpoCompat.Guid, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInProcess("valheim.exe")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "wire.valheimwirepatches";
        public const string Name = "Valheim Wire Patches";
        public const string Version = "0.1.8";

        internal static Plugin Instance;

        internal static ConfigEntry<bool> DoubleClickSound;
        internal static ConfigEntry<bool> TeleportLighting;
        internal static ConfigEntry<bool> LightningLighting;
        internal static ConfigEntry<bool> RugsOnFloor;
        internal static ConfigEntry<bool> AshlandsGrass;
        internal static ConfigEntry<bool> SnapSearch;
        internal static ConfigEntry<bool> BuildMenuLag;

        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;

            // Valheim Community Patch has these now. They're under a new heading so that they
            // start off for everyone, including those who had them on.
            const string InVcp = "Fixes in Valheim Community Patch";
            DoubleClickSound = Config.Bind(InVcp, "Double click sound", false,
                "Inventory tabs and buttons (Craft, Upgrade, Skills, Trophies, Achievements...) play the click sound twice. Only one plays.");
            TeleportLighting = Config.Bind(InVcp, "Lighting after teleporting", false,
                "After a portal, a dungeon entrance or loading in, the lighting breaks for a few seconds and comes back in a wave spreading out from you. It stays right.");
            LightningLighting = Config.Bind(InVcp, "Lighting stuck on lightning flashes", false,
                "The lighting can get stuck with a lightning flash in it for a few seconds. It waits until the flash is over.");

            RugsOnFloor = Config.Bind(InVcp, "Floating rugs", false,
                "Rugs and carpets hover a few centimetres above the floor. Their edges touch it. On bumpy ground and stones they lie on top of the bumps.");
            AshlandsGrass = Config.Bind(InVcp, "Black flecks in Ashlands grass", false,
                "Ashlands grass flickers black here and there as it sways. It keeps its colour.");
            SnapSearch = Config.Bind("Fixes", "Low FPS while building", true,
                "Holding a building piece in a big base costs a lot of FPS. It costs much less, and pieces snap as before.");
            BuildMenuLag = Config.Bind("Fixes", "Build menu lag", true,
                "Opening the build menu, and going back to All in it, causes a lag spike. It's shorter.");
            Localization.OnLanguageChange += BuildMenu.LanguageChanged;

            foreach (string old in new[] { "Floating rugs", "Double click sound", "Lighting after teleporting", "Lighting stuck on lightning flashes", "Black flecks in Ashlands grass" })
                Config.Remove(Config.Bind("Fixes", old, false, "Removed.").Definition);
            Config.Remove(Config.Bind("Performance", "Shadow maps sized to the light", true, "Removed.").Definition);
            Config.Remove(Config.Bind("Fixes", "Shadows for building lights", false, "Removed.").Definition);

            TeleportLighting.SettingChanged += (_, __) => ReflectionSnapshots.SettingChanged();
            RugsOnFloor.SettingChanged += (_, __) => RugFloor.Toggle();

            AshlandsGrass.SettingChanged += (_, __) => AshGrass.Apply();
            BuildMenuLag.SettingChanged += (_, __) => BuildMenu.SettingChanged();

            _harmony = new Harmony(Guid);
            foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
            {
                try { _harmony.CreateClassProcessor(type).Patch(); }
                catch (Exception e) { Logger.LogError("Couldn't patch " + type.Name + ": " + e.Message); }
            }

            // VPO swaps in its own reflection renderer, which skips the snapshot fixes.
            if (TeleportLighting.Value || LightningLighting.Value)
                VpoCompat.Remove(_harmony, Logger, AccessTools.Method(typeof(ReflectionUpdate), "Start"), "ValheimPerformanceOptimizations.Patches.VPOReflectionRenderer");
        }

        // Invoke() targets for ReflectionSnapshots
        internal void ReflectionGiveUp() => ReflectionSnapshots.GiveUp();
        internal void ReflectionTerrainTimeout() => ReflectionSnapshots.TerrainTimeout();
        internal void ReflectionFadeBack() => ReflectionSnapshots.RestoreFade();

        private void OnDestroy()
        {
            Localization.OnLanguageChange -= BuildMenu.LanguageChanged;
            _harmony?.UnpatchSelf();
        }
    }
}
