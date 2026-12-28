using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace WiresShadows.Reflections
{
    // Baked normal animation: XY is the impact footprint, Z is its lifetime.
    // Loaded only during rain. No runtime synthesis or per-impact textures.
    internal static class RainAnimation
    {
        private static Texture3D s_texture;
        internal static Texture3D Texture
        {
            get
            {
                if(s_texture!=null)return s_texture;
                using(Stream stream=typeof(RainAnimation).Assembly.GetManifestResourceStream("rain_normals.z"))
                {
                    if(stream==null)return null;
                    // top level only, stored as deflated byte planes (all high bytes, then all low bytes); the smaller levels are averaged by Unity
                    const int count=64*64*64*2;
                    var planes=new byte[count*2];
                    using(var inflate=new DeflateStream(stream,CompressionMode.Decompress))
                    {
                        int read=0;
                        while(read<planes.Length)
                        {
                            int got=inflate.Read(planes,read,planes.Length-read);
                            if(got<=0)throw new EndOfStreamException("Incomplete rain animation");
                            read+=got;
                        }
                    }
                    var data=new byte[count*2];
                    for(int i=0;i<count;i++){data[i*2]=planes[count+i];data[i*2+1]=planes[i];}
                    s_texture=new Texture3D(64,64,64,TextureFormat.RGHalf,true)
                    {name="Wire's reflections: baked rain normals",filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Clamp,hideFlags=HideFlags.HideAndDontSave};
                    s_texture.SetPixelData(data,0);
                    s_texture.Apply(true,true);
                }
                return s_texture;
            }
        }
        internal static void Release()
        {
            if(s_texture==null)return;
            Object.Destroy(s_texture);s_texture=null;
        }
    }
}
