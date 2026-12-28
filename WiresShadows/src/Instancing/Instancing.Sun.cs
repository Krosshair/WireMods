using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace WiresShadows
{
    // The sun's shadows of everything batched. Unity draws a shadow caster again into each of the sun's
    // cascades. Here Unity only makes the maps and draws what isn't batched; on the way each cascade notes
    // its matrix, bias and square of the atlas (WireSunProjection), and after the last one a single set of
    // instanced draws fills all of them: an instance is a part and the cascade it goes into (SunAll picks
    // them by where on each map something on screen looks, WireBatch.cginc places them).
    internal static partial class Instancing
    {
        internal static Shader SunProjectionShader;
        private const string SunKeyword="WIRE_SUN_ALL";
        private const int SunWords=28,SunSeenWords=513; // a cascade's, in the capture and in the map of what's looked at
        private const float SunViewport=8192f; // Unity's largest shadow map; the atlas is its first corner
        private static readonly int SunSourceId=Shader.PropertyToID("_WireSunSource"),
            SunCaptureId=Shader.PropertyToID("_WireSunCapture"),SunArgsId=Shader.PropertyToID("_WireSunArgs"),
            SunListId=Shader.PropertyToID("_WireSunList"),SunBatchCountId=Shader.PropertyToID("_WireSunBatchCount"),
            SunPassId=Shader.PropertyToID("_WireSunPass"),SunMapsId=Shader.PropertyToID("_WireSunMaps"),
            SunMapCountId=Shader.PropertyToID("_WireSunMapCount"),SunListFirstId=Shader.PropertyToID("_WireSunListFirst"),
            SunViewId=Shader.PropertyToID("_WireSunView"),
            SunDepthId=Shader.PropertyToID("_WireSunDepth"),SunDepthTilesId=Shader.PropertyToID("_WireSunDepthTiles"),
            SunSeenId=Shader.PropertyToID("_WireSunSeen"),SunInvVPId=Shader.PropertyToID("_WireSunInvVP"),
            SunScreenId=Shader.PropertyToID("_WireSunScreen"),SunEyeId=Shader.PropertyToID("_WireSunEye"),
            SunAheadId=Shader.PropertyToID("_WireSunAhead"),LitReachId=Shader.PropertyToID("_WireLitReach");
        private static int s_kSunClear=-1,s_kSunAll,s_kLitAll,s_kSunDepth,s_kSunSeen;
        private static readonly int[] s_sunScreen=new int[4];
        private static GraphicsBuffer s_sunDepthTiles,s_sunSeen,s_sunCapture,s_litCapture,s_sunArgs,s_sunList;
        private static readonly uint[] SunZero=new uint[4*SunWords],LitZero=new uint[6*SunWords],SunSeenZero=new uint[4*SunSeenWords];
        private static readonly CommandBuffer[] s_sunBefore=new CommandBuffer[4];
        private static CommandBuffer s_sunAfter;
        private static readonly ShadowMapPass[] SunPasses={ShadowMapPass.DirectionalCascade0,
            ShadowMapPass.DirectionalCascade1,ShadowMapPass.DirectionalCascade2,ShadowMapPass.DirectionalCascade3};
        private static readonly int SunPlanesId=Shader.PropertyToID("_WireSunPlanes"),
            SunPlaneCountId=Shader.PropertyToID("_WireSunPlaneCount"),SunMarginId=Shader.PropertyToID("_WireSunMarginTexels");
        private static readonly Plane[] s_sunFrustum=new Plane[6];
        private static readonly Vector4[] s_sunPlanes=new Vector4[18];
        // the frustum's edges, as pairs of Unity's planes (left, right, down, up, near, far)
        private static readonly int[] SunEdges={0,2,0,3,0,4,0,5,1,2,1,3,1,4,1,5,2,4,2,5,3,4,3,5};
        private static Light s_sunLight;
        private static int s_sunMaps;          // cascades the commands are for
        private static Material s_sunMaterial;
        private static MaterialPropertyBlock s_sunProps;
        private static Mesh s_sunStand;
        private static bool s_sunFailed;

        // The commands name buffers and batches: recorded again when those change.
        private static void SunInvalidate(){ if(s_sunLight!=null)SunDetach(); }
        private static void SunDetach()
        {
            if(s_sunLight!=null)
            {
                foreach(CommandBuffer cb in s_sunBefore)
                    if(cb!=null)s_sunLight.RemoveCommandBuffer(LightEvent.BeforeShadowMapPass,cb);
                if(s_sunAfter!=null)s_sunLight.RemoveCommandBuffer(LightEvent.AfterShadowMapPass,s_sunAfter);
            }
            for(int i=0;i<4;i++){s_sunBefore[i]?.Release();s_sunBefore[i]=null;}
            s_sunAfter?.Release();s_sunAfter=null;
            LitDetach();
            s_sunLight=null;
        }
        private static void SunShutdown()
        {
            SunDetach();
            s_sunArgs?.Release();s_sunList?.Release();
            s_sunCapture?.Release();s_litCapture?.Release();s_litCapture=null;s_sunSeen?.Release();s_sunDepthTiles?.Release();
            s_sunArgs=s_sunList=s_sunCapture=s_sunSeen=s_sunDepthTiles=null;
            if(s_sunMaterial!=null)Object.Destroy(s_sunMaterial);
            if(s_sunStand!=null)Object.Destroy(s_sunStand);
            s_sunMaterial=null;s_sunStand=null;s_sunProps=null;
            s_kSunClear=-1;
            s_sunFailed=false;
        }
        private static void SunRecordBefore(CommandBuffer cb,int pass)
        {
            if(pass==0)cb.SetBufferData(s_sunCapture,SunZero);
            // the cascade's active matrix, rather than one worked out from QualitySettings or the camera
            RecordNote(cb,s_sunCapture,pass);
        }
        // The map being drawn notes its matrix, bias and place.
        private static void RecordNote(CommandBuffer cb,GraphicsBuffer capture,int pass)
        {
            s_sunProps.Clear();s_sunProps.SetInteger(SunPassId,pass);
            cb.SetRandomWriteTarget(1,capture,false);
            cb.DrawProcedural(Matrix4x4.identity,s_sunMaterial,0,MeshTopology.Triangles,3,1,s_sunProps);
            cb.ClearRandomWriteTargets();
        }
        private static void SunRecordAfter(CommandBuffer cb,Camera cam,Light light)
        {
            ComputeShader cs=CullCompute;
            // what the screen looks at on each cascade
            int k=s_kSunDepth,tiles=s_sunScreen[2]*s_sunScreen[3];
            cb.SetComputeTextureParam(cs,k,SunDepthId,BuiltinRenderTextureType.ResolvedDepth);
            cb.SetComputeBufferParam(cs,k,SunDepthTilesId,s_sunDepthTiles);
            cb.DispatchCompute(cs,k,s_sunScreen[2],s_sunScreen[3],1);
            k=s_kSunSeen;
            cb.SetComputeIntParam(cs,SunMapCountId,s_sunMaps);
            cb.SetBufferData(s_sunSeen,SunSeenZero);
            cb.SetComputeBufferParam(cs,k,SunDepthTilesId,s_sunDepthTiles);
            cb.SetComputeBufferParam(cs,k,SunCaptureId,s_sunCapture);
            cb.SetComputeBufferParam(cs,k,SunSeenId,s_sunSeen);
            cb.DispatchCompute(cs,k,(tiles+63)/64,1,1);
            // what goes where
            cb.SetComputeBufferParam(cs,s_kSunAll,SunSeenId,s_sunSeen);
            RecordPick(cb,s_kSunAll,s_sunCapture);
            // the draws, over the whole atlas. Depth offset 1, 1: what Unity draws its casters with
            // (compared in a built player, WireSunOne).
            cb.SetViewport(new Rect(0,0,SunViewport,SunViewport));
            cb.DisableScissorRect();
            cb.EnableShaderKeyword(SunKeyword);
            cb.SetGlobalDepthBias(1f,1f);
            CastDraws(cb,s_sunList,s_sunArgs,cam.cullingMask&light.cullingMask,s_sunCapture,null);
            cb.SetGlobalDepthBias(0f,0f);
            cb.DisableShaderKeyword(SunKeyword);
        }

        // Picks every part's maps by the matrices noted, into the draws' commands and lists.
        private static void RecordPick(CommandBuffer cb,int pick,GraphicsBuffer capture)
        {
            ComputeShader cs=CullCompute;
            int k=s_kSunClear;
            cb.SetComputeIntParam(cs,SunBatchCountId,s_ids);
            cb.SetComputeIntParam(cs,SunListFirstId,s_shownListSize);
            cb.SetComputeBufferParam(cs,k,BatchesId,s_batchBuf);
            cb.SetComputeBufferParam(cs,k,ArgsInId,s_argsBuf);
            cb.SetComputeBufferParam(cs,k,SunArgsId,s_sunArgs);
            cb.DispatchCompute(cs,k,(s_ids+63)/64,1,1);
            k=pick;
            int width=Mathf.Min(65535,s_compactCount);
            cb.SetComputeIntParam(cs,CompactCountId,s_compactCount);
            cb.SetComputeIntParam(cs,CompactWidthId,width);
            cb.SetComputeBufferParam(cs,k,BatchesId,s_batchBuf);
            cb.SetComputeBufferParam(cs,k,CompactTilesId,s_compactTilesBuf);
            cb.SetComputeBufferParam(cs,k,ItemsId,s_itemBuf);
            cb.SetComputeBufferParam(cs,k,ArgsInId,s_argsBuf);
            cb.SetComputeBufferParam(cs,k,SunSourceId,s_listBuf);
            cb.SetComputeBufferParam(cs,k,SunCaptureId,capture);
            cb.SetComputeBufferParam(cs,k,SunArgsId,s_sunArgs);
            cb.SetComputeBufferParam(cs,k,SunListId,s_sunList);
            cb.DispatchCompute(cs,k,width,(s_compactCount+width-1)/width,1);
        }

        // What can shadow anything the camera sees: the view stretched toward the sun. A plane the
        // shadows travel away from or along stays; across each edge between such a plane and one
        // they travel into, a plane along the sun closes the side. Set every frame, so the sun and
        // camera never need a re-cull. Reflections and other lights keep the complete lists.
        private static void SunView(Camera cam,Light light)
        {
            View.Planes(cam, s_sunFrustum);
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
            cs.SetMatrix(SunInvVPId,View.InverseViewProjection(cam));
            cs.SetInts(SunScreenId,s_sunScreen);
            // each caster only into the cascades read where its shadow falls (SunBefore in the cull shader);
            // 0 keeps every map complete
            float up=Mathf.Tan(cam.fieldOfView*0.5f*Mathf.Deg2Rad),across=up*cam.aspect;
            bool once=QualitySettings.shadowProjection==ShadowProjection.StableFit && !cam.orthographic;
            Vector3 eye=cam.transform.position,ahead=cam.transform.forward;
            cs.SetVector(SunEyeId,new Vector4(eye.x,eye.y,eye.z,once?1f/Mathf.Sqrt(up*up+across*across):0f));
            cs.SetVector(SunAheadId,ahead);
        }

        private static GraphicsBuffer SunBuffer(ref GraphicsBuffer buffer,GraphicsBuffer.Target target,int count)
        {
            if(buffer!=null && buffer.count==count)return buffer;
            SunDetach();
            buffer?.Release();
            return buffer=new GraphicsBuffer(target,count,4);
        }
        private static bool SunPrepare(Camera cam)
        {
            Light light=EnvMan.instance!=null?EnvMan.instance.m_dirLight:null;
            int maps=QualitySettings.shadowCascades;
            if(s_ids<=0 || s_ids>65535*64 || maps<1 || maps>4 ||
                s_sunFailed || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D11 ||
                SystemInfo.graphicsShaderLevel<50 || !SystemInfo.supportsRenderTargetArrayIndexFromVertexShader || SunProjectionShader==null || !SunProjectionShader.isSupported ||
                light==null || light.type!=LightType.Directional || s_compactCount==0 ||
                s_compactTilesBuf==null || s_argsBuf==null || s_listBuf==null || cam==null)
            {
                SunInvalidate();return false;
            }
            try
            {
                int wide=cam.pixelWidth,high=cam.pixelHeight;
                s_sunScreen[0]=wide;s_sunScreen[1]=high;s_sunScreen[2]=(wide+15)/16;s_sunScreen[3]=(high+15)/16;
                SunView(cam,light);
                SunBuffer(ref s_sunCapture,GraphicsBuffer.Target.Structured,SunZero.Length);
                SunBuffer(ref s_litCapture,GraphicsBuffer.Target.Structured,LitZero.Length);
                CullCompute.SetFloat(LitReachId,ShadowCache.RippleReach);
                SunBuffer(ref s_sunSeen,GraphicsBuffer.Target.Structured,SunSeenZero.Length);
                SunBuffer(ref s_sunDepthTiles,GraphicsBuffer.Target.Structured,s_sunScreen[2]*s_sunScreen[3]*2);
                SunBuffer(ref s_sunArgs,GraphicsBuffer.Target.IndirectArguments,s_argsBuf.count);
                SunBuffer(ref s_sunList,GraphicsBuffer.Target.Structured,Mathf.NextPowerOfTwo(Mathf.Max(1024,(s_listSize-s_shownListSize)*6)));
                int layers=cam.cullingMask&light.cullingMask;
                if(light!=s_sunLight || maps!=s_sunMaps || layers!=s_sunLayers)SunDetach();
                if(s_sunLight==null)
                {
                    if(s_kSunClear<0)
                    {
                        s_kSunAll=CullCompute.FindKernel("SunAll");
                        s_kLitAll=CullCompute.FindKernel("LitAll");
                        s_kSunDepth=CullCompute.FindKernel("SunDepthTiles");
                        s_kSunSeen=CullCompute.FindKernel("SunSeen");
                        s_kSunClear=CullCompute.FindKernel("SunClear");
                    }
                    if(s_sunMaterial==null)s_sunMaterial=new Material(SunProjectionShader){hideFlags=HideFlags.HideAndDontSave};
                    if(s_sunProps==null)s_sunProps=new MaterialPropertyBlock();
                    s_sunLight=light;s_sunMaps=maps;s_sunLayers=layers;
                    for(int i=0;i<maps;i++)
                    {
                        var cb=s_sunBefore[i]=new CommandBuffer{name="Wire sun: note cascade "+i};
                        SunRecordBefore(cb,i);
                        light.AddCommandBuffer(LightEvent.BeforeShadowMapPass,cb,SunPasses[i]);
                    }
                    s_sunAfter=new CommandBuffer{name="Wire sun: all cascades"};
                    SunRecordAfter(s_sunAfter,cam,light);
                    light.AddCommandBuffer(LightEvent.AfterShadowMapPass,s_sunAfter,SunPasses[maps-1]);
                }
                LitPrepare(cam);
                SunStand(cam);
                return true;
            }
            catch(Exception e)
            {
                SunDetach();s_sunFailed=true;
                Plugin.Log.LogWarning("[sun shadows] fallback to Unity's draws: "+e.Message);
                return false;
            }
        }
        private static int s_sunLayers;
        // Unity makes no map for a cascade nothing casts into, and fits their depth to what does. A caster
        // the size of everything batched, with no surface, stands in for it.
        private static void SunStand(Camera cam)
        {
            // by hand rather than Bounds.Encapsulate, which takes ten times as long over them all
            Group first=null;
            float x0=0f,y0=0f,z0=0f,x1=0f,y1=0f,z1=0f;
            foreach(Group g in s_groupList)
            {
                if(!g.Casts || !g.HasBox || g.ShadowParts==0 || (s_sunLayers&(1<<g.RpShadow.layer))==0)continue;
                Bounds box=g.RpShadow.worldBounds;
                Vector3 c=box.center,e=box.extents;
                float ax=c.x-e.x,ay=c.y-e.y,az=c.z-e.z,bx=c.x+e.x,by=c.y+e.y,bz=c.z+e.z;
                if(first==null){first=g;x0=ax;y0=ay;z0=az;x1=bx;y1=by;z1=bz;continue;}
                if(ax<x0)x0=ax;if(ay<y0)y0=ay;if(az<z0)z0=az;
                if(bx>x1)x1=bx;if(by>y1)y1=by;if(bz>z1)z1=bz;
            }
            if(first==null)return;
            var all=new Bounds(new Vector3((x0+x1)*.5f,(y0+y1)*.5f,(z0+z1)*.5f),new Vector3(x1-x0,y1-y0,z1-z0));
            if(s_sunStand==null)
            {
                s_sunStand=new Mesh{name="Wire sun stand-in",hideFlags=HideFlags.HideAndDontSave};
                s_sunStand.vertices=new Vector3[3];
                s_sunStand.SetIndices(new[]{0,1,2},MeshTopology.Triangles,0,false);
            }
            var rp=new RenderParams(s_sunMaterial){camera=cam,layer=first.RpShadow.layer,worldBounds=all,shadowCastingMode=ShadowCastingMode.ShadowsOnly};
            Graphics.RenderMesh(rp,s_sunStand,0,Matrix4x4.identity);
        }
        // The other lights Unity makes shadow maps for: a carried torch, lightning, an effect, and every
        // light with the mod's own maps turned off. A point light gets one set of draws for all six sides,
        // the sun's way: each side notes its matrix, and after the last one LitAll picks the parts and an
        // instance goes to the side it is for. Spot lights and lightning, one map or a few, are drawn map by
        // map. Only batches with a part near the light are drawn (Instancing.Near), recorded again when
        // others come near. None of it is handed to Unity, which would put it in the sun's maps as well.
        private sealed class Lit
        {
            internal Light Light;
            internal bool Point;
            internal CommandBuffer Draws;
            internal HashSet<Batch> Near; // null: all of them (lightning)
            internal Vector3Int Lo,Hi;    // the cells it reaches
            internal int Version;
        }
        private const string LitKeyword="WIRE_LIT_ALL";
        private const int PieceLayer=10; // GetLights wants the layer lit; Valheim's shadowed lights light all
        private static readonly LightType[] LitTypes={LightType.Point,LightType.Spot,LightType.Directional};
        private static readonly List<Lit> s_lit=new List<Lit>();
        private static HashSet<Batch> s_litNear=new HashSet<Batch>();
        private static readonly CommandBuffer[] s_litBefore=new CommandBuffer[6];
        private static ShadowMapPass LitSide(int side)=>(ShadowMapPass)((int)ShadowMapPass.PointlightPositiveX<<side);
        private static void LitDrop(int i)
        {
            Lit l=s_lit[i];
            if(l.Light!=null)
            {
                if(l.Point)foreach(CommandBuffer cb in s_litBefore)l.Light.RemoveCommandBuffer(LightEvent.BeforeShadowMapPass,cb);
                if(l.Draws!=null)l.Light.RemoveCommandBuffer(LightEvent.AfterShadowMapPass,l.Draws);
            }
            l.Draws?.Release();
            s_lit.RemoveAt(i);
        }
        private static void LitDetach()
        {
            for(int i=s_lit.Count-1;i>=0;i--)LitDrop(i);
            for(int i=0;i<6;i++){s_litBefore[i]?.Release();s_litBefore[i]=null;}
        }
        private static void LitPrepare(Camera cam)
        {
            for(int i=s_lit.Count-1;i>=0;i--)
            {
                Light l=s_lit[i].Light;
                if(l==null || !l.isActiveAndEnabled || l.shadows==LightShadows.None || l.type==LightType.Point!=s_lit[i].Point)LitDrop(i);
            }
            foreach(LightType type in LitTypes)
                foreach(Light light in Light.GetLights(type,PieceLayer))
                {
                    if(light==s_sunLight || light.shadows==LightShadows.None)continue;
                    Lit l=null;
                    foreach(Lit known in s_lit)if(known.Light==light){l=known;break;}
                    if(l==null)
                    {
                        l=new Lit{Light=light,Point=type==LightType.Point};
                        if(l.Point)
                            for(int side=0;side<6;side++)
                            {
                                if(s_litBefore[side]==null)
                                    RecordNote(s_litBefore[side]=new CommandBuffer{name="Wire light: note side "+side},s_litCapture,side);
                                light.AddCommandBuffer(LightEvent.BeforeShadowMapPass,s_litBefore[side],LitSide(side));
                            }
                        s_lit.Add(l);
                    }
                    LitFollow(l,type,cam);
                }
        }
        // The light moved, or something was built or taken down: record its draws again if they're of other batches.
        private static void LitFollow(Lit l,LightType type,Camera cam)
        {
            if(type==LightType.Directional)
            {
                if(l.Draws==null)LitRecord(l,cam);
                return;
            }
            Vector3 at=l.Light.transform.position,reach=Vector3.one*(l.Light.range+ShadowCache.RippleReach);
            NearCells(at-reach,at+reach,out Vector3Int lo,out Vector3Int hi);
            if(l.Draws!=null && l.Version==s_nearVersion && lo==l.Lo && hi==l.Hi)return;
            l.Lo=lo;l.Hi=hi;l.Version=s_nearVersion;
            NearFind(lo,hi,s_litNear);
            if(l.Draws!=null && l.Near.SetEquals(s_litNear))return;
            HashSet<Batch> old=l.Near??new HashSet<Batch>();
            l.Near=s_litNear;s_litNear=old;
            LitRecord(l,cam);
        }
        private static void LitRecord(Lit l,Camera cam)
        {
            ShadowMapPass when=l.Point?LitSide(5):ShadowMapPass.All;
            CommandBuffer cb=l.Draws;
            if(cb==null)cb=l.Draws=new CommandBuffer{name="Wire light: batched pieces"};
            else{l.Light.RemoveCommandBuffer(LightEvent.AfterShadowMapPass,cb);cb.Clear();}
            if(l.Point)
            {
                RecordPick(cb,s_kLitAll,s_litCapture);
                cb.SetRenderTarget(new RenderTargetIdentifier(BuiltinRenderTextureType.CurrentActive,0,CubemapFace.Unknown,-1));
                cb.EnableShaderKeyword(LitKeyword);
            }
            cb.SetGlobalDepthBias(1f,1f);
            if(l.Point)CastDraws(cb,s_sunList,s_sunArgs,cam.cullingMask,s_litCapture,l.Near);
            else CastDraws(cb,s_listBuf,s_argsBuf,cam.cullingMask,null,l.Near);
            cb.SetGlobalDepthBias(0f,0f);
            if(l.Point)
            {
                cb.DisableShaderKeyword(LitKeyword);
                cb.SetBufferData(s_litCapture,LitZero); // the next light may not draw every side
            }
            l.Light.AddCommandBuffer(LightEvent.AfterShadowMapPass,cb,when);
        }
        // maps: what the instances' maps noted, null when they go into the one being drawn.
        // only: the batches to draw, null for all.
        private static void CastDraws(CommandBuffer cb,GraphicsBuffer list,GraphicsBuffer args,int layers,GraphicsBuffer maps,HashSet<Batch> only)
        {
            // on each draw, never as globals: those stay set and break the draws Unity makes after
            s_sunProps.Clear();
            s_sunProps.SetBuffer(ListId,list);
            s_sunProps.SetBuffer(DrawArgsId,args);
            if(maps!=null)
            {
                s_sunProps.SetBuffer(SunMapsId,maps);
                s_sunProps.SetFloat(SunViewId,SunViewport);
            }
            foreach(Group g in s_groupList)
            {
                if(!g.Casts || (layers&(1<<g.RpShadow.layer))==0)continue;
                Material draw=g.RpShadow.material;
                int pass=draw.FindPass("ShadowCaster");
                if(pass<0)continue;
                foreach(Batch b in g.Batches)
                {
                    if(only!=null && !only.Contains(b))continue;
                    int command=(int)s_batchData[b.Id].ArgShadow;
                    s_sunProps.SetInt(CommandId,command);
                    cb.DrawMeshInstancedIndirect(g.P.M,0,draw,pass,args,command*20,s_sunProps);
                }
            }
        }
    }
}
