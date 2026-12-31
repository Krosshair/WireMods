using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{
    // Valheim looks 30 times a second at what should be there (ZNetScene.CreateDestroyObjects). What
    // fell out of range goes in one frame, and what's missing is made in the frames it looks, none in
    // the ones between. Here both go at the pace Valheim makes things.
    internal static partial class Streaming
    {
        private const float LooksPerSecond = 30f; // ZNetScene.Update
        private const int Least = 10, LeastLoading = 100, Part = 100; // ZNetScene.CreateObjects and CreateObjectsSorted

        private delegate void Make(ZNetScene scene, List<ZDO> objects, int max, ref int created);
        private static readonly Make MakeNear = AccessTools.MethodDelegate<Make>(AccessTools.Method(typeof(ZNetScene), "CreateObjectsSorted"));
        private static readonly Make MakeDistant = AccessTools.MethodDelegate<Make>(AccessTools.Method(typeof(ZNetScene), "CreateDistantObjects"));
        private static readonly Func<ZNetScene, bool> InLoadingScreen =
            AccessTools.MethodDelegate<Func<ZNetScene, bool>>(AccessTools.Method(typeof(ZNetScene), "InLoadingScreen"));
        private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>> Instances =
            AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances");

        // ---- leaving

        // Valheim goes through everything loaded at every look for what's out of range. Something can
        // only be that after you changed zone, or if it moved, appeared or stopped being distant since:
        // here everything is gone through once per zone, and those few as they come.
        private static readonly List<ZDO> Changed = new List<ZDO>();
        private static readonly Queue<ZDO> Leaving = new Queue<ZDO>(); // out of range, not taken away yet
        // how many of the changes were there when this look's lists were made: one that comes while its
        // objects are being made can leave something the lists still have, so it waits for the next
        private static int s_listed;

        private static void MayLeave(ZDO zdo)
        {
            if (s_ready && zdo.Created && Plugin.UseShader.Value) Changed.Add(zdo);
        }

        // false: another mod has a say in what stays loaded, so Valheim's removal (or its) runs
        internal static bool Unload(ZNetScene scene, List<ZDO> near, List<ZDO> distant)
        {
            if (!s_ready || ZNet.instance == null) return false;
            Vector2s zone = ZoneSystem.GetZone(ZNet.instance.GetReferencePosition());
            SimulationDistance distance = ZNet.instance.GetSyncedSimulationDistance();
            bool all = scene != s_scene || zone != s_zone || !distance.Equals(s_distance);
            if (!all && s_listed == 0 && Leaving.Count == 0) return true;
            s_scene = scene; s_zone = zone; s_distance = distance;

            // Valheim's mark is the frame's last 8 bits: what's asked about is cleared first, or an old
            // mark can pass for this one
            Dictionary<ZDO, ZNetView> there = Instances(scene);
            byte mark = (byte)(Time.frameCount & 0xFF), other = (byte)(mark + 1);
            if (all) { Leaving.Clear(); foreach (ZDO zdo in there.Keys) zdo.TempRemoveEarmark = other; }
            for (int i = 0; i < s_listed; i++) Changed[i].TempRemoveEarmark = other;
            foreach (ZDO zdo in Leaving) zdo.TempRemoveEarmark = other;
            foreach (ZDO zdo in near) zdo.TempRemoveEarmark = mark;
            foreach (ZDO zdo in distant) zdo.TempRemoveEarmark = mark;
            if (all)
                foreach (ZDO zdo in there.Keys) { if (zdo.TempRemoveEarmark != mark) Leaving.Enqueue(zdo); }
            else
                for (int i = 0; i < s_listed; i++)
                    if (Changed[i].TempRemoveEarmark != mark && there.ContainsKey(Changed[i])) Leaving.Enqueue(Changed[i]);
            Changed.RemoveRange(0, s_listed);
            s_listed = 0;

            if (Leaving.Count > 0) ShadowCache.LightsStaying(mark);
            int now = Math.Max(Leaving.Count / Part, InLoadingScreen(scene) ? LeastLoading : Least);
            while (now > 0 && Leaving.Count > 0)
            {
                ZDO zdo = Leaving.Dequeue();
                if (zdo.TempRemoveEarmark == mark || !there.TryGetValue(zdo, out ZNetView view)) continue; // back, or gone
                if (view != null)
                {
                    // as ZNetScene.RemoveObjects
                    if (view.GetZDO() != null) view.ResetZDO(); // (one without would throw)
                    UnityEngine.Object.Destroy(view.gameObject);
                    if (!zdo.Persistent && zdo.IsOwner()) ZDOMan.instance.DestroyZDO(zdo);
                    now--;
                }
                there.Remove(zdo);
            }
            s_more = Leaving.Count > 0;
            return true;
        }

        // With another mod's say: between you changing zone and the last of what left gone, what's over a
        // round's share is put on the list of what stays, so whichever code does the removing leaves it
        // for a later round. Nothing is remembered: what is back in range by then stays.
        private static readonly List<ZDO> Out = new List<ZDO>();
        private static ZNetScene s_scene;
        private static Vector2s s_zone;
        private static SimulationDistance s_distance;
        private static bool s_more;
        internal static bool MoreLeaving => s_more;

        // How many were put on the list
        internal static int HoldBack(ZNetScene scene, List<ZDO> near, List<ZDO> distant)
        {
            if (ZNet.instance == null) return 0;
            Vector2s zone = ZoneSystem.GetZone(ZNet.instance.GetReferencePosition());
            SimulationDistance distance = ZNet.instance.GetSyncedSimulationDistance();
            if (!s_more && scene == s_scene && zone == s_zone && distance.Equals(s_distance)) return 0;
            s_scene = scene; s_zone = zone; s_distance = distance;
            byte mark = (byte)(Time.frameCount & 0xFF); // as RemoveObjects marks what's in range, right after this

            foreach (ZDO zdo in near) zdo.TempRemoveEarmark = mark;
            foreach (ZDO zdo in distant) zdo.TempRemoveEarmark = mark;
            Out.Clear();
            foreach (KeyValuePair<ZDO, ZNetView> there in Instances(scene))
                if (there.Key.TempRemoveEarmark != mark) Out.Add(there.Key);
            int now = Math.Max(Out.Count / Part, InLoadingScreen(scene) ? LeastLoading : Least);
            if (Out.Count > 0) ShadowCache.LightsStaying(mark);
            int held = Math.Max(Out.Count - now, 0);
            s_more = held > 0;
            for (int i = now; i < Out.Count; i++) distant.Add(Out[i]);
            Out.Clear();
            return held;
        }

        // ---- coming in

        private static ZDO[] s_near = new ZDO[256];
        private static double[] s_order = new double[256];
        private static ZDOID[] s_nearId = new ZDOID[256];
        private static readonly List<ZDO> Far = new List<ZDO>();
        private static readonly List<ZDOID> FarId = new List<ZDOID>();
        private static readonly List<ZDO> Turn = new List<ZDO>();
        private static int s_nearCount, s_perLook, s_frame = -1;
        private static float s_due;

        private static void Look(ZNetScene scene, List<ZDO> near, List<ZDO> distant)
        {
            // another player's game leaves what it has no prefab for lying there (the host removes it): no use trying
            bool guest = !ZNet.instance.IsServer();
            Vector3 eye = ZNet.instance.GetReferencePosition();
            int n = 0;
            foreach (ZDO zdo in near)
            {
                if (zdo.Created || guest && Unknown(scene, zdo)) continue;
                if (n == s_near.Length) { Array.Resize(ref s_near, n * 2); Array.Resize(ref s_order, n * 2); }
                s_near[n] = zdo;
                // ZNetScene.ZDOCompare: the kind first (terrain before pieces), then the nearest
                s_order[n++] = Utils.DistanceSqr(eye, zdo.GetPosition()) - (int)zdo.Type * 1e12;
            }
            if (n > 1) Array.Sort(s_order, s_near, 0, n);
            if (s_nearId.Length < s_near.Length) s_nearId = new ZDOID[s_near.Length];
            for (int i = 0; i < n; i++) s_nearId[i] = s_near[i].m_uid;
            if (n < s_nearCount) Array.Clear(s_near, n, s_nearCount - n);
            s_nearCount = n;
            Far.Clear(); FarId.Clear();
            foreach (ZDO zdo in distant)
                if (!zdo.Created && !(guest && Unknown(scene, zdo))) { Far.Add(zdo); FarId.Add(zdo.m_uid); }
            s_perLook = Math.Max(n / Part, Least);
        }

        private static void Forget()
        {
            Array.Clear(s_near, 0, s_nearCount);
            s_nearCount = 0; s_due = 0f;
            Far.Clear(); FarId.Clear();
        }

        // This frame's share of what a look makes. Destroyed since the look: its ZDO is empty, or
        // already someone else's.
        private static void MakeShare(ZNetScene scene)
        {
            s_frame = Time.frameCount;
            s_due += s_perLook * Mathf.Min(Time.deltaTime * LooksPerSecond, 1f);
            int share = (int)s_due;
            if (share == 0) return;
            s_due -= share;

            int made = 0;
            Turn.Clear();
            // no more than this at a time, or a hundredth of the list is over the share
            for (int i = 0; i < s_nearCount && Turn.Count < share * Part; i++)
                if (!s_near[i].Created && s_near[i].m_uid == s_nearId[i]) Turn.Add(s_near[i]);
            if (Turn.Count > 0) MakeNear(scene, Turn, share, ref made);
            bool any = Turn.Count > 0;
            if (made < share && Far.Count > 0)
            {
                Turn.Clear();
                for (int i = 0; i < Far.Count; i++)
                    if (!Far[i].Created && Far[i].m_uid == FarId[i]) Turn.Add(Far[i]);
                if (Turn.Count > 0) MakeDistant(scene, Turn, share - 1, ref made); // it goes one over
                any |= Turn.Count > 0;
            }
            Turn.Clear();
            if (!any) Forget();
        }

        [HarmonyPatch(typeof(ZNetScene), "CreateObjects")]
        private static class LookPatch
        {
            private static bool Prefix(ZNetScene __instance, List<ZDO> currentNearObjects, List<ZDO> currentDistantObjects)
            {
                // nobody sees a hitch behind a loading screen
                if (!Plugin.UseShader.Value || InLoadingScreen(__instance)) { Forget(); return true; }
                Look(__instance, currentNearObjects, currentDistantObjects);
                CountWaiting();
                if (s_nearCount == 0 && Far.Count == 0) { s_due = 0f; return false; }
                MakeShare(__instance);
                return false;
            }
        }

        [HarmonyPatch(typeof(ZNetScene), "Update")]
        private static class BetweenLooks
        {
            private static void Postfix(ZNetScene __instance)
            {
                if ((s_nearCount > 0 || Far.Count > 0) && s_frame != Time.frameCount) MakeShare(__instance);
            }
        }

        [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.Shutdown))]
        private static class Closed
        {
            private static void Postfix() { Forget(); Changed.Clear(); Leaving.Clear(); s_listed = 0; s_more = s_idle = false; s_scene = null; }
        }
    }

    // What unloads with its zone, told apart from what's broken or picked up: both let go of their ZDO
    // (ZNetView.ResetZDO), only this does it inside RemoveObjects, whoever's version of that runs.
    [HarmonyPatch(typeof(ZNetScene), "RemoveObjects")]
    internal static class StreamingRemoval
    {
        // What the last round took out of the scene: gone at the end of that frame, forgotten at the next round.
        private static readonly HashSet<Component> Unloaded = new HashSet<Component>();
        private static readonly List<(Piece, int)> Pieces = new List<(Piece, int)>();
        private static bool s_removing;
        internal static bool IsUnloading(Component c) =>
            !ReferenceEquals(c, null) && Unloaded.Contains(c);

        private static bool Prefix(ZNetScene __instance, List<ZDO> currentNearObjects, List<ZDO> currentDistantObjects, out int __state)
        {
            if (Unloaded.Count > 0) Unloaded.Clear();
            s_removing = true;
            __state = 0;
            if (!Plugin.UseShader.Value) { Streaming.LookAfresh(); return true; }
            if (Streaming.Unload(__instance, currentNearObjects, currentDistantObjects)) return false;
            __state = Streaming.HoldBack(__instance, currentNearObjects, currentDistantObjects);
            return true;
        }

        private static void Finalizer(List<ZDO> currentDistantObjects, int __state)
        {
            s_removing = false;
            if (__state > 0) currentDistantObjects.RemoveRange(currentDistantObjects.Count - __state, __state);
            ShadowCache.Leaving(Pieces);
            Pieces.Clear();
        }

        [HarmonyPatch(typeof(ZNetView), nameof(ZNetView.ResetZDO))]
        private static class LetGo
        {
            private static void Prefix(ZNetView __instance)
            {
                if (!s_removing) return;
                if (__instance.TryGetComponent(out Piece piece)) { Unloaded.Add(piece); Pieces.Add((piece, Parts.TypeOf(__instance))); }
                if (__instance.TryGetComponent(out ItemDrop item)) Unloaded.Add(item);
                if (__instance.TryGetComponent(out Sky.SkyThing seen)) Unloaded.Add(seen);
            }
        }
    }
}
