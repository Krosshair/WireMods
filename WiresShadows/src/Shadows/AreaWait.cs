using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // After a portal the game only waits for your own zone; the rest of a base appears afterwards, 10
    // objects a frame (ZNetScene.CreateObjects). Rendering a light's map as the pieces round it appear
    // would render the same lights over and over while the base comes in, so a map waits until the
    // game's own check says everything around the light exists (ZNetScene.IsAreaReady, the one the
    // portal waits on), then is rendered once. Checked at most every 0.25 s per zone (the
    // reassignment's own cadence). Never longer than 15 s, the game's own give-up time for a portal
    // (Player.UpdateTeleport), in case something there never appears.
    internal sealed partial class ShadowCache
    {
        private const float AreaRecheck = 0.25f, AreaGiveUp = 15f;
        private struct AreaState { internal bool Ready; internal float At; }
        private static readonly Dictionary<Vector2s, AreaState> Areas = new Dictionary<Vector2s, AreaState>();

        private static bool AreaLoaded(Vector3 p)
        {
            if (ZNetScene.instance == null || ZoneSystem.instance == null) return true;
            Vector2s zone = ZoneSystem.GetZone(p);
            float now = Time.time;
            if (Areas.TryGetValue(zone, out AreaState s) && now - s.At < AreaRecheck) return s.Ready;
            if (Areas.Count > 256) Areas.Clear();
            bool ready = AreaReady(zone);
            Areas[zone] = new AreaState { Ready = ready, At = now };
            return ready;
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
        private static bool AreaReady(Vector2s zone)
        {
            ZNetScene scene = ZNetScene.instance;
            if (ZDOMan.instance == null) return true;
            if (!ZoneSystem.instance.IsZoneLoaded(zone)) return false;
            AreaObjects.Clear();
            ZDOMan.instance.FindSectorObjects(zone, new SimulationDistance(1, 0), AreaObjects);
            SimulationDistance loaded = ZNet.instance.GetSyncedSimulationDistance();
            Vector2s mine = ZoneSystem.GetZone(ZNet.instance.GetReferencePosition());
            bool ready = true;
            foreach (ZDO zdo in AreaObjects)
                if (PrefabValid(scene, zdo) && scene.FindInstance(zdo) == null &&
                    Loads(loaded, mine, ZoneSystem.GetZone(zdo.GetPosition()))) { ready = false; break; }
            AreaObjects.Clear();
            return ready;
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

        // A map about to be rendered: false (and tried again later) while its area is still coming in.
        private static bool ReadyToRender(Tracked t)
        {
            if (t.Light == null) return true;
            if (AreaLoaded(t.Light.transform.position)) { t.WaitSince = -1f; return true; }
            if (t.WaitSince < 0f) t.WaitSince = Time.time;
            if (Time.time - t.WaitSince >= AreaGiveUp) { t.WaitSince = -1f; return true; }
            t.WaitUntil = Time.time + AreaRecheck;
            return false;
        }
    }
}

