using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows.Reflections
{
    // No sun glint on water in shadow. Water is drawn after the sun's shadows are, so while the sun
    // draws them we note which water pixels it reaches, from its shadow map, and the water's glint
    // (SunPass.cs) shows only there. Only while water is in view.
    internal static class Glint
    {
        private static Camera s_cam;
        private static Light s_sun;
        private static Material s_mat;
        private static GraphicsBuffer s_draws; // Water's: how many of each draw, none while no water shows
        private static CommandBuffer s_clear, s_look;
        private static RenderTexture s_seen; // 1 where the sun reaches: the water, and what's under it

        internal static void Attach(Camera cam, Material mat, int w, int h, GraphicsBuffer draws)
        {
            s_draws = draws;
            s_cam = cam;
            s_mat = mat;
            s_seen = new RenderTexture(w, h, 0, RenderTextureFormat.RG16, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
            s_seen.Create();

            // reached everywhere, unless the sun has shadows to say otherwise
            s_clear = new CommandBuffer { name = "Wire's reflections: sun on water" };
            s_clear.SetRenderTarget(s_seen);
            s_clear.ClearRenderTarget(false, true, Color.white);
            s_clear.SetGlobalTexture("_WireSunSeen", s_seen);
            cam.AddCommandBuffer(CameraEvent.AfterGBuffer, s_clear);
        }

        internal static void Frame(Camera cam)
        {
            if (s_seen == null) return;
            Light sun = EnvMan.instance != null ? EnvMan.instance.m_dirLight : null;
            if (sun != s_sun) Watch(sun);
            Shader.SetGlobalMatrix("_WireProj", cam.projectionMatrix);
            Shader.SetGlobalMatrix("_WireViewToWorld", cam.cameraToWorldMatrix);
        }

        private static void Watch(Light sun)
        {
            Unwatch();
            s_sun = sun;
            if (sun == null) return;
            s_look = new CommandBuffer { name = "Wire's reflections: where the sun reaches the water" };
            s_look.SetRenderTarget(s_seen);
            s_look.DrawProceduralIndirect(Matrix4x4.identity, s_mat, 3, MeshTopology.Triangles, s_draws, 0);
            sun.AddCommandBuffer(LightEvent.AfterScreenspaceMask, s_look);
        }

        private static void Unwatch()
        {
            if (s_sun != null)
            {
                if (s_look != null) s_sun.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, s_look);
            }
            s_look?.Release();
            s_look = null;
            s_sun = null;
        }

        internal static void Release()
        {
            Unwatch();
            if (s_cam != null && s_clear != null) s_cam.RemoveCommandBuffer(CameraEvent.AfterGBuffer, s_clear);
            s_cam = null;
            s_clear?.Release();
            s_clear = null;
            if (s_seen == null) return;
            s_seen.Release();
            Object.Destroy(s_seen);
            s_seen = null;
        }
    }
}
