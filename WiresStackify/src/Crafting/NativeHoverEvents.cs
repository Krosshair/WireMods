using HarmonyLib;

namespace WiresStackify.Crafting
{
    // Native Player.UpdateHover performs Valheim's own hover raycast and
    // updates m_hovering before this postfix runs. Compare only the cached
    // target/tool/build state; expensive graph discovery happens on changes.
    // No second raycast, Unity Update or independent 80ms hover poll.
    [HarmonyPatch(typeof(Player), "UpdateHover")]
    internal static class StackifyNativeHoverEvents
    {
        private static void Postfix(Player __instance)
        {
            if (StackifyCraftingPlugin.Instance == null) return;
            StackifyConnectionVisuals.HoverUpdated(__instance);
        }
    }

    // The original timer also noticed that the player had disappeared.
    // Without it, a world unload must explicitly tear down any active beams.
    [HarmonyPatch(typeof(Player), "OnDestroy")]
    internal static class StackifyLocalPlayerHoverCleanup
    {
        private static void Prefix(Player __instance)
        {
            if (StackifyCraftingPlugin.Instance != null && __instance == Player.m_localPlayer)
                StackifyConnectionVisuals.Cleanup();
        }
    }

    [HarmonyPatch(typeof(Player), "SetLocalPlayer")]
    internal static class StackifyLocalPlayerHoverRebind
    {
        private static void Postfix(Player __instance)
        {
            if (StackifyCraftingPlugin.Instance != null && __instance == Player.m_localPlayer)
                StackifyConnectionVisuals.ForceNextContextRefresh();
        }
    }
}
