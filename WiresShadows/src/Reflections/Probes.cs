using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows.Reflections
{
    // With reflections on, Valheim's two reflection probes don't render. One plain colour stands in for them:
    // Valheim's fog, what its sky fades to at the horizon. Object SSR takes its brightness from it and its colour
    // from what is round each spot on screen; water has the live sky and the screen first.
    internal static class Probes
    {
        private static ReflectionUpdate s_owner;   // whose probes are off
        private static bool s_first, s_second;     // whether Valheim's two were on
        private static DefaultReflectionMode s_mode;
        private static Texture s_texture;
        private static Cubemap s_flat;
        private static Camera s_camera;
        private static CommandBuffer s_clear;

        internal static bool AreOff => !ReferenceEquals(s_owner, null);

        private static bool Wanted => Plugin.UseShader.Value && Settings.On.Value && Reflect.Running && ZNet.instance != null;

        private static void Off(ReflectionUpdate ru)
        {
            if (!ReferenceEquals(s_owner, ru))
            {
                Restore();
                s_owner = ru;
                s_first = ru.m_probe1.enabled;
                s_second = ru.m_probe2.enabled;
                ru.m_probe1.enabled = false;
                ru.m_probe2.enabled = false;
                s_mode = RenderSettings.defaultReflectionMode;
                s_texture = RenderSettings.customReflectionTexture;
                Colour();
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = s_flat;
                SkyTone.Taken();
            }
            // (Object SSR takes the stand-in off itself, keeping its brightness)
            Hook(Want.Objects ? null : Utils.GetMainCamera());
        }

        // Back to Valheim's way.
        internal static void Restore()
        {
            ReflectionUpdate ru = s_owner;
            if (ReferenceEquals(ru, null)) return;
            Release();
            if (ru == null) return;
            ru.m_probe1.enabled = s_first;
            ru.m_probe2.enabled = s_second;
            ru.UpdateReflection();
        }

        private static void Release()
        {
            s_owner = null;
            RenderSettings.defaultReflectionMode = s_mode;
            RenderSettings.customReflectionTexture = s_texture;
            Unhook();
        }

        // Unity lays the stand-in colour over every solid surface: without Object SSR it is wiped, not shown.
        private static void Hook(Camera main)
        {
            if (main == s_camera) return;
            Unhook();
            if (main == null) return;
            if (s_clear == null) s_clear = new CommandBuffer { name = "Wire's reflections: no probe sheen" };
            s_clear.Clear();
            s_clear.SetRenderTarget(BuiltinRenderTextureType.Reflections);
            // (without HDR the buffer is multiplied in, so nothing is white)
            s_clear.ClearRenderTarget(false, true, main.allowHDR ? Color.clear : Color.white);
            main.AddCommandBuffer(CameraEvent.AfterReflections, s_clear);
            s_camera = main;
        }

        private static void Unhook()
        {
            if (s_camera != null) s_camera.RemoveCommandBuffer(CameraEvent.AfterReflections, s_clear);
            s_camera = null;
        }

        private static void Colour()
        {
            if (s_flat == null) s_flat = new Cubemap(1, TextureFormat.RGBAHalf, false) { hideFlags = HideFlags.HideAndDontSave };
            Color c = RenderSettings.fogColor.linear;
            for (int face = 0; face < 6; face++) s_flat.SetPixel((CubemapFace)face, 0, 0, c);
            s_flat.Apply(false);
        }

        // Valheim's own schedule for its probes still times what went by them: the colour here, GI's sky colour.
        [HarmonyPatch(typeof(ReflectionUpdate), "Update")]
        private static class Updating
        {
            private static bool Prefix(ReflectionUpdate __instance, ref float ___m_updateTimer)
            {
                if (!Wanted) { Restore(); return true; }
                Off(__instance);
                ___m_updateTimer += Time.deltaTime;
                if (___m_updateTimer > __instance.m_interval)
                {
                    ___m_updateTimer = 0f;
                    Colour();
                    SkyTone.Taken();
                }
                return false;
            }

            // Valheim's has just taken a probe. (Told from here: UpdateReflection can be inlined into Update.)
            private static void Postfix(float ___m_updateTimer)
            {
                if (!AreOff && ___m_updateTimer == 0f) SkyTone.Taken();
            }
        }

        // Also asked for when the weather is forced (EnvMan.SetForceEnvironment).
        [HarmonyPatch(typeof(ReflectionUpdate), nameof(ReflectionUpdate.UpdateReflection))]
        private static class Asked
        {
            private static bool Prefix(ReflectionUpdate __instance) => !ReferenceEquals(s_owner, __instance);

            private static void Postfix()
            {
                if (AreOff) Colour();
                SkyTone.Taken();
            }
        }

        [HarmonyPatch(typeof(ReflectionUpdate), "OnDestroy")]
        private static class Gone
        {
            private static void Prefix(ReflectionUpdate __instance)
            {
                if (ReferenceEquals(s_owner, __instance)) Release();
            }
        }
    }
}
