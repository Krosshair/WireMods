using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // After a portal the game only waits for your own zone; the rest of a base appears afterwards, 10
    // objects a frame (ZNetScene.CreateObjects). Rendering a light's map as the pieces round it appear
    // would render the same lights over and over while the base comes in, so a map waits until
    // everything its light reaches exists, then is rendered once. What's missing in a zone is listed
    // once, and struck off as Valheim makes it (AreaArrivals). Never longer than 15 s, the game's own
    // give-up time for a portal (Player.UpdateTeleport), in case something there never appears.
    internal sealed partial class ShadowCache
    {
        private const float AreaGiveUp = 15f;
        private sealed class AreaState { internal bool Zone; internal Vector2s Mine; internal readonly HashSet<ZDO> Missing = new HashSet<ZDO>(); }
        private static bool s_arrived; // something waited for has come in since the last frame
        private static readonly Dictionary<Vector2s, AreaState> Areas = new Dictionary<Vector2s, AreaState>();

        private static bool AreaLoaded(Vector3 p, float reach)
        {
            if (ZNetScene.instance == null || ZoneSystem.instance == null) return true;
            Vector2s zone = ZoneSystem.GetZone(p);
            Vector2s mine = ZoneSystem.GetZone(ZNet.instance.GetReferencePosition());
            if (!Areas.TryGetValue(zone, out AreaState s) || !s.Mine.Equals(mine))
            {
                if (s == null)
                {
                    if (Areas.Count > 256) Areas.Clear();
                    Areas[zone] = s = new AreaState();
                }
                s.Mine = mine;
                ListMissing(zone, s);
            }
            if (!s.Zone) return false;
            float within = (reach + UrgentMargin) * (reach + UrgentMargin);
            foreach (ZDO missing in s.Missing)
                if (missing.IsValid() && (missing.GetPosition() - p).sqrMagnitude < within) return false;
            return true;
        }

        // The game's ZNetScene.IsAreaReady, with a list of its own. The game's fills ZNetScene's own
        // working list (m_tempCurrentObjects), the one its streaming is in the middle of using while it
        // creates objects (CreateDestroyObjects: create from it, then remove whatever isn't on it), and a
        // light switching on as its piece appears renders at once (LightLod.OnEnable), from inside that.
        // Emptying and refilling it with a smaller area there would make the game remove everything that
        // dropped off it and stream it back in.
        private static readonly List<ZDO> AreaObjects = new List<ZDO>();
        private static readonly System.Func<ZNetScene, ZDO, bool> PrefabValid =
            HarmonyLib.AccessTools.MethodDelegate<System.Func<ZNetScene, ZDO, bool>>(HarmonyLib.AccessTools.Method(typeof(ZNetScene), "IsPrefabZDOValid"));
        private static void ListMissing(Vector2s zone, AreaState s)
        {
            ZNetScene scene = ZNetScene.instance;
            s.Missing.Clear();
            s.Zone = ZDOMan.instance == null || ZoneSystem.instance.IsZoneLoaded(zone);
            if (ZDOMan.instance == null || !s.Zone) return;
            AreaObjects.Clear();
            ZDOMan.instance.FindSectorObjects(zone, new SimulationDistance(1, 0), AreaObjects);
            SimulationDistance loaded = ZNet.instance.GetSyncedSimulationDistance();
            foreach (ZDO zdo in AreaObjects)
                if (PrefabValid(scene, zdo) && scene.FindInstance(zdo) == null &&
                    Loads(loaded, s.Mine, ZoneSystem.GetZone(zdo.GetPosition()))) s.Missing.Add(zdo);
            AreaObjects.Clear();
        }

        // Whether the game makes a zone's objects with you standing in "mine" (ZDOMan.FindSectorObjects).
        // What it doesn't isn't waited for: a light near the edge of the loaded area would otherwise sit
        // out the whole 15 s for neighbours that never come.
        private static bool Loads(SimulationDistance loaded, Vector2s mine, Vector2s zone)
        {
            int near = loaded.NearSimulationDistance;
            return Mathf.Abs(zone.x - mine.x) <= near && Mathf.Abs(zone.y - mine.y) <= near &&
                (loaded.IsClassic || zone.Equals(mine) || ZoneSystem.instance.ZonesWithinRadius(mine, zone, near));
        }

        // Valheim made an object, or finished a zone: the maps waiting are asked again this frame.
        internal static void Arrived(ZDO zdo)
        {
            if (Areas.Count == 0) return;
            Vector2s at = ZoneSystem.GetZone(zdo.GetPosition());
            // (an area's list holds its neighbour zones' objects too)
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    if (Areas.TryGetValue(new Vector2s(at.x + x, at.y + y), out AreaState s) && s.Missing.Remove(zdo)) s_arrived = true;
        }

        // Another player's object heard of: waited for too, if it is one Valheim will make here.
        internal static void Heard(ZDO zdo)
        {
            if (Areas.Count == 0 || ZNetScene.instance == null || ZNetScene.instance.FindInstance(zdo) != null || !PrefabValid(ZNetScene.instance, zdo)) return;
            Vector2s at = ZoneSystem.GetZone(zdo.GetPosition());
            SimulationDistance loaded = ZNet.instance.GetSyncedSimulationDistance();
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    if (Areas.TryGetValue(new Vector2s(at.x + x, at.y + y), out AreaState s) && s.Zone && Loads(loaded, s.Mine, at)) s.Missing.Add(zdo);
        }

        internal static void ZoneArrived(Vector2s zone)
        {
            if (!Areas.TryGetValue(zone, out AreaState s) || s.Zone) return;
            Areas.Remove(zone);
            s_arrived = true;
        }

        private void AfterArrivals()
        {
            if (!s_arrived) return;
            s_arrived = false;
            bool waiting = false;
            foreach (Tracked t in _slots)
                if (t != null && t.WaitSince >= 0f) { t.WaitUntil = 0f; waiting = true; }
            if (waiting) WakeRenders();
        }

        // A map about to be rendered: false (and tried again when something arrives) while its area is still coming in.
        private static bool ReadyToRender(Tracked t)
        {
            if (t.Light == null) return true;
            if (AreaLoaded(t.Light.transform.position, Range(t))) { t.WaitSince = -1f; return true; }
            if (t.WaitSince < 0f) t.WaitSince = Time.time;
            // given up stays given up: the search that follows takes frames, and each would wait anew
            if (Time.time - t.WaitSince >= AreaGiveUp) return true;
            t.WaitUntil = t.WaitSince + AreaGiveUp;
            return false;
        }
    }
}

