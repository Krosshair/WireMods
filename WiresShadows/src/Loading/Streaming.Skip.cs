using System;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace WiresShadows
{
    // Valheim goes through everything round you 30 times a second to see what should come or go, also
    // when nothing has changed. A look that found nothing to make and nothing to take away finds the
    // same again until something is added to or taken from the zones it looked at, lets go of its
    // object, or you're in another zone: until then there's no look.
    internal static partial class Streaming
    {
        private static bool s_ready; // everything below is in place
        private static bool s_ours;  // the patches are in, so Community Patch's can be turned off
        private static bool s_idle, s_disturbed, s_looked;
        private static int s_waiting; // of what the last look found missing, what can be made

        private static void Disturb() { s_idle = false; s_disturbed = true; }

        // nothing kept from before counts: the next removal goes through everything
        internal static void LookAfresh() { s_scene = null; s_more = false; }

        private static void SectorChanged(ZoneSystem.SectorIndex index)
        {
            if (!s_idle) { s_disturbed = true; return; }
            if (index.Sector != 0) // 0: also everything past the edge of the map
            {
                Vector2s at = ZoneSystem.IndexToSector(index.Sector);
                int far = s_distance.TotalSimulationDistance;
                if (Math.Abs(at.x - s_zone.x) > far || Math.Abs(at.y - s_zone.y) > far) return;
            }
            Disturb();
        }

        private static void CountWaiting()
        {
            s_looked = true;
            s_waiting = s_nearCount + Far.Count;
        }

        private static bool Unknown(ZNetScene scene, ZDO zdo) => zdo.GetPrefab() != 0 && !scene.HasPrefab(zdo.GetPrefab());

        [HarmonyPatch(typeof(ZNetScene), "CreateDestroyObjects")]
        private static class SkipLook
        {
            private static bool Prefix(ZNetScene __instance)
            {
                if (Plugin.UseShader.Value && s_idle && __instance == s_scene && ZoneSystem.GetZone(ZNet.instance.GetReferencePosition()) == s_zone &&
                    ZNet.instance.GetSyncedSimulationDistance().Equals(s_distance)) return false;
                s_idle = s_disturbed = s_looked = false;
                s_listed = Changed.Count; // the lists are made next
                return true;
            }

            private static void Postfix(bool __runOriginal)
            {
                if (__runOriginal) s_idle = s_ready && s_looked && s_waiting == 0 && !s_more && !s_disturbed && Changed.Count == 0;
            }
        }

        [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.AddToSector))]
        private static class Added { private static void Postfix(ZDO zdo, ZoneSystem.SectorIndex sectorIndex) { MayLeave(zdo); SectorChanged(sectorIndex); } }

        [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.RemoveFromSector))]
        private static class Taken { private static void Postfix(ZoneSystem.SectorIndex sectorIndex) => SectorChanged(sectorIndex); }

        [HarmonyPatch(typeof(ZDO), nameof(ZDO.SetDistant))]
        private static class ShownFurther { private static void Postfix(ZDO __instance) { MayLeave(__instance); Disturb(); } }

        // as another player's change to it comes in
        [HarmonyPatch(typeof(ZDO), nameof(ZDO.Deserialize))]
        private static class Told
        {
            private static void Prefix(ZDO __instance, out bool __state) => __state = __instance.Distant;
            private static void Postfix(ZDO __instance, bool __state)
            {
                if (__instance.Distant != __state) { MayLeave(__instance); Disturb(); }
            }
        }

        // one made here can be out of range already
        [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.AddInstance))]
        private static class Appeared { private static void Postfix(ZDO zdo) { MayLeave(zdo); Disturb(); } }

        // its object is gone, the ZDO may still be there: made again
        [HarmonyPatch(typeof(ZNetView), nameof(ZNetView.ResetZDO))]
        private static class ObjectGone { private static void Postfix() => Disturb(); }

        // ---- the same things in Valheim Community Patch

        private const string Vcp = "MidnightsFX.ValheimCommunityPatch";
        private static readonly string[] VcpFixes = { "SceneIdleSkipPatch", "SpawnQueueCachePatch", "ZoneDiffRemovalPatch", "RemoveSweepPacingPatch" };

        // As a world starts, when every mod is there
        [HarmonyPatch(typeof(ZNetScene), "Awake")]
        private static class WorldStarts
        {
            private static void Postfix()
            {
                s_idle = false;
                s_ready = Ours(typeof(ZNetScene), "CreateDestroyObjects") && Ours(typeof(ZNetScene), "CreateObjects") &&
                    Ours(typeof(ZNetScene), "RemoveObjects") && Ours(typeof(ZDOMan), "AddToSector") && Ours(typeof(ZDOMan), "RemoveFromSector") &&
                    Ours(typeof(ZDO), "SetDistant") && Ours(typeof(ZNetView), "ResetZDO") && Ours(typeof(ZDO), "Deserialize") &&
                    Ours(typeof(ZNetScene), "AddInstance");
                // something here changed with a Valheim update: Community Patch's stay on
                s_ours = s_ready;
                if (!s_ready) { Plugin.Log.LogWarning("Object loading isn't what this mod expects: every check is made, as Valheim does."); return; }
                if (Plugin.UseShader.Value) TurnOffVcp();
                // a mod that decides itself what stays loaded, for reasons that can't be seen here
                s_ready = !Others(typeof(ZNetScene), "CreateDestroyObjects") && !Others(typeof(ZDOMan), "FindSectorObjects") &&
                    !Others(typeof(ZNetScene), "RemoveObjects");
            }
        }

        private static bool Ours(Type type, string method)
        {
            Patches there = Harmony.GetPatchInfo(AccessTools.Method(type, method));
            return there != null && there.Owners.Contains(Plugin.Guid);
        }

        private static bool Others(Type type, string method)
        {
            Patches there = Harmony.GetPatchInfo(AccessTools.Method(type, method));
            if (there != null)
                foreach (string owner in there.Owners)
                    if (owner != Plugin.Guid && owner != Vcp) return true;
            return false;
        }

        // "Enabled" switched on in a world: ours run from here
        internal static void SwitchedOn()
        {
            if (s_ours) TurnOffVcp();
        }

        // It lets other mods turn off single fixes for the session. One it can't turn off still works with this.
        private static void TurnOffVcp()
        {
            if (!Chainloader.PluginInfos.TryGetValue(Vcp, out var info) || info.Instance == null) return;
            try
            {
                Type api = info.Instance.GetType().Assembly.GetType("ValheimCommunityPatch.APIReceiver");
                MethodInfo state = AccessTools.Method(api, "GetFixState", new[] { typeof(string) });
                MethodInfo off = AccessTools.Method(api, "DisableFix", new[] { typeof(string), typeof(string) });
                if (state == null || off == null) return;
                foreach (string fix in VcpFixes)
                    if ((int)state.Invoke(null, new object[] { fix }) == 1) // on
                        off.Invoke(null, new object[] { fix, "Wire's Shadows spreads and skips object loading itself" });
            }
            catch (Exception e) { Plugin.Log.LogWarning("Couldn't turn off Community Patch's object loading: " + e.GetBaseException().Message); }
        }
    }
}
