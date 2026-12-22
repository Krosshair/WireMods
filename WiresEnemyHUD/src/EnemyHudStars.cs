using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        private static void ApplyLevelStars(EnemyUiState state, Character character)
        {
            state.Stars.Apply(character, state.Gui, CountPastTwoStars, NumberFont(state));
        }

        private static void GuardLevelStars(EnemyUiState state)
        {
            state.Stars.Guard(state.Character, state.Gui, CountPastTwoStars, NumberFont(state));
        }

        private static bool CountPastTwoStars => Instance == null || Instance._starCount.Value;

        private static TMP_Text NumberFont(EnemyUiState state)
        {
            return state.Hp.HealthValueText != null ? state.Hp.HealthValueText : state.Name.NameText;
        }

        // One nameplate's level stars, and the row the damage icons line up
        // with.
        private sealed class StarRow
        {
            public RectTransform Level2;
            public RectTransform Level3;
            public Vector2 Level2Original;
            public Vector2 Level3Original;
                // Players have no star row: an invisible copy of a creature's
                // star stands in for it, so their icons line up the same way.
            public RectTransform IconRow;
            public Vector2 IconRowOriginal;
            public TMP_Text LevelNumber;
            public GameObject LevelSecondStar;
            public int StarLevel = -1;
            public GameObject[] OtherStars;
            public float LastStarY = float.NaN;

            // Moves the row when its height changes; says whether it did.
            internal bool MoveTo(float y)
            {
                if (LastStarY == y)
                    return false;
                LastStarY = y;
                Vector2 down = new Vector2(0f, y);
                if (Level2 != null) Level2.anchoredPosition = Level2Original + down;
                if (Level3 != null) Level3.anchoredPosition = Level3Original + down;
                if (IconRow != null) IconRow.anchoredPosition = IconRowOriginal + down;
                return true;
            }

            // The star's own image, which the damage icons are sized from.
            internal RectTransform StarShape()
            {
                RectTransform row = Level2 != null ? Level2 : IconRow;
                if (row == null) return null;
                Image img = row.GetComponent<Image>();
                if (img == null || img.sprite == null) img = row.GetComponentInChildren<Image>(true);
                return img != null ? img.rectTransform : null;
            }

            internal void Apply(Character character, GameObject gui, bool countPastTwo, TMP_Text font)
            {
                if (character == null) return;
                int level = character.GetLevel();
                StarLevel = level;
                if (!countPastTwo)
                {
                    // Off: exactly the game's own stars (none past two), and
                    // other mods' star rows are left alone.
                    if (Level2 != null && Level2.gameObject.activeSelf != (level == 2))
                        Level2.gameObject.SetActive(level == 2);
                    if (Level3 != null && Level3.gameObject.activeSelf != (level == 3))
                        Level3.gameObject.SetActive(level == 3);
                    if (LevelSecondStar != null && !LevelSecondStar.activeSelf)
                        LevelSecondStar.SetActive(true);
                    if (LevelNumber != null && LevelNumber.gameObject.activeSelf)
                        LevelNumber.gameObject.SetActive(false);
                    return;
                }
                // Other mods' own star rows (any "level_" object besides the
                // game's two) give way to ours; their pictures aren't touched.
                if (OtherStars == null && gui != null)
                {
                    var others = new List<GameObject>();
                    foreach (Transform t in gui.transform)
                        if (t.name.StartsWith("level_", StringComparison.Ordinal) &&
                            t != Level2 && t != Level3)
                            others.Add(t.gameObject);
                    OtherStars = others.ToArray();
                }
                if (OtherStars != null)
                    foreach (GameObject o in OtherStars)
                        if (o != null && o.activeSelf) o.SetActive(false);
                // Past two stars (level mods): the two-star row with its second
                // star swapped for the star count, in the stars' own yellow and
                // the HP numbers' font.
                bool high = level >= 4;
                if (Level2 != null && Level2.gameObject.activeSelf != (level == 2))
                    Level2.gameObject.SetActive(level == 2);
                bool three = level == 3 || high;
                if (Level3 != null && Level3.gameObject.activeSelf != three)
                    Level3.gameObject.SetActive(three);
                if (Level3 == null) return;
                if (high && LevelNumber == null) CreateLevelNumber(font);
                if (LevelSecondStar != null && LevelSecondStar.activeSelf == high)
                    LevelSecondStar.SetActive(!high);
                if (LevelNumber != null)
                {
                    if (LevelNumber.gameObject.activeSelf != high)
                        LevelNumber.gameObject.SetActive(high);
                    if (high) LevelNumber.text = (level - 1).ToString();
                }
            }

            // Runs after every other mod's nameplate update (ours is last): if
            // anything switched our stars around, they're put back. A few
            // reads; only acts when something actually changed them.
            internal void Guard(Character character, GameObject gui, bool countPastTwo, TMP_Text font)
            {
                int level = StarLevel;
                if (level < 1 || !countPastTwo) return;
                bool high = level >= 4;
                bool wrong =
                    (Level2 != null && Level2.gameObject.activeSelf != (level == 2)) ||
                    (Level3 != null && Level3.gameObject.activeSelf != (level == 3 || high)) ||
                    (LevelSecondStar != null && LevelSecondStar.activeSelf == high) ||
                    (LevelNumber != null && LevelNumber.gameObject.activeSelf != high);
                if (!wrong && OtherStars != null)
                    foreach (GameObject o in OtherStars)
                        if (o != null && o.activeSelf) { wrong = true; break; }
                if (wrong && character != null) Apply(character, gui, countPastTwo, font);
            }

            private static readonly Color StarYellow = new Color(1f, 0.8174443f, 0.3382353f, 1f);

            private void CreateLevelNumber(TMP_Text font)
            {
                Transform second = Level3.Find("star (1)");
                if (second == null || font == null) return;
                LevelSecondStar = second.gameObject;
                RectTransform starRect = (RectTransform)second;
                GameObject go = new GameObject("WireLevelNumber", typeof(RectTransform), typeof(TextMeshProUGUI));
                RectTransform r = (RectTransform)go.transform;
                r.SetParent(Level3, false);
                r.anchorMin = starRect.anchorMin;
                r.anchorMax = starRect.anchorMax;
                r.pivot = starRect.pivot;
                r.anchoredPosition = starRect.anchoredPosition;
                r.sizeDelta = starRect.sizeDelta;
                TMP_Text t = go.GetComponent<TMP_Text>();
                t.font = font.font;
                t.fontSharedMaterial = font.fontSharedMaterial;
                t.fontStyle = font.fontStyle;
                t.fontSize = starRect.sizeDelta.y;
                t.textWrappingMode = TextWrappingModes.NoWrap;
                t.overflowMode = TextOverflowModes.Overflow;
                t.alignment = TextAlignmentOptions.Center;
                t.color = StarYellow;
                t.raycastTarget = false;
                LevelNumber = t;
            }

            // Made once per player nameplate: the creature HUD's two-star row,
            // placed the same distance from the health bar, nothing drawn.
            internal void CreatePlayerRow(GameObject gui, RectTransform playerHealth, Vector2 playerHealthPosition)
            {
                if (Level2 != null || playerHealth == null || gui == null) return;
                EnemyHud hud = EnemyHud.instance;
                if (hud == null || hud.m_baseHud == null) return;
                RectTransform star = hud.m_baseHud.transform.Find("level_2") as RectTransform;
                RectTransform health = hud.m_baseHud.transform.Find("Health") as RectTransform;
                if (star == null || health == null) return;
                GameObject copy = UnityEngine.Object.Instantiate(star.gameObject, gui.transform, false);
                copy.name = "WireIconRow";
                foreach (Graphic g in copy.GetComponentsInChildren<Graphic>(true)) g.enabled = false;
                copy.SetActive(true);
                RectTransform r = (RectTransform)copy.transform;
                // The health bar hangs from the top of its nameplate and the
                // star row sits on the middle, and a player's nameplate is
                // shorter: measure both from the middle so the gap matches.
                Vector2 baseBar = FromMiddle(health, health.anchoredPosition);
                Vector2 playerBar = FromMiddle(playerHealth, playerHealthPosition);
                r.anchoredPosition = FromMiddle(star, star.anchoredPosition) - baseBar + playerBar -
                    FromMiddle(r, Vector2.zero);
                IconRow = r;
                IconRowOriginal = r.anchoredPosition;
                LastStarY = float.NaN;
            }

            // Where a child's anchored position puts it, measured from the
            // middle of its parent.
            private static Vector2 FromMiddle(RectTransform r, Vector2 anchored)
            {
                RectTransform parent = r.parent as RectTransform;
                if (parent == null) return anchored;
                Vector2 a = (r.anchorMin + r.anchorMax) * 0.5f - new Vector2(0.5f, 0.5f);
                return anchored + Vector2.Scale(a, parent.rect.size);
            }
        }
    }
}
