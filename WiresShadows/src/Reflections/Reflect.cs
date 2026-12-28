using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows.Reflections
{
    // Reflections (WireScreenReflections.shader). The water reflects what's on screen from where it really is (Water.cs,
    // walking the depth pyramid built here), and every solid surface reflects the light on screen round it, as
    // much as it shines, in place of the probe's sky. Two command buffers on the main camera, remade only when the
    // screen's size changes: one keeps what the probes added, one runs after the lights.
    internal static class Reflect
    {
        private const string BundleResource = "wirereflections.bundle";
        internal const int MaxLevels = 7; // cells up to 64 half-size pixels across

        private static Shader s_shader;
        private static Material s_mat;
        private static Camera s_cam;
        private static CommandBuffer s_keep, s_draw;
        private static RenderTexture s_probe, s_colour, s_depth, s_near;
        private static int s_width, s_height;
        internal static int Levels { get; private set; } // of the depth pyramid

        internal static bool Running => s_mat != null; // the shader's there and in use

        private static bool s_loaded;

        internal static void Start()
        {
            if (!s_loaded) Load();
            if (s_shader != null && s_shader.isSupported && s_shader.passCount == 18) Camera.onPreRender += BeforeRender;
        }

        // a bundle can only be loaded once
        private static void Load()
        {
            s_loaded = true;
            AssetBundle bundle = Util.Bundle(BundleResource);
            if (bundle != null)
            {
                s_shader = bundle.LoadAsset<Shader>("Assets/Shaders/WireScreenReflections.shader");
                Water.Shape = bundle.LoadAsset<Shader>("Assets/Shaders/WireWaterShape.shader");
                Water.Copy = bundle.LoadAsset<ComputeShader>("Assets/Shaders/WireWaterCopy.compute");
            }
        }

        internal static void Stop()
        {
            Camera.onPreRender -= BeforeRender;
            Precipitation.Stop();
            Water.Detach();
            Detach();
        }

        private static void BeforeRender(Camera cam)
        {
            if (cam != Utils.GetMainCamera()) return;
            if (!Want.Enabled || cam.actualRenderingPath != RenderingPath.DeferredShading)
            {
                Water.Detach();
                Detach();
                Precipitation.ResetRain();
                return;
            }
            // no reflections: what's under the water needs none of the rest
            if (!Want.Water && !Want.Objects)
            {
                Detach();
                Precipitation.ResetRain();
                if (s_mat == null) s_mat = new Material(s_shader) { hideFlags = HideFlags.HideAndDontSave };
                if (!Want.Caustics && !Want.Refraction) { Water.Detach(); return; }
                if (Want.Caustics) cam.depthTextureMode |= DepthTextureMode.Depth;
                Shader.SetGlobalVector("_WireFull", Size(cam.pixelWidth, cam.pixelHeight));
                Water.Frame(cam, s_mat, null, null);
                return;
            }
            if (cam != s_cam || cam.pixelWidth != s_width || cam.pixelHeight != s_height)
            {
                Water.Detach();
                Detach();
                Attach(cam);
            }
            // water depth, the depth pyramid, sun visibility and caustics
            Shader.SetGlobalVector("_WireFull", Size(s_width, s_height));
            Shader.SetGlobalVector("_WireHalf", Size(Mathf.Max(1, s_width / 2), Mathf.Max(1, s_height / 2)));
            Shader.SetGlobalInt("_WireLevels", Levels);
            Shader.SetGlobalFloat("_WireInside", Character.InInterior(cam.transform.position) ? 1f : 0f);
            Shader.SetGlobalVector("_WireAmbient", RenderSettings.ambientLight.linear);
            Precipitation.Frame(s_mat);
            if (Want.Water || Want.Caustics || Want.Refraction) Water.Frame(cam, s_mat, s_colour, s_depth);
            else Water.Detach();
            if (Settings.WaterTrace.Value) StillWater.Frame(cam, s_mat, s_colour, s_depth);
            else StillWater.Detach();
        }

        private static void Attach(Camera cam)
        {
            if (s_mat == null) s_mat = new Material(s_shader) { hideFlags = HideFlags.HideAndDontSave };
            s_cam = cam;
            s_width = cam.pixelWidth;
            s_height = cam.pixelHeight;
            int w = Mathf.Max(1, s_width / 2), h = Mathf.Max(1, s_height / 2);
            int levels = 1;
            while (levels < MaxLevels && (Mathf.Max(w, h) >> levels) > 0) levels++;
            Levels = levels;
            // The rays walk the camera's depth texture, which Valheim's camera doesn't always ask for.
            cam.depthTextureMode |= DepthTextureMode.Depth;
            // live sky, glint and ripples need nothing from here
            if (!Settings.WaterTrace.Value && !Settings.ObjectTrace.Value) return;

            s_colour = Target(s_width, s_height, RenderTextureFormat.ARGBHalf, true, true);
            s_colour.filterMode = FilterMode.Trilinear;
            // the depth pyramid is what the rays walk
            const RenderTextureFormat depthFormat = RenderTextureFormat.RGFloat;
            s_depth = Target(w, h, depthFormat, true);
            // the rest is the objects': troughs and tubs copy the screen themselves (StillWater.cs)
            if (!Settings.ObjectTrace.Value) return;

            s_probe = Target(s_width, s_height, RenderTextureFormat.ARGBHalf, false);
            s_near = Target(Mathf.Max(1, w / 2), Mathf.Max(1, h / 2), RenderTextureFormat.ARGBHalf, true);
            s_near.filterMode = FilterMode.Trilinear;
            s_keep = new CommandBuffer { name = "Wire's reflections: probes" };
            s_keep.Blit(BuiltinRenderTextureType.Reflections, s_probe);

            var cb = s_draw = new CommandBuffer { name = "Wire's reflections" };
            cb.SetGlobalVector("_WireFull", Size(s_width, s_height));
            cb.SetGlobalVector("_WireHalf", Size(w, h));
            cb.SetGlobalInt("_WireLevels", levels);

            // the light round each spot: the picture without reflections, and blurrier copies of it
            cb.Blit(BuiltinRenderTextureType.CameraTarget, s_colour, s_mat, 4);
            cb.SetGlobalTexture("_WireColour", s_colour);
            cb.SetGlobalTexture("_WireProbe", s_probe);
            cb.SetRenderTarget(s_near);
            cb.DrawProcedural(Matrix4x4.identity, s_mat, 12, MeshTopology.Triangles, 3);
            cb.GenerateMips(s_near);
            cb.SetGlobalTexture("_WireNear", s_near);
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            cb.DrawProcedural(Matrix4x4.identity, s_mat, 13, MeshTopology.Triangles, 3);
            cam.AddCommandBuffer(CameraEvent.AfterReflections, s_keep);
            // After every light, other mods' added ones included.
            cam.AddCommandBuffer(CameraEvent.BeforeSkybox, s_draw);
        }

        internal static void Reset()
        {
            Water.Detach();
            Detach();
        }

        // Whether this camera has the pass that puts what's round each solid spot in place of the probes' light.
        internal static bool Replaces(Camera cam) => s_draw != null && s_cam == cam && Settings.ObjectTrace.Value;

        private static void Detach()
        {
            StillWater.Detach();
            if (s_cam != null)
            {
                if (s_keep != null) s_cam.RemoveCommandBuffer(CameraEvent.AfterReflections, s_keep);
                if (s_draw != null) s_cam.RemoveCommandBuffer(CameraEvent.BeforeSkybox, s_draw);
            }
            s_cam = null;
            s_keep?.Release();
            s_draw?.Release();
            s_keep = s_draw = null;
            Free(ref s_probe);
            Free(ref s_near);
            Free(ref s_colour);
            Free(ref s_depth);
        }

        private static Vector4 Size(int w, int h) => new Vector4(w, h, 1f / w, 1f / h);

        private static RenderTexture Target(int w, int h, RenderTextureFormat format, bool mips, bool randomWrite = false)
        {
            var t = new RenderTexture(w, h, 0, format, RenderTextureReadWrite.Linear)
            {
                enableRandomWrite = randomWrite,
                useMipMap = mips,
                autoGenerateMips = false,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            t.Create();
            return t;
        }
        private static void Free(ref RenderTexture t) => Util.Free(ref t);
    }
}
