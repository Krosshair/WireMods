using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace WiresShakeItUp
{
    // Opt-in wide lens: a wider field of view with barrel distortion, which
    // magnifies the centre a little and keeps the edges where they were.
    // Worked out when a setting changes, not while playing.
    internal static class WideLens
    {
        // Degrees on top of Valheim's field of view, 0 while Wide Lens is off.
        internal static float ExtraFov;

        internal static bool Apply()
        {
            bool on = ModConfig.WideLensEnabled.Value && LensEffect.Ready;
            ExtraFov = on ? ModConfig.WideLensFov.Value : 0f;
            if (on) LensEffect.SetBarrel(ModConfig.WideLensBarrel.Value);
            return on;
        }
    }

    // Bends the finished picture. Only enabled while Wide Lens is on.
    internal sealed class WideLensEffect : MonoBehaviour
    {
        private void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            LensEffect.Bend(src, dst);
        }
    }

    // Valheim writes its field of view to both cameras every frame. This adds the extra degrees to
    // the number it writes, so the cameras are still set once.
    [HarmonyPatch(typeof(GameCamera), "UpdateCamera")]
    internal static class WideLensFovPatch
    {
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var fov = AccessTools.Field(typeof(GameCamera), "m_fov");
            var set = AccessTools.PropertySetter(typeof(Camera), nameof(Camera.fieldOfView));
            var code = new List<CodeInstruction>(instructions);
            int found = 0;
            for (int i = code.Count - 1; i > 0; i--)
            {
                if (!code[i].Calls(set) || !code[i - 1].LoadsField(fov)) continue;
                code.InsertRange(i, new[]
                {
                    new CodeInstruction(OpCodes.Ldsfld, AccessTools.Field(typeof(WideLens), nameof(WideLens.ExtraFov))),
                    new CodeInstruction(OpCodes.Add)
                });
                found++;
            }
            if (found != 2)
                Plugin.Log.LogWarning("Valheim's camera has changed, Wide Lens may not widen the view.");
            return code;
        }
    }
}
