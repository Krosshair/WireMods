using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using Object=UnityEngine.Object;

namespace WiresAcoustics
{
    // Native DSP is independent of the optional, engine-specific FMOD hooks.
    internal static unsafe class NativeAudio
    {
        private const string Library = "WireNativeBinding.dll";
        private const string EngineHash = "95174EDD85B47B326A3A22995F483A2D5CEA929A4BB91B71FAFEF8E15A162D58";
        internal const int Hrtf = 1, Stereo = 2, Snap = 4, Active = 8, Prime = 32;
        internal static volatile bool Available;
        internal static bool EngineHookAvailable => s_descriptorHook;
        private static volatile bool s_managedSeen;
        private static bool s_managedReported;
        private static int s_legacyVoices, s_legacyReported;
        internal static void NoteLegacyVoice() => Interlocked.Increment(ref s_legacyVoices);
        private static AccessTools.FieldRef<Object,IntPtr> s_cached;
        private static int s_frames;
        private static bool s_enabled = true, s_libraryReady, s_descriptorHook;
        private static bool s_reported, s_mixHook, s_mixReported, s_traceHook, s_recording, s_adaptiveReported, s_hdrCacheReported, s_masterReported, s_f8, s_flushHook; private static int s_saving;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Inputs
        {
            internal int Flags;
            internal float Gain, Cutoff, Air, Dip, Hz, X, Y, Z, Width, Top;
        }

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, int capacity);
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern int WireInstallDescriptorHook(int instanceOffset);
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern int WireRestoreDescriptorHook();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern int WireInstallMixHook();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern int WireRestoreMixHook();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern uint WireMixSeen();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern int WireInstallCompressorHook();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern int WireRestoreCompressorHook();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern void WireSetAdaptive(int value);
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern uint WireAdaptiveSeen();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern void WireSetMasterPeak(int value);
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern uint WireMasterPeakSeen();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern int WireSetMixTrace(int value);
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern void WireTraceStart(int frame,int id,float delay,int kind);
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern int WireInstallFlushTrace();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern int WireRestoreFlushTrace();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        internal static extern void WireTraceFrame(int frame,float dt,float vanilla,float mod,float step,float schedule,float batch,float rays,int gc);
        internal static bool TraceActive => Available && s_recording;
        internal static long TraceClock() => TraceActive ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        internal static float TraceMs(long ticks) => (float)(ticks * (1000.0 / System.Diagnostics.Stopwatch.Frequency));
        internal static void NotePlayDuration(AudioSource source,long start,int kind)
        {
            if(start==0L)return;
            float ms=TraceMs(System.Diagnostics.Stopwatch.GetTimestamp()-start);
            if(ms>=.25f)WireTraceStart(Time.frameCount,source.GetInstanceID(),ms,kind);
        }
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl, CharSet=CharSet.Unicode)]
        private static extern int WireSaveMixTrace(string path);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);
        internal static void SetAdaptive(bool value) { if(Available && s_traceHook)WireSetAdaptive(value?1:0); }
        internal static void SetMasterPeak(bool value) { if(Available && s_traceHook)WireSetMasterPeak(value?1:0); }
        internal static void SetTrace(bool value)
        {
            if(!Available||!s_traceHook)return;
            s_recording=value&&WireSetMixTrace(1)==1;
            if(!value)WireSetMixTrace(0);
            else if(!s_recording)Plugin.Log.LogWarning("Audio trace buffers unavailable");
            if(s_recording&&!s_flushHook)s_flushHook=WireInstallFlushTrace()==1;

            if(!s_recording)s_f8=false;
        }
        internal static void NoteStart(AudioSource source,float delay,int kind)
        {
            if(TraceActive)WireTraceStart(Time.frameCount,source.GetInstanceID(),delay,kind);
        }
        private static void SaveTrace(bool exit)
        {
            if(!TraceActive)return;
            if(Interlocked.CompareExchange(ref s_saving,1,0)!=0)return;
            WireTraceStart(Time.frameCount,0,0,12);
            string path=Path.Combine(BepInEx.Paths.BepInExRootPath,"WireAudioTrace-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+(exit?"-exit":"")+".tsv");
            Action save=()=>{try{int v=WireSaveVoiceTrace(path+".voices.bin");int n=WireSaveMixTrace(path);Plugin.Log.LogInfo("Audio trace: "+n+" mixer, "+v+" voice records, "+path);}catch(Exception e){Plugin.Log.LogWarning("Audio trace: "+e.Message);}finally{Interlocked.Exchange(ref s_saving,0);}};
            if(exit)save();else ThreadPool.QueueUserWorkItem(_=>save());
        }
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern void WireSetMixEnabled(int value);
        internal static void SetMixEnabled(bool value)
        {
            if(Available && s_mixHook)WireSetMixEnabled(value?1:0);
        }
        [DllImport(Library, EntryPoint="WireInputsSize", CallingConvention=CallingConvention.Cdecl)]
        private static extern UIntPtr WinWireInputsSize();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate UIntPtr DWireInputsSize();
        private static DWireInputsSize UnixWireInputsSize;
        private static UIntPtr WireInputsSize() { return s_windows?WinWireInputsSize():UnixWireInputsSize(); }
        [DllImport(Library, EntryPoint="WireBindOwner", CallingConvention=CallingConvention.Cdecl)]
        private static extern IntPtr WinWireBindOwner(IntPtr owner,int id,int taps,int past,int frames,Inputs* p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr DWireBindOwner(IntPtr owner,int id,int taps,int past,int frames,Inputs* p);
        private static DWireBindOwner UnixWireBindOwner;
        private static IntPtr WireBindOwner(IntPtr owner,int id,int taps,int past,int frames,Inputs* p) { return s_windows?WinWireBindOwner(owner,id,taps,past,frames,p):UnixWireBindOwner(owner,id,taps,past,frames,p); }
        [DllImport(Library, EntryPoint="WireUnbindOwner", CallingConvention=CallingConvention.Cdecl)]
        private static extern int WinWireUnbindOwner(IntPtr owner,int id,IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DWireUnbindOwner(IntPtr owner,int id,IntPtr handle);
        private static DWireUnbindOwner UnixWireUnbindOwner;
        private static int WireUnbindOwner(IntPtr owner,int id,IntPtr handle) { return s_windows?WinWireUnbindOwner(owner,id,handle):UnixWireUnbindOwner(owner,id,handle); }
        [DllImport(Library, EntryPoint="WireEnableRoute", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireEnableRoute(IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireEnableRoute(IntPtr handle);
        private static DWireEnableRoute UnixWireEnableRoute;
        private static void WireEnableRoute(IntPtr handle) { if(s_windows)WinWireEnableRoute(handle);else UnixWireEnableRoute(handle); }
        [DllImport(Library, EntryPoint="WireToken", CallingConvention=CallingConvention.Cdecl)]
        private static extern ulong WinWireToken(IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate ulong DWireToken(IntPtr handle);
        private static DWireToken UnixWireToken;
        private static ulong WireToken(IntPtr handle) { return s_windows?WinWireToken(handle):UnixWireToken(handle); }
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern void WireTraceSource(IntPtr handle,int source);
        [DllImport(Library, EntryPoint="WireSetHdrRoute", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireSetHdrRoute(IntPtr handle,int on);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireSetHdrRoute(IntPtr handle,int on);
        private static DWireSetHdrRoute UnixWireSetHdrRoute;
        private static void WireSetHdrRoute(IntPtr handle,int on) { if(s_windows)WinWireSetHdrRoute(handle,on);else UnixWireSetHdrRoute(handle,on); }
        [DllImport(Library, EntryPoint="WireSetHdrMetadata", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireSetHdrMetadata(IntPtr handle,float scale,int cached);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireSetHdrMetadata(IntPtr handle,float scale,int cached);
        private static DWireSetHdrMetadata UnixWireSetHdrMetadata;
        private static void WireSetHdrMetadata(IntPtr handle,float scale,int cached) { if(s_windows)WinWireSetHdrMetadata(handle,scale,cached);else UnixWireSetHdrMetadata(handle,scale,cached); }
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern uint WireHdrCacheSeen();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl, CharSet=CharSet.Unicode)]
        private static extern int WireSaveVoiceTrace(string path);
        [DllImport(Library, EntryPoint="WirePublish", CallingConvention=CallingConvention.Cdecl)]
        private static extern int WinWirePublish(IntPtr handle,Inputs* p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DWirePublish(IntPtr handle,Inputs* p);
        private static DWirePublish UnixWirePublish;
        private static int WirePublish(IntPtr handle,Inputs* p) { return s_windows?WinWirePublish(handle,p):UnixWirePublish(handle,p); }
        [DllImport(Library, EntryPoint="WireReadManaged", CallingConvention=CallingConvention.Cdecl)]
        private static extern int WinWireReadManaged(IntPtr owner,int id,ulong token,float* data,int frames,int channels);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DWireReadManaged(IntPtr owner,int id,ulong token,float* data,int frames,int channels);
        private static DWireReadManaged UnixWireReadManaged;
        private static int WireReadManaged(IntPtr owner,int id,ulong token,float* data,int frames,int channels) { return s_windows?WinWireReadManaged(owner,id,token,data,frames,channels):UnixWireReadManaged(owner,id,token,data,frames,channels); }
        [DllImport(Library, EntryPoint="WireObservedGain", CallingConvention=CallingConvention.Cdecl)]
        private static extern float WinWireObservedGain(IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate float DWireObservedGain(IntPtr handle);
        private static DWireObservedGain UnixWireObservedGain;
        private static float WireObservedGain(IntPtr handle) { return s_windows?WinWireObservedGain(handle):UnixWireObservedGain(handle); }
        [DllImport(Library, EntryPoint="WireObservedCutoff", CallingConvention=CallingConvention.Cdecl)]
        private static extern float WinWireObservedCutoff(IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate float DWireObservedCutoff(IntPtr handle);
        private static DWireObservedCutoff UnixWireObservedCutoff;
        private static float WireObservedCutoff(IntPtr handle) { return s_windows?WinWireObservedCutoff(handle):UnixWireObservedCutoff(handle); }
        [DllImport(Library, EntryPoint="WireSetFormat", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireSetFormat(int rate,float strength);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireSetFormat(int rate,float strength);
        private static DWireSetFormat UnixWireSetFormat;
        private static void WireSetFormat(int rate,float strength) { if(s_windows)WinWireSetFormat(rate,strength);else UnixWireSetFormat(rate,strength); }
        [DllImport(Library, EntryPoint="WireSetEnabled", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireSetEnabled(int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireSetEnabled(int value);
        private static DWireSetEnabled UnixWireSetEnabled;
        private static void WireSetEnabled(int value) { if(s_windows)WinWireSetEnabled(value);else UnixWireSetEnabled(value); }
        [DllImport(Library, EntryPoint="WireUploadEars", CallingConvention=CallingConvention.Cdecl)]
        private static extern int WinWireUploadEars(int rows,int cols,int taps,int past,float* heights,float* data,float* delays,float* sinc);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DWireUploadEars(int rows,int cols,int taps,int past,float* heights,float* data,float* delays,float* sinc);
        private static DWireUploadEars UnixWireUploadEars;
        private static int WireUploadEars(int rows,int cols,int taps,int past,float* heights,float* data,float* delays,float* sinc) { return s_windows?WinWireUploadEars(rows,cols,taps,past,heights,data,delays,sinc):UnixWireUploadEars(rows,cols,taps,past,heights,data,delays,sinc); }
        [DllImport(Library, EntryPoint="WireUploadAir", CallingConvention=CallingConvention.Cdecl)]
        private static extern int WinWireUploadAir(int rate,int entries,float bypass,float* data,byte* counts);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DWireUploadAir(int rate,int entries,float bypass,float* data,byte* counts);
        private static DWireUploadAir UnixWireUploadAir;
        private static int WireUploadAir(int rate,int entries,float bypass,float* data,byte* counts) { return s_windows?WinWireUploadAir(rate,entries,bypass,data,counts):UnixWireUploadAir(rate,entries,bypass,data,counts); }
        [DllImport(Library, EntryPoint="WireSetDiagnostics", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireSetDiagnostics(int meter,int diagnostic,int probe);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireSetDiagnostics(int meter,int diagnostic,int probe);
        private static DWireSetDiagnostics UnixWireSetDiagnostics;
        private static void WireSetDiagnostics(int meter,int diagnostic,int probe) { if(s_windows)WinWireSetDiagnostics(meter,diagnostic,probe);else UnixWireSetDiagnostics(meter,diagnostic,probe); }
        [DllImport(Library, EntryPoint="WireEnsureMeter", CallingConvention=CallingConvention.Cdecl)]
        private static extern int WinWireEnsureMeter(IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DWireEnsureMeter(IntPtr handle);
        private static DWireEnsureMeter UnixWireEnsureMeter;
        private static int WireEnsureMeter(IntPtr handle) { return s_windows?WinWireEnsureMeter(handle):UnixWireEnsureMeter(handle); }
        [DllImport(Library, EntryPoint="WireReadMeter", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireReadMeter(IntPtr handle,out double input,out double output,out long samples,out long dropped);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireReadMeter(IntPtr handle,out double input,out double output,out long samples,out long dropped);
        private static DWireReadMeter UnixWireReadMeter;
        private static void WireReadMeter(IntPtr handle,out double input,out double output,out long samples,out long dropped) { if(s_windows)WinWireReadMeter(handle,out input,out output,out samples,out dropped);else UnixWireReadMeter(handle,out input,out output,out samples,out dropped); }
        [DllImport(Library, EntryPoint="WireTakeTicks", CallingConvention=CallingConvention.Cdecl)]
        private static extern long WinWireTakeTicks(out int calls,out int hrtf);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate long DWireTakeTicks(out int calls,out int hrtf);
        private static DWireTakeTicks UnixWireTakeTicks;
        internal static long WireTakeTicks(out int calls,out int hrtf) { if(s_windows)return WinWireTakeTicks(out calls,out hrtf);return UnixTicks(UnixWireTakeTicks(out calls,out hrtf)); }
        [DllImport(Library, EntryPoint="WireTakeDiagnostics", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireTakeDiagnostics(out long full,out long plain,out long peak,out int a,out int b,out int silent);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireTakeDiagnostics(out long full,out long plain,out long peak,out int a,out int b,out int silent);
        private static DWireTakeDiagnostics UnixWireTakeDiagnostics;
        internal static void WireTakeDiagnostics(out long full,out long plain,out long peak,out int a,out int b,out int silent) { if(s_windows){WinWireTakeDiagnostics(out full,out plain,out peak,out a,out b,out silent);return;}UnixWireTakeDiagnostics(out full,out plain,out peak,out a,out b,out silent);full=UnixTicks(full);plain=UnixTicks(plain);peak=UnixTicks(peak); }
        [DllImport(Library, EntryPoint="WireObservedFormat", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireObservedFormat(out int channels,out int length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireObservedFormat(out int channels,out int length);
        private static DWireObservedFormat UnixWireObservedFormat;
        internal static void WireObservedFormat(out int channels,out int length) { if(s_windows)WinWireObservedFormat(out channels,out length);else UnixWireObservedFormat(out channels,out length); }
        [DllImport(Library, EntryPoint="WireCollect", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireCollect();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireCollect();
        private static DWireCollect UnixWireCollect;
        private static void WireCollect() { if(s_windows)WinWireCollect();else UnixWireCollect(); }
        [DllImport(Library, EntryPoint="WireReserveVoiceStorage", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireReserveVoiceStorage(int taps,int past,int frames,int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireReserveVoiceStorage(int taps,int past,int frames,int count);
        private static DWireReserveVoiceStorage UnixWireReserveVoiceStorage;
        private static void WireReserveVoiceStorage(int taps,int past,int frames,int count) { if(s_windows)WinWireReserveVoiceStorage(taps,past,frames,count);else UnixWireReserveVoiceStorage(taps,past,frames,count); }
        [DllImport(Library, EntryPoint="WireTrimVoiceStorage", CallingConvention=CallingConvention.Cdecl)]
        private static extern void WinWireTrimVoiceStorage();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DWireTrimVoiceStorage();
        private static DWireTrimVoiceStorage UnixWireTrimVoiceStorage;
        private static void WireTrimVoiceStorage() { if(s_windows)WinWireTrimVoiceStorage();else UnixWireTrimVoiceStorage(); }

        private static bool s_windows;
        private static bool s_mac;
        private static IntPtr s_unixModule;
        [DllImport("libdl.so.2", EntryPoint="dlopen")] private static extern IntPtr LinuxOpen(string path,int flags);
        [DllImport("libdl.so.2", EntryPoint="dlsym")] private static extern IntPtr LinuxSymbol(IntPtr handle,string name);
        [DllImport("libdl.so.2", EntryPoint="dlclose")] private static extern int LinuxClose(IntPtr handle);
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint="dlopen")] private static extern IntPtr MacOpen(string path,int flags);
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint="dlsym")] private static extern IntPtr MacSymbol(IntPtr handle,string name);
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint="dlclose")] private static extern int MacClose(IntPtr handle);

        private static string NativeResource()
        {
            if(IntPtr.Size!=8)return null;
            // Keep the published Windows route unchanged.
            if(Application.platform==RuntimePlatform.WindowsPlayer)return Library;
            // dlopen validates the process ABI. Mach-O universal binary selects
            // the right slice natively, including x64 under Rosetta.
            if(Application.platform==RuntimePlatform.LinuxPlayer)
                return "WireNativeBinding-linux-x64.so";
            if(Application.platform==RuntimePlatform.OSXPlayer)
                return "WireNativeBinding-macos.dylib";
            return null;
        }
        private static long UnixTicks(long ticks)
        {
            long hz=System.Diagnostics.Stopwatch.Frequency;
            return hz==10000000L?ticks:(long)(ticks*(hz/10000000.0));
        }
        private static T Bind<T>(IntPtr module,string symbol) where T:class
        {
            IntPtr address=s_mac?MacSymbol(module,symbol):LinuxSymbol(module,symbol);
            if(address==IntPtr.Zero)throw new EntryPointNotFoundException(symbol);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T));
        }
        private static void BindUnix(IntPtr module)
        {
            UnixWireInputsSize = Bind<DWireInputsSize>(module, "WireInputsSize");
            UnixWireBindOwner = Bind<DWireBindOwner>(module, "WireBindOwner");
            UnixWireUnbindOwner = Bind<DWireUnbindOwner>(module, "WireUnbindOwner");
            UnixWireEnableRoute = Bind<DWireEnableRoute>(module, "WireEnableRoute");
            UnixWireToken = Bind<DWireToken>(module, "WireToken");
            UnixWireSetHdrRoute = Bind<DWireSetHdrRoute>(module, "WireSetHdrRoute");
            UnixWireSetHdrMetadata = Bind<DWireSetHdrMetadata>(module, "WireSetHdrMetadata");
            UnixWirePublish = Bind<DWirePublish>(module, "WirePublish");
            UnixWireReadManaged = Bind<DWireReadManaged>(module, "WireReadManaged");
            UnixWireObservedGain = Bind<DWireObservedGain>(module, "WireObservedGain");
            UnixWireObservedCutoff = Bind<DWireObservedCutoff>(module, "WireObservedCutoff");
            UnixWireSetFormat = Bind<DWireSetFormat>(module, "WireSetFormat");
            UnixWireSetEnabled = Bind<DWireSetEnabled>(module, "WireSetEnabled");
            UnixWireUploadEars = Bind<DWireUploadEars>(module, "WireUploadEars");
            UnixWireUploadAir = Bind<DWireUploadAir>(module, "WireUploadAir");
            UnixWireSetDiagnostics = Bind<DWireSetDiagnostics>(module, "WireSetDiagnostics");
            UnixWireEnsureMeter = Bind<DWireEnsureMeter>(module, "WireEnsureMeter");
            UnixWireReadMeter = Bind<DWireReadMeter>(module, "WireReadMeter");
            UnixWireTakeTicks = Bind<DWireTakeTicks>(module, "WireTakeTicks");
            UnixWireTakeDiagnostics = Bind<DWireTakeDiagnostics>(module, "WireTakeDiagnostics");
            UnixWireObservedFormat = Bind<DWireObservedFormat>(module, "WireObservedFormat");
            UnixWireCollect = Bind<DWireCollect>(module, "WireCollect");
            UnixWireReserveVoiceStorage = Bind<DWireReserveVoiceStorage>(module, "WireReserveVoiceStorage");
            UnixWireTrimVoiceStorage = Bind<DWireTrimVoiceStorage>(module, "WireTrimVoiceStorage");
        }
        private static string Hash(byte[] bytes)
        {
            using (var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
        }

        private static string ModulePath(IntPtr handle)
        {
            var name=new StringBuilder(32768);
            uint n=GetModuleFileNameW(handle,name,name.Capacity);
            return n>0&&n<name.Capacity?name.ToString():null;
        }

        // Load once before the existing startup audio reset, without installing
        // source DSP hooks or binding format-specific state until after reset.
        private static bool LoadNativeLibrary()
        {
            if(s_libraryReady)return true;
            string resource=NativeResource();
            if(resource==null)return false;
            s_windows=Application.platform==RuntimePlatform.WindowsPlayer;
            s_mac=Application.platform==RuntimePlatform.OSXPlayer;
            byte[] binary=PackedResources.Read(resource);
            if(binary==null)return false;
            string hash=Hash(binary);
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WireMods","Native",hash);
            Directory.CreateDirectory(folder);
            string file=Path.Combine(folder,resource);
            if(!File.Exists(file))
            {
                string staging=file+"."+Guid.NewGuid().ToString("N")+".new";
                File.WriteAllBytes(staging,binary);
                try{File.Move(staging,file);}catch(IOException){if(!File.Exists(file))throw;}
            }
            if(Hash(File.ReadAllBytes(file))!=hash)return false;
            if(!s_windows)
            {
                IntPtr handle=s_mac?MacOpen(file,6):LinuxOpen(file,2);
                if(handle==IntPtr.Zero)return false;
                try { BindUnix(handle); }
                catch { if(s_mac)MacClose(handle);else LinuxClose(handle);throw; }
                s_unixModule=handle;
                s_libraryReady=true;
                return true;
            }
            IntPtr existing=GetModuleHandleW(Library);
            if(existing!=IntPtr.Zero&&!string.Equals(ModulePath(existing),file,StringComparison.OrdinalIgnoreCase))return false;
            IntPtr module=LoadLibraryW(file);
            if(module==IntPtr.Zero||GetModuleHandleW(Library)!=module)return false;
            s_libraryReady=true;
            return true;
        }

        private static bool TryInstallEngineHook()
        {
            try
            {
                IntPtr engine=GetModuleHandleW("UnityPlayer.dll");
                string path=engine==IntPtr.Zero?null:ModulePath(engine);
                if(path==null)return false;
                using(var sha=SHA256.Create())
                using(var input=File.OpenRead(path))
                    if(BitConverter.ToString(sha.ComputeHash(input)).Replace("-","")!=EngineHash)return false;
                var method=AccessTools.Method(typeof(Object),"GetOffsetOfInstanceIDInCPlusPlusObject");
                if(method==null||!(method.Invoke(null,null) is int offset)||offset!=8)return false;
                s_cached=AccessTools.FieldRefAccess<Object,IntPtr>("m_CachedPtr");
                return WireInstallDescriptorHook(offset)==1;
            }
            catch(Exception e)
            {
                Plugin.Log.LogWarning("Direct FMOD hook unavailable: "+e.Message);
                return false;
            }
        }

        internal static void Initialize()
        {
            if (IntPtr.Size!=8)
            {
                Plugin.Log.LogWarning("Native acoustic DSP unavailable on this platform; using managed DSP");
                return;
            }
            try
            {
                if(!LoadNativeLibrary())throw new InvalidOperationException("Native library load or integrity check");
                if((ulong)WireInputsSize()!=(ulong)sizeof(Inputs))throw new InvalidOperationException("Native DSP ABI");
                AudioSettings.GetDSPBufferSize(out s_frames,out _);
                if(s_frames<=0)throw new InvalidOperationException("DSP buffer size");
                s_descriptorHook=s_windows&&TryInstallEngineHook();
                Available=true;
                if(s_descriptorHook)HdrProfiles.Load();
                if(!Ears.SyncNative())throw new InvalidOperationException("Native HRTF table");
                Ears initial=Ears.Current;
                if(initial!=null)WireReserveVoiceStorage(initial.N,initial.Past,s_frames,AudioSettings.GetConfiguration().numRealVoices);
                AcousticFilter.SyncNativeFormat();
                SetEnabled(Plugin.Enabled.Value);
                if(!s_descriptorHook)
                {
                    Plugin.Log.LogInfo("Native acoustic DSP path available through Unity managed callback; direct FMOD and mixer hooks unavailable");
                    return;
                }
                s_mixHook=WireInstallMixHook()==1;SetMixEnabled(Plugin.DynamicMix.Value);
                s_traceHook=s_mixHook&&WireInstallCompressorHook()==1;
                if(s_traceHook){SetAdaptive(Plugin.AdaptiveMix.Value);SetMasterPeak(Plugin.MasterPeak.Value);SetTrace(Plugin.AudioTrace.Value);}
                else Plugin.Log.LogWarning("Mixer trace/adaptive callback unavailable; keeping previous mix");
                if(!s_mixHook)Plugin.Log.LogWarning("SFX headroom mixer hook unavailable; keeping the game mixer");
                Plugin.Log.LogInfo("Native acoustic DSP path available");
            }
            catch(Exception e)
            {
                Available=false;
                if(s_flushHook)WireRestoreFlushTrace();if(s_traceHook)WireRestoreCompressorHook();if(s_mixHook)WireRestoreMixHook();if(s_descriptorHook)WireRestoreDescriptorHook();s_descriptorHook=false;
                Plugin.Log.LogWarning("Native acoustic DSP unavailable: "+e.Message);
            }
        }

        internal static void SetFormat(int rate,float strength)
        {
            if(Available)WireSetFormat(rate,strength);
        }
        internal static void SetEnabled(bool value)
        {
            if(!Available||s_enabled==value)return;
            s_enabled=value;WireSetEnabled(value?1:0);
        }
        internal static bool UploadEars(int rows,int cols,int taps,int past,float[] heights,float[] data,float[] delays,float[] sinc)
        {
            if(!Available)return false;
            fixed(float* h=heights,t=data,d=delays,s=sinc)
                return WireUploadEars(rows,cols,taps,past,h,t,d,s)==1;
        }
        internal static bool UploadAir(int rate,float bypass,float[] taps,byte[] counts)
        {
            if(!Available)return false;
            fixed(float* t=taps)fixed(byte* c=counts)
                return WireUploadAir(rate,counts?.Length??0,bypass,t,c)==1;
        }
        internal static void SetDiagnostics(bool meter,bool diagnostics)
        {
            if(Available)WireSetDiagnostics(meter?1:0,diagnostics?1:0,0);
        }
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
        private static extern uint WireRouteSeen();
        internal static void Collect()
        {
            if(!Available)return;
            WireCollect();
            int legacy=Volatile.Read(ref s_legacyVoices);
            if(legacy!=0 && s_legacyReported==0)
            {
                s_legacyReported=legacy;
                Plugin.Log.LogWarning("Legacy managed DSP used by "+legacy+" voice(s) despite native DSP availability; early callback or voice registration failure");
            }
            if(s_traceHook)
            {
                if(!s_adaptiveReported&&WireAdaptiveSeen()!=0){s_adaptiveReported=true;Plugin.Log.LogInfo("SFX HDR window confirmed");}
                if(!s_hdrCacheReported&&WireHdrCacheSeen()!=0){s_hdrCacheReported=true;Plugin.Log.LogInfo("Cached clip normalization active in SFX HDR window");}
                if(!s_masterReported&&WireMasterPeakSeen()!=0){s_masterReported=true;Plugin.Log.LogInfo("Master peak protection confirmed");}
                if(TraceActive){bool down=(GetAsyncKeyState(0x77)&0x8000)!=0;if(down&&!s_f8)SaveTrace(false);s_f8=down;}
            }
            if(s_mixHook&&!s_mixReported&&WireMixSeen()!=0)
            {
                s_mixReported=true;
                Plugin.Log.LogInfo("SFX authored level retained; HDR window available");
            }
            if(!s_managedReported&&s_managedSeen)
            {
                s_managedReported=true;
                Plugin.Log.LogInfo("Native DSP through Unity managed callback confirmed");
            }
            if(s_descriptorHook && !s_reported && (WireRouteSeen()&1)!=0)
            {
                s_reported=true;
                Plugin.Log.LogInfo("Native FMOD acoustic callback confirmed");
            }
        }
        internal static void Shutdown()
        {
            if(!Available)return;
            int legacy=Volatile.Read(ref s_legacyVoices);
            if(legacy!=0)Plugin.Log.LogInfo("Legacy managed DSP voices this session: "+legacy);
            SaveTrace(true);Available=false;WireSetEnabled(0);if(s_flushHook)WireRestoreFlushTrace();if(s_traceHook)WireRestoreCompressorHook();if(s_mixHook)WireRestoreMixHook();if(s_descriptorHook)WireRestoreDescriptorHook();s_descriptorHook=false;WireTrimVoiceStorage();
        }

        internal sealed class Voice
        {
            private readonly IntPtr m_owner;
            private readonly int m_id;
            private readonly ulong m_token;
            private IntPtr m_handle;
            private float m_hdrScale=1f;
            private bool m_hdrCached;
            internal void SetHdrMetadata(float scale,bool cached)
            {
                if(m_handle==IntPtr.Zero||(m_hdrScale==scale&&m_hdrCached==cached))return;
                m_hdrScale=scale;m_hdrCached=cached;
                WireSetHdrMetadata(m_handle,scale,cached?1:0);
            }
            private Voice(IntPtr owner,int id,IntPtr handle)
            {m_owner=owner;m_id=id;m_handle=handle;m_token=WireToken(handle);}

            internal static Voice Create(Component owner,Inputs p,int sourceId,bool hdr)
            {
                if(!Available||owner==null)return null;
                int id=owner.GetInstanceID();
                // In callback-only mode the registry key is opaque, never dereferenced.
                // Keep all engine pointer and layout access behind the validated hook.
                IntPtr native=s_descriptorHook?s_cached(owner):new IntPtr(((long)(uint)id+1L)<<4);
                if(native==IntPtr.Zero)return null;
                Ears ears=Ears.Current;
                if(ears==null)return null;
                IntPtr h=WireBindOwner(native,id,ears.N,ears.Past,s_frames,&p);
                if(h==IntPtr.Zero)return null;
                if(s_descriptorHook){WireTraceSource(h,sourceId);WireSetHdrRoute(h,hdr?1:0);}
                return new Voice(native,id,h);
            }

            // Registration exists before the managed route is committed.
            // A callback that wins the race keeps its original managed state.
            internal void Enable(){if(m_handle!=IntPtr.Zero)WireEnableRoute(m_handle);}
            internal void Publish(Inputs p){if(m_handle!=IntPtr.Zero)WirePublish(m_handle,&p);}
            internal bool Read(float[] data,int channels)
            {
                if(channels<=0||channels>8||data.Length<channels||data.Length%channels!=0)return true;
                bool ok;
                fixed(float* p=data)ok=WireReadManaged(m_owner,m_id,m_token,p,data.Length/channels,channels)==1;
                if(ok&&!s_managedSeen)s_managedSeen=true;
                return ok;
            }
            internal float Gain=>WireObservedGain(m_handle);
            internal float Cutoff=>WireObservedCutoff(m_handle);
            internal void EnsureMeter()=>WireEnsureMeter(m_handle);
            internal void ReadMeter(out double input,out double output,out long samples,out long dropped)=>
                WireReadMeter(m_handle,out input,out output,out samples,out dropped);
            internal void Dispose()
            {
                IntPtr h=m_handle;
                if(h==IntPtr.Zero)return;
                m_handle=IntPtr.Zero;
                Inputs inactive=default;
                WirePublish(h,&inactive);
                WireUnbindOwner(m_owner,m_id,h);
            }
        }
    }
}