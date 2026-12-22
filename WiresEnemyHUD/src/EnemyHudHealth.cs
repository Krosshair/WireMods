using TMPro;
using UnityEngine;

namespace EnemyHudRework
{
    // What the HP numbers say and how tall the bar is, from the settings.
    // Each nameplate's HpNumbers and HealthBar do the drawing.
    public sealed partial class EnemyHudReworkPlugin
    {
        private void CreateHealthValue(EnemyUiState state)
        {
            state.Hp.Create(state.Name.NameText);
        }

        private string GetHealthDisplayMode(EnemyUiState state)
        {
            switch (state.Kind)
            {
                case HudKind.Boss:
                    return _bossHealthDisplayMode.Value;
                case HudKind.Player:
                    return _playerHealthDisplayMode.Value;
                default:
                    return _enemyHealthDisplayMode.Value;
            }
        }

        private bool IsDoubleHealthBar(EnemyUiState state)
        {
            switch (state.Kind)
            {
                case HudKind.Boss:
                    return false;
                case HudKind.Player:
                    return _doublePlayerHealthBar.Value;
                default:
                    return _doubleEnemyHealthBar.Value;
            }
        }

        private void UpdateHealthValue(EnemyUiState state)
        {
            if (!state.Hp.Ready)
                return;

            if (!state.IsDebug && state.Character == null)
                return;

            string mode = GetHealthDisplayMode(state);

            // Player HP text is only shown in the doubled player health bar.
            // With vanilla-height player bars, leave the nameplate completely
            // untouched regardless of the selected HP display mode.
            bool playerCounterDisabled =
                (state.Kind == HudKind.Player && !_doublePlayerHealthBar.Value) ||
                (state.Kind == HudKind.Enemy && _dynamicHp.Value && !state.IsDebug &&
                 !LookedAtRecently(state.Character)) ||
                (state.Kind == HudKind.Player && _playerDynamicHp.Value && !state.IsDebug &&
                 state.Character != Player.m_localPlayer && !AimedAtRecently(state));

            float hpNow = state.Character != null ? Mathf.Max(0f, state.Character.GetHealth()) : 0f;
            float maxNow = state.Character != null ? Mathf.Max(1f, state.Character.GetMaxHealth()) : 1f;
            int keyA, keyB;
            if (mode == HpMode.None || playerCounterDisabled) { keyA = -1; keyB = -1; }
            else if (mode == HpMode.Percentage) { keyA = Mathf.Clamp(Mathf.RoundToInt(hpNow / maxNow * 100f), 0, 100); keyB = -2; }
            else { keyA = Mathf.CeilToInt(hpNow); keyB = mode == HpMode.CurrentAndMax ? Mathf.CeilToInt(maxNow) : -3; }
            string nameNow = state.Name.NameText != null ? state.Name.NameText.text : null;
            if (!state.Hp.Changed(keyA, keyB, _layoutVersion, state.Shield.BubbleLift, nameNow))
                return;

            if (mode == HpMode.None || playerCounterDisabled)
            {
                state.Hp.Hide();
                if (state.Name.NameRect != null)
                    state.Name.NameRect.anchoredPosition = NameBase(state);
                return;
            }

            state.Hp.Show(
                mode == HpMode.Percentage ? keyA + "%" :
                mode == HpMode.CurrentAndMax ? keyA + "/" + keyB : keyA.ToString());

            if (state.Kind == HudKind.Boss && state.Bar.HealthRect != null)
            {
                if (state.Name.NameRect != null)
                    state.Name.NameRect.anchoredPosition = NameBase(state);
                state.Hp.PlaceUnderBossBar(state.Bar.HealthRect, state.Bar.HealthFastFill,
                    Mathf.Clamp01(hpNow / maxNow), _hpFontScale.Value,
                    _bossHealthTextPosition.Value == BossHealthTextPosition.Tracked);
            }
            else if (IsDoubleHealthBar(state) && state.Bar.HealthRect != null)
            {
                if (state.Name.NameRect != null)
                    state.Name.NameRect.anchoredPosition = NameBase(state);
                state.Hp.PlaceOnBar(state.Bar.HealthRect, _hpFontScale.Value);
            }
            else if (state.Name.NameRect != null)
                state.Hp.PlaceBesideName(state.Name, NameBase(state), _hpFontScale.Value);
        }

        // A text's visible width, in another rect's local units.
        internal static float TextWidthIn(TMP_Text text, RectTransform textRect, RectTransform space)
        {
            return text.preferredWidth * Mathf.Abs(textRect.lossyScale.x) /
                Mathf.Max(0.0001f, Mathf.Abs(space.lossyScale.x));
        }

        private void ApplyHealthBarScale(EnemyUiState state)
        {
            state.Bar.ApplyScale(IsDoubleHealthBar(state), _layoutVersion);
        }

        private float GetExtraHealthHeight(EnemyUiState state)
        {
            return state.Bar.ExtraHeight(IsDoubleHealthBar(state));
        }

        // One nameplate's HP numbers, and what was last drawn so unchanged
        // frames do nothing.
        private sealed class HpNumbers
        {
            public GameObject HealthValueObject;
            public TMP_Text HealthValueText;
            public RectTransform HealthValueRect;
            public float HealthValueBaseFontSize;
            // What was last drawn, so unchanged frames do nothing.
            public bool HpDrawn;
            public int HpA;
            public int HpB;
            public int HpLayout;
            public float HpLift;
            public string HpName;

            internal bool Ready =>
                HealthValueObject != null && HealthValueText != null && HealthValueRect != null;

            internal void Create(TMP_Text name)
            {
                if (name == null || name.transform.parent == null)
                    return;

                // Use the normal enemy HUD text object as the canonical HP-text
                // template for enemy, player and boss HUDs. This keeps the exact
                // same font sizing/material/scale behavior everywhere.
                TMP_Text template = name;
                EnemyHud enemyHud = EnemyHud.instance;
                if (enemyHud != null && enemyHud.m_baseHud != null)
                {
                    Transform enemyName = enemyHud.m_baseHud.transform.Find("Name");
                    TMP_Text enemyTemplate = enemyName != null ? enemyName.GetComponent<TMP_Text>() : null;

                    if (enemyTemplate != null)
                        template = enemyTemplate;
                }

                GameObject obj = UnityEngine.Object.Instantiate(template.gameObject, name.transform.parent, false);

                obj.name = "HealthValue";
                HealthValueObject = obj;
                HealthValueText = obj.GetComponent<TMP_Text>();
                HealthValueRect = obj.transform as RectTransform;

                if (HealthValueText != null)
                {
                    HealthValueText.text = "";
                    HealthValueText.color = Color.white;
                    HealthValueText.alignment = TextAlignmentOptions.Center;
                    // The Name prefab uses TMP automatic font sizing.
                    // Unless we disable it, TMP silently shrinks text
                    // back to its original size after our font setting.
                    HealthValueText.enableAutoSizing = false;
                    HealthValueText.textWrappingMode = TextWrappingModes.NoWrap;
                    HealthValueText.overflowMode = TextOverflowModes.Overflow;
                    HealthValueText.raycastTarget = false;
                    HealthValueBaseFontSize = HealthValueText.fontSize;
                }

                obj.SetActive(false);
            }

            // True when what would be drawn differs from last time, which it
            // then remembers.
            internal bool Changed(int a, int b, int layout, float lift, string name)
            {
                if (HpDrawn && a == HpA && b == HpB && HpLayout == layout && HpLift == lift &&
                    ReferenceEquals(name, HpName))
                    return false;
                HpDrawn = true;
                HpA = a; HpB = b;
                HpLayout = layout; HpLift = lift; HpName = name;
                return true;
            }

            internal void Hide() { HealthValueObject.SetActive(false); }

            internal void Show(string text)
            {
                HealthValueText.text = text;
                HealthValueObject.SetActive(true);
                HealthValueText.color = Color.white;
            }

            internal void PlaceOnBar(RectTransform healthRect, float scale)
            {
                HealthValueRect.anchorMin = healthRect.anchorMin;
                HealthValueRect.anchorMax = healthRect.anchorMax;
                HealthValueRect.pivot = healthRect.pivot;
                HealthValueRect.anchoredPosition = healthRect.anchoredPosition;
                HealthValueRect.sizeDelta = healthRect.sizeDelta;
                HealthValueRect.localScale = Vector3.one;
                HealthValueText.fontSize = HealthValueBaseFontSize * 0.648f * scale;
                HealthValueText.alignment = TextAlignmentOptions.Center;
            }

            // The name moves left to make room, the numbers go to its right.
            internal void PlaceBesideName(NameParts name, Vector2 nameBase, float scale)
            {
                HealthValueRect.anchorMin = name.NameRect.anchorMin;
                HealthValueRect.anchorMax = name.NameRect.anchorMax;
                HealthValueRect.pivot = name.NameRect.pivot;
                HealthValueRect.sizeDelta = name.NameRect.sizeDelta;
                HealthValueRect.localScale = Vector3.one;
                HealthValueText.fontSize = HealthValueBaseFontSize * 0.738f * scale;
                HealthValueText.alignment = TextAlignmentOptions.Center;

                float gap = 5f;
                float nameWidth = name.NameText != null ? name.NameText.preferredWidth : 0f;
                float valueWidth = HealthValueText.preferredWidth;

                name.NameRect.anchoredPosition =
                    nameBase + Vector2.left * ((valueWidth + gap) * 0.5f);

                HealthValueRect.anchoredPosition =
                    nameBase + Vector2.right * ((nameWidth + gap) * 0.5f);
            }

            internal void PlaceUnderBossBar(RectTransform healthRect, RectTransform healthFill,
                float healthPercentage, float scale, bool tracked)
            {
                HealthValueRect.localScale = Vector3.one;
                HealthValueText.fontSize = HealthValueBaseFontSize * 0.738f * scale;

                float textWidth = Mathf.Max(80f, HealthValueText.preferredWidth + 12f);
                float textHeight = Mathf.Max(
                    HealthValueText.preferredHeight,
                    HealthValueText.fontSize * 1.2f);

                HealthValueRect.sizeDelta = new Vector2(textWidth, textHeight);

                Rect barRect = healthRect.rect;

                float localX = barRect.center.x;
                if (tracked)
                {
                    if (healthFill != null)
                    {
                        Rect fillRect = healthFill.rect;
                        Vector3 fillRightWorld =
                            healthFill.TransformPoint(
                                new Vector3(fillRect.xMax, fillRect.center.y, 0f));

                        localX = healthRect.InverseTransformPoint(fillRightWorld).x;
                    }
                    else
                    {
                        localX = Mathf.Lerp(barRect.xMin, barRect.xMax, Mathf.Clamp01(healthPercentage));
                    }

                    // Never let the number run past the bar's left end.
                    localX = Mathf.Max(localX, barRect.xMin + EnemyHudReworkPlugin.TextWidthIn(
                        HealthValueText, HealthValueRect, healthRect));
                }

                float localY = barRect.yMin - textHeight * 0.55f - 2f;

                HealthValueRect.pivot = tracked ? new Vector2(1f, 0.5f) : new Vector2(0.5f, 0.5f);

                HealthValueText.alignment =
                    tracked ? TextAlignmentOptions.Right : TextAlignmentOptions.Center;

                Vector3 worldPoint = healthRect.TransformPoint(new Vector3(localX, localY, 0f));

                HealthValueRect.position = worldPoint;
            }
        }

        // One nameplate's health bar and the size it started with.
        private sealed class HealthBar
        {
            public RectTransform HealthRect;
            public Vector2 HealthOriginalPosition;
            public Vector3 HealthOriginalScale;
            public float HealthOriginalHeight;
            public RectTransform HealthFastFill;
            public RectTransform HealthSlowFill;
            public RectTransform HealthFriendlyFill;
            public float HealthFastOriginalHeight;
            public float HealthSlowOriginalHeight;
            public float HealthFriendlyOriginalHeight;
            public int ScaleLayout = -1;
            public float ScaleHeight;

            internal void Capture(Transform nameplate)
            {
                Transform t = nameplate.Find("Health");
                HealthRect = t as RectTransform;
                if (HealthRect == null) return;
                HealthOriginalPosition = HealthRect.anchoredPosition;
                HealthOriginalScale = HealthRect.localScale;
                HealthOriginalHeight = HealthRect.rect.height;
                CaptureFill(t, "health_fast", out HealthFastFill, out HealthFastOriginalHeight);
                CaptureFill(t, "health_slow", out HealthSlowFill, out HealthSlowOriginalHeight);
                CaptureFill(t, "health_fast_friendly", out HealthFriendlyFill, out HealthFriendlyOriginalHeight);
            }

            private static void CaptureFill(
                Transform healthRoot,
                string childName,
                out RectTransform fill,
                out float originalHeight)
            {
                fill = null;
                originalHeight = 0f;
                if (healthRoot == null)
                    return;

                Transform child = healthRoot.Find(childName);
                GuiBar bar = child != null ? child.GetComponent<GuiBar>() : null;
                if (bar == null || bar.m_bar == null)
                    return;

                fill = bar.m_bar;
                originalHeight = fill.rect.height;
            }

            private float FillBaseHeight()
            {
                if (HealthFastOriginalHeight > 0f)
                    return HealthFastOriginalHeight;
                if (HealthSlowOriginalHeight > 0f)
                    return HealthSlowOriginalHeight;
                if (HealthFriendlyOriginalHeight > 0f)
                    return HealthFriendlyOriginalHeight;
                return Mathf.Max(0f, HealthOriginalHeight * 0.5f);
            }

            private static void SetFillHeight(RectTransform fill, float originalHeight, float multiplier)
            {
                if (fill == null || originalHeight <= 0f)
                    return;
                fill.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, originalHeight * multiplier);
            }

            // Height a doubled bar adds below where the plain one ended.
            internal float ExtraHeight(bool doubled)
            {
                if (HealthRect == null || !doubled)
                    return 0f;
                float extraLocalHeight = FillBaseHeight() * (HealthHeightMultiplier - 1f);
                return Mathf.Abs(extraLocalHeight * HealthOriginalScale.y);
            }

            internal void ApplyScale(bool doubled, int layout)
            {
                if (HealthRect == null || (ScaleLayout == layout && HealthRect.sizeDelta.y == ScaleHeight))
                    return;

                float multiplier = doubled ? HealthHeightMultiplier : 1f;
                HealthRect.localScale = HealthOriginalScale;
                HealthRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
                    HealthOriginalHeight + (doubled ? FillBaseHeight() * (HealthHeightMultiplier - 1f) : 0f));
                SetFills(multiplier);
                HealthRect.anchoredPosition =
                    HealthOriginalPosition + Vector2.down * (ExtraHeight(doubled) * 0.5f);
                ScaleLayout = layout;
                ScaleHeight = HealthRect.sizeDelta.y;
            }

            internal void Restore()
            {
                if (HealthRect == null) return;
                HealthRect.localScale = HealthOriginalScale;
                HealthRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, HealthOriginalHeight);
                SetFills(1f);
                HealthRect.anchoredPosition = HealthOriginalPosition;
            }

            private void SetFills(float multiplier)
            {
                SetFillHeight(HealthFastFill, HealthFastOriginalHeight, multiplier);
                SetFillHeight(HealthSlowFill, HealthSlowOriginalHeight, multiplier);
                SetFillHeight(HealthFriendlyFill, HealthFriendlyOriginalHeight, multiplier);
            }
        }
    }
}
