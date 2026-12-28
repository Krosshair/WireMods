using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows.Reflections
{
    // One small world-space grid of actual living ripple instances, not an
    // occlusion map. The native mask is read only in the GPU birth pass.
    internal static class RainImpacts
    {
        private static RenderTexture s_live,s_next,s_field;
        private static CommandBuffer s_cb;
        private static Vector4 s_grid;
        private static float s_last=float.NegativeInfinity;
        private static readonly int Grid=Shader.PropertyToID("_WireRainGrid"),
            OldGrid=Shader.PropertyToID("_WireRainOldGrid"),
            Previous=Shader.PropertyToID("_WireRainPrevious"),
            Impacts=Shader.PropertyToID("_WireRainImpacts"),
            Interval=Shader.PropertyToID("_WireRainInterval"),
            Level=Shader.PropertyToID("_WireRainLevel");
        internal static void Frame(Material mat,float now)
        {
            float spacing=.52f;
            int n=Mathf.CeilToInt(94f/spacing)+2;
            if(s_live!=null&&(s_live.width!=n||s_grid.w!=spacing||now<s_last))Release();
            if(s_live!=null&&now==s_last)return;
            var animation=RainAnimation.Texture;
            if(animation==null){Release();return;}
            // Native artwork is an optional accent, not a prerequisite for rain.
            RainArtwork.Resolve();
            Vector4 old=s_grid;
            if(s_live==null)
            {
                s_live=Target(n);s_next=Target(n);
                s_field=new RenderTexture(1024,1024,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                {useMipMap=true,autoGenerateMips=false,filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Clamp,hideFlags=HideFlags.HideAndDontSave};
                s_field.Create();
                s_cb=new CommandBuffer{name="Wire's reflections: rain births"};
                old=Vector4.zero;
            }
            Vector4 at=Shader.GetGlobalVector("_SkyAlphaPosition");
            var grid=new Vector4(Mathf.Floor(at.x/spacing)-n/2,Mathf.Floor(at.z/spacing)-n/2,n,spacing);
            s_cb.Clear();
            s_cb.SetGlobalVector(Grid,grid);
            s_cb.SetGlobalVector(OldGrid,old);
            s_cb.SetGlobalVector(Interval,new Vector4(float.IsNegativeInfinity(s_last)?now-.02f:Mathf.Max(s_last,now-.76f),now,0,0));
            s_cb.SetGlobalFloat(Level,ZoneSystem.instance!=null?ZoneSystem.instance.m_waterLevel:30f);
            s_cb.SetGlobalTexture(Previous,s_live);
            s_cb.SetRenderTarget(s_next);
            s_cb.SetViewport(new Rect(0,0,n,n));
            s_cb.DrawProcedural(Matrix4x4.identity,mat,6,MeshTopology.Triangles,3);
            s_cb.SetGlobalTexture(Impacts,s_next);
            const float span=32f;
            Camera cam=Utils.GetMainCamera();
            Vector3 center=cam!=null?cam.transform.position:new Vector3(at.x,0,at.z);
            float x=Mathf.Floor((center.x-span*.5f)*32f)/32f,z=Mathf.Floor((center.z-span*.5f)*32f)/32f;
            int cells=Mathf.CeilToInt(span/spacing)+3;
            s_cb.SetGlobalVector("_WireRainFieldAt",new Vector4(x,z,1f/span,span));
            s_cb.SetGlobalVector("_WireRainStamp",new Vector4(Mathf.Floor(x/spacing)-1,Mathf.Floor(z/spacing)-1,cells,RainArtwork.Ring!=null&&RainArtwork.Normal!=null?1:0));
            s_cb.SetGlobalTexture("_WireRingColour",RainArtwork.Ring!=null?RainArtwork.Ring:Texture2D.blackTexture);
            s_cb.SetGlobalTexture("_WireRingNormal",RainArtwork.Normal!=null?RainArtwork.Normal:Texture2D.blackTexture);
            s_cb.SetGlobalTexture("_WireRainAnimation",animation);
            s_cb.SetRenderTarget(s_field);
            s_cb.SetViewport(new Rect(0,0,s_field.width,s_field.height));
            s_cb.ClearRenderTarget(false,true,Color.clear);
            s_cb.DrawProcedural(Matrix4x4.identity,mat,7,MeshTopology.Triangles,6,cells*cells);
            s_cb.GenerateMips(s_field);
            s_cb.SetGlobalTexture("_WireRainField",s_field);
            Graphics.ExecuteCommandBuffer(s_cb);
            (s_live,s_next)=(s_next,s_live);
            s_grid=grid;s_last=now;
        }
        private static RenderTexture Target(int n)
        {
            var t=new RenderTexture(n,n,0,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear)
            {filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp,hideFlags=HideFlags.HideAndDontSave};
            t.Create();
            return t;
        }
        internal static void Release()
        {
            if(s_live==null)return;
            Shader.SetGlobalVector(Grid,Vector4.zero);
            Shader.SetGlobalVector("_WireRainFieldAt",Vector4.zero);
            Shader.SetGlobalTexture("_WireRainField",Texture2D.blackTexture);
            Shader.SetGlobalTexture(Impacts,Texture2D.blackTexture);
            Shader.SetGlobalTexture(Previous,Texture2D.blackTexture);
            s_cb?.Release();s_cb=null;
            s_live.Release();Object.Destroy(s_live);s_live=null;
            s_next.Release();Object.Destroy(s_next);s_next=null;
            s_field.Release();Object.Destroy(s_field);s_field=null;
            s_grid=Vector4.zero;s_last=float.NegativeInfinity;
        }
    }
}
