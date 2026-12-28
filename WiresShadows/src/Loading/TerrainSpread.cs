using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{
    // Terrain pieces waiting to be rebuilt all go in the same frame. One per
    // frame instead, the rest keep waiting their turn.
    [HarmonyPatch(typeof(Heightmap), nameof(Heightmap.CustomLateUpdate))]
    internal static class TerrainSpread
    {
        private static int _usedFrame = -1;

        private static bool Prefix(Heightmap __instance)
        {
            if (!Plugin.UseShader.Value || !__instance.HaveQueuedRebuild())
                return true;
            if (_usedFrame == Time.frameCount)
                return false;
            _usedFrame = Time.frameCount;
            return true;
        }
    }
}
