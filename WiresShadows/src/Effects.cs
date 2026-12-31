using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{
    // Many of Valheim's pieces, ships and creatures list their flames, glows, smoke and splashes in
    // their closest detail level only, so those switch on as you walk up (the artisan table's blue
    // glow at about 20 m). They are put in every level the thing itself is drawn at, once, on the
    // prefabs.
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    internal static class Effects
    {
        private static void Postfix(ZNetScene __instance)
        {
            foreach (GameObject prefab in __instance.m_prefabs)
                if (prefab != null)
                    foreach (LODGroup group in prefab.GetComponentsInChildren<LODGroup>(true))
                        Keep(group);
        }

        internal static void Keep(LODGroup group)
        {
            LOD[] levels = group.GetLODs();
            bool changed = false;
            for (int i = 0; i + 1 < levels.Length; i++)
                foreach (Renderer r in levels[i].renderers)
                {
                    if (!(r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer)) continue;
                    for (int j = i + 1; j < levels.Length; j++)
                    {
                        Renderer[] there = levels[j].renderers;
                        if (System.Array.IndexOf(there, r) >= 0) continue;
                        System.Array.Resize(ref there, there.Length + 1);
                        there[there.Length - 1] = r;
                        levels[j].renderers = there;
                        changed = true;
                    }
                }
            if (changed) group.SetLODs(levels);
        }
    }
}
