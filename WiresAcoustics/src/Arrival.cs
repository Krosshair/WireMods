using UnityEngine;

namespace WiresAcoustics
{
    // Portalling or loading: you'd hear everything with the last place's room, or none, until the new
    // one is measured. So the sound fades out and in with Valheim's loading screen; the measuring is
    // done well before the screen has cleared.
    internal static class Arrival
    {
        private static float s_gain = 1f;
        private static bool s_away, s_held;
        private static AudioSource s_through;

        // The portal hum you take with you (PortalLoop) goes on as it is.
        internal static void PlayThrough(AudioSource hum)
        {
            hum.ignoreListenerVolume = true;
            s_through = hum;
        }

        internal static void Step()
        {
            Hud hud = Plugin.Enabled.Value ? Hud.instance : null; // none in the main menu
            if (hud == null)
            {
                s_gain = 1f; s_away = false;
            }
            else
            {
                Player player = Player.m_localPlayer;
                if (player == null || player.IsTeleporting())
                {
                    s_away = true;
                    s_gain = Mathf.Min(s_gain, 1f - hud.m_loadingScreen.alpha);
                }
                else
                {
                    if (s_away) { s_away = false; Room.Arrived(); }
                    if (s_held) s_gain = 1f - hud.m_loadingScreen.alpha;
                }
            }
            if (s_through != null && !s_away && s_gain >= 1f) { s_through.ignoreListenerVolume = false; s_through = null; }
            // Only written while held down (and once to let go): the game's videos set it too.
            if (s_gain >= 1f && !s_held) return;
            if (hud != null && CinematicsManager.IsPlaying()) return;
            AudioListener.volume = s_gain;
            s_held = s_gain < 1f;
        }
    }
}
