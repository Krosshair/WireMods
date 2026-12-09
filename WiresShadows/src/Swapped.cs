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

    // Some placed items use one object for wet/new/worn/broken. UpdateWear
    // disables it in dry weather, then SetHealthVisual restores it synchronously.
    // Observe the actual wet SetActive call; never modify vanilla activation.
    [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.UpdateWear))]
    internal static class WearVisualCycle
    {
        private sealed class Cycle
        {
            internal WearNTear Owner;
            internal GameObject Stage;
            internal MeshRenderer Renderer;
            internal MeshFilter Filter;
            internal BoxCollider Collider;
            internal Matrix4x4 Matrix;
            internal Mesh Mesh;
            internal Material[] Materials;
            internal Bounds? Bounds;
            internal Vector3 Center, Size;
            internal bool Enabled, Hidden, ColliderEnabled, Trigger, Valid;
            internal ShadowCastingMode Casting;
            internal int Layer;
        }

        [System.ThreadStatic] private static Cycle s_cycle;
        private static bool Aliased(WearNTear w, GameObject g) =>
            g != null && ReferenceEquals(g, w.m_wet) && ReferenceEquals(g, w.m_new) &&
            ReferenceEquals(g, w.m_worn) && ReferenceEquals(g, w.m_broken) &&
            w.m_snow == null && w.m_snowWorn == null && w.m_snowBroken == null;

        private static void Prefix(out Cycle __state)
        {
            __state = s_cycle;
            if (__state != null) __state.Valid = false;
            s_cycle = null;
        }

        private static System.Exception Finalizer(System.Exception __exception, Cycle __state)
        {
            s_cycle = __state;
            return __exception;
        }

        internal static void Interrupt()
        {
            if (s_cycle != null) s_cycle.Valid = false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var setActive = AccessTools.Method(typeof(GameObject), nameof(GameObject.SetActive));
            var wet = AccessTools.Field(typeof(WearNTear), "m_wet");
            int at = -1;
            for (int i = 0; i < code.Count; ++i)
            {
                if (!code[i].Calls(setActive)) continue;
                // Expected IL: ldarg.0; ldfld m_wet; ldarg.0; ldfld m_rainWet; callvirt.
                if (at >= 0 || i < 4 || !code[i - 3].LoadsField(wet) ||
                    !code[i - 1].LoadsField(AccessTools.Field(typeof(WearNTear), "m_rainWet")))
                    return code;
                at = i;
            }
            if (at < 0 || code[at].blocks.Count != 0) return code;
            var owner = new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg_0);
            owner.labels.AddRange(code[at].labels);
            code[at].labels.Clear();
            code[at].opcode = System.Reflection.Emit.OpCodes.Call;
            code[at].operand = AccessTools.Method(typeof(WearVisualCycle), nameof(SetWet));
            code.Insert(at, owner);
            return code;
        }

        private static void SetWet(GameObject stage, bool active, WearNTear wear)
        {
            Interrupt();
            // The authored mead model is a leaf with only mesh and box components.
            // Unrecognized/modded hierarchies retain the old invalidation.
            if (!active && Aliased(wear, stage) && stage.activeSelf && stage.activeInHierarchy &&
                stage.transform.childCount == 0 &&
                stage.TryGetComponent(out MeshRenderer renderer) &&
                stage.TryGetComponent(out MeshFilter filter) &&
                stage.TryGetComponent(out BoxCollider collider))
            {
                var components = stage.GetComponents<Component>();
                if (components.Length == 4 && filter.sharedMesh != null &&
                    ShadowCache.TryWearItemBounds(wear, out Bounds? bounds))
                {
                    s_cycle = new Cycle
                    {
                        Owner = wear, Stage = stage, Renderer = renderer, Filter = filter, Collider = collider,
                        Matrix = stage.transform.localToWorldMatrix, Mesh = filter.sharedMesh,
                        Materials = renderer.sharedMaterials, Bounds = bounds,
                        Center = collider.center, Size = collider.size, Enabled = renderer.enabled,
                        Hidden = renderer.forceRenderingOff, Casting = renderer.shadowCastingMode,
                        ColliderEnabled = collider.enabled, Trigger = collider.isTrigger, Layer = stage.layer,
                        Valid = true
                    };
                }
            }
            stage.SetActive(active);
        }

        internal static bool Restored(WearNTear wear, int before, int after)
        {
            Cycle c = s_cycle;
            if (c == null || !c.Valid || before != 0 || after != 7 ||
                !ReferenceEquals(c.Owner, wear) || !Aliased(wear, c.Stage)) return false;
            if (!c.Stage.activeInHierarchy || c.Stage.transform.childCount != 0 ||
                c.Stage.GetComponents<Component>().Length != 4 ||
                c.Renderer == null || c.Filter == null || c.Collider == null ||
                c.Stage.layer != c.Layer || !c.Matrix.Equals(c.Stage.transform.localToWorldMatrix) ||
                c.Filter.sharedMesh != c.Mesh || c.Renderer.enabled != c.Enabled ||
                c.Renderer.forceRenderingOff != c.Hidden || c.Renderer.shadowCastingMode != c.Casting ||
                c.Collider.enabled != c.ColliderEnabled || c.Collider.isTrigger != c.Trigger ||
                !c.Center.Equals(c.Collider.center) || !c.Size.Equals(c.Collider.size) ||
                !ShadowCache.TryWearItemBounds(wear, out Bounds? bounds) ||
                !System.Nullable.Equals(c.Bounds, bounds))
                return false;
            var materials = c.Renderer.sharedMaterials;
            if (materials.Length != c.Materials.Length) return false;
            for (int i = 0; i < materials.Length; ++i)
                if (materials[i] != c.Materials[i]) return false;
            return true;
        }
    }
    [HarmonyPatch(typeof(WearNTear), "SetHealthVisual")]
    internal static class WornLook
    {
        private struct State
        {
            internal int Mask;
            internal bool Scoped;
            internal Bounds? Before;
            internal GameObject Stage;
        }

        private static void Prefix(WearNTear __instance, bool triggerEffects, out State __state)
        {
            __state = new State { Mask = Swapped.On(__instance.m_new, __instance.m_worn, __instance.m_broken) };
            // Vanilla selects the same model for all three wear levels on these
            // items. Only an inactive aliased stage can actually change here.
            if (triggerEffects && __state.Mask == 0 && __instance.m_new != null &&
                __instance.m_new == __instance.m_worn && __instance.m_new == __instance.m_broken)
            {
                __state.Stage = __instance.m_new;
                __state.Scoped = ShadowCache.TryWearItemBounds(__instance, out __state.Before);
            }
        }

        private static void Postfix(WearNTear __instance, bool triggerEffects, State __state)
        {
            int after = Swapped.On(__instance.m_new, __instance.m_worn, __instance.m_broken);
            if (__state.Mask == after) return;
            if (triggerEffects && WearVisualCycle.Restored(__instance, __state.Mask, after))
            return;
            Instancing.Changed(__instance);
            if (!triggerEffects) return;
            Bounds? bounds = null;
            if (__state.Scoped && after == 7 && __instance.m_new == __state.Stage &&
                ShadowCache.TryWearItemBounds(__instance, out Bounds? current))
                bounds = ShadowCache.UnionWearBounds(__state.Before, current);
            ShadowCache.PartsSwapped(__instance, bounds);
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
