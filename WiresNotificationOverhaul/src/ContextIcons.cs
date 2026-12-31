using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace WiresNotificationOverhaul
{
    // Preserve incoming icons. Add an icon only when the message or the
    // action behind it names the item or station, or for Resting.
    // No new textures or notification-frame work.
    internal static class ContextIcons
    {
        internal static Sprite Choose(
            string raw, string localized, string compact, Sprite provided)
        {
            if (provided != null)
                return provided;

            string token = raw ?? "";
            string message = compact ?? localized ?? "";

            // CheckUsable emits these synchronously. The station patch
            // provides the *specific* workbench/forge/cauldron sprite.
            if (token == "$msg_stationneedroof" ||
                token == "$msg_stationtooexposed" ||
                token == "$msg_needfire" ||
                string.Equals(message, "Requires roof", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(message, "Requires shelter", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(message, "Requires nearby fire", StringComparison.OrdinalIgnoreCase))
                return ContextIconCapture.CurrentStationIcon;

            // The fish comes from the actual FishingFloat.Catch event.
            // Do not show a generic fishing rod for every catch.
            Sprite caught;
            if (ContextIconCapture.TryTakeFishIcon(token, localized, out caught))
                return caught;

            // Vanilla already uses the sleeping/resting Zzz sprite.
            // This is the specific status icon previously requested.
            if (token.IndexOf("$se_rested_start", StringComparison.Ordinal) >= 0 ||
                token.IndexOf("$se_resting", StringComparison.Ordinal) >= 0 ||
                message.StartsWith("Rested", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(message, "Resting", StringComparison.OrdinalIgnoreCase))
                return RestingIcon();

            // "Added Wood", "You don't have any Coal": the named item.
            Sprite named = ItemIcon(token);
            if (named != null)
                return named;

            // "You are out of Arrows" names an ammo type: show the weapon.
            if (token.StartsWith("$msg_outof $ammo_", StringComparison.Ordinal) &&
                Player.m_localPlayer != null)
            {
                ItemDrop.ItemData weapon = Player.m_localPlayer.GetCurrentWeapon();
                if (weapon != null)
                    return weapon.GetIcon();
            }

            // Eating, fuelling and smelter messages; otherwise no icon.
            return ContextIconCapture.Subject;
        }

        private static readonly Regex ItemToken =
            new Regex(@"\$item_\w+", RegexOptions.Compiled);
        private static readonly Dictionary<string, Sprite> Items =
            new Dictionary<string, Sprite>();
        private static ObjectDB _itemsFrom;

        private static Sprite ItemIcon(string raw)
        {
            Match match = ItemToken.Match(raw);
            ObjectDB db = ObjectDB.instance;
            if (!match.Success || db == null)
                return null;
            // Listed once per loaded world.
            if (_itemsFrom != db)
            {
                _itemsFrom = db;
                Items.Clear();
                foreach (GameObject prefab in db.m_items)
                {
                    ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
                    var shared = drop != null ? drop.m_itemData?.m_shared : null;
                    if (shared?.m_icons != null && shared.m_icons.Length > 0 &&
                        !Items.ContainsKey(shared.m_name))
                        Items.Add(shared.m_name, shared.m_icons[0]);
                }
            }
            return Items.TryGetValue(match.Value, out Sprite icon) ? icon : null;
        }

        private static Sprite RestingIcon()
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null)
                return null;
            StatusEffect effect =
                db.GetStatusEffect("Resting".GetStableHashCode());
            if (effect == null)
                effect = db.GetStatusEffect("Rested".GetStableHashCode());
            return effect != null ? effect.m_icon : null;
        }
    }
}
