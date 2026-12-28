using UnityEngine;

namespace WiresShadows.Reflections
{
    // Use Valheim's loaded splash artwork. Never duplicate its asset bundles.
    internal static class RainArtwork
    {
        private static Texture s_ring,s_normal;
        private static float s_nextScan;
        internal static Texture Ring => s_ring;
        internal static Texture Normal => s_normal;
        internal static bool Resolve()
        {
            if(s_ring!=null && s_normal!=null)return true;
            if(Time.unscaledTime<s_nextScan)return s_ring!=null;
            s_nextScan=Time.unscaledTime+5f;
            foreach(Material mat in Resources.FindObjectsOfTypeAll<Material>())
            {
                if(mat==null)continue;
                if(mat.name=="water_ring" && mat.HasProperty("_MainTex"))s_ring=mat.GetTexture("_MainTex");
                if(mat.name=="water_ring_thin" && mat.HasProperty("_BumpMap"))s_normal=mat.GetTexture("_BumpMap");
            }
            if(s_ring==null||s_normal==null)
                foreach(Texture2D tex in Resources.FindObjectsOfTypeAll<Texture2D>())
                {
                    if(tex.name=="water_ring")s_ring=tex;
                    if(tex.name=="water_ring_n")s_normal=tex;
                }
            return s_ring!=null;
        }
        internal static void Release()
        {
            s_ring=s_normal=null;s_nextScan=0;
        }
    }
}
