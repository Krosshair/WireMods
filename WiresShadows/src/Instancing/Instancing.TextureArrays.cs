using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

namespace WiresShadows
{
    internal static partial class Instancing
    {
        private const string ArrayKeyword = "WIRE_TEXTURE_ARRAYS";
        private static readonly string[] ArrayTextureNames =
        {
            "_MainTex", "_BumpMap", "_MetallicTex", "_NoiseTex", "_EmissionMap",
            "_MetalTex", "_GlossMap", "_MossTex", "_EmissiveTex", "_MetallicGlossMap"
        };
        private static readonly Dictionary<string,int> s_arrayTextureIds = MakeArrayTextureIds();
        private static Dictionary<string,int> MakeArrayTextureIds()
        {
            var result=new Dictionary<string,int>(StringComparer.Ordinal);
            for(int i=0;i<ArrayTextureNames.Length;i++)result.Add(ArrayTextureNames[i],i);
            return result;
        }

        private sealed class TextureChannel
        {
            internal readonly List<Texture2D> Sources=new List<Texture2D>(2);
            internal readonly Dictionary<Texture2D,int> Layers=new Dictionary<Texture2D,int>();
            internal Texture2DArray Array;
            internal int Capacity, TrackedCount;
        }

        private struct TextureState
        {
            internal int Width,Height,Mips,Aniso,Limit;
            internal GraphicsFormat Format;
            internal TextureWrapMode U,V,W;
            internal FilterMode Filter;
            internal uint Bias,Update;
            internal bool Streaming;
            internal static TextureState Read(Texture2D t) => new TextureState
            {
                Width=t.width,Height=t.height,Mips=t.mipmapCount,Aniso=t.anisoLevel,
                Limit=t.activeMipmapLimit,Format=t.graphicsFormat,U=t.wrapModeU,V=t.wrapModeV,W=t.wrapModeW,
                Filter=t.filterMode,Bias=FloatBits(t.mipMapBias),Update=t.updateCount,Streaming=t.streamingMipmaps
            };
            internal bool SameLayout(TextureState o) =>
                Width==o.Width && Height==o.Height && Mips==o.Mips && Aniso==o.Aniso &&
                Limit==o.Limit && Format==o.Format && U==o.U && V==o.V && W==o.W &&
                Filter==o.Filter && Bias==o.Bias && Streaming==o.Streaming;
        }
        private sealed class TrackedTexture
        {
            internal TextureState State;
            internal bool Dirty, ContentDirty;
            internal readonly List<(TextureChannel Channel,int Slice)> Uses =
                new List<(TextureChannel,int)>(2);
        }
        private static readonly Dictionary<Texture2D,TrackedTexture> s_trackedTextures =
            new Dictionary<Texture2D,TrackedTexture>();
        private static readonly HashSet<Texture2D> s_dirtyTextures = new HashSet<Texture2D>();
        // The dictionary serves mutation notifications. A contiguous list
        // avoids enumerating its hash-table entries during the frame check.
        private static readonly List<(Texture2D Texture,TrackedTexture Tracked)> s_textureScan =
            new List<(Texture2D,TrackedTexture)>();

        private static void TrackTexture(TextureChannel channel,int slice)
        {
            Texture2D texture=channel.Sources[slice];
            if(!s_trackedTextures.TryGetValue(texture,out TrackedTexture tracked))
            {
                tracked=new TrackedTexture{State=TextureState.Read(texture)};
                s_trackedTextures.Add(texture,tracked);
                s_textureScan.Add((texture,tracked));
            }
            foreach(var use in tracked.Uses)
                if(ReferenceEquals(use.Channel,channel) && use.Slice==slice)return;
            tracked.Uses.Add((channel,slice));
        }

        private static void TrackPendingTextures(TextureChannel channel)
        {
            // Array growth keeps the same channel and exact slice indices.
            // Advance only after successful registration; a later commit
            // can recover an interrupted registration without losing a use.
            while(channel.TrackedCount<channel.Sources.Count)
            {
                TrackTexture(channel,channel.TrackedCount);
                channel.TrackedCount++;
            }
        }

        private static void TextureChanged(Texture texture,bool content)
        {
            if(texture is Texture2D t && s_trackedTextures.TryGetValue(t,out TrackedTexture tracked))
            {
                tracked.Dirty=true; tracked.ContentDirty|=content;
                s_dirtyTextures.Add(t);
            }
        }

        // Patch managed wrappers, not the native injected entry points.
        // updateCount and activeMipmapLimit below cover engine-side content
        // changes and quality settings even when they bypass these wrappers.
        [HarmonyLib.HarmonyPatch]
        private static class TextureMutations
        {
            internal static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                foreach(string name in new[]{"set_wrapMode","set_wrapModeU","set_wrapModeV","set_wrapModeW",
                    "set_filterMode","set_anisoLevel","set_mipMapBias","IncrementUpdateCount"})
                {
                    var m=HarmonyLib.AccessTools.Method(typeof(Texture),name);
                    if(m!=null && m.GetMethodBody()!=null)yield return m;
                }
                foreach(string name in new[]{"set_ignoreMipmapLimit","ApplyImpl","ReinitializeImpl",
                    "ReinitializeWithFormatImpl","ReinitializeWithTextureFormatImpl","UpdateExternalTexture"})
                {
                    var m=HarmonyLib.AccessTools.Method(typeof(Texture2D),name);
                    if(m!=null && m.GetMethodBody()!=null)yield return m;
                }
            }
            private static void Postfix(Texture __instance,System.Reflection.MethodBase __originalMethod)=>TextureChanged(__instance,!__originalMethod.Name.StartsWith("set_",StringComparison.Ordinal));
        }

        [HarmonyLib.HarmonyPatch]
        private static class TextureCopies
        {
            internal static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                foreach(var m in typeof(Graphics).GetMethods(System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static))
                    if((m.Name=="CopyTexture" || m.Name=="ConvertTexture") && m.GetMethodBody()!=null)
                        foreach(var p in m.GetParameters())
                            if(p.Name=="dst" && p.ParameterType==typeof(Texture)){yield return m;break;}
            }
            private static void Postfix(Texture dst)=>TextureChanged(dst,true);
        }
        private static bool s_textureNotificationsReady;
        internal static void VerifyTextureHooks(string owner)
        {
            s_textureNotificationsReady=true;
            foreach(var m in TextureMutations.TargetMethods())
                if(!HasTextureHook(m,owner))s_textureNotificationsReady=false;
            foreach(var m in TextureCopies.TargetMethods())
                if(!HasTextureHook(m,owner))s_textureNotificationsReady=false;
            if(!s_textureNotificationsReady)
                Plugin.Log.LogWarning("Texture mutation hooks incomplete; using full texture validation.");
        }
        private static bool HasTextureHook(System.Reflection.MethodBase method,string owner)
        {
            var info=HarmonyLib.Harmony.GetPatchInfo(method);
            if(info==null)return false;
            foreach(var patch in info.Postfixes)
                if(patch.owner==owner)return true;
            return false;
        }
        private struct TextureAddition
        {
            internal int Index, Slice, Capacity;
            internal Texture2D Source;
            internal TextureChannel Channel;
            internal Texture2DArray Replacement;
        }
        private static readonly List<TextureAddition> s_textureAdds=new List<TextureAddition>(9);
        private static readonly List<MaterialFamily> s_arrayFamilies=new List<MaterialFamily>();

        private static bool ArrayCompatible(Texture texture)
        {
            if (!(texture is Texture2D t) || !SystemInfo.supports2DArrayTextures ||
                (SystemInfo.copyTextureSupport & (CopyTextureSupport.Basic | CopyTextureSupport.DifferentTypes)) !=
                    (CopyTextureSupport.Basic | CopyTextureSupport.DifferentTypes)) return false;
            return !t.streamingMipmaps && t.activeMipmapLimit==0 &&
                t.width>0 && t.height>0 && t.mipmapCount>0 &&
                SystemInfo.IsFormatSupported(t.graphicsFormat, GraphicsFormatUsage.Sample);
        }

        private static void TextureDescriptor(StringBuilder b,Texture2D t)
        {
            b.Append('A').Append(t.width).Append(';').Append(t.height).Append(';')
             .Append(t.mipmapCount).Append(';').Append((int)t.graphicsFormat).Append(';')
             .Append((int)t.wrapModeU).Append(';').Append((int)t.wrapModeV).Append(';')
             .Append((int)t.wrapModeW).Append(';').Append((int)t.filterMode).Append(';')
             .Append(t.anisoLevel).Append(';');
            KeyFloat(b,t.mipMapBias);
        }

        private static bool SameTextureState(Texture2D a,Texture2D b)
        {
            return a!=null && b!=null && ArrayCompatible(a) && ArrayCompatible(b) &&
                a.width==b.width && a.height==b.height && a.mipmapCount==b.mipmapCount &&
                a.graphicsFormat==b.graphicsFormat && a.wrapModeU==b.wrapModeU &&
                a.wrapModeV==b.wrapModeV && a.wrapModeW==b.wrapModeW &&
                a.filterMode==b.filterMode && a.anisoLevel==b.anisoLevel &&
                FloatBits(a.mipMapBias)==FloatBits(b.mipMapBias);
        }

        private static void CopyTextureLayer(Texture2D source,Texture2DArray destination,int slice)
        {
            for(int mip=0;mip<source.mipmapCount;mip++)
                Graphics.CopyTexture(source,0,mip,destination,slice,mip);
        }

        private static Texture2DArray AllocateArray(Texture2D source,int capacity)
        {
            TextureCreationFlags flags=source.mipmapCount>1?TextureCreationFlags.MipChain:TextureCreationFlags.None;
            var array=new Texture2DArray(source.width,source.height,capacity,source.graphicsFormat,flags,source.mipmapCount)
            {
                name="Wire exact texture array",hideFlags=HideFlags.HideAndDontSave,
                wrapModeU=source.wrapModeU,wrapModeV=source.wrapModeV,wrapModeW=source.wrapModeW,
                filterMode=source.filterMode,anisoLevel=source.anisoLevel,mipMapBias=source.mipMapBias,
                ignoreMipmapLimit=true
            };
            if(array.graphicsFormat!=source.graphicsFormat || array.mipmapCount!=source.mipmapCount ||
                array.width!=source.width || array.height!=source.height)
            { UnityEngine.Object.Destroy(array);throw new InvalidOperationException("Texture array format changed"); }
            array.Apply(false,true);
            return array;
        }

        // All channels are prepared before the family changes. A failed
        // allocation leaves the old family untouched and the material
        // starts its own group. Existing layers retain their exact indices.
        private static bool TryFamilyTextures(MaterialFamily family,Material draw)
        {
            s_textureAdds.Clear();
            try
            {
                for(int index=0;index<ArrayTextureNames.Length;index++)
                {
                    string name=ArrayTextureNames[index];
                    if(!draw.HasProperty(name))continue;
                    Texture texture=draw.GetTexture(name);
                    if(!ArrayCompatible(texture))continue;
                    Texture2D source=(Texture2D)texture;
                    TextureChannel channel=family.Channels[index];
                    if(channel==null)
                    {
                        channel=new TextureChannel();
                        s_textureAdds.Add(new TextureAddition{Index=index,Slice=0,Source=source,Channel=channel});
                        continue;
                    }
                    if(channel.Layers.TryGetValue(source,out _))continue;
                    int slice=channel.Sources.Count;
                    if(slice>=SystemInfo.maxTextureArraySlices ||
                        !SameTextureState(channel.Sources[0],source))return false;
                    Texture2DArray replacement=null;int capacity=channel.Capacity;
                    if(channel.Array==null || slice>=capacity)
                    {
                        capacity=Math.Min(SystemInfo.maxTextureArraySlices,Mathf.NextPowerOfTwo(slice+1));
                        replacement=AllocateArray(source,capacity);
                        // Register the new resource before copying, so a
                        // later exception cannot leak an allocation.
                        s_textureAdds.Add(new TextureAddition{Index=index,Slice=slice,Capacity=capacity,Source=source,Channel=channel,Replacement=replacement});
                        if(channel.Array==null)
                            foreach(Texture2D old in channel.Sources) CopyTextureLayer(old,replacement,channel.Layers[old]);
                        else
                            for(int k=0;k<slice;k++)
                                for(int mip=0;mip<source.mipmapCount;mip++)
                                    Graphics.CopyTexture(channel.Array,k,mip,replacement,k,mip);
                        CopyTextureLayer(source,replacement,slice);
                    }
                    else
                    {
                        s_textureAdds.Add(new TextureAddition{Index=index,Slice=slice,Capacity=capacity,Source=source,Channel=channel});
                        CopyTextureLayer(source,channel.Array,slice);
                    }
                }
                foreach(TextureAddition add in s_textureAdds)
                {
                    TextureChannel channel=add.Channel;
                    family.Channels[add.Index]=channel;
                    channel.Layers.Add(add.Source,add.Slice);
                    channel.Sources.Add(add.Source);
                    if(add.Replacement!=null)
                    {
                        Texture2DArray old=channel.Array;
                        channel.Array=add.Replacement;channel.Capacity=add.Capacity;
                        string property="_WireArray"+ArrayTextureNames[add.Index];
                        family.Draw.SetTexture(property,channel.Array);
                        family.TextureMask|=1<<add.Index;
                        if(s_faceMats.TryGetValue(family.Draw,out Material face)&&face!=null)
                            face.SetTexture(property,channel.Array);
                        if(old!=null)UnityEngine.Object.Destroy(old);
                    }
                    if(channel.Array!=null)TrackPendingTextures(channel);
                }
                if(family.TextureMask!=0)
                {
                    if(!family.Arrays){family.Arrays=true;s_arrayFamilies.Add(family);}

                    family.Draw.EnableKeyword(ArrayKeyword);
                    family.Draw.SetInteger("_WireTextureMask",family.TextureMask);
                    if(s_faceMats.TryGetValue(family.Draw,out Material face)&&face!=null)
                    {
                        face.EnableKeyword(ArrayKeyword);
                        face.SetInteger("_WireTextureMask",family.TextureMask);
                    }
                }
                s_textureAdds.Clear();
                return true;
            }
            catch(Exception e)
            {
                Plugin.Log.LogWarning("Exact texture array unavailable: "+e.Message);
                return false;
            }
            finally
            {
                // Successful commit clears the list; on failure only the
                // newly prepared arrays are destroyed.
                foreach(TextureAddition add in s_textureAdds)
                    if(add.Replacement!=null && add.Channel.Array!=add.Replacement)
                        UnityEngine.Object.Destroy(add.Replacement);
                s_textureAdds.Clear();
            }
        }

        private static void ReadTextureSlices(MaterialFamily family,Material draw)
        {
            for(int i=0;i<ArrayTextureNames.Length;i++)
            {
                TextureChannel channel=family.Channels[i];
                if(channel==null || !draw.HasProperty(ArrayTextureNames[i]) ||
                    !(draw.GetTexture(ArrayTextureNames[i]) is Texture2D texture) ||
                    !channel.Layers.TryGetValue(texture,out int slice))continue;
                int row=8+(i>>2);Vector4 v=s_materialScratch[row];v[i&3]=slice;s_materialScratch[row]=v;
            }
        }

        // Assets normally never change. If another mod writes texture data,
        // copy the modified mip chain; if it changes the sampler/descriptor,
        // the complete family must be reclassified before it draws.
        private static int s_textureLimit=-1,s_textureTurn;
        private static bool RefreshTextureArrays()
        {
            if(s_trackedTextures.Count==0)return true;
            // The setting that changes every texture's limit is read once. Anything else that could
            // change one is found by asking one texture a frame in turn.
            int limit=QualitySettings.globalTextureMipmapLimit;
            bool every=limit!=s_textureLimit;s_textureLimit=limit;
            if(++s_textureTurn>=s_textureScan.Count)s_textureTurn=0;
            for(int i=0;i<s_textureScan.Count;i++)
            {
                var pair=s_textureScan[i];Texture2D t=pair.Texture;TrackedTexture tracked=pair.Tracked;
                if(t==null)return false;
                if(!s_textureNotificationsReady || tracked.Dirty || t.updateCount!=tracked.State.Update ||
                    (every || i==s_textureTurn) && t.activeMipmapLimit!=tracked.State.Limit)s_dirtyTextures.Add(t);
            }
            foreach(Texture2D t in s_dirtyTextures)
            {
                TrackedTexture tracked=s_trackedTextures[t];
                TextureState state=TextureState.Read(t);
                if(!state.SameLayout(tracked.State))return false;
                if(tracked.ContentDirty || state.Update!=tracked.State.Update)
                foreach(var use in tracked.Uses)
                {
                    // Explicit writes may not increment updateCount in
                    // every engine API. Copy on notification too.
                    CopyTextureLayer(t,use.Channel.Array,use.Slice);
                }
                tracked.State=state;tracked.Dirty=tracked.ContentDirty=false;
            }
            s_dirtyTextures.Clear();
            return true;
        }
        private static void ClearTextureArrays()
        {
            foreach(MaterialFamily family in s_arrayFamilies)
                foreach(TextureChannel channel in family.Channels)
                    if(channel?.Array!=null)UnityEngine.Object.Destroy(channel.Array);
            s_arrayFamilies.Clear();s_trackedTextures.Clear();s_textureScan.Clear();s_dirtyTextures.Clear();
        }
    }
}
