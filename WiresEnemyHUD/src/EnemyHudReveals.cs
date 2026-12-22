using System.Collections.Generic;
using UnityEngine;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        private sealed class HealthSample
        {
            public float LastHp;
            public float ShowUntil;
            public float ParryUntil;
            public float PendingLocalHitUntil = -999f;

            // Health before the last confirmed local hit, to seed the
            // native yellow slow trail when the nameplate was hidden
            // or had not even been instantiated yet.
            public float TrailBeforeShare;
            public bool TrailSeedPending;
            public float TrailSeedUntil;
        }

        // Creatures shown for a while because you hit or parried them.
        private sealed class RevealTracker
        {
            private readonly EnemyHudReworkPlugin _hud;
            private readonly Dictionary<Character, HealthSample> _samples = new Dictionary<Character, HealthSample>();
            // Hit and not yet confirmed by the creature's health.
            private readonly List<Character> _pendingHits = new List<Character>();
            private readonly List<Character> _over = new List<Character>();

            internal RevealTracker(EnemyHudReworkPlugin hud) { _hud = hud; }

            internal Dictionary<Character, HealthSample> Samples => _samples;

            // Forgets pending hits and damage reveals.
            internal void Forget()
            {
                _pendingHits.Clear();
                foreach (var entry in _samples)
                {
                    entry.Value.ShowUntil = 0f;
                    entry.Value.PendingLocalHitUntil = -999f;
                }
            }

            internal void Clear()
            {
                _samples.Clear();
                _pendingHits.Clear();
            }

            // Called on the ATTACKER's client before Valheim forwards
            // the hit to the target's network owner. This lets clients
            // confirm their own hits when the NPC health sync arrives.
            // Another player's damage never creates this pending marker.
            internal void NoteOutgoingHit(Character target, HitData hit)
            {
                if (_hud._showOnDamage == null || !_hud._showOnDamage.Value || !IsOrdinaryEnemy(target) || hit == null ||
                    !IsLocalPlayerHit(hit) ||
                    hit.GetTotalDamage() <= 0f)
                    return;

                float now = Time.unscaledTime;
                Prune(now);
                HealthSample sample;
                if (!_samples.TryGetValue(target, out sample))
                {
                    sample = new HealthSample();
                    _samples[target] = sample;
                }

                // Base the confirmation on health visible at the moment
                // our own hit is sent, not an unrelated earlier HP loss.
                sample.LastHp = Mathf.Max(0f, target.GetHealth());
                sample.PendingLocalHitUntil = now + 4f;
                if (!_pendingHits.Contains(target)) _pendingHits.Add(target);
            }

            // Only creatures you just hit are watched, and only until their
            // health shows the hit landed (or 4 seconds pass). Hits on
            // creatures your own game runs are confirmed on the spot instead
            // (RecordDamage). With nothing pending this does nothing.
            internal void Sample()
            {
                if (_pendingHits.Count == 0) return;
                float now = Time.unscaledTime;
                for (int i = _pendingHits.Count - 1; i >= 0; i--)
                {
                    Character c = _pendingHits[i];
                    HealthSample sample;
                    if (c == null || !IsOrdinaryEnemy(c) || !_samples.TryGetValue(c, out sample) ||
                        now > sample.PendingLocalHitUntil)
                    {
                        _pendingHits.RemoveAt(i);
                        continue;
                    }

                    // Only a confirmed HP decrease following our own
                    // outgoing attack qualifies.
                    float hp = Mathf.Max(0f, c.GetHealth());
                    if (hp > 0f && sample.LastHp - hp > .01f)
                    {
                        RememberTrailBeforeHit(sample, c, sample.LastHp, hp, now);
                        sample.PendingLocalHitUntil = -999f;
                        sample.ShowUntil = now + DamageShowSeconds;
                        sample.LastHp = hp;
                        _hud.NoteReveal(c);
                        _pendingHits.RemoveAt(i);
                    }
                }
            }

            // Drops creatures whose reveal is over, when a new one is added.
            private void Prune(float now)
            {
                if (_samples.Count == 0) return;
                _over.Clear();
                foreach (var entry in _samples)
                {
                    HealthSample v = entry.Value;
                    if (entry.Key == null ||
                        (now >= v.ShowUntil && now >= v.ParryUntil && now > v.PendingLocalHitUntil))
                        _over.Add(entry.Key);
                }
                foreach (Character c in _over) _samples.Remove(c);
            }

            // Shown for a while after you damage or parry it.
            internal bool ForceShow(Character c)
            {
                if (_hud._showOnDamage == null || !IsOrdinaryEnemy(c))
                    return false;
                HealthSample sample;
                if (!_samples.TryGetValue(c, out sample)) return false;
                float now = Time.unscaledTime;
                return _hud._showOnDamage.Value && (now < sample.ShowUntil || now < sample.ParryUntil);
            }

            // You parried this attacker: its bar shows like after a hit.
            internal void Parry(Character attacker)
            {
                if (_hud._showOnDamage == null || !_hud._showOnDamage.Value || !IsOrdinaryEnemy(attacker))
                    return;
                Prune(Time.unscaledTime);
                HealthSample sample;
                if (!_samples.TryGetValue(attacker, out sample))
                {
                    sample = new HealthSample();
                    sample.LastHp = attacker.GetHealth();
                    _samples[attacker] = sample;
                }
                _hud.RevealOnParry(attacker);
                sample.ParryUntil = Time.unscaledTime + DamageShowSeconds;
                _hud.NoteReveal(attacker);
            }

            // Real local damage, including the very first hit that
            // happens before the enemy ever had a HUD or sample.
            internal void Damaged(Character c, float previousHp, float currentHp)
            {
                if (!IsOrdinaryEnemy(c) || _hud._showOnDamage == null || !_hud._showOnDamage.Value || currentHp <= 0f ||
                    currentHp >= previousHp - .01f)
                    return;

                Prune(Time.unscaledTime);
                HealthSample sample;
                if (!_samples.TryGetValue(c, out sample))
                {
                    sample = new HealthSample();
                    _samples[c] = sample;
                }
                _pendingHits.Remove(c);
                RememberTrailBeforeHit(sample, c, previousHp, currentHp, Time.unscaledTime);
                sample.LastHp = Mathf.Max(0f, currentHp);
                sample.PendingLocalHitUntil = -999f;
                sample.ShowUntil = Time.unscaledTime + DamageShowSeconds;
                _hud.NoteReveal(c);
            }
        }
    }
}
