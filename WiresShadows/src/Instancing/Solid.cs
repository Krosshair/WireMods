using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // Valheim sets a cut-off on nearly every building material, also on wood and stone with no holes in
    // them. The card finds each texture's lowest alpha once, while the world loads: if that never gets
    // under the cut-off, no pixel is ever cut and the piece needs no looking up. What isn't known for
    // sure keeps its cut-off.
    internal static class Solid
    {
        private struct Known { internal float Lowest; internal uint Update; internal int Limit; }
        private static readonly Dictionary<Texture2D, Known> s_known = new Dictionary<Texture2D, Known>();
        private static readonly List<Texture2D> s_ask = new List<Texture2D>();
        private static readonly int OfId = Shader.PropertyToID("_WireAlphaOf"), MipId = Shader.PropertyToID("_WireAlphaMip"),
            SlotId = Shader.PropertyToID("_WireAlphaSlot"), LowestId = Shader.PropertyToID("_WireAlphaLowest");

        internal static void Ask(Material m)
        {
            if (m == null || m.shader == null || m.shader.name != "Custom/Piece" || !m.HasFloat("_Cutoff") || m.GetFloat("_Cutoff") <= 0f) return;
            if (m.mainTexture is Texture2D t && !s_known.ContainsKey(t)) { s_known.Add(t, default); s_ask.Add(t); }
        }

        // Every texture asked for, in one go. Waits for the card: only while the world loads.
        internal static void Answer(ComputeShader cs)
        {
            if (s_ask.Count == 0) return;
            if (cs == null || !cs.HasKernel("LowestAlpha")) { s_ask.Clear(); return; }
            int kernel = cs.FindKernel("LowestAlpha");
            var lowest = new float[s_ask.Count];
            for (int i = 0; i < lowest.Length; i++) lowest[i] = 1f;
            using (var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, lowest.Length, 4))
            {
                buffer.SetData(lowest);
                cs.SetBuffer(kernel, LowestId, buffer);
                for (int i = 0; i < s_ask.Count; i++)
                {
                    Texture2D t = s_ask[i];
                    cs.SetInt(SlotId, i);
                    int first = t.activeMipmapLimit;
                    for (int mip = 0; mip < t.mipmapCount - first; mip++)
                    {
                        cs.SetTexture(kernel, OfId, t);
                        cs.SetInt(MipId, mip);
                        int w = Mathf.Max(1, t.width >> (mip + first)), h = Mathf.Max(1, t.height >> (mip + first));
                        cs.Dispatch(kernel, (w + 7) / 8, (h + 7) / 8, 1);
                    }
                }
                buffer.GetData(lowest);
            }
            for (int i = 0; i < s_ask.Count; i++)
            {
                Texture2D t = s_ask[i];
                if (!t.streamingMipmaps) s_known[t] = new Known { Lowest = lowest[i], Update = t.updateCount, Limit = t.activeMipmapLimit };
            }
            s_ask.Clear();
        }

        // No pixel of this material is ever cut: the shader's own sum with the lowest alpha there is.
        internal static bool Always(Material m)
        {
            float lowest = 1f; // no texture: plain white
            if (m.mainTexture is Texture2D t && s_known.TryGetValue(t, out Known k) && k.Update == t.updateCount && k.Limit == t.activeMipmapLimit) lowest = k.Lowest;
            else if (m.mainTexture != null) return false;
            float a = lowest * m.color.a, metal = m.GetFloat("_Metallic");
            if (metal < 0f || metal > 1f) return false;
            if (metal > 0f) a *= Mathf.Min(1f, m.GetColor("_MetalColor").a);
            return a - 1f / 255f >= m.GetFloat("_Cutoff"); // a filtered read can round down by a step
        }

        // Valheim's texture quality was changed since.
        private static int s_limit;
        internal static bool Outdated => s_known.Count > 0 && s_limit != QualitySettings.globalTextureMipmapLimit;

        internal static void Forget() { s_known.Clear(); s_ask.Clear(); s_limit = QualitySettings.globalTextureMipmapLimit; }
    }
}
