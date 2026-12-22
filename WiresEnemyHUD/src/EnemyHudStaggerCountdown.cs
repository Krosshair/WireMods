using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        private ConfigEntry<bool> _staggerRecoveryEnabled;
        private ConfigEntry<bool> _transparentBackground;
        // Same see-through black as the player's own HUD bars.
        private static readonly Color TransparentBackground = new Color32(0, 0, 0, 123);

        private void SetupEnhancedEffects(EnemyUiState state)
        {
            if (state.Kind == HudKind.Enemy) state.Stagger.AddRecoveryOverlay(state.Character);
        }

        // Swaps the vanilla bar background's color only when the setting
        // changes; no per-frame work after that.
        private void UpdateBarBackground(EnemyUiState state)
        {
            // Re-applied only when the setting changes.
            int want = _transparentBackground.Value ? 1 : 0;
            if (state.BkgApplied == want) return;
            if (state.BkgApplied < 0)
            {
                Transform h = state.Bar.HealthRect != null ? state.Bar.HealthRect.Find("bkg") : null;
                Transform s = state.Stagger.StaggerRect != null ? state.Stagger.StaggerRect.Find("bkg") : null;
                state.HealthBkg = h != null ? h.GetComponent<Image>() : null;
                state.StaggerBkg = s != null ? s.GetComponent<Image>() : null;
                if (state.HealthBkg != null) state.HealthBkgOriginal = state.HealthBkg.color;
                if (state.StaggerBkg != null) state.StaggerBkgOriginal = state.StaggerBkg.color;
            }
            if (state.HealthBkg != null)
                state.HealthBkg.color = BarBackground(state.HealthBkgOriginal);
            if (state.StaggerBkg != null)
                state.StaggerBkg.color = BarBackground(state.StaggerBkgOriginal);
            state.BkgApplied = want;
        }

        private void UpdateEnhancedEffects(EnemyUiState state, bool isEnemy)
        {
            UpdateBarBackground(state);
            if (state.Kind != HudKind.Enemy || state.Character == null) return;
            state.Stagger.UpdateRecovery(state.Character,
                isEnemy && _staggerBarEnabled.Value && _staggerRecoveryEnabled.Value &&
                state.Stagger.StaggerRoot != null && state.Stagger.StaggerRoot.activeSelf);
        }

        // How long a stagger lasts, read from the creature's own animation.
        private static class StaggerClock
        {
            // The overlay covers exactly the window in which vanilla doubles damage:
            // Character.RPC_Damage applies x2 while Character.IsStaggering() is true,
            // and IsStaggering() is "layer 0 current or next state is tagged stagger".
            // When a stagger starts, a hidden copy of the creature's own animator
            // state machine is run forward (same controller, parameters, state and
            // speed) until that check would turn false. That gives the real end time
            // up front, so the bar drains linearly from the start to the very end of
            // the bonus window. Runs once per stagger, nothing is stored.
            internal static readonly AccessTools.FieldRef<Character, Animator> CharacterAnimator =
                AccessTools.FieldRefAccess<Character, Animator>("m_animator");
            private static readonly AccessTools.FieldRef<Character, CharacterAnimEvent> CharacterAnimEvents =
                AccessTools.FieldRefAccess<Character, CharacterAnimEvent>("m_animEvent");
            private static readonly AccessTools.FieldRef<CharacterAnimEvent, float> PauseTimer =
                AccessTools.FieldRefAccess<CharacterAnimEvent, float>("m_pauseTimer");
            private static readonly AccessTools.FieldRef<CharacterAnimEvent, float> PauseSpeed =
                AccessTools.FieldRefAccess<CharacterAnimEvent, float>("m_pauseSpeed");
            private static readonly int StaggerTag = ZSyncAnimation.GetHash("stagger");

            // Vanilla hit-stop (CharacterAnimEvent.FreezeFrame, 0.15 s when an attack
            // lands, e.g. on the shield you parry with) sets the animator speed to
            // 0.0001 and restores it afterwards. Returns the speed the animation will
            // actually play at, and how long the freeze still holds it.
            internal static float PlaySpeed(Character c, Animator a, out float hold)
            {
                hold = 0f;
                float speed = a.speed;
                if (speed >= 0.01f) return speed;
                CharacterAnimEvent ev = CharacterAnimEvents(c);
                if (ev != null)
                {
                    hold = Mathf.Max(0f, PauseTimer(ev));
                    speed = PauseSpeed(ev);
                }
                return speed >= 0.01f ? speed : 1f;
            }
            private const float ProbeStep = 1f / 60f;
            private const float ProbeLimit = 8f;
            private static Animator _probe;

            private static Animator Probe()
            {
                if (_probe == null)
                {
                    var go = new GameObject("WireStaggerProbe");
                    go.hideFlags = HideFlags.HideAndDontSave;
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    _probe = go.AddComponent<Animator>();
                    _probe.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    _probe.applyRootMotion = false;
                    _probe.speed = 0f;
                }
                return _probe;
            }

            private static bool ProbeStaggering(Animator a)
            {
                if (a.IsInTransition(0) && a.GetNextAnimatorStateInfo(0).tagHash == StaggerTag)
                    return true;
                return a.GetCurrentAnimatorStateInfo(0).tagHash == StaggerTag;
            }

            // Seconds until IsStaggering() turns false, and seconds already spent in
            // the window. -1 when the animator can't be read.
            internal static float TimeLeft(Character c, Animator real, out float elapsed, out float speed)
            {
                elapsed = 0f;
                speed = 1f;
                if (real == null || !real.isActiveAndEnabled || real.runtimeAnimatorController == null)
                    return -1f;
                speed = PlaySpeed(c, real, out float hold);
                AnimatorStateInfo cur = real.GetCurrentAnimatorStateInfo(0);
                bool blending = real.IsInTransition(0);
                AnimatorStateInfo s;
                if (blending && real.GetNextAnimatorStateInfo(0).tagHash == StaggerTag)
                    s = real.GetNextAnimatorStateInfo(0);
                else if (cur.tagHash == StaggerTag)
                {
                    elapsed = cur.normalizedTime * cur.length / speed;
                    if (blending)
                    {
                        // Already blending out: the window ends when this blend completes.
                        AnimatorTransitionInfo t = real.GetAnimatorTransitionInfo(0);
                        float dur = t.durationUnit == DurationUnit.Fixed ? t.duration : t.duration * cur.length;
                        return hold + Mathf.Max(0f, (1f - t.normalizedTime) * dur / speed);
                    }
                    s = cur;
                }
                else return -1f;
                if (elapsed <= 0f) elapsed = s.normalizedTime * s.length / speed;

                Animator p = Probe();
                try
                {
                    if (p.runtimeAnimatorController != real.runtimeAnimatorController)
                        p.runtimeAnimatorController = real.runtimeAnimatorController;
                    foreach (AnimatorControllerParameter par in real.parameters)
                    {
                        switch (par.type)
                        {
                            case AnimatorControllerParameterType.Float: p.SetFloat(par.nameHash, real.GetFloat(par.nameHash)); break;
                            case AnimatorControllerParameterType.Int: p.SetInteger(par.nameHash, real.GetInteger(par.nameHash)); break;
                            case AnimatorControllerParameterType.Bool: p.SetBool(par.nameHash, real.GetBool(par.nameHash)); break;
                            default: p.ResetTrigger(par.nameHash); break;
                        }
                    }
                    p.speed = speed;
                    p.Play(s.fullPathHash, 0, s.normalizedTime);
                    p.Update(0f);
                    if (!ProbeStaggering(p)) return -1f;
                    float time = 0f;
                    while (time < ProbeLimit)
                    {
                        p.Update(ProbeStep);
                        time += ProbeStep;
                        if (!ProbeStaggering(p)) return hold + time - ProbeStep * 0.5f;
                    }
                    return hold + time;
                }
                catch { return -1f; }
                // Stays active (no rebind next time); speed 0 makes Unity's own
                // per-frame pass on it a no-op.
                finally { p.speed = 0f; }
            }
        }
    }
}
