using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows.Reflections
{
    // All of Valheim's water shader stays as it is but for the one pass that draws the water under the sun: that one is switched off on Valheim's water, and a copy of
    // it is drawn in its place, as a second material on the same water (tools/make_glint_pass.py). The copy reflects the
    // mod's sky (_WireSkyAt and _WireLiveSky, SkyRaster.cs) and what's on screen (_WireWet, Water.cs), can dim
    // the glint (red of _WireGlint) and can add rain rings (_WireRainSlope, and their light in the rest of _WireGlint). Direct3D 11 only: elsewhere it all stays Valheim's.
    internal static class SunPass
    {
        private const string Sun = "ForwardBase", Torches = "ForwardAdd";
        private static Shader s_shader, s_bent, s_flat; // with what's under the water bent by its depth, and as Valheim bends it
        private static bool s_loaded, s_check, s_leaving;
        private static int s_zones;
        private static readonly Dictionary<Renderer, Material> Ours = new Dictionary<Renderer, Material>();
        private static readonly List<Renderer> Gone = new List<Renderer>();
        private static readonly List<float> Depths = new List<float>(4);

        // without it nothing the mod works out can get into the water
        internal static bool Works { get { if (!s_loaded) Load(); return s_bent != null && s_flat != null; } }

        // the water in view changed: look for some that isn't done yet
        internal static void Check() => s_check = true;

        // Before the camera looks at what to draw: any later and the water would miss that pass for a frame.
        internal static void On(List<Renderer> distant)
        {
            s_leaving = false;
            if (!Works) return;
            Shader wanted = Settings.Refraction.Value ? s_bent : s_flat;
            if (wanted != s_shader) { Drop(true); s_shader = wanted; }
            List<WaterVolume> zones = WaterVolume.Instances;
            if (!s_check && zones.Count == s_zones) return;
            s_check = false;
            s_zones = zones.Count;
            Drop(false);
            for (int i = 0; i < zones.Count; i++)
                if (zones[i] != null) Add(zones[i].m_waterSurface);
            for (int i = 0; i < distant.Count; i++) Add(distant[i]);
        }

        // Back to all Valheim's, the next time a camera starts.
        internal static void Leave()
        {
            if (Ours.Count == 0 || s_leaving) return;
            s_leaving = true;
            Camera.onPreCull += Left;
        }

        private static void Left(Camera cam)
        {
            Camera.onPreCull -= Left;
            if (s_leaving) Drop(true);
            s_leaving = false;
        }

        private static void Load()
        {
            s_loaded = true;
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11) return;
            s_bent = Read("wireglint.bundle");
            s_flat = Read("wireflat.bundle");
        }

        private static Shader Read(string name)
        {
            AssetBundle bundle = Util.Bundle(name);
            Shader shader = bundle != null ? bundle.LoadAsset<Shader>("Assets/Shaders/Water.shader") : null;
            return shader != null && shader.isSupported ? shader : null;
        }

        private static void Add(Renderer r)
        {
            if (r == null || Ours.ContainsKey(r) || !Water.IsWater(r)) return;
            Material theirs = r.sharedMaterial;
            Depths.Clear();
            if (theirs.HasProperty("_depth")) theirs.GetFloatArray("_depth", Depths);
            if (Depths.Count < 4 && theirs.GetFloat("_IsLod") < 0.5f) { s_check = true; return; } // not set up yet (WaterVolume.Start)

            // Valheim's tessellation setting picks the version of its shader, ours follows it
            s_shader.maximumLOD = theirs.shader.maximumLOD;
            var ours = new Material(s_shader) { hideFlags = HideFlags.HideAndDontSave };
            Copy(theirs, ours);
            // these two aren't among the shader's listed values. (_WaterTime isn't either: that's read from the global one)
            if (Depths.Count >= 4) ours.SetFloatArray("_depth", Depths);
            if (theirs.HasProperty("_UseGlobalWind")) ours.SetFloat("_UseGlobalWind", theirs.GetFloat("_UseGlobalWind"));
            ours.renderQueue = theirs.renderQueue - 1; // under the light of torches, which Valheim's still adds
            ours.SetShaderPassEnabled(Torches, false);
            theirs.SetShaderPassEnabled(Sun, false);
            r.sharedMaterials = new[] { theirs, ours };
            Ours[r] = ours;
        }

        private static void Copy(Material from, Material to)
        {
            Shader s = to.shader;
            for (int i = 0; i < s.GetPropertyCount(); i++)
            {
                int id = s.GetPropertyNameId(i);
                if (!from.HasProperty(id)) continue;
                switch (s.GetPropertyType(i))
                {
                    case ShaderPropertyType.Color: to.SetColor(id, from.GetColor(id)); break;
                    case ShaderPropertyType.Vector: to.SetVector(id, from.GetVector(id)); break;
                    case ShaderPropertyType.Texture:
                        to.SetTexture(id, from.GetTexture(id));
                        to.SetTextureScale(id, from.GetTextureScale(id));
                        to.SetTextureOffset(id, from.GetTextureOffset(id));
                        break;
                    default: to.SetFloat(id, from.GetFloat(id)); break;
                }
            }
        }

        // Hands the water back: all of it, or only what's gone with its zone.
        private static void Drop(bool all)
        {
            Gone.Clear();
            foreach (var pair in Ours)
            {
                if (pair.Key != null)
                {
                    if (!all) continue;
                    Material theirs = pair.Key.sharedMaterial;
                    if (theirs != null) theirs.SetShaderPassEnabled(Sun, true);
                    pair.Key.sharedMaterials = new[] { theirs };
                }
                Object.Destroy(pair.Value);
                Gone.Add(pair.Key);
            }
            for (int i = 0; i < Gone.Count; i++) Ours.Remove(Gone[i]);
            if (all) s_check = true;
        }

        // Valheim's tessellation setting can change while the water is ours.
        internal static void Follow(Shader theirs)
        {
            if (s_shader != null && s_shader.maximumLOD != theirs.maximumLOD) s_shader.maximumLOD = theirs.maximumLOD;
        }
    }
}
