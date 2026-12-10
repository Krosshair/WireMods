using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal static partial class Instancing
    {
        // The shader reads one row per material from the existing item's
        // spare uint. A family retains the exact texture objects, samplers,
        // render state, keywords and non-table uniform values. No atlas,
        // resampling, approximation, or hash-only equality.
        private const int MaterialVectors = 11;
        private const string MaterialKeyword = "WIRE_MATERIAL_TABLE";
        private static readonly int MaterialValuesId = Shader.PropertyToID("_WireMaterialValues");
        private static readonly string[] MaterialVectorNames =
            { "_Color", "_EmissionColor", "_MetalColor", "_MossColor" };
        private static readonly string[] MaterialScalarNames =
        {
            "_Glossiness", "_Metallic", "_MetallicAlphaGloss", "_MetalGloss",
            "_BumpScale", "_MossAlpha", "_MossBlend", "_MossNormal",
            "_MossGloss", "_MossTransition", "_Cutoff", "_WaterlineOffset",
            "_TwoSidedNormals", "_AddRain", "_SnowSparkleLum", "_UseGlossMap"
        };
        private static readonly HashSet<string> s_tableProperties = MakeTableProperties();
        // Valheim's Creature shader spells it _UseGlossmap, its rock shader _UseGlossMap: one table slot.
        private const string UseGlossmapCreature = "_UseGlossmap";
        private static HashSet<string> MakeTableProperties() { var set=new HashSet<string>(MaterialVectorNames); set.UnionWith(MaterialScalarNames);set.Add(UseGlossmapCreature);return set; }
        private static readonly Dictionary<(Material,bool), MaterialEntry> s_materialEntries =
            new Dictionary<(Material,bool), MaterialEntry>();
        private static readonly Dictionary<string, List<MaterialFamily>> s_materialFamilies =
            new Dictionary<string, List<MaterialFamily>>(StringComparer.Ordinal);
        private static readonly List<Vector4> s_materialValues = new List<Vector4>(256);
        private static readonly Vector4[] s_materialScratch = new Vector4[MaterialVectors];
        private static GraphicsBuffer s_materialBuf;
        private static int s_materialSent; private static bool s_bakedProbes;
        private sealed class MaterialFamily
        {
            internal Material Representative, Draw;
            internal bool Table, Arrays;
            internal int TextureMask;
            internal readonly TextureChannel[] Channels=new TextureChannel[ArrayTextureNames.Length];
            internal readonly List<int> Rows = new List<int>(2);
        }
        private sealed class MaterialEntry
        {
            internal MaterialFamily Family;
            internal int Row;
        }
        [StructLayout(LayoutKind.Explicit)]
        private struct FloatKey
        {
            [FieldOffset(0)] internal float F;
            [FieldOffset(0)] internal uint U;
        }
        private static uint FloatBits(float v) => new FloatKey { F = v }.U;
        private static void KeyFloat(StringBuilder b, float v) => b.Append(FloatBits(v)).Append(';');
        private static void KeyVector(StringBuilder b, Vector4 v)
        { KeyFloat(b,v.x);KeyFloat(b,v.y);KeyFloat(b,v.z);KeyFloat(b,v.w); }
        private static bool SameVectorBits(Vector4 a, Vector4 b) =>
            FloatBits(a.x)==FloatBits(b.x) && FloatBits(a.y)==FloatBits(b.y) &&
            FloatBits(a.z)==FloatBits(b.z) && FloatBits(a.w)==FloatBits(b.w);

        private static Material NewBatchMaterial(Material original, bool varied)
        {
            Shader shader = BatchShader(original);
            var draw = new Material(shader) { name = original.name + " (batched)" };
            draw.CopyPropertiesFromMaterial(original);
            if (shader == RockShader) draw.SetFloat("_WireNoInst", original.enableInstancing ? 0f : 1f);
            if (shader == RugShader) draw.renderQueue = original.renderQueue; // the second fur layers sit at 2201
            if (shader == TwoSidedShader)
            {
                draw.renderQueue = original.renderQueue;
                draw.SetFloat("_WireOneSided", IsStandard(original.shader.name) ? 1f : 0f);
                draw.SetFloat("_WireSpecular", original.shader.name == SpecularName ? 1f : 0f);
            }
            if (varied) draw.EnableKeyword("WIRE_UV_INSTANCE");
            return draw;
        }

        private static bool ReadableProperty(Material m,int id,ShaderPropertyType type)
        {
            switch(type)
            {
                case ShaderPropertyType.Texture:return m.HasTexture(id);
                case ShaderPropertyType.Color:return m.HasColor(id);
                case ShaderPropertyType.Vector:return m.HasVector(id);
                case ShaderPropertyType.Int:return m.HasInteger(id);
                default:return m.HasFloat(id);
            }
        }

        private static MaterialEntry IndependentMaterial((Material,bool) key,Material draw)
        {
            var single=new MaterialFamily{Representative=key.Item1,Draw=draw};
            s_mats[key]=draw;
            var entry=new MaterialEntry{Family=single,Row=0};
            s_materialEntries.Add(key,entry);
            return entry;
        }
        private static string MaterialFamilyKey(Material draw, bool varied)
        {
            Shader shader = draw.shader;
            var b = new StringBuilder(512);
            b.Append(shader.GetInstanceID()).Append(';').Append(draw.renderQueue).Append(';')
             .Append(draw.enableInstancing ? 1 : 0).Append(';').Append(draw.doubleSidedGI ? 1 : 0).Append(';')
             .Append((int)draw.globalIlluminationFlags).Append(';').Append(varied ? 1 : 0).Append(';')
             .Append(draw.GetTag("RenderType", false, "")).Append(';');
            string[] keywords = draw.shaderKeywords;
            Array.Sort(keywords, StringComparer.Ordinal);
            foreach (string k in keywords) b.Append(k.Length).Append(':').Append(k);
            b.Append(';');
            for (int i=0;i<shader.passCount;i++)
            {
                string pass = draw.GetPassName(i);
                b.Append(draw.GetShaderPassEnabled(pass) ? 1 : 0);
            }
            b.Append(';');
            for (int i=0;i<shader.GetPropertyCount();i++)
            {
                string name=shader.GetPropertyName(i);
                if (name.StartsWith("_WireArray",StringComparison.Ordinal) || name=="_WireTextureMask") continue;
                int id=shader.GetPropertyNameId(i);
                ShaderPropertyType type=shader.GetPropertyType(i);
                if (!ReadableProperty(draw,id,type)) return null;
                if (s_tableProperties.Contains(name)) continue;
                switch(type)
                {
                    case ShaderPropertyType.Texture:
                        Texture texture=draw.GetTexture(id);
                        if (s_arrayTextureIds.ContainsKey(name) && ArrayCompatible(texture))
                            TextureDescriptor(b,(Texture2D)texture);
                        else b.Append('I').Append(texture != null ? texture.GetInstanceID() : 0).Append(';');
                        Vector2 scale=draw.GetTextureScale(id), offset=draw.GetTextureOffset(id);
                        KeyFloat(b,scale.x);KeyFloat(b,scale.y);KeyFloat(b,offset.x);KeyFloat(b,offset.y);
                        break;
                    case ShaderPropertyType.Color:
                    case ShaderPropertyType.Vector: KeyVector(b,draw.GetVector(id));break;
                    case ShaderPropertyType.Int: b.Append(draw.GetInteger(id)).Append(';');break;
                    default: KeyFloat(b,draw.GetFloat(id));break;
                }
            }
            // Rock's compatibility toggle is synthetic, not a property of the original.
            // _WireNoInst is already included in the declared properties.
            return b.ToString();
        }

        private static void ReadMaterialRow(Material draw)
        {
            Array.Clear(s_materialScratch,0,MaterialVectors);
            for (int i=0;i<MaterialVectorNames.Length;i++)
                if(draw.HasVector(MaterialVectorNames[i]) || draw.HasColor(MaterialVectorNames[i])) s_materialScratch[i]=draw.GetVector(MaterialVectorNames[i]);
            for (int i=0;i<MaterialScalarNames.Length;i++)
            {
                string scalar=MaterialScalarNames[i];
                if(!draw.HasFloat(scalar) && draw.HasFloat(UseGlossmapCreature) && scalar=="_UseGlossMap") scalar=UseGlossmapCreature;
                if(draw.HasFloat(scalar))
                {
                    int row=4+(i>>2);Vector4 v=s_materialScratch[row];
                    v[i&3]=draw.GetFloat(scalar);s_materialScratch[row]=v;
                }
            }
        }

        private static int InternMaterialRow(MaterialFamily family)
        {
            foreach(int at in family.Rows)
            {
                bool equal=true;
                for(int i=0;i<MaterialVectors && equal;i++) equal=SameVectorBits(s_materialValues[at+i],s_materialScratch[i]);
                if(equal)return at;
            }
            int start=s_materialValues.Count;
            s_materialValues.AddRange(s_materialScratch);family.Rows.Add(start);
            bool differs=false;
            if(family.Rows.Count>1 && !family.Table)
                for(int i=0;i<8 && !differs;i++) differs=!SameVectorBits(s_materialValues[family.Rows[0]+i],s_materialScratch[i]);
            if(differs)
            {
                family.Table=true;
                family.Draw.EnableKeyword(MaterialKeyword);
                if(s_faceMats.TryGetValue(family.Draw,out Material face) && face!=null)
                    face.EnableKeyword(MaterialKeyword);
            }
            return start;
        }

        private static MaterialEntry MaterialEntryOf(Material original,bool varied)
        {
            var key=(original,varied);
            if(s_materialEntries.TryGetValue(key,out MaterialEntry entry))return entry;
            Material draw=NewBatchMaterial(original,varied);
            if(s_bakedProbes || !draw.shader.keywordSpace.FindKeyword(MaterialKeyword).isValid)
            {
                return IndependentMaterial(key,draw);
            }
            string familyKey=MaterialFamilyKey(draw,varied);
            if(familyKey==null)return IndependentMaterial(key,draw);
            ReadMaterialRow(draw);
            if(!s_materialFamilies.TryGetValue(familyKey,out List<MaterialFamily> candidates))
            { candidates=new List<MaterialFamily>(1);s_materialFamilies.Add(familyKey,candidates); }
            MaterialFamily family=null;
            foreach(MaterialFamily candidate in candidates)
                if(TryFamilyTextures(candidate,draw)){family=candidate;break;}
            if(family==null)
            {
                family=new MaterialFamily{Representative=original,Draw=draw};
                if(!TryFamilyTextures(family,draw))return IndependentMaterial(key,draw);
                candidates.Add(family);s_mats[key]=draw;
            }
            ReadTextureSlices(family,draw);
            if(family.Draw!=draw)UnityEngine.Object.Destroy(draw);
            entry=new MaterialEntry {Family=family,Row=InternMaterialRow(family)};
            s_materialEntries.Add(key,entry);
            return entry;
        }

        private static void SendMaterialRows()
        {
            int count=s_materialValues.Count;
            if(count==0 || count==s_materialSent)return;
            if(s_materialBuf==null || s_materialBuf.count<count)
            {
                s_materialBuf?.Release();
                s_materialBuf=new GraphicsBuffer(GraphicsBuffer.Target.Structured,Mathf.NextPowerOfTwo(Mathf.Max(count,64)),16);
                s_materialSent=0;
                Shader.SetGlobalBuffer(MaterialValuesId,s_materialBuf);
            }
            s_materialBuf.SetData(s_materialValues,s_materialSent,s_materialSent,count-s_materialSent);
            s_materialSent=count;
        }

        internal static string MaterialStats =>
            "materials "+s_materialEntries.Count+", families "+s_mats.Count+
            ", array families "+s_arrayFamilies.Count+", copied textures "+s_trackedTextures.Count+
            ", draw groups "+Batches+", batch slots "+s_ids+", instance slots "+s_slots;
        private static void ClearMaterialRows()
        {
            ClearTextureArrays();
            s_materialEntries.Clear();s_materialFamilies.Clear();s_materialValues.Clear();
            s_materialBuf?.Release();s_materialBuf=null;s_materialSent=0;
        }
    }
}
