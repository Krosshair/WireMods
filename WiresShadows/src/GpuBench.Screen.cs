using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal static partial class GpuBench
    {
        private static Harmony s_screenHooks;
        private static FieldInfo s_aoDirty;
        private static readonly HashSet<AmplifyOcclusionEffect> s_aoMarked = new HashSet<AmplifyOcclusionEffect>();

        // Attach only during diagnostic mode. Compute commands are retained
        // by Amplify; rebuild on each session transition to add/remove markers.
        private static void StartScreenScopes()
        {
            try
            {
                var type = typeof(AmplifyOcclusionEffect);
                s_aoDirty = AccessTools.Field(type,"m_paramsChanged");
                if(s_aoDirty==null || s_aoDirty.FieldType!=typeof(bool)) throw new MissingFieldException("AO m_paramsChanged");
                s_screenHooks = new Harmony("wire.shadow.gpubench.screen");
                var preRender=AccessTools.Method(type,"OnPreRender");
                if(preRender==null)throw new MissingMethodException("AO OnPreRender");
                s_screenHooks.Patch(preRender,new HarmonyMethod(typeof(GpuBench).GetMethod(nameof(AOPreRender),BindingFlags.Static|BindingFlags.NonPublic)));
                HookAO("commandBuffer_FillComputeOcclusion",nameof(AOComputeBegin),nameof(AOComputeEnd));
                HookAO("commandBuffer_FillApplyDeferred",nameof(AOApplyBegin),nameof(AOApplyEnd));
                HookAO("commandBuffer_FillApplyPostEffect",nameof(AOApplyBegin),nameof(AOApplyEnd));
                HookAO("commandBuffer_FillApplyDebug",nameof(AOApplyBegin),nameof(AOApplyEnd));
                Camera main=Utils.GetMainCamera();
                if(main!=null)
                {
                    var effect=main.GetComponent<AmplifyOcclusionEffect>();
                    if(effect!=null) s_aoDirty.SetValue(effect,true);
                }
            }
            catch(Exception e)
            {
                StopScreenScopes();
                Plugin.Log.LogWarning("[gpu bench] AO scopes unavailable: "+e.Message);
            }
        }

        private static void HookAO(string method,string begin,string end)
        {
            var original=AccessTools.Method(typeof(AmplifyOcclusionEffect),method);
            if(original==null)throw new MissingMethodException(method);
            var flags=BindingFlags.Static|BindingFlags.NonPublic;
            s_screenHooks.Patch(original,new HarmonyMethod(typeof(GpuBench).GetMethod(begin,flags)),
                new HarmonyMethod(typeof(GpuBench).GetMethod(end,flags)));
        }

        private static void StopScreenScopes()
        {
            if(s_screenHooks!=null){s_screenHooks.UnpatchSelf();s_screenHooks=null;}
            foreach(var effect in s_aoMarked)
                if(effect!=null)s_aoDirty.SetValue(effect,true);
            s_aoMarked.Clear();s_aoDirty=null;
        }

        private static void AOPreRender(AmplifyOcclusionEffect __instance)
        {
            if(AOMain(__instance)&&!s_aoMarked.Contains(__instance))
                s_aoDirty.SetValue(__instance,true);
        }

        private static bool AOMain(AmplifyOcclusionEffect effect)
            => Active && effect!=null && effect.GetComponent<Camera>()==Utils.GetMainCamera();

        private static void AOComputeBegin(AmplifyOcclusionEffect __instance,CommandBuffer cb,out bool __state)
        {
            __state=cb!=null&&AOMain(__instance);
            if(!__state)return;
            s_aoMarked.Add(__instance);
            BeginRetained(cb,Scope.AOCompute);
        }
        private static void AOComputeEnd(CommandBuffer cb,bool __state)
        {if(__state)EndRetained(cb,Scope.AOCompute);}
        private static void AOApplyBegin(AmplifyOcclusionEffect __instance,CommandBuffer cb,out bool __state)
        {
            __state=cb!=null&&AOMain(__instance);
            if(__state)BeginRetained(cb,Scope.AOApply);
        }
        private static void AOApplyEnd(CommandBuffer cb,bool __state)
        {if(__state)EndRetained(cb,Scope.AOApply);}
    }
}
