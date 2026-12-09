using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Diagnostic benchmark only. No hooks or queries are installed for gameplay.
    // The D3D11 immediate context is touched exclusively by render-thread events.
    internal static partial class GpuBench
    {
        internal enum Scope { Sun, Mask, Pyramid, BatchCull, CachedFace, Moving, TiledBuild, TiledShade, Contact, AOCompute, AOApply }
        private static readonly string[] Names={"directional shadow pass","occlusion depth/movers",
            "occlusion mip reduction","batch cull/compact","cached face","moving maps","tiled list build","tiled receiver","contact trace/apply","AO compute/blur","AO temporal/apply"};
        [StructLayout(LayoutKind.Sequential)]
        private struct Stats
        {
            internal ulong Ns,Worst,Samples,Dropped,Vertices,Primitives,VS,GS,PS,CS;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Init(IntPtr resource);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Read(int token,[Out,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=2)] Stats[] stats,int count);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
        private static extern IntPtr GetProcAddress(IntPtr module,string name);
        private static IntPtr s_module,s_callback;
        private static Init s_init;
        private static Read s_read;
        private static bool s_session;
        private static int s_serial;
        private sealed class Window
        {
            internal int Token,Frames;
            internal string Name;
        }
        private static Window s_window;
        private static readonly List<Window> s_pending=new List<Window>();
        private static readonly Stats[] s_stats=new Stats[Names.Length];
        private static readonly ShadowMapPass[] AtlasPasses={ShadowMapPass.DirectionalCascade0,ShadowMapPass.DirectionalCascade1,ShadowMapPass.DirectionalCascade2,ShadowMapPass.DirectionalCascade3};
        private static Light s_sun;
        private static readonly CommandBuffer[] s_sunBegin=new CommandBuffer[4],s_sunEnd=new CommandBuffer[4];
        private static bool s_sunFailed,s_sunExternal;
        internal static void ExternalSunMarkers(bool value)
        {
            if(s_sunExternal==value)return;
            s_sunExternal=value;DetachSun();
            if(s_session&&!value)AttachSun();
        }
        internal static void BeginSun(CommandBuffer cb,int cascade)
        {if(s_session)cb.IssuePluginEvent(s_callback,120+cascade);}
        internal static void EndSun(CommandBuffer cb)
        {if(s_session)cb.IssuePluginEvent(s_callback,2);}
        internal static bool Active=>s_session;
        internal static readonly Dictionary<string,double[]> Totals=new Dictionary<string,double[]>();
        // per window and scope, per observed frame: primitives, vertex shader, geometry shader and pixel shader invocations (4 values a scope)
        internal static readonly Dictionary<string,double[]> Work=new Dictionary<string,double[]>();
        internal static string[] ScopeNames=>Names;
        private static bool Marking=>s_session && s_window!=null;

        internal static void Start()
        {
            if(s_session)return;
            if(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D11 || IntPtr.Size!=8)
            {
                Plugin.Log.LogWarning("[gpu bench] D3D11 x64 required; ordinary benchmark unchanged.");return;
            }
            try
            {
                EnsureNative();
                s_session=true;s_sunFailed=false;
                AttachSun();
                StartScreenScopes();
            }
            catch(Exception e)
            {
                s_session=false;
                StopScreenScopes();
                DetachSun();
                Plugin.Log.LogWarning("[gpu bench] unavailable: "+e.Message);
            }
        }

        private static bool s_nativeReady;
        private static void EnsureNative()
        {
            if(s_nativeReady)return;
                if(s_module==IntPtr.Zero)
                {
                    byte[] data;
                    using(var resource=typeof(GpuBench).Assembly.GetManifestResourceStream("WireGpuProbe.dll"))
                    {
                        if(resource==null)throw new InvalidOperationException("GPU probe resource missing");
                        using(var memory=new MemoryStream()){resource.CopyTo(memory);data=memory.ToArray();}
                    }
                    string hash;
                    using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
                    string dir=Path.Combine(BepInEx.Paths.BepInExRootPath,"cache","WireGpuProbe",hash);
                    Directory.CreateDirectory(dir);
                    string path=Path.Combine(dir,"WireGpuProbe.dll");
                    if(File.Exists(path))
                    {
                        using(var sha=SHA256.Create())using(var stream=File.OpenRead(path))
                            if(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","")!=hash)
                                throw new InvalidOperationException("GPU probe cache hash mismatch");
                    }
                    else File.WriteAllBytes(path,data);
                    s_module=LoadLibraryW(path);
                    if(s_module==IntPtr.Zero)throw new InvalidOperationException("GPU probe LoadLibrary failed");
                }
                s_callback=GetProcAddress(s_module,"WireGpuEvent");
                var init=GetProcAddress(s_module,"WireGpuInit");var read=GetProcAddress(s_module,"WireGpuRead");
                if(s_callback==IntPtr.Zero || init==IntPtr.Zero || read==IntPtr.Zero)throw new InvalidOperationException("GPU probe exports missing");
                s_init=(Init)Marshal.GetDelegateForFunctionPointer(init,typeof(Init));
                s_read=(Read)Marshal.GetDelegateForFunctionPointer(read,typeof(Read));
                if(s_init(Texture2D.whiteTexture.GetNativeTexturePtr())!=1)throw new InvalidOperationException("D3D11 query initialization failed");
            s_nativeReady=true;
        }

        private static void AttachSun()
        {
            if(s_sunFailed||s_sunExternal)return;
            Light sun=EnvMan.instance!=null?EnvMan.instance.m_dirLight:null;
            if(sun==s_sun)return;
            DetachSun();
            if(sun==null)return;
            try
            {
                s_sun=sun;
                for(int i=0;i<4;i++)
                {
                    var before=s_sunBegin[i]=new CommandBuffer{name="Wire GPU diagnostic: cascade "+i+" begin"};
                    var after=s_sunEnd[i]=new CommandBuffer{name="Wire GPU diagnostic: cascade "+i+" end"};
                    before.IssuePluginEvent(s_callback,120+i);
                    after.IssuePluginEvent(s_callback,2);
                    sun.AddCommandBuffer(LightEvent.BeforeShadowMapPass,before,AtlasPasses[i]);
                    sun.AddCommandBuffer(LightEvent.AfterShadowMapPass,after,AtlasPasses[i]);
                }
            }
            catch(Exception e)
            {
                DetachSun();s_sunFailed=true;
                Plugin.Log.LogWarning("[gpu bench] directional shadow marker unavailable: "+e.Message);
            }
        }
        private static void DetachSun()
        {
            for(int i=0;i<4;i++)
            {
                if(s_sun!=null)
                {
                    if(s_sunBegin[i]!=null)s_sun.RemoveCommandBuffer(LightEvent.BeforeShadowMapPass,s_sunBegin[i]);
                    if(s_sunEnd[i]!=null)s_sun.RemoveCommandBuffer(LightEvent.AfterShadowMapPass,s_sunEnd[i]);
                }
                s_sunBegin[i]?.Release();s_sunEnd[i]?.Release();s_sunBegin[i]=s_sunEnd[i]=null;
            }
            s_sun=null;
        }
        internal static void BeginWindow(string name)
        {
            if(!s_session)return;
            EndWindow();
            s_window=new Window{Token=++s_serial,Name=name};
            GL.IssuePluginEvent(s_callback,1000+s_window.Token);
        }
        internal static void EndWindow()
        {
            if(s_window==null)return;
            GL.IssuePluginEvent(s_callback,99);
            s_pending.Add(s_window);s_window=null;
        }
        internal static void Stop()
        {
            if(!s_session)return;
            EndWindow();s_session=false;DetachSun();StopScreenScopes();
        }
        internal static void Tick()
        {
            if(s_session){AttachSun();if(s_window!=null)s_window.Frames++;}
            if(s_pending.Count==0)return;
            GL.IssuePluginEvent(s_callback,98);
            for(int i=s_pending.Count-1;i>=0;i--)
            {
                Window w=s_pending[i];
                if(s_read(w.Token,s_stats,s_stats.Length)!=1)continue;
                var per=new double[s_stats.Length];
                for(int k=0;k<per.Length;k++)per[k]=s_stats[k].Ns/1e6/Math.Max(1,w.Frames);
                Totals[w.Name]=per;
                var work=new double[s_stats.Length*4];
                for(int k=0;k<s_stats.Length;k++)
                {
                    double fr=Math.Max(1,w.Frames);
                    work[k*4]=s_stats[k].Primitives/fr;work[k*4+1]=s_stats[k].VS/fr;work[k*4+2]=s_stats[k].GS/fr;work[k*4+3]=s_stats[k].PS/fr;
                }
                Work[w.Name]=work;
                s_pending.RemoveAt(i);
            }
        }
        // Retained command buffers must carry markers throughout the session,
        // including settling windows. Native ignores markers outside a phase.
        internal static void BeginRetained(CommandBuffer cb,Scope scope)
        {if(s_session)cb.IssuePluginEvent(s_callback,2*(int)scope+1);}
        internal static void EndRetained(CommandBuffer cb,Scope scope)
        {if(s_session)cb.IssuePluginEvent(s_callback,2*(int)scope+2);}
        internal static void Begin(CommandBuffer cb,Scope scope)
        {if(Marking)cb.IssuePluginEvent(s_callback,2*(int)scope+1);}
        internal static void End(CommandBuffer cb,Scope scope)
        {if(Marking)cb.IssuePluginEvent(s_callback,2*(int)scope+2);}
        internal static void Begin(Scope scope)
        {if(Marking)GL.IssuePluginEvent(s_callback,2*(int)scope+1);}
        internal static void End(Scope scope)
        {if(Marking)GL.IssuePluginEvent(s_callback,2*(int)scope+2);}
    }
}
