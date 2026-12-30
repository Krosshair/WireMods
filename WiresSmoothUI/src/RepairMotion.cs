using System.Collections.Generic;
using HarmonyLib;

namespace WiresSmoothUI
{
    // Repairing: the slot of the item just repaired gives the press a click would.
    [HarmonyPatch(typeof(InventoryGui), "RepairOneItem")]
    internal static class SmoothUIRepairPatch
    {
        private static readonly System.Func<InventoryGrid, int, int, int, InventoryElement> ElementAt =
            AccessTools.MethodDelegate<System.Func<InventoryGrid, int, int, int, InventoryElement>>(
                AccessTools.Method(typeof(InventoryGrid), "GetElement", new[] { typeof(int), typeof(int), typeof(int) }));
        private static readonly List<ItemDrop.ItemData> Worn = new List<ItemDrop.ItemData>();

        private static void Prefix()
        {
            Worn.Clear();
            if (Player.m_localPlayer != null)
                Player.m_localPlayer.GetInventory().GetWornItems(Worn);
        }

        // Valheim repairs one worn item a press: the one that isn't worn any more.
        private static void Postfix(InventoryGui __instance)
        {
            foreach (ItemDrop.ItemData item in Worn)
            {
                if (item.m_durability < item.GetMaxDurability())
                    continue;
                Inventory inventory = Player.m_localPlayer.GetInventory();
                SlotAnimationSystem.Tap(ElementAt(__instance.m_playerGrid, item.m_gridPos.x, item.m_gridPos.y, inventory.GetWidth()));
                break;
            }
            Worn.Clear();
        }
    }
}
