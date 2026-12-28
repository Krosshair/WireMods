using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // The video memory Windows gives the game and how much of it the game uses now (DXGI 1.4,
    // QueryVideoMemoryInfo), what games size their streaming by. Asked only when maps are set up
    // or a pool has to grow, never per frame. Only under Direct3D (Vulkan's numbers through DXGI
    // aren't checked); elsewhere, or on older Windows, the caller falls back to a share of the card.
    internal static class VideoMemory
    {
        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryInterfaceFn(IntPtr self, ref Guid riid, out IntPtr obj);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ReleaseFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1Fn(IntPtr self, uint index, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1Fn(IntPtr self, IntPtr desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryVideoMemoryInfoFn(IntPtr self, uint node, int group, out Info info);

        [StructLayout(LayoutKind.Sequential)]
        private struct Info { public ulong Budget, CurrentUsage, AvailableForReservation, CurrentReservation; }

        private static Guid FactoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        private static Guid Adapter3Id = new Guid("645967a4-1392-4310-a798-8053ce3e93fd"); // IDXGIAdapter3

        private static bool _tried;
        private static IntPtr _adapter;
        private static QueryVideoMemoryInfoFn _query;

        private static T Method<T>(IntPtr com, int slot) where T : class =>
            (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size), typeof(T));

        // Bytes: the budget for the game and what it uses of it now (its own textures, meshes and buffers, the mod's maps included).
        internal static bool Query(out long budget, out long usage)
        {
            budget = usage = 0;
            if (!_tried) { _tried = true; Open(); }
            if (_query == null) return false;
            try
            {
                if (_query(_adapter, 0, 0, out Info info) < 0 || info.Budget == 0) return false; // 0: local (on-card) memory
                budget = (long)info.Budget;
                usage = (long)info.CurrentUsage;
                return true;
            }
            catch { _query = null; return false; }
        }

        // The adapter Unity renders on: the one with its name, else the one with the most memory of its own.
        private static void Open()
        {
            GraphicsDeviceType api = SystemInfo.graphicsDeviceType;
            if (api != GraphicsDeviceType.Direct3D11 && api != GraphicsDeviceType.Direct3D12) return;
            IntPtr factory = IntPtr.Zero, desc = IntPtr.Zero;
            try
            {
                if (CreateDXGIFactory1(ref FactoryId, out factory) < 0) return;
                var enumAdapters = Method<EnumAdapters1Fn>(factory, 12);
                desc = Marshal.AllocHGlobal(512); // DXGI_ADAPTER_DESC1 is 312 bytes
                IntPtr best = IntPtr.Zero; long bestMemory = -1; bool named = false;
                for (uint i = 0; enumAdapters(factory, i, out IntPtr adapter) >= 0; i++)
                {
                    Method<GetDesc1Fn>(adapter, 10)(adapter, desc);
                    string name = Marshal.PtrToStringUni(desc, 128).TrimEnd('\0').Trim();
                    long memory = Marshal.ReadInt64(desc, 272); // DedicatedVideoMemory
                    bool software = (Marshal.ReadInt32(desc, 304) & 2) != 0; // DXGI_ADAPTER_FLAG_SOFTWARE
                    bool isNamed = string.Equals(name, SystemInfo.graphicsDeviceName.Trim(), StringComparison.OrdinalIgnoreCase);
                    if (!software && !named && (isNamed || memory > bestMemory))
                    {
                        if (best != IntPtr.Zero) Method<ReleaseFn>(best, 2)(best);
                        best = adapter; bestMemory = memory; named = isNamed;
                    }
                    else Method<ReleaseFn>(adapter, 2)(adapter);
                }
                if (best == IntPtr.Zero) return;
                int hr = Method<QueryInterfaceFn>(best, 0)(best, ref Adapter3Id, out IntPtr adapter3);
                Method<ReleaseFn>(best, 2)(best);
                if (hr < 0 || adapter3 == IntPtr.Zero) return;
                _adapter = adapter3; // kept for the session
                _query = Method<QueryVideoMemoryInfoFn>(adapter3, 14);
            }
            catch (Exception e)
            {
                Plugin.Log.LogInfo("Windows' video memory budget isn't available (" + e.GetType().Name + "); shadow maps keep to a fifth of the card.");
                _query = null;
            }
            finally
            {
                if (desc != IntPtr.Zero) Marshal.FreeHGlobal(desc);
                if (factory != IntPtr.Zero) Method<ReleaseFn>(factory, 2)(factory);
            }
        }
    }
}
