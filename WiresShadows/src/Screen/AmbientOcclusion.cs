using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using AmplifyOcclusion;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // The game's ambient occlusion (Amplify Occlusion, GTAO) coloured by the surface it lands on:
    // GTAO multi-bounce (see WireAOApply.shader). Amplify's apply shader is swapped for ours,
    // which is the same with that one step added; everything else (method, reach, strength,
    // tint) stays the game's. Swapped when Amplify makes its materials and when the mod is
    // switched on or off. Per frame only two values added to what Amplify records anyway.
    internal static class AmbientOcclusion
    {
        internal static Shader BounceShader;
        // the mod's AO: Enabled and its own setting (to compare it alone)
        private static bool On => Plugin.UseShader.Value && (Plugin.ModAO == null || Plugin.ModAO.Value);
        private static Shader s_vanillaApply;
        private static readonly FieldInfo ApplyMat = AccessTools.Field(typeof(AmplifyOcclusionEffect), "m_applyOcclusionMat");

        internal static void Apply()
        {
            Shader.SetGlobalFloat("_WireMultiBounce", On ? 1f : 0f); // for GI, which takes the occlusion in itself (WireSkyApply)
            Material mat = ApplyMat != null ? ApplyMat.GetValue(null) as Material : null;
            if (mat == null || BounceShader == null || !BounceShader.isSupported) return;
            if (s_vanillaApply == null && mat.shader != BounceShader) s_vanillaApply = mat.shader;
            // Off with the mod (the benchmark's vanilla phase too): the game's own.
            Shader want = On || s_vanillaApply == null ? BounceShader : s_vanillaApply;
            if (mat.shader != want) mat.shader = want;
        }

        // With GI on, ambient occlusion only takes away ambient light (the deferred method), and its
        // GTAO keeps the highest horizon it finds (thickness 1) without a contrast curve (exponent 1).
        // Valheim's darkens the whole picture, cubed, which was made to go with its flat ambient.
        // Null puts Valheim's settings back.
        private static AmplifyOcclusionEffect s_changed;
        private static AmplifyOcclusionEffect.ApplicationMethod s_method;
        private static float s_power, s_farPower, s_thickness;

        internal static void ForGI(Camera camera)
        {
            // and the light shaders take the occlusion into each light (WireMicroShadow)
            Shader.SetGlobalFloat("_WireMicroShadow", camera != null ? 1f : 0f);
            if (s_changed != null)
            {
                s_changed.ApplyMethod = s_method;
                s_changed.PowerExponent = s_power;
                s_changed.FadeToPowerExponent = s_farPower;
                s_changed.Thickness = s_thickness;
                s_changed = null;
            }
            AmplifyOcclusionEffect ao = camera != null ? camera.GetComponent<AmplifyOcclusionEffect>() : null;
            if (ao == null) return;
            s_changed = ao;
            s_method = ao.ApplyMethod;
            s_power = ao.PowerExponent;
            s_farPower = ao.FadeToPowerExponent;
            s_thickness = ao.Thickness;
            ao.ApplyMethod = AmplifyOcclusionEffect.ApplicationMethod.Deferred;
            ao.PowerExponent = 1f;
            ao.FadeToPowerExponent = 1f;
            ao.Thickness = 1f;
        }

        // The same sample directions every frame. The game's AO rotates them each frame and lets its
        // temporal filter average the frames; grass and trees swaying in the wind write no motion, so the
        // filter throws their history away and the raw, differently rotated frames show: shimmer. Held at
        // 0, every frame samples alike: the filter still averages away the flicker of the half-resolution
        // AO on moving leaves, and where it throws history away the frame looks the same anyway.
        // Amplify sets them once per frame while it records its parameters; ours go in right after.
        private static readonly int DirectionsId = Shader.PropertyToID("_AO_TemporalDirections");
        private static readonly int OffsetsId = Shader.PropertyToID("_AO_TemporalOffsets");

        [HarmonyPatch(typeof(AmplifyOcclusionEffect), "UpdateGlobalShaderConstants_AmbientOcclusion")]
        private static class FixedDirections
        {
            private static void Postfix(CommandBuffer cb)
            {
                if (!On || cb == null) return;
                cb.SetGlobalFloat(DirectionsId, 0f);
                cb.SetGlobalFloat(OffsetsId, 0f);
            }
        }

        // With GI on the history is worked out at half size by a pass of the game's own occlusion shader.
        // Ours has that pass too (18), with its filter that leaves no trail behind what moves.
        private static readonly FieldInfo OcclusionMat = AccessTools.Field(typeof(AmplifyOcclusionEffect), "m_occlusionMat");

        private static bool OurHistory => On && BounceShader != null && ApplyMat.GetValue(null) is Material m && m && m.shader == BounceShader;
        private static Material HistoryMaterial() => (Material)(OurHistory ? ApplyMat : OcclusionMat).GetValue(null);
        private static int HistoryPass() => OurHistory ? 18 : 37;

        [HarmonyPatch(typeof(AmplifyOcclusionEffect), "commandBuffer_FillApplyDeferred")]
        private static class History
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
            {
                foreach (CodeInstruction i in code)
                {
                    string ours = i.LoadsField(OcclusionMat) ? nameof(HistoryMaterial) : i.LoadsConstant(37) ? nameof(HistoryPass) : null;
                    if (ours != null)
                    {
                        i.opcode = OpCodes.Call;
                        i.operand = AccessTools.Method(typeof(AmbientOcclusion), ours);
                    }
                    yield return i;
                }
            }
        }

        // Valheim's GTAO setting decides whether its effect runs. Colored GTAO and global illumination both need it, so it
        // runs for them whatever that setting says; with both off it's Valheim's choice again.
        private static bool s_theirs = true;
        private static bool Needed => Plugin.UseShader.Value && (Plugin.ModAO.Value || Plugin.ImprovedGI.Value);

        internal static void Follow()
        {
            AmplifyOcclusionEffect ao = CameraEffects.instance != null ? CameraEffects.instance.GetComponent<AmplifyOcclusionEffect>() : null;
            if (ao == null) return;
            bool on = s_theirs || Needed;
            if (on && !s_theirs)
            {
                // as Valheim sets it up at its highest
                ao.Downsample = true;
                ao.SampleCount = SampleCountLevel.Medium;
            }
            if (ao.enabled != on) ao.enabled = on;
        }

        [HarmonyPatch(typeof(CameraEffects), "SetSSAO")]
        private static class TheirSetting
        {
            private static void Postfix(int value) { s_theirs = value != 0; Follow(); }
        }

        // Amplify makes its materials as it's enabled.
        [HarmonyPatch(typeof(AmplifyOcclusionEffect), "OnEnable")]
        private static class OnAmplify
        {
            private static void Postfix() => Apply();
        }
    }
}
