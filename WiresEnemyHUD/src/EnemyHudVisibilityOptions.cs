using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace EnemyHudRework
{
    // When nameplates show: after a hit or parry, kept on the screen, far
    // creatures you look at.
    public sealed partial class EnemyHudReworkPlugin
    {
        private const float DamageShowSeconds = 3f;
        // 0.8.0 kept a crit counter in each creature's saved data; it is
        // now a one-off message instead, and old counters are removed.
        private static readonly int OldCriticalCounterKey = "wire.enemyhud.critical_id".GetStableHashCode();
        private const string CriticalRpc = "WireEnemyHUD_Crit";

        private ConfigEntry<bool> _showOnDamage;
        private ConfigEntry<bool> _keepNameplatesOnScreen;
        private ConfigEntry<bool> _farHover;
        private ConfigEntry<bool> _criticalHitFlash;
        private ConfigEntry<float> _hpFontScale;

        private static readonly AccessTools.FieldRef<Character, float> BackstabTime =
            AccessTools.FieldRefAccess<Character, float>("m_backstabTime");

        private RevealTracker _reveals;
        private RevealTracker Reveals => _reveals ?? (_reveals = new RevealTracker(this));

        private void ApplyVisibilityPreset(bool enabled)
        {
            _keepNameplatesOnScreen.Value = enabled;
            _showOnDamage.Value = enabled;
            _criticalHitFlash.Value = enabled;
            _enemyIconShow.Value = enabled ? IconShow.Both : IconShow.Off;
            _bossIconShow.Value = enabled ? IconShow.Both : IconShow.Off;
            _hpFontScale.Value = 1f;
        }

        private static bool IsOrdinaryEnemy(Character c)
        {
            return c != null && !c.IsDead() && !c.IsPlayer() && !c.IsBoss() && !c.m_hideHud;
        }

        // Compare network identity directly. GetAttacker() can fail
        // to resolve a valid network ID during a short client interval.
        private static bool IsLocalPlayerHit(HitData hit)
        {
            Player local = Player.m_localPlayer;
            return hit != null && local != null &&
                (hit.m_attacker.Equals(local.GetZDOID()) || hit.GetAttacker() == local);
        }

        private void OnShowOnDamageChanged()
        {
            // Turning it off forgets pending hits and damage reveals, so
            // turning it on later can't reveal an old hit.
            if (!_showOnDamage.Value) Reveals.Forget();
        }

        internal void OnLocalParry(Character attacker)
        {
            Reveals.Parry(attacker);
            ParryCueParried(attacker);
        }

        private static bool HasNativeHoverVisibility(EnemyUiState state)
        {
            EnemyHud hud = EnemyHud.instance;
            return HoverTimer.Read != null && hud != null && state.HudRecord != null &&
                HoverTimer.Read(state.HudRecord) < hud.m_hoverShowDuration;
        }

        // Runs where the hit is decided (the creature's owner), which tells
        // everyone, itself included, with one small message. Players
        // without the mod ignore it. Nothing is stored.
        private void MarkCriticalHit(Character c)
        {
            if (!IsOrdinaryEnemy(c)) return; // sent even with your flash off: others may use it
            ZNetView view = CharacterView(c);
            if (SyncOn && ZRoutedRpc.instance != null && view != null && view.IsValid())
                ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, CriticalRpc, view.GetZDO().m_uid);
            else
                ShowCriticalHit(c); // Sync info off: only here
        }

        internal static void RegisterCriticalRpc(ZRoutedRpc rpc)
        {
            try { rpc.Register<ZDOID>(CriticalRpc, (sender, id) => Instance?.OnCriticalRpc(id)); }
            catch (ArgumentException) { } // already registered
            try { rpc.Register<ZDOID, int>(TypeHitRpc, (sender, id, mask) => Instance?.OnTypeHitRpc(id, mask)); }
            catch (ArgumentException) { }
        }

        private void OnCriticalRpc(ZDOID id)
        {
            GameObject go = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(id) : null;
            Character c = go != null ? go.GetComponent<Character>() : null;
            if (c != null) ShowCriticalHit(c);
        }

        // Old 0.8.0 counters, removed from the creature's saved data by the
        // machine that owns it.
        internal static void DropOldCriticalCounter(ZDO zdo)
        {
            if (zdo != null && zdo.GetInt(OldCriticalCounterKey) != 0) zdo.RemoveInt(OldCriticalCounterKey);
        }

        private void UpdateViewportVisibility(EnemyUiState state)
        {
            if (state.Gui == null || state.Kind != HudKind.Enemy || state.Character == null)
                return;

            // A hit, a parry, or a cue you should see wherever you look.
            bool damageReveal = Reveals.ForceShow(state.Character) || ParryCueShowing(state);
            // Nothing to do unless a reveal is on or bars are kept on screen.
            if (!damageReveal && !_keepNameplatesOnScreen.Value)
                return;
            bool ordinaryHover = HasNativeHoverVisibility(state);
            bool vanillaVisible = state.Gui.activeSelf;

            // Do not invent nameplates for enemies which would
            // not normally be shown. In particular: no always-on
            // distant troll marker or new boss HUD.
            if (!damageReveal && !ordinaryHover && !vanillaVisible)
                return;

            Camera camera = Utils.GetMainCamera();
            if (camera == null)
                return;

            Vector3 projected = camera.WorldToScreenPointScaled(state.Character.GetTopPoint());
            if (projected.z <= 0f)
            {
                // On very tall creatures the head can cross
                // *behind* the camera's near plane while the
                // actual body is still visibly in front.
                // Pin that nameplate to the top using the body's
                // screen X. Never project a creature which is
                // entirely behind us or off-screen.
                Vector3 body = camera.WorldToScreenPointScaled(state.Character.GetCenterPoint());
                bool visibleBody =
                    _keepNameplatesOnScreen.Value && body.z > 0f && body.x >= 0f && body.x <= Screen.width &&
                    body.y >= 0f &&
                    body.y <= Screen.height;
                if (!visibleBody)
                {
                    if (damageReveal)
                        state.Gui.SetActive(false);
                    return;
                }
                projected = new Vector3(body.x, Screen.height + 32f, body.z);
            }

            bool outside =
                projected.x < 0f || projected.x > Screen.width || projected.y < 0f ||
                projected.y > Screen.height;

            // Vanilla may hide a nameplate because its *head*
            // went outside the viewport even though the creature
            // is in front of us. The original hover timer is
            // better evidence than activeSelf in that case.
            if (damageReveal || (_keepNameplatesOnScreen.Value && outside && ordinaryHover))
            {
                if (!state.Gui.activeSelf) ApplyLevelStars(state, state.Character);
                state.Gui.SetActive(true);
            }

            if (!state.Gui.activeSelf)
                return;

            if (!_keepNameplatesOnScreen.Value)
            {
                if (damageReveal)
                    state.Gui.transform.position = projected;
                return;
            }

            state.Clamp.Place(state.Gui.transform, projected);
        }

        // Final visibility pass after Valheim completes its native HUD.
        // Uses only confirmed local damage, not arbitrary HP loss.
        private void ApplyDamageRevealAfterHudUpdate(EnemyHud hud)
        {
            if (hud == null || Reveals.Samples.Count == 0 || Hud.IsUserHidden() ||
                _showOnDamage == null || !_showOnDamage.Value)
                return;

            Camera camera = Utils.GetMainCamera();
            if (camera == null)
                return;

            foreach (var pair in Reveals.Samples)
            {
                Character enemy = pair.Key;
                if (enemy == null || !Reveals.ForceShow(enemy) || enemy.GetHealth() <= 0f)
                    continue;

                // Nameplates that already exist were placed in this frame's
                // update, and the game's hover timer keeps them shown: only
                // a hit that came before the nameplate existed needs one made.
                EnemyUiState state;
                if (_states.TryGetValue(enemy, out state) && state.Gui != null)
                    continue;

                Vector3 projected = camera.WorldToScreenPointScaled(enemy.GetTopPoint());
                if (projected.z <= 0f)
                {
                    Vector3 body = camera.WorldToScreenPointScaled(enemy.GetCenterPoint());
                    if (body.z <= 0f || body.x < 0f || body.x > Screen.width ||
                        body.y < 0f || body.y > Screen.height)
                        continue;
                }

                if (EnemyHudShowHudMethod == null)
                    continue;
                ShowHudArgs[0] = enemy;
                EnemyHudShowHudMethod.Invoke(hud, ShowHudArgs);
                ShowHudArgs[0] = null;
                SetupHud(hud, enemy, false);
                if (!_states.TryGetValue(enemy, out state) || state.Gui == null)
                    continue;
                // Created by the hit: keep it shown and give it the
                // yellow trail from before the hit, once.
                RevealOnHit(enemy, pair.Value);

                if (state.Kind != HudKind.Enemy)
                    continue;

                if (!state.Gui.activeSelf) ApplyLevelStars(state, state.Character);
                state.Gui.SetActive(true);
                UpdateViewportVisibility(state);
            }
        }

        // Reused arguments for the game's ShowHud(character, isMount).
        private static readonly object[] ShowHudArgs = { null, false };

        private void DestroyVisibilityOptions()
        {
            Reveals.Clear();
            _lastCriticalHits.Clear();
        }

        [HarmonyPatch(typeof(EnemyHud), "LateUpdate")]
        private static class WatchHealthBeforeHudCreation
        {
            private static void Prefix()
            {
                Instance?.Reveals.Sample();
            }
        }

        // A parry is decided on your own machine, in your block: the timed
        // block window is read before the block runs, the same check the
        // game makes.
        [HarmonyPatch(typeof(Humanoid), "BlockAttack")]
        private static class ParryVisibility
        {
            private static readonly AccessTools.FieldRef<Humanoid, float> BlockTimer =
                AccessTools.FieldRefAccess<Humanoid, float>("m_blockTimer");
            private static readonly Func<Humanoid, ItemDrop.ItemData> CurrentBlocker =
                AccessTools.MethodDelegate<Func<Humanoid, ItemDrop.ItemData>>(
                    AccessTools.Method(typeof(Humanoid), "GetCurrentBlocker"));

            private static void Prefix(Humanoid __instance, out bool __state)
            {
                __state = false;
                if (Instance == null || (!Instance._showOnDamage.Value && !Instance._parryPrediction.Value) ||
                    !ReferenceEquals(__instance, Player.m_localPlayer)) return;
                ItemDrop.ItemData blocker = CurrentBlocker(__instance);
                float timer = BlockTimer(__instance);
                __state = blocker != null && blocker.m_shared.m_timedBlockBonus > 1f &&
                    timer != -1f && timer < 0.25f;
            }

            private static void Postfix(Character attacker, bool __result, bool __state)
            {
                if (__state && __result && attacker != null) Instance?.OnLocalParry(attacker);
            }
        }

        [HarmonyPatch(typeof(ZRoutedRpc), MethodType.Constructor, typeof(bool))]
        private static class RegisterRpcs
        {
            private static void Postfix(ZRoutedRpc __instance) { RegisterCriticalRpc(__instance); }
        }

        [HarmonyPatch(typeof(EnemyHud), "TestShow")]
        private static class DamageAdditionalVisibility
        {
            private static void Postfix(Character c, ref bool __result)
            {
                if (__result || Instance == null || c == null) return;
                if (Instance.Reveals.Samples.Count > 0 && Instance.Reveals.ForceShow(c))
                    __result = true;
                // Past the game's show distance: while you look at it.
                else if (Instance._farHover != null && Instance._farHover.Value && !c.IsPlayer() && !c.IsBoss() &&
                    Instance.LookedAtRecently(c))
                    __result = true;
            }
        }

        [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
        private static class RememberLocalOutgoingDamage
        {
            [HarmonyPrefix]
            private static void Prefix(Character __instance, HitData hit)
            {
                Prof.Begin(Prof.DamagePrefix);
                Instance?.Reveals.NoteOutgoingHit(__instance, hit);
                Prof.End(Prof.DamagePrefix);
            }
        }

        [HarmonyPatch(typeof(Character), "RPC_Damage")]
        private static class ActualCriticalHit
        {
            private struct HitState
            {
                internal Vector3 Snapshot;
                internal bool LocalAttacker;
                internal bool Active;
                internal int Types; // damage types in the hit, before resistances
            }

            private static void Prefix(Character __instance, HitData hit, out HitState __state)
            {
                __state = default(HitState);
                if (Instance == null) return;
                float backstab = BackstabTime(__instance);
                __state = new HitState {
                    Active = true,
                    Snapshot = new Vector3(
                        __instance.GetHealth(), backstab,
                        __instance.IsStaggering() ? 1f : 0f),
                    LocalAttacker = IsLocalPlayerHit(hit),
                    // Only players' hits get a hit response (and a message):
                    // creature fights would only add traffic.
                    Types = hit != null && hit.GetAttacker() is Player ? WeaponInHand.MaskOf(hit.m_damage) : 0
                };
            }

            private static void Postfix(Character __instance, HitState __state)
            {
                Prof.Begin(Prof.DamageRpc);
                try { PostfixTimed(__instance, __state); }
                finally { Prof.End(Prof.DamageRpc); }
            }

            private static void PostfixTimed(Character __instance, HitState __state)
            {
                Vector3 before = __state.Snapshot;
                // Which damage types landed, for the icons' hit response.
                // Before the "did it lose health" check: immune hits don't.
                if (__state.Active && Instance != null && __state.Types != 0 &&
                    !__instance.IsPlayer() && __instance.GetHealth() > 0f)
                    Instance.SendTypeHit(__instance, __state.Types);
                if (!__state.Active || Instance == null || !IsOrdinaryEnemy(__instance) ||
                    __instance.GetHealth() >= before.x - .01f)
                    return;

                // The RPC executes on the actual HP owner. Only the
                // local player's own confirmed hit reveals the bar.
                // Remote-client hits are confirmed by the HP sampler.
                if (__state.LocalAttacker)
                    Instance.Reveals.Damaged(__instance, before.x, __instance.GetHealth());

                float backstab = BackstabTime(__instance);
                // Not on the killing blow: the bar is gone with it.
                if ((backstab != before.y || before.z > .5f) && __instance.GetHealth() > 0f)
                    Instance.MarkCriticalHit(__instance);
            }
        }
    }
}
