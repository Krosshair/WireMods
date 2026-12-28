using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // The solid pieces' depth, drawn before their surfaces. Valheim's renderers are drawn nearest first,
    // batches can't be, so a wall behind a wall would be shaded and then covered. With the depth there
    // first each pixel is shaded once (WirePiece's WIREDEPTH pass). The same picture: a surface still shows
    // wherever it's the nearest, and the last of several in the same place still wins.
    internal static partial class Instancing
    {
        private static CommandBuffer s_depthCb;
        private static MaterialPropertyBlock s_depthProps;
        private static Camera s_depthCam;
        private static bool s_depthDirty = true;

        // Recorded only when the batches' layout changes; which copies are drawn is up to the card.
        private static void DepthFrame(Camera cam)
        {
            if (s_depthCam != cam)
            {
                DepthDetach();
                if (s_depthCb == null) { s_depthCb = new CommandBuffer { name = "Wire's Shadows piece depth" }; s_depthProps = new MaterialPropertyBlock(); }
                cam.AddCommandBuffer(CameraEvent.BeforeGBuffer, s_depthCb);
                s_depthCam = cam;
            }
            if (!s_depthDirty) return;
            s_depthDirty = false;
            s_depthCb.Clear();
            s_depthProps.Clear();
            s_depthProps.SetBuffer(ListId, s_listBuf);
            s_depthProps.SetBuffer(DrawArgsId, s_argsBuf);
            foreach (Group g in s_groupList)
            {
                if (!g.Screen) continue;
                Material draw = g.Rp.material;
                int pass = draw != null ? draw.FindPass("WIREDEPTH") : -1;
                if (pass < 0) continue;
                for (int k = 0; k < g.Batches.Count; k++)
                {
                    int command = g.FirstShown + k;
                    s_depthProps.SetInt(CommandId, command);
                    s_depthCb.DrawMeshInstancedIndirect(g.P.M, 0, draw, pass, s_argsBuf, command * 20, s_depthProps);
                }
            }
        }

        private static void DepthDetach()
        {
            if (s_depthCam != null && s_depthCb != null) s_depthCam.RemoveCommandBuffer(CameraEvent.BeforeGBuffer, s_depthCb);
            s_depthCam = null;
        }

        private static void DepthShutdown()
        {
            DepthDetach();
            s_depthCb?.Release();
            s_depthCb = null;
            s_depthDirty = true;
        }
    }
}
