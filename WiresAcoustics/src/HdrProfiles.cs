using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using UnityEngine;

namespace WiresAcoustics
{
    // One offline envelope per shipped clip. The actual heard envelope is
    // observed at the mixer, so seeks, pitch, delays, occlusion and distance
    // never require a guessed playhead or a second attenuation calculation.
    internal static class HdrProfiles
    {
        private const string ManifestHash = "1538F7020CE77EFAF313FB54F4213B428291DC5F863837E2ABF520F496BE8900";
        // Active-envelope P95 normalization is calculated offline, with identical float precision.
        private sealed class Profile
        {
            internal int Samples, Rate, Channels;
            internal float Scale = 1f;
        }
        private static readonly Profile Unknown = new Profile();
        private static readonly Dictionary<string,List<Profile>> Profiles =
            new Dictionary<string,List<Profile>>(StringComparer.Ordinal);
        private static readonly ConditionalWeakTable<AudioClip,Profile> Instances =
            new ConditionalWeakTable<AudioClip,Profile>();
        private static readonly ConditionalWeakTable<AudioClip,Profile>.CreateValueCallback Resolve = Find;

        internal static void Load()
        {
            try
            {
                string manifest = Path.Combine(Application.streamingAssetsPath, "SoftRef", "manifest_extended");
                using(var sha=SHA256.Create())
                using(var file=File.OpenRead(manifest))
                    if(BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")!=ManifestHash)
                    { Plugin.Log.LogWarning("HDR envelope cache does not match installed assets; measuring live"); return; }
                using(var stream=typeof(HdrProfiles).Assembly.GetManifestResourceStream("hdr_envelopes.bin"))
                using(var reader=new BinaryReader(stream))
                {
                    if(reader.ReadUInt32()!=0x32454857u)throw new InvalidDataException("HDR envelope magic");
                    int n=reader.ReadInt32();
                    if(n<1||n>100000)throw new InvalidDataException("HDR envelope count");
                    for(int i=0;i<n;i++)
                    {
                        int nameLength=reader.ReadUInt16();
                        if(nameLength<1||nameLength>4096)throw new InvalidDataException("HDR clip name");
                        string name=System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nameLength));
                        int samples=reader.ReadInt32(), rate=reader.ReadInt32(), channels=reader.ReadInt32();
                        float scale=reader.ReadSingle();
                        if(samples<=0||rate<8000||rate>192000||channels<1||channels>8||
                           !(scale>=.70710678f&&scale<=1.41421356f))
                            throw new InvalidDataException("HDR profile bounds");
                        if(!Profiles.TryGetValue(name,out var list))Profiles.Add(name,list=new List<Profile>(1));
                        list.Add(new Profile{Samples=samples,Rate=rate,Channels=channels,Scale=scale});
                    }
                    if(stream.Position!=stream.Length)throw new InvalidDataException("HDR trailing data");
                    Plugin.Log.LogInfo("HDR clip envelopes loaded: "+n+" unique profiles");
                }
            }
            catch(Exception e){Profiles.Clear();Plugin.Log.LogWarning("HDR envelope cache unavailable: "+e.Message);}
        }

        private static Profile Find(AudioClip clip)
        {
            if(!Profiles.TryGetValue(clip.name,out var list))return Unknown;
            int samples=clip.samples, rate=clip.frequency, channels=clip.channels;
            Profile match=null;
            foreach(var p in list)
            {
                if(p.Samples!=samples||p.Rate!=rate||p.Channels!=channels)continue;
                if(match!=null)return Unknown;
                match=p;
            }
            return match??Unknown;
        }

        internal static float ClipScale(AudioClip clip,out bool cached)
        {
            Profile p=clip!=null&&Profiles.Count!=0?Instances.GetValue(clip,Resolve):Unknown;
            cached=!ReferenceEquals(p,Unknown);
            return p.Scale;
        }

        // Shipped prefab median radius is 20 m. A square root deliberately
        // treats maxDistance as a noisy authoring hint, not a physical gain.
        // Range weighting is bounded +/-6 dB and is neutral for 2D cues.
        internal static float RadiusScale(float radius,float spatialBlend)
        {
            if(!(radius>0f)||float.IsInfinity(radius))return 1f;
            float scale=Mathf.Clamp(Mathf.Sqrt(radius/20f),.5f,2f);
            return Mathf.Lerp(1f,scale,Mathf.Clamp01(spatialBlend));
        }
    }
}
