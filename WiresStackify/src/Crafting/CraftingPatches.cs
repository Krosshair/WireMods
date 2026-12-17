using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace WiresStackify.Crafting
{
    internal static class StackifyMethodSwaps
    {
        internal static readonly MethodInfo CountItemsFrom =
            AccessTools.Method(
                typeof(Inventory),
                nameof(Inventory.CountItems),
                new[]
                {
                    typeof(string),
                    typeof(int),
                    typeof(bool)
                });

        internal static readonly MethodInfo CountItemsTo =
            AccessTools.Method(
                typeof(StackifyInventoryBridge),
                nameof(StackifyInventoryBridge.CountItems));

        internal static readonly MethodInfo HaveItemFrom =
            AccessTools.Method(
                typeof(Inventory),
                nameof(Inventory.HaveItem),
                new[]
                {
                    typeof(string),
                    typeof(bool)
                });

        internal static readonly MethodInfo HaveItemTo =
            AccessTools.Method(
                typeof(StackifyInventoryBridge),
                nameof(StackifyInventoryBridge.HaveItem));

        internal static readonly MethodInfo GetItemFrom =
            AccessTools.Method(
                typeof(Inventory),
                nameof(Inventory.GetItem),
                new[]
                {
                    typeof(string),
                    typeof(int),
                    typeof(bool)
                });

        internal static readonly MethodInfo GetItemTo =
            AccessTools.Method(
                typeof(StackifyInventoryBridge),
                nameof(StackifyInventoryBridge.GetItem));

        internal static readonly MethodInfo RemoveItemFrom =
            AccessTools.Method(
                typeof(Inventory),
                nameof(Inventory.RemoveItem),
                new[]
                {
                    typeof(string),
                    typeof(int),
                    typeof(int),
                    typeof(bool)
                });

        internal static readonly MethodInfo RemoveItemTo =
            AccessTools.Method(
                typeof(StackifyInventoryBridge),
                nameof(StackifyInventoryBridge.RemoveItem));
    }

    internal static class StackifyRedirect
    {
        internal static IEnumerable<CodeInstruction> Calls(
            IEnumerable<CodeInstruction> instructions,
            params KeyValuePair<MethodInfo, MethodInfo>[] swaps)
        {
            foreach (CodeInstruction instruction
                     in instructions)
            {
                for (int i = 0; i < swaps.Length; i++)
                {
                    if (instruction.Calls(
                            swaps[i].Key))
                    {
                        instruction.opcode =
                            OpCodes.Call;
                        instruction.operand =
                            swaps[i].Value;
                        break;
                    }
                }

                yield return instruction;
            }
        }

        internal static KeyValuePair<MethodInfo, MethodInfo> Swap(
            MethodInfo from,
            MethodInfo to)
        {
            return new KeyValuePair<MethodInfo, MethodInfo>(
                from,
                to);
        }
    }

    [HarmonyPatch(
        typeof(Player),
        "HaveRequirementItems",
        new[]
        {
            typeof(Recipe),
            typeof(bool),
            typeof(int),
            typeof(int)
        })]
    internal static class StackifyHaveRequirementItemsPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return StackifyRedirect.Calls(
                instructions,
                StackifyRedirect.Swap(
                    StackifyMethodSwaps.CountItemsFrom,
                    StackifyMethodSwaps.CountItemsTo));
        }
    }

    [HarmonyPatch]
    internal static class StackifyGetFirstRequiredItemPatch
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(Player),
                nameof(Player.GetFirstRequiredItem));
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return StackifyRedirect.Calls(
                instructions,
                StackifyRedirect.Swap(
                    StackifyMethodSwaps.CountItemsFrom,
                    StackifyMethodSwaps.CountItemsTo),
                StackifyRedirect.Swap(
                    StackifyMethodSwaps.GetItemFrom,
                    StackifyMethodSwaps.GetItemTo));
        }
    }

    [HarmonyPatch(
        typeof(Player),
        nameof(Player.ConsumeResources))]
    internal static class StackifyConsumeResourcesPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return StackifyRedirect.Calls(
                instructions,
                StackifyRedirect.Swap(
                    StackifyMethodSwaps.RemoveItemFrom,
                    StackifyMethodSwaps.RemoveItemTo));
        }
    }

    [HarmonyPatch(
        typeof(InventoryGui),
        "DoCrafting",
        new[] { typeof(Player) })]
    internal static class StackifyDoCraftingPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return StackifyRedirect.Calls(
                instructions,
                StackifyRedirect.Swap(
                    StackifyMethodSwaps.RemoveItemFrom,
                    StackifyMethodSwaps.RemoveItemTo));
        }
    }

    [HarmonyPatch(
        typeof(InventoryGui),
        nameof(InventoryGui.SetupRequirement))]
    internal static class StackifySetupRequirementPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return StackifyRedirect.Calls(
                instructions,
                StackifyRedirect.Swap(
                    StackifyMethodSwaps.CountItemsFrom,
                    StackifyMethodSwaps.CountItemsTo));
        }
    }

    [HarmonyPatch(
        typeof(Player),
        nameof(Player.HaveRequirements),
        new[]
        {
            typeof(Piece),
            typeof(Player.RequirementMode)
        })]
    internal static class StackifyHavePieceRequirementsPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            StackifyRoutingContext.EnterBuild();
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            StackifyRoutingContext.ExitBuild();
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return StackifyRedirect.Calls(
                instructions,
                StackifyRedirect.Swap(
                    StackifyMethodSwaps.HaveItemFrom,
                    StackifyMethodSwaps.HaveItemTo),
                StackifyRedirect.Swap(
                    StackifyMethodSwaps.CountItemsFrom,
                    StackifyMethodSwaps.CountItemsTo));
        }
    }

    [HarmonyPatch(
        typeof(Player),
        "UpdatePlacement",
        new[] { typeof(bool), typeof(float) })]
    internal static class StackifyUpdatePlacementPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            StackifyRoutingContext.EnterBuild();
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            StackifyRoutingContext.ExitBuild();
        }
    }

    [HarmonyPatch(
        typeof(Hud),
        "SetupPieceInfo",
        new[] { typeof(Piece) })]
    internal static class StackifySetupPieceInfoPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            StackifyRoutingContext.EnterBuild();
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            StackifyRoutingContext.ExitBuild();
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return StackifyRedirect.Calls(
                instructions,
                StackifyRedirect.Swap(
                    StackifyMethodSwaps.CountItemsFrom,
                    StackifyMethodSwaps.CountItemsTo));
        }
    }

    [HarmonyPatch(typeof(ZNet), "Shutdown")]
    internal static class StackifyZNetShutdownPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            StackifyRefillTargetRegistry.Clear();
            StackifyContainerRegistry.Clear();
            StackifyRoutingContext.Reset();
            StackifyConnectionVisuals.Cleanup();
            StackifyKeywordSync.Reset();
            StackifyMultiUserChestCompat.Reset();
            StackifyRangeProvider.Invalidate();
            StackifyRouteRegistry.ClearInstanceCache();
        }
    }
}
