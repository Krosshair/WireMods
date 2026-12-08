using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace WiresAcoustics
{
    // Piggyback on Valheim's own build/door lifetime events rather than
    // polling the world looking for changes. Room resamples immediately
    // when something changed; it still has a safety refresh for terrain
    // and other mods that bypass these hooks. Playing loops get their
    // wall check again too (Occlusion.WatchLoop).
    //
    // After a portal the game keeps loading a base in for a few seconds, 10 objects a frame
    // (ZNetScene.CreateObjects), and every piece appearing re-measured the room. While the area
    // round you is still coming in (ZNetScene.IsAreaReady, the check the portal itself waits on),
    // changes are held and done once when it's in. Looked at every 0.25 s; never held longer than
    // 15 s, the game's own give-up time for a portal (Player.UpdateTeleport).
    internal static class GeometryEvents
    {
        private const float Recheck = 0.25f, GiveUp = 15f;
        private static bool s_held;
        private static float s_heldSince, s_nextCheck;

        private static void Changed(Vector3 at, bool door, bool everywhere = false)
        {
            if (!Plugin.Enabled.Value) return;
            if (!s_held && AreaLoaded()) { Apply(at, everywhere, door); return; }
            if (!s_held) { s_held = true; s_heldSince = Time.time; }
        }

        // Near enough to matter: the room is measured out to Room.MaxDistance, so a piece further
        // off than that can't change it. Sounds are checked against where it was (Occlusion).
        private static void Apply(Vector3 at, bool everywhere, bool door)
        {
            if (everywhere) Area.InvalidateAll();
            if (everywhere || (at - Hearing.At).sqrMagnitude <= Room.MaxDistance * Room.MaxDistance) Room.Invalidate();
            Occlusion.WorldChanged(at, everywhere, door);
            // Shore geometry changes for terrain edits and global zone
            // reloads, not for door motion or ordinary piece placement.
            if (everywhere) Ocean.Invalidate();
        }

        // At most every 0.25 s: pieces appear up to 10 a frame while walking into new zones.
        private static bool s_loaded = true;
        private static float s_loadedAt = -1f;
        private static bool AreaLoaded()
        {
            float now = Time.time;
            if (now - s_loadedAt < Recheck) return s_loaded;
            s_loadedAt = now;
            s_loaded = AreaReady(Hearing.At);
            return s_loaded;
        }

        // The game's ZNetScene.IsAreaReady, with a list of its own. The game's fills ZNetScene's own
        // working list (m_tempCurrentObjects), the one its streaming is in the middle of using when a
        // piece appears (CreateDestroyObjects: create from it, then remove whatever isn't on it), and
        // this is asked from inside a piece appearing. Its list emptied and refilled with a smaller
        // area there, the game removed everything that had dropped off it and streamed it back in
        // the next frame: pieces vanishing and coming back.
        private static readonly List<ZDO> AreaObjects = new List<ZDO>();
        private static readonly System.Func<ZNetScene, ZDO, bool> PrefabValid =
            HarmonyLib.AccessTools.MethodDelegate<System.Func<ZNetScene, ZDO, bool>>(HarmonyLib.AccessTools.Method(typeof(ZNetScene), "IsPrefabZDOValid"));
        private static bool Patched(System.Reflection.MethodBase method)
        {
            if (method == null) return true;
            var info = Harmony.GetPatchInfo(method);
            return info != null && info.Owners.Count != 0;
        }
        // Evaluate at use, after other mods have installed their patches.
        private static readonly System.Reflection.MethodInfo ValidMethod =
            AccessTools.Method(typeof(ZNetScene), "IsPrefabZDOValid");
        private static readonly System.Reflection.MethodInfo PrefabMethod =
            AccessTools.Method(typeof(ZNetScene), "GetPrefab", new[] { typeof(int) });
        private static readonly System.Reflection.MethodInfo InstanceMethod =
            AccessTools.Method(typeof(ZNetScene), "FindInstance", new[] { typeof(ZDO) });
        private static readonly System.Reflection.MethodInfo HashMethod =
            AccessTools.Method(typeof(ZDO), "GetPrefab", System.Type.EmptyTypes);
        private static bool PatchedPrefabLookup => Patched(ValidMethod) || Patched(PrefabMethod) || Patched(HashMethod);
        private static bool PatchedInstanceLookup => Patched(InstanceMethod);
        internal static bool AreaReady(Vector3 point)
        {
            ZNetScene scene = ZNetScene.instance;
            if (scene == null || ZoneSystem.instance == null || ZDOMan.instance == null) return true;
            Vector2s zone = ZoneSystem.GetZone(point);
            if (!ZoneSystem.instance.IsZoneLoaded(zone)) return false;
            AreaObjects.Clear();
            ZDOMan.instance.FindSectorObjects(zone, new SimulationDistance(1, 0), AreaObjects);
            bool ready = true;
            bool pureLookups = !PatchedPrefabLookup && !PatchedInstanceLookup;
            foreach (ZDO zdo in AreaObjects)
                if (pureLookups
                    ? scene.FindInstance(zdo) == null && PrefabValid(scene, zdo)
                    : PrefabValid(scene, zdo) && scene.FindInstance(zdo) == null)
                { ready = false; break; }
            AreaObjects.Clear();
            return ready;
        }

        // From Room's tick: the held changes, once the area is in.
        // ---- Doors: followed while they swing ----
        // SetState comes before the leaf moves, so one check then hears the door as it was. While it
        // swings, the sounds round it are checked again each time the leaf has turned a step further
        // (each check sees the leaf where it really is, and the normal smoothing glides between them),
        // and once more when it stops. Nothing for a door at rest.
        private const float SwingStep = 15f;   // degrees the leaf turns between checks (picked: about 6 over a 90 degree swing)
        private const float SwingSettle = .2f; // s without turning: it has stopped (picked)
        private sealed class Swing { internal Door Door; internal Transform Leaf; internal Quaternion Checked, Last; internal float Still; }
        private static readonly List<Swing> Swings = new List<Swing>(4);

        private static void Follow(Door door)
        {
            Transform leaf = null;
            foreach (Transform t in door.GetComponentsInChildren<Transform>(true))
                if (t != door.transform && t.name == "door") { leaf = t; break; }
            if (leaf == null) return; // no moving part known: the check at SetState stays the only one
            foreach (Swing s in Swings) if (s.Door == door) { s.Still = Time.time; return; }
            Swings.Add(new Swing { Door = door, Leaf = leaf, Checked = leaf.rotation, Last = leaf.rotation, Still = Time.time });
        }

        private static void StepSwings(float now)
        {
            for (int i = Swings.Count - 1; i >= 0; i--)
            {
                Swing s = Swings[i];
                if (s.Door == null || s.Leaf == null) { Swings.RemoveAt(i); continue; }
                Quaternion r = s.Leaf.rotation;
                if (Quaternion.Angle(r, s.Last) > .1f) { s.Last = r; s.Still = now; }
                bool stopped = now - s.Still > SwingSettle;
                float turned = Quaternion.Angle(r, s.Checked);
                if (turned >= SwingStep || (stopped && turned > .1f))
                {
                    s.Checked = r;
                    Area.Invalidate(s.Door.transform);
                    Changed(s.Door.transform.position, true);
                }
                if (stopped) Swings.RemoveAt(i);
            }
        }

        internal static void Step(float now)
        {
            if (Swings.Count > 0) StepSwings(now);
            if (!s_held || now < s_nextCheck) return;
            s_nextCheck = now + Recheck;
            if (!AreaLoaded() && now - s_heldSince < GiveUp) return;
            s_held = false;
            Apply(Vector3.zero, true, true);
        }

        [HarmonyPatch(typeof(Piece), "Awake")]
        private static class Built
        {
            private static void Postfix(Piece __instance)
            {
                Area.Invalidate(__instance.transform);
                Changed(__instance.transform.position, false);
            }
        }

        [HarmonyPatch(typeof(Piece), "OnDestroy")]
        private static class Removed
        {
            private static void Prefix(Piece __instance)
            {
                Area.Invalidate(__instance.transform);
                Changed(__instance.transform.position, false);
            }
        }

        // Geometry beyond build pieces/doors can change without listener
        // movement. Use the same invalidation path to keep the room and
        // nearby active sounds synchronized with destructible scenery.
        [HarmonyPatch(typeof(TerrainComp), "ApplyOperation")]
        private static class TerrainEdited
        {
            private static void Postfix(TerrainComp __instance)
            {
                if (__instance != null) Changed(__instance.transform.position, false, true);
            }
        }

        // MineRock5 changes individual collider regions without destroying
        // its GameObject. A destroy-only hook cannot catch partial mining.
        [HarmonyPatch(typeof(MineRock5), "RPC_SetAreaHealth")]
        private static class MineRockAreaChanged
        {
            private static void Postfix(MineRock5 __instance)
            {
                if (__instance != null) Changed(__instance.transform.position, false, true);
            }
        }

        [HarmonyPatch(typeof(Destructible), "DestroyNow")]
        private static class SceneryDestroyed
        {
            private static void Prefix(Destructible __instance)
            {
                if (__instance == null) return;
                Area.Invalidate(__instance.transform);
                Changed(__instance.transform.position, false);
            }
        }

        [HarmonyPatch(typeof(Door), "SetState")]
        private static class DoorChanged
        {
            private static void Postfix(Door __instance)
            {
                Area.Invalidate(__instance.transform);
                Changed(__instance.transform.position, true);
                Follow(__instance);
            }
        }
    }
}
