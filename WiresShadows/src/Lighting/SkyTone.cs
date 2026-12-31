using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using WiresShadows.Reflections;

namespace WiresShadows
{
    // The colour of Valheim's sky as it is drawn just now, clouds, fog and time of day in it: what GI
    // lights the shade with. Drawn small, straight up, each time Valheim takes its own sky
    // reflection, and averaged as a level surface would see it.
    internal static class SkyTone
    {
        private const int Size = 64;
        private const float Wide = 8f; // tangent of the widest angle from straight up: down to 7 degrees over the horizon

        private static RenderTexture s_view;
        private static float[] s_weights;
        private static Color s_from, s_to;
        private static float s_since;
        private static bool s_due = true; // Valheim's probe schedule has come round since the last drawing
        private static int s_run; // a reading asked for before Release doesn't count after it
        private static bool s_busy;

        private static float Every => ReflectionUpdate.instance != null ? ReflectionUpdate.instance.m_interval : 3f;

        // linear, at a brightness of one; clear where there is no sky to go by
        internal static Color Now => Color.Lerp(s_from, s_to, (Time.time - s_since) / Every);

        internal static void Frame(Camera main, Light sun)
        {
            EnvMan env = EnvMan.instance;
            Material sky = RenderSettings.skybox;
            if (sun == null || sky == null || !sky.shader.isSupported || Character.InInterior(main.transform.position))
            {
                Clear();
                return;
            }
            // under water the fog is the water's: the last colour stays
            if (s_busy || !s_due || Reflections.Water.Under(main)) return;
            if (s_view == null)
            {
                s_view = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                    { name = "Wire sky colour", hideFlags = HideFlags.HideAndDontSave };
            }
            if (!s_view.IsCreated() && !s_view.Create()) return;
            if (!SkyRaster.Up(s_view, main, env, sun, sky, Wide)) return;
            s_busy = true;
            s_due = false;
            Ask(s_run);
        }

        // Valheim's probe schedule has come round (Reflections/Probes.cs)
        internal static void Taken() { s_due = true; GiClear.Due(); }

        // on its own so the closure is only made when something is asked for, not on every frame
        private static void Ask(int run) =>
            AsyncGPUReadback.Request(s_view, 0, TextureFormat.RGBAFloat, r => { if (run == s_run) Read(r); });

        private static void Read(AsyncGPUReadbackRequest r)
        {
            s_busy = false;
            if (r.hasError) return;
            if (s_weights == null) Weigh();
            NativeArray<Vector4> px = r.GetData<Vector4>();
            float red = 0f, green = 0f, blue = 0f;
            for (int i = 0; i < s_weights.Length; i++)
            {
                Vector4 p = px[i];
                float w = s_weights[i];
                red += p.x * w; green += p.y * w; blue += p.z * w;
            }
            float bright = SkyRuntime.Bright(new Color(red, green, blue));
            if (!(bright > 1e-4f) || float.IsInfinity(bright)) return;
            var seen = new Color(red / bright, green / bright, blue / bright, 1f);
            s_from = s_to.a > 0f ? Now : seen;
            s_to = seen;
            s_since = Time.time;
        }

        // how much of a level surface's light comes through each pixel
        private static void Weigh()
        {
            s_weights = new float[Size * Size];
            float all = 0f;
            for (int y = 0, i = 0; y < Size; y++)
                for (int x = 0; x < Size; x++, i++)
                {
                    float a = ((x + 0.5f) / Size * 2f - 1f) * Wide, b = ((y + 0.5f) / Size * 2f - 1f) * Wide, q = 1f + a * a + b * b;
                    all += s_weights[i] = 1f / (q * q);
                }
            for (int i = 0; i < s_weights.Length; i++) s_weights[i] /= all;
        }

        // the next colour is taken as it is, not eased to from the last place's
        internal static void Clear() { if (s_to.a > 0f || s_busy) Forget(); }

        private static void Forget()
        {
            s_from = s_to = Color.clear;
            s_due = true;
            s_busy = false;
            s_run++;
        }

        internal static void Release()
        {
            Forget();
            if (s_view == null) return;
            s_view.Release();
            UnityEngine.Object.Destroy(s_view);
            s_view = null;
            SkyRaster.Release(); // (Reflections makes it again if it is on)
        }
    }
}
