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
            Instancing.Changed(who);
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

    [HarmonyPatch(typeof(ShieldGenerator), "UpdateShield")]
    internal static class ShieldHousingLook
    {
        private static void Prefix(ShieldGenerator __instance, out int __state) =>
            __state = Swapped.On(__instance.m_disabledObject);
        private static void Postfix(ShieldGenerator __instance, int __state)
        {
            if (__state != Swapped.On(__instance.m_disabledObject))
                Instancing.Changed(__instance);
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
            if (Look(__instance) != __state) { Instancing.Changed(__instance); ShadowCache.PartsSwapped(__instance); }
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

    // Some placed items use one object for wet/new/worn/broken. In dry weather UpdateWear switches it
    // off (as the wet model) and SetHealthVisual straight back on, so a change only counts if the look
    // also differs from how it was before UpdateWear.
    [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.UpdateWear))]
    internal static class WearLook
    {
        private static WearNTear s_updating;
        private static int s_before;

        internal static int Of(WearNTear w) => Swapped.On(w.m_new, w.m_worn, w.m_broken);

        // SetHealthVisual took the look from "from" to "to": is that a change?
        internal static bool Changed(WearNTear w, int from, int to) =>
            from != to && !(ReferenceEquals(s_updating, w) && s_before == to);

        private static void Prefix(WearNTear __instance)
        {
            s_updating = __instance;
            s_before = Of(__instance);
        }

        private static void Finalizer() => s_updating = null;
    }

    [HarmonyPatch(typeof(WearNTear), "SetHealthVisual")]
    internal static class WornLook
    {
        private static void Prefix(WearNTear __instance, out int __state) => __state = WearLook.Of(__instance);

        private static void Postfix(WearNTear __instance, bool triggerEffects, int __state)
        {
            if (!WearLook.Changed(__instance, __state, WearLook.Of(__instance))) return;
            Instancing.Changed(__instance);
            if (triggerEffects) ShadowCache.PartsSwapped(__instance);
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

    [HarmonyPatch]
    internal static class PickedLook
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Pickable), nameof(Pickable.SetPicked));
            yield return AccessTools.Method(typeof(Pickable), nameof(Pickable.SetEnabled), new[] { typeof(int) });
            yield return AccessTools.Method(typeof(Pickable), "UpdateRespawn");
        }

        private static void Prefix(Pickable __instance, out int __state) => __state = Swapped.On(__instance.m_hideWhenPicked);

        private static void Postfix(Pickable __instance, int __state) =>
            Swapped.Tell(__instance, __state ^ Swapped.On(__instance.m_hideWhenPicked), __instance.m_hideWhenPicked);
    }

    [HarmonyPatch(typeof(PickableItem), "SetupItem")]
    internal static class PickableItemLook
    {
        private static void Postfix(PickableItem __instance) => Instancing.Changed(__instance);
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
