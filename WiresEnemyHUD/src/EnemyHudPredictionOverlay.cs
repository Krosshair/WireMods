using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        // One nameplate's prediction overlays, and what they were worked out from.
        private sealed class HitPredictionUi
        {
            public Image HealthOverlay;
            public RectTransform HealthBar;
            public Image StaggerGhost;
            public Image BubbleOverlay;
            public RectTransform BubbleBar;
            public bool BubbleShown;
            public float BubbleMax, BubbleTaken;
            public RectTransform StaggerBar;
            public int Version = -1;
            public float Stagger = -2f, Health = -1f, MaxHealth = -1f;
            public bool Alerted, Bubbled;
            public uint Revision;
            public ZNetView View;
            public bool Staggering, Enemy, HealthShown, StaggerShown;
            public float Fade;

            // Shows or hides the overlays. True while the stagger one shows.
            internal bool ApplyFade()
            {
                SetAlpha(HealthOverlay, HealthShown ? Fade : 0f);
                SetAlpha(StaggerGhost, StaggerShown ? Fade : 0f);
                SetAlpha(BubbleOverlay, BubbleShown ? Fade : 0f);
                return StaggerShown && Fade > 0f;
            }

            // High contrast: the damage trail (the health bar's slow fill), picture
            // included. Otherwise the bar's fill at half brightness.
            internal static Color ColorFor(RectTransform healthRect, GuiBar bar, Color fallback, bool highContrast, out Image look)
            {
                look = null;
                if (highContrast)
                {
                    GuiBar slow = healthRect.Find("health_slow")?.GetComponent<GuiBar>();
                    look = slow != null && slow.m_bar != null ? slow.m_bar.GetComponent<Image>() : null;
                    return look != null ? look.color : new Color(1f, 0.8482759f, 0f, 1f);
                }
                Image fill = bar != null && bar.m_bar != null ? bar.m_bar.GetComponent<Image>() : null;
                Color b = fill != null ? fill.color : fallback;
                return new Color(b.r * 0.5f, b.g * 0.5f, b.b * 0.5f, 1f);
            }

            private static void SetAlpha(Image img, float alpha)
            {
                if (img == null) return;
                if (alpha <= 0f) { Hide(img); return; }
                Color c = img.color;
                if (c.a != alpha) { c.a = alpha; img.color = c; }
                if (!img.gameObject.activeSelf) img.gameObject.SetActive(true);
            }

            private static void Hide(Image img)
            {
                if (img != null && img.gameObject.activeSelf) img.gameObject.SetActive(false);
            }

            // A prediction segment between two fractions of the bar.
            // onTop: drawn over the fill (health); otherwise behind it (stagger).
            internal static void Place(ref Image img, ref RectTransform bar, Transform track,
                float from, float to, bool onTop, Color color, Image look)
            {
                if (bar == null)
                {
                    GuiBar gb = track.GetComponent<GuiBar>();
                    bar = gb != null ? gb.m_bar : null;
                    if (bar == null && track.childCount > 0) bar = track.GetChild(0) as RectTransform;
                    if (bar == null) return;
                }
                Image barImage = look != null ? look : bar.GetComponent<Image>();
                if (img == null)
                {
                    GameObject go = new GameObject(onTop ? "WireHitPrediction" : "WireStaggerPrediction",
                        typeof(RectTransform), typeof(Image));
                    RectTransform r = (RectTransform)go.transform;
                    r.SetParent(track, false);
                    if (onTop) r.SetAsLastSibling(); else r.SetSiblingIndex(bar.GetSiblingIndex());
                    r.pivot = new Vector2(0f, 0.5f);
                    img = go.GetComponent<Image>();
                    img.raycastTarget = false;
                }
                // Same sprite, slicing and material as the bar it copies.
                if (barImage != null)
                {
                    if (img.sprite != barImage.sprite) img.sprite = barImage.sprite;
                    if (img.type != barImage.type) img.type = barImage.type;
                    if (img.material != barImage.material) img.material = barImage.material;
                    img.pixelsPerUnitMultiplier = barImage.pixelsPerUnitMultiplier;
                }
                RectTransform rt = img.rectTransform;
                Vector2 aMin = new Vector2(from, 0.5f), aMax = new Vector2(to, 0.5f);
                if (rt.anchorMin != aMin) rt.anchorMin = aMin;
                if (rt.anchorMax != aMax) rt.anchorMax = aMax;
                Vector2 size = new Vector2(0f, bar.sizeDelta.y);
                if (rt.sizeDelta != size) rt.sizeDelta = size;
                if (rt.anchoredPosition != Vector2.zero) rt.anchoredPosition = Vector2.zero;
                // Over the health fill, behind the stagger fill. The fade sets
                // the opacity afterwards.
                Color c = new Color(color.r, color.g, color.b, img.color.a);
                if (img.color != c) img.color = c;
            }
        }
    }
}
