using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace WiresShadows.Reflections
{
    internal static class Util
    {
        // an asset bundle embedded in the dll, or null
        internal static AssetBundle Bundle(string resource)
        {
            using (Stream stream = typeof(Util).Assembly.GetManifestResourceStream(resource))
            {
                if (stream == null) return null;
                var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                return AssetBundle.LoadFromMemory(bytes.ToArray());
            }
        }

        // Unity hands out a new string every time a name is read: each shader's is read once, so
        // what's looked at every frame leaves nothing behind to clean up.
        private static readonly Dictionary<Shader, string> Names = new Dictionary<Shader, string>();
        internal static string NameOf(Shader shader)
        {
            if (!Names.TryGetValue(shader, out string name)) Names[shader] = name = shader.name;
            return name;
        }

        internal static void Free(ref RenderTexture t)
        {
            if (t == null) return;
            t.Release();
            Object.Destroy(t);
            t = null;
        }
    }
}
