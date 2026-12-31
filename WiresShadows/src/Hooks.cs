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

    // What else moves an item lying still, each told by Valheim as it does it: the pull to whoever picks
    // it up, its own ground check lifting it, and another player's move arriving.
    [HarmonyPatch(typeof(ItemDrop), nameof(ItemDrop.CanPickup))]
    internal static class ItemPulled
    {
        private static void Postfix(ItemDrop __instance, bool __result) { if (__result) ShadowCache.ItemStirred(__instance); }
    }

    [HarmonyPatch(typeof(ItemDrop), "TerrainCheck")]
    internal static class ItemLifted
    {
        private static void Postfix(ItemDrop __instance) => ShadowCache.ItemStirred(__instance);
    }

    [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.AddInstance))]
    internal static class ObjectMade
    {
        private static void Postfix(ZDO zdo) => ShadowCache.Arrived(zdo);
    }

    [HarmonyPatch(typeof(ZoneSystem), "PokeLocalZone")]
    internal static class ZoneMade
    {
        private static void Postfix(Vector2s __0, bool __result) { if (__result) ShadowCache.ZoneArrived(__0); }
    }

    [HarmonyPatch(typeof(ZoneSystem), nameof(ZoneSystem.UnsetLoadingInZone))]
    internal static class ZoneLoadedIn
    {
        private static void Postfix(ZDO zdo) => ShadowCache.ZoneArrived(zdo.GetSector());
    }

    [HarmonyPatch(typeof(ZDO), nameof(ZDO.Deserialize))]
    internal static class ZdoHeard
    {
        private static void Postfix(ZDO __instance)
        {
            ShadowCache.Heard(__instance);
            ZNetView view = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(__instance) : null;
            if (view != null && view.TryGetComponent(out ItemDrop item)) ShadowCache.ItemStirred(item);
        }
    }

    // Unity fires these when a dropped item is picked up or destroyed.
    // An attached component is more reliable than relying on a game-specific
    // pickup method, including modded item removal.
    internal sealed class DropLifecycle : MonoBehaviour
    {
        internal ItemDrop Item;
        private void OnCollisionEnter() => ShadowCache.ItemStirred(Item); // something hit it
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
            LampDistance.Again();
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

        private static void Postfix() { Sky.LightsChanged(); ShadowCache.RankAgain(); }
    }

    // A portal's lamp (and others that fade) is switched by its own fade, not by the lamp's distance.
    [HarmonyPatch(typeof(EffectFade), "Update")]
    internal static class LampFaded
    {
        private static void Prefix(Light ___m_light, out bool __state) => __state = ___m_light && ___m_light.enabled;
        private static void Postfix(Light ___m_light, bool __state)
        {
            if ((___m_light && ___m_light.enabled) != __state) Sky.LightsChanged();
        }
    }

    // Valheim grows a lamp from nothing over a second the first time it lights it, but one put out
    // keeps its range and is back at full at once. Set back, it comes on the same way every time.
    [HarmonyPatch(typeof(LightLod), "OnDisable")]
    internal static class LampRelight
    {
        private static void Postfix(LightLod __instance, Light ___m_light)
        {
            if (!Plugin.UseShader.Value || !__instance.m_lightLod || !___m_light) return;
            ___m_light.range = 0f;
            ___m_light.enabled = false;
        }
    }

    // Valheim looks at a lamp's distance once a second, so one can come on or go off that late. The moment
    // you cross its distance its own update is started again, which looks at once.
    internal static class LampDistance
    {
        private static HashSet<LightLod> s_lamps;
        private static Vector3 s_from;
        private static float s_room = -1f; // how far you can go from there without crossing any lamp's distance

        internal static void Again() => s_room = -1f;

        internal static void Tick()
        {
            if (!Plugin.UseShader.Value) return;
            Camera view = Utils.GetMainCamera();
            if (view == null) return;
            Vector3 now = GameCamera.InFreeFly() || Player.m_localPlayer == null ? view.transform.position : Player.m_localPlayer.transform.position;
            if (s_room >= 0f && (now - s_from).sqrMagnitude <= s_room * s_room) return;
            if (s_lamps == null) s_lamps = (HashSet<LightLod>)AccessTools.Field(typeof(LightLod), "m_lights").GetValue(null);
            float room = float.MaxValue;
            foreach (LightLod lamp in s_lamps)
            {
                if (!lamp.m_lightLod || !lamp.isActiveAndEnabled) continue;
                Vector3 at = lamp.transform.position;
                float away = Vector3.Distance(now, at), reach = lamp.m_lightDistance;
                room = Mathf.Min(room, Mathf.Abs(away - reach));
                if (away < reach == Vector3.Distance(s_from, at) < reach) continue;
                lamp.StopCoroutine("UpdateLoop");
                lamp.StartCoroutine("UpdateLoop");
            }
            s_from = now;
            s_room = room;
        }
    }

    // Valheim switches lamps in its own update (by distance and by the light limit): the bounced light hears
    // of it the frame it happens.
    [HarmonyPatch]
    internal static class LampSwitched
    {
        private static System.Reflection.FieldInfo s_owner;
        private static readonly AccessTools.FieldRef<LightLod, Light> Of = AccessTools.FieldRefAccess<LightLod, Light>("m_light");

        private static System.Reflection.MethodBase TargetMethod()
        {
            var step = AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(LightLod), "UpdateLoop"));
            s_owner = AccessTools.Field(step.DeclaringType, "<>4__this");
            return step;
        }

        private static bool On(object loop) => s_owner.GetValue(loop) is LightLod lamp && lamp && Of(lamp) && Of(lamp).enabled;
        private static void Prefix(object __instance, out bool __state) => __state = On(__instance);
        private static void Postfix(object __instance, bool __state) 
        {
            if (On(__instance) == __state) return;
            Sky.LightsChanged();
            ShadowCache.RankAgain();
        }
    }

    // a glow that fades in and out (a portal's): heard when it starts, ends and reaches full
    [HarmonyPatch(typeof(EffectFade), "Update")]
    internal static class GlowFaded
    {
        private static void Prefix(float ___m_intensity, out float __state) => __state = ___m_intensity;

        private static void Postfix(float ___m_intensity, float __state, Light ___m_light)
        {
            if (!___m_light || ___m_intensity == __state) return;
            if (__state <= 0f || ___m_intensity <= 0f || ___m_intensity >= 1f) Sky.LightsChanged();
        }
    }

    // a dropped or worn item's glow set to its quality
    [HarmonyPatch(typeof(ParticleIntensityScaler), nameof(ParticleIntensityScaler.ApplyIntensity))]
    internal static class GlowScaled
    {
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
