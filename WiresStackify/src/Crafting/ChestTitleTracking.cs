using HarmonyLib;

namespace WiresStackify.Crafting
{
    [HarmonyPatch(
        typeof(ZDO),
        nameof(ZDO.Set),
        new[] { typeof(int), typeof(string) })]
    internal static class StackifyChestTitleZdoSetPatch
    {
        [HarmonyPostfix]
        private static void Postfix(
            ZDO __instance,
            int hash)
        {
            if (__instance == null ||
                hash != ZDOVars.s_text)
                return;

            StackifyContainerRegistry.NotifyTitleChanged(__instance);
        }
    }

    [HarmonyPatch(typeof(ZNetView), "OnDestroy")]
    internal static class StackifyRegistryObjectDestroyPatch
    {
        [HarmonyPrefix]
        private static void Prefix(ZNetView __instance)
        {
            if (__instance == null ||
                !StackifyContainerRegistry.TrackedViews.Remove(__instance.GetInstanceID()))
                return;

            Container[] containers =
                __instance.GetComponentsInChildren<Container>(true);

            for (int i = 0; i < containers.Length; i++)
            {
                if (containers[i] != null)
                    StackifyContainerRegistry.Unregister(containers[i]);
            }

            Smelter smelter =
                __instance.GetComponentInChildren<Smelter>(true);
            if (smelter != null)
                StackifyRefillTargetRegistry.Unregister(smelter);

            Fireplace fireplace =
                __instance.GetComponentInChildren<Fireplace>(true);
            if (fireplace != null)
                StackifyRefillTargetRegistry.Unregister(fireplace);

            CookingStation cooking =
                __instance.GetComponentInChildren<CookingStation>(true);
            if (cooking != null)
                StackifyRefillTargetRegistry.Unregister(cooking);

            Fermenter fermenter =
                __instance.GetComponentInChildren<Fermenter>(true);
            if (fermenter != null)
                StackifyRefillTargetRegistry.Unregister(fermenter);

            Turret turret =
                __instance.GetComponentInChildren<Turret>(true);
            if (turret != null)
                StackifyRefillTargetRegistry.Unregister(turret);

            ShieldGenerator shield =
                __instance.GetComponentInChildren<ShieldGenerator>(true);
            if (shield != null)
                StackifyRefillTargetRegistry.Unregister(shield);

            Catapult catapult =
                __instance.GetComponentInChildren<Catapult>(true);
            if (catapult != null)
                StackifyRefillTargetRegistry.Unregister(catapult);
        }

    }

    [HarmonyPatch(
        typeof(ZDO),
        nameof(ZDO.Set),
        new[] { typeof(string), typeof(string) })]
    internal static class StackifyChestTitleZdoStringSetPatch
    {
        [HarmonyPostfix]
        private static void Postfix(
            ZDO __instance,
            string name)
        {
            if (__instance == null ||
                !string.Equals(
                    name,
                    "text",
                    System.StringComparison.Ordinal))
                return;

            StackifyContainerRegistry.NotifyTitleChanged(__instance);
        }
    }

    [HarmonyPatch(typeof(CraftingStation), "Start")]
    internal static class StackifyCraftingStationStartGraphPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            StackifyConnectionVisuals.NotifyGraphChanged();
        }
    }

    [HarmonyPatch(typeof(CraftingStation), "OnDestroy")]
    internal static class StackifyCraftingStationDestroyGraphPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            StackifyConnectionVisuals.NotifyGraphChanged();
        }
    }
}
