using System.Collections.Generic;
using UnityEngine;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        private readonly Dictionary<Character, float> _lastCriticalHits = new Dictionary<Character, float>();
        private readonly List<Character> _oldCriticals = new List<Character>();

        // One nameplate's critical hit flash.
        private sealed class HealthOutline
        {
            public float StartsAt = -999f;
            public float EndsAt = -999f;
            public float ObservedCriticalUntil = -999f;

            // How lit the bar's frame is now, given until when the creature's
            // latest critical hit counts.
            internal float Alpha(bool hit, float localUntil, float now)
            {
                if (hit && localUntil > now && localUntil > ObservedCriticalUntil)
                {
                    ObservedCriticalUntil = localUntil;
                    StartsAt = now;
                    EndsAt = now + GetPlayerStaggerFlashDuration();
                }

                float duration = EndsAt - StartsAt;
                float progress = duration > .001f ? (now - StartsAt) / duration : 1f;
                // Drawn like the game's flash: the bar's dark frame itself lights
                // up (see ApplyFrameFlash).
                return VanillaFlash(progress);
            }
        }

        private static void SetupCriticalOutline(EnemyUiState state)
        {
            if (state.Bar.HealthRect == null || state.Kind != HudKind.Enemy)
                return;

            state.CritOutline = new HealthOutline();
        }

        private void ShowCriticalHit(Character c)
        {
            if (!_criticalHitFlash.Value || !IsOrdinaryEnemy(c) || c.GetHealth() <= 0f) return;
            float now = Time.unscaledTime;
            if (_lastCriticalHits.Count > 0)
            {
                _oldCriticals.Clear();
                foreach (var entry in _lastCriticalHits)
                    if (entry.Key == null || entry.Value <= now) _oldCriticals.Add(entry.Key);
                foreach (Character old in _oldCriticals) _lastCriticalHits.Remove(old);
            }
            _lastCriticalHits[c] = now + GetPlayerStaggerFlashDuration();
        }

        private void UpdateCriticalOutline(EnemyUiState state)
        {
            if (!_criticalHitFlash.Value)
            {
                state.CritFlashAlpha = 0f;
                return;
            }
            if (state.CritOutline == null)
                return;
            float localUntil;
            bool hit = _lastCriticalHits.TryGetValue(state.Character, out localUntil);
            state.CritFlashAlpha = state.CritOutline.Alpha(hit, localUntil, Time.unscaledTime);
        }
    }
}
