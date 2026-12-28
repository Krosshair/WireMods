namespace WiresShadows.Reflections
{
    // Starts and stops the reflections, caustics and refraction with their settings. Nothing of them runs while all are off.
    internal static class Host
    {
        private static bool s_running, s_rain;

        internal static void Init()
        {
            Apply();
        }

        internal static void Apply()
        {
            bool wanted = Want.Enabled;
            if (wanted == s_running) return;
            s_running = wanted;
            if (wanted)
            {
                Settings.Start();
                Reflect.Start();
                return;
            }
            Stop();
        }

        internal static void Stop()
        {
            s_running = false;
            Settings.Stop();
            Reflect.Stop();
        }

        // once a frame: the rain's look (which also works without reflections)
        internal static void Tick()
        {
            bool rain = Want.Water || (Plugin.UseShader.Value && Settings.RainVariation.Value);
            if (rain) Precipitation.UpdateVisuals();
            else if (s_rain) RainStyle.Restore();
            s_rain = rain;
        }
    }
}
