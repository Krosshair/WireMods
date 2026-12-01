using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Valheim changes how a standing thing looks without placing or breaking it: a feast eaten, a
    // fire's logs burning down, wear, a fermenter filled, a cooking station's fire, a crop growing or
    // picked, a trap sprung. (Food on a cooking station casts no shadow in Valheim: not told.) The lights round it are told: their maps still show the parts as they
    // were, and a later redraw would leave the new ones out.
    internal static class Swapped
    {
        // Which of these parts are switched on, a bit each.
        internal static int On(GameObject a, GameObject b = null, GameObject c = null, GameObject d = null) =>
            Bit(a, 1) | Bit(b, 2) | Bit(c, 4) | Bit(d, 8);

        private static int Bit(GameObject part, int bit) => part != null && part.activeSelf ? bit : 0;

        // Only a part with a model that casts counts: a fire's flames and light switching on and off
        // cast nothing.
        internal static void Tell(Component who, int changed, GameObject a, GameObject b = null, GameObject c = null, GameObject d = null)
        {
            if (changed == 0) return;
            if ((changed & 1) != 0 && Models(a) || (changed & 2) != 0 && Models(b) ||
                (changed & 4) != 0 && Models(c) || (changed & 8) != 0 && Models(d))
                ShadowCache.PartsSwapped(who);
        }

        private static readonly List<MeshRenderer> Found = new List<MeshRenderer>();
        private static bool Models(GameObject part)
        {
            if (part == null) return false;
            part.GetComponentsInChildren(true, Found);
            bool casts = false;
            foreach (MeshRenderer r in Found)
                if (r.shadowCastingMode != ShadowCastingMode.Off) casts = true;
            Found.Clear();
            return casts;
        }
    }

    [HarmonyPatch(typeof(Feast), nameof(Feast.UpdateVisual))]
    internal static class FeastEaten
    {
        // each stage's objects, switched on or off by how much is left
        private static int Look(Feast feast)
        {
            int look = 0, bit = 1;
            foreach (Feast.FeastLevel level in feast.m_feastParts)
            {
                if (level.m_onAboveEquals != null && level.m_onAboveEquals.activeSelf) look |= bit;
                if (level.m_onBelow != null && level.m_onBelow.activeSelf) look |= bit << 1;
                bit <<= 2;
            }
            return look;
        }

        private static void Prefix(Feast __instance, out int __state) => __state = Look(__instance);

        private static void Postfix(Feast __instance, int __state)
        {
            if (Look(__instance) != __state) ShadowCache.PartsSwapped(__instance);
        }
    }

    [HarmonyPatch(typeof(Fireplace), "UpdateState")]
    internal static class FireLogs
    {
        private static void Prefix(Fireplace __instance, out int __state) =>
            __state = Swapped.On(__instance.m_enabledObject, __instance.m_fullObject, __instance.m_halfObject, __instance.m_emptyObject);

        private static void Postfix(Fireplace __instance, int __state) =>
            Swapped.Tell(__instance, __state ^ Swapped.On(__instance.m_enabledObject, __instance.m_fullObject, __instance.m_halfObject, __instance.m_emptyObject),
                __instance.m_enabledObject, __instance.m_fullObject, __instance.m_halfObject, __instance.m_emptyObject);
    }

    [HarmonyPatch(typeof(WearNTear), "SetHealthVisual")]
    internal static class WornLook
    {
        private static void Prefix(WearNTear __instance, out int __state) =>
            __state = Swapped.On(__instance.m_new, __instance.m_worn, __instance.m_broken);

        private static void Postfix(WearNTear __instance, bool triggerEffects, int __state)
        {
            // a piece loading with its damage (no effects) is told as placed
            if (!triggerEffects) return;
            // some pieces use one model for two of these: only a different set of switched-on ones counts
            if (__state != Swapped.On(__instance.m_new, __instance.m_worn, __instance.m_broken))
                ShadowCache.PartsSwapped(__instance);
        }
    }

    [HarmonyPatch(typeof(Fermenter), "SlowUpdate")]
    internal static class FermenterLook
    {
        private static void Prefix(Fermenter __instance, out int __state) =>
            __state = Swapped.On(__instance.m_fermentingObject, __instance.m_readyObject, __instance.m_topObject);

        private static void Postfix(Fermenter __instance, int __state) =>
            Swapped.Tell(__instance, __state ^ Swapped.On(__instance.m_fermentingObject, __instance.m_readyObject, __instance.m_topObject),
                __instance.m_fermentingObject, __instance.m_readyObject, __instance.m_topObject);
    }

    [HarmonyPatch(typeof(CookingStation), "UpdateVisual")]
    internal static class CookingFuel
    {
        private static void Prefix(CookingStation __instance, out int __state) =>
            __state = Swapped.On(__instance.m_cookingObject, __instance.m_haveFireObject, __instance.m_haveFuelObject);

        private static void Postfix(CookingStation __instance, int __state) =>
            Swapped.Tell(__instance, __state ^ Swapped.On(__instance.m_cookingObject, __instance.m_haveFireObject, __instance.m_haveFuelObject),
                __instance.m_cookingObject, __instance.m_haveFireObject, __instance.m_haveFuelObject);
    }

    [HarmonyPatch(typeof(Plant), nameof(Plant.SUpdate))]
    internal static class PlantLook
    {
        private static void Prefix(GameObject ___m_healthy, GameObject ___m_unhealthy, GameObject ___m_healthyGrown,
            GameObject ___m_unhealthyGrown, out int __state) =>
            __state = Swapped.On(___m_healthy, ___m_unhealthy, ___m_healthyGrown, ___m_unhealthyGrown);

        private static void Postfix(Plant __instance, GameObject ___m_healthy, GameObject ___m_unhealthy, GameObject ___m_healthyGrown,
            GameObject ___m_unhealthyGrown, int __state) =>
            Swapped.Tell(__instance, __state ^ Swapped.On(___m_healthy, ___m_unhealthy, ___m_healthyGrown, ___m_unhealthyGrown),
                ___m_healthy, ___m_unhealthy, ___m_healthyGrown, ___m_unhealthyGrown);
    }

    [HarmonyPatch(typeof(Pickable), nameof(Pickable.SetPicked))]
    internal static class PickedLook
    {
        private static void Prefix(Pickable __instance, out int __state) => __state = Swapped.On(__instance.m_hideWhenPicked);

        private static void Postfix(Pickable __instance, int __state) =>
            Swapped.Tell(__instance, __state ^ Swapped.On(__instance.m_hideWhenPicked), __instance.m_hideWhenPicked);
    }

    [HarmonyPatch]
    internal static class TrapLook
    {
        // the one of the two UpdateState that switches the models (it takes the state)
        private static MethodBase TargetMethod() =>
            AccessTools.GetDeclaredMethods(typeof(Trap)).First(m => m.Name == "UpdateState" && m.GetParameters().Length == 1);

        private static void Prefix(Trap __instance, out int __state) =>
            __state = Swapped.On(__instance.m_visualArmed, __instance.m_visualUnarmed);

        private static void Postfix(Trap __instance, int __state) =>
            Swapped.Tell(__instance, __state ^ Swapped.On(__instance.m_visualArmed, __instance.m_visualUnarmed),
                __instance.m_visualArmed, __instance.m_visualUnarmed);
    }
}
