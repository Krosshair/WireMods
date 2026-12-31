using UnityEngine;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // A light's finished cached shadow cube, for the bounced light (SkyRuntime.cs) to be blocked
        // by what blocks the light on screen. False while it has none.
        internal static bool MapOf(Light light, out Vector3 center, out float range, out int tier, out int cube, out int stamp)
        {
            center = default; range = 0f; tier = cube = stamp = 0;
            ShadowCache c = Instance;
            if (c == null || !c._active || !ByLight.TryGetValue(light, out Tracked t)) return false;
            int sl = t.Slot;
            if (sl < 0 || !t.Ready || t.Fade < 1f || c._mapTier[sl] < 0f) return false;
            center = t.CacheCenter;
            range = t.NativeCacheRange;
            tier = (int)c._mapTier[sl];
            cube = (int)c._mapCube[sl];
            if (t.DirtyFaces == 0 && t.Face < 0) t.ToldStamp = t.MapStamp; // (told once all its sides are drawn)
            stamp = t.ToldStamp;
            return true;
        }

        internal static Texture MapPool(int tier) => Instance != null ? Instance._pool[tier] : null;
    }
}
