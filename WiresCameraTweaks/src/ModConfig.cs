using BepInEx.Configuration;

namespace WiresShakeItUp
{
    internal static class ModConfig
    {
        internal static ConfigEntry<bool> ShakeEnabled;
        internal static ConfigEntry<float> OverallStrength;
        internal static ConfigEntry<float> RumbleStrength;
        internal static ConfigEntry<float> ImpactStrength;
        internal static ConfigEntry<float> ImpactDuration;
        internal static ConfigEntry<float> LongShakeSoftening;
        internal static ConfigEntry<float> MaxRumbleDegrees;
        internal static ConfigEntry<float> FrequencyMultiplier;
        internal static ConfigEntry<float> SecondaryMotion;
        internal static ConfigEntry<float> PositionShake;
        internal static ConfigEntry<float> RollStrength;
        internal static ConfigEntry<bool> DirectionalImpact;
        internal static ConfigEntry<float> ImpactThreshold;

        internal static ConfigEntry<bool> SmoothZoomEnabled;
        internal static ConfigEntry<float> ZoomResponse;
        internal static ConfigEntry<bool> CollisionAutoZoomEnabled;
        internal static ConfigEntry<float> CollisionAutoZoomResponse;

        internal static ConfigEntry<bool> DofEnabled;
        public enum DofMode { Vanilla, LensBlur }
        internal static ConfigEntry<DofMode> DofQuality;
        internal static ConfigEntry<float> DofBlurInTime;
        internal static ConfigEntry<float> DofClearTime;
        internal static ConfigEntry<bool> DofNearBlur;
        internal static ConfigEntry<float> DofAperture;

        internal static ConfigEntry<bool> WideLensEnabled;
        internal static ConfigEntry<float> WideLensFov;
        internal static ConfigEntry<float> WideLensBarrel;

        internal static ConfigEntry<bool> MotionBlurEnabled;
        internal static ConfigEntry<float> MotionBlurStrength;
        internal static ConfigEntry<float> MotionBlurCamera;

        internal static void Bind(ConfigFile file)
        {
            // Written once at the end instead of after every entry.
            file.SaveOnConfigSet = false;
            BindAll(file);
            file.SaveOnConfigSet = true;
            file.Save();
        }

        private static void BindAll(ConfigFile file)
        {
            // Settings from Camera Overhaul experiments that are gone.
            Remove(file, "2 - Collision", "Enabled", "Recovery Response", "Release Delay");
            Remove(file, "3 - Occlusion", "Enabled", "Fade Occluders", "Occluder Alpha", "Dither Occluders",
                "Dither Visibility", "Fade Response", "Ignore Small Obstacles", "Small Obstacle Max Volume",
                "Thin Obstacle Max Thickness");
            Remove(file, "3 - Player Follow", "Enabled", "Maximum Lag Distance", "Response",
                "Maximum Horizontal Lag", "Vertical Response", "Maximum Vertical Lag",
                "Horizontal Catch-up Response", "Horizontal Deadzone", "Maximum Horizontal Lead",
                "Vertical Catch-up Response", "Vertical Deadzone", "Maximum Vertical Lead");
            Remove(file, "4 - Zoom", "Enabled", "Response");
            Remove(file, "5 - Motion", "Enabled", "Strafe Roll", "Turn Roll", "Response", "Roll Response",
                "Camera Lag Distance", "Camera Lag Response");

            // The first settings keep the values someone had in Shake It Up.
            ShakeEnabled = file.Bind(
                "1 - Shake", "Enabled", Old(file, "General", "Enabled", true),
                "Enable the Wire's Shake It Up camera-shake rework.");
            OverallStrength = Float(file, "1 - Shake", "Overall Strength",
                Old(file, "General", "Overall Strength", 0.5f), 0f, 2f, "Master multiplier for camera shake.");
            RumbleStrength = Float(file, "1 - Shake", "Rumble Strength",
                Old(file, "Rumble", "Rumble Strength", 0.85f), 0f, 2f, "Strength of sustained shake after the initial impact.");
            LongShakeSoftening = Float(file, "1 - Shake", "Long Shake Softening",
                Old(file, "Rumble", "Long Shake Softening", 0.8f), 0f, 1f, "Prevents long vanilla shakes from becoming absurdly strong.");
            MaxRumbleDegrees = Float(file, "1 - Shake", "Max Rumble Degrees",
                Old(file, "Rumble", "Max Rumble Degrees", 1.25f), 0.1f, 4f, "Approximate cap for sustained rotational shake.");
            FrequencyMultiplier = Float(file, "1 - Shake", "Frequency Multiplier",
                Old(file, "Rumble", "Frequency Multiplier", 0.9f), 0.25f, 2f, "Speed of sustained shake.");
            SecondaryMotion = Float(file, "1 - Shake", "Secondary Motion",
                Old(file, "Rumble", "Secondary Motion", 0.18f), 0f, 1f, "Subtle second motion layer for less mechanical shake.");
            PositionShake = Float(file, "1 - Shake", "Position Shake",
                Old(file, "Rumble", "Position Shake", 0.018f), 0f, 0.08f, "Small positional shake in metres.");
            ImpactStrength = Float(file, "1 - Shake", "Impact Strength",
                Old(file, "Impact", "Impact Strength", 1f), 0f, 2f, "Strength of the short initial impact punch.");
            ImpactDuration = Float(file, "1 - Shake", "Impact Duration",
                Old(file, "Impact", "Impact Duration", 0.18f), 0.05f, 0.5f, "Length of the initial impact kick.");
            ImpactThreshold = Float(file, "1 - Shake", "Impact Threshold",
                Old(file, "Impact", "Impact Threshold", 0.12f), 0f, 1f, "Tiny shakes below this strength do not receive an extra impact.");
            DirectionalImpact = file.Bind(
                "1 - Shake", "Directional Impact", Old(file, "Impact", "Directional Impact", true),
                "Bias the initial kick away from the shake source.");
            RollStrength = Float(file, "1 - Shake", "Roll Strength",
                Old(file, "Impact", "Roll Strength", 0f), 0f, 1f, "Roll added to impacts. Zero avoids nausea.");

            SmoothZoomEnabled = file.Bind(
                "2 - Smooth Zoom", "Enabled", true,
                "Smooth manual mouse-wheel/controller zoom.");
            ZoomResponse = Float(file, "2 - Smooth Zoom", "Manual Zoom Response",
                18f, 5f, 40f,
                "How quickly manual zoom catches the requested target.");

            CollisionAutoZoomEnabled = file.Bind(
                "2 - Smooth Zoom", "Smooth Collision Auto Zoom", true,
                "Smooth the automatic zoom-out recovery after Valheim collision forces the camera closer. Collision moving inward remains immediate.");
            CollisionAutoZoomResponse = Float(
                file, "2 - Smooth Zoom", "Automatic Zoom Response",
                14f, 4f, 35f,
                "How quickly collision-forced camera distance eases back outward.");

            DofEnabled = file.Bind(
                "3 - Depth of Field", "Enabled", true,
                "Depth of Field rework. Needs Valheim's Depth of Field graphics setting on.");
            DofQuality = file.Bind(
                "3 - Depth of Field", "Quality", DofMode.LensBlur,
                "LensBlur: lens-like focus and bokeh blur. Vanilla: Valheim's own blur with smoother focus.");
            DofBlurInTime = Float(file, "3 - Depth of Field", "Blur In Time",
                0.22f, 0.05f, 3f,
                "Seconds for the background to blur when you look at something closer.");
            DofClearTime = Float(file, "3 - Depth of Field", "Clear Time",
                0.22f, 0.05f, 3f,
                "Seconds for the blur to clear when you look further away.");
            DofNearBlur = file.Bind(
                "3 - Depth of Field", "Near Blur", true,
                "Blur things between the camera and your character, like grass or a branch right at the lens.");
            // Up to 0.2.2 this was "Aperture" with 30 as the default. A value someone picked is kept.
            float pickedAperture = Old(file, "3 - Depth of Field", "Aperture", 30f);
            DofAperture = Float(file, "3 - Depth of Field", "Aperture (mm)",
                13.5f, 1f, 150f,
                "Lens opening in millimetres. 13.5 is an f/1.4 camera lens at Valheim's 65 degree view, 8 a wide open pupil in the dark. Higher blurs more.");
            if (pickedAperture != 30f) DofAperture.Value = pickedAperture;

            WideLensEnabled = file.Bind("4 - Wide Lens", "Enabled", false,
                "Wider field of view with barrel distortion.");
            WideLensFov = Float(file, "4 - Wide Lens", "Extra FOV", 10f, 0f, 30f,
                "Degrees added to Valheim's field of view.");
            WideLensBarrel = Float(file, "4 - Wide Lens", "Barrel Distortion", 1f, 0f, 2f,
                "Lens curvature. 1 magnifies the centre about 6% while the edges stay put.");
            MotionBlurEnabled = file.Bind("5 - Motion Blur", "Enabled", true,
                "Better motion blur in place of Valheim's. Needs Valheim's Motion Blur graphics setting on.");
            MotionBlurStrength = Float(file, "5 - Motion Blur", "Strength", 1f, 0f, 2f,
                "Length of the blur. 1 is as long as Valheim's.");
            MotionBlurCamera = Float(file, "5 - Motion Blur", "Camera Blur", 0.25f, 0f, 1f,
                "How much of it comes from moving and turning the camera. 0 blurs only things that move, 1 everything.");
            MotionBlurEnabled.SettingChanged += delegate { LensEffect.Instance?.GetComponent<MotionBlurEffect>()?.Refresh(); };
            WideLensEnabled.SettingChanged += delegate { LensEffect.Instance?.Refresh(); };
            WideLensFov.SettingChanged += delegate { WideLens.Apply(); };
            WideLensBarrel.SettingChanged += delegate { WideLens.Apply(); };
            DofAperture.SettingChanged += delegate { LensEffect.Instance?.LensChanged(); };
            DofNearBlur.SettingChanged += delegate { LensEffect.Instance?.LensChanged(); };

            DofEnabled.SettingChanged += delegate { LensEffect.Instance?.Refresh(); };
            DofQuality.SettingChanged += delegate { LensEffect.Instance?.Refresh(); };

            Hook(ShakeEnabled);
            Hook(OverallStrength);
            Hook(RumbleStrength);
            Hook(ImpactStrength);
            Hook(ImpactDuration);
            Hook(LongShakeSoftening);
            Hook(MaxRumbleDegrees);
            Hook(FrequencyMultiplier);
            Hook(SecondaryMotion);
            Hook(PositionShake);
            Hook(RollStrength);
            Hook(DirectionalImpact);
            Hook(ImpactThreshold);
            Hook(SmoothZoomEnabled);
            Hook(CollisionAutoZoomEnabled);
        }

        private static ConfigEntry<float> Float(
            ConfigFile file,
            string section,
            string key,
            float value,
            float min,
            float max,
            string description)
        {
            return file.Bind(
                section,
                key,
                value,
                new ConfigDescription(
                    description,
                    new AcceptableValueRange<float>(
                        min,
                        max)));
        }

        // The value of a setting that has moved, taken out of the file.
        private static T Old<T>(ConfigFile file, string section, string key, T value)
        {
            ConfigEntry<T> old = file.Bind(section, key, value, "");
            T kept = old.Value;
            file.Remove(old.Definition);
            return kept;
        }

        // BepInEx only lets go of a line in the file once it has been bound.
        private static void Remove(ConfigFile file, string section, params string[] keys)
        {
            foreach (string key in keys) Old(file, section, key, "");
        }

        private static void Hook<T>(
            ConfigEntry<T> entry)
        {
            entry.SettingChanged += delegate
            {
                ShakeEngine.Reset();
                ZoomEngine.Reset();
                CollisionAutoZoomEngine.Reset();
            };
        }
    }
}
