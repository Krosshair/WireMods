using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows.Reflections
{
    // Appearance only: the existing emitters retain their weather, velocity,
    // lifetime, emission, sky mask, renderer and material.
    internal static class RainStyle
    {
        private struct Original
        {
            internal ParticleSystem.MinMaxCurve x,y;
            internal ParticleSystem.MinMaxGradient colour;
            internal bool xyz;
            internal ParticleSystemRenderer renderer;
            internal Vector3 flip;
            internal bool clustered;
        }
        private static readonly Dictionary<ParticleSystem,Original> Originals=new Dictionary<ParticleSystem,Original>();
        private static bool s_dirty=true;
        private static float s_amount=-1;
        internal static void Changed()=>s_dirty=true;
        private static ParticleSystem.MinMaxCurve Spread(ParticleSystem.MinMaxCurve original,float amount,float min,float max)
        {
            if(original.mode!=ParticleSystemCurveMode.Constant&&original.mode!=ParticleSystemCurveMode.TwoConstants)return original;
            float a=original.mode==ParticleSystemCurveMode.Constant?original.constant:original.constantMin;
            float b=original.mode==ParticleSystemCurveMode.Constant?original.constant:original.constantMax;
            return new ParticleSystem.MinMaxCurve(Mathf.Min(a,b)*Mathf.Lerp(1,min,amount),Mathf.Max(a,b)*Mathf.Lerp(1,max,amount));
        }
        private static Color Shade(Color c,float rgb,float alpha)
        {
            return new Color(c.r*rgb,c.g*rgb,c.b*rgb,c.a*alpha);
        }
        internal static void Frame(List<ParticleSystem> emitters)
        {
            float amount=Plugin.UseShader.Value&&Settings.RainVariation.Value?.7f:0;
            if(!s_dirty&&amount==s_amount)return;
            Restore();
            s_dirty=false;s_amount=amount;
            if(amount<=0)return;
            foreach(ParticleSystem ps in emitters)
            {
                if(ps==null||Originals.ContainsKey(ps))continue;
                var m=ps.main;
                var renderer=ps.GetComponent<ParticleSystemRenderer>();
                var o=new Original{xyz=m.startSize3D,x=m.startSizeX,y=m.startSizeY,colour=m.startColor,renderer=renderer,
                    flip=renderer!=null?renderer.flip:Vector3.zero,
                    clustered=renderer!=null&&renderer.sharedMaterial!=null&&renderer.sharedMaterial.name.StartsWith("rain_drops",System.StringComparison.Ordinal)};
                Originals.Add(ps,o);
                m.startSizeX=Spread(o.x,amount,.58f,1.12f);
                if(o.xyz)m.startSizeY=Spread(o.y,amount,.45f,1.03f);
                if(o.colour.mode==ParticleSystemGradientMode.Color||o.colour.mode==ParticleSystemGradientMode.TwoColors)
                {
                    Color lo=o.colour.mode==ParticleSystemGradientMode.Color?o.colour.color:o.colour.colorMin;
                    Color hi=o.colour.mode==ParticleSystemGradientMode.Color?o.colour.color:o.colour.colorMax;
                    m.startColor=new ParticleSystem.MinMaxGradient(Shade(lo,Mathf.Lerp(1,.75f,amount),Mathf.Lerp(1,.4f,amount)),hi);
                }
                if(o.clustered&&renderer!=null)
                {
                    Vector3 flip=o.flip;flip.x=Mathf.Lerp(flip.x,.5f,amount);renderer.flip=flip;
                }
            }
        }
        internal static void Restore()
        {
            foreach(var pair in Originals)
            {
                if(pair.Key==null)continue;
                var o=pair.Value;var m=pair.Key.main;
                m.startSizeX=o.x;
                if(o.xyz)m.startSizeY=o.y;
                m.startColor=o.colour;
                if(o.renderer!=null)o.renderer.flip=o.flip;
            }
            Originals.Clear();s_dirty=true;s_amount=-1;
        }
    }
}
