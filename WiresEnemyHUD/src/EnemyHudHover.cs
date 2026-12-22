using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace EnemyHudRework
{
    // What you're looking at, and for how long it still counts.
    public sealed partial class EnemyHudReworkPlugin
    {
        // ---- What you're looking at ----
        // One check for everything that cares (hit predictions, Dynamic
        // icons, Dynamic HP numbers): the game's own hover creature, read
        // once a frame. Enemies you just looked away from are remembered
        // with the time, for the delay settings; that list is tiny and
        // empties itself.
        private ConfigEntry<bool> _dynamicHp;
        private ConfigEntry<bool> _starCount;
        private ConfigEntry<bool> _enemyAimFade;
        // Players: the crosshair check the nameplate fading uses, with one
        // delay for both it and their Dynamic HP numbers.
        private ConfigEntry<bool> _playerDynamicHp;
        private ConfigEntry<float> _hoverDelay; // one delay for all of them

        private bool AimedAtRecently(EnemyUiState state)
        {
            return Time.time <= state.Fade.LastAimedAt + _hoverDelay.Value;
        }
        private LookMemory _look;
        private LookMemory Look => _look ?? (_look = new LookMemory(MarkIconsDirty));
        private bool RemembersLooks => _dynamicMode.Value || _dynamicHp.Value || _enemyAimFade.Value;

        private void UpdateLookTarget(Character lookedAt)
        {
            Look.Update(lookedAt, RemembersLooks, _hoverDelay.Value);
        }

        internal void NoteReveal(Character c)
        {
            if (RemembersLooks) Look.KeepUntil(c, Time.time + DamageShowSeconds);
        }

        private void MarkIconsDirty(Character c)
        {
            EnemyUiState st;
            if (c != null && _dynamicMode.Value && _states.TryGetValue(c, out st) && st.Weakness != null)
                st.Weakness.Dirty = true;
        }

        private bool LookedAtRecently(Character c) { return Look.Recently(c, _hoverDelay.Value); }

        // What you're looking at and what you just looked away from.
        private sealed class LookMemory
        {
            private readonly System.Action<Character> _changed;
            private Character _looked;
            private struct LookedAway { public Character C; public float At; }
            private readonly List<LookedAway> _lookedAway = new List<LookedAway>();

            internal LookMemory(System.Action<Character> changed) { _changed = changed; }

            internal void Update(Character lookedAt, bool remember, float delay)
            {
                // Nothing uses the memory with all three off: just follow the
                // target (hit predictions read it directly) and keep no list.
                if (!remember)
                {
                    if (_lookedAway.Count > 0) _lookedAway.Clear();
                    _looked = lookedAt;
                    return;
                }
                float now = Time.time;
                if (!ReferenceEquals(lookedAt, _looked))
                {
                    if (_looked != null) KeepUntil(_looked, now);
                    _looked = lookedAt;
                    _changed(lookedAt);
                }
                if (_lookedAway.Count == 0) return;
                for (int i = _lookedAway.Count - 1; i >= 0; i--)
                {
                    LookedAway e = _lookedAway[i];
                    bool over = now >= e.At + delay;
                    if (over) _changed(e.C);
                    if (over || e.C == null) _lookedAway.RemoveAt(i);
                }
            }

            // Counts a creature as looked at until the given time (then its
            // delays run from there). Looking away uses "now"; a hit or parry
            // reveal uses the end of the reveal, so revealed creatures get their
            // HP numbers, icons and full opacity exactly like looked-at ones.
            internal void KeepUntil(Character c, float until)
            {
                if (c == null) return;
                for (int i = 0; i < _lookedAway.Count; i++)
                {
                    if (!ReferenceEquals(_lookedAway[i].C, c)) continue;
                    LookedAway e = _lookedAway[i];
                    e.At = Mathf.Max(e.At, until);
                    _lookedAway[i] = e;
                    _changed(c);
                    return;
                }
                _lookedAway.Add(new LookedAway { C = c, At = until });
                _changed(c);
            }

            // Looked at now, or looked away less than the hover delay ago.
            internal bool Recently(Character c, float delay)
            {
                if (c == null) return false;
                if (ReferenceEquals(c, _looked)) return true;
                float now = Time.time;
                for (int i = 0; i < _lookedAway.Count; i++)
                    if (ReferenceEquals(_lookedAway[i].C, c)) return now < _lookedAway[i].At + delay;
                return false;
            }
        }
    }
}
