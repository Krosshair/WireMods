using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    // Just before a hit your parry would hold, the attacker's stagger bar
    // fills. Everything else shows nothing.
    //
    // Attack animations reach every player, and each clip marks the moment it
    // hits, so this works for any creature without a list of them.
    public sealed partial class EnemyHudReworkPlugin
    {
        // The game's own window: a block this young when the hit lands parries.
        private const float ParryWindow = 0.25f;

        private ConfigEntry<bool> _parryPrediction;

        // One nameplate's cue.
        private sealed class ParryCue
        {
            // What the running attack can be. Only the owner knows which weapon
            // it is, so elsewhere it can be any that plays this animation.
            public readonly List<ItemDrop.ItemData> Weapons = new List<ItemDrop.ItemData>();
            public readonly List<Attack> Attacks = new List<Attack>();
            public string Trigger;
            public Animator Animator;
            public bool Pending;   // an attack is on its way or running
            public bool Seen;      // its animation has started
            public bool Due;       // inside the parry window
            public bool Filled;    // due, and the parry would hold
            public float FlashUntil;
            public bool BarHeld;   // the cue is keeping a switched off bar up
            public Image Fill;
            public RectTransform FillBar;

            public bool Visible => Filled || Time.time < FlashUntil;
        }

        private static readonly int AttackTag = Animator.StringToHash("attack");
        private static readonly AccessTools.FieldRef<Humanoid, Inventory> CreatureInventory =
            AccessTools.FieldRefAccess<Humanoid, Inventory>("m_inventory");
        private static readonly System.Func<Humanoid, ItemDrop.ItemData> BlockerOf =
            AccessTools.MethodDelegate<System.Func<Humanoid, ItemDrop.ItemData>>(
                AccessTools.Method(typeof(Humanoid), "GetCurrentBlocker"));

        private readonly Dictionary<AnimationClip, AnimationEvent[]> _clipEvents =
            new Dictionary<AnimationClip, AnimationEvent[]>();
        private readonly List<AnimatorClipInfo> _clips = new List<AnimatorClipInfo>();
        private readonly List<ItemDrop.ItemData> _carried = new List<ItemDrop.ItemData>();
        private readonly HitData _parryHit = new HitData();

        private static bool ParryCueShowing(EnemyUiState state) { return state.Parry != null && state.Parry.Visible; }

        // A creature started an animation. Attacks are remembered, the rest ignored.
        private void OnCreatureAnimation(ZSyncAnimation zanim, string name)
        {
            if (!_parryPrediction.Value || _states.Count == 0) return;
            Humanoid h = zanim.GetComponent<Humanoid>();
            // Bosses and others that can't be staggered have no stagger bar.
            if (h == null || h.IsPlayer() || h.IsBoss() || h.m_staggerDamageFactor <= 0f) return;
            EnemyUiState state;
            Player me = Player.m_localPlayer;
            if (me == null || !_states.TryGetValue(h, out state) || !BaseAI.IsEnemy(me, h)) return;

            ParryCue cue = state.Parry ?? new ParryCue();
            if (!FindAttacks(h, name, cue)) return;
            state.Parry = cue;
            cue.Trigger = name;
            cue.Pending = true;
            cue.Seen = cue.Due = cue.Filled = false;
            if (cue.Animator == null) cue.Animator = StaggerClock.CharacterAnimator(h);
        }

        // Fills the cue with what plays this animation. False if nothing does,
        // and then the cue is left as it was.
        private bool FindAttacks(Humanoid h, string trigger, ParryCue cue)
        {
            _carried.Clear();
            ZNetView view = CharacterView(h);
            if (view != null && view.IsValid() && view.IsOwner())
            {
                ItemDrop.ItemData held = h.GetCurrentWeapon();
                if (held != null && PlaysAttack(held, trigger)) _carried.Add(held);
                Inventory inventory = CreatureInventory(h);
                if (_carried.Count == 0 && inventory != null) _carried.AddRange(inventory.GetAllItems());
            }
            if (_carried.Count == 0)
            {
                Carry(h.m_defaultItems);
                Carry(h.m_randomWeapon);
                if (h.m_randomSets != null)
                    foreach (var set in h.m_randomSets) Carry(set.m_items);
                if (h.m_randomItems != null)
                    foreach (var item in h.m_randomItems) Carry(item.m_prefab);
                if (h.m_unarmedWeapon != null) _carried.Add(h.m_unarmedWeapon.m_itemData);
            }

            bool found = false;
            foreach (ItemDrop.ItemData weapon in _carried)
            {
                if (weapon == null || weapon.m_shared == null) continue;
                Attack attack = Plays(weapon.m_shared.m_attack, trigger) ? weapon.m_shared.m_attack
                    : Plays(weapon.m_shared.m_secondaryAttack, trigger) ? weapon.m_shared.m_secondaryAttack
                    : null;
                if (attack == null) continue;
                if (!found)
                {
                    cue.Weapons.Clear();
                    cue.Attacks.Clear();
                    found = true;
                }
                cue.Weapons.Add(weapon);
                cue.Attacks.Add(attack);
            }
            return found;
        }

        private void Carry(GameObject[] prefabs)
        {
            if (prefabs == null) return;
            foreach (GameObject prefab in prefabs) Carry(prefab);
        }

        private void Carry(GameObject prefab)
        {
            ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            if (drop != null) _carried.Add(drop.m_itemData);
        }

        private static bool PlaysAttack(ItemDrop.ItemData weapon, string trigger)
        {
            return Plays(weapon.m_shared.m_attack, trigger) || Plays(weapon.m_shared.m_secondaryAttack, trigger);
        }

        // Chains and random variants add a number to the animation's name.
        private static bool Plays(Attack attack, string trigger)
        {
            string name = attack != null ? attack.m_attackAnimation : null;
            if (string.IsNullOrEmpty(name) || !trigger.StartsWith(name, System.StringComparison.Ordinal)) return false;
            for (int i = name.Length; i < trigger.Length; i++)
                if (!char.IsDigit(trigger[i])) return false;
            return true;
        }

        // Every frame, but only does something while an attack or its flash runs.
        private void UpdateParryCue(EnemyUiState state)
        {
            ParryCue cue = state.Parry;
            if (cue == null || (!cue.Pending && cue.Fill == null && !cue.BarHeld)) return;
            Character c = state.Character;

            if (cue.Pending)
            {
                if (!_parryPrediction.Value || c.IsStaggering() || cue.Animator == null)
                    EndAttack(cue);
                else
                {
                    float left;
                    bool running = TimeToHit(cue.Animator, out left);
                    if (running) cue.Seen = true;
                    else if (cue.Seen) EndAttack(cue);
                    bool due = running && left >= 0f && left <= ParryWindow;
                    // Worked out once, as the window opens.
                    if (due != cue.Due)
                    {
                        cue.Due = due;
                        cue.Filled = due && ParryHolds((Humanoid)c, cue);
                    }
                }
            }

            DrawParryCue(state, cue);
        }

        private static void EndAttack(ParryCue cue) { cue.Pending = cue.Seen = cue.Due = cue.Filled = false; }

        // You parried it: the fill goes, the bar flashes and shows what's real.
        private void ParryCueParried(Character attacker)
        {
            EnemyUiState state;
            if (attacker == null || !_states.TryGetValue(attacker, out state) || state.Parry == null || !state.Parry.Filled)
                return;
            state.Parry.Filled = false;
            state.Parry.FlashUntil = Time.time + GetPlayerStaggerFlashDuration();
            state.Stagger.StartFlash();
        }

        private void DrawParryCue(EnemyUiState state, ParryCue cue)
        {
            StaggerParts parts = state.Stagger;
            if (parts.StaggerRoot == null || parts.StaggerFast == null) return;

            if (cue.Filled)
            {
                HitPredictionUi.Place(ref cue.Fill, ref cue.FillBar, parts.StaggerFast.transform, 0f, 1f, true,
                    _predictionHighContrast.Value ? StaggerLoud : StaggerQuiet, null);
                Color color = cue.Fill.color;
                if (color.a != 1f) { color.a = 1f; cue.Fill.color = color; }
                if (!cue.Fill.gameObject.activeSelf) cue.Fill.gameObject.SetActive(true);
            }
            else if (cue.Fill != null)
            {
                UnityEngine.Object.Destroy(cue.Fill.gameObject);
                cue.Fill = null;
            }

            // With the stagger bar switched off, it's only up for the cue.
            if (_staggerBarEnabled.Value) return;
            bool visible = cue.Visible;
            if (!visible && !cue.BarHeld) return;
            if (visible && !cue.BarHeld) parts.StaggerFast.SetValue(0f);
            parts.UpdateFlash();
            parts.SetShown(visible);
            cue.BarHeld = visible;
        }

        // Whether the running attack animation was found, and the seconds to
        // its next hit (-1 when it has none left).
        private bool TimeToHit(Animator animator, out float left)
        {
            left = -1f;
            bool next = animator.IsInTransition(0) && animator.GetNextAnimatorStateInfo(0).tagHash == AttackTag;
            AnimatorStateInfo info = next ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
            if (info.tagHash != AttackTag) return false;
            if (next) animator.GetNextAnimatorClipInfo(0, _clips);
            else animator.GetCurrentAnimatorClipInfo(0, _clips);

            AnimationClip clip = null;
            AnimationEvent[] events = null;
            float weight = -1f;
            foreach (AnimatorClipInfo playing in _clips)
            {
                if (playing.clip == null || playing.weight <= weight) continue;
                AnimationEvent[] found;
                if (!_clipEvents.TryGetValue(playing.clip, out found))
                    _clipEvents[playing.clip] = found = playing.clip.events;
                foreach (AnimationEvent e in found)
                {
                    if (!IsHit(e)) continue;
                    clip = playing.clip;
                    events = found;
                    weight = playing.weight;
                    break;
                }
            }
            if (clip == null) return true;

            // Walked forward through the clip's own speed changes.
            float at = info.normalizedTime * clip.length;
            float speed = animator.speed, rate = info.speed * info.speedMultiplier, seconds = 0f;
            foreach (AnimationEvent e in events)
            {
                if (e.time <= at) continue;
                if (speed * rate <= 0f) return true;
                seconds += (e.time - at) / (speed * rate);
                at = e.time;
                if (e.functionName == "Speed") speed = e.floatParameter;
                else if (IsHit(e)) { left = seconds; return true; }
            }
            return true;
        }

        private static bool IsHit(AnimationEvent e)
        {
            return e.functionName == "Hit" || e.functionName == "OnAttackTrigger";
        }

        // Every attack it could be has to be one your parry holds.
        private bool ParryHolds(Humanoid attacker, ParryCue cue)
        {
            Player me = Player.m_localPlayer;
            if (me == null || me.IsDead() || Game.instance == null) return false;
            ItemDrop.ItemData blocker = BlockerOf(me);
            if (blocker == null || blocker.m_shared.m_timedBlockBonus <= 1f) return false;

            bool any = false;
            for (int i = 0; i < cue.Weapons.Count; i++)
            {
                ItemDrop.ItemData weapon = cue.Weapons[i];
                HitData hit = _parryHit;
                hit.m_damage = weapon.GetDamage(weapon.m_quality, Game.m_worldLevel);
                // Taunts, calls and the like deal nothing.
                if (hit.m_damage.GetTotalDamage() <= 0f) continue;
                if (!weapon.m_shared.m_blockable) return false;
                any = true;
                if (!Holds(attacker, me, blocker, weapon, cue.Attacks[i], cue.Trigger, hit)) return false;
            }
            return any;
        }

        // The game's block, run on the attack's hardest roll without
        // changing anything.
        private static bool Holds(Humanoid attacker, Player me, ItemDrop.ItemData blocker,
            ItemDrop.ItemData weapon, Attack attack, string trigger, HitData hit)
        {
            ZNetView view = CharacterView(attacker);
            float roll = view != null && view.IsValid() ? view.GetZDO().GetFloat(ZDOVars.s_randomSkillFactor, 1f) : 1f;
            hit.m_damage.Modify(attack.m_damageMultiplier);
            hit.m_damage.Modify(roll);
            hit.m_damage.Modify(1f + Mathf.Max(0, attacker.GetLevel() - 1) * 0.5f);
            if (attack.m_damageMultiplierPerMissingHP > 0f)
                hit.m_damage.Modify(1f + (attacker.GetMaxHealth() - attacker.GetHealth()) * attack.m_damageMultiplierPerMissingHP);
            if (attack.m_damageMultiplierByTotalHealthMissing > 0f)
                hit.m_damage.Modify(1f + (1f - attacker.GetHealthPercentage()) * attack.m_damageMultiplierByTotalHealthMissing);
            // The last hit of a chain deals double.
            if (attack.m_attackChainLevels > 1 && trigger == attack.m_attackAnimation + (attack.m_attackChainLevels - 1))
                hit.m_damage.Modify(2f);
            attacker.GetSEMan().ModifyAttack(weapon.m_shared.m_skillType, ref hit);
            hit.ApplyModifier(Game.instance.GetDifficultyDamageScalePlayer(me.transform.position));
            hit.ApplyModifier(Game.m_enemyDamageRate);

            float power = blocker.GetBlockPower(me.GetSkillFactor(Skills.SkillType.Blocking)) * blocker.m_shared.m_timedBlockBonus;
            me.GetSEMan().ModifyTimedBlockBonus(ref power);
            if (blocker.m_shared.m_damageModifiers.Count > 0)
            {
                HitData.DamageModifiers modifiers = default(HitData.DamageModifiers);
                modifiers.Apply(blocker.m_shared.m_damageModifiers);
                hit.ApplyResistance(modifiers, out _);
            }
            HitData.DamageTypes through = hit.m_damage.Clone();
            through.ApplyArmor(power);
            float stagger = through.GetTotalStaggerDamage();
            me.GetSEMan().ModifyStagger(stagger, ref stagger);

            float threshold = me.GetMaxHealth() * me.m_staggerDamageFactor;
            bool staggered = me.m_staggerDamageFactor > 0f &&
                me.GetStaggerPercentage() * threshold + stagger >= threshold;
            return !staggered && me.GetStamina() > me.m_perfectBlockStaminaDrain;
        }

        [HarmonyPatch(typeof(ZSyncAnimation), "RPC_SetTrigger")]
        private static class CreatureAnimation
        {
            private static void Postfix(ZSyncAnimation __instance, string name)
            {
                Instance?.OnCreatureAnimation(__instance, name);
            }
        }
    }
}
