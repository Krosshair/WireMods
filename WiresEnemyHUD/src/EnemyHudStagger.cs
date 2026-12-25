using System;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    // When the stagger bar shows, and where. The bar itself, its flash and
    // its recovery overlay are the nameplate's StaggerParts.
    public sealed partial class EnemyHudReworkPlugin
    {
        private void ApplyStaggerPosition(EnemyUiState state)
        {
            state.Stagger.Place(state.Bar.HealthOriginalPosition +
                Vector2.down * (_staggerVerticalOffset.Value + GetExtraHealthHeight(state)));
        }

        private void UpdateStaggerBar(EnemyUiState state, bool isEnemy, float dt)
        {
            if (state.Character == null)
                return;

            bool eligible = state.Kind == HudKind.Player || (state.Kind == HudKind.Enemy && isEnemy);

            // An enemy that can't be staggered never gets a stagger bar.
            if (!_staggerBarEnabled.Value || state.Stagger.StaggerRoot == null || !eligible ||
                state.Character.m_staggerDamageFactor <= 0f)
            {
                // The parry cue can still put the bar up.
                SetStaggerLayoutActive(state, ParryCueShowing(state));
                return;
            }

            float staggerPercentage = Mathf.Clamp01(GetDisplayStaggerPercentage(state.Character));
            bool wanted = state.Stagger.StillWanted(staggerPercentage, dt);
            bool isStaggering = state.Character.IsStaggering();
            bool recovering = state.Kind == HudKind.Enemy && _staggerRecoveryEnabled != null &&
                _staggerRecoveryEnabled.Value && isStaggering;

            SetStaggerLayoutActive(state, wanted || recovering || state.PredictShowStagger || ParryCueShowing(state));
            state.Stagger.Animate(state.Character, staggerPercentage, isStaggering, recovering);
        }

        private void SetStaggerLayoutActive(EnemyUiState state, bool active)
        {
            state.Stagger.SetShown(active);

            // The chosen star row height, below the double-height health
            // bar's extra height, and below the stagger bar while it shows
            // (moving with its gap setting).
            float y =
                _starRowHeight.Value - GetExtraHealthHeight(state) -
                (active ? Mathf.Abs(_staggerVerticalOffset.Value) : 0f);
            if (state.Stars.MoveTo(y) && state.Weakness != null)
                state.Weakness.Dirty = true;
        }

        // The game's own flash animation (stagger_flash): full white on the
        // very first frame, then eases back down to the frame's own color
        // (2t^3 - 3t^2 + 1). It hits, it doesn't fade in.
        internal static float VanillaFlash(float t)
        {
            if (t < 0f || t >= 1f) return 0f;
            return (2f * t - 3f) * t * t + 1f;
        }

        // Length of the game's stagger flash animation, read once from your
        // HUD (asking the animator for its clips makes a new list each time).
        private static float _flashDuration = -1f;

        internal static float GetPlayerStaggerFlashDuration()
        {
            if (_flashDuration > 0f) return _flashDuration;
            float found = ReadPlayerStaggerFlashDuration();
            if (Hud.instance != null) _flashDuration = found; // known once the HUD exists
            return found;
        }

        private static float ReadPlayerStaggerFlashDuration()
        {
            Hud hud = Hud.instance;
            Animator animator = hud != null ? hud.m_staggerAnimator : null;

            if (animator != null && animator.runtimeAnimatorController != null)
            {
                AnimationClip[] clips = animator.runtimeAnimatorController.animationClips;

                if (clips != null)
                {
                    foreach (AnimationClip clip in clips)
                    {
                        if (clip != null &&
                            clip.name.IndexOf("flash", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            clip.length > 0.01f)
                        {
                            return clip.length;
                        }
                    }
                }
            }

            return 0.30f;
        }

        // One nameplate's stagger bar, its flash and its recovery overlay.
        private sealed class StaggerParts
        {
                public GameObject StaggerRoot;
                public RectTransform StaggerRect;
                public GuiBar StaggerFast;
                public GuiBar StaggerBackground;
                public float HideTimer = PlayerLikeHideDelay;
                public float LastStaggerPercentage;
                public bool WasStaggering;
                public float FlashStarted = -999f;
                public float FlashUntil = -999f;
                public float StaggerFlashAlpha;
                public float StaggerFlashShown;
                public Image RecoveryOverlay;
                public Animator StaggerAnimator;
                public float StaggerBegan = -1f;
                public float StaggerEnd;
                public float StaggerChecked;
                public float StaggerSpeed = 1f;

            internal void Create(GameObject gui, RectTransform healthRect, Vector3 healthScale)
            {
                if (gui == null || healthRect == null)
                    return;

                GameObject staggerRoot = UnityEngine.Object.Instantiate(healthRect.gameObject, healthRect.parent, false);

                staggerRoot.name = "Stagger";
                StaggerRoot = staggerRoot;
                StaggerRect = staggerRoot.transform as RectTransform;

                if (StaggerRect != null)
                    StaggerRect.localScale = healthScale;

                Transform fastTransform = staggerRoot.transform.Find("health_fast");

                Transform slowTransform = staggerRoot.transform.Find("health_slow");

                Transform friendlyTransform = staggerRoot.transform.Find("health_fast_friendly");

                if (friendlyTransform != null)
                    friendlyTransform.gameObject.SetActive(false);

                if (fastTransform != null)
                {
                    StaggerFast = fastTransform.GetComponent<GuiBar>();

                    if (StaggerFast != null)
                    {
                        StaggerFast.SetColor(new Color32(0xE7, 0x5D, 0x16, 255));

                        CopyPlayerStaggerBarBehavior(StaggerFast);

                        StaggerFast.SetValue(0f);
                    }
                }

                if (slowTransform != null)
                {
                    StaggerBackground = slowTransform.GetComponent<GuiBar>();

                    if (StaggerBackground != null)
                    {
                        StaggerBackground.gameObject.SetActive(false);
                    }
                }

                foreach (Graphic graphic in staggerRoot.GetComponentsInChildren<Graphic>(true))
                {
                    if (graphic == null)
                        continue;

                    if (StaggerFast != null && graphic.transform.IsChildOf(StaggerFast.transform))
                        continue;

                    if (StaggerBackground != null &&
                        graphic.transform.IsChildOf(StaggerBackground.transform))
                        continue;

                    if (!(graphic is Image))
                        graphic.gameObject.SetActive(false);
                }

                staggerRoot.SetActive(false);
            }

            private static void CopyPlayerStaggerBarBehavior(GuiBar target)
            {
                if (target == null)
                    return;

                Hud hud = Hud.instance;
                GuiBar playerBar = hud != null ? hud.m_staggerProgress : null;

                if (playerBar == null)
                {
                    target.m_smoothDrain = false;
                    target.m_smoothFill = false;
                    target.m_changeDelay = 0f;
                    return;
                }

                target.m_smoothDrain = playerBar.m_smoothDrain;

                target.m_smoothFill = playerBar.m_smoothFill;

                target.m_smoothSpeed = playerBar.m_smoothSpeed;

                target.m_changeDelay = playerBar.m_changeDelay;
            }

            internal void Place(Vector2 position)
            {
                if (StaggerRect != null && StaggerRect.anchoredPosition != position)
                    StaggerRect.anchoredPosition = position;
            }

            internal void SetShown(bool shown)
            {
                if (StaggerRoot != null && StaggerRoot.activeSelf != shown)
                    StaggerRoot.SetActive(shown);
            }

            // Exact Hud.UpdateStagger visibility rule: >0 resets the timer, at 0
            // it remains visible until the timer reaches 1 second.
            internal bool StillWanted(float staggerPercentage, float dt)
            {
                if (staggerPercentage > 0f)
                    HideTimer = 0f;
                else
                    HideTimer += dt;
                return staggerPercentage > 0f || HideTimer < PlayerLikeHideDelay;
            }

            // The fill and the flash, once the bar's place is settled.
            internal void Animate(Character character, float staggerPercentage, bool isStaggering, bool recovering)
            {
                if (StaggerFast != null)
                    StaggerFast.SetValue(recovering ? 1f : staggerPercentage);

                // The game keeps the meter full during a stagger and lets it
                // drain; any hit then tops it back up to full (bows always do).
                // That's no new stagger: a fill only counts while not staggering.
                bool reachedFull =
                    staggerPercentage >= 0.999f && LastStaggerPercentage < 0.999f &&
                    !isStaggering && !WasStaggering;

                bool beganStagger = isStaggering && !WasStaggering;

                // Not when that hit killed it: the bar is gone with it. A flash
                // already running stops if it dies.
                bool dead = character.GetHealth() <= 0f;
                if ((reachedFull || beganStagger) && !dead)
                    StartFlash();
                else if (dead && FlashUntil > Time.time)
                    FlashUntil = Time.time;

                UpdateFlash();

                LastStaggerPercentage = staggerPercentage;

                WasStaggering = isStaggering;
            }

            internal void StartFlash()
            {
                float duration = GetPlayerStaggerFlashDuration();
                FlashStarted = Time.time;
                FlashUntil = Time.time + duration;
            }

            internal void UpdateFlash()
            {
                float duration = FlashUntil - FlashStarted;
                if (duration <= 0f || Time.time >= FlashUntil)
                {
                    StaggerFlashAlpha = 0f;
                    return;
                }

                float t = Mathf.Clamp01((Time.time - FlashStarted) / duration);

                // Drawn like the game's own flash: the bar's dark frame itself
                // lights up (see ApplyFrameFlash).
                StaggerFlashAlpha = Mathf.Clamp01(VanillaFlash(t));
            }

            // ---- Recovery overlay ----

            internal void AddRecoveryOverlay(Character character)
            {
                if (StaggerFast != null && StaggerFast.m_bar != null)
                {
                    RectTransform original = StaggerFast.m_bar;
                    var originalImage = original.GetComponent<Image>();
                    GameObject overlayGo = new GameObject(
                        "WireStaggerRecovery", typeof(RectTransform), typeof(Image));
                    var rect = overlayGo.GetComponent<RectTransform>();
                    rect.SetParent(original.parent, false);
                    rect.anchorMin = original.anchorMin;
                    rect.anchorMax = original.anchorMax;
                    rect.pivot = original.pivot;
                    rect.anchoredPosition = original.anchoredPosition;
                    rect.sizeDelta = original.sizeDelta;
                    var image = overlayGo.GetComponent<Image>();
                    if (originalImage != null)
                    {
                        image.sprite = originalImage.sprite;
                        image.material = originalImage.material;
                        image.preserveAspect = originalImage.preserveAspect;
                    }
                    image.type = Image.Type.Filled;
                    image.fillMethod = Image.FillMethod.Horizontal;
                    image.fillOrigin = (int)Image.OriginHorizontal.Left;
                    image.fillAmount = 1f;
                    image.color = new Color32(255, 243, 75, 255); // vanilla stamina yellow
                    image.raycastTarget = false;
                    rect.SetAsLastSibling();
                    overlayGo.SetActive(false);
                    RecoveryOverlay = image;
                    StaggerAnimator = character != null ? StaggerClock.CharacterAnimator(character) : null;
                }
            }

            internal void UpdateRecovery(Character character, bool show)
            {
                if (RecoveryOverlay == null) return;
                Image overlay = RecoveryOverlay;
                bool staggering = show && character.IsStaggering();
                float now = Time.time;
                if (!staggering)
                    StaggerBegan = -1f;
                else
                {
                    if (StaggerAnimator == null)
                        StaggerAnimator = StaggerClock.CharacterAnimator(character);
                    // The animation is run forward once, when the stagger starts.
                    // After that a change in play speed only rescales what is
                    // left, and running past the predicted end nudges it on a
                    // little: no more simulating in the middle of a fight.
                    if (StaggerBegan < 0f)
                        Restagger(character, now);
                    else if (StaggerAnimator != null && now - StaggerChecked >= 0.1f)
                    {
                        StaggerChecked = now;
                        float speedNow = StaggerClock.PlaySpeed(character, StaggerAnimator, out _);
                        if (Mathf.Abs(speedNow - StaggerSpeed) > 0.02f && speedNow > 0.01f)
                        {
                            float left = Mathf.Max(0f, StaggerEnd - now) * StaggerSpeed / speedNow;
                            StaggerEnd = now + left;
                            StaggerSpeed = speedNow;
                        }
                        else if (now >= StaggerEnd)
                            StaggerEnd = now + 0.1f;
                    }
                }
                overlay.gameObject.SetActive(staggering);
                if (!staggering) return;
                float length = Mathf.Max(0.05f, StaggerEnd - StaggerBegan);
                float progress = Mathf.Clamp01((now - StaggerBegan) / length);
                RectTransform fill = StaggerFast.m_bar;
                RectTransform rect = overlay.rectTransform;
                rect.anchoredPosition = fill.anchoredPosition;
                rect.sizeDelta = fill.sizeDelta;
                overlay.fillAmount = 1f - progress;
            }

            private void Restagger(Character character, float now)
            {
                float left = StaggerClock.TimeLeft(character, StaggerAnimator, out float elapsed, out float speed);
                if (StaggerBegan < 0f) StaggerBegan = now - elapsed;
                StaggerEnd = now + (left >= 0f ? left : 0.1f);
                StaggerSpeed = speed;
                StaggerChecked = now;
            }

            internal void RemoveRecoveryOverlay()
            {
                if (RecoveryOverlay != null)
                    UnityEngine.Object.Destroy(RecoveryOverlay.gameObject);
            }
        }
    }
}
