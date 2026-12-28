using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace WiresShadows.Reflections
{
    // A small native-material raster, not a Unity camera or scene render.
    // Matrices and camera/light constants are local to this submission and restored.
    internal static class SkyRaster
    {
        private static Mesh dome;
        private static Texture2D farDepth;
        // For the water (tools/water_sky.hlsl): where a direction is in the picture, and how to use it. 1 by 1: no picture.
        private static Texture2D at,none;
        private static readonly Vector4[] rows=new Vector4[4];
        private static readonly int AtId=Shader.PropertyToID("_WireSkyAt");
        private static readonly int DepthId=Shader.PropertyToID("_CameraDepthTexture");
        private static RenderTexture view;
        // cb: the one being recorded. up: run as soon as it is (SkyTone). live: run in the camera's frame, after it
        // is known whether water shows.
        private static CommandBuffer cb,up,live;
        private static Camera on;
        private static MaterialPropertyBlock props;
        private static EnvMan env,fault;
        private static bool failed;
        private static readonly MeshRenderer[] clouds=new MeshRenderer[3];
        private static readonly MeshFilter[] filters=new MeshFilter[3];
        private static readonly List<Material> materials=new List<Material>(4);
        private static readonly int[] Globals={
            Shader.PropertyToID("_WorldSpaceCameraPos"),
            Shader.PropertyToID("_WorldSpaceLightPos0"),
            Shader.PropertyToID("_LightColor0"),
            Shader.PropertyToID("_ScreenParams"),
            Shader.PropertyToID("_ProjectionParams"),
            Shader.PropertyToID("_ZBufferParams")
        };
        private static readonly Vector4[] saved=new Vector4[Globals.Length];
        private static bool ready;
        private static void SetReady(bool value)
        {
            if(ready==value)return;
            ready=value;
            if(none==null){none=new Texture2D(1,1,TextureFormat.RGBA32,false,true){hideFlags=HideFlags.HideAndDontSave};none.Apply(false,true);}
            Shader.SetGlobalTexture(AtId,value?at:none);
        }
        // Sent every frame, as the camera turns.
        private static void Hand(Matrix4x4 vp,bool night)
        {
            if(at==null)at=new Texture2D(4,1,TextureFormat.RGBAFloat,false,true){hideFlags=HideFlags.HideAndDontSave,filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
            rows[0]=vp.GetRow(0);rows[1]=vp.GetRow(1);rows[2]=vp.GetRow(3);
            // at night nothing in the water is brighter than the sky round it, blurred over 8 pixels: no stars in it
            rows[3]=new Vector4(night?3:0,1f,RenderSettings.reflectionIntensity,0);
            at.SetPixelData(rows,0);at.Apply(false);
        }
        private static Mesh MakeDome()
        {
            // Native sky uses normalized direction vertices. A plain 8-corner
            // cube causes severe scattering interpolation and sun-disc errors.
            const int n=16,stride=n+1;
            var verts=new Vector3[6*stride*stride];
            var indices=new int[6*n*n*6];
            var axes=new[]{Vector3.forward,Vector3.back,Vector3.left,Vector3.right,Vector3.up,Vector3.down};
            int vi=0,ii=0;
            foreach(var axis in axes)
            {
                var u=Vector3.Cross(axis,Mathf.Abs(axis.y)>.9f?Vector3.forward:Vector3.up);
                var v=Vector3.Cross(axis,u);
                int start=vi;
                for(int y=0;y<=n;y++)for(int x=0;x<=n;x++)
                    verts[vi++]=(axis+u*(2f*x/n-1)+v*(2f*y/n-1)).normalized;
                for(int y=0;y<n;y++)for(int x=0;x<n;x++)
                {
                    int k=start+y*stride+x;
                    indices[ii++]=k;indices[ii++]=k+1;indices[ii++]=k+stride+1;
                    indices[ii++]=k;indices[ii++]=k+stride+1;indices[ii++]=k+stride;
                }
            }
            var m=new Mesh{name="Wire reflections: sky direction mesh",hideFlags=HideFlags.HideAndDontSave};
            m.vertices=verts;m.triangles=indices;m.RecalculateBounds();m.UploadMeshData(true);
            return m;
        }
        private static void SetCloud(int i,MeshRenderer r)
        {clouds[i]=r;filters[i]=r!=null?r.GetComponent<MeshFilter>():null;}
        private static void DrawClouds()
        {
            // Native cloud material base pass. Sky materials have no scene
            // culling cost. Preserve native material properties and mesh motion.
            // There are only three known environment renderers.
            for(int i=0;i<clouds.Length;i++)Submit(clouds[i],filters[i],false);
        }
        // Valheim's own mesh and material, as the game draws it, into the mirrored view.
        // The tree's shader has a single unnamed pass, so it takes pass 0.
        private static void Submit(MeshRenderer r,MeshFilter f,bool single)
        {
            if(r==null||f==null||!r.enabled||!r.gameObject.activeInHierarchy||f.sharedMesh==null)return;
            var mesh=f.sharedMesh;r.GetSharedMaterials(materials);
            for(int j=0;j<Mathf.Min(mesh.subMeshCount,materials.Count);j++)
            {
                var mat=materials[j];if(mat==null||!mat.shader.isSupported)continue;
                int pass=single?0:mat.FindPass("FORWARD");
                if(pass<0)continue;
                props.Clear();
                if(r.HasPropertyBlock())
                {
                    r.GetPropertyBlock(props,j);
                    if(props.isEmpty)r.GetPropertyBlock(props);
                }
                cb.DrawMesh(mesh,r.localToWorldMatrix,mat,j,pass,NoAmbient());
            }
        }
        // Drawn outside the camera the sky gets no ambient light; drawn inside its frame it would. None is handed in,
        // so it looks the same either way.
        private static readonly int[] Ambient={
            Shader.PropertyToID("unity_SHAr"),Shader.PropertyToID("unity_SHAg"),Shader.PropertyToID("unity_SHAb"),
            Shader.PropertyToID("unity_SHBr"),Shader.PropertyToID("unity_SHBg"),Shader.PropertyToID("unity_SHBb"),
            Shader.PropertyToID("unity_SHC")
        };
        private static MaterialPropertyBlock NoAmbient()
        {
            for(int i=0;i<Ambient.Length;i++)props.SetVector(Ambient[i],Vector4.zero);
            return props;
        }
        // The giant tree in the sky. Found once by its material (its scene name is not something to
        // rely on); a scene that hasn't made it yet is asked again a few times, not every frame.
        private static readonly List<MeshRenderer> tree=new List<MeshRenderer>(4);
        private static readonly List<MeshFilter> treeFilters=new List<MeshFilter>(4);
        // The band of distant clouds round the horizon (Valheim: material distantclouds, shader Custom/SkyObject, the only user of it).
        private static readonly List<MeshRenderer> band=new List<MeshRenderer>(2);
        private static readonly List<MeshFilter> bandFilters=new List<MeshFilter>(2);
        private static int treeLooks;private static float treeNext;
        private static void FindTree()
        {
            if(tree.Count>0&&band.Count>0||treeLooks>=4||Time.unscaledTime<treeNext)return;
            treeLooks++;treeNext=Time.unscaledTime+20;
            foreach(var r in Resources.FindObjectsOfTypeAll<MeshRenderer>())
            {
                if(!r.gameObject.scene.IsValid())continue;
                var f=r.GetComponent<MeshFilter>();if(f==null)continue;
                r.GetSharedMaterials(materials);
                bool is_tree=false,is_band=false;
                foreach(var m in materials)if(m!=null&&m.shader!=null)
                {
                    if(m.shader.name=="Custom/Yggdrasil")is_tree=true;
                    else if(m.shader.name=="Custom/SkyObject")is_band=true;
                }
                if(is_tree&&tree.Count<4){tree.Add(r);treeFilters.Add(f);}
                else if(is_band&&band.Count<2){band.Add(r);bandFilters.Add(f);}
            }
        }
        private static void Prepare(EnvMan current)
        {
            if(env!=current)
            {
                env=current;failed=false;tree.Clear();treeFilters.Clear();band.Clear();bandFilters.Clear();treeLooks=0;treeNext=0;
                SetCloud(0,current?current.m_clouds:null);SetCloud(1,current?current.m_rainClouds:null);SetCloud(2,current?current.m_rainCloudsDownside:null);
            }
            if(dome==null)dome=MakeDome();
            if(farDepth==null)
            {
                farDepth=new Texture2D(1,1,TextureFormat.RFloat,false,true){hideFlags=HideFlags.HideAndDontSave,filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
                farDepth.SetPixelData(new[]{SystemInfo.usesReversedZBuffer?0f:1f},0);farDepth.Apply(false,true);
            }
            if(up==null)up=new CommandBuffer{name="Wire reflections: direct reflected sky"};
            if(live==null)live=new CommandBuffer{name="Wire reflections: the reflected sky"};
            if(props==null)props=new MaterialPropertyBlock();
        }
        // Valheim's sky and clouds from a spot, drawn into target; far_things: the tree and the distant cloud band too.
        private static void Draw(RenderTexture target,Rect? seen,Vector3 eye,Matrix4x4 v,Matrix4x4 projection,float near,float far,
            Material sky,Light light,Camera main,bool far_things,Material gate=null,GraphicsBuffer draws=null,int hidden=0)
        {
            // gated: recorded for later in the frame. While no water shows, the card first fills the depth up to the
            // lens, so none of the sky's pixels are shaded.
            bool later=draws!=null;cb=later?live:up;
            void Gate(){if(later)cb.DrawProceduralIndirect(Matrix4x4.identity,gate,15,MeshTopology.Triangles,draws,hidden);}
            cb.Clear();cb.SetRenderTarget(target);cb.ClearRenderTarget(true,true,Color.black);
            if(seen.HasValue)cb.EnableScissorRect(seen.Value);
            cb.SetViewProjectionMatrices(v,projection);
            int w=target.width,h=target.height;
            for(int i=0;i<Globals.Length;i++)saved[i]=Shader.GetGlobalVector(Globals[i]);
            cb.SetGlobalVector(Globals[0],new Vector4(eye.x,eye.y,eye.z,1));
            if(light!=null)
            {
                Vector3 dir=-light.transform.forward;
                cb.SetGlobalVector(Globals[1],new Vector4(dir.x,dir.y,dir.z,0));
                cb.SetGlobalColor(Globals[2],light.isActiveAndEnabled?light.color.linear*light.intensity:Color.black);
            }
            cb.SetGlobalVector(Globals[3],new Vector4(w,h,1+1f/w,1+1f/h));
            cb.SetGlobalVector(Globals[4],new Vector4(1,near,far,1/far));
            float ratio=far/near;
            cb.SetGlobalVector(Globals[5],SystemInfo.usesReversedZBuffer
                ?new Vector4(ratio-1,1,(ratio-1)/far,1/far)
                :new Vector4(1-ratio,ratio,(1-ratio)/far,ratio/far));
            Gate();
            props.Clear();cb.DrawMesh(dome,Matrix4x4.TRS(eye,Quaternion.identity,Vector3.one*1000),sky,0,0,NoAmbient());
            var oldDepth=Shader.GetGlobalTexture(DepthId);
            cb.SetGlobalTexture(DepthId,farDepth);
            if(far_things)FindTree();
            if(far_things)for(int i=0;i<tree.Count;i++)Submit(tree[i],treeFilters[i],true);
            // Valheim draws the tree (layer 19) with its own sky camera, before everything the main camera
            // draws, so the clouds always lie over it whatever the depth: forget the tree's depth here.
            if(far_things&&(tree.Count>0||band.Count>0)){cb.ClearRenderTarget(true,false,Color.black);Gate();}
            // Valheim draws the distant cloud band with the main camera, after the sky camera and before the clouds
            if(far_things)for(int i=0;i<band.Count;i++)Submit(band[i],bandFilters[i],false);
            DrawClouds();
            if(seen.HasValue)cb.DisableScissorRect();
            if(target.useMipMap)cb.GenerateMips(target);
            cb.SetViewProjectionMatrices(main.worldToCameraMatrix,main.projectionMatrix);
            if(later){HandBack(main,light);return;}
            if(oldDepth!=null)cb.SetGlobalTexture(DepthId,oldDepth);
            for(int i=0;i<Globals.Length;i++)cb.SetGlobalVector(Globals[i],saved[i]);
            var was=RenderTexture.active;
            GL.PushMatrix();
            try{Graphics.ExecuteCommandBuffer(cb);}
            finally
            {
                GL.PopMatrix();RenderTexture.active=was;
                Shader.SetGlobalTexture(DepthId,oldDepth);
                for(int i=0;i<Globals.Length;i++)Shader.SetGlobalVector(Globals[i],saved[i]);
            }
            cb.Clear();
        }
        // In the middle of the camera's frame there is nothing to read back and put again: what the sky changed is
        // set to what Unity has it at for this camera.
        private static void HandBack(Camera main,Light light)
        {
            float w=main.pixelWidth,h=main.pixelHeight,near=main.nearClipPlane,far=main.farClipPlane,ratio=far/near;
            Vector3 eye=main.transform.position;
            cb.SetGlobalVector(Globals[0],new Vector4(eye.x,eye.y,eye.z,0));
            if(light!=null)
            {
                Vector3 dir=-light.transform.forward;
                cb.SetGlobalVector(Globals[1],new Vector4(dir.x,dir.y,dir.z,0));
                cb.SetGlobalColor(Globals[2],light.color.linear*light.intensity);
            }
            cb.SetGlobalVector(Globals[3],new Vector4(w,h,1+1/w,1+1/h));
            cb.SetGlobalVector(Globals[4],new Vector4(SystemInfo.graphicsUVStartsAtTop?-1:1,near,far,1/far));
            cb.SetGlobalVector(Globals[5],SystemInfo.usesReversedZBuffer
                ?new Vector4(ratio-1,1,(ratio-1)/far,1/far)
                :new Vector4(1-ratio,ratio,(1-ratio)/far,ratio/far));
            cb.SetGlobalTexture(DepthId,BuiltinRenderTextureType.ResolvedDepth);
        }
        private static void Unhook()
        {
            if(on!=null&&live!=null)on.RemoveCommandBuffer(CameraEvent.BeforeReflections,live);
            on=null;
        }
        internal static void Idle(){live?.Clear();SetReady(false);}
        // The sky straight up from the camera, out to an angle whose tangent is wide (SkyTone.cs).
        // current: none in the main menu, whose sky has no clouds overhead.
        internal static bool Up(RenderTexture target,Camera main,EnvMan current,Light sun,Material sky,float wide)
        {
            if(failed&&fault==current)return false;
            try
            {
                Prepare(current);
                const float near=.3f,far=20000;
                Vector3 eye=main.transform.position;
                Matrix4x4 v=Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(eye,Quaternion.LookRotation(Vector3.up,Vector3.forward),Vector3.one).inverse;
                Draw(target,null,eye,v,Matrix4x4.Frustum(-wide*near,wide*near,-wide*near,wide*near,near,far),near,far,sky,sun,main,false);
                return true;
            }
            catch(Exception e)
            {
                Release();fault=current;failed=true;
                Debug.LogWarning("[Reflection sky raster] Disabled for this environment: "+e);
                return false;
            }
        }
        // gate, draws, hidden: the draw that runs only while no water shows (Water.cs)
        internal static void Frame(Camera main,float level,Material gate,GraphicsBuffer draws,int hidden)
        {
            live?.Clear();
            var current=EnvMan.instance;var sky=RenderSettings.skybox;
            if(!Want.Live||main==null||current==null||sky==null||!sky.shader.isSupported||
                Util.NameOf(sky.shader)!="Custom/SkyboxProcedural"||Water.Under(main)||
                Character.InInterior(main.transform.position)||failed&&fault==current)
            {SetReady(false);return;}
            try
            {
                Prepare(current);
                Vector3 eye=main.transform.position;eye.y=2*level-eye.y;
                Quaternion rotation=Quaternion.LookRotation(Vector3.Reflect(main.transform.forward,Vector3.up),
                    Vector3.Reflect(main.transform.up,Vector3.up));
                int density=256;
                bool night=Shader.GetGlobalVector("_SkyboxSunDir").y<0;
                if(night&&sky.HasProperty("_StarExposure")&&
                    sky.GetFloat("_StarExposure")>0&&sky.GetTexture("_StarFieldTex") is Cubemap stars)
                    density=Mathf.Max(density,stars.width);
                // as many pixels per angle as ever, over the mirrored screen only (in steps of 64, so a
                // field of view that eases doesn't remake the texture every frame)
                var lens=main.projectionMatrix;
                // as many pixels per angle as the screen has (what the reflections are traced at), so the tree and
                // the clouds are as sharp in the water as on screen. The setting is the least it will use.
                density=Mathf.Max(density,Mathf.CeilToInt(Mathf.Max(main.pixelWidth*lens.m00,main.pixelHeight*lens.m11)));
                int w=Mathf.Min((Mathf.CeilToInt(density*(1/lens.m00+Waves))+63)&~63,SystemInfo.maxTextureSize);
                int h=Mathf.Min((Mathf.CeilToInt(density*(1/lens.m11+Waves))+63)&~63,SystemInfo.maxTextureSize);
                float ax=(float)w/density,ay=(float)h/density;
                if(!Seen(rotation,ax,ay,w,h,out Rect seen)){SetReady(false);return;}
                if(view==null||view.width!=w||view.height!=h)
                {
                    FreeView();
                    view=new RenderTexture(w,h,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear){
                        name="Wire reflections: native sky raster",hideFlags=HideFlags.HideAndDontSave,
                        useMipMap=true,autoGenerateMips=false,filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Clamp};
                    if(!view.Create())throw new InvalidOperationException("Sky target allocation failed");
                }
                const float near=.3f,far=20000;
                Matrix4x4 v=Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(eye,rotation,Vector3.one).inverse;
                Matrix4x4 projection=Matrix4x4.Frustum(-ax*near,ax*near,-ay*near,ay*near,near,far);
                // The raw Unity projection is the matching convention for
                // CommandBuffer.SetViewProjectionMatrices and RT sampling.
                Draw(view,seen,eye,v,projection,near,far,sky,current.m_dirLight,main,true,gate,draws,hidden);
                // added after the test for water, which Water.cs added first
                if(on!=main){Unhook();main.AddCommandBuffer(CameraEvent.BeforeReflections,live);on=main;}
                Shader.SetGlobalTexture("_WireLiveSky",view);
                Hand(projection*v,night);
                SetReady(true);
            }
            catch(Exception e)
            {
                Release();fault=current;failed=true;
                Debug.LogWarning("[Reflection sky raster] Disabled for this environment: "+e);
            }
        }
        // How far past the flat-water mirror of the screen waves send a ray, in the sky view's tangent
        // units: at most .24 on three captures. A ray that goes further reads Valheim's probe.
        private const float Waves=.25f;
        private static readonly Vector2[] corners=new Vector2[4],kept=new Vector2[8];
        // The part of the picture water can read: the mirrored screen, cut at the horizon. In pixels.
        private static bool Seen(Quaternion rotation,float ax,float ay,int w,int h,out Rect rect)
        {
            Vector3 up=Quaternion.Inverse(rotation)*Vector3.up;
            corners[0]=new Vector2(-ax,-ay);corners[1]=new Vector2(ax,-ay);corners[2]=new Vector2(ax,ay);corners[3]=new Vector2(-ax,ay);
            int n=0;
            for(int i=0;i<4;i++)
            {
                Vector2 a=corners[i],b=corners[(i+1)&3];
                float fa=up.x*a.x+up.y*a.y+up.z+Waves,fb=up.x*b.x+up.y*b.y+up.z+Waves;
                if(fa>=0)kept[n++]=a;
                if(fa>=0!=fb>=0)kept[n++]=Vector2.Lerp(a,b,fa/(fa-fb));
            }
            rect=default;
            if(n<3)return false;
            Vector2 lo=kept[0],hi=kept[0];
            for(int i=1;i<n;i++){lo=Vector2.Min(lo,kept[i]);hi=Vector2.Max(hi,kept[i]);}
            float x0=Mathf.Floor((lo.x/ax+1)*.5f*w),x1=Mathf.Ceil((hi.x/ax+1)*.5f*w);
            float y0=Mathf.Floor((lo.y/ay+1)*.5f*h),y1=Mathf.Ceil((hi.y/ay+1)*.5f*h);
            rect=Rect.MinMaxRect(x0,y0,x1,y1);
            return true;
        }
        private static void FreeView()
        {if(view==null)return;view.Release();Object.Destroy(view);view=null;}
        internal static void Release()
        {
            SetReady(false);Unhook();up?.Release();live?.Release();cb=up=live=null;
            FreeView();if(at!=null)Object.Destroy(at);at=null;if(farDepth!=null)Object.Destroy(farDepth);farDepth=null;if(dome!=null)Object.Destroy(dome);dome=null;
            env=null;props=null;materials.Clear();
            for(int i=0;i<clouds.Length;i++){clouds[i]=null;filters[i]=null;}
            tree.Clear();treeFilters.Clear();band.Clear();bandFilters.Clear();treeLooks=0;treeNext=0;
        }
    }
}