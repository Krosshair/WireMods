using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal static partial class Instancing
    {
        private sealed class DynamicMaterial
        {
            internal Material Source, Copy;
            internal Shader Shader;
            internal int Queue;
            internal bool Instancing, DoubleSided, Valid=true;
            internal MaterialGlobalIlluminationFlags GI;
            internal PropertySnapshot[] Properties;
            internal LocalKeyword[] Keywords;
            internal bool[] KeywordEnabled;
            internal string[] PassNames;
            internal bool[] PassEnabled;
            internal int CheckedFrame=-1;
        }

        private struct PropertySnapshot
        {
            internal int Id;
            internal ShaderPropertyType Type;
            internal Vector4 Value;
            internal Texture Texture;
            internal int Integer;
        }

        private static readonly Dictionary<(Material,bool),DynamicMaterial> s_dynamicMaterials =
            new Dictionary<(Material,bool),DynamicMaterial>();
        private static readonly List<Material> s_packedMaterials=new List<Material>(4);
        private static readonly int[] ExtraDynamicProperties =
        {
            Shader.PropertyToID("_UVOffset"),Shader.PropertyToID("_TakingAshlandsDamage"),Shader.PropertyToID("_SnowLevel")
        };

        private static PropertySnapshot SnapshotProperty(Material m,int id,ShaderPropertyType type)
        {
            var p=new PropertySnapshot{Id=id,Type=type};
            switch(type)
            {
                case ShaderPropertyType.Texture:
                    p.Texture=m.GetTexture(id);
                    Vector2 scale=m.GetTextureScale(id),offset=m.GetTextureOffset(id);
                    p.Value=new Vector4(scale.x,scale.y,offset.x,offset.y);break;
                case ShaderPropertyType.Vector:
                case ShaderPropertyType.Color:p.Value=m.GetVector(id);break;
                case ShaderPropertyType.Int:p.Integer=m.GetInteger(id);break;
                default:p.Value.x=m.GetFloat(id);break;
            }
            return p;
        }

        private static bool SameProperty(PropertySnapshot a,PropertySnapshot b) =>
            a.Type==b.Type && ReferenceEquals(a.Texture,b.Texture) &&
            a.Integer==b.Integer && SameVectorBits(a.Value,b.Value);

        private static DynamicMaterial CaptureDynamicMaterial(Material original,bool fragmentZero)
        {
            Shader shader=original.shader;
            var state=new DynamicMaterial
            {
                Source=original,Shader=shader,Queue=original.renderQueue,Instancing=original.enableInstancing,
                DoubleSided=original.doubleSidedGI,GI=original.globalIlluminationFlags
            };
            var properties=new List<PropertySnapshot>(shader.GetPropertyCount()+3);
            for(int i=0;i<shader.GetPropertyCount();i++)
                properties.Add(SnapshotProperty(original,shader.GetPropertyNameId(i),shader.GetPropertyType(i)));
            foreach(int id in ExtraDynamicProperties)
            {
                if(!original.HasProperty(id))continue;
                bool seen=false;foreach(PropertySnapshot p in properties)if(p.Id==id){seen=true;break;}
                if(!seen)properties.Add(SnapshotProperty(original,id,id==ExtraDynamicProperties[0]?ShaderPropertyType.Vector:ShaderPropertyType.Float));
            }
            state.Properties=properties.ToArray();
            state.Keywords=shader.keywordSpace.keywords;state.KeywordEnabled=new bool[state.Keywords.Length];
            for(int i=0;i<state.Keywords.Length;i++)state.KeywordEnabled[i]=original.IsKeywordEnabled(state.Keywords[i]);
            state.PassNames=new string[shader.passCount];state.PassEnabled=new bool[shader.passCount];
            for(int i=0;i<state.PassNames.Length;i++)
            { state.PassNames[i]=original.GetPassName(i);state.PassEnabled[i]=original.GetShaderPassEnabled(state.PassNames[i]); }
            state.Copy=new Material(original){name=original.name+" (dynamic source)",hideFlags=HideFlags.HideAndDontSave};
            if(fragmentZero)
            {
                if(state.Copy.HasProperty("_RippleDistance"))state.Copy.SetFloat("_RippleDistance",0f);
                if(state.Copy.HasProperty("_ValueNoise"))state.Copy.SetFloat("_ValueNoise",0f);
            }
            return state;
        }

        // A shared material is validated once per frame, not once per
        // renderer. If a mod starts animating its material uniforms, the
        // original-shader backend preserves every update.
        private static bool DynamicMaterialMatches(DynamicMaterial state,int frame)
        {
            if(!state.Valid)return false;
            if(state.CheckedFrame==frame)return true;
            state.CheckedFrame=frame;
            Material m=state.Source;
            if(m==null || m.shader!=state.Shader || m.renderQueue!=state.Queue ||
                m.enableInstancing!=state.Instancing || m.doubleSidedGI!=state.DoubleSided ||
                m.globalIlluminationFlags!=state.GI)return state.Valid=false;
            foreach(PropertySnapshot p in state.Properties)
                if(!SameProperty(p,SnapshotProperty(m,p.Id,p.Type)))return state.Valid=false;
            for(int i=0;i<state.Keywords.Length;i++)
                if(m.IsKeywordEnabled(state.Keywords[i])!=state.KeywordEnabled[i])return state.Valid=false;
            for(int i=0;i<state.PassNames.Length;i++)
                if(m.GetShaderPassEnabled(state.PassNames[i])!=state.PassEnabled[i])return state.Valid=false;
            return true;
        }

        private static void ReleasePacked(RigidSource source)
        {
            if(source.Packed==null)return;
            foreach(Inst part in source.Packed.Insts)Remove(part);
            source.Packed.Insts.Clear();source.Packed=null;
            source.PackedMaterials.Clear();source.PackedMesh=null;
        }

        private static bool TryRigidIndirect(RigidSource source,RigidKey key,RigidData data,Camera cam)
        {
            // The existing custom packed shaders have no native per-object
            // motion-vector ABI, and do not read individual baked probes.
            // Keep the actual original-shader motion/probe path where needed.
            if(key.Priority!=0 || key.RenderingLayer!=1u || key.Mirrored ||
                key.Cast==ShadowCastingMode.TwoSided ||
                ((cam.depthTextureMode & DepthTextureMode.MotionVectors)!=0 &&
                 key.Motion!=MotionVectorGenerationMode.Camera) ||
                key.Probes!=LightProbeUsage.Off && LightmapSettings.lightProbes!=null &&
                 LightmapSettings.lightProbes.count>0) return false;

            s_packedMaterials.Clear();
            foreach(Material original in s_rigidMats)
            {
                Shader shader=BatchShader(original);
                if(shader!=PieceShader && shader!=RockShader || shader==null ||
                    !shader.keywordSpace.FindKeyword(MaterialKeyword).isValid)return false;
            }
            Spot spot=SpotOf(key.Mesh);
            if(spot.Bad || !spot.Ready)return false;
            foreach(Material original in s_rigidMats)
            {
                var materialKey=(original,key.FragmentZero);
                if(!s_dynamicMaterials.TryGetValue(materialKey,out DynamicMaterial state))
                {
                    state=CaptureDynamicMaterial(original,key.FragmentZero);
                    s_dynamicMaterials.Add(materialKey,state);
                }
                if(!DynamicMaterialMatches(state,Time.frameCount))return false;
                s_packedMaterials.Add(state.Copy);
            }

            RigidKey packedKey=key;
            packedKey.CellX=packedKey.CellY=packedKey.CellZ=0;
            bool same=source.Packed!=null && source.PackedMesh==key.Mesh &&
                source.PackedState.Equals(packedKey) && source.PackedMaterials.Count==s_packedMaterials.Count;
            for(int i=0;same && i<s_packedMaterials.Count;i++)
                same=ReferenceEquals(source.PackedMaterials[i],s_packedMaterials[i]);
            if(!same)
            {
                ReleasePacked(source);
                source.Packed=new Owned{Root=source.R};
                source.PackedMesh=key.Mesh;source.PackedState=packedKey;
                if(source.PackedMaterials==null)source.PackedMaterials=new List<Material>(s_packedMaterials.Count);
                source.PackedMaterials.AddRange(s_packedMaterials);
                Bounds box=source.R.bounds;
                var gi=new GpuInst{O2W=data.objectToWorld,W2O=source.R.worldToLocalMatrix};
                gi.W2O.m33=1f;
                var batchKey=new BatchKey
                {
                    Mesh=spot.Geometry,Layer=key.Layer,Cast=key.Cast,Receive=key.Receive,
                    Probes=key.Probes,Reflect=key.Reflections,Motion=MotionVectorGenerationMode.Camera,Dynamic=true
                };
                for(int sub=0;sub<s_packedMaterials.Count;sub++)
                {
                    batchKey.Sub=sub;batchKey.Mat=s_packedMaterials[sub];
                    var inst=new Inst{R=source.R,O=source.Packed,Box=box};
                    Add(inst,batchKey,spot);
                    inst.Slot=TakeSlot();s_inst[inst.Slot]=gi;
                    s_items[inst.Slot]=new GpuItem{Center=box.center,Extents=box.extents,
                        Batch=(uint)inst.B.Id,Gen=++s_itemGen,Pad2=(uint)inst.MaterialRow};
                    SetFlags(inst);source.Packed.Insts.Add(inst);
                }
                return true;
            }

            Bounds current=source.R.bounds;
            bool matrixChanged=!source.PackedMatrix.Equals(data.objectToWorld);
            // Existing inverse matrices remain correct for sleeping bodies.
            GpuInst gpu=default;
            if(matrixChanged)
            {
                gpu=new GpuInst{O2W=data.objectToWorld,W2O=source.R.worldToLocalMatrix};
                gpu.W2O.m33=1f;
            }
            foreach(Inst part in source.Packed.Insts)
            {
                if(matrixChanged){s_inst[part.Slot]=gpu;s_matrixDirty.Add(part.Slot);}
                if(!part.Box.Equals(current))
                {
                    Bounds previous=part.Box;part.Box=current;s_items[part.Slot].Center=current.center;
                    s_items[part.Slot].Extents=current.extents;Touch(part.Slot);s_cull=true;
                    Group g=part.B.G;
                    if(g.HasBox && TouchesBounds(previous,g.Rp.worldBounds))MarkBounds(g);
                    else GrowBounds(g,current);
                }
            }
            return true;
        }

        private static void ClearDynamicMaterials()
        {
            foreach(DynamicMaterial state in s_dynamicMaterials.Values)
                if(state.Copy!=null)UnityEngine.Object.Destroy(state.Copy);
            s_dynamicMaterials.Clear();s_packedMaterials.Clear();
        }
    }
}
