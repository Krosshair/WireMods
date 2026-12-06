using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace WiresAcoustics
{
    // The Doppler effect: a sound coming toward you is higher, going away lower, by c / (c + v) with
    // v how fast the distance from your character's head to it is growing. The speed is worked out on
    // the worker threads with the directions (Directions.Job: smoothed, capped at 50 m/s, a teleport
    // skipped); the main thread only puts the factor on top of the pitch the game sets for the sound
    // each frame. Unity's own Doppler stays off for these sounds.
    internal static class Doppler
    {
        // The speed of sound for the mod: 350 m/s instead of air's 343, so the frame a new sound
        // waits for its wall check (Starts) is part of its travel time rather than on top of it.
        internal const float Speed = 350f;
        internal const float MaxSpeed = 50f, Jump = 2f;

        private static readonly AccessTools.FieldRef<ZSFX, float> BasePitch = AccessTools.FieldRefAccess<ZSFX, float>("m_basePitch");
        private static readonly AccessTools.FieldRef<ZSFX, float> PitchModifier = AccessTools.FieldRefAccess<ZSFX, float>("m_pitchModifier");
        private static readonly AccessTools.FieldRef<ZSFX, float> MistPitch = AccessTools.FieldRefAccess<ZSFX, float>("m_reverbPitchModifier");

        // Sounds outside the sound-effect system (a ship's wake and water, a shield's hum): nothing
        // sets their pitch every frame, so the shift goes on the pitch they had. If the game changes
        // it in between, that becomes the new base.
        internal static void ApplyOther(AcousticFilter f)
        {
            AudioSource src = f.Source;
            if (src == null || f.NativePitchDriven) return;
            float current = src.pitch;
            if (!f.OtherPitchKnown || Mathf.Abs(current - f.OtherWritten) > 1e-4f)
            {
                f.OtherBase = current;
                f.OtherPitchKnown = true;
            }
            float want = f.OtherBase * f.Doppler;
            if (Mathf.Abs(want - current) < 1e-4f) return;
            src.pitch = want;
            f.OtherWritten = want;
        }

        // A windmill ramps its previous pitch towards the current wind pitch.
        // Keep that ramp independent of the listener's Doppler shift.
        private static void RampMachinePitch(AudioSource src, float target, float delta)
        {
            AcousticFilter f = src.GetComponent<AcousticFilter>();
            if (f == null)
            {
                src.pitch = Mathf.MoveTowards(src.pitch, target, delta);
                return;
            }

            f.NativePitchDriven = true;
            float current = src.pitch;
            float basePitch = f.OtherPitchKnown ? f.OtherBase : current;
            basePitch = Mathf.MoveTowards(basePitch, target, delta);
            bool shift = Plugin.Enabled.Value && Plugin.RealDistance.Value && Plugin.DopplerOn.Value;
            float pitch = shift ? basePitch * f.Doppler : basePitch;
            f.OtherBase = basePitch;
            f.OtherWritten = pitch;
            f.OtherPitchKnown = shift;
            if (current != pitch) src.pitch = pitch;
        }

        [HarmonyPatch(typeof(Windmill), "UpdateAudio")]
        private static class MachineRamp
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = new List<CodeInstruction>(instructions);
                var getter = AccessTools.PropertyGetter(typeof(AudioSource), nameof(AudioSource.pitch));
                var setter = AccessTools.PropertySetter(typeof(AudioSource), nameof(AudioSource.pitch));
                var move = AccessTools.Method(typeof(Mathf), nameof(Mathf.MoveTowards),
                    new[] { typeof(float), typeof(float), typeof(float) });
                int get = -1, set = -1;
                for (int i = 0; i < code.Count; i++)
                {
                    if (code[i].Calls(getter)) { if (get >= 0) return code; get = i; }
                    if (code[i].Calls(setter)) { if (set >= 0) return code; set = i; }
                }
                if (get < 1 || set <= get || code[get - 1].opcode != OpCodes.Dup ||
                    !code[set - 1].Calls(move)) return code;
                // The native stack is src, src.pitch, target, delta -> src.pitch = MoveTowards(...).
                // Leave src, target, delta and perform the ramp and final write together.
                int[] changed = { get - 1, get, set - 1, set };
                foreach (int i in changed)
                    if (code[i].labels.Count != 0 || code[i].blocks.Count != 0) return code;
                foreach (int i in new[] { get - 1, get, set - 1 })
                {
                    code[i].opcode = OpCodes.Nop;
                    code[i].operand = null;
                }
                code[set].opcode = OpCodes.Call;
                code[set].operand = AccessTools.Method(typeof(Doppler), nameof(RampMachinePitch));
                return code;
            }
        }

        internal static void Forget(AcousticFilter f)
        {
            if (f.DopplerCacheId != 0) Apply.Forget(f);
        }

        // Apply the shift at Valheim's pitch write, not after it has sent the
        // unshifted pitch to the mixer.
        [HarmonyPatch(typeof(ZSFX), nameof(ZSFX.CustomUpdate))]
        private static class Apply
        {
            // Each sound's filter looked up once; a sound with no shift leaves before any engine call.
            private static readonly System.Collections.Generic.Dictionary<int, AcousticFilter> Filters =
                new System.Collections.Generic.Dictionary<int, AcousticFilter>(256);

            private static bool s_replaced;

            internal static void Forget(AcousticFilter f)
            {
                int id = f.DopplerCacheId;
                if (Filters.TryGetValue(id, out AcousticFilter old) && ReferenceEquals(old, f))
                    Filters.Remove(id);
                f.DopplerCacheId = 0;
            }

            private static AcousticFilter Filter(ZSFX z)
            {
                int id = z.GetInstanceID();
                if (!Filters.TryGetValue(id, out AcousticFilter f) || f == null)
                {
                    f = z.GetComponent<AcousticFilter>();
                    if (f == null) return null;
                    Filters[id] = f;
                    f.DopplerCacheId = id;
                }
                return f;
            }

            private static void WritePitch(AudioSource src, float pitch, ZSFX z)
            {
                AcousticFilter f = Filter(z);
                if (f != null && Mathf.Abs(f.Doppler - 1f) >= 1e-3f)
                    pitch *= f.Doppler;
                src.pitch = pitch;
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = new List<CodeInstruction>(instructions);
                var setter = AccessTools.PropertySetter(typeof(AudioSource), nameof(AudioSource.pitch));
                int at = -1;
                for (int i = 0; i < code.Count; i++)
                {
                    if (!code[i].Calls(setter)) continue;
                    if (at >= 0) { s_replaced = false; return code; }
                    at = i;
                }
                s_replaced = false;
                if (at < 0 || code[at].blocks.Count != 0) return code;
                var load = new CodeInstruction(OpCodes.Ldarg_0);
                load.labels.AddRange(code[at].labels);
                code[at].labels.Clear();
                code[at].opcode = OpCodes.Call;
                code[at].operand = AccessTools.Method(typeof(Apply), nameof(WritePitch));
                code.Insert(at, load);
                s_replaced = true;
                return code;
            }

            // Keep the old path if the game's setter is changed by another version.
            private static void Postfix(ZSFX __instance, AudioSource ___m_audioSource)
            {
                if (s_replaced) return;
                AcousticFilter f = Filter(__instance);
                if (f == null || Mathf.Abs(f.Doppler - 1f) < 1e-3f) return;
                AudioSource src = ___m_audioSource;
                if (src == null || !src.isPlaying) return;
                float p = BasePitch(__instance) * PitchModifier(__instance);
                p -= p * MistPitch(__instance);
                src.pitch = p * f.Doppler;
            }
        }
    }
}
