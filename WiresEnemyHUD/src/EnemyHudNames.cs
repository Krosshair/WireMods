using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    // Which name color the settings ask for. The text and icons are each
    // nameplate's NameParts.
    public sealed partial class EnemyHudReworkPlugin
    {
        private void UpdateStatusName(EnemyUiState state, bool isEnemy)
        {
            if (state.Kind != HudKind.Enemy)
                return;

            NameParts name = state.Name;
            if (name.NameText != null)
                name.ShowText(state.IsDebug ? null : state.Character, _uppercaseNames.Value);

            if (name.NameGraphic == null)
                return;

            // Icons: vanilla shows and hides them itself.
            bool icons = state.Ai == null || _nameColorMode.Value == NameColorMode.Icons;
            name.SetAwarenessIconsHidden(!icons);
            if (icons || _nameColorMode.Value == NameColorMode.None)
                name.ShowNormalColor();
            else
                name.ShowAwareness(state.Ai, isEnemy, _nameColorMode.Value == NameColorMode.Pastel);
        }

        private void ApplyBossNameColor(EnemyUiState state)
        {
            if (state.Kind != HudKind.Boss || state.Name.NameGraphic == null)
                return;

            switch (_bossNameColorMode.Value)
            {
                case BossNameColorMode.White:
                    state.Name.NameGraphic.color = Color.white;
                    return;

                case BossNameColorMode.Vanilla:
                    state.Name.NameGraphic.color = state.Name.NormalNameColor;
                    return;
            }

            Color color = new Color32(0xFF, 0x5A, 0xA7, 255);

            // The bar is looked up once, not every frame.
            if (!state.BossFastLooked && state.Bar.HealthRect != null)
            {
                state.BossFastLooked = true;
                Transform fastTransform = state.Bar.HealthRect.Find("health_fast");
                state.BossFastBar = fastTransform != null ? fastTransform.GetComponent<GuiBar>() : null;
            }

            if (state.BossFastBar != null)
            {
                Color sampled = state.BossFastBar.GetColor();
                bool nearlyWhite = sampled.r > 0.95f && sampled.g > 0.95f && sampled.b > 0.95f;
                if (!nearlyWhite) color = sampled;
            }

            color.a = state.Name.NormalNameColor.a;
            state.Name.NameGraphic.color = color;
        }

        // One nameplate's name and awareness icons.
        private sealed class NameParts
        {
            public Graphic NameGraphic;
            public TMP_Text NameText;
            public RectTransform NameRect;
            public Vector2 NameOriginalPosition;
            public string OriginalNameText;
            public string RawName; // the game's hover name OriginalNameText was made from
            public Color NormalNameColor;
            public string UpperSource;
            public string UpperValue;
            public GameObject AlertedIcon;
            public GameObject AwareIcon;
            private Graphic[] _iconGraphics;
            private bool _iconsHidden;

            internal void Capture(Transform nameplate)
            {
                Transform alerted = nameplate.Find("Alerted");
                Transform aware = nameplate.Find("Aware");
                AlertedIcon = alerted != null ? alerted.gameObject : null;
                AwareIcon = aware != null ? aware.gameObject : null;

                Transform t = nameplate.Find("Name");
                if (t == null) return;
                NameGraphic = t.GetComponent<Graphic>();
                NameText = t.GetComponent<TMP_Text>();
                NameRect = t as RectTransform;
                if (NameRect != null) NameOriginalPosition = NameRect.anchoredPosition;
                if (NameText != null) OriginalNameText = NameText.text;
                if (NameGraphic != null) NormalNameColor = NameGraphic.color;
            }

            // Pass no character to keep the name the nameplate was given.
            internal void ShowText(Character character, bool uppercase)
            {
            // The creature's name as the game has it now: a tame renamed shows its new name
            // (the game writes it every frame from GetHoverName; the one kept from when the
            // nameplate was made was written over it). Localized only when it changes. The
            // debug boss keeps the name it was given.
            if (character != null && Localization.instance != null)
            {
                string raw = character.GetHoverName();
                if (!string.Equals(raw, RawName, System.StringComparison.Ordinal))
                {
                    RawName = raw;
                    OriginalNameText = Localization.instance.Localize(raw);
                }
            }
            string source = OriginalNameText ?? NameText.text ?? "";
            string wanted = source;
            if (uppercase)
            {
                if (!ReferenceEquals(UpperSource, source))
                {
                    UpperSource = source;
                    UpperValue = source.ToUpperInvariant();
                }
                wanted = UpperValue;
            }
            if (!string.Equals(NameText.text, wanted, System.StringComparison.Ordinal))
                NameText.text = wanted;
            }

            internal void ShowNormalColor() { NameGraphic.color = NormalNameColor; }

            // The game turns its awareness icons on and off itself every frame.
            // Switching them off after it would make the UI rebuild each time,
            // so instead their pictures are made invisible once, and the game
            // can switch the empty objects as much as it likes.
            internal void SetAwarenessIconsHidden(bool hidden)
            {
                if (_iconsHidden == hidden) return;
                _iconsHidden = hidden;
                if (_iconGraphics == null)
                {
                    var list = new List<Graphic>();
                    if (AlertedIcon != null) list.AddRange(AlertedIcon.GetComponentsInChildren<Graphic>(true));
                    if (AwareIcon != null) list.AddRange(AwareIcon.GetComponentsInChildren<Graphic>(true));
                    _iconGraphics = list.ToArray();
                }
                foreach (Graphic g in _iconGraphics)
                    if (g != null) g.enabled = !hidden;
            }

            internal void ShowAwareness(BaseAI ai, bool isEnemy, bool pastel)
            {
                Color alertedColor;
                Color awareColor;

                if (isEnemy)
                {
                    alertedColor = (pastel
                        ? new Color32(0xFF, 0x7A, 0x76, 255)
                        : new Color32(0xF2, 0x10, 0x0C, 255));
                    awareColor = (pastel
                        ? new Color32(0xFF, 0xE5, 0x80, 255)
                        : new Color32(0xFE, 0xDB, 0x00, 255));
                }
                else
                {
                    alertedColor = (pastel
                        ? new Color32(0x83, 0xE5, 0xA7, 255)
                        : new Color32(0x18, 0xC9, 0x62, 255));
                    awareColor = (pastel
                        ? new Color32(0x86, 0xBE, 0xFF, 255)
                        : new Color32(0x1E, 0x86, 0xFF, 255));
                }

                if (ai.IsAlerted())
                    NameGraphic.color = alertedColor;
                else if (ai.HaveTarget())
                    NameGraphic.color = awareColor;
                else
                    NameGraphic.color = NormalNameColor;
            }
        }
    }
}
