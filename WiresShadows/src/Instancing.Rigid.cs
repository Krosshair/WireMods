using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal static partial class Instancing
    {
        // Original-shader rigid geometry uses the engine's instancing ABI,
        // including actual per-instance previous transforms and light probes.
        // Our packed indirect shaders do not yet implement object motion.
        // This backend shares the main-camera/benchmark/ownership lifecycle
        // with that renderer; it never replaces gameplay or physics objects.
        [StructLayout(LayoutKind.Sequential)]
        private struct RigidData
        {
            public Matrix4x4 objectToWorld;
            public Matrix4x4 prevObjectToWorld;
        }

        private struct RigidKey : IEquatable<RigidKey>
        {
            internal Mesh Mesh; internal Material Mat;
            internal int Sub, Layer, Priority, CellX, CellY, CellZ;
            internal uint RenderingLayer;
            internal ShadowCastingMode Cast;
            internal LightProbeUsage Probes;
            internal ReflectionProbeUsage Reflections;
            internal MotionVectorGenerationMode Motion;
            internal bool Receive, Mirrored, FragmentZero;

            public bool Equals(RigidKey o) => ReferenceEquals(Mesh,o.Mesh) && ReferenceEquals(Mat,o.Mat) &&
                Sub==o.Sub && Layer==o.Layer && Priority==o.Priority && CellX==o.CellX && CellY==o.CellY && CellZ==o.CellZ &&
                RenderingLayer==o.RenderingLayer && Cast==o.Cast && Probes==o.Probes && Reflections==o.Reflections &&
                Motion==o.Motion && Receive==o.Receive && Mirrored==o.Mirrored && FragmentZero==o.FragmentZero;
            public override bool Equals(object o) => o is RigidKey k && Equals(k);
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Mesh.GetInstanceID()*397 ^ Mat.GetInstanceID();
                    h=h*31+Sub;h=h*31+Layer;h=h*31+Priority;h=h*31+CellX;h=h*31+CellY;h=h*31+CellZ;
                    h=h*31+(int)RenderingLayer;h=h*31+(int)Cast;h=h*31+(int)Probes;h=h*31+(int)Reflections;
                    return (((h*31+(int)Motion)*2+(Receive?1:0))*2+(Mirrored?1:0))*2+(FragmentZero?1:0);
                }
            }
        }

        private sealed class RigidSource
        {
            internal MeshRenderer R;
            internal GameObject Object;
            internal MeshFilter Filter;
            internal ItemDrop Item;
            internal bool IsItem;
            internal Matrix4x4 Previous, Current;
            internal RigidData Submitted;
            internal Owned Packed;
            internal Mesh PackedMesh;
            internal RigidKey PackedState;
            internal Matrix4x4 PackedMatrix;
            internal List<Material> PackedMaterials;
            internal int Frame = -1;
            internal bool Owned;
            internal int Loans;
            internal int Index;
            internal readonly List<RigidMembership> Members = new List<RigidMembership>(2);
        }

        private sealed class RigidGroup
        {
            internal RigidKey Key;
            internal readonly List<RigidData> Data = new List<RigidData>(16);
            internal readonly List<RigidMembership> Members = new List<RigidMembership>(16);
        }

        private sealed class RigidMembership
        {
            internal RigidGroup Group;
            internal int Index;
        }
        private static readonly Dictionary<Renderer,RigidSource> s_rigidByRenderer = new Dictionary<Renderer,RigidSource>();
        private static readonly List<RigidSource> s_rigidSources = new List<RigidSource>();
        private static readonly Dictionary<ItemDrop,List<RigidSource>> s_rigidItems = new Dictionary<ItemDrop,List<RigidSource>>();
        private static readonly Dictionary<RigidKey,RigidGroup> s_rigidGroups = new Dictionary<RigidKey,RigidGroup>();
        private static readonly Stack<RigidGroup> s_rigidFree = new Stack<RigidGroup>();
        private static readonly Stack<RigidMembership> s_rigidMemberFree = new Stack<RigidMembership>();
        private static readonly List<RigidSource> s_rigidDrawn = new List<RigidSource>();
        private static readonly List<Material> s_rigidMats = new List<Material>(4);
        private static readonly List<MeshRenderer> s_rigidFound = new List<MeshRenderer>(8);
        private static readonly Dictionary<Shader,bool> s_rigidDeferred = new Dictionary<Shader,bool>();
        private static readonly Dictionary<Material,bool> s_rigidMaterialFrame = new Dictionary<Material,bool>();
        private static readonly Dictionary<Shader,int[]> s_rigidPropertyIds = new Dictionary<Shader,int[]>();
        private static readonly System.Reflection.FieldInfo s_allDrops = AccessTools.Field(typeof(ItemDrop),"s_instances");
        private sealed class RigidLoan
        {
            internal Camera Camera;
            internal bool All;
            internal readonly List<RigidSource> Sources = new List<RigidSource>();
        }
        private static readonly Stack<RigidLoan> s_rigidLoans = new Stack<RigidLoan>();
        private static readonly Stack<RigidLoan> s_rigidLoanFree = new Stack<RigidLoan>();
        private static int s_rigidFrame = -1, s_rigidOwnedLayers, s_rigidAllLoans;
        private static bool s_rigidApiFailed, s_rigidRunning;
        private static MaterialPropertyBlock s_rigidZero, s_rigidBlock;
        // Unity desktop shader variants default to 500; native submission may split further.
        // Chunking covers all instances, never a scene/quality cap.
        private const int RigidDrawLimit = 500;

        internal static bool RigidOwns(Renderer r) =>
            s_rigidByRenderer.TryGetValue(r,out RigidSource s) && s.Owned;

        private static void RigidSetOwned(RigidSource s,bool own)
        {
            s.Owned=own;
            if(s.R!=null && !s_byRenderer.ContainsKey(s.R))
                s.R.forceRenderingOff=(own && !s_paused && s_rigidAllLoans==0 && s.Loans==0) || FarLandsLink.Hides(s.R);
        }

        internal static void RigidRegisterItem(ItemDrop item)
        {
            if(!s_active || item==null || ZNetView.m_forceDisableInit || item.IsPiece() ||
                item.transform.parent!=null || item.GetComponent<Rigidbody>()==null ||
                item.GetComponentInChildren<Animator>(true)!=null ||
                item.GetComponentInChildren<Animation>(true)!=null ||
                item.GetComponentInChildren<LODGroup>(true)!=null || s_rigidItems.ContainsKey(item)) return;
            item.GetComponentsInChildren(true,s_rigidFound);
            foreach(MeshRenderer r in s_rigidFound) RigidRegisterRenderer(r,item);
            s_rigidFound.Clear();
        }

        internal static void RigidRegisterRenderer(MeshRenderer r,ItemDrop item=null)
        {
            if(!s_active || r==null || s_rigidByRenderer.ContainsKey(r) || s_byRenderer.ContainsKey(r) ||
                r.isPartOfStaticBatch || r.forceRenderingOff || r.GetComponentInParent<LODGroup>(true)!=null || !r.TryGetComponent(out MeshFilter mf) ||
                mf.sharedMesh==null) return;
            // Permanently incompatible shaders never enter the per-frame registry.
            r.GetSharedMaterials(s_rigidMats);
            bool compatible=s_rigidMats.Count==mf.sharedMesh.subMeshCount && s_rigidMats.Count!=0;
            foreach(Material m in s_rigidMats) if(!RigidMaterial(m)){compatible=false;break;}
            s_rigidMats.Clear();
            if(!compatible)return;
            var source=new RigidSource {R=r,Object=r.gameObject,Filter=mf,Item=item,IsItem=item!=null,Index=s_rigidSources.Count};
            s_rigidByRenderer.Add(r,source);
            s_rigidSources.Add(source);
            if(item!=null)
            {
                if(!s_rigidItems.TryGetValue(item,out List<RigidSource> list))
                { list=new List<RigidSource>(2);s_rigidItems.Add(item,list); }
                list.Add(source);
            }
        }

        private static void RigidDetach(RigidSource source)
        {
            foreach(RigidMembership member in source.Members)
            {
                RigidGroup group=member.Group;
                int at=member.Index,last=group.Members.Count-1;
                if(at!=last)
                {
                    group.Members[at]=group.Members[last];group.Members[at].Index=at;
                    group.Data[at]=group.Data[last];
                }
                group.Members.RemoveAt(last);group.Data.RemoveAt(last);
                member.Group=null;s_rigidMemberFree.Push(member);
                if(last==0)
                {
                    s_rigidGroups.Remove(group.Key);
                    group.Key=default;
                    s_rigidFree.Push(group);
                }
            }
            source.Members.Clear();
        }

        private static void RigidRemoveAt(int i)
        {
            RigidSource s=s_rigidSources[i];
            ReleasePacked(s);
            RigidDetach(s);
            if(s.Owned) RigidSetOwned(s,false);
            if(!ReferenceEquals(s.R,null)) s_rigidByRenderer.Remove(s.R);
            if(s.IsItem && !ReferenceEquals(s.Item,null) && s_rigidItems.TryGetValue(s.Item,out var list))
            { list.Remove(s);if(list.Count==0)s_rigidItems.Remove(s.Item); }
            int last=s_rigidSources.Count-1;
            s_rigidSources[i]=s_rigidSources[last];s_rigidSources[i].Index=i;
            s_rigidSources.RemoveAt(last);
        }

        internal static void RigidRemoveItem(ItemDrop item)
        {
            if(ReferenceEquals(item,null) || !s_rigidItems.TryGetValue(item,out var list))return;
            while(list.Count!=0) RigidRemoveAt(list[list.Count-1].Index);
        }

        private static void RigidAttach(RigidSource source,RigidKey key,RigidData data)
        {
            for(int sub=0;sub<s_rigidMats.Count;sub++)
            {
                key.Sub=sub;key.Mat=s_rigidMats[sub];
                if(!s_rigidGroups.TryGetValue(key,out RigidGroup group))
                {
                    group=s_rigidFree.Count>0?s_rigidFree.Pop():new RigidGroup();
                    group.Key=key;
                    s_rigidGroups.Add(key,group);
                }
                var member=s_rigidMemberFree.Count>0?s_rigidMemberFree.Pop():new RigidMembership();
                member.Group=group;member.Index=group.Data.Count;
                source.Members.Add(member);group.Members.Add(member);group.Data.Add(data);
            }
        }

        private static void RigidUpdate(RigidSource source,RigidKey key,RigidData data)
        {
            bool same=source.Members.Count==s_rigidMats.Count;
            for(int sub=0;same&&sub<s_rigidMats.Count;sub++)
            {
                key.Sub=sub;key.Mat=s_rigidMats[sub];
                same=source.Members[sub].Group.Key.Equals(key);
            }
            if(!same)
            {
                RigidDetach(source);
                RigidAttach(source,key,data);
            }
            else if (!source.Submitted.objectToWorld.Equals(data.objectToWorld) ||
                     !source.Submitted.prevObjectToWorld.Equals(data.prevObjectToWorld))
                foreach(RigidMembership member in source.Members)
                    member.Group.Data[member.Index]=data;
            source.Submitted=data;
        }

        internal static void RigidRemoveRenderer(Renderer r)
        {
            if (!ReferenceEquals(r,null) && s_rigidByRenderer.TryGetValue(r,out RigidSource s))
                RigidRemoveAt(s.Index);
        }

        private static void RigidEnable()
        {
            s_rigidApiFailed=false;s_rigidRunning=false;
            Camera.onPreCull-=RigidOtherCamera;
            Camera.onPreCull+=RigidOtherCamera;
            Camera.onPostRender-=RigidOtherCameraDone;
            Camera.onPostRender+=RigidOtherCameraDone;
            if(s_allDrops?.GetValue(null) is List<ItemDrop> drops)
                foreach(ItemDrop item in drops) RigidRegisterItem(item);
            ShadowCache.RegisterRigidFragments();
            ShadowCache.RegisterRigidMachines();
            ShadowCache.RegisterRigidStands();
            ShadowCache.RegisterRigidLogs();
        }

        private static void RigidPause()
        {
            s_rigidRunning=false;
            RigidEndLoans(false);
            s_rigidOwnedLayers=0;
            foreach(RigidSource s in s_rigidSources)
            {
                ReleasePacked(s);
                RigidDetach(s);
                if(s.Owned) RigidSetOwned(s,false);
                s.Frame=-1;
            }
        }
        private static void RigidDisable()
        {
            RigidPause();
            s_rigidSources.Clear();s_rigidByRenderer.Clear();s_rigidItems.Clear();
            s_rigidGroups.Clear();s_rigidFree.Clear();s_rigidMemberFree.Clear();s_rigidDrawn.Clear();s_rigidDeferred.Clear();s_rigidMaterialFrame.Clear();s_rigidPropertyIds.Clear();
            s_rigidFrame=-1;s_rigidLoanFree.Clear();
            Camera.onPreCull-=RigidOtherCamera;
            Camera.onPostRender-=RigidOtherCameraDone;
        }

        // Lend only originals that can be seen by the auxiliary camera.
        // Nested renders can see different layers, so keep each loan separate.
        private static void RigidOtherCamera(Camera cam)
        {
            if(cam==Utils.GetMainCamera() || s_paused || s_rigidSources.Count==0) return;
            int mask=cam.cullingMask;
            RigidLoan loan=s_rigidLoanFree.Count>0?s_rigidLoanFree.Pop():new RigidLoan();
            loan.Camera=cam;
            s_rigidLoans.Push(loan);
            // The last main submission's layer union is only a hint for using
            // the old all-renderer path, never a reason to omit a renderer.
            // A layer change between cameras therefore cannot hide anything.
            loan.All=mask==-1 || s_rigidOwnedLayers!=0 && (mask & s_rigidOwnedLayers)==s_rigidOwnedLayers;
            if(loan.All)
            {
                if(s_rigidAllLoans++==0)
                    foreach(RigidSource s in s_rigidSources)
                        if(s.Owned && s.Loans==0 && s.R!=null && !FarLandsLink.Hides(s.R))s.R.forceRenderingOff=false;
                return;
            }
            if(mask==0)return;
            foreach(RigidSource s in s_rigidSources)
            {
                if(!s.Owned || s.Object==null || (mask & (1 << s.Object.layer))==0 || s.R==null)continue;
                loan.Sources.Add(s);
                if(s.Loans++==0 && s_rigidAllLoans==0 && !FarLandsLink.Hides(s.R))s.R.forceRenderingOff=false;
            }
        }

        private static void RigidReturnLoan(bool restore)
        {
            RigidLoan loan=s_rigidLoans.Pop();
            if(loan.All)
            {
                if(--s_rigidAllLoans==0 && restore)
                    foreach(RigidSource s in s_rigidSources)
                        if(s.Owned && s.Loans==0 && s.R!=null)RigidSetOwned(s,true);
            }
            else
                foreach(RigidSource s in loan.Sources)
                    if(--s.Loans==0 && restore && s_rigidAllLoans==0 && s.Owned && s.R!=null)RigidSetOwned(s,true);
            loan.Sources.Clear();loan.Camera=null;s_rigidLoanFree.Push(loan);
        }

        private static void RigidEndLoans(bool restore)
        {
            while(s_rigidLoans.Count!=0)RigidReturnLoan(restore);
        }

        private static void RigidOtherCameraDone(Camera cam)
        {
            if(s_rigidLoans.Count==0 || s_rigidLoans.Peek().Camera!=cam)return;
            RigidReturnLoan(true);
        }

        private static bool RigidMaterial(Material m)
        {
            if(m==null)return false;
            if(s_rigidMaterialFrame.TryGetValue(m,out bool cached))return cached;
            bool valid=m.enableInstancing && m.renderQueue<=2500;
            Shader shader=valid?m.shader:null;
            if(shader==null)valid=false;
            else
            {
                if(!s_rigidDeferred.TryGetValue(shader,out bool supported))
                {
                    supported=false;
                    if(shader.isSupported)
                        for(int i=0;i<shader.passCount;i++)
                            if(shader.FindPassTagValue(i,new ShaderTagId("LightMode"))==new ShaderTagId("Deferred"))
                            {supported=true;break;}
                    s_rigidDeferred.Add(shader,supported);
                }
                valid=supported && m.GetShaderPassEnabled("Deferred");
            }
            s_rigidMaterialFrame.Add(m,valid);
            return valid;
        }

        private static int[] RigidPropertyIds(Shader shader)
        {
            if(!s_rigidPropertyIds.TryGetValue(shader,out int[] ids))
            {
                ids=new int[shader.GetPropertyCount()];
                for(int i=0;i<ids.Length;i++)ids[i]=shader.GetPropertyNameId(i);
                s_rigidPropertyIds.Add(shader,ids);
            }
            return ids;
        }
        private static bool RigidEligible(RigidSource s,out Mesh mesh,out bool fragmentZero)
        {
            MeshRenderer r=s.R;
            mesh=s.Filter!=null?s.Filter.sharedMesh:null;
            fragmentZero=false;
            if(mesh==null || !r.enabled || !s.Object.activeInHierarchy ||
                r.isPartOfStaticBatch || r.probeAnchor!=null ||
                r.lightProbeProxyVolumeOverride!=null || r.lightmapIndex>=0 && r.lightmapIndex<65534 ||
                r.realtimeLightmapIndex>=0 && r.realtimeLightmapIndex<65534 ||
                r.sortingLayerID!=0 || r.sortingOrder!=0 ||
                r.lightProbeUsage!=LightProbeUsage.Off && r.lightProbeUsage!=LightProbeUsage.BlendProbes ||
                FarLandsLink.Hides(r) || !s.Owned && r.forceRenderingOff) return false;
            bool hasBlock=r.HasPropertyBlock();
            if(hasBlock && (s.IsItem || !Block.OnlyFragmentZero(r)))return false;
            r.GetSharedMaterials(s_rigidMats);
            if(s_rigidMats.Count==0 || s_rigidMats.Count!=mesh.subMeshCount) return false;
            foreach(Material m in s_rigidMats) if(!RigidMaterial(m)) return false;
            if(hasBlock)
            {
                // Exactly the block Valheim writes on generated fragments:
                // MaterialMan's existing event hook certifies its property set.

                if(s_rigidBlock==null)s_rigidBlock=new MaterialPropertyBlock();
                r.GetPropertyBlock(s_rigidBlock);
                if(!s_rigidBlock.HasFloat(ShaderProps._RippleDistance) ||
                   !s_rigidBlock.HasFloat(ShaderProps._ValueNoise) ||
                   s_rigidBlock.GetFloat(ShaderProps._RippleDistance)!=0 ||
                   s_rigidBlock.GetFloat(ShaderProps._ValueNoise)!=0)return false;
                foreach(Material m in s_rigidMats)
                {
                    Shader shader=m.shader;
                    foreach(int id in RigidPropertyIds(shader))
                        if(id!=ShaderProps._RippleDistance && id!=ShaderProps._ValueNoise && s_rigidBlock.HasProperty(id))
                            return false;
                }
                for(int sub=0;sub<s_rigidMats.Count;sub++)
                {
                    r.GetPropertyBlock(s_rigidBlock,sub);
                    if(!s_rigidBlock.isEmpty)return false;
                }
                fragmentZero=true;
                if(s_rigidZero==null)
                {
                    s_rigidZero=new MaterialPropertyBlock();
                    s_rigidZero.SetFloat(ShaderProps._RippleDistance,0);
                    s_rigidZero.SetFloat(ShaderProps._ValueNoise,0);
                }
            }
            return true;
        }
        private static void RigidFrame(Camera cam)
        {
            int frame=Time.frameCount;
            if(s_rigidFrame==frame) return;
            s_rigidFrame=frame;
            RigidEndLoans(true);
            s_rigidOwnedLayers=0;
            if(s_paused || !Plugin.BatchPieces.Value || s_rigidApiFailed ||
                !SystemInfo.supportsInstancing || cam.actualRenderingPath!=RenderingPath.DeferredShading ||
                GraphicsSettings.GetShaderMode(BuiltinShaderType.DeferredReflections)==BuiltinShaderMode.Disabled)
            { if(s_rigidRunning)RigidPause();return; }
            if(s_rigidSources.Count==0) return;
            s_rigidRunning=true;
            s_rigidDrawn.Clear();s_rigidMaterialFrame.Clear();
            try
            {
                for(int i=s_rigidSources.Count-1;i>=0;i--)
                {
                    RigidSource s=s_rigidSources[i];
                    MeshRenderer r=s.R;
                    if(r==null || s_byRenderer.ContainsKey(r) ||
                        s.IsItem && (s.Item==null || s.Item.IsPiece() || s.Item.transform.parent!=null))
                    { RigidRemoveAt(i);continue; }
                    if(!RigidEligible(s,out Mesh mesh,out bool fragmentZero))
                    {
                        ReleasePacked(s);
                        RigidDetach(s);
                        if(s.Owned) RigidSetOwned(s,false);
                        s.Frame=-1;
                        continue;
                    }
                    Matrix4x4 current=r.localToWorldMatrix;
                    if(s.Frame!=frame-1)
                    {
                        // Let the original draw the first observed frame,
                        // then we have its actual previous-frame matrix.
                        s.Current=current;s.Frame=frame;
                        ReleasePacked(s);
                        RigidDetach(s);
                        if(s.Owned) RigidSetOwned(s,false);
                        continue;
                    }
                    s.Previous=s.Current;s.Current=current;s.Frame=frame;
                    Vector3 pos=current.MultiplyPoint3x4(mesh.bounds.center);
                    var key=new RigidKey {
                        Mesh=mesh,Layer=s.Object.layer,Priority=r.rendererPriority,
                        RenderingLayer=r.renderingLayerMask,Cast=r.shadowCastingMode,
                        Probes=r.lightProbeUsage,Reflections=r.reflectionProbeUsage,
                        Motion=r.motionVectorGenerationMode,Receive=r.receiveShadows,
                        Mirrored=current.determinant<0,FragmentZero=fragmentZero,
                        // Spatial cells retain useful native group culling.
                        // No distance or count-based eligibility threshold.
                        CellX=Mathf.FloorToInt(pos.x/24f),CellY=Mathf.FloorToInt(pos.y/24f),CellZ=Mathf.FloorToInt(pos.z/24f)
                    };
                    s_rigidOwnedLayers |= 1 << key.Layer;
                    var data=new RigidData {objectToWorld=current,prevObjectToWorld=s.Previous};
                    if(TryRigidIndirect(s,key,data,cam))
                    {
                        RigidDetach(s);
                        s.PackedMatrix=data.objectToWorld;
                        s_rigidDrawn.Add(s);
                        continue;
                    }
                    ReleasePacked(s);
                    RigidUpdate(s,key,data);
                    s_rigidDrawn.Add(s);
                }

                foreach(var kv in s_rigidGroups)
                {
                    RigidKey k=kv.Key;List<RigidData> data=kv.Value.Data;
                    var rp=new RenderParams(k.Mat) {
                        camera=cam,layer=k.Layer,rendererPriority=k.Priority,renderingLayerMask=k.RenderingLayer,
                        shadowCastingMode=k.Cast,receiveShadows=k.Receive,lightProbeUsage=k.Probes,
                        reflectionProbeUsage=k.Reflections,motionVectorMode=k.Motion,matProps=k.FragmentZero?s_rigidZero:null
                    };
                    for(int at=0;at<data.Count;at+=RigidDrawLimit)
                    {
                        Graphics.RenderMeshInstanced(rp,k.Mesh,k.Sub,data,Mathf.Min(RigidDrawLimit,data.Count-at),at);
                    }
                }
                foreach(RigidSource s in s_rigidDrawn)
                    if(!s.Owned || !s.R.forceRenderingOff) RigidSetOwned(s,true);
            }
            catch(Exception e)
            {
                // Hardware/API failure must not make objects disappear.
                // Stop attempting this backend until the next Enable.
                s_rigidApiFailed=true;RigidPause();
                Plugin.Log.LogWarning("Rigid instance submission failed; restored original renderers: "+e.Message);
            }
            finally
            {
                s_rigidDrawn.Clear();s_rigidMats.Clear();
            }
        }

        [HarmonyPatch(typeof(ItemDrop),"Start")]
        private static class RigidItemStarted
        {
            private static void Postfix(ItemDrop __instance) => RigidRegisterItem(__instance);
        }
    }
}
