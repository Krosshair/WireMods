using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{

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
            if (Item == null) return; // just added: ItemDropAwake lists it
            Instancing.RigidRegisterItem(Item);
            if (!ShadowCache.Items.Contains(Item)) ShadowCache.Items.Add(Item); // switched back on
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

    // Valheim fades a lamp in and out over a second; here its steps are taken FadeSeconds long.
    [HarmonyPatch(typeof(LightLod), "UpdateLoop", MethodType.Enumerator)]
    internal static class LampFade
    {
        private static float Step() => Time.deltaTime / (Plugin.UseShader.Value ? Plugin.FadeSeconds : 1f);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var real = AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime));
            foreach (CodeInstruction i in code)
            {
                if (i.Calls(real)) i.operand = AccessTools.Method(typeof(LampFade), nameof(Step));
                yield return i;
            }
        }
    }

    [HarmonyPatch(typeof(LightLod), "Awake")]
    internal static class LightLodAwake
    {
        private static void Postfix(LightLod __instance) => ShadowCache.Register(__instance);
    }

    [HarmonyPatch(typeof(LightLod), "OnEnable")]
    internal static class LightLodEnable
    {
        private static void Postfix(LightLod __instance)
        {
            ShadowCache.LightEnabled(__instance.GetComponent<Light>());
            Sky.LightsChanged();
        }
    }

    // a fire put out or a lamp switched: the bounced light reads the lights again the same frame
    [HarmonyPatch]
    internal static class LightSwitched
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(LightLod), "OnDisable");
            yield return AccessTools.Method(typeof(LightFlicker), "OnEnable");
            yield return AccessTools.Method(typeof(LightFlicker), "OnDisable");
        }

        private static void Postfix() => Sky.LightsChanged();
    }

    [HarmonyPatch(typeof(LightFlicker), "OnEnable")]
    internal static class LightningStrikes
    {
        private static void Postfix(LightFlicker __instance) => Sky.Flickering(__instance);
    }

    [HarmonyPatch(typeof(LightLod), "OnDestroy")]
    internal static class LightLodDestroy
    {
        private static void Prefix(LightLod __instance) => ShadowCache.Unregister(__instance);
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
