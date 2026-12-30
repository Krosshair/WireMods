using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimWirePatches
{
    // Ashlands grass is tinted by a small texture laid over the world. It's white except for a
    // few black pixels in one corner, so blades swaying across them flick black.
    [HarmonyPatch(typeof(ZoneSystem), "SetupLocations")]
    internal static class AshGrass
    {
        private const string MaterialName = "grasscross_ashlands_short";
        private static readonly int Tint = Shader.PropertyToID("_TerrainColorTex");
        private static Material _material;
        private static Texture _original;
        private static Texture2D _clean;

        // The Ashlands grass is in one of the location lists, which are added to the grass here.
        private static void Postfix()
        {
            if (!ClutterSystem.instance) return;
            foreach (ClutterSystem.Clutter clutter in ClutterSystem.instance.m_clutter)
            {
                InstanceRenderer grass = clutter.m_prefab ? clutter.m_prefab.GetComponent<InstanceRenderer>() : null;
                if (!grass || !grass.m_material || grass.m_material.name != MaterialName) continue;
                if (_material != grass.m_material)
                {
                    _material = grass.m_material;
                    _original = _material.GetTexture(Tint);
                }
                Apply();
                return;
            }
        }

        // Changed on the game's own material, so grass drawn by other mods from it gets it too.
        internal static void Apply()
        {
            if (!_material || !_original) return;
            if (!Plugin.AshlandsGrass.Value)
            {
                // Off, only our own texture is taken back: Valheim Community Patch may have put its own there.
                if (_clean && _material.GetTexture(Tint) == _clean) _material.SetTexture(Tint, _original);
                return;
            }
            if (!_clean) _clean = WithoutBlack(_original);
            _material.SetTexture(Tint, _clean);
        }

        private static Texture2D WithoutBlack(Texture source)
        {
            // The game's texture can't be read directly, so it's drawn and read back.
            RenderTexture target = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(source, target);
            RenderTexture.active = target;
            var copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false)
            { name = source.name, filterMode = source.filterMode, wrapMode = source.wrapMode };
            copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);

            Color32[] pixels = copy.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
                if (pixels[i].r + pixels[i].g + pixels[i].b < 150)
                    pixels[i] = new Color32(255, 255, 255, pixels[i].a);
            copy.SetPixels32(pixels);
            copy.Apply(false, true);
            return copy;
        }
    }
}
