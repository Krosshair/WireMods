using UnityEngine;

namespace WiresShadows.Reflections
{
    // Use Valheim's loaded splash artwork. Never duplicate its asset bundles.
    internal static class RainArtwork
    {
        private static Texture s_ring,s_normal;
        internal static Texture Ring => s_ring;
        internal static Texture Normal => s_normal;
        // From the prefabs that wear it, which Valheim has loaded from the start: the longship's wake has the
        // ring, the serpent's surfacing the thin ring with its slope.
        internal static bool Resolve()
        {
            if (s_ring != null && s_normal != null) return true;
            if (ZNetScene.instance == null) return false;
            if (s_ring == null) s_ring = Of("Karve", "water_ring", "_MainTex");
            if (s_normal == null) s_normal = Of("vfx_serpent_attack_trigger", "water_ring_thin", "_BumpMap");
            return s_ring != null;
        }
        private static Texture Of(string prefab, string material, string property)
        {
            GameObject go = ZNetScene.instance.GetPrefab(prefab);
            if (go == null) return null;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                foreach (Material m in r.sharedMaterials)
                    if (m != null && m.name == material && m.HasProperty(property)) return m.GetTexture(property);
            return null;
        }
        internal static void Release()
        {
            s_ring=s_normal=null;
        }
    }
}
