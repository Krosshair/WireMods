using System.Collections;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    // Bubble bar: the protective bubble (the Staff of Protection's shield,
    // or any shield status effect) shown as a bar in eitr purple, with the
    // gray damage trail of your own stamina bar.
    //  In the world: a bar above the health bar of players and creatures,
    //  built like the stagger bar; the name moves up while it shows.
    //  Your HUD: a copy of your eitr bar running alongside your health bar
    //  on its right, same length, no number; the forsaken power moves over.
    // A bubble's state only exists on the machine that owns the character,
    // so the owner publishes it into the character's network data when it
    // changes (bubble cast, hit, ended). Nothing runs per frame for it.
    public sealed partial class EnemyHudReworkPlugin
    {
        private ConfigEntry<bool> _bubbleWorld, _bubbleHud;
        private bool BubbleWorldOn => _bubbleWorld.Value;
        private bool BubbleHudOn => _bubbleHud.Value;

        private HudBubbleBar _hudBar;
        internal HudBubbleBar HudBar => _hudBar ?? (_hudBar = new HudBubbleBar(this, () => BubbleHudOn));

        private static readonly int BubbleMaxKey = "wire.enemyhud.bubble.max".GetStableHashCode();
        private static readonly int BubbleDamageKey = "wire.enemyhud.bubble.dmg".GetStableHashCode();
        // When the bubble runs out by time, in the world's shared clock
        // (milliseconds; 0 = no time limit). A bubble only exists on the
        // machine that owns the character: if that changes hands, or the
        // owner doesn't have this mod, nobody may ever say it ended, so
        // every bar also ends itself at this time.
        private static readonly int BubbleUntilKey = "wire.enemyhud.bubble.until".GetStableHashCode();

        private static long WorldMillis()
        {
            return ZNet.instance != null ? (long)(ZNet.instance.GetTimeSeconds() * 1000.0) : 0L;
        }
        // Your HUD's eitr bar and the gray trail behind it.
        private static readonly Color BubbleColor = new Color(1f, 0.2941177f, 0.9387633f, 1f);
        private static readonly Color BubbleTrail = new Color(0.5f, 0.5f, 0.5f, 1f);
        // A bubble on something hostile to you (a fuling shaman's, which the
        // game draws in blue): the game's UI blue. Decided by who it
        // protects, the same friend-or-foe check the health bar uses, not by
        // where the bubble came from.
        private static readonly Color BubbleColorFoe = new Color(0.3759732f, 0.659875f, 0.8970588f, 1f);
        // How long a broken bubble's empty bar stays, like the stagger bar's
        // one second after it empties.
        internal const float BubblePopLinger = 1f;

        private sealed class BubbleUi
        {
            public GameObject Root;
            public RectTransform Rect;
            public GuiBar Fast, Slow;
            public Image Frame;
            public Color FrameOriginal;
        }

        private void BindBubbleConfig(string section)
        {
            _bubbleWorld = Bind(section, "Bubble bar on nameplates", true,
                "A bar above the health bar of anyone inside a protective bubble (Staff of Protection, fuling shamans), showing how much it can still take. Purple on friendlies, blue on enemies. Other players need Enemy HUD for theirs to show.",
                null, null);
            _bubbleHud = Bind(section, "Bubble bar on your HUD", true,
                "A bar right of your own health bar while you're inside a bubble. The forsaken power moves over to make room.",
                null, null);
            // 0.8.4 test builds had one "Bubble bars" choice for both.
            string both;
            if (TakeOrphan(O2, "Bubble bars", out both) && both != null)
            {
                both = both.Trim();
                _bubbleWorld.Value = both == "Both" || both == "Nameplates";
                _bubbleHud.Value = both == "Both" || both == "Hud";
            }
            _bubbleWorld.SettingChanged += (s, e) => { foreach (var st in _states.Values) st.Shield.BubbleSeen = false; };
            _bubbleHud.SettingChanged += (s, e) => HudBar.Refresh();
        }

        // ---- Owner side: publish on events ----

        private static readonly AccessTools.FieldRef<SE_Shield, float> ShieldTotal =
            AccessTools.FieldRefAccess<SE_Shield, float>("m_totalAbsorbDamage");
        private static readonly AccessTools.FieldRef<SE_Shield, float> ShieldDamage =
            AccessTools.FieldRefAccess<SE_Shield, float>("m_damage");
        private static readonly AccessTools.FieldRef<StatusEffect, Character> SeOwner =
            AccessTools.FieldRefAccess<StatusEffect, Character>("m_character");

        internal void OnShieldChanged(SE_Shield se, bool ended)
        {
            Character c = se != null ? SeOwner(se) : null;
            if (c == null) return;
            // Broken (not run out of time): it stays published as an empty
            // bar for a second, like a stagger bar that emptied, and every
            // bar ends itself at that time.
            bool popped = ended && ShieldTotal(se) > 0f && ShieldDamage(se) > ShieldTotal(se);
            float total = ended && !popped ? 0f : ShieldTotal(se);
            float damage = ended && !popped ? 0f : ShieldDamage(se);
            long until = popped ? WorldMillis() + (long)(BubblePopLinger * 1000f)
                : ended || se.m_ttl <= 0f ? 0L
                : WorldMillis() + (long)(Mathf.Max(0f, se.m_ttl - se.GetDuration()) * 1000f);

            ZNetView view = c.GetComponent<ZNetView>();
            // Always shared, whatever your own settings: other players with
            // the mod need it for their bars.
            if (view != null && view.IsValid() && view.IsOwner())
            {
                ZDO zdo = view.GetZDO();
                SetShared(zdo, BubbleMaxKey, total);
                SetShared(zdo, BubbleDamageKey, damage);
                SetShared(zdo, BubbleUntilKey, until);
            }

            // One line when a bubble starts or ends (not on hits), to trace it.
            if (ended || damage == 0f)
                Logger.LogInfo("Bubble " + (popped ? "popped " : total > 0f ? "on " : "off ") + c.m_name + (view != null && view.IsOwner() ? "" : " (not owner)"));
            InvalidatePredictions();
            if (ReferenceEquals(c, Player.m_localPlayer))
                HudBar.Set(total, damage, popped);
        }

        // A creature's network data is saved with the world, but its status
        // effects are not: after a reload the bubble is gone while the saved
        // values would still say it's there. When a character starts and
        // this machine owns it, clear them if it has no bubble.
        internal void OnCharacterStart(Character c)
        {
            if (c == null) return;
            ZNetView view = c.GetComponent<ZNetView>();
            if (view == null || !view.IsValid() || !view.IsOwner()) return;
            ZDO zdo = view.GetZDO();
            DropOldCriticalCounter(zdo);
            ResyncStatus(c, zdo);
            DropRanks(zdo);
            // A player's armor is known right away: share it.
            if (c.IsPlayer()) OnResistancesMayChange(c);
            if (zdo.GetFloat(BubbleMaxKey) <= 0f)
            {
                // An ended bubble leaves zeros behind; nothing needs them
                // saved, so they go (an absent value reads as zero too).
                zdo.RemoveFloat(BubbleMaxKey);
                zdo.RemoveFloat(BubbleDamageKey);
                zdo.RemoveLong(BubbleUntilKey);
                return;
            }
            SE_Shield shield = FindShield(c);
            if (shield != null) { OnShieldChanged(shield, false); return; }
            zdo.Set(BubbleMaxKey, 0f);
            zdo.Set(BubbleDamageKey, 0f);
            zdo.Set(BubbleUntilKey, 0L);
        }

        // On login a creature can start before this machine owns it, so the
        // check above skips it; run it again the moment this machine becomes
        // its owner.
        private static readonly int PlayerPrefabHash = "Player".GetStableHashCode();
        internal void OnOwnerChanged(ZDO zdo)
        {
            if (zdo == null || !zdo.IsOwner() || ZNetScene.instance == null)
                return;
            // Player effects can be active before any HUD ZDO key exists.
            // Check the cheap prefab hash before the existing key-based
            // early exit, otherwise acquiring ownership may never publish
            // those effects until the next status change.
            if (zdo.GetPrefab() != PlayerPrefabHash &&
                zdo.GetFloat(BubbleMaxKey) <= 0f && zdo.GetInt(StatusKey) == 0 &&
                zdo.GetInt(RanksKey) == 0 &&
                zdo.GetInt(OtherKeys[0]) == 0 && zdo.GetInt(OtherKeys[1]) == 0 &&
                zdo.GetInt(OtherKeys[2]) == 0 && zdo.GetInt(OtherKeys[3]) == 0)
                return;
            ZNetView view = ZNetScene.instance.FindInstance(zdo);
            Character c = view != null ? view.GetComponent<Character>() : null;
            if (c != null) OnCharacterStart(c);
        }

        private static SE_Shield FindShield(Character c)
        {
            SEMan se = c != null ? c.GetSEMan() : null;
            if (se == null) return null;
            foreach (StatusEffect e in se.GetStatusEffects())
                if (e is SE_Shield s) return s;
            return null;
        }

        // Your HUD after spawning (login, respawn): only what the new
        // character really has.
        internal void OnLocalSpawned(Player p)
        {
            SE_Shield shield = FindShield(p);
            if (shield != null) { OnShieldChanged(shield, false); return; }
            HudBar.Clear();
        }

        // Whether a character is inside a bubble right now, as far as its
        // network data says. A bubble swallows a whole hit.
        private static bool HasBubble(ZDO zdo)
        {
            float max = zdo != null ? GetShared(zdo, BubbleMaxKey) : 0f;
            if (max <= 0f || GetShared(zdo, BubbleDamageKey) > max) return false;
            long until = GetShared(zdo, BubbleUntilKey, 0L);
            return until <= 0L || WorldMillis() <= until;
        }

        // ---- In the world ----

        private Vector2 NameBase(EnemyUiState state)
        {
            return state.Name.NameOriginalPosition + Vector2.up * state.Shield.BubbleLift;
        }

        // Per HUD this reads one number from the creature's network data
        // (the same kind of read the game does for its health every frame);
        // the bar is only touched when the bubble actually changed.
        private void UpdateWorldBubble(EnemyUiState state, bool isEnemy)
        {
            if (state.Kind == HudKind.Boss || state.Character == null || state.Bar.HealthRect == null) return;
            // Nothing while the nameplate is hidden: its bars only start
            // once it shows, and they would measure themselves wrong.
            if (state.Gui == null || !state.Gui.activeInHierarchy) return;
            if (!BubbleWorldOn)
            {
                state.Shield.TurnOff();
                return;
            }
            if (state.BubbleView == null) state.BubbleView = state.Character.GetComponent<ZNetView>();
            ZDO zdo = state.BubbleView != null && state.BubbleView.IsValid() ? state.BubbleView.GetZDO() : null;
            if (zdo == null) return;
            state.Shield.Read(zdo, isEnemy, state.Bar.HealthOriginalPosition, _staggerVerticalOffset.Value);
        }

        private static void SetBarColor(GuiBar bar, Color color)
        {
            Image img = bar != null && bar.m_bar != null ? bar.m_bar.GetComponent<Image>() : null;
            if (img != null) img.color = color;
        }

        // One nameplate's bubble bar.
        private sealed class ShieldParts
        {
            public BubbleUi Bubble;
            public float BubbleLift;
            public uint BubbleRevision = uint.MaxValue; // MaxValue: read again
            public float BubbleMax;
            public float BubbleDamage;
            public bool BubbleFoe;
            public bool BubbleSeen;
            public bool BubbleTimed;
            public long BubbleUntil;
            public float BubbleFlashStart = -1f;
            public float BubbleFlashShown;

            internal void Create(RectTransform healthRect, Vector3 healthScale)
            {
                Bubble = Build(healthRect, healthScale);
            }

            // Turned off: hide what shows.
            internal void TurnOff()
            {
                if (Bubble != null && Bubble.Root.activeSelf)
                {
                    EndFlash();
                    Bubble.Root.SetActive(false);
                }
                BubbleLift = 0f;
                BubbleSeen = false;
            }

            internal void Remove()
            {
                if (Bubble?.Root != null) UnityEngine.Object.Destroy(Bubble.Root);
                Bubble = null;
                BubbleLift = 0f;
                BubbleFlashStart = -1f;
            }

            internal void Read(ZDO zdo, bool isEnemy, Vector2 healthPosition, float lift)
            {
                // The network data's change counter is one number: the bubble
                // values are only read again when it moved, when friend or foe
                // changed, or or once a timed bubble's end time has passed.
                if (BubbleFlashStart >= 0f) UpdateFlash();
                uint revision = SharedRevision(zdo);
                if (BubbleSeen && revision == BubbleRevision && isEnemy == BubbleFoe &&
                    !(BubbleTimed && WorldMillis() > BubbleUntil)) return;
                BubbleRevision = revision;
                float max = GetShared(zdo, BubbleMaxKey);
                long until = max > 0f ? GetShared(zdo, BubbleUntilKey, 0L) : 0L;
                if (until > 0L && WorldMillis() > until) max = 0f; // ran out of time
                BubbleTimed = until > 0L && max > 0f;
                BubbleUntil = until;
                float damage = max > 0f ? GetShared(zdo, BubbleDamageKey) : 0f;
                if (BubbleSeen && max == BubbleMax && damage == BubbleDamage &&
                    isEnemy == BubbleFoe) return;
                // Popped: it had something left and now has nothing.
                bool popped = BubbleSeen && max > 0f && damage > max &&
                    BubbleMax > 0f && BubbleDamage <= BubbleMax;
                BubbleSeen = true;
                BubbleFoe = isEnemy;
                BubbleMax = max;
                BubbleDamage = damage;

                if (max <= 0f)
                {
                    EndFlash();
                    if (Bubble != null && Bubble.Root.activeSelf) Bubble.Root.SetActive(false);
                    BubbleLift = 0f;
                    return;
                }
                float value = Mathf.Clamp01((max - damage) / max);
                if (Bubble == null) return;

                BubbleUi b = Bubble;
                SetBarColor(b.Fast, isEnemy ? BubbleColorFoe : BubbleColor);
                Vector2 pos = healthPosition + Vector2.up * lift;
                if (b.Rect.anchoredPosition != pos) b.Rect.anchoredPosition = pos;
                if (!b.Root.activeSelf) b.Root.SetActive(true);
                b.Fast.SetValue(value);
                if (b.Slow != null) b.Slow.SetValue(value);
                BubbleLift = lift;
                if (popped)
                {
                    BubbleFlashStart = Time.time;
                    UpdateFlash();
                }
            }

            private void UpdateFlash()
            {
                BubbleUi b = Bubble;
                float duration = GetPlayerStaggerFlashDuration();
                float t = duration > 0f ? (Time.time - BubbleFlashStart) / duration : 1f;
                float alpha = VanillaFlash(t);
                if (b != null) BlendFrame(b.Frame, b.FrameOriginal, alpha, ref BubbleFlashShown);
                if (alpha <= 0f) BubbleFlashStart = -1f;
            }

            private void EndFlash()
            {
                if (BubbleFlashStart < 0f) return;
                BubbleFlashStart = -1f;
                if (Bubble != null) BlendFrame(Bubble.Frame, Bubble.FrameOriginal, 0f, ref BubbleFlashShown);
            }

            private static BubbleUi Build(RectTransform healthRect, Vector3 healthScale)
            {
                if (healthRect == null) return null;
                GameObject root = UnityEngine.Object.Instantiate(healthRect.gameObject, healthRect.parent, false);
                root.name = "WireBubble";
                foreach (TMP_Text t in root.GetComponentsInChildren<TMP_Text>(true)) UnityEngine.Object.DestroyImmediate(t.gameObject);

                var b = new BubbleUi { Root = root, Rect = (RectTransform)root.transform };
                b.Rect.localScale = healthScale;
                Transform fast = root.transform.Find("health_fast");
                Transform slow = root.transform.Find("health_slow");
                Transform friendly = root.transform.Find("health_fast_friendly");
                if (friendly != null) friendly.gameObject.SetActive(false);
                b.Fast = fast != null ? fast.GetComponent<GuiBar>() : null;
                b.Slow = slow != null ? slow.GetComponent<GuiBar>() : null;
                if (b.Fast == null) { UnityEngine.Object.Destroy(root); return null; }
                if (!b.Fast.gameObject.activeSelf) b.Fast.gameObject.SetActive(true);
                b.Fast.SetColor(BubbleColor);
                if (b.Slow != null) SetBarColor(b.Slow, BubbleTrail);
                b.Frame = Child(b.Rect, "darken");
                EnemyHudReworkPlugin.Capture(b.Frame, out b.FrameOriginal);
                root.SetActive(false);
                return b;
            }
        }
    }

    internal static class BubblePatches
    {
        private static EnemyHudReworkPlugin P => EnemyHudReworkPlugin.Instance;

        [HarmonyPatch(typeof(Hud), "Awake")]
        private static class HudAwake
        {
            [HarmonyPriority(Priority.First)]
            private static void Postfix(Hud __instance)
            {
                if (P != null) P.HudBar.Build(__instance);
            }
        }

        [HarmonyPatch(typeof(Hud), "SetHealthBarSize")]
        private static class HealthSize
        {
            private static void Postfix(Hud __instance) { if (P != null && __instance.m_healthBarRoot != null) P.HudBar.SetLength(__instance.m_healthBarRoot.rect.width); }
        }

        [HarmonyPatch(typeof(ZDO), nameof(ZDO.SetOwnerInternal))]
        private static class OwnerChanged { private static void Postfix(ZDO __instance) { P?.OnOwnerChanged(__instance); } }

        [HarmonyPatch(typeof(Character), "Start")]
        private static class CharacterStart { private static void Postfix(Character __instance) { P?.OnCharacterStart(__instance); } }

        [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
        private static class Spawned
        {
            private static void Postfix(Player __instance)
            {
                if (P != null && ReferenceEquals(__instance, Player.m_localPlayer)) P.OnLocalSpawned(__instance);
            }
        }

        [HarmonyPatch(typeof(SE_Shield), nameof(SE_Shield.SetLevel))]
        private static class ShieldSet { private static void Postfix(SE_Shield __instance) { P?.OnShieldChanged(__instance, false); } }

        [HarmonyPatch(typeof(SE_Shield), nameof(SE_Shield.OnDamaged))]
        private static class ShieldHit { private static void Postfix(SE_Shield __instance) { P?.OnShieldChanged(__instance, false); } }

        [HarmonyPatch(typeof(StatusEffect), nameof(StatusEffect.Stop))]
        private static class ShieldEnd
        {
            private static void Postfix(StatusEffect __instance)
            {
                if (__instance is SE_Shield shield) P?.OnShieldChanged(shield, true);
            }
        }
    }
}
