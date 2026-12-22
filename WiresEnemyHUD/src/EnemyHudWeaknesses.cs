using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    // Damage-type icons: one shape per damage type, in the level star's
    // own shading, tinted in game like the stars are.
    //  Enemies: in the star row at the right end of the health bar, three
    //  per row, right to left: weaknesses in color, then (optionally)
    //  faint gray resistances. Immunities are left out.
    //  Bosses: weaknesses left of the name, resistances right of it.
    // Values come from the creature's real damage modifiers.
    public sealed partial class EnemyHudReworkPlugin
    {
        private enum IconShow
        {
            [System.ComponentModel.Description("Weaknesses and resistances")] Both,
            [System.ComponentModel.Description("Weaknesses only")] WeaknessesOnly,
            [System.ComponentModel.Description("Resistances only")] ResistancesOnly,
            [System.ComponentModel.Description("Off")] Off
        }

        private ConfigEntry<IconShow> _enemyIconShow, _bossIconShow;
        private ConfigEntry<bool> _playerIcons;
        private static bool ShowsWeak(IconShow s) { return s == IconShow.Both || s == IconShow.WeaknessesOnly; }
        private static bool ShowsResist(IconShow s) { return s == IconShow.Both || s == IconShow.ResistancesOnly; }
        private static IconShow ToIconShow(bool weak, bool resist)
        {
            return weak && resist ? IconShow.Both : weak ? IconShow.WeaknessesOnly : resist ? IconShow.ResistancesOnly : IconShow.Off;
        }
        // Your weapon in hand: Highlight makes the icons for the damage
        // types it deals a little bigger and brighter; Limited shows only
        // those.
        private enum WeaponFocus { Off, Highlight, Limited }
        private ConfigEntry<WeaponFocus> _limitedMode;
        private bool LimitedOn => _limitedMode != null && _limitedMode.Value == WeaponFocus.Limited;
        private bool HighlightOn => _limitedMode != null && _limitedMode.Value == WeaponFocus.Highlight;
        private bool Highlighted(int kind) => HighlightOn && (_limitedNow & (1 << kind)) != 0;
        private const float HighlightSize = 1.1f;
        private static Color Brighter(Color c)
        {
            Color b = Color.Lerp(c, Color.white, 0.3f);
            b.a = Mathf.Min(1f, c.a * 1.25f);
            return b;
        }

        private ConfigEntry<bool> _dynamicMode;

        // Limited mode: which damage types the weapon in hand (plus its
        // ammo) can deal. Worked out only when equipment changes; a type you
        // switch away from stays shown for a second, then a single timer
        // drops it.
        private ConfigEntry<float> _limitedDelay;
        private int _limitedNow;
        private int _limitedShown;
        // Called from equipment events of the local player.
        internal void OnLocalEquipmentChanged()
        {
            if (_limitedMode == null || _limitedMode.Value == WeaponFocus.Off) return;
            int now = WeaponInHand.Mask(Player.m_localPlayer);
            if (now == _limitedNow) return;
            _limitedNow = now;
            if (HighlightOn)
            {
                // Highlighting follows the weapon right away.
                _limitedShown = now;
                MarkAllWeaknessDirty();
                return;
            }
            float delay = _limitedDelay != null ? _limitedDelay.Value : 0f;
            int shown = delay > 0f ? _limitedShown | now : now;
            CancelInvoke(nameof(ExpireLimited));
            if ((shown & ~now) != 0)
                Invoke(nameof(ExpireLimited), delay);
            if (shown != _limitedShown)
            {
                _limitedShown = shown;
                MarkAllWeaknessDirty();
            }
        }

        private void ExpireLimited()
        {
            int now = WeaponInHand.Mask(Player.m_localPlayer);
            _limitedNow = now;
            if (_limitedShown == now) return;
            _limitedShown = now;
            MarkAllWeaknessDirty();
        }

        private void OnLimitedModeChanged()
        {
            CancelInvoke(nameof(ExpireLimited));
            _limitedNow = _limitedShown = WeaponInHand.Mask(Player.m_localPlayer);
            MarkAllWeaknessDirty();
        }

        private bool KindAllowed(int kind)
        {
            return !LimitedOn || (_limitedShown & (1 << kind)) != 0;
        }

        private void MarkAllWeaknessDirty()
        {
            foreach (EnemyUiState state in _states.Values)
                if (state.Weakness != null) state.Weakness.Dirty = true;
            if (_debugBossState != null && _debugBossState.Weakness != null)
                _debugBossState.Weakness.Dirty = true;
        }

        private ConfigEntry<int> _iconsPerRow;
        private ConfigEntry<float> _iconScale;
        private ConfigEntry<float> _bossIconHeight;
        private ConfigEntry<float> _bossIconSpacing;

        private enum DamageKind { Blunt, Slash, Pierce, Fire, Frost, Lightning, Poison, Spirit, Pickaxe, Chop }
        private const int DamageKinds = 10;
        // How strongly a creature reacts to a damage type: 3 very weak, 2 weak,
        // 1 slightly weak, 0 normal, -1 slightly resistant, -2 resistant,
        // -3 very resistant, -4 immune. Only sorting uses the steps; the
        // look is just weak, resistant or immune.
        private const int Immune = -4;
        // Placed in this order, first nearest the bar's end (or the boss
        // name): most extreme weakness first, immunities last.
        private static readonly int[] WeakOrder = { 3, 2, 1 };
        private static readonly int[] ResistOrder = { -1, -2, -3, -4 };
        private static readonly int[] EnemyOrder = { 3, 2, 1, -1, -2, -3, -4 };

        // ---- Hit response ----
        // When a creature takes a hit of a type it's weak to, that icon
        // flashes bright and swells; one it resists or is immune to dims and
        // shrinks. Sent by whoever runs the creature as one small message
        // (types in the hit), shown by everyone with the mod. Runs only
        // while an icon is flashing.
        private ConfigEntry<bool> _hitResponse;
        private const string TypeHitRpc = "WireEnemyHUD_TypeHit";
        private readonly List<EnemyUiState> _flashingIcons = new List<EnemyUiState>();

        internal void SendTypeHit(Character c, int mask)
        {
            // Only types the creature is weak or resistant to make an icon
            // react; a hit on a tame or HUD-less creature never shows any.
            if (c == null || c.IsTamed() || c.m_hideHud) return;
            HitData.DamageModifiers mods = c.GetDamageModifiers();
            for (int k = 0; k < DamageKinds; k++)
                if ((mask & (1 << k)) != 0 && Classify(Modifier(mods, (DamageKind)k)) == 0)
                    mask &= ~(1 << k);
            if (mask == 0) return;

            ZNetView view = CharacterView(c);
            if (view == null || !view.IsValid()) return;
            if (SyncOn && ZRoutedRpc.instance != null)
                ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, TypeHitRpc, view.GetZDO().m_uid, mask);
            else
                OnTypeHitRpc(view.GetZDO().m_uid, mask); // Sync info off: only here
        }

        internal void OnTypeHitRpc(ZDOID id, int mask)
        {
            if (!_hitResponse.Value || ZNetScene.instance == null) return;
            GameObject go = ZNetScene.instance.FindInstance(id);
            Character c = go != null ? go.GetComponent<Character>() : null;
            EnemyUiState state;
            if (c == null || !_states.TryGetValue(c, out state)) return;
            DamageIcons ui = state.Weakness;
            if (ui == null || ui.Root == null || !ui.Root.gameObject.activeInHierarchy) return;
            if (ui.Hit(mask, Time.time)) _flashingIcons.Add(state);
        }

        private void UpdateIconFlashes()
        {
            if (_flashingIcons.Count == 0) return;
            float now = Time.time;
            float duration = GetPlayerStaggerFlashDuration();
            bool game = _iconStyle.Value == IconStyle.GameIcons;
            var tints = new Tints(_tintOf, _resistTint, _immuneTint);
            for (int s = _flashingIcons.Count - 1; s >= 0; s--)
            {
                EnemyUiState state = _flashingIcons[s];
                DamageIcons ui = state.Weakness;
                if (ui == null || !ui.Flash(now, duration, game, tints))
                    _flashingIcons.RemoveAt(s);
            }
        }

        private enum ImmunityShow
        {
            [System.ComponentModel.Description("Off")] Off,
            [System.ComponentModel.Description("Notable only")] Notable,
            [System.ComponentModel.Description("All")] All
        }

        private ConfigEntry<ImmunityShow> _immunityShow;

        // Chop and pickaxe immunity is nearly everything, spirit immunity
        // everything that isn't undead: "Notable" leaves those three out,
        // "All" is all of them.
        private bool ImmunityShown(int kind)
        {
            ImmunityShow s = _immunityShow.Value;
            if (s == ImmunityShow.Off) return false;
            if (s == ImmunityShow.All) return true;
            return kind != (int)DamageKind.Chop && kind != (int)DamageKind.Pickaxe && kind != (int)DamageKind.Spirit;
        }

        private bool RankShown(int rank, int kind, IconShow show)
        {
            if (rank > 0) return ShowsWeak(show);
            if (rank == Immune) return ImmunityShown(kind);
            return rank < 0 && ShowsResist(show);
        }

        // Tints, multiplied over the gray shapes (as the game tints stars).
        private static readonly Color[] DamageTint =
        {
            new Color32(232, 232, 232, 255), // blunt: physical, near white
            new Color32(232, 232, 232, 255), // slash: physical, near white
            new Color32(232, 232, 232, 255), // pierce: physical, near white
            new Color32(255, 140, 40, 255),  // fire: orange
            new Color32(80, 155, 255, 255),  // frost: blue
            new Color32(165, 225, 255, 255), // lightning: pale sky blue (slanted rhombus)
            new Color32(120, 210, 70, 255),  // poison: green
            new Color32(90, 255, 200, 255),  // spirit: aqua green
            new Color32(80, 68, 98, 255),    // pickaxe: very dark violet gray
            new Color32(80, 68, 98, 255)     // chop: same as pickaxe, axe head pointing right
        };
        // Resistances: a darker take on vanilla's resisted-hit gray, at 60%:
        // readable, but quieter than the colored weaknesses.
        private static readonly Color ResistTint = new Color32(124, 124, 124, 153); // gray, 60% opacity
        // Capital height of the boss name font, and icon size relative to it.
        private const float BossCapHeight = 0.7f;
        private const float BossIconToCap = 0.8f;

        // ---- Modifiers ----
        private static int Classify(HitData.DamageModifier m)
        {
            switch (m)
            {
                case HitData.DamageModifier.VeryWeak: return 3;
                case HitData.DamageModifier.Weak: return 2;
                case HitData.DamageModifier.SlightlyWeak: return 1;
                case HitData.DamageModifier.SlightlyResistant: return -1;
                case HitData.DamageModifier.Resistant: return -2;
                case HitData.DamageModifier.VeryResistant: return -3;
                case HitData.DamageModifier.Immune:
                case HitData.DamageModifier.Ignore: return Immune;
                default: return 0;
            }
        }

        private static HitData.DamageModifier Modifier(HitData.DamageModifiers m, DamageKind kind)
        {
            switch (kind)
            {
                case DamageKind.Blunt: return m.m_blunt;
                case DamageKind.Slash: return m.m_slash;
                case DamageKind.Pierce: return m.m_pierce;
                case DamageKind.Fire: return m.m_fire;
                case DamageKind.Frost: return m.m_frost;
                case DamageKind.Lightning: return m.m_lightning;
                case DamageKind.Poison: return m.m_poison;
                case DamageKind.Spirit: return m.m_spirit;
                case DamageKind.Pickaxe: return m.m_pickaxe;
                default: return m.m_chop;
            }
        }

        // ---- UI ----
        private void SetupWeaknessIcons(EnemyUiState state)
        {
            if (state.Gui == null || state.Weakness != null ||
                (state.Kind != HudKind.Boss ? state.Bar.HealthRect == null : state.Name.NameText == null))
                return;
            state.Weakness = DamageIcons.Create(state.Gui.transform);
        }

        // A creature's modifiers don't change on their own: read once.
        private static void RefreshWeaknessKinds(DamageIcons ui, Character character)
        {
            if (ui.KindsReady) return;
            ui.KindsReady = true;
            ReadKinds(ui, character);
        }

        // Laid out only when something changes: the icons are children of
        // the HUD, so they follow it on their own. Changes are config edits,
        // limited mode equipment changes, the star row moving, and the
        // enemy turning friendly or hostile.
        private void UpdateWeaknessIcons(EnemyUiState state, bool isEnemy)
        {
            DamageIcons ui = state.Weakness;
            if (ui == null || ui.Root == null) return;
            int key = state.Kind == HudKind.Boss
                ? (state.Name.NameText != null && state.Name.NameText.gameObject.activeInHierarchy ? 1 : 0)
                : (isEnemy ? 1 : 0);
            if (!ui.Dirty && key == ui.LastKey) return;
            ui.LastKey = key;
            ui.Dirty = false;
            if (state.Kind == HudKind.Boss) UpdateBossWeaknessIcons(state, ui);
            else UpdateEnemyWeaknessIcons(state, ui, isEnemy);
        }

        private void UpdateEnemyWeaknessIcons(EnemyUiState state, DamageIcons ui, bool isEnemy)
        {
            RectTransform star = state.Stars.StarShape();
            bool player = state.Kind == HudKind.Player;
            IconShow mode = _enemyIconShow.Value;
            // Players show theirs friend or foe; creatures only as enemies.
            if ((mode == IconShow.Off && _immunityShow.Value == ImmunityShow.Off) ||
                (player ? !_playerIcons.Value : !isEnemy) || state.Character == null ||
                (!player && state.Character.IsTamed()) || star == null ||
                (_dynamicMode.Value && !LookedAtRecently(state.Character)))
            {
                ui.Hide();
                return;
            }
            DamageArt.Load();
            RefreshWeaknessKinds(ui, state.Character);

            // Exactly the star's construction: outline box, inner fill box
            // and spacing, read from the HUD's own star.
            if (!ui.Root.gameObject.activeSelf) ui.Root.gameObject.SetActive(true);
            float rootScale = Mathf.Max(0.0001f, ui.Root.lossyScale.y);
            float size = star.rect.height * star.lossyScale.y / rootScale * _iconScale.Value;
            float fillRatio = 12f / 15f;
            if (star.childCount > 0)
            {
                RectTransform inner = star.GetChild(0) as RectTransform;
                if (inner != null && star.rect.height > 0.01f) fillRatio = inner.rect.height / star.rect.height;
            }
            float step = size * 16f / 15f;

            // The star row, right end of the health bar.
            RectTransform hr = state.Bar.HealthRect;
            Vector3 barRight = hr.TransformPoint(new Vector3(hr.rect.xMax, hr.rect.center.y, 0f));
            Vector3 starCenter = star.TransformPoint(star.rect.center);
            ui.Root.position = new Vector3(barRight.x, starCenter.y, ui.Root.position.z);
            float right = -size * 0.5f;

            // Right to left, a few per row, then the next row below. Read
            // left to right: immune, very resistant ... very weak, so the
            // strongest weakness sits at the bar's end and immunities last.
            bool[] show = ui.Show;
            for (int i = 0; i < DamageKinds; i++) show[i] = false;
            int n = 0;
            foreach (int want in EnemyOrder)
            {
                for (int i = 0; i < DamageKinds; i++)
                {
                    // Limited mode is for your own fights: players show all.
                    if (ui.Kind[i] != want || (!player && !KindAllowed(i)) || !RankShown(want, i, mode)) continue;
                    int perRow = Mathf.Max(1, _iconsPerRow.Value);
                    float x = right - (n % perRow) * step;
                    float y = -(n / perRow) * step;
                    Color tint = IconTint(i, want);
                    bool hl = Highlighted(i);
                    show[i] = Place(ui, i, x, y, hl ? size * HighlightSize : size, fillRatio, hl ? Brighter(tint) : tint, Color.black, false);
                    if (show[i]) n++;
                }
            }
            ui.ApplyShown();
        }

        // Bosses have no star row: one line through the name, weaknesses
        // to its left (outward from the name), resistances
        // to its right, standing on the name's baseline. Icon size follows
    // the name's capital letters.
        private void UpdateBossWeaknessIcons(EnemyUiState state, DamageIcons ui)
        {
            TMP_Text name = state.Name.NameText;
            if ((_bossIconShow.Value == IconShow.Off && _immunityShow.Value == ImmunityShow.Off) || name == null || state.Character == null ||
                !name.gameObject.activeInHierarchy)
            {
                ui.Hide();
                return;
            }
            Bounds b = name.textBounds;
            if (b.size.x <= 0.01f)
            {
                ui.Hide();
                ui.Dirty = true; // text not laid out yet, try next frame
                return;
            }
            DamageArt.Load();
            RefreshWeaknessKinds(ui, state.Character);
            if (!ui.Root.gameObject.activeSelf) ui.Root.gameObject.SetActive(true);

            RectTransform nr = name.rectTransform;
            float sx = nr.lossyScale.x / Mathf.Max(0.0001f, ui.Root.lossyScale.x);
            float sy = nr.lossyScale.y / Mathf.Max(0.0001f, ui.Root.lossyScale.y);
            float capHeight = name.fontSize * BossCapHeight;
            // Icons stand on the name's baseline, like the letters do.
            float baseline = name.textInfo != null && name.textInfo.lineCount > 0
                ? name.textInfo.lineInfo[0].baseline : b.min.y;
            Vector3 foot = nr.TransformPoint(new Vector3(b.center.x, baseline, 0f));
            ui.Root.position = new Vector3(foot.x, foot.y, ui.Root.position.z);

            float size = capHeight * BossIconToCap * sy * _iconScale.Value;
            float step = size * 16f / 15f;
            // Spacing pushes both sides outward, mirrored.
            float edge = b.extents.x * sx + size * 0.5f + size * 0.6f + _bossIconSpacing.Value;
            float iconY = size * 0.5f + _bossIconHeight.Value;

            bool[] show = ui.Show;
            for (int i = 0; i < DamageKinds; i++) show[i] = false;
            int left = 0, right = 0;
            // Weaknesses left of the name, resistances and immunities right
            // of it, mildest next to the name, immunities outermost.
            IconShow mode = _bossIconShow.Value;
            for (int side = 0; side < 2; side++)
            {
                foreach (int want in side == 0 ? WeakOrder : ResistOrder)
                {
                    for (int i = 0; i < DamageKinds; i++)
                    {
                        if (ui.Kind[i] != want || !KindAllowed(i) || !RankShown(want, i, mode)) continue;
                        float x = want > 0 ? -(edge + left * step) : edge + right * step;
                        Color tint = IconTint(i, want);
                        bool hl = Highlighted(i);
                        show[i] = Place(ui, i, x, iconY, hl ? size * HighlightSize : size, 12f / 15f, hl ? Brighter(tint) : tint, Color.black, false);
                        if (!show[i]) continue;
                        if (want > 0) left++; else right++;
                    }
                }
            }
            ui.ApplyShown();
        }

        // Settles which picture and colors this icon gets, then puts it there.
        private bool Place(DamageIcons ui, int kind, float x, float y, float size, float fillRatio, Color color, Color outline, bool silhouette)
        {
            Sprite game = _iconStyle.Value == IconStyle.GameIcons ? DamageArt.FindGameIcon(kind) : null;
            Color gameColor = Color.white;
            if (game != null)
            {
                if (ui.Kind[kind] <= 0) gameColor = ui.Kind[kind] == Immune ? _immuneTint : _resistTint;
                if (Highlighted(kind)) gameColor = Brighter(gameColor);
            }
            return ui.Place(kind, x, y, size, fillRatio, color, outline, silhouette, game, gameColor, _shapeOf[kind]);
        }

        private Color IconTint(int kind, int rank)
        {
            return new Tints(_tintOf, _resistTint, _immuneTint).Of(kind, rank);
        }

        private static void DestroyWeaknessIcons(EnemyUiState state)
        {
            if (state.Weakness == null) return;
            state.Weakness.Destroy();
            state.Weakness = null;
        }
    }

    // Equipment events that can change what the local player can deal.
    internal static class LimitedModePatches
    {
        private static void Notify(object who)
        {
            if (EnemyHudReworkPlugin.Instance != null && who != null && ReferenceEquals(who, Player.m_localPlayer))
            {
                EnemyHudReworkPlugin.Instance.OnLocalEquipmentChanged();
                EnemyHudReworkPlugin.Instance.InvalidatePredictions();
            }
        }

        [HarmonyLib.HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem), new[] { typeof(ItemDrop.ItemData), typeof(bool) })]
        private static class Equip { private static void Postfix(Humanoid __instance) { Notify(__instance); } }

        [HarmonyLib.HarmonyPatch(typeof(Humanoid), nameof(Humanoid.UnequipItem), new[] { typeof(ItemDrop.ItemData), typeof(bool) })]
        private static class Unequip { private static void Postfix(Humanoid __instance) { Notify(__instance); } }

        [HarmonyLib.HarmonyPatch(typeof(Humanoid), nameof(Humanoid.HideHandItems))]
        private static class Hide { private static void Postfix(Humanoid __instance) { Notify(__instance); } }

        [HarmonyLib.HarmonyPatch(typeof(Humanoid), "ShowHandItems")]
        private static class Show { private static void Postfix(Humanoid __instance) { Notify(__instance); } }

        [HarmonyLib.HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
        private static class Spawned { private static void Postfix(Player __instance) { Notify(__instance); } }

        // Running out of ammo removes it from the inventory.
        [HarmonyLib.HarmonyPatch(typeof(Inventory), "Changed")]
        private static class InventoryChanged
        {
            private static void Postfix(Inventory __instance)
            {
                Player local = Player.m_localPlayer;
                if (local != null && ReferenceEquals(local.GetInventory(), __instance))
                    Notify(local);
            }
        }
    }
}
