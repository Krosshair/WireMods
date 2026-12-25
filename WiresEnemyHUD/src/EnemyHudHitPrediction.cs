using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    // Hit predictions: what one hit with the weapon in hand would at least do,
    // worked out with the game's own damage steps (weapon and ammo damage,
    // the attack's multiplier, the lowest skill roll, your status
    // effects, then the target's resistances, world level armor, double
    // damage while staggered and the difficulty scale).
    //  Health bar: the part one hit would take off is drawn over the fill.
    //  Stagger bar: a bar shows where one hit would bring it; the stagger
    //  bar shows while there is a prediction. Only on the creature you
    //  are looking at, popping in and out. Off by default.
    //  Bare hands make no prediction.
    // Your side is recomputed on events (equipment, status effects, skill
    // gains, starting and ending attacks); each bar only when its creature's
    // health or stagger actually changes.
    public sealed partial class EnemyHudReworkPlugin
    {
        private const string PredictPrimary = "Primary, secondary while using it";
        private const string PredictSecondary = "Secondary, primary while using it";

        private ConfigEntry<bool> _hitPredictions;
        private ConfigEntry<string> _predictionAttack;

        // All colors come from the game's own HUD:
        //  health, default: the health bar's own fill at half brightness;
        //  stagger, default: the gray trail of your own stamina bar;
        //  high contrast: the health bar's damage trail (read from the bar
        //  itself, sprite included) and the blue of the game's selection
        //  highlight.
        private static readonly Color StaggerQuiet = new Color(0.5f, 0.5f, 0.5f, 1f);
        private static readonly Color StaggerLoud = new Color(0.3759732f, 0.659875f, 0.8970588f, 1f);

        private int _predictionVersion = 1;
        private ConfigEntry<bool> _predictionHighContrast;
        private ConfigEntry<string> _predictionRoll;
        private const string RollTypical = "Typical hit";
        private const string RollMinimum = "Weakest possible hit";

        private void BindHitPredictionConfig(string section)
        {
            _order = 1000;
            _hitPredictions = Bind(section, "Hit predictions", false,
                "On the enemy you are looking at, show the part of its health bar that one hit with your weapon would take off, and how far it would push its stagger bar. Uses the typical hit by default (see Damage roll). Bare hands show nothing.",
                null, null, O2, "Hit predictions");
            _parryPrediction = Bind(section, "Parry prediction", false,
                "Just before a hit your parry would hold, fill the attacker's stagger bar in the color of the stagger prediction, wherever you are looking. Takes your shield or weapon, blocking skill, stagger and stamina into account. Other hits show nothing.",
                null, null);
            _predictionHighContrast = Bind(section, "High contrast", false,
                "Show the health prediction in the yellow of the bar's damage trail and the stagger and parry predictions in the game's UI blue, instead of the quieter defaults (the health bar's own red at half brightness, and the gray trail of your own stamina bar).",
                null, null);
            _predictionAttack = Bind(section, "Attack", PredictPrimary,
                "Which attack the predictions show when you are not attacking. While you do an attack, it always shows that one.",
                new AcceptableValueList<string>(PredictPrimary, PredictSecondary), null, O2, "Hit prediction attack");
            _predictionRoll = Bind(section, "Damage roll", RollTypical,
                "Every hit rolls its damage between a low and a high value, all equally likely. Typical hit shows the middle of that range; Weakest possible hit shows the bottom, so it never promises more than you deal.",
                new AcceptableValueList<string>(RollTypical, RollMinimum), null);
            _predictionRoll.SettingChanged += (s, e) => InvalidatePredictions();
            _hitPredictions.SettingChanged += (s, e) => InvalidatePredictions();
            _predictionAttack.SettingChanged += (s, e) => InvalidatePredictions();
            _predictionHighContrast.SettingChanged += (s, e) => InvalidatePredictions();
        }

        private readonly AttackEstimate _estimate = new AttackEstimate();

        internal void InvalidatePredictions()
        {
            _estimate.Forget();
            _predictionVersion++;
        }

        internal void OnLocalAttackStarted(Humanoid who, bool secondary)
        {
            _estimate.AttackStarted(who, secondary);
            InvalidatePredictions();
        }

        internal void OnLocalAttackStopped()
        {
            if (_estimate.AttackStopped()) InvalidatePredictions();
        }

        private bool EnsureBaseHit(Player local)
        {
            return _estimate.Ensure(local, _predictionAttack.Value == PredictSecondary,
                _predictionRoll.Value == RollMinimum);
        }

        // The stagger bar shows while its prediction is visible.
        private static void ApplyPredictionFade(EnemyUiState state, HitPredictionUi ui)
        {
            state.PredictShowStagger = ui.ApplyFade();
        }

        // Called from the per-frame HUD update, but it only compares a few
        // numbers unless something changed.
        // Predictions only show on the creature you are looking at, popping
        // in and out.

        private void UpdateHitPrediction(EnemyUiState state, bool isEnemy, Player local, Character looked)
        {
            if (state.Character == null || state.Kind == HudKind.Player || state.Bar.HealthRect == null) return;
            HitPredictionUi ui = state.Prediction;
            Character c = state.Character;
            // Only hostile creatures: friendly and tamed ones (green bar) and
            // players never get a prediction, nor any work for it. Bosses
            // always do while their bar shows: it sits at the top of the
            // screen, and a boss's hitboxes don't always count as looking
            // at it.
            bool focused = _hitPredictions.Value && isEnemy && !c.IsPlayer() && !c.IsTamed() &&
                (state.Kind == HudKind.Boss || ReferenceEquals(c, looked));
            if (ui == null)
            {
                if (!focused) return;
                ui = state.Prediction = new HitPredictionUi();
            }

            // Starting to look at it: work it out fresh (catches anything that
            // changed while it was not shown, like how many players are near).
            if (focused && ui.Fade <= 0f) ui.Version = -1;
            float target = focused ? 1f : 0f;
            bool fadeChanged = ui.Fade != target;
            if (fadeChanged) ui.Fade = target; // pops in and out, no fade
            if (ui.Fade <= 0f && !fadeChanged && !focused) return; // fully faded out: nothing to do

            // Nothing new is asked of the game here. The stagger values are
            // the ones the stagger bar already read this frame. Health, alert
            // state and bubble live in the creature's network data, whose
            // change counter is a single number: only when it moved are they
            // read again, and only when one of them really changed is the
            // hit worked out again.
            bool barRan = state.Stagger.StaggerRoot != null && _staggerBarEnabled.Value;
            float stagger = barRan ? state.Stagger.LastStaggerPercentage : -1f;
            bool staggering = barRan && state.Stagger.WasStaggering;
            if (ui.View == null) ui.View = c.GetComponent<ZNetView>();
            ZDO pzdo = ui.View != null && ui.View.IsValid() ? ui.View.GetZDO() : null;
            uint revision = pzdo != null ? SharedRevision(pzdo) : 0u;
            if (ui.Version == _predictionVersion && pzdo != null && revision == ui.Revision &&
                ui.Stagger == stagger && ui.Staggering == staggering && ui.Enemy == isEnemy)
            {
                if (fadeChanged) ApplyPredictionFade(state, ui);
                return;
            }
            ui.Revision = revision;
            float health = c.GetHealth(), max = c.GetMaxHealth();
            BaseAI ai = c.GetBaseAI();
            bool alerted = ai != null && ai.IsAlerted();
            bool bubbled = HasBubble(pzdo);
            float bubbleMax = bubbled ? GetShared(pzdo, BubbleMaxKey) : 0f;
            float bubbleTaken = bubbled ? GetShared(pzdo, BubbleDamageKey) : 0f;
            bool same = ui.Version == _predictionVersion && ui.Health == health && ui.MaxHealth == max &&
                ui.Alerted == alerted && ui.Stagger == stagger && ui.Staggering == staggering && ui.Enemy == isEnemy &&
                ui.Bubbled == bubbled && ui.BubbleMax == bubbleMax && ui.BubbleTaken == bubbleTaken;
            if (same)
            {
                if (fadeChanged) ApplyPredictionFade(state, ui);
                return;
            }
            ui.Version = _predictionVersion; ui.Health = health; ui.MaxHealth = max; ui.Alerted = alerted;
            ui.Stagger = stagger; ui.Staggering = staggering; ui.Enemy = isEnemy; ui.Bubbled = bubbled;
            ui.BubbleMax = bubbleMax; ui.BubbleTaken = bubbleTaken;

            float damage = 0f, staggerAdd = 0f;
            bool have = _hitPredictions.Value && isEnemy && !bubbled && max > 0f && health > 0f &&
                EnsureBaseHit(local) && _estimate.Predict(c, staggering, out damage, out staggerAdd);

            // Health: from where it would end up to where it is now.
            float now = Mathf.Clamp01(health / Mathf.Max(0.0001f, max));
            float after = Mathf.Clamp01((health - damage) / Mathf.Max(0.0001f, max));
            Transform fast = state.Bar.HealthRect.Find("health_fast");
            ui.HealthShown = have && fast != null && now > after;
            if (ui.HealthShown)
            {
                Color color = HitPredictionUi.ColorFor(state.Bar.HealthRect, fast.GetComponent<GuiBar>(), new Color(1f, 0.333f, 0.333f, 1f),
                    _predictionHighContrast.Value, out Image look);
                HitPredictionUi.Place(ref ui.HealthOverlay, ref ui.HealthBar, fast, after, now, true, color, look);
            }

            // Stagger: from the current fill to where it would go.
            ui.StaggerShown = have && stagger >= 0f && !staggering && staggerAdd > 0f && state.Stagger.StaggerFast != null;
            if (ui.StaggerShown)
                HitPredictionUi.Place(ref ui.StaggerGhost, ref ui.StaggerBar, state.Stagger.StaggerFast.transform,
                    stagger, Mathf.Clamp01(stagger + staggerAdd), false,
                    _predictionHighContrast.Value ? StaggerLoud : StaggerQuiet, null);
            // Bubble: the game lets a bubble take the whole hit as it comes,
            // before the creature's own resistances, armor or bonuses.
            ui.BubbleShown = false;
            BubbleUi bub = state.Shield.Bubble;
            if (_hitPredictions.Value && isEnemy && bubbled && bubbleMax > 0f && bub != null && bub.Root.activeSelf &&
                bub.Fast != null && EnsureBaseHit(local))
            {
                float hit = _estimate.Damage;
                float bNow = Mathf.Clamp01((bubbleMax - bubbleTaken) / bubbleMax);
                float bAfter = Mathf.Clamp01(bNow - hit / bubbleMax);
                if (bNow > bAfter)
                {
                    Color color = HitPredictionUi.ColorFor(state.Bar.HealthRect, bub.Fast, BubbleColorFoe,
                        _predictionHighContrast.Value, out Image look);
                    HitPredictionUi.Place(ref ui.BubbleOverlay, ref ui.BubbleBar, bub.Fast.transform, bAfter, bNow, true, color, look);
                    ui.BubbleShown = true;
                }
            }
            ApplyPredictionFade(state, ui);
        }

    }

    // Events of the local player that change what one hit would do.
    internal static class HitPredictionPatches
    {
        private static EnemyHudReworkPlugin P => EnemyHudReworkPlugin.Instance;

        [HarmonyLib.HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
        private static class StartAttack
        {
            private static void Postfix(Humanoid __instance, bool secondaryAttack, bool __result)
            {
                if (__result && P != null && ReferenceEquals(__instance, Player.m_localPlayer))
                    P.OnLocalAttackStarted(__instance, secondaryAttack);
            }
        }

        private static readonly HarmonyLib.AccessTools.FieldRef<Attack, Humanoid> AttackCharacter =
            HarmonyLib.AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");

        [HarmonyLib.HarmonyPatch(typeof(Attack), nameof(Attack.Stop))]
        private static class StopAttack
        {
            private static void Postfix(Attack __instance)
            {
                if (P != null && ReferenceEquals(AttackCharacter(__instance), Player.m_localPlayer))
                    P.OnLocalAttackStopped();
            }
        }

        private static readonly HarmonyLib.AccessTools.FieldRef<SEMan, Character> SeCharacter =
            HarmonyLib.AccessTools.FieldRefAccess<SEMan, Character>("m_character");

        private static void Se(SEMan se)
        {
            if (P != null && se != null && ReferenceEquals(SeCharacter(se), Player.m_localPlayer))
                P.InvalidatePredictions();
        }

        [HarmonyLib.HarmonyPatch(typeof(SEMan), nameof(SEMan.AddStatusEffect), new[] { typeof(int), typeof(bool), typeof(int), typeof(float), typeof(short) })]
        private static class AddSeHash { private static void Postfix(SEMan __instance) { Se(__instance); } }

        [HarmonyLib.HarmonyPatch(typeof(SEMan), nameof(SEMan.AddStatusEffect), new[] { typeof(StatusEffect), typeof(bool), typeof(int), typeof(float), typeof(short) })]
        private static class AddSe { private static void Postfix(SEMan __instance) { Se(__instance); } }

        [HarmonyLib.HarmonyPatch(typeof(SEMan), nameof(SEMan.RemoveStatusEffect), new[] { typeof(int), typeof(bool) })]
        private static class RemoveSeHash { private static void Postfix(SEMan __instance) { Se(__instance); } }

        [HarmonyLib.HarmonyPatch(typeof(SEMan), nameof(SEMan.RemoveStatusEffect), new[] { typeof(StatusEffect), typeof(bool) })]
        private static class RemoveSe { private static void Postfix(SEMan __instance) { Se(__instance); } }

        [HarmonyLib.HarmonyPatch(typeof(SEMan), nameof(SEMan.RemoveAllStatusEffects))]
        private static class RemoveAllSe { private static void Postfix(SEMan __instance) { Se(__instance); } }

        // Players coming into or leaving the area change the game's
        // difficulty damage scale.
        [HarmonyLib.HarmonyPatch(typeof(Player), "Start")]
        private static class PlayerStart { private static void Postfix() { if (P != null) P.InvalidatePredictions(); } }

        [HarmonyLib.HarmonyPatch(typeof(Player), "OnDestroy")]
        private static class PlayerGone { private static void Postfix(Player __instance) { if (P != null) { P.InvalidatePredictions(); P.ForgetPlayerEffectOwner(__instance); } } }

        [HarmonyLib.HarmonyPatch(typeof(Skills), nameof(Skills.RaiseSkill))]
        private static class Raise { private static void Postfix() { if (P != null) P.InvalidatePredictions(); } }
    }
}
