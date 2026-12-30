using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Global illumination on particles. Smoke, mist, dust, rain and splashes are drawn after the light
    // buffer is done, so they kept Valheim's one ambient colour: a grey cloud in a dark room. While GI
    // is on their materials get shaders that read its probes at each particle's corners (WireGi.cginc).
    // Nothing follows the particles themselves: a material is looked at once, when the world starts or
    // when a location that brings it along arrives.
    internal static class GiParticles
    {
        internal static Shader Smoke, Splash;
        private static bool s_on;
        // Valheim's shader, and ours for it (null: not one of these)
        private static readonly Dictionary<Shader, Shader> s_ours = new Dictionary<Shader, Shader>();
        private static readonly Dictionary<Material, Shader> s_swapped = new Dictionary<Material, Shader>();
        private static readonly HashSet<int> s_seen = new HashSet<int>();
        private static readonly List<Renderer> s_renderers = new List<Renderer>();
        private static readonly List<Material> s_materials = new List<Material>();

        internal static void Set(bool on)
        {
            if (on == s_on) return;
            s_on = on;
            if (on) { All(); return; }
            foreach (KeyValuePair<Material, Shader> kv in s_swapped)
                if (kv.Key != null) Give(kv.Key, kv.Value);
            s_swapped.Clear();
            s_seen.Clear();
            ShadowCache.LitWeatherOnly();
        }

        // everything loaded now; what was swapped before stays noted, so it can go back
        private static void All()
        {
            s_seen.Clear();
            foreach (ParticleSystemRenderer r in Resources.FindObjectsOfTypeAll<ParticleSystemRenderer>()) Take(r);
            foreach (Smoke puff in Resources.FindObjectsOfTypeAll<Smoke>()) Take(puff.GetComponent<Renderer>());
            foreach (Material m in Resources.FindObjectsOfTypeAll<Material>()) Take(m, false);
        }

        private static void Take(Renderer r)
        {
            if (r == null) return;
            bool particle = r is ParticleSystemRenderer || r.GetComponent<Smoke>() != null;
            r.GetSharedMaterials(s_materials);
            foreach (Material m in s_materials) Take(m, particle);
        }

        // particle: the material was found on a particle system or a puff of smoke
        private static void Take(Material m, bool particle)
        {
            if (m == null || s_seen.Contains(m.GetInstanceID())) return;
            Shader theirs = m.shader;
            if (theirs == null) return;
            if (!s_ours.TryGetValue(theirs, out Shader ours))
            {
                switch (theirs.name)
                {
                    case "Lux Lit Particles/ Bumped": case "Lux Lit Particles/ Tess Bumped": ours = Smoke; break; // Tess: some mist
                    case "Custom/LitParticles": ours = ShadowCache.LitParticlesShader; break;
                    case "Particles/Standard Surface2": case "Particles/Standard Surface": ours = Splash; break;
                }
                if (ours != null && !ours.isSupported) ours = null;
                s_ours[theirs] = ours;
            }
            // Custom/LitParticles is also on plain meshes, like the sheet of daylight at a dungeon's way
            // out. That is a picture of outside, not something in the air: it stays Valheim's.
            if (ours == ShadowCache.LitParticlesShader && !particle) return; // not noted: particles may bring it later
            s_seen.Add(m.GetInstanceID());
            if (ours == null) return;
            // rocks, splinters and leaves are drawn with the world and have its light
            if (ours == Splash && m.renderQueue <= 2500) return;
            if (ours == ShadowCache.LitParticlesShader) ShadowCache.LitTake(m, theirs);
            else { Give(m, ours); s_swapped[m] = theirs; }
            if (ours == Smoke) m.SetFloat("_WireCorners", theirs.name.Contains("Tess") ? 1f : 0f);
        }

        internal static void Give(Material m, Shader shader)
        {
            int queue = m.renderQueue;
            m.shader = shader;
            m.renderQueue = queue;
        }

        // Each puff of fire smoke is a card metres across on its own object: told so, our particle
        // shader lights it per pixel. Valheim's shader reads past it.
        [HarmonyPatch(typeof(Smoke), "Awake")]
        private static class SmokePuffs
        {
            private static readonly int PuffId = Shader.PropertyToID("_WireSmoke");
            private static void Postfix(MeshRenderer ___m_mr, MaterialPropertyBlock ___m_propertyBlock)
            {
                ___m_propertyBlock.SetFloat(PuffId, 1f);
                ___m_mr.SetPropertyBlock(___m_propertyBlock);
            }
        }

        // The sun's shadow map, kept for the particle shaders that take its shadow per pixel.
        [HarmonyPatch(typeof(EnvMan), "Awake")]
        private static class SunMap
        {
            private static void Postfix(EnvMan __instance)
            {
                var keep = new CommandBuffer { name = "Wire sun map" };
                keep.SetGlobalTexture("_WireSunMap", BuiltinRenderTextureType.CurrentActive);
                keep.SetGlobalFloat("_WireSunMapped", 1f);
                __instance.m_dirLight.AddCommandBuffer(LightEvent.AfterShadowMap, keep);
            }
        }

        [HarmonyPatch(typeof(ZNetScene), "Awake")]
        private static class WorldStarts { private static void Postfix() { if (s_on) All(); } }
        [HarmonyPatch(typeof(FejdStartup), "Awake")]
        private static class MenuStarts
        {
            private static void Postfix()
            {
                Shader.SetGlobalFloat("_WireSunMapped", 0f); // the map kept in the last world is gone with it
                if (s_on) All();
            }
        }

        // A location or its rooms come in later, one by one (Sky's hooks): their materials may be new.
        internal static void Arrived(Component at)
        {
            if (!s_on || at == null) return;
            at.GetComponentsInChildren(true, s_renderers);
            foreach (Renderer r in s_renderers) Take(r);
            s_renderers.Clear();
            s_materials.Clear();
        }
    }
}
