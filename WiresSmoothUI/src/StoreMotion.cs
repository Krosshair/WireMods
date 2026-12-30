using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresSmoothUI
{
    // The trader's window, moved like the other menus (part of the Panels setting).
    //  - It eases in, and the rows you can see slide in as the recipe rows do.
    //  - Picking another item fades its selection marker in and pops its icon.
    //  - Your coin count rolls to its new value instead of jumping.
    internal static class StoreMotion
    {
        private static readonly AccessTools.FieldRef<StoreGui, List<GameObject>> Items =
            AccessTools.FieldRefAccess<StoreGui, List<GameObject>>("m_itemList");
        private static readonly AccessTools.FieldRef<StoreGui, Trader.TradeItem> Selected =
            AccessTools.FieldRefAccess<StoreGui, Trader.TradeItem>("m_selectedItem");
        private static readonly List<Component> Rows = new List<Component>();

        private static readonly NumberRoll Coins = new NumberRoll();

        [HarmonyPatch(typeof(StoreGui), "Awake")]
        private static class Made
        {
            private static void Postfix(StoreGui __instance)
            {
                PanelMotionSystem.Watch(__instance.m_rootPanel);
                PanelMotionSystem.WatchClose(__instance.m_rootPanel);
            }
        }

        [HarmonyPatch(typeof(StoreGui), "Show")]
        private static class Opened
        {
            private static void Prefix(StoreGui __instance, out bool __state) => __state = __instance.m_rootPanel.activeSelf;

            private static void Postfix(StoreGui __instance, bool __state)
            {
                if (__state || !__instance.m_rootPanel.activeSelf)
                    return;
                if (!PanelMotionSystem.On)
                    return;
                Rows.Clear();
                foreach (GameObject row in Items(__instance))
                    Rows.Add(row.transform);
                CraftingMotion.SlideRows(Rows, __instance.m_listRoot);
                Rows.Clear();
            }
        }

        [HarmonyPatch(typeof(StoreGui), "SelectItem")]
        private static class Picked
        {
            private static void Prefix(StoreGui __instance, out Trader.TradeItem __state) => __state = Selected(__instance);

            // Buying and selling refill the list with the same item selected: nothing to show then.
            private static void Postfix(StoreGui __instance, int index, Trader.TradeItem __state)
            {
                List<GameObject> items = Items(__instance);
                if (!PanelMotionSystem.On || __state == Selected(__instance) || index < 0 || index >= items.Count)
                    return;
                Transform row = items[index].transform;
                Transform marker = row.Find("selected");
                if (marker != null)
                    UiMotion.Enter(marker, 0f, 0.2f, Vector3.zero, 1f, true);
                Transform icon = row.Find("icon");
                if (icon != null)
                    UiMotion.Pop(icon, 1f, 1.14f, 0.2f);
            }
        }

        // Valheim writes the count every frame the window is open; it is only written over while it rolls.
        [HarmonyPatch(typeof(StoreGui), "Update")]
        private static class Counted
        {
            private static void Postfix(StoreGui __instance)
            {
                if (!PanelMotionSystem.On || !__instance.m_rootPanel.activeSelf
                    || !int.TryParse(__instance.m_coinText.text, out int real))
                    return;
                int shown = Coins.Step(real);
                if (shown != real)
                    __instance.m_coinText.text = shown.ToString();
            }
        }
    }
}
