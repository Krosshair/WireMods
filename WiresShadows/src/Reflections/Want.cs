namespace WiresShadows.Reflections
{
    // What the settings ask for. Each water effect stands on its own: with all of them off the water is Valheim's.
    internal static class Want
    {
        private static bool Mod => Plugin.UseShader.Value;
        internal static bool Water => Mod && (Settings.WaterTrace.Value || Settings.Live.Value || Settings.Specular.Value || Settings.RainRipples.Value);
        internal static bool WaterTrace => Mod && Settings.WaterTrace.Value && SunPass.Works;
        internal static bool Objects => Mod && Settings.ObjectTrace.Value;
        internal static bool Live => Mod && Settings.Live.Value;
        internal static bool Caustics => Mod && Settings.Caustics.Value;
        internal static bool Refraction => Mod && Settings.Refraction.Value;
        internal static bool Enabled => Water || Objects || Caustics || Refraction;
    }
}
