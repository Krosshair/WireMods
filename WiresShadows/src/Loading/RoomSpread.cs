using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using SoftReferenceableAssets;

namespace WiresShadows
{
    // A saved crypt or camp is rebuilt whole in one frame whenever you come
    // back to it. One room per frame instead. Its zone stays marked as
    // loading until the last room is in, so nothing spawns into thin air.
    // Only the rebuild: the first generation is what gets saved to the world.
    [HarmonyPatch(typeof(DungeonGenerator), "OnRoomLoaded")]
    internal static class RoomSpread
    {
        private static readonly AccessTools.FieldRef<DungeonGenerator, int> Waiting =
            AccessTools.FieldRefAccess<DungeonGenerator, int>("m_roomsToLoad");
        private static readonly FieldInfo Rooms = AccessTools.Field(typeof(DungeonGenerator), "m_loadedRooms");
        private static readonly Type Data = AccessTools.Inner(typeof(DungeonGenerator), "RoomPlacementData");
        private static readonly FieldInfo Room = AccessTools.Field(Data, "m_roomData");
        private static readonly FieldInfo Position = AccessTools.Field(Data, "m_position");
        private static readonly FieldInfo Rotation = AccessTools.Field(Data, "m_rotation");
        private static readonly MethodInfo Place = AccessTools.Method(typeof(DungeonGenerator), "PlaceRoom",
            new[] { typeof(DungeonDB.RoomData), typeof(UnityEngine.Vector3), typeof(UnityEngine.Quaternion),
                typeof(RoomConnection), typeof(ZoneSystem.SpawnMode) });
        private static readonly MethodInfo Release = AccessTools.Method(typeof(DungeonGenerator), "ReleaseHeldReferences");

        private static bool Prefix(DungeonGenerator __instance, LoadResult result)
        {
            // Behind a loading screen nobody sees a hitch, so don't make it longer.
            Player player = Player.m_localPlayer;
            if (!Plugin.UseShader.Value || player == null || player.IsTeleporting())
                return true;
            if (result != LoadResult.Succeeded || __instance == null || __instance.gameObject == null)
                return false;
            if (--Waiting(__instance) <= 0)
                __instance.StartCoroutine(Build(__instance));
            return false;
        }

        private static IEnumerator Build(DungeonGenerator dungeon)
        {
            Array rooms = (Array)Rooms.GetValue(dungeon);
            foreach (object room in rooms)
            {
                DungeonDB.RoomData data = (DungeonDB.RoomData)Room.GetValue(room);
                if (data == null)
                    continue;
                Place.Invoke(dungeon, new[] { data, Position.GetValue(room), Rotation.GetValue(room),
                    null, (object)ZoneSystem.SpawnMode.Client });
                yield return null;
            }
            SnapToGround.SnappAll();
            Rooms.SetValue(dungeon, null);
            Release.Invoke(dungeon, null);
            Sky.Arrived(dungeon); // the walls are in now, for GI
        }
    }
}
