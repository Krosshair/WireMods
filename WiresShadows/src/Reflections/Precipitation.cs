using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresShadows.Reflections
{
    // Native precipitation data only. No particle reads, simulation or new camera.
    internal static class Precipitation
    {
        private static readonly int MaskReady=Shader.PropertyToID("_WireNativeMaskReady");
        private static readonly int RainActive=Shader.PropertyToID("_WireRainActive");
        private static readonly int RainClock=Shader.PropertyToID("_WireRainClock");
        private static readonly int RainHistory=Shader.PropertyToID("_WireRainHistory");
        private static readonly Vector4[] History=new Vector4[8];
        private static readonly List<ParticleSystem> Emitters=new List<ParticleSystem>();
        private static GameObject[] s_roots;
        private static EnvMan s_env;
        private static DepthCamera s_depth;
        private static int s_tick=int.MinValue;
        private static bool s_scan=true,s_active,s_mask;
        private static float s_lifetime=1f;
        private static Vector4 s_weather,s_target,s_from;
        private static float s_changed;
        // The game publishes the texture and position after its own render.
        [HarmonyPatch(typeof(DepthCamera),"RenderDepth")]
        private static class Mask
        {
            private static void Postfix(DepthCamera __instance) => s_depth=__instance;
        }
        // Follow the environment actually applied, including forced environments.
        [HarmonyPatch(typeof(EnvMan),"SetEnv")]
        private static class Weather
        {
            private static void Postfix(EnvMan __instance,EnvSetup env)
            {
                if(s_env==__instance&&ReferenceEquals(s_roots,env.m_psystems))return;
                if(s_env!=__instance){ResetRain();RainStyle.Restore();RainArtwork.Release();s_env=__instance;}
                s_roots=env.m_psystems;s_scan=true;
            }
        }
        private static float Average(ParticleSystem.MinMaxCurve c)
        {
            switch(c.mode)
            {
                case ParticleSystemCurveMode.TwoConstants:return (c.constantMin+c.constantMax)*.5f;
                case ParticleSystemCurveMode.Curve:return c.Evaluate(.5f);
                case ParticleSystemCurveMode.TwoCurves:return c.Evaluate(.5f,.5f);
                default:return c.constant;
            }
        }
        private static void Scan()
        {
            Emitters.Clear();s_scan=false;RainStyle.Changed();
            if(s_roots==null)return;
            foreach(GameObject root in s_roots)
            {
                if(root==null)continue;
                foreach(ParticleSystem ps in root.GetComponentsInChildren<ParticleSystem>(true))
                {
                    if(ps==null)continue;
                    var renderer=ps.GetComponent<ParticleSystemRenderer>();
                    Material m=renderer!=null?renderer.sharedMaterial:null;
                    if(m==null)continue;
                    // These are the game's two falling-liquid rain materials, not
                    // splash spawners, distant rain haze, snow or Ashlands cinders.
                    string name=m.name;
                    if(name!="rain_drop"&&name!="rain_drops"&&!name.StartsWith("rain_drop (",StringComparison.Ordinal)
                        &&!name.StartsWith("rain_drops (",StringComparison.Ordinal))continue;
                    if(!Emitters.Contains(ps))Emitters.Add(ps);
                }
            }
        }
        private static Vector4 ReadWeather(out float lifetime)
        {
            lifetime=1f;
            float rate=0f;
            Vector2 slope=Vector2.zero;
            foreach(ParticleSystem ps in Emitters)
            {
                if(ps==null||!ps.gameObject.activeInHierarchy||!ps.emission.enabled)continue;
                float r=Mathf.Max(0,Average(ps.emission.rateOverTime));
                if(r<=0)continue;
                var velocity=ps.velocityOverLifetime;
                Vector3 v=velocity.enabled?new Vector3(Average(velocity.x),Average(velocity.y),Average(velocity.z)):Vector3.down;
                if(velocity.space==ParticleSystemSimulationSpace.Local)v=ps.transform.TransformDirection(v);
                if(v.y>=-.01f)continue;
                slope+=new Vector2(v.x,v.z)*(r/Mathf.Max(-v.y,1f));
                rate+=r;
                lifetime=Mathf.Max(lifetime,Average(ps.main.startLifetime));
            }
            if(rate<=0)return Vector4.zero;
            slope/=rate;
            // Native near rain emission: light rain 80/s, heavier rain 500/s.
            // Stronger winds also increase impact energy, without spawning particles.
            float density=Mathf.Clamp01(rate/500f);
            float strength=Mathf.Lerp(.48f,1f,Mathf.Sqrt(density))*(1f+.2f*Mathf.Min(slope.magnitude,1f));
            return new Vector4(density,slope.x,slope.y,strength);
        }
        private static void RefreshEmitters()
        {
            if(s_env!=EnvMan.instance)
            {
                ResetRain();RainStyle.Restore();RainArtwork.Release();s_env=EnvMan.instance;
                s_roots=s_env!=null?s_env.GetCurrentEnvironment()?.m_psystems:null;s_scan=true;
            }
            if(s_scan)Scan();
        }
        internal static void UpdateVisuals()
        {
            RefreshEmitters();
            RainStyle.Frame(Emitters);
        }
        internal static bool Active=>s_active;
        internal static void Frame(Material mat)
        {
            bool mask=s_depth!=null&&s_depth.m_texture!=null&&s_depth.m_texture.IsCreated()
                &&Shader.GetGlobalTexture("_SkyAlphaTexture")==s_depth.m_texture;
            if(mask!=s_mask){s_mask=mask;Shader.SetGlobalFloat(MaskReady,mask?1f:0f);}
            if(!Want.Water||!Settings.RainRipples.Value||!mask)
            {
                if(s_active||s_tick!=int.MinValue)ResetRain();
                return;
            }
            RefreshEmitters();
            float now=Time.time;
            int tick=Mathf.FloorToInt(now*8f);
            if(tick!=s_tick)
            {
                float life;
                Vector4 target=ReadWeather(out life);
                if(target!=s_target)
                {
                    s_from=s_weather;s_target=target;s_changed=now;
                    if(target.x>0)s_lifetime=life;
                }
                // Follow the tail of the game's falling particles when emission stops.
                // A born ripple keeps its original weather sample until its own life ends.
                float fade=s_target.x<s_from.x?Mathf.Clamp01((now-s_changed)/Mathf.Max(.125f,s_lifetime)):1f;
                s_weather=Vector4.Lerp(s_from,s_target,fade);
                if(s_tick==int.MinValue||tick<s_tick||tick-s_tick>=History.Length)
                {
                    Array.Clear(History,0,History.Length);
                    s_tick=tick-1;
                }
                for(int i=s_tick+1;i<=tick;i++)History[i&7]=s_weather;
                s_tick=tick;
                bool active=false;
                foreach(Vector4 sample in History)if(sample.x>0.0001f){active=true;break;}
                if(active)Shader.SetGlobalVectorArray(RainHistory,History);
                if(active!=s_active){s_active=active;Shader.SetGlobalFloat(RainActive,active?1f:0f);}
            }
            if(s_active){Shader.SetGlobalFloat(RainClock,now);RainImpacts.Frame(mat,now);}else RainImpacts.Release();
        }
        internal static void ResetRain()
        {
            RainImpacts.Release();
            Array.Clear(History,0,History.Length);
            s_weather=s_target=s_from=Vector4.zero;s_tick=int.MinValue;
            s_active=false;Shader.SetGlobalFloat(RainActive,0f);
        }
        internal static void Stop()
        {
            ResetRain();RainStyle.Restore();RainArtwork.Release();RainAnimation.Release();s_mask=false;Shader.SetGlobalFloat(MaskReady,0f);
            s_env=null;s_depth=null;s_roots=null;s_scan=true;Emitters.Clear();
        }
    }
}
