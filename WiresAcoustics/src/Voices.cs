using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace WiresAcoustics
{
    // How many sounds play at once. As Valheim ships it Unity mixes 32 and silences the rest.
    // Raising that to Unity's own top of 255 isn't enough by itself: Valheim's sounds are Vorbis,
    // decoded as they play, and the engine only sets up 32 decoders. So on Windows the one call
    // where the engine hands FMOD its settings passes through here and gets 255 decoders too.
    internal static class Voices
    {
        private const int Most = 255;

        // UnityPlayer.dll of Unity 6000.0.75f1 (Valheim): the call to FMOD's setAdvancedSettings
        // at audio start-up and the function it calls. Any other bytes there: leave it alone.
        private const int Site = 0xBEAD60, Target = 0x179B9B0, Distance = 8;
        private static readonly byte[] SiteBytes = { 0x11, 0x45, 0x54, 0x0F, 0x11, 0x45, 0x64, 0xE8, 0x44, 0x0C, 0xBB, 0x00, 0x8B, 0x96, 0xB4, 0x01 };
        private static readonly byte[] TargetBytes = { 0x40, 0x53, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x8B, 0xDA };
        // FMOD_ADVANCEDSETTINGS: its size comes first, maxVorbisCodecs is at 0x14.
        private const int SettingsSize = 128, VorbisCodecs = 0x14;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Advanced(IntPtr system, IntPtr settings);
        private static Advanced s_fmod, s_ours; // ours is held here so it isn't collected
        private static IntPtr s_call, s_thunk;
        private static bool s_decoders;

        [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32")] private static extern IntPtr VirtualAlloc(IntPtr at, IntPtr size, uint type, uint protect);
        [DllImport("kernel32")] private static extern bool VirtualFree(IntPtr at, IntPtr size, uint type);
        [DllImport("kernel32")] private static extern bool VirtualProtect(IntPtr at, IntPtr size, uint protect, out uint old);
        [DllImport("kernel32")] private static extern bool FlushInstructionCache(IntPtr process, IntPtr at, IntPtr size);
        [DllImport("kernel32")] private static extern IntPtr GetCurrentProcess();

        // Once, before the game has played anything: a reset stops whatever is playing.
        internal static void Raise()
        {
            try { Hook(); }
            catch (Exception e) { Plugin.Log.LogWarning("Couldn't add sound decoders: " + e.Message); }
            AudioConfiguration c = AudioSettings.GetConfiguration();
            c.numRealVoices = Most;
            if (!AudioSettings.Reset(c)) Plugin.Log.LogWarning("Couldn't raise the sound limit");
            Plugin.Log.LogInfo("Sounds at once: " + AudioSettings.GetConfiguration().numRealVoices
                + (s_decoders ? "" : " (compressed sounds: 32)"));
        }

        private static void Hook()
        {
            if (s_call != IntPtr.Zero || IntPtr.Size != 8 || Application.platform != RuntimePlatform.WindowsPlayer) return;
            IntPtr engine = GetModuleHandleW("UnityPlayer.dll");
            if (engine == IntPtr.Zero) return;
            // The image's size from its header, so neither address is read past the end.
            int size = Marshal.ReadInt32(engine, Marshal.ReadInt32(engine, 0x3C) + 0x50);
            if (size < Target + TargetBytes.Length || !Matches(engine + Site, SiteBytes) || !Matches(engine + Target, TargetBytes)) return;

            // A call reaches 2 GB either way: a stepping stone near the engine leads on to us.
            IntPtr page = IntPtr.Zero;
            for (long at = (engine.ToInt64() & ~0xFFFFL) - 0x10000; page == IntPtr.Zero && at > engine.ToInt64() - 0x70000000L; at -= 0x10000)
                page = VirtualAlloc((IntPtr)at, (IntPtr)4096, 0x3000, 0x04);
            if (page == IntPtr.Zero) return;
            s_fmod = (Advanced)Marshal.GetDelegateForFunctionPointer(engine + Target, typeof(Advanced));
            s_ours = Settings;
            Marshal.Copy(new byte[] { 0xFF, 0x25, 0, 0, 0, 0 }, 0, page, 6); // jmp [next 8 bytes]
            Marshal.WriteInt64(page, 6, Marshal.GetFunctionPointerForDelegate(s_ours).ToInt64());
            IntPtr call = engine + Site + Distance;
            long distance = page.ToInt64() - (call.ToInt64() + 4);
            if (!VirtualProtect(page, (IntPtr)4096, 0x20, out _) || !Write(call, (int)distance))
            {
                VirtualFree(page, IntPtr.Zero, 0x8000);
                return;
            }
            s_thunk = page;
            s_call = call;
        }

        private static int Settings(IntPtr system, IntPtr settings)
        {
            if (settings == IntPtr.Zero || Marshal.ReadInt32(settings) != SettingsSize) return s_fmod(system, settings);
            int was = Marshal.ReadInt32(settings, VorbisCodecs);
            Marshal.WriteInt32(settings, VorbisCodecs, Math.Max(was, Most));
            int result = s_fmod(system, settings);
            Marshal.WriteInt32(settings, VorbisCodecs, was);
            s_decoders = result == 0;
            return s_decoders ? result : s_fmod(system, settings);
        }

        // Stays in place while the mod is loaded, so an audio restart (another output device)
        // gets the decoders again.
        internal static void Restore()
        {
            if (s_call == IntPtr.Zero || !Write(s_call, BitConverter.ToInt32(SiteBytes, Distance))) return;
            VirtualFree(s_thunk, IntPtr.Zero, 0x8000);
            s_call = s_thunk = IntPtr.Zero;
        }

        private static bool Matches(IntPtr at, byte[] expected)
        {
            for (int i = 0; i < expected.Length; i++)
                if (Marshal.ReadByte(at, i) != expected[i]) return false;
            return true;
        }

        private static bool Write(IntPtr at, int value)
        {
            if (!VirtualProtect(at, (IntPtr)4, 0x40, out uint old)) return false;
            Marshal.WriteInt32(at, value);
            FlushInstructionCache(GetCurrentProcess(), at, (IntPtr)4);
            VirtualProtect(at, (IntPtr)4, old, out _);
            return true;
        }
    }
}
