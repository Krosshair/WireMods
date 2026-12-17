using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace WiresStackify.Crafting
{
    internal static class StackifyRefillSwaps
    {
        internal static readonly KeyValuePair<MethodInfo, MethodInfo>[] All =
            new[]
            {
                Swap(
                    AccessTools.Method(
                        typeof(Inventory),
                        nameof(Inventory.CountItems),
                        new[] { typeof(string), typeof(int), typeof(bool) }),
                    AccessTools.Method(
                        typeof(StackifyInventoryBridge),
                        nameof(StackifyInventoryBridge.CountItems))),
                Swap(
                    AccessTools.Method(
                        typeof(Inventory),
                        nameof(Inventory.CountItemsByName),
                        new[]
                        {
                            typeof(string[]),
                            typeof(int),
                            typeof(bool),
                            typeof(bool)
                        }),
                    AccessTools.Method(
                        typeof(StackifyInventoryBridge),
                        nameof(StackifyInventoryBridge.CountItemsByName))),
                Swap(
                    AccessTools.Method(
                        typeof(Inventory),
                        nameof(Inventory.HaveItem),
                        new[] { typeof(string), typeof(bool) }),
                    AccessTools.Method(
                        typeof(StackifyInventoryBridge),
                        nameof(StackifyInventoryBridge.HaveItem))),
                Swap(
                    AccessTools.Method(
                        typeof(Inventory),
                        nameof(Inventory.GetItem),
                        new[] { typeof(string), typeof(int), typeof(bool) }),
                    AccessTools.Method(
                        typeof(StackifyInventoryBridge),
                        nameof(StackifyInventoryBridge.GetItem))),
                Swap(
                    AccessTools.Method(
                        typeof(Inventory),
                        nameof(Inventory.GetAmmoItem),
                        new[] { typeof(string), typeof(string) }),
                    AccessTools.Method(
                        typeof(StackifyInventoryBridge),
                        nameof(StackifyInventoryBridge.GetAmmoItem))),
                Swap(
                    AccessTools.Method(
                        typeof(Inventory),
                        nameof(Inventory.RemoveItem),
                        new[]
                        {
                            typeof(string),
                            typeof(int),
                            typeof(int),
                            typeof(bool)
                        }),
                    AccessTools.Method(
                        typeof(StackifyInventoryBridge),
                        nameof(StackifyInventoryBridge.RemoveItem),
                        new[]
                        {
                            typeof(Inventory),
                            typeof(string),
                            typeof(int),
                            typeof(int),
                            typeof(bool)
                        })),
                Swap(
                    AccessTools.Method(
                        typeof(Inventory),
                        nameof(Inventory.RemoveItem),
                        new[] { typeof(ItemDrop.ItemData), typeof(int) }),
                    AccessTools.Method(
                        typeof(StackifyInventoryBridge),
                        nameof(StackifyInventoryBridge.RemoveItemData))),
                Swap(
                    AccessTools.Method(
                        typeof(Inventory),
                        nameof(Inventory.RemoveOneItem),
                        new[] { typeof(ItemDrop.ItemData) }),
                    AccessTools.Method(
                        typeof(StackifyInventoryBridge),
                        nameof(StackifyInventoryBridge.RemoveOneItem)))
            };

        private static KeyValuePair<MethodInfo, MethodInfo> Swap(
            MethodInfo from,
            MethodInfo to)
        {
            return new KeyValuePair<MethodInfo, MethodInfo>(
                from,
                to);
        }
    }

    [HarmonyPatch]
    internal static class StackifyRefillInventoryPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var methods = new List<MethodBase>();

            Add(methods, typeof(Smelter), "OnAddFuel");
            Add(methods, typeof(Smelter), "OnAddOre");
            Add(methods, typeof(Smelter), "CanUseItems");

            Add(methods, typeof(Fireplace), "Interact");
            Add(methods, typeof(Fireplace), "CanUseItems");

            Add(methods, typeof(CookingStation), "OnAddFuelSwitch");
            Add(methods, typeof(CookingStation), "OnInteract");
            Add(methods, typeof(CookingStation), "CookItem");
            Add(methods, typeof(CookingStation), "CanUseItems");

            Add(methods, typeof(Fermenter), "Interact");
            Add(methods, typeof(Fermenter), "UseItem");
            Add(methods, typeof(Fermenter), "AddItem");

            Add(methods, typeof(Turret), "UseItem");
            Add(methods, typeof(Turret), "CanUseItems");

            Add(methods, typeof(ShieldGenerator), "OnAddFuel");
            Add(methods, typeof(ShieldGenerator), "CanUseItems");

            Add(methods, typeof(Catapult), "OnLoadPointUse");

            return methods;
        }

        private static void Add(
            List<MethodBase> methods,
            Type type,
            string name)
        {
            MethodInfo method =
                AccessTools.Method(type, name);

            if (method != null)
                methods.Add(method);
            else if (StackifyCraftingPlugin.Log != null)
                StackifyCraftingPlugin.Log.LogWarning(
                    "Refill patch target not found: " +
                    type.Name + "." + name);
        }

        private static void Prefix(
            object __instance,
            ref bool __state)
        {
            __state =
                StackifyRefillRouting.Enter(
                    __instance as UnityEngine.Component);
        }

        private static Exception Finalizer(
            Exception __exception,
            bool __state,
            MethodBase __originalMethod,
            object __instance,
            object[] __args)
        {
            if (__state)
                StackifyRoutingContext.ExitRefill();

            StackifyMucPendingException pending =
                __exception as StackifyMucPendingException;

            if (pending == null)
                return __exception;

            StackifyMultiUserChestCompat.Attach(
                pending.Pending,
                delegate
                {
                    return __instance != null;
                },
                delegate
                {
                    if (__originalMethod == null ||
                        __instance == null)
                        return;

                    object[] retryArgs =
                        StackifyMultiUserChestCompat.RefreshItemArgs(
                            __args);

                    __originalMethod.Invoke(
                        __instance,
                        retryArgs);
                },
                delegate
                {
                    Player player =
                        Player.m_localPlayer;

                    if (player != null)
                    {
                        player.Message(
                            MessageHud.MessageType.Center,
                            "$msg_missingrequirement");
                    }
                });

            return null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction instruction in instructions)
            {
                for (int i = 0;
                     i < StackifyRefillSwaps.All.Length;
                     i++)
                {
                    KeyValuePair<MethodInfo, MethodInfo> swap =
                        StackifyRefillSwaps.All[i];

                    if (swap.Key != null &&
                        swap.Value != null &&
                        instruction.Calls(swap.Key))
                    {
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = swap.Value;
                        break;
                    }
                }

                yield return instruction;
            }
        }
    }

    [HarmonyPatch(typeof(Catapult), "OnLoadPointUse")]
    internal static class StackifyCatapultAutoLoadPatch
    {
        // A direct call instead of reflection for every item checked.
        private static readonly Func<Catapult, ItemDrop.ItemData, bool> CanLoad =
            AccessTools.Method(typeof(Catapult), "CanItemBeLoaded", new[] { typeof(ItemDrop.ItemData) }) != null
                ? AccessTools.MethodDelegate<Func<Catapult, ItemDrop.ItemData, bool>>(
                    AccessTools.Method(typeof(Catapult), "CanItemBeLoaded", new[] { typeof(ItemDrop.ItemData) }))
                : null;

        [HarmonyPrefix]
        private static void Prefix(
            Catapult __instance,
            Humanoid user,
            ref ItemDrop.ItemData item)
        {
            if (item != null ||
                __instance == null ||
                user == null ||
                CanLoad == null)
                return;

            item = StackifyRefillSelection.FindFirstInChests(
                __instance,
                delegate(ItemDrop.ItemData candidate)
                {
                    return CanLoad(__instance, candidate);
                });
        }
    }
}
