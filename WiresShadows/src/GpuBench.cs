using System.Collections.Generic;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // GPU time per pass used to come from a native probe. That shipped a binary inside the mod, so it is gone;
    // the call sites stay as no-ops until they are cleaned out.
    internal static class GpuBench
    {
        internal enum Scope { Sun, Mask, Pyramid, BatchCull, CachedFace, Moving, TiledBuild, TiledShade, Contact, AOCompute, AOApply }
        internal static bool Active => false;
        internal static readonly Dictionary<string,double[]> Totals=new Dictionary<string,double[]>();
        internal static readonly Dictionary<string,double[]> Work=new Dictionary<string,double[]>();
        internal static string[] ScopeNames=>new string[0];
        internal static void ExternalSunMarkers(bool value){}
        internal static void BeginSun(CommandBuffer cb,int cascade){}
        internal static void EndSun(CommandBuffer cb){}
        internal static void Start(){}
        internal static void BeginWindow(string name){}
        internal static void EndWindow(){}
        internal static void Stop(){}
        internal static void Tick(){}
        internal static void BeginRetained(CommandBuffer cb,Scope scope){}
        internal static void EndRetained(CommandBuffer cb,Scope scope){}
        internal static void Begin(CommandBuffer cb,Scope scope){}
        internal static void End(CommandBuffer cb,Scope scope){}
        internal static void Begin(Scope scope){}
        internal static void End(Scope scope){}
    }
}
