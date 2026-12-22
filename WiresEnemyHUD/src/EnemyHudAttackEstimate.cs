using UnityEngine;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        // Your side of a hit, kept until something of yours changes, and what
        // it would do to a target.
        private sealed class AttackEstimate
        {
            // 0 not attacking, 1 primary, 2 secondary.
            private int _attackKind;
            private bool _baseValid;
            private HitData.DamageTypes _baseDamage;
            private float _baseStaggerMultiplier = 1f;
            private float _baseBackstab = 1f;
            private readonly HitData _scratchHit = new HitData();

            // The last hit of a combo deals the attack's chain bonus (usually
            // double). Known when the attack starts, from the attack itself.
            private float _chainBonus = 1f;
            private static readonly HarmonyLib.AccessTools.FieldRef<Humanoid, Attack> CurrentAttack =
                HarmonyLib.AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
            private static readonly HarmonyLib.AccessTools.FieldRef<Attack, int> ChainLevel =
                HarmonyLib.AccessTools.FieldRefAccess<Attack, int>("m_currentAttackCainLevel");

            internal float Damage => _baseDamage.GetTotalDamage();

            internal void Forget() { _baseValid = false; }

            internal void AttackStarted(Humanoid who, bool secondary)
            {
                _attackKind = secondary ? 2 : 1;
                _chainBonus = 1f;
                Attack a = who != null ? CurrentAttack(who) : null;
                if (a != null && a.m_attackChainLevels > 1 && ChainLevel(a) == a.m_attackChainLevels - 1 && a.m_lastChainDamageMultiplier > 1f)
                    _chainBonus = a.m_lastChainDamageMultiplier;
            }

            // False when no attack was running.
            internal bool AttackStopped()
            {
                if (_attackKind == 0) return false;
                _attackKind = 0;
                _chainBonus = 1f;
                return true;
            }

            // Your side of the hit, recomputed only after an event.
            internal bool Ensure(Player local, bool defaultSecondary, bool weakestRoll)
            {
                if (_baseValid) return _baseDamage.GetTotalDamage() > 0f;
                _baseValid = true;
                _baseDamage = new HitData.DamageTypes();
                _baseStaggerMultiplier = 1f;
                _baseBackstab = 1f;
                if (local == null || local.IsDead()) return false;

                ItemDrop.ItemData weapon = local.GetCurrentWeapon();
                if (weapon == null || weapon.m_shared == null) return false;
                // Bare hands: no prediction.
                if (BareHands(local, weapon)) return false;
                // The attack you are doing right now, otherwise the default one.
                bool secondary = _attackKind != 0
                    ? _attackKind == 2
                    : defaultSecondary;
                Attack attack = secondary && weapon.HaveSecondaryAttack()
                    ? weapon.m_shared.m_secondaryAttack
                    : weapon.m_shared.m_attack;
                if (attack == null) return false;

                HitData hit = _scratchHit;
                hit.m_damage = weapon.GetDamage();
                if (!string.IsNullOrEmpty(weapon.m_shared.m_ammoType))
                {
                    ItemDrop.ItemData ammo = local.GetAmmoItem();
                    Inventory inv = local.GetInventory();
                    if (ammo == null || inv == null || !inv.ContainsItem(ammo) || ammo.m_shared.m_ammoType != weapon.m_shared.m_ammoType)
                        ammo = inv != null ? inv.GetAmmoItem(weapon.m_shared.m_ammoType) : null;
                    // Needs ammo and has none: it can't attack at all.
                    if (ammo == null) return false;
                    hit.m_damage.Add(ammo.GetDamage());
                }

                // The skill roll: the game picks a factor evenly anywhere between
                // two bounds, so every value is equally likely and the middle is
                // the typical hit. Optionally the lowest, which never promises
                // more than the hit can deliver.
                float skill = local.GetSkillFactor(weapon.m_shared.m_skillType);
                float center = Mathf.Lerp(0.4f, 1f, skill);
                float low = Mathf.Clamp01(center - 0.15f), high = Mathf.Clamp01(center + 0.15f);
                float roll = weakestRoll ? low : (low + high) * 0.5f;
                // Bows: a full draw.
                hit.m_damage.Modify(attack.m_damageMultiplier);
                hit.m_damage.Modify(roll);
                hit.m_damage.Modify(1f + Mathf.Max(0, local.GetLevel() - 1) * 0.5f);
                if (attack.m_damageMultiplierPerMissingHP > 0f)
                    hit.m_damage.Modify(1f + (local.GetMaxHealth() - local.GetHealth()) * attack.m_damageMultiplierPerMissingHP);
                if (attack.m_damageMultiplierByTotalHealthMissing > 0f)
                    hit.m_damage.Modify(1f + (1f - local.GetHealthPercentage()) * attack.m_damageMultiplierByTotalHealthMissing);
                if (_attackKind != 0 && _chainBonus > 1f) hit.m_damage.Modify(_chainBonus);
                hit.m_staggerMultiplier = attack.m_staggerMultiplier;
                hit.m_skill = weapon.m_shared.m_skillType;
                HitData h = hit;
                local.GetSEMan().ModifyAttack(weapon.m_shared.m_skillType, ref h);
                _baseDamage = h.m_damage;
                _baseStaggerMultiplier = h.m_staggerMultiplier;
                _baseBackstab = weapon.m_shared.m_backstabBonus;
                return _baseDamage.GetTotalDamage() > 0f;
            }

            // Sneak attack: an unalerted creature takes the weapon's backstab bonus.
            private bool WouldBackstab(Character target)
            {
                if (_baseBackstab <= 1f) return false;
                BaseAI ai = target.GetBaseAI();
                return ai != null && !ai.IsAlerted();
            }

            // The target's side, for one creature, in the game's order: sneak
            // attack bonus, double damage while staggered (the game's critical
            // hit), then resistances and weaknesses, armor and difficulty.
            internal bool Predict(Character target, bool staggering, out float damage, out float stagger)
            {
                damage = 0f; stagger = 0f;
                HitData hit = _scratchHit;
                hit.m_damage = _baseDamage;
                hit.m_staggerMultiplier = _baseStaggerMultiplier;
                if (WouldBackstab(target)) hit.ApplyModifier(_baseBackstab);
                if (staggering && !target.IsPlayer()) hit.ApplyModifier(2f);
                hit.ApplyResistance(target.GetDamageModifiers(), out _);
                if (Game.m_worldLevel > 0 && Game.instance != null)
                    hit.ApplyArmor(Game.m_worldLevel * Game.instance.m_worldLevelEnemyBaseAC);
                if (Game.instance != null)
                    hit.ApplyModifier(Game.instance.GetDifficultyDamageScaleEnemy(target.transform.position));
                hit.ApplyModifier(Game.m_playerDamageRate);
                damage = hit.m_damage.GetTotalDamage();
                float threshold = target.GetMaxHealth() * target.m_staggerDamageFactor;
                if (target.m_staggerDamageFactor > 0f && threshold > 0f)
                    stagger = hit.m_damage.GetTotalStaggerDamage() * hit.m_staggerMultiplier / threshold;
                return damage > 0f;
            }
        }
    }
}
