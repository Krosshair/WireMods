using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{

    // The streaming path resets ZDOs just as actual destruction does.
    [HarmonyPatch(typeof(ZNetScene), "RemoveObjects")]
    internal static class StreamingRemoval
    {
        private sealed class Marker { }
        private static readonly Marker Token = new Marker();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Component, Marker>
            Unloaded = new System.Runtime.CompilerServices.ConditionalWeakTable<Component, Marker>();
        internal static bool IsUnloading(Component c) =>
            !ReferenceEquals(c, null) && Unloaded.TryGetValue(c, out _);

        private static void ResetForStreaming(ZNetView view)
        {
            if (view.TryGetComponent<Piece>(out var piece)) Unloaded.GetValue(piece, _ => Token);
            if (view.TryGetComponent<ItemDrop>(out var item)) Unloaded.GetValue(item, _ => Token);
            view.ResetZDO();
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var reset = AccessTools.Method(typeof(ZNetView), nameof(ZNetView.ResetZDO));
            int found = -1;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(reset)) continue;
                if (found >= 0) return code;
                found = i;
            }
            if (found < 0) return code;
            code[found].opcode = System.Reflection.Emit.OpCodes.Call;
            code[found].operand = AccessTools.Method(typeof(StreamingRemoval), nameof(ResetForStreaming));
            return code;
        }
    }

    // On lights without a LightLod: tells the cache when they switch on.
    internal sealed class LightWatch : MonoBehaviour
    {
        internal Light Light;

        private void OnEnable()
        {
            if (Light != null) ShadowCache.LightEnabled(Light);
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    internal static class PlayerSpawned
    {
        private static void Postfix(Player __instance)
        {
            if (__instance == Player.m_localPlayer) ShadowCache.Spawned();
        }
    }

    [HarmonyPatch(typeof(ItemDrop), nameof(ItemDrop.MakePiece))]
    internal static class FoodBecomesPiece
    {
        private static void Postfix(ItemDrop __instance)
        {
            Instancing.RigidRemoveItem(__instance);
            ShadowCache.FoodMadePiece(__instance);
            if (!ZNetView.m_forceDisableInit) Instancing.Changed(__instance);
        }
    }

    [HarmonyPatch(typeof(ItemDrop), "Awake")]
    internal static class ItemDropAwake
    {
        private static void Postfix(ItemDrop __instance)
        {
            // a building preview (food you're about to place) is made with network init off:
            // not an item lying anywhere, never a shadow
            if (ZNetView.m_forceDisableInit) return;
            ShadowCache.RegisterPiece(__instance);
            ShadowCache.Items.Add(__instance);
            var lifecycle = __instance.GetComponent<DropLifecycle>();
            if (lifecycle == null)
                lifecycle = __instance.gameObject.AddComponent<DropLifecycle>();
            lifecycle.Item = __instance;
        }
    }

    // Unity fires these when a dropped item is picked up or destroyed.
    // An attached component is more reliable than relying on a game-specific
    // pickup method, including modded item removal.
    internal sealed class DropLifecycle : MonoBehaviour
    {
        internal ItemDrop Item;
        // Unity calls this before OnDestroy when destroying it, so the removal is told here: taken
        // or eaten (ZNetScene.Destroy clears the ZDO first) is an interaction, not unloading.
        private void OnEnable()
        {
            if (Item != null) Instancing.RigidRegisterItem(Item);
        }
        private void OnDisable()
        {
            if (System.Object.ReferenceEquals(Item, null)) return;
            ZNetView nview = Item != null ? Item.GetComponent<ZNetView>() : null;
            if (!StreamingRemoval.IsUnloading(Item) && nview != null && nview.GetZDO() == null) ShadowCache.RemovedByPlayer(Item);
            else ShadowCache.DropRemoved(Item);
        }
        private void OnDestroy()
        {
            if (System.Object.ReferenceEquals(Item, null)) return;
            // taken or eaten (ZNetScene.Destroy clears the ZDO first), not unloaded with its zone
            ZNetView nview = Item != null ? Item.GetComponent<ZNetView>() : null;
            if (!StreamingRemoval.IsUnloading(Item) && nview != null && nview.GetZDO() == null) ShadowCache.RemovedByPlayer(Item);
            else ShadowCache.DropRemoved(Item);
        }
    }

    // These run on a timer and return early when nothing changed: only a
    // real change re-renders.
    [HarmonyPatch(typeof(ItemStand), "SetVisualItem")]
    internal static class ItemStandVisual
    {
        private static readonly AccessTools.FieldRef<ItemStand, int> Hash = AccessTools.FieldRefAccess<ItemStand, int>("m_visualHash");
        private static readonly AccessTools.FieldRef<ItemStand, int> Variant = AccessTools.FieldRefAccess<ItemStand, int>("m_visualVariant");
        private static readonly AccessTools.FieldRef<ItemStand, int> Orientation = AccessTools.FieldRefAccess<ItemStand, int>("m_orientation");

        private static void Prefix(ItemStand __instance, int itemHash, int variant, int orientation, out bool __state) =>
            __state = Hash(__instance) != itemHash || Variant(__instance) != variant || Orientation(__instance) != orientation;

        private static void Postfix(ItemStand __instance, bool __state)
        {
            if (!__state)
                return;
            ShadowCache.RegisterPiece(__instance); // an item with a glow
            ShadowCache.RefreshStand(__instance);
        }

        private static readonly AccessTools.FieldRef<ItemStand, GameObject> VisualItem = AccessTools.FieldRefAccess<ItemStand, GameObject>("m_visualItem");
        internal static GameObject CurrentItem(ItemStand stand) => VisualItem(stand);
    }


    [HarmonyPatch(typeof(Door), "SetState")]
    internal static class DoorState
    {
        private static readonly AccessTools.FieldRef<Door, Animator> AnimatorOf = AccessTools.FieldRefAccess<Door, Animator>("m_animator");

        // SetState runs on every ZDO revision; only a real open/close counts.
        private static void Prefix(Door __instance, int state, out bool __state)
        {
            Animator a = AnimatorOf(__instance);
            __state = a != null && a.GetInteger("state") != state;
        }

        // Re-render once the door has swung.
        private static void Postfix(Door __instance, bool __state)
        {
            if (__state) { ShadowCache.DoorMoved(__instance); Instancing.DoorMoved(__instance); }
        }
    }

    [HarmonyPatch(typeof(Demister), "Awake")]
    internal static class WispOrbAwake
    {
        private static void Postfix(Demister __instance) => ShadowCache.WispDemisterAwake(__instance);
    }

    [HarmonyPatch(typeof(VisEquipment), "AttachItem")]
    internal static class ItemGoesOnCharacter
    {
        private static void Postfix(GameObject __result) => ShadowCache.ItemAttached(__result);
    }

    [HarmonyPatch(typeof(LightLod), "Awake")]
    internal static class LightLodAwake
    {
        private static void Postfix(LightLod __instance) => ShadowCache.Register(__instance);
    }

    [HarmonyPatch(typeof(LightLod), "OnEnable")]
    internal static class LightLodEnable
    {
        private static void Postfix(LightLod __instance) => ShadowCache.LightEnabled(__instance.GetComponent<Light>());
    }

    [HarmonyPatch(typeof(LightLod), "OnDestroy")]
    internal static class LightLodDestroy
    {
        private static void Prefix(LightLod __instance) => ShadowCache.Unregister(__instance);
    }

    [HarmonyPatch(typeof(Piece), "Awake")]
    internal static class PieceAwake
    {
        private static void Postfix(Piece __instance) => ShadowCache.PieceAwake(__instance);
    }

    [HarmonyPatch(typeof(Piece), "OnDestroy")]
    internal static class PieceDestroy
    {
        private static void Prefix(Piece __instance) => ShadowCache.PieceGone(__instance);
    }

    [HarmonyPatch(typeof(TimedDestruction), nameof(TimedDestruction.Trigger), new System.Type[] { typeof(float) })]
    internal static class FragmentMade
    {
        private static void Postfix(TimedDestruction __instance) => ShadowCache.Timed(__instance);
    }

    [HarmonyPatch(typeof(EffectList), nameof(EffectList.Create))]
    internal static class EffectsMade
    {
        private static void Postfix(GameObject[] __result) => ShadowCache.EffectsCreated(__result);
    }

}
