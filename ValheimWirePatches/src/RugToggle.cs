using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimWirePatches
{
    internal static partial class RugFloor
    {
        private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>> s_instances =
            AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances");

        // The setting was flipped: move the prefabs, then unload the rugs around you the way Valheim
        // does when you walk away, so they come straight back from the moved prefabs.
        internal static void Toggle()
        {
            Place(Plugin.RugsOnFloor.Value);
            ZNetScene scene = ZNetScene.instance;
            if (scene == null) return;

            var rugs = new HashSet<int>();
            foreach (GameObject prefab in s_done)
                if (prefab != null) rugs.Add(prefab.name.GetStableHashCode());

            Dictionary<ZDO, ZNetView> instances = s_instances(scene);
            var loaded = new List<KeyValuePair<ZDO, ZNetView>>();
            foreach (KeyValuePair<ZDO, ZNetView> pair in instances)
                if (pair.Value != null && pair.Key.Persistent && rugs.Contains(pair.Key.GetPrefab()))
                    loaded.Add(pair);
            foreach (KeyValuePair<ZDO, ZNetView> pair in loaded)
            {
                pair.Value.ResetZDO();
                Object.Destroy(pair.Value.gameObject);
                instances.Remove(pair.Key);
            }
        }
    }
}
