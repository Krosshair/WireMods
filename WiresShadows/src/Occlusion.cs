using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Batched pieces that can't show on screen at all (the furniture upstairs while you're in the
    // basement, the inside of a house from outside) aren't drawn. This builds a depth pyramid of what
    // was on screen (WireOcclusion.compute) every other frame, and the batches' cull tests each piece's
    // box against it in the same frame it draws (Instancing.Cull), widened by how far the camera moved
    // since. Pieces that aren't batched (item stands, portals) are always drawn. What could open a view
    // the pyramid doesn't know about yet turns it off until it's drawn again:
    // - things that move: characters, ships and carts never count as hiding anything.
    // - a door opening or closing (until it has stopped), a piece in view removed, a piece's look
    //   changing (wear).
    internal static class Occlusion
    {
        internal static ComputeShader Compute;
        internal static Shader MaskShader;

        private static bool Wanted =>
            Plugin.OcclusionCulling != null && Plugin.OcclusionCulling.Value && Plugin.UseShader.Value &&
            Compute != null && MaskShader != null && MaskShader.isSupported && SystemInfo.supportsComputeShaders;

        // The pyramid is a quarter of the screen's size and drawn every other frame (picked).
        private const int BuildEvery = 2;

        private static bool s_active;
        private static Camera s_cam;
        private static CommandBuffer s_cb;
        private static Material s_mask;
        private static RenderTexture[] s_levels;
        private static RenderTexture s_hiz;
        private static int s_w, s_h, s_kReduce, s_kDirect = -1;
        private static bool s_direct;
        // A format can support UAV writes without supporting typed UAV reads.
        // Confirm the actual driver path asynchronously before using it.
        private static int s_directCheck;
        private static readonly int DirectSrcId = Shader.PropertyToID("_DirectSrc"), DirectDstId = Shader.PropertyToID("_DirectDst");
        private static readonly Plane[] s_planes = new Plane[6]; // the view, worked out only when a piece goes
        private static readonly int SrcId = Shader.PropertyToID("_Src"), DstId = Shader.PropertyToID("_Dst"), SizeId = Shader.PropertyToID("_Size");
        private static bool s_cbFull; // something recorded in s_cb
        private static int s_planesFrame = -1;
        private static int s_resetFrame;

        // The pyramid the batches' cull tests against (Instancing.Cull): the one last drawn, and the camera
        // it was drawn with. Recorded in a frame, drawn at that frame's end.
        internal struct Pyramid { internal int Frame, W, H, Levels; internal Matrix4x4 VP; internal Vector4 ZB; internal Vector2 Focal; internal Vector3 Cam; }
        private static Pyramid s_recorded, s_built;

        // The latest pyramid that's drawn and still good: nothing taken away or opened since (a piece gone, a door).
        internal static bool Latest(out Pyramid p, out Texture hiz)
        {
            if (s_recorded.Frame > s_built.Frame && s_recorded.Frame < Time.frameCount) s_built = s_recorded;
            p = s_built; hiz = s_hiz;
            return s_active && s_hiz != null && p.Frame > 0 && p.Frame >= s_resetFrame && s_doors.Count == 0;
        }

        private static readonly List<Door> s_doors = new List<Door>();
        private static readonly AccessTools.FieldRef<Door, Animator> DoorAnimator = AccessTools.FieldRefAccess<Door, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<Door, ZNetView> DoorView = AccessTools.FieldRefAccess<Door, ZNetView>("m_nview");
        private static readonly System.Reflection.FieldInfo AllVagons = AccessTools.Field(typeof(Vagon), "m_instances");

        private static readonly Dictionary<Component, Mover[]> s_movers = new Dictionary<Component, Mover[]>();
        private struct Mover { internal Renderer R; internal int Subs; } // its material count, read with the lookup
        private static readonly Dictionary<Component, int> s_moverFrame = new Dictionary<Component, int>();
        private static readonly List<Component> s_moverScratch = new List<Component>(64), s_goneMovers = new List<Component>();
        private static readonly List<Renderer> s_moverRenderers = new List<Renderer>(32);
        private static readonly List<Material> s_moverMaterials = new List<Material>(8);

        // ---- Each frame (ShadowCache.RunFrame, main camera, before it's culled) ----
        internal static void Frame(Camera cam)
        {
            if (!Wanted || !Instancing.Active) { if (s_active) Disable(); return; }
            if (!s_active) Enable();
            if (s_cam != cam) Attach(cam);

            // a door still swinging: no pyramid is used until it's done
            if (s_doors.Count > 0)
            {
                for (int i = s_doors.Count - 1; i >= 0; i--)
                {
                    Door d = s_doors[i];
                    Animator a = d != null ? DoorAnimator(d) : null;
                    if (a == null || (!a.IsInTransition(0) && a.GetCurrentAnimatorStateInfo(0).normalizedTime >= 1f))
                        s_doors.RemoveAt(i);
                }
                if (s_doors.Count > 0) Reset();
            }

            Record(cam);
        }

        // Pyramids recorded before now aren't used.
        private static void Reset() => s_resetFrame = Time.frameCount + 1;

        // ---- The GPU side ----
        private static void Enable()
        {
            s_active = true;
            s_kReduce = Compute.FindKernel("Reduce");
            s_kDirect = Compute.HasKernel("ReduceDirect") ? Compute.FindKernel("ReduceDirect") : -1;

            s_mask = new Material(MaskShader) { hideFlags = HideFlags.HideAndDontSave };
            s_mask.SetFloat("_WireFar", SystemInfo.usesReversedZBuffer ? 0f : 1f);
            s_mask.SetFloat("_WireReversed", SystemInfo.usesReversedZBuffer ? 1f : 0f);
            Compute.SetFloat("_Reversed", SystemInfo.usesReversedZBuffer ? 1f : 0f);
            CheckDirect();
            s_cb = new CommandBuffer { name = "Wire's Shadows occlusion" };
            Reset();
        }

        private static void CheckDirect()
        {
            if (s_directCheck != 0 || s_kDirect < 0 || !SystemInfo.supportsAsyncGPUReadback ||
                !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.RGFloat)) return;
            s_directCheck = 1;
            RenderTexture probe = null;
            Texture2D input = null;
            try
            {
                var desc = new RenderTextureDescriptor(4, 4, RenderTextureFormat.RGFloat, 0)
                    { useMipMap = true, autoGenerateMips = false, mipCount = 3, enableRandomWrite = true };
                probe = new RenderTexture(desc);
                if (!probe.Create()) throw new System.InvalidOperationException();
                input = new Texture2D(4, 4, TextureFormat.RGFloat, false, true);
                var pixels = new Color[16];
                for (int i = 0; i < pixels.Length; i++)
                {
                    float v = (i + 1) / 32f;
                    pixels[i] = new Color(v, v, 0, 1);
                }
                input.SetPixels(pixels); input.Apply();
                using (var cb = new CommandBuffer())
                {
                    cb.CopyTexture(input, 0, 0, probe, 0, 0);
                    for (int m = 1; m < 3; m++)
                    {
                        cb.SetComputeTextureParam(Compute, s_kDirect, DirectSrcId, probe, m - 1);
                        cb.SetComputeTextureParam(Compute, s_kDirect, DirectDstId, probe, m);
                        cb.SetComputeIntParams(Compute, SizeId, 4 >> (m - 1), 4 >> (m - 1), 4 >> m, 4 >> m);
                        cb.DispatchCompute(Compute, s_kDirect, 1, 1, 1);
                    }
                    Graphics.ExecuteCommandBuffer(cb);
                }
                RenderTexture target = probe;
                Texture2D tex = input;
                AsyncGPUReadback.Request(target, 2, request =>
                {
                    s_directCheck = 3;
                    if (!request.hasError)
                    {
                        var data = request.GetData<float>();
                        float x = SystemInfo.usesReversedZBuffer ? 1f / 32 : 16f / 32;
                        float y = SystemInfo.usesReversedZBuffer ? 16f / 32 : 1f / 32;
                        if (data.Length == 2 && data[0] == x && data[1] == y) s_directCheck = 2;
                    }
                    target.Release(); Object.Destroy(target); Object.Destroy(tex);
                });
            }
            catch
            {
                s_directCheck = 3;
                if (probe != null) { probe.Release(); Object.Destroy(probe); }
                if (input != null) Object.Destroy(input);
            }
        }

        private static void Attach(Camera cam)
        {
            if (s_cam != null) s_cam.RemoveCommandBuffer(CameraEvent.AfterEverything, s_cb);
            s_cam = cam;
            cam.AddCommandBuffer(CameraEvent.AfterEverything, s_cb);
            Reset();
        }

        internal static void Disable()
        {
            if (!s_active) return;
            s_active = false;
            if (s_cam != null && s_cb != null) s_cam.RemoveCommandBuffer(CameraEvent.AfterEverything, s_cb);
            s_cam = null;
            s_cb?.Release(); s_cb = null;
            ReleaseTargets();
            if (s_mask != null) Object.Destroy(s_mask);
            s_mask = null;
            s_doors.Clear(); s_movers.Clear(); s_moverFrame.Clear();
        }

        private static void ReleaseTargets()
        {
            if (s_levels != null) foreach (RenderTexture rt in s_levels) if (rt != null) { rt.Release(); Object.Destroy(rt); }
            s_levels = null;
            if (s_hiz != null) { s_hiz.Release(); Object.Destroy(s_hiz); }
            s_hiz = null;
        }

        private static void EnsureTargets(int w, int h)
        {
            bool direct = s_kDirect >= 0 && s_directCheck == 2;
            if (s_hiz != null && s_w == w && s_h == h && s_direct == direct) return;
            s_direct = direct;
            ReleaseTargets();
            s_w = w; s_h = h;
            s_recorded.Frame = s_built.Frame = 0; // new textures, nothing drawn in them yet
            int levels = 1;
            while ((Mathf.Max(w, h) >> levels) > 0) levels++;
            s_levels = direct ? null : new RenderTexture[levels];
            for (int m = 0; !direct && m < levels; m++)
            {
                s_levels[m] = new RenderTexture(Mathf.Max(1, w >> m), Mathf.Max(1, h >> m), 0, RenderTextureFormat.RGFloat)
                { enableRandomWrite = true, filterMode = FilterMode.Point, name = "Wire occlusion " + m };
                s_levels[m].Create();
            }
            var desc = new RenderTextureDescriptor(w, h, RenderTextureFormat.RGFloat, 0)
            { useMipMap = true, autoGenerateMips = false, mipCount = levels, enableRandomWrite = direct };
            s_hiz = new RenderTexture(desc) { filterMode = FilterMode.Point, name = "Wire occlusion pyramid" };
            s_hiz.Create();
        }

        private static void Record(Camera cam)
        {
            CommandBuffer cb = s_cb;
            if (s_doors.Count!=0 || Time.frameCount<s_resetFrame || Time.frameCount % BuildEvery != 0 || cam.pixelWidth <= 0 || cam.pixelHeight <= 0)
            {
                if (s_cbFull) { cb.Clear(); s_cbFull = false; } // runs empty in between
                return;
            }
            cb.Clear();
            s_cbFull = true;
            int w = Mathf.Max(1, (cam.pixelWidth + 3) / 4), h = Mathf.Max(1, (cam.pixelHeight + 3) / 4);
            EnsureTargets(w, h);
            // level 0: the depth, with the moving things painted out
            RenderTexture level0 = s_direct ? s_hiz : s_levels[0];
            GpuBench.Begin(cb,GpuBench.Scope.Mask);
            cb.Blit(BuiltinRenderTextureType.CameraTarget, level0, s_mask, 1);
            cb.SetRenderTarget(level0);
            cb.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
            DrawMovers(cb);
            GpuBench.End(cb,GpuBench.Scope.Mask);
            GpuBench.Begin(cb,GpuBench.Scope.Pyramid);
            // the rest of the pyramid
            int levels = s_hiz.mipmapCount;
            if (s_direct)
            {
                for (int m = 1; m < levels; m++)
                {
                    int sw = Mathf.Max(1, w >> (m - 1)), sh = Mathf.Max(1, h >> (m - 1));
                    int dw = Mathf.Max(1, w >> m), dh = Mathf.Max(1, h >> m);
                    cb.SetComputeTextureParam(Compute, s_kDirect, DirectSrcId, s_hiz, m - 1);
                    cb.SetComputeTextureParam(Compute, s_kDirect, DirectDstId, s_hiz, m);
                    cb.SetComputeIntParams(Compute, SizeId, sw, sh, dw, dh);
                    cb.DispatchCompute(Compute, s_kDirect, (dw + 7) / 8, (dh + 7) / 8, 1);
                }
            }
            else
            {
            for (int m = 1; m < s_levels.Length; m++)
            {
                RenderTexture src = s_levels[m - 1], dst = s_levels[m];
                cb.SetComputeTextureParam(Compute, s_kReduce, SrcId, src);
                cb.SetComputeTextureParam(Compute, s_kReduce, DstId, dst);
                cb.SetComputeIntParams(Compute, SizeId, src.width, src.height, dst.width, dst.height);
                cb.DispatchCompute(Compute, s_kReduce, (dst.width + 7) / 8, (dst.height + 7) / 8, 1);
            }
            for (int m = 0; m < s_levels.Length; m++)
                cb.CopyTexture(s_levels[m], 0, 0, s_hiz, 0, m);
            }
            GpuBench.End(cb,GpuBench.Scope.Pyramid);
            Matrix4x4 proj = cam.projectionMatrix;
            Matrix4x4 vp = GL.GetGPUProjectionMatrix(proj, false) * cam.worldToCameraMatrix;
            float near = cam.nearClipPlane, far = cam.farClipPlane;
            Vector4 zb = SystemInfo.usesReversedZBuffer
                ? new Vector4(-1f + far / near, 1f, (-1f + far / near) / far, 1f / far)
                : new Vector4(1f - far / near, far / near, (1f - far / near) / far, (far / near) / far);
            s_recorded = new Pyramid { Frame = Time.frameCount, W = w, H = h, Levels = levels, VP = vp, ZB = zb, Focal = new Vector2(proj[0, 0], proj[1, 1]), Cam = cam.transform.position };
        }
        // Characters, ships and carts on screen: their renderers, looked up again every second or so
        // (equipment changes).
        private static void DrawMovers(CommandBuffer cb)
        {
            s_moverScratch.Clear();
            foreach (Character c in Character.GetAllCharacters()) if (c != null) s_moverScratch.Add(c);
            foreach (IMonoUpdater u in Ship.Instances) if (u is Ship sh && sh != null) s_moverScratch.Add(sh);
            if (AllVagons?.GetValue(null) is List<Vagon> carts) foreach (Vagon v in carts) if (v != null) s_moverScratch.Add(v);
            int now = Time.frameCount;
            foreach (Component c in s_moverScratch)
            {
                if (!s_movers.TryGetValue(c, out Mover[] rs) || now - s_moverFrame[c] > 60)
                {
                    c.GetComponentsInChildren(false,s_moverRenderers);
                    int k=0;
                    foreach(Renderer r in s_moverRenderers)if(r is MeshRenderer || r is SkinnedMeshRenderer)k++;
                    if(rs==null || rs.Length!=k)rs=new Mover[k];
                    k=0;
                    foreach(Renderer r in s_moverRenderers)
                        if(r is MeshRenderer || r is SkinnedMeshRenderer)
                        {
                            r.GetSharedMaterials(s_moverMaterials);
                            rs[k++]=new Mover{R=r,Subs=s_moverMaterials.Count};
                        }
                    s_moverRenderers.Clear();s_moverMaterials.Clear();
                    s_movers[c] = rs;
                    s_moverFrame[c] = now + (c.GetInstanceID() & 15); // spread the lookups over frames
                }
                foreach (Mover mv in rs)
                {
                    Renderer r = mv.R;
                    if (r == null || !r.isVisible) continue;
                    for (int sub = 0; sub < mv.Subs; sub++)
                        cb.DrawRenderer(r, s_mask, sub, 0);
                }
            }
            if (s_movers.Count > s_moverScratch.Count * 2 + 64) // gone ones
            {
                s_goneMovers.Clear();
                foreach (Component c in s_movers.Keys) if (c == null) s_goneMovers.Add(c);
                foreach (Component c in s_goneMovers) { s_movers.Remove(c); s_moverFrame.Remove(c); }
                s_goneMovers.Clear();
            }
        }

        // ---- What tells it ----
        // a piece in view going away (broken, removed) can uncover what's behind it
        [HarmonyPatch(typeof(Piece), "OnDestroy")]
        private static class PieceGone
        {
            private static void Prefix(Piece __instance)
            {
                if (!s_active || s_resetFrame > Time.frameCount || s_cam == null) return;
                if (s_planesFrame != Time.frameCount) { GeometryUtility.CalculateFrustumPlanes(s_cam, s_planes); s_planesFrame = Time.frameCount; }
                foreach (MeshRenderer r in __instance.GetComponentsInChildren<MeshRenderer>())
                    if (r.enabled && GeometryUtility.TestPlanesAABB(s_planes, r.bounds)) { Reset(); return; }
            }
        }

        [HarmonyPatch(typeof(Door), "SetState")]
        private static class DoorMoves
        {
            private static void Prefix(Door __instance, int state)
            {
                if (!s_active) return;
                Animator a = DoorAnimator(__instance);
                ZNetView nv = DoorView(__instance);
                if (a == null || nv == null || !nv.IsValid() || a.GetInteger("state") == state) return;
                if (!s_doors.Contains(__instance)) s_doors.Add(__instance);
                Reset();
            }
        }

        [HarmonyPatch(typeof(WearNTear), "SetHealthVisual")]
        private static class WearChanges
        {
            private static void Prefix(WearNTear __instance, out int __state) => __state = Look(__instance);

            private static void Postfix(WearNTear __instance, bool triggerEffects, int __state)
            {
                if (!s_active) return;
                int after = Look(__instance);
                if (after != __state && !(triggerEffects && WearVisualCycle.Restored(__instance, __state, after))) Reset();
            }

            private static int Look(WearNTear w) =>
                (w.m_new != null && w.m_new.activeSelf ? 1 : 0) | (w.m_worn != null && w.m_worn.activeSelf ? 2 : 0) |
                (w.m_broken != null && w.m_broken.activeSelf ? 4 : 0);
        }
    }
}
