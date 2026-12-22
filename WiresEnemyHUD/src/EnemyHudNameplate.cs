using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    // Setting up a nameplate the game just made, and putting it back when it goes.
    public sealed partial class EnemyHudReworkPlugin
    {
        internal void SetupHud(EnemyHud enemyHud, Character character, bool isMount)
        {
            if (enemyHud == null || character == null)
                return;

            if (isMount || (!character.IsPlayer() && character.GetHealth() <= 0f))
                return;

            // The game calls this every frame for every shown nameplate:
            // one dictionary lookup once it is set up.
            EnemyUiState known;
            if (_states.TryGetValue(character, out known) && known.Gui != null)
                return;

            object record;
            GameObject gui = GetHudGui(enemyHud, character, out record);
            if (gui == null)
                return;

            EnemyUiState existing;
            if (_states.TryGetValue(character, out existing))
            {
                if (existing.Gui == gui)
                    return;

                DestroyState(existing);
                _states.Remove(character);
            }

            EnemyUiState state = new EnemyUiState
            {
                Character = character,
                Ai = character.GetComponent<BaseAI>(),
                Gui = gui,
                HudRecord = record,
                Kind = character.IsBoss()
                    ? HudKind.Boss
                    : (character.IsPlayer() ? HudKind.Player : HudKind.Enemy)
            };

            state.Name.Capture(state.Gui.transform);

            state.Bar.Capture(state.Gui.transform);

            state.Stars.Level2 = gui.transform.Find("level_2") as RectTransform;
            state.Stars.Level3 = gui.transform.Find("level_3") as RectTransform;
            if (state.Stars.Level2 != null) state.Stars.Level2Original = state.Stars.Level2.anchoredPosition;
            if (state.Stars.Level3 != null) state.Stars.Level3Original = state.Stars.Level3.anchoredPosition;

            // Both star groups start switched on in the game's HUD prefab, and
            // the game only sorts them out while it is showing the HUD on
            // hover. A HUD this mod shows first (on damage, kept on screen)
            // would show stars on a normal creature. The level never changes,
            // so set the right ones once here.
            ApplyLevelStars(state, character);

            if (state.Kind == HudKind.Enemy || state.Kind == HudKind.Player)
            {
                state.Stagger.Create(state.Gui, state.Bar.HealthRect, state.Bar.HealthOriginalScale);
                // Made the same way and at the same moment as the stagger
                // bar: a copy of the fresh health bar, kept hidden until a
                // bubble shows.
                state.Shield.Create(state.Bar.HealthRect, state.Bar.HealthOriginalScale);
            }

            CreateHealthValue(state);
            SetupCriticalOutline(state);
            if (state.Kind == HudKind.Player) state.Stars.CreatePlayerRow(state.Gui, state.Bar.HealthRect, state.Bar.HealthOriginalPosition);
            SetupWeaknessIcons(state);
            SetupEnhancedEffects(state);
            CaptureNativePalette(state);

            ApplyHealthBarScale(state);
            if (state.Kind == HudKind.Enemy || state.Kind == HudKind.Player)
                ApplyStaggerPosition(state);
            if (state.Kind == HudKind.Boss)
                ApplyBossNameColor(state);
            UpdateHealthValue(state);
            SetupBossDps(state);

            _states[character] = state;
        }

        private static GameObject GetHudGui(EnemyHud enemyHud, Character character, out object hudData)
        {
            hudData = null;
            if (EnemyHudHudsField == null || HudDataGuiField == null || enemyHud == null || character == null)
                return null;

            IDictionary huds = EnemyHudHudsField.GetValue(enemyHud) as IDictionary;

            if (huds == null || !huds.Contains(character))
                return null;

            hudData = huds[character];
            return hudData != null ? HudDataGuiField.GetValue(hudData) as GameObject : null;
        }

        private void DestroyState(EnemyUiState state)
        {
            state.Fade.Restore(state);
            DestroyWeaknessIcons(state);
            DestroyBossDps(state);
            state.Stagger.RemoveRecoveryOverlay();
            state.Shield.Remove();

            state.Bar.Restore();

            if (state.Stagger.StaggerRoot != null)
                Destroy(state.Stagger.StaggerRoot);

            if (state.Hp.HealthValueObject != null)
                Destroy(state.Hp.HealthValueObject);
        }

        // Called exactly when the owning character reaches zero HP.
        // Hide the entire UI immediately, not a fade or a 0 HP frame.
        private void HideDeadHud(Character character)
        {
            if (character == null || character.IsPlayer() || character.GetHealth() > 0f)
                return;
            EnemyUiState state;
            if (_states.TryGetValue(character, out state))
            {
                if (state.Gui != null) state.Gui.SetActive(false);
                if (state.Hp.HealthValueObject != null) state.Hp.HealthValueObject.SetActive(false);
            }
            // Also handles a vanilla HUD created before our SetupHud registered it.
            EnemyHud native = EnemyHud.instance;
            if (native != null)
            {
                object data;
                GameObject gui = GetHudGui(native, character, out data);
                if (gui != null && gui.activeSelf) gui.SetActive(false);
            }
        }
    }
}
