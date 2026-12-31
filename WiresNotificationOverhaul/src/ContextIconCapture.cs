using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace WiresNotificationOverhaul
{
    // Context is captured at the actual event source, not guessed from
    // nearby objects or translated UI strings.
    internal static class ContextIconCapture
    {
        [ThreadStatic] private static Sprite _stationIcon;

        private static Sprite _fishIcon;
        private static string _fishRaw;
        private static string _fishLocalized;
        private static float _fishCapturedAt;

        internal static Sprite CurrentStationIcon => _stationIcon;

        // The item or piece the running action is about (eating,
        // fuelling, loading a smelter), for the messages it shows.
        [ThreadStatic] private static Sprite _subject;

        internal static Sprite Subject => _subject;

        // What to call putting something in, while the game's method for it
        // runs: "Fueled", "Filled kiln" or "Loaded ballista" (Compact Mode, English).
        [ThreadStatic] private static string _deposit;

        internal static string Deposit => _deposit;

        private static readonly string[] PlainNames = { "kiln", "oven", "cooking station" };

        // The game says nothing when food goes into an oven or onto a cooking
        // station. Say it in the stack, the way it says "Added" for a smelter.
        [HarmonyPatch(typeof(CookingStation), "CookItem")]
        private static class FoodIn
        {
            [HarmonyPrefix]
            private static void Prefix(Humanoid user, ItemDrop.ItemData item, out int __state) =>
                __state = user != null && user == Player.m_localPlayer
                    ? user.GetInventory().CountItems(item.m_shared.m_name, -1, false) : 0;

            // Counted, because it also succeeds when it only explains why the
            // food does not belong there.
            [HarmonyPostfix]
            private static void Postfix(Humanoid user, ItemDrop.ItemData item, int __state)
            {
                if (__state > 0 && user.GetInventory().CountItems(item.m_shared.m_name, -1, false) < __state)
                    NotificationSystem.TryHandleMessage(MessageHud.instance,
                        MessageHud.MessageType.Center, "$msg_added " + item.m_shared.m_name,
                        0, null, false);
            }
        }

        [HarmonyPatch]
        private static class Deposits
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Fireplace), "Interact");
                yield return AccessTools.Method(typeof(Fireplace), "UseItem");
                yield return AccessTools.Method(typeof(Smelter), "OnAddFuel");
                yield return AccessTools.Method(typeof(Smelter), "OnAddOre");
                yield return AccessTools.Method(typeof(CookingStation), "OnAddFuelSwitch");
                yield return AccessTools.Method(typeof(CookingStation), "CookItem");
                yield return AccessTools.Method(typeof(ShieldGenerator), "OnAddFuel");
                yield return AccessTools.Method(typeof(Turret), "UseItem");
            }

            [HarmonyPrefix]
            private static void Prefix(MonoBehaviour __instance, MethodBase __originalMethod, out string __state)
            {
                __state = _deposit;
                // Ammunition loads the ballista, ore and food fill their station,
                // and the rest is fuel.
                bool ballista = __instance is Turret;
                if (!ballista && __originalMethod.Name != "OnAddOre" &&
                    __originalMethod.Name != "CookItem")
                {
                    _deposit = "Fueled";
                    return;
                }
                Piece piece = __instance.GetComponent<Piece>();
                if (piece == null || Localization.instance == null)
                {
                    _deposit = null;
                    return;
                }
                string name = Localization.instance.Localize(piece.m_name).ToLower();
                // "Charcoal kiln" is just the kiln, "stone oven" the oven.
                foreach (string plain in PlainNames)
                    if (name.EndsWith(" " + plain, StringComparison.Ordinal))
                        name = plain;
                _deposit = (ballista ? "Loaded " : "Filled ") + name;
            }

            [HarmonyFinalizer]
            private static void Finalizer(string __state) => _deposit = __state;
        }

        private static void Enter(Sprite icon, out Sprite before)
        {
            before = _subject;
            if (icon != null)
                _subject = icon;
        }

        private static Sprite IconOf(ItemDrop.ItemData item)
        {
            Sprite[] icons = item?.m_shared?.m_icons;
            return icons != null && item.m_variant < icons.Length
                ? icons[item.m_variant] : null;
        }

        [HarmonyPatch]
        private static class ItemActions
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Player), "EatFood");
                yield return AccessTools.Method(typeof(Player), "CanEat");
                yield return AccessTools.Method(typeof(Player), "CanConsumeItem");
                yield return AccessTools.Method(typeof(Fireplace), "UseItem");
            }

            [HarmonyPrefix]
            private static void Prefix(ItemDrop.ItemData item, out Sprite __state) =>
                Enter(IconOf(item), out __state);

            [HarmonyFinalizer]
            private static void Finalizer(Sprite __state) => _subject = __state;
        }

        [HarmonyPatch(typeof(Fireplace), "Interact")]
        private static class Fuelling
        {
            [HarmonyPrefix]
            private static void Prefix(Fireplace __instance, out Sprite __state) =>
                Enter(__instance.m_fuelItem != null
                    ? IconOf(__instance.m_fuelItem.m_itemData) : null, out __state);

            [HarmonyFinalizer]
            private static void Finalizer(Sprite __state) => _subject = __state;
        }

        [HarmonyPatch]
        private static class SmelterUse
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Smelter), "OnAddOre");
                yield return AccessTools.Method(typeof(Smelter), "OnAddFuel");
            }

            [HarmonyPrefix]
            private static void Prefix(Smelter __instance, out Sprite __state)
            {
                Piece piece = __instance.GetComponent<Piece>();
                Enter(piece != null ? piece.m_icon : null, out __state);
            }

            [HarmonyFinalizer]
            private static void Finalizer(Sprite __state) => _subject = __state;
        }

        internal static bool TryTakeFishIcon(
            string raw, string localized, out Sprite sprite)
        {
            sprite = null;
            if (_fishIcon == null || 
                Time.unscaledTime - _fishCapturedAt > 3f)
                return false;

            // Match one exact catch, even when the actual message has
            // already been localized by FishingFloat before ShowMessage.
            bool match =
                string.Equals(raw, _fishRaw, StringComparison.Ordinal) ||
                string.Equals(raw, _fishLocalized, StringComparison.Ordinal) ||
                string.Equals(localized, _fishLocalized,
                    StringComparison.Ordinal);

            if (!match)
                return false;

            sprite = _fishIcon;
            _fishIcon = null;
            _fishRaw = null;
            _fishLocalized = null;
            return true;
        }

        [HarmonyPatch(typeof(CraftingStation),
            nameof(CraftingStation.CheckUsable))]
        private static class StationUse
        {
            [HarmonyPrefix]
            private static void Prefix(
                CraftingStation __instance, out Sprite __state)
            {
                __state = _stationIcon;

                Sprite sprite = __instance != null
                    ? __instance.m_icon : null;
                if (sprite == null && __instance != null)
                {
                    Piece piece = __instance.GetComponent<Piece>();
                    if (piece != null)
                        sprite = piece.m_icon;
                }

                _stationIcon = sprite;
            }

            [HarmonyFinalizer]
            private static Exception Finalizer(
                Exception __exception, Sprite __state)
            {
                _stationIcon = __state;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(FishingFloat),
            nameof(FishingFloat.Catch))]
        private static class FishingCatch
        {
            [HarmonyPrefix]
            private static void Prefix(
                Fish fish, Character owner, out Sprite __state)
            {
                __state = null;
                if (fish == null || owner != Player.m_localPlayer)
                    return;

                ItemDrop drop = fish.GetComponent<ItemDrop>();
                if (drop == null && fish.m_pickupItem != null)
                    drop = fish.m_pickupItem.GetComponent<ItemDrop>();

                if (drop != null && drop.m_itemData != null)
                    __state = drop.m_itemData.GetIcon();
            }

            [HarmonyPostfix]
            private static void Postfix(Sprite __state, string __result)
            {
                if (__state == null || string.IsNullOrEmpty(__result))
                    return;

                _fishIcon = __state;
                _fishRaw = __result;
                _fishLocalized = Localization.instance != null
                    ? Localization.instance.Localize(__result)
                    : __result;
                _fishCapturedAt = Time.unscaledTime;
            }
        }
    }
}
