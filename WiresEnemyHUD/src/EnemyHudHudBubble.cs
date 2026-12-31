using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    // Your own bubble bar, right of your health bar. It keeps everything it
    // needs itself; the plugin only tells it what your bubble is doing.
    internal sealed class HudBubbleBar
    {
        private readonly MonoBehaviour _host; // runs the fade and the pop
        private readonly Func<bool> _enabled;

        internal HudBubbleBar(MonoBehaviour host, Func<bool> enabled)
        {
            _host = host;
            _enabled = enabled;
        }

        // Your bubble changed: what it can take in all, and has taken.
        internal void Set(float total, float damage, bool popped)
        {
            _hudBubbleTotal = total;
            _hudBubbleDamage = damage;
            if (popped) StartHudBubblePop();
            else StopHudBubblePop();
            Refresh();
        }

        internal void Clear()
        {
            StopHudBubblePop();
            _hudBubbleTotal = 0f;
            _hudBubbleDamage = 0f;
            Refresh();
        }

        private RectTransform _hudBubble;
        private CanvasGroup _hudBubbleGroup;
        private GuiBar _hudBubbleFast, _hudBubbleSlow;
        private RectTransform _gpRoot;
        private Vector2 _gpBase;
        private float _gpShift;
        private float _hudBubbleTotal, _hudBubbleDamage;
        private float _hudBubbleAlpha;
        private Coroutine _hudBubbleFade, _hudBubblePop;
        private Image _hudBubbleFrame;
        private Color _hudBubbleFrameOriginal;
        private const float HudBubbleGap = 8f;
        private const float HudBubbleFadeTime = 0.25f;

        // Built when the HUD is created, before Smooth UI looks at the health
        // panel, so Smooth UI's health fading includes it on its own.
        // It is a copy of your eitr bar (its own shading, purple fill and
        // gray trail, made for this thickness), turned and stretched to run
        // alongside your health bar: same length, same direction, so the
        // same share of each bar means the same share of what is left.
        internal void Build(Hud hud)
        {
            if (hud == null || hud.m_healthBarRoot == null || hud.m_healthPanel == null ||
                hud.m_eitrBarFast == null) return;
            RectTransform health = hud.m_healthBarRoot;
            Transform eitr = hud.m_eitrBarFast.transform.parent;
            if (eitr == null) return;

            GameObject root = UnityEngine.Object.Instantiate(eitr.gameObject, health.parent, false);
            root.name = "HealthBubble";
            foreach (TMP_Text t in root.GetComponentsInChildren<TMP_Text>(true)) UnityEngine.Object.DestroyImmediate(t.gameObject);

            RectTransform rect = (RectTransform)root.transform;
            float length = health.rect.width;
            float healthThick = health.rect.height;
            float thick = ((RectTransform)eitr).rect.height;
            if (thick <= 0f) thick = healthThick * 0.5f;
            rect.anchorMin = health.anchorMin;
            rect.anchorMax = health.anchorMax;
            rect.pivot = health.pivot;
            rect.localRotation = health.localRotation;
            rect.localScale = health.localScale;
            rect.sizeDelta = new Vector2(length, thick);
            // Right of the health bar: across its thickness, whatever way the
            // bar is turned.
            Vector2 across = -(Vector2)(health.localRotation * Vector3.up);
            float shift = healthThick * 0.5f + HudBubbleGap + thick * 0.5f;
            rect.anchoredPosition = health.anchoredPosition + across * shift;

            _bubbleNotches.Clear();
            foreach (GuiBar bar in root.GetComponentsInChildren<GuiBar>(true))
            {
                if (bar.name.ToLowerInvariant().Contains("slow")) _hudBubbleSlow = bar;
                else _hudBubbleFast = bar;
                PrepareBubbleFill(bar);
            }
            // The gray trail waits and drains like your health bar's yellow one
            // (the eitr bar's own starts sooner and runs twice as fast).
            if (_hudBubbleSlow != null && hud.m_healthBarSlow != null)
            {
                _hudBubbleSlow.m_smoothDrain = hud.m_healthBarSlow.m_smoothDrain;
                _hudBubbleSlow.m_smoothFill = hud.m_healthBarSlow.m_smoothFill;
                _hudBubbleSlow.m_smoothSpeed = hud.m_healthBarSlow.m_smoothSpeed;
                _hudBubbleSlow.m_changeDelay = hud.m_healthBarSlow.m_changeDelay;
            }
            _hudBubbleLength = -1f;
            _hudBubble = rect;
            SetLength(length);

            _hudBubbleFrame = EnemyHudReworkPlugin.Child(rect, "darken");
            EnemyHudReworkPlugin.Capture(_hudBubbleFrame, out _hudBubbleFrameOriginal);

            _hudBubbleGroup = root.AddComponent<CanvasGroup>();
            _hudBubbleGroup.alpha = 0f;
            _hudBubbleGroup.interactable = false;
            _hudBubbleGroup.blocksRaycasts = false;
            _hudBubble = rect;
            _hudBubbleAlpha = 0f;
            root.SetActive(false);

            _gpRoot = hud.m_gpRoot;
            _gpBase = _gpRoot != null ? _gpRoot.anchoredPosition : Vector2.zero;
            _gpShift = HudBubbleGap + thick;
            _hudBubbleTotal = 0f;
            _hudBubbleDamage = 0f;
        }

        // The game sizes your health bar from your max health; the bubble
        // bar follows it exactly. Only does anything when the size changes.
        private float _hudBubbleLength = -1f;

        internal void SetLength(float size)
        {
            if (_hudBubble == null || size <= 0f || size == _hudBubbleLength) return;
            _hudBubbleLength = size;
            _hudBubble.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, size);
            FitBubbleFill(_hudBubbleFast);
            FitBubbleFill(_hudBubbleSlow);
        }

        // The fills follow the bar's length right away: the same share of a
        // longer bar is a longer fill. Set on the fill itself too, so it is
        // right even before the bar has updated itself.
        // The fill's texture is a small tile with a dark one-pixel column on
        // each side, repeated along the bar: on your health bar that makes a
        // notch every 25 health. On the bubble that would mark health, not
        // bubble, so the fill uses the same texture without those columns
        // (seamless), and the notch column is placed by itself at each
        // quarter of the bubble: three notches, none at the very ends.
        private static readonly float[] BubbleQuarters = { 0.25f, 0.5f, 0.75f };
        private readonly System.Collections.Generic.List<RectTransform> _bubbleNotches =
            new System.Collections.Generic.List<RectTransform>();

        private void PrepareBubbleFill(GuiBar bar)
        {
            Image img = bar != null && bar.m_bar != null ? bar.m_bar.GetComponent<Image>() : null;
            if (img == null || img.sprite == null || img.sprite.texture == null) return;
            Sprite s = img.sprite;
            Rect r = s.textureRect;
            if (r.width < 4f) return;
            Sprite plain = Sprite.Create(s.texture, new Rect(r.x + 1f, r.y, r.width - 2f, r.height),
                new Vector2(0.5f, 0.5f), s.pixelsPerUnit, 0, SpriteMeshType.FullRect);
            plain.hideFlags = HideFlags.HideAndDontSave;
            img.sprite = plain;
            // The notch is that dark column, read from the middle of its
            // pixel only: a one pixel wide picture would be smoothed into
            // its bright neighbours and come out faint.
            Texture tex = s.texture;
            Rect notchUv = new Rect((r.x + 0.5f) / tex.width, r.y / tex.height,
                0.0001f, r.height / tex.height);

            // Notches only show on the filled part: the fill clips them.
            // A stencil mask, because the rectangle kind (RectMask2D) clips
            // away everything on a turned bar, and this one is turned.
            if (bar.m_bar.GetComponent<Mask>() == null) bar.m_bar.gameObject.AddComponent<Mask>().showMaskGraphic = true;
            // One pixel of the texture, measured on the bar itself (its
            // thickness is the texture's height), the same as on your health
            // bar.
            float texel = bar.m_bar.rect.height > 0f ? bar.m_bar.rect.height / r.height : 1f;
            for (int i = 0; i < BubbleQuarters.Length; i++)
            {
                GameObject go = new GameObject("HealthBubbleNotch", typeof(RectTransform), typeof(RawImage));
                RectTransform nr = (RectTransform)go.transform;
                nr.SetParent(bar.m_bar, false);
                nr.anchorMin = new Vector2(0f, 0f);
                nr.anchorMax = new Vector2(0f, 1f);
                nr.pivot = new Vector2(0.5f, 0.5f);
                nr.sizeDelta = new Vector2(texel * 2f, 0f); // the two columns where tiles meet
                RawImage ni = go.GetComponent<RawImage>();
                ni.texture = tex;
                ni.uvRect = notchUv;
                ni.material = img.material;
                ni.color = img.color;
                ni.raycastTarget = false;
                _bubbleNotches.Add(nr);
            }
        }

        private void FitBubbleFill(GuiBar bar)
        {
            if (bar == null || bar.m_bar == null || _hudBubbleLength <= 0f) return;
            bar.SetWidth(_hudBubbleLength);
            bar.m_bar.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, _hudBubbleLength * bar.GetSmoothValue());
            for (int i = 0; i < _bubbleNotches.Count; i++)
            {
                RectTransform nr = _bubbleNotches[i];
                if (nr == null || nr.parent != bar.m_bar) continue;
                Vector2 pos = new Vector2(_hudBubbleLength * BubbleQuarters[i % BubbleQuarters.Length], 0f);
                if (nr.anchoredPosition != pos) nr.anchoredPosition = pos;
            }
        }

        internal void Refresh()
        {
            if (_hudBubble == null) return;
            bool show = _enabled() && _hudBubbleTotal > 0f;
            if (show)
            {
                float value = Mathf.Clamp01((_hudBubbleTotal - _hudBubbleDamage) / _hudBubbleTotal);
                if (!_hudBubble.gameObject.activeSelf) _hudBubble.gameObject.SetActive(true);
                // A bar that only just started measures itself; make sure it
                // uses the full length.
                FitBubbleFill(_hudBubbleFast);
                FitBubbleFill(_hudBubbleSlow);
                if (_hudBubbleFast != null) _hudBubbleFast.SetValue(value);
                if (_hudBubbleSlow != null) _hudBubbleSlow.SetValue(value);
            }
            float target = show ? 1f : 0f;
            // The forsaken power just moves, no sliding: over when the bar
            // appears, back once it has faded out.
            if (show) SetGpShifted(true);
            if (_hudBubbleAlpha == target) return;
            if (_hudBubbleFade != null) _host.StopCoroutine(_hudBubbleFade);
            _hudBubbleFade = _host.StartCoroutine(FadeHudBubble(target));
        }

        // Runs only while fading in or out.
        private IEnumerator FadeHudBubble(float target)
        {
            while (_hudBubble != null && _hudBubbleAlpha != target)
            {
                _hudBubbleAlpha = Mathf.MoveTowards(_hudBubbleAlpha, target, Time.unscaledDeltaTime / HudBubbleFadeTime);
                ApplyHudBubbleAlpha();
                yield return null;
            }
            if (_hudBubble != null && target <= 0f)
            {
                _hudBubble.gameObject.SetActive(false);
                SetGpShifted(false);
            }
            _hudBubbleFade = null;
        }

        // Your bubble broke: the empty bar flashes like your stagger bar,
        // stays a second, then goes.
        private void StartHudBubblePop()
        {
            StopHudBubblePop();
            if (_hudBubble != null && _enabled()) _hudBubblePop = _host.StartCoroutine(HudBubblePop());
            else { _hudBubbleTotal = 0f; _hudBubbleDamage = 0f; }
        }

        private void StopHudBubblePop()
        {
            if (_hudBubblePop != null) _host.StopCoroutine(_hudBubblePop);
            _hudBubblePop = null;
            if (_hudBubbleFrame != null && _hudBubbleFrame.color != _hudBubbleFrameOriginal) _hudBubbleFrame.color = _hudBubbleFrameOriginal;
        }

        // Runs only for that one second.
        private IEnumerator HudBubblePop()
        {
            float start = Time.time;
            float duration = EnemyHudReworkPlugin.GetPlayerStaggerFlashDuration();
            while (Time.time - start < EnemyHudReworkPlugin.BubblePopLinger)
            {
                float t = duration > 0f ? (Time.time - start) / duration : 1f;
                if (_hudBubbleFrame != null)
                {
                    Color c = Color.Lerp(_hudBubbleFrameOriginal, Color.white, EnemyHudReworkPlugin.VanillaFlash(t));
                    if (_hudBubbleFrame.color != c) _hudBubbleFrame.color = c;
                }
                yield return null;
            }
            if (_hudBubbleFrame != null) _hudBubbleFrame.color = _hudBubbleFrameOriginal;
            _hudBubblePop = null;
            _hudBubbleTotal = 0f;
            _hudBubbleDamage = 0f;
            Refresh();
        }

        private void ApplyHudBubbleAlpha()
        {
            float eased = _hudBubbleAlpha * _hudBubbleAlpha * (3f - 2f * _hudBubbleAlpha);
            if (_hudBubbleGroup != null) _hudBubbleGroup.alpha = eased;
        }

        private void SetGpShifted(bool shifted)
        {
            if (_gpRoot == null) return;
            Vector2 pos = _gpBase + (shifted ? Vector2.right * _gpShift : Vector2.zero);
            if (_gpRoot.anchoredPosition != pos) _gpRoot.anchoredPosition = pos;
        }
    }
}
