using System;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;

namespace EnemyHudRework
{
    // The plugin's side of the DPS counter: its setting, and making, updating
    // and removing one counter per boss bar.
    public sealed partial class EnemyHudReworkPlugin
    {
        private ConfigEntry<string> _bossDpsMode;

        private void SetupBossDps(EnemyUiState state)
        {
            if (state.Kind != HudKind.Boss || state.Character == null || state.Gui == null)
                return;

            DestroyBossDps(state);
            state.Dps = BossDpsMeter.Create(state.Character, state.Name.NameText,
                state.Bar.HealthRect, state.Bar.HealthFastFill, state.Hp.HealthValueText);
        }

        private static void DestroyBossDps(EnemyUiState state)
        {
            state.Dps?.Destroy();
            state.Dps = null;
        }

        private void DestroyAllBossDps()
        {
            foreach (EnemyUiState state in _states.Values)
                DestroyBossDps(state);
        }

        private void UpdateBossDps(EnemyUiState state)
        {
            if (state.Dps == null || state.Character == null) return;
            state.Dps.Update(state.Character, new BossDpsMeter.Look
            {
                Enabled = _bossDpsMode.Value != "Off",
                Suffix = _bossDpsMode.Value == "On + DPS",
                HpShown = _bossHealthDisplayMode.Value != HpMode.None,
                Tracked = _bossHealthTextPosition.Value == BossHealthTextPosition.Tracked,
                FontScale = _hpFontScale.Value,
                Layout = _layoutVersion
            });
        }
    }

    // Boss DPS counter under the boss bar's HP text. Measured like
    // Terraria's DPS meter: hits extend the sample, 3 s without a hit ends it.
    internal sealed class BossDpsMeter
    {
        // What the settings say right now.
        internal struct Look
        {
            public bool Enabled, Suffix, HpShown, Tracked;
            public float FontScale;
            public int Layout;
        }

        private const float TimeoutSeconds = 3f;
        private const float MinimumWindowSeconds = 1f;
        private const float NormalizeAfterSeconds = 3f;

        // The boss bar's parts, made before the counter and kept as they are.
        private RectTransform _healthRect, _healthFill;
        private TMP_Text _hpText;

        private Character _boss;
        private Action<float, Character> _damageHandler;
        private GameObject _textObject;
        private TMP_Text _text;
        private RectTransform _rect;
        private float _baseFontSize;

        private bool _enabled;
        private float _lastHealth;
        private bool _started;
        private float _startTime, _endTime, _lastHitTime;
        private int _damage;
        private int _shownValue = -1;
        private bool _shownSuffix;
        // Text measurements, redone only when a text or setting changes.
        private string _measuredText, _measuredHp;
        private int _measuredLayout = -1;
        private float _textWidth, _textHeight, _hpHeight, _leftPad;

        internal static BossDpsMeter Create(Character boss, TMP_Text name,
            RectTransform healthRect, RectTransform healthFill, TMP_Text hpText)
        {
            // The ordinary enemy name font, like the HP text.
            TMP_Text template = name;
            EnemyHud enemyHud = EnemyHud.instance;
            if (enemyHud != null && enemyHud.m_baseHud != null)
            {
                Transform enemyName = enemyHud.m_baseHud.transform.Find("Name");
                TMP_Text enemyTemplate = enemyName != null ? enemyName.GetComponent<TMP_Text>() : null;
                if (enemyTemplate != null) template = enemyTemplate;
            }
            if (template == null || template.transform.parent == null)
                return null;

            Transform parent = name != null && name.transform.parent != null
                ? name.transform.parent : template.transform.parent;
            GameObject obj = UnityEngine.Object.Instantiate(template.gameObject, parent, false);
            obj.name = "DpsValue";
            TMP_Text text = obj.GetComponent<TMP_Text>();
            RectTransform rect = obj.transform as RectTransform;
            if (text == null || rect == null)
            {
                UnityEngine.Object.Destroy(obj);
                return null;
            }

            text.text = "";
            text.alignment = TextAlignmentOptions.Right;
            text.enableAutoSizing = false;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Overflow;
            text.raycastTarget = false;
            obj.SetActive(false);

            var meter = new BossDpsMeter
            {
                _healthRect = healthRect,
                _healthFill = healthFill,
                _hpText = hpText,
                _boss = boss,
                _textObject = obj,
                _text = text,
                _rect = rect,
                _baseFontSize = text.fontSize,
                _lastHealth = boss.GetHealth()
            };
            // m_onDamaged runs after mitigation: this is damage actually taken.
            meter._damageHandler = meter.OnDamaged;
            boss.m_onDamaged += meter._damageHandler;
            return meter;
        }

        internal void Destroy()
        {
            if (_boss != null)
                _boss.m_onDamaged -= _damageHandler;
            if (_textObject != null)
                UnityEngine.Object.Destroy(_textObject);
        }

        private void OnDamaged(float damage, Character attacker)
        {
            if (!_enabled) return; // DPS off: nothing
            if (damage > 0.01f)
                Add(Mathf.Max(1, Mathf.RoundToInt(damage)), Time.realtimeSinceStartup);
            if (_boss != null) _lastHealth = _boss.GetHealth();
        }

        internal void Update(Character boss, Look look)
        {
            if (_textObject == null) return;

            if (look.Enabled != _enabled)
            {
                _enabled = look.Enabled;
                _started = false;
                _damage = 0;
                _lastHealth = boss.GetHealth();
            }
            if (!look.Enabled)
            {
                if (_textObject.activeSelf) _textObject.SetActive(false);
                return;
            }

            // Health lost without a local damage event (another player's
            // hits arrive as network health changes). Healing is ignored.
            float current = boss.GetHealth();
            if (_lastHealth - current > 0.01f)
                Add(Mathf.Max(1, Mathf.RoundToInt(_lastHealth - current)), Time.realtimeSinceStartup);
            _lastHealth = current;

            float now = Time.realtimeSinceStartup;
            if (_started && now - _lastHitTime >= TimeoutSeconds)
                _started = false;
            int value = Current(now);
            if (value != _shownValue || look.Suffix != _shownSuffix)
            {
                _text.text = look.Suffix ? value + " DPS" : value.ToString();
                _shownValue = value;
                _shownSuffix = look.Suffix;
            }
            Color color = Color.white;
            if (_text.color != color) _text.color = color;
            if (!_textObject.activeSelf) _textObject.SetActive(true);

            Layout(boss, look);
        }

        private void Add(int damage, float now)
        {
            if (damage <= 0) return;
            if (_started)
            {
                _lastHitTime = now;
                _damage += damage;
                _endTime = now;
            }
            else
            {
                _started = true;
                _startTime = now;
                _endTime = now;
                _lastHitTime = now;
                _damage = damage;
            }
        }

        // Under one second, damage counts as dealt over one second. Past
        // three, the sample folds into its average and continues from there.
        private int Current(float now)
        {
            if (!_started) return 0;
            float span = _endTime - _startTime;
            if (span >= NormalizeAfterSeconds)
            {
                _startTime = now - MinimumWindowSeconds;
                _damage = span > 0f ? (int)(_damage / span) : _damage;
                span = _endTime - _startTime;
            }
            if (span < MinimumWindowSeconds) span = MinimumWindowSeconds;
            return (int)(_damage / span);
        }

        private void Layout(Character boss, Look look)
        {
            if (_healthRect == null) return;

            bool hpShown = look.HpShown && _hpText != null;
            string hpText = hpShown ? _hpText.text : null;
            bool measure = _measuredLayout != look.Layout ||
                !ReferenceEquals(_measuredText, _text.text) ||
                !ReferenceEquals(_measuredHp, hpText);
            if (measure)
            {
                // Measuring text is the costly part: only when it changed.
                _measuredLayout = look.Layout;
                _measuredText = _text.text;
                _measuredHp = hpText;
                _rect.localScale = Vector3.one;
                _text.fontSize = _baseFontSize * 0.738f * look.FontScale;
                _textWidth = Mathf.Max(80f, _text.preferredWidth + 12f);
                _textHeight = Mathf.Max(_text.preferredHeight, _text.fontSize * 1.2f);
                _rect.sizeDelta = new Vector2(_textWidth, _textHeight);
                _hpHeight = hpShown
                    ? Mathf.Max(_hpText.preferredHeight, _hpText.fontSize * 1.2f)
                    : _textHeight;
                _leftPad = EnemyHudReworkPlugin.TextWidthIn(_text, _rect, _healthRect);
            }

            Rect barRect = _healthRect.rect;
            float localX = barRect.center.x;
            if (look.Tracked)
            {
                if (_healthFill != null)
                {
                    Rect fillRect = _healthFill.rect;
                    Vector3 fillRight = _healthFill.TransformPoint(
                        new Vector3(fillRect.xMax, fillRect.center.y, 0f));
                    localX = _healthRect.InverseTransformPoint(fillRight).x;
                }
                else
                {
                    float hp = Mathf.Max(0f, boss.GetHealth());
                    float max = Mathf.Max(1f, boss.GetMaxHealth());
                    localX = Mathf.Lerp(barRect.xMin, barRect.xMax, Mathf.Clamp01(hp / max));
                }
                // Never let the number run past the bar's left end.
                localX = Mathf.Max(localX, barRect.xMin + _leftPad);
            }

            float localY = hpShown
                ? barRect.yMin - _hpHeight * 0.55f - 2f - (_hpHeight + _textHeight) * 0.5f
                : barRect.yMin - _textHeight * 0.55f - 2f;

            Vector2 pivot = look.Tracked ? new Vector2(1f, 0.5f) : new Vector2(0.5f, 0.5f);
            if (_rect.pivot != pivot) _rect.pivot = pivot;
            TextAlignmentOptions align = look.Tracked ? TextAlignmentOptions.Right : TextAlignmentOptions.Center;
            if (_text.alignment != align) _text.alignment = align;
            _rect.position = _healthRect.TransformPoint(new Vector3(localX, localY, 0f));
        }
    }
}
