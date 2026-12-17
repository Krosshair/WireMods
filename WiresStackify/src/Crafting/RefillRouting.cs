using System;
using UnityEngine;

namespace WiresStackify.Crafting
{
    internal static class StackifyRefillRouting
    {
        internal static bool Enter(Component component)
        {
            if (component == null)
                return false;

            StackifyRouteDefinition route = Resolve(component);
            if (route == null)
                return false;

            return StackifyRoutingContext.EnterRefill(
                route,
                component.transform.position);
        }

        // A station's kind never changes: worked out once per object,
        // not on every use (the smelter and cooking checks read its names).
        private static readonly System.Collections.Generic.Dictionary<int, StackifyRouteDefinition> Resolved =
            new System.Collections.Generic.Dictionary<int, StackifyRouteDefinition>();

        internal static void ClearCache()
        {
            Resolved.Clear();
        }

        internal static StackifyRouteDefinition Resolve(
            Component component)
        {
            if (component == null)
                return null;
            int id = component.GetInstanceID();
            StackifyRouteDefinition route;
            if (Resolved.TryGetValue(id, out route))
                return route;
            route = ResolveUncached(component);
            if (Resolved.Count > 4096)
                Resolved.Clear();
            Resolved[id] = route;
            return route;
        }

        private static StackifyRouteDefinition ResolveUncached(
            Component component)
        {
            if (component is Smelter)
                return ResolveSmelter((Smelter)component);

            if (component is Fireplace)
            {
                Fireplace fire = (Fireplace)component;
                return fire.m_canRefill && !fire.m_infiniteFuel
                    ? StackifyRouteRegistry.GetRefill("refuel")
                    : null;
            }
            if (component is CookingStation)
                return ResolveCookingStation(
                    (CookingStation)component);

            if (component is Fermenter)
                return StackifyRouteRegistry.GetRefill("fermenter");

            if (component is Turret)
                return StackifyRouteRegistry.GetRefill("ballista");

            if (component is ShieldGenerator)
                return StackifyRouteRegistry.GetRefill(
                    "shieldgenerator");

            if (component is Catapult)
                return StackifyRouteRegistry.GetRefill("catapult");

            return null;
        }

        private static StackifyRouteDefinition ResolveSmelter(
            Smelter smelter)
        {
            string hint = GetHint(
                smelter,
                smelter.m_name);

            if (Contains(hint, "bathtub") ||
                Contains(hint, "hot tub"))
                return StackifyRouteRegistry.GetRefill("refuel");

            if (Contains(hint, "frostfoundry") ||
                Contains(hint, "frost foundry"))
                return StackifyRouteRegistry.GetRefill(
                    "frostfoundry");

            if (Contains(hint, "frostkiln") ||
                Contains(hint, "frost kiln") ||
                Contains(hint, "frigid kiln"))
                return StackifyRouteRegistry.GetRefill(
                    "frostkiln");

            if (Contains(hint, "charcoal") ||
                Contains(hint, "kiln"))
                return StackifyRouteRegistry.GetRefill(
                    "charcoalkiln");

            if (Contains(hint, "blast"))
                return StackifyRouteRegistry.GetRefill(
                    "blastfurnace");

            if (Contains(hint, "eitr") ||
                Contains(hint, "refinery"))
                return StackifyRouteRegistry.GetRefill(
                    "eitrrefinery");

            if (Contains(hint, "windmill"))
                return StackifyRouteRegistry.GetRefill(
                    "windmill");

            if (Contains(hint, "spinning"))
                return StackifyRouteRegistry.GetRefill(
                    "spinningwheel");

            return StackifyRouteRegistry.GetRefill("smelter");
        }

        private static StackifyRouteDefinition ResolveCookingStation(
            CookingStation station)
        {
            string hint = GetHint(
                station,
                station.m_name);

            if (Contains(hint, "oven"))
                return StackifyRouteRegistry.GetRefill(
                    "stoneoven");

            return StackifyRouteRegistry.GetRefill(
                "cookingstation");
        }

        private static string GetHint(
            Component component,
            string displayName)
        {
            string prefabName =
                Utils.GetPrefabName(component.gameObject);

            return (
                (displayName ?? "") + " " +
                (prefabName ?? ""))
                .ToLowerInvariant();
        }

        private static bool Contains(
            string text,
            string value)
        {
            return text.IndexOf(
                value,
                StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
