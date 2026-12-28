using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // The colour of the ground, a value per square metre, for the light it bounces: a zone's mesh drawn
    // once from above with Valheim's terrain material, so grass, paths, tilled soil, paving, rock on
    // slopes and snow are what you see there. Only when a zone arrives or its ground is changed.
    // Not a camera: one draw into a small picture, read back a few frames later.
    public static class GroundColour
    {
        public const int Across = 64;
        private const int Mip = 3;          // drawn 8 pixels to a metre, the metre's mean read
        private static RenderTexture s_picture;
        private static CommandBuffer s_draw;
        private static MaterialPropertyBlock s_near;
        private static readonly int EyeId = Shader.PropertyToID("_WorldSpaceCameraPos"), WetId = Shader.PropertyToID("_Wet");

        // done: the colours, rows from the lowest z up, x along them; null when the card gave nothing
        public static bool Draw(Mesh mesh, Material material, Matrix4x4 where, Vector3 middle, float size, Action<Color32[]> done)
        {
            int pass = material != null ? material.FindPass("DEFERRED") : -1;
            if (mesh == null || pass < 0) return false;
            if (s_picture == null)
            {
                s_picture = new RenderTexture(Across << Mip, Across << Mip, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                    { name = "Wire ground colour", useMipMap = true, autoGenerateMips = false, hideFlags = HideFlags.HideAndDontSave };
                s_draw = new CommandBuffer { name = "Wire ground colour" };
                s_near = new MaterialPropertyBlock();
                s_near.SetFloat("_LodHideDistance", 100000f);
            }
            if (!s_picture.IsCreated()) s_picture.Create();
            Vector3 eye = middle + Vector3.up * 1000f;
            Matrix4x4 view = Matrix4x4.TRS(eye, Quaternion.LookRotation(Vector3.down, Vector3.forward), new Vector3(1f, 1f, -1f)).inverse;
            float half = size * 0.5f, wet = Shader.GetGlobalFloat(WetId);
            Vector4 was = Shader.GetGlobalVector(EyeId);
            s_draw.Clear();
            s_draw.SetRenderTarget(s_picture);
            s_draw.ClearRenderTarget(true, true, Color.black);
            s_draw.SetViewProjectionMatrices(view, Matrix4x4.Ortho(-half, half, -half, half, 1f, 3000f));
            // the shader leaves out what is far from the eye, and darkens in the rain
            s_draw.SetGlobalVector(EyeId, middle);
            s_draw.SetGlobalFloat(WetId, 0f);
            s_draw.DrawMesh(mesh, where, material, 0, pass, s_near);
            s_draw.SetGlobalVector(EyeId, was);
            s_draw.SetGlobalFloat(WetId, wet);
            s_draw.GenerateMips(s_picture);
            s_draw.RequestAsyncReadback(s_picture, Mip, r => done(r.hasError ? null : r.GetData<Color32>().ToArray()));
            RenderTexture active = RenderTexture.active;
            GL.PushMatrix();
            Graphics.ExecuteCommandBuffer(s_draw);
            GL.PopMatrix();
            RenderTexture.active = active;
            return true;
        }

        public static void Release()
        {
            if (s_picture == null) return;
            s_picture.Release();
            UnityEngine.Object.Destroy(s_picture);
            s_picture = null;
            s_draw.Release();
        }
    }
}
