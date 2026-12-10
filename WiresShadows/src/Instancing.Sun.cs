using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace WiresShadows
{
    internal static partial class Instancing
    {
        internal static Shader SunProjectionShader;
        private static readonly int SunSourceId=Shader.PropertyToID("_WireSunSource"),
            SunCaptureId=Shader.PropertyToID("_WireSunCapture"),SunArgsId=Shader.PropertyToID("_WireSunArgs"),
            SunListId=Shader.PropertyToID("_WireSunList"),SunTempId=Shader.PropertyToID("_WireSunTemp"),
            SunCountsId=Shader.PropertyToID("_WireSunCounts"),SunBatchCountId=Shader.PropertyToID("_WireSunBatchCount");
        private static int s_kSunInit=-1,s_kSunRestore=-1,s_kSunTiles=-1,s_kSunPack=-1,s_kSunDepth=-1,s_kSunSeen=-1;
        // where on each cascade's map something on screen looks (SunSeen in the cull shader)
        private static readonly int SunDepthId=Shader.PropertyToID("_WireSunDepth"),
            SunDepthTilesId=Shader.PropertyToID("_WireSunDepthTiles"),SunSeenId=Shader.PropertyToID("_WireSunSeen"),
            SunInvVPId=Shader.PropertyToID("_WireSunInvVP"),SunScreenId=Shader.PropertyToID("_WireSunScreen");
        private static readonly GraphicsBuffer[] s_sunSeen=new GraphicsBuffer[4];
        private static readonly uint[] SunSeenZero=new uint[513];
        private static readonly int[] s_sunScreen=new int[4];
        private static GraphicsBuffer s_sunDepthTiles;
        private static GraphicsBuffer s_sunArgs,s_sunList,s_sunTemp,s_sunCounts;
        private static readonly GraphicsBuffer[] s_sunCapture=new GraphicsBuffer[4];
        private static readonly CommandBuffer[] s_sunBefore=new CommandBuffer[4];
        private static readonly ShadowMapPass[] SunPasses={ShadowMapPass.DirectionalCascade0,
            ShadowMapPass.DirectionalCascade1,ShadowMapPass.DirectionalCascade2,ShadowMapPass.DirectionalCascade3};
        private static readonly uint[] SunZero=new uint[19];
        private static readonly int SunPlanesId=Shader.PropertyToID("_WireSunPlanes"),
            SunPlaneCountId=Shader.PropertyToID("_WireSunPlaneCount"),SunMarginId=Shader.PropertyToID("_WireSunMarginTexels");
        private static readonly Plane[] s_sunFrustum=new Plane[6];
        private static readonly Vector4[] s_sunPlanes=new Vector4[18];
        // the frustum's edges, as pairs of Unity's planes (left, right, down, up, near, far)
        private static readonly int[] SunEdges={0,2,0,3,0,4,0,5,1,2,1,3,1,4,1,5,2,4,2,5,3,4,3,5};
        private static CommandBuffer s_sunRestore,s_sunAfter;
        private static Light s_sunLight;
        private static Material s_sunMaterial;
        private static MaterialPropertyBlock s_sunFade,s_sunNoFade;
        private static bool s_sunMarked,s_sunFailed;

        private static int FilterSunTiles(CompactTile[] source,int count,GpuBatch[] batches,CompactTile[] dest,out int multi)
        {
            int n=0;multi=0;
            for(int i=0;i<count;i++)
            {
                CompactTile tile=source[i];
                if(batches[(int)tile.Batch].ArgShadow==Free)continue;
                tile.First=(uint)(n-(int)tile.Tile);
                dest[n++]=tile;
                if(tile.Count>1)multi++;
            }
            return n;
        }
        private static CompactTile[] s_sunTiles=new CompactTile[256];
        private static GraphicsBuffer s_sunTilesBuf;
        private static int s_sunCount,s_sunMultiCount;
        private static bool s_sunTilesDirty=true;
        private static GraphicsBuffer SunTileBuffer=>s_sunCount==s_compactCount?s_compactTilesBuf:s_sunTilesBuf;

        private static void SunBuildTiles()
        {
            if(!s_sunTilesDirty)return;
            if(s_sunRestore!=null)SunDetach();
            if(s_sunTiles.Length<s_compactCount)Array.Resize(ref s_sunTiles,Mathf.NextPowerOfTwo(s_compactCount));
            s_sunCount=FilterSunTiles(s_compactTiles,s_compactCount,s_batchData,s_sunTiles,out s_sunMultiCount);
            if(s_sunCount>0 && s_sunCount!=s_compactCount)
            {
                if(s_sunTilesBuf==null || s_sunTilesBuf.count<s_sunCount)
                {
                    s_sunTilesBuf?.Release();
                    s_sunTilesBuf=new GraphicsBuffer(GraphicsBuffer.Target.Structured,Mathf.NextPowerOfTwo(Mathf.Max(64,s_sunCount)),16);
                }
                s_sunTilesBuf.SetData(s_sunTiles,0,0,s_sunCount);
            }
            s_sunTilesDirty=false;
        }

        internal static void SunSettingChanged()
        {
            SunDetach();
            s_sunFailed=false;
        }

        // Do not leave a light with commands referencing a resized buffer.
        private static void SunInvalidate()
        {
            s_sunTilesDirty=true;
            if(s_sunLight!=null || s_sunRestore!=null)SunDetach();
        }
        private static void SunDetach()
        {
            if(s_sunLight!=null)
            {
                foreach(CommandBuffer cb in s_sunBefore)
                    if(cb!=null)s_sunLight.RemoveCommandBuffer(LightEvent.BeforeShadowMapPass,cb);
                if(s_sunAfter!=null)s_sunLight.RemoveCommandBuffer(LightEvent.AfterShadowMapPass,s_sunAfter);
            }
            for(int i=0;i<4;i++){s_sunBefore[i]?.Release();s_sunBefore[i]=null;}
            s_sunRestore?.Release();s_sunAfter?.Release();s_sunRestore=s_sunAfter=null;
            s_sunLight=null;
            GpuBench.ExternalSunMarkers(false);
        }
        private static void SunShutdown()
        {
            SunDetach();
            s_sunArgs?.Release();s_sunList?.Release();s_sunTemp?.Release();s_sunCounts?.Release();
            s_sunArgs=s_sunList=s_sunTemp=s_sunCounts=null;
            s_sunTilesBuf?.Release();s_sunTilesBuf=null;s_sunCount=s_sunMultiCount=0;s_sunTilesDirty=true;
            for(int i=0;i<4;i++){s_sunCapture[i]?.Release();s_sunCapture[i]=null;s_sunSeen[i]?.Release();s_sunSeen[i]=null;}
            s_sunDepthTiles?.Release();s_sunDepthTiles=null;
            if(s_sunMaterial!=null)Object.Destroy(s_sunMaterial);
            s_sunMaterial=null;s_sunFade=s_sunNoFade=null;
            s_kSunInit=s_kSunRestore=s_kSunTiles=s_kSunPack=s_kSunDepth=s_kSunSeen=-1;
            s_sunFailed=false;
        }
        private static void SunBind(CommandBuffer cb,int kernel,int count)
        {
            ComputeShader cs=CullCompute;
            int width=Mathf.Min(65535,count);
            cb.SetComputeIntParam(cs,CompactCountId,count);
            cb.SetComputeIntParam(cs,CompactWidthId,width);
            cb.SetComputeBufferParam(cs,kernel,BatchesId,s_batchBuf);
            cb.SetComputeBufferParam(cs,kernel,CompactTilesId,SunTileBuffer);
            cb.SetComputeBufferParam(cs,kernel,SunArgsId,s_sunArgs);
            cb.SetComputeBufferParam(cs,kernel,SunListId,s_sunList);
        }
        private static void SunDispatch(CommandBuffer cb,int kernel,int count)
        {
            int width=Mathf.Min(65535,count);
            cb.DispatchCompute(CullCompute,kernel,width,(count+width-1)/width,1);
        }
        private static void SunRecordInit(CommandBuffer cb)
        {
            int k=s_kSunInit;
            SunBind(cb,k,s_sunCount);
            cb.SetComputeBufferParam(CullCompute,k,ArgsInId,s_argsBuf);
            cb.SetComputeBufferParam(CullCompute,k,SunSourceId,s_listBuf);
            SunDispatch(cb,k,s_sunCount);
        }
        private static void SunRecordRestore(CommandBuffer cb)
        {
            int k=s_kSunRestore;
            cb.SetComputeIntParam(CullCompute,SunBatchCountId,s_ids);
            cb.SetComputeBufferParam(CullCompute,k,BatchesId,s_batchBuf);
            cb.SetComputeBufferParam(CullCompute,k,ArgsInId,s_argsBuf);
            cb.SetComputeBufferParam(CullCompute,k,SunArgsId,s_sunArgs);
            cb.DispatchCompute(CullCompute,k,(s_ids+63)/64,1,1);
        }
        private static void SunRecordBefore(CommandBuffer cb,int pass)
        {
            if(s_sunMarked)GpuBench.BeginSun(cb,pass);
            // Capture the engine's active VP rather than reconstructing
            // cascade sizes from QualitySettings or the main camera.
            cb.SetBufferData(s_sunCapture[pass],SunZero,0,0,SunZero.Length);
            cb.SetRandomWriteTarget(1,s_sunCapture[pass],false);
            cb.DrawProcedural(Matrix4x4.identity,s_sunMaterial,0,MeshTopology.Triangles,3,1);
            cb.ClearRandomWriteTargets();

            // The screen is drawn by now: its depth once, then what it looks at on this cascade.
            int k;
            if(pass==0)
            {
                k=s_kSunDepth;
                cb.SetComputeTextureParam(CullCompute,k,SunDepthId,BuiltinRenderTextureType.ResolvedDepth);
                cb.SetComputeBufferParam(CullCompute,k,SunDepthTilesId,s_sunDepthTiles);
                cb.DispatchCompute(CullCompute,k,s_sunScreen[2],s_sunScreen[3],1);
            }
            k=s_kSunSeen;
            cb.SetBufferData(s_sunSeen[pass],SunSeenZero,0,0,SunSeenZero.Length);
            cb.SetComputeBufferParam(CullCompute,k,SunDepthTilesId,s_sunDepthTiles);
            cb.SetComputeBufferParam(CullCompute,k,SunCaptureId,s_sunCapture[pass]);
            cb.SetComputeBufferParam(CullCompute,k,SunSeenId,s_sunSeen[pass]);
            cb.DispatchCompute(CullCompute,k,(s_sunScreen[2]*s_sunScreen[3]+63)/64,1,1);

            k=s_kSunTiles;
            SunBind(cb,k,s_sunCount);
            cb.SetComputeBufferParam(CullCompute,k,SunSeenId,s_sunSeen[pass]);
            cb.SetComputeBufferParam(CullCompute,k,ItemsId,s_itemBuf);
            cb.SetComputeBufferParam(CullCompute,k,ArgsInId,s_argsBuf);
            cb.SetComputeBufferParam(CullCompute,k,SunSourceId,s_listBuf);
            cb.SetComputeBufferParam(CullCompute,k,SunCaptureId,s_sunCapture[pass]);
            cb.SetComputeBufferParam(CullCompute,k,SunTempId,s_sunTemp);
            cb.SetComputeBufferParam(CullCompute,k,SunCountsId,s_sunCounts);
            SunDispatch(cb,k,s_sunCount);
            if(s_sunMultiCount==0)return;
            k=s_kSunPack;
            SunBind(cb,k,s_sunMultiCount);
            cb.SetComputeBufferParam(CullCompute,k,SunTempId,s_sunTemp);
            cb.SetComputeBufferParam(CullCompute,k,SunCountsId,s_sunCounts);
            SunDispatch(cb,k,s_sunMultiCount);
        }

        // What can shadow anything the camera sees: the view stretched toward the sun. A plane the
        // shadows travel away from or along stays; across each edge between such a plane and one
        // they travel into, a plane along the sun closes the side. Set every frame, so the sun and
        // camera never need a re-cull. Reflections and other lights keep the complete lists.
        private static void SunView(Camera cam,Light light)
        {
            GeometryUtility.CalculateFrustumPlanes(cam,s_sunFrustum);
            Vector3 d=light.transform.forward;
            int n=0;
            for(int i=0;i<6;i++)
            {
                Plane p=s_sunFrustum[i];
                if(Vector3.Dot(p.normal,d)<=0f)s_sunPlanes[n++]=new Vector4(p.normal.x,p.normal.y,p.normal.z,p.distance);
            }
            for(int e=0;e<SunEdges.Length;e+=2)
            {
                Plane a=s_sunFrustum[SunEdges[e]],b=s_sunFrustum[SunEdges[e+1]];
                float da=Vector3.Dot(a.normal,d),db=Vector3.Dot(b.normal,d);
                if((da<=0f)==(db<=0f))continue;
                if(da>0f){Plane t=a;a=b;b=t;float x=da;da=db;db=x;}
                Vector3 normal=db*a.normal-da*b.normal;
                float length=normal.magnitude;
                if(length<1e-4f)continue;
                float w=(db*a.distance-da*b.distance)/length;
                normal/=length;
                s_sunPlanes[n++]=new Vector4(normal.x,normal.y,normal.z,w);
            }
            ComputeShader cs=CullCompute;
            cs.SetVectorArray(SunPlanesId,s_sunPlanes);
            cs.SetInt(SunPlaneCountId,n);
            // Unity's widest sun filter (PCF 7x7) reads 4 texels each way, 4*sqrt(2) diagonally;
            // the casters' normal bias moves them by up to its setting times that
            cs.SetFloat(SunMarginId,5.657f*(1f+light.shadowNormalBias));
            cs.SetMatrix(SunInvVPId,(GL.GetGPUProjectionMatrix(cam.projectionMatrix,false)*cam.worldToCameraMatrix).inverse);
            cs.SetInts(SunScreenId,s_sunScreen);
        }

        private static bool SunPrepare(bool culled,Camera cam)
        {
            if(Plugin.SunCascadeSelection==null || !Plugin.SunCascadeSelection.Value)
            {SunInvalidate();return false;}
            Light light=EnvMan.instance!=null?EnvMan.instance.m_dirLight:null;
            if(s_ids<=0 || s_ids>65535*64 ||
                s_sunFailed || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D11 ||
                SystemInfo.graphicsShaderLevel<50 || SunProjectionShader==null || !SunProjectionShader.isSupported ||
                light==null || light.type!=LightType.Directional || s_compactCount==0 ||
                s_compactTilesBuf==null || s_argsBuf==null || s_listBuf==null || cam==null)
            {
                SunInvalidate();return false;
            }
            try
            {
                SunBuildTiles();
                s_sunScreen[0]=cam.pixelWidth;s_sunScreen[1]=cam.pixelHeight;
                s_sunScreen[2]=(cam.pixelWidth+15)/16;s_sunScreen[3]=(cam.pixelHeight+15)/16;
                SunView(cam,light);
                if(s_sunCount==0){if(s_sunRestore!=null)SunDetach();return false;}
                bool newArgs=s_sunArgs==null || s_sunArgs.count!=s_argsBuf.count;
                bool newList=s_sunList==null || s_sunList.count!=s_listBuf.count;
                bool newCounts=s_sunCounts==null || s_sunCounts.count<s_sunCount;
                int tempCount=s_sunMultiCount==0?1:Mathf.NextPowerOfTwo(Mathf.Max(s_shownListSize,1024));
                bool newTemp=s_sunTemp==null || s_sunTemp.count<tempCount;
                int depthCount=s_sunScreen[2]*s_sunScreen[3]*2;
                bool newDepth=s_sunDepthTiles==null || s_sunDepthTiles.count!=depthCount;
                if(newArgs||newList||newCounts||newTemp||newDepth||light!=s_sunLight||s_sunMarked!=GpuBench.Active)
                    SunDetach();
                if(newDepth){s_sunDepthTiles?.Release();s_sunDepthTiles=new GraphicsBuffer(GraphicsBuffer.Target.Structured,depthCount,4);}
                if(newArgs){s_sunArgs?.Release();s_sunArgs=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments,s_argsBuf.count,4);}
                if(newList)
                {
                    s_sunList?.Release();s_sunList=new GraphicsBuffer(GraphicsBuffer.Target.Structured,s_listBuf.count,4);
                    if(s_sunFade==null){s_sunFade=new MaterialPropertyBlock();s_sunNoFade=new MaterialPropertyBlock();s_sunNoFade.SetFloat("_WireNoFade",1f);}
                    s_sunFade.SetBuffer(ListId,s_sunList);s_sunNoFade.SetBuffer(ListId,s_sunList);
                }
                if(newCounts){s_sunCounts?.Release();s_sunCounts=new GraphicsBuffer(GraphicsBuffer.Target.Structured,Mathf.NextPowerOfTwo(s_sunCount),4);}
                if(newTemp){s_sunTemp?.Release();s_sunTemp=new GraphicsBuffer(GraphicsBuffer.Target.Structured,tempCount,4);}
                bool attached=s_sunRestore!=null;
                if(!attached)
                {
                    if(s_kSunRestore<0)
                    {
                        s_kSunInit=CullCompute.FindKernel("SunInit");
                        s_kSunRestore=CullCompute.FindKernel("SunRestore");
                        s_kSunTiles=CullCompute.FindKernel("SunTiles");
                        s_kSunPack=CullCompute.FindKernel("SunPack");
                        s_kSunDepth=CullCompute.FindKernel("SunDepthTiles");
                        s_kSunSeen=CullCompute.FindKernel("SunSeen");
                    }
                    if(s_sunMaterial==null)s_sunMaterial=new Material(SunProjectionShader){hideFlags=HideFlags.HideAndDontSave};
                    s_sunLight=light;s_sunMarked=GpuBench.Active;
                    GpuBench.ExternalSunMarkers(true);
                    s_sunRestore=new CommandBuffer{name="Wire sun: initialize all-shadow lists"};
                    SunRecordInit(s_sunRestore);
                    s_sunAfter=new CommandBuffer{name="Wire sun: restore all-shadow lists"};
                    SunRecordRestore(s_sunAfter);
                    if(s_sunMarked)GpuBench.EndSun(s_sunAfter);
                    for(int i=0;i<4;i++)
                    {
                        if(s_sunCapture[i]==null)
                        {
                            s_sunCapture[i]=new GraphicsBuffer(GraphicsBuffer.Target.Structured,19,4);
                            s_sunCapture[i].SetData(SunZero);
                        }
                        if(s_sunSeen[i]==null)s_sunSeen[i]=new GraphicsBuffer(GraphicsBuffer.Target.Structured,SunSeenZero.Length,4);
                        var cb=s_sunBefore[i]=new CommandBuffer{name="Wire sun: exact cascade selection "+i};
                        SunRecordBefore(cb,i);
                        light.AddCommandBuffer(LightEvent.BeforeShadowMapPass,cb,SunPasses[i]);
                    }
                    light.AddCommandBuffer(LightEvent.AfterShadowMapPass,s_sunAfter,SunPasses[0]|SunPasses[1]|SunPasses[2]|SunPasses[3]);
                }
                // Main culling rewrites the original complete lists. The
                // duplicate is valid for point lights before the sun too.
                if(culled || !attached)Graphics.ExecuteCommandBuffer(s_sunRestore);
                return true;
            }
            catch(Exception e)
            {
                SunDetach();s_sunFailed=true;
                Plugin.Log.LogWarning("[sun selection] fallback to original path: "+e.Message);
                return false;
            }
        }
        private static void SunDraw(Group g,Camera cam)
        {
            RenderParams rp=g.RpShadow;
            rp.camera=cam;
            rp.matProps=g.FadeParts==0?s_sunNoFade:s_sunFade;
            Graphics.RenderMeshIndirect(rp,g.P.M,s_sunArgs,g.Batches.Count,g.FirstShadow);
        }
    }
}
