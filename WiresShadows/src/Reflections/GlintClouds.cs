using UnityEngine;
namespace WiresShadows.Reflections
{
    internal static class GlintClouds
    {
        private static MeshRenderer renderer;
        private static MeshFilter filter;
        private static Material material;
        private static bool supported;
        private static Texture clear,rain,refract;
        private static readonly int Centre=Shader.PropertyToID("_WireGlintCloudCentre"),
            Radii=Shader.PropertyToID("_WireGlintCloudRadii"),
            Clear=Shader.PropertyToID("_WireGlintCloudClear"),
            Rain=Shader.PropertyToID("_WireGlintCloudRain"),
            Refract=Shader.PropertyToID("_WireGlintCloudRefract");
        private static Vector4 centre,radii,clearParams,rainParams,refractParams;
        private static void Set(int id,ref Vector4 sent,Vector4 value)
        {if(sent.Equals(value))return;sent=value;Shader.SetGlobalVector(id,value);}
        internal static void Frame()
        {
            var r=EnvMan.instance!=null?EnvMan.instance.m_clouds:null;
            if(r!=renderer)
            {
                renderer=r;filter=r!=null?r.GetComponent<MeshFilter>():null;
                material=null;
            }
            if(r==null||!r.enabled||!r.gameObject.activeInHierarchy||filter==null||filter.sharedMesh==null)
            {Set(Centre,ref centre,Vector4.zero);return;}
            var m=r.sharedMaterial;
            if(m!=material)
            {
                supported=m!=null&&m.HasProperty("_MainTex")&&m.HasProperty("_RainTex")&&m.HasProperty("_RefractionNormal")&&
                    m.HasProperty("_UVScale")&&m.HasProperty("_Opacity")&&m.HasProperty("_RainUVScale")&&
                    m.HasProperty("_Rain")&&m.HasProperty("_RainOpacity")&&m.HasProperty("_RefractionScale")&&
                    m.HasProperty("_RefractionIntensity")&&m.HasProperty("_RefractionSpeed");
                material=m;clear=rain=refract=null;
            }
            if(!supported||m==null){Set(Centre,ref centre,Vector4.zero);return;}
            // Bind current textures only when material/texture changes.
            var a=m.GetTexture("_MainTex");var b=m.GetTexture("_RainTex");var c=m.GetTexture("_RefractionNormal");
            if(a==null||b==null||c==null){Set(Centre,ref centre,Vector4.zero);return;}
            if(a!=clear){Shader.SetGlobalTexture("_WireGlintCloudTex",a);clear=a;}
            if(b!=rain){Shader.SetGlobalTexture("_WireGlintCloudRainTex",b);rain=b;}
            if(c!=refract){Shader.SetGlobalTexture("_WireGlintCloudRefractTex",c);refract=c;}
            material=m;
            var bounds=filter.sharedMesh.bounds;var t=r.transform;var at=t.position;var scale=t.lossyScale;
            float rx=bounds.extents.x*scale.x,ry=bounds.size.y*scale.y;
            if(rx<=0||ry<=0){Set(Centre,ref centre,Vector4.zero);return;}
            Set(Radii,ref radii,new Vector4(rx,ry,0,0));
            Set(Clear,ref clearParams,new Vector4(m.GetFloat("_UVScale"),m.GetFloat("_Opacity"),0,0));
            Set(Rain,ref rainParams,new Vector4(m.GetFloat("_RainUVScale"),m.GetFloat("_Rain")*m.GetFloat("_RainOpacity"),0,0));
            Set(Refract,ref refractParams,new Vector4(m.GetFloat("_RefractionScale"),m.GetFloat("_RefractionIntensity"),m.GetFloat("_RefractionSpeed"),0));
            Set(Centre,ref centre,new Vector4(at.x,at.y+bounds.min.y*scale.y,at.z,1));
        }
        internal static void Release()
        {
            Shader.SetGlobalVector(Centre,Vector4.zero);centre=Vector4.zero;
            renderer=null;filter=null;material=null;clear=rain=refract=null;
        }
    }
}