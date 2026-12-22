using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        private struct Tints
        {
            private readonly Color[] _weak;
            private readonly Color _resist, _immune;
            internal Tints(Color[] weak, Color resist, Color immune) { _weak = weak; _resist = resist; _immune = immune; }
            internal Color Of(int kind, int rank) { return rank > 0 ? _weak[kind] : rank == Immune ? _immune : _resist; }
        }

        // One nameplate's damage type icons: built, placed, flashed.
        private sealed class DamageIcons
        {
            public RectTransform Root;
            public Image[] Slots = new Image[DamageKinds];
            public Image[] Fills = new Image[DamageKinds];
            public int[] Kind = new int[DamageKinds];
            public bool[] Show = new bool[DamageKinds];
            public float[] FlashStart = { -1f, -1f, -1f, -1f, -1f, -1f, -1f, -1f, -1f, -1f };
            public bool Flashing;
            public uint RanksRevision = uint.MaxValue; public int Ranks = -1;
            public bool KindsReady;
            public bool Dirty = true;
            public int LastKey = -1;

            internal static DamageIcons Create(Transform nameplate)
            {
                var ui = new DamageIcons();
                GameObject root = new GameObject("WireWeaknessIcons", typeof(RectTransform));
                ui.Root = (RectTransform)root.transform;
                ui.Root.SetParent(nameplate, false);
                ui.Root.anchorMin = ui.Root.anchorMax = new Vector2(0.5f, 0.5f);
                ui.Root.pivot = new Vector2(0.5f, 0.5f);
                ui.Root.sizeDelta = Vector2.zero;
                for (int i = 0; i < DamageKinds; i++)
                {
                    GameObject go = new GameObject("Damage_" + DamageArt.Asset[i], typeof(RectTransform), typeof(Image));
                    RectTransform r = (RectTransform)go.transform;
                    r.SetParent(ui.Root, false);
                    r.anchorMin = r.anchorMax = new Vector2(0.5f, 0.5f);
                    r.pivot = new Vector2(0.5f, 0.5f);
                    Image img = go.GetComponent<Image>();
                    img.raycastTarget = false;
                    img.color = Color.black;
                    GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
                    RectTransform fr = (RectTransform)fill.transform;
                    fr.SetParent(r, false);
                    fr.anchorMin = fr.anchorMax = fr.pivot = new Vector2(0.5f, 0.5f);
                    Image fimg = fill.GetComponent<Image>();
                    fimg.raycastTarget = false;
                    go.SetActive(false);
                    ui.Slots[i] = img;
                    ui.Fills[i] = fimg;
                }
                root.SetActive(false);
                return ui;
            }

            internal void Hide()
            {
                if (Root.gameObject.activeSelf) Root.gameObject.SetActive(false);
            }

            internal void Destroy()
            {
                if (Root != null) UnityEngine.Object.Destroy(Root.gameObject);
            }

            // Toggle only on change, so the canvas isn't rebuilt every frame.
            internal void ApplyShown()
            {
                for (int i = 0; i < DamageKinds; i++)
                {
                    GameObject go = Slots[i].gameObject;
                    if (go.activeSelf != Show[i]) go.SetActive(Show[i]);
                }
            }

            // The outline fades with the icon, so faint icons stay faint. A
            // silhouette is the outlined shape in one flat color, no inner fill.
            internal bool Place(int kind, float x, float y, float size, float fillRatio, Color color, Color outline,
                bool silhouette, Sprite game, Color gameColor, int shape)
            {
                Image img = Slots[kind], f = Fills[kind];
                if (game != null)
                {
                    // The game's picture as it is: no outline, own colors for
                    // weaknesses, the resistance color over resistances.
                    if (img.sprite != game) img.sprite = game;
                    if (!img.preserveAspect) img.preserveAspect = true;
                    if (f.enabled) f.enabled = false;
                    Vector2 gsz = new Vector2(size, size), gpos = new Vector2(x, y);
                    RectTransform gr = img.rectTransform;
                    if (gr.sizeDelta != gsz) gr.sizeDelta = gsz;
                    if (gr.anchoredPosition != gpos) gr.anchoredPosition = gpos;
                    Color gc = gameColor;
                    if (img.color != gc) img.color = gc;
                    return true;
                }
                if (img.preserveAspect) img.preserveAspect = false;
                Sprite back = DamageArt.Back[shape], fill = DamageArt.Fill[shape];
                if (back == null || fill == null) return false;
                if (img.sprite != back) img.sprite = back;
                if (f.sprite != fill) f.sprite = fill;
                RectTransform r = img.rectTransform;
                Vector2 sz = new Vector2(size, size), pos = new Vector2(x, y);
                if (r.sizeDelta != sz) r.sizeDelta = sz;
                if (r.anchoredPosition != pos) r.anchoredPosition = pos;
                Vector2 fsz = sz * fillRatio;
                if (f.rectTransform.sizeDelta != fsz) f.rectTransform.sizeDelta = fsz;
                if (silhouette)
                {
                    if (img.color != color) img.color = color;
                    if (f.enabled) f.enabled = false;
                    return true;
                }
                if (!f.enabled) f.enabled = true;
                outline.a *= color.a;
                if (img.color != outline) img.color = outline;
                if (f.color != color) f.color = color;
                return true;
            }

            // Starts a flash on the shown icons of the hit types. True when
            // nothing was flashing before.
            internal bool Hit(int mask, float now)
            {
                bool started = false;
                    for (int k = 0; k < DamageKinds; k++)
                    {
                        if ((mask & (1 << k)) == 0 || !Show[k] || Kind[k] == 0) continue;
                        FlashStart[k] = now;
                        if (!Flashing) { Flashing = true; started = true; }
                    }
                return started;
            }

            // One frame of the running flashes. False once they are all over.
            internal bool Flash(float now, float duration, bool game, Tints tints)
            {
                bool any = false;
                if (Root != null)
                {
                    for (int k = 0; k < DamageKinds; k++)
                    {
                        if (FlashStart[k] < 0f) continue;
                        float a = duration > 0f ? VanillaFlash((now - FlashStart[k]) / duration) : 0f;
                        Image slot = Slots[k], fill = Fills[k];
                        if (a <= 0f || slot == null)
                        {
                            FlashStart[k] = -1f;
                            if (slot != null) slot.rectTransform.localScale = Vector3.one;
                            Dirty = true; // colors back to normal on the next layout
                            continue;
                        }
                        any = true;
                        bool weak = Kind[k] > 0;
                        Color tint = tints.Of(k, Kind[k]);
                        // Weakness: the whole icon flashes white, outline
                        // included, like the bars' frame flash. Resistance
                        // and immunity: it goes darker. Same curve as the
                        // game's flashes.
                        if (game)
                        {
                            Color b = weak ? Color.white : tint;
                            slot.color = weak ? b : Color.Lerp(b, new Color(0f, 0f, 0f, b.a), a * 0.7f);
                        }
                        else
                        {
                            Color outline = new Color(0f, 0f, 0f, tint.a);
                            slot.color = weak ? Color.Lerp(outline, new Color(1f, 1f, 1f, tint.a), a) : outline;
                            if (fill != null)
                                fill.color = Color.Lerp(tint, weak ? new Color(1f, 1f, 1f, tint.a) : new Color(0f, 0f, 0f, tint.a), a * (weak ? 0.85f : 0.7f));
                        }
                        slot.rectTransform.localScale = Vector3.one * (1f + (weak ? 0.25f : -0.15f) * a);
                    }
                }
                if (!any) Flashing = false;
                return any;
            }
        }
    }
}
