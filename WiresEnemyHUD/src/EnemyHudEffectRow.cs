using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        // One nameplate's effect icons, right of its health bar.
        internal sealed class EffectUi
        {
            public RectTransform Root;
            public readonly Image[] Icons = new Image[MaxOtherEffects];
            public readonly int[] Hashes = new int[MaxOtherEffects];
            public uint Revision = uint.MaxValue; public int Layout = -1;

            private static readonly Dictionary<int, Sprite> EffectIcons = new Dictionary<int, Sprite>();

            internal void TurnOff()
            {
                if (Root != null && Root.gameObject.activeSelf) Root.gameObject.SetActive(false);
                Revision = uint.MaxValue;
                Layout = -1;
            }

            // Takes the effects from the network data. True when the icons
            // have to be laid out again.
            internal bool Read(ZDO zdo, int layout, Transform nameplate)
            {
                // The creature's network data changes all the time in a fight
                // (health, every damage tick of an effect): lay the icons out
                // again only when the effects themselves or the layout changed.
                bool same = Layout == layout;
                bool any = false;
                for (int i = 0; i < MaxOtherEffects; i++)
                {
                    int h = GetSharedInt(zdo, OtherKeys[i]);
                    if (h != 0) any = true;
                    if (Hashes[i] != h) { Hashes[i] = h; same = false; }
                }
                if (same && (Root != null || !any)) return false;
                Layout = layout;
                if (Root == null)
                {
                    if (!any) return false; // nothing to show, nothing built
                    GameObject go = new GameObject("WireOtherEffects", typeof(RectTransform));
                    Root = (RectTransform)go.transform;
                    Root.SetParent(nameplate, false);
                    Root.anchorMin = Root.anchorMax = Root.pivot = new Vector2(0.5f, 0.5f);
                    Root.sizeDelta = Vector2.zero;
                }
                if (Root.gameObject.activeSelf != any) Root.gameObject.SetActive(any);
                if (!any) return false;
                return true;
            }

            internal void Draw(ZDO zdo, RectTransform healthRect, RectTransform starShape, bool boss)
            {
                // Right of the bar, from its right end outward, the same size
                // and spacing as the effects on the left.
                RectTransform hr = healthRect;
                Root.position = hr.TransformPoint(new Vector3(hr.rect.xMax, hr.rect.center.y, 0f));
                RectTransform star = starShape;
                float size = star != null ? star.rect.height : 15f;
                if (boss) size = Mathf.Max(size, hr.rect.height * 1.6f);
                float step = size + 2f;
                int n = 0;
                for (int i = 0; i < MaxOtherEffects; i++)
                {
                    int h = GetSharedInt(zdo, OtherKeys[i]);
                    Sprite icon = h != 0 ? EffectIcon(h) : null;
                    Image img = Icons[i];
                    if (icon != null && img == null)
                    {
                        GameObject g = new GameObject("Effect", typeof(RectTransform), typeof(Image));
                        g.transform.SetParent(Root, false);
                        img = Icons[i] = g.GetComponent<Image>();
                        img.raycastTarget = false;
                        img.preserveAspect = true;
                        RectTransform r = img.rectTransform;
                        r.anchorMin = r.anchorMax = r.pivot = new Vector2(0.5f, 0.5f);
                    }
                    if (img == null) continue;
                    bool on = icon != null;
                    if (img.gameObject.activeSelf != on) img.gameObject.SetActive(on);
                    if (!on) continue;
                    img.sprite = icon;
                    img.rectTransform.sizeDelta = new Vector2(size, size);
                    img.rectTransform.anchoredPosition = new Vector2(3f + size * 0.5f + n * step, 0f);
                    n++;
                }
            }

            private static Sprite EffectIcon(int hash)
            {
                Sprite s;
                if (EffectIcons.TryGetValue(hash, out s)) return s;
                StatusEffect def = ObjectDB.instance != null ? ObjectDB.instance.GetStatusEffect(hash) : null;
                s = def != null ? def.m_icon : null;
                if (def != null) EffectIcons[hash] = s; // unknown ones are tried again later
                return s;
            }
        }
    }
}
