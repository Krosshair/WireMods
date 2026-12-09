using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Contact shadows for the sun: short shadows its shadow map is too coarse for (stones on the
    // ground, plank edges, the foot of a post), traced along the depth buffer toward the sun by
    // Bend Studio's screen-space shadows (WireContactShadows.compute, Apache 2.0). Laid over the
    // sun's own screen-space shadow mask right after Unity makes it (LightEvent.AfterScreenspaceMask),
    // so only direct sunlight is darkened. GPU work only; on the CPU, the handful of dispatches is
    // rebuilt each frame for where the sun is on screen (BuildDispatchList, ported below).
    // Idea from ValheimVisuals (Ivvty), which ports the same code.
    internal static class ContactShadows
    {
        internal static ComputeShader Compute;
        internal static Shader ApplyShader;

        private const int WaveSize = 64;
        private static Material s_apply;
        private static CommandBuffer s_cb, s_wipe;
        private static Light s_sun;
        private static Camera s_wiped;
        private static RenderTexture s_rt;
        // the trace, for each length it can reach: samples, and the kernel that reads that far
        private static readonly int[] Reach = { 60, 124, 188 };
        private static readonly string[] Names = { "CSMain", "CSMid", "CSLong" };
        private static readonly int[] s_trace = new int[3];
        private static bool s_on;

        private static readonly int DepthId = Shader.PropertyToID("_WireContactDepth"), OutId = Shader.PropertyToID("_WireContactOut"),
            LightId = Shader.PropertyToID("_WireContactLight"), WaveId = Shader.PropertyToID("_WireContactWave"),
            DepthValuesId = Shader.PropertyToID("_WireContactDepthValues"), NormalId = Shader.PropertyToID("_WireContactNormal"),
            SunId = Shader.PropertyToID("_WireContactSun"), EyeId = Shader.PropertyToID("_WireContactEye"),
            LengthId = Shader.PropertyToID("_WireContactLength"), Ray0Id = Shader.PropertyToID("_WireContactRay0"),
            RayXId = Shader.PropertyToID("_WireContactRayX"), RayYId = Shader.PropertyToID("_WireContactRayY"),
            MaskId = Shader.PropertyToID("_WireContactMask"), FloorId = Shader.PropertyToID("_WireContactFloor");
        private static readonly int SunStrengthId = Shader.PropertyToID("_WireSunShadowStrength");
        private static readonly int[] Wave = new int[4];

        private static bool Wanted =>
            Plugin.ContactShadowsOn != null && Plugin.ContactShadowsOn.Value && Plugin.UseShader.Value &&
            Compute != null && ApplyShader != null && ApplyShader.isSupported && SystemInfo.supportsComputeShaders;

        // Setting changed, or the mod started: follow each frame only while it's on.
        internal static void Apply()
        {
            if (Wanted == s_on) return;
            s_on = Wanted;
            if (s_on)
            {
                if (s_apply == null) s_apply = new Material(ApplyShader) { hideFlags = HideFlags.HideAndDontSave };
                // a bundle whose shader didn't compile has no kernels: stay off rather than throw
                bool ok = true;
                foreach (string name in Names) ok = ok && Compute.HasKernel(name);
                if (!ok) { s_on = false; Plugin.Log.LogWarning("Contact shadows: shader not available, staying off."); return; }
                for (int i = 0; i < Names.Length; i++) { s_trace[i] = Compute.FindKernel(Names[i]); ok = ok && Compute.IsSupported(s_trace[i]); }
                if (!ok) { s_on = false; Plugin.Log.LogWarning("Contact shadows: shader not supported here, staying off."); return; }
                Camera.onPreRender += Frame;
            }
            else
            {
                Camera.onPreRender -= Frame;
                Detach();
                if (s_rt != null) { s_rt.Release(); Object.Destroy(s_rt); s_rt = null; }
            }
        }

        private static void Detach()
        {
            if (s_sun != null && s_cb != null) s_sun.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, s_cb);
            s_sun = null;
            if (s_wiped != null) s_wiped.RemoveCommandBuffer(CameraEvent.BeforeLighting, s_wipe);
            s_wiped = null;
        }

        private static void Frame(Camera cam)
        {
            Camera main = Utils.GetMainCamera();
            if (cam != main) return;
            Light sun = EnvMan.instance != null ? EnvMan.instance.m_dirLight : null;
            // not while the benchmark measures vanilla (Plugin.CachedShadows off)
            if (!Plugin.CachedShadows || sun == null || !sun.isActiveAndEnabled || sun.shadows == LightShadows.None || cam.actualRenderingPath != RenderingPath.DeferredShading)
            {
                Detach();
                return;
            }
            if (s_cb == null) s_cb = new CommandBuffer { name = "Wire's Shadows: contact shadows" };
            if (sun != s_sun)
            {
                Detach();
                s_sun = sun;
                sun.AddCommandBuffer(LightEvent.AfterScreenspaceMask, s_cb);
            }

            int w = cam.pixelWidth, h = cam.pixelHeight;
            if (s_rt == null || s_rt.width != w || s_rt.height != h)
            {
                if (s_rt != null) { s_rt.Release(); Object.Destroy(s_rt); }
                s_rt = new RenderTexture(w, h, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
                { name = "Wire contact shadows", enableRandomWrite = true, filterMode = FilterMode.Point };
                s_rt.Create();
                // Every pixel lit before the trace, so none keeps last frame's value. A plain clear costs far
                // less than a compute pass, but switches targets, so it sits on the camera ahead of the lights.
                if (s_wipe == null) s_wipe = new CommandBuffer { name = "Wire's Shadows: clear contact shadows" };
                s_wipe.Clear();
                s_wipe.SetRenderTarget(s_rt);
                s_wipe.ClearRenderTarget(false, true, Color.white);
            }
            if (cam != s_wiped)
            {
                if (s_wiped != null) s_wiped.RemoveCommandBuffer(CameraEvent.BeforeLighting, s_wipe);
                s_wiped = cam;
                cam.AddCommandBuffer(CameraEvent.BeforeLighting, s_wipe);
            }

            // Where the sun is on screen: the direction toward it through the view and the projection
            // the depth buffer was drawn with (Bend's inLightProjection, a direction so w = 0), as
            // Unity draws into a texture (flipped on Direct3D). Checked in game: shadows fall the right way.
            Vector3 toSun = -sun.transform.forward;
            Matrix4x4 vp = GL.GetGPUProjectionMatrix(cam.projectionMatrix, true) * cam.worldToCameraMatrix;
            Vector4 lp = vp * new Vector4(toSun.x, toSun.y, toSun.z, 0f);
            bool reversed = SystemInfo.usesReversedZBuffer;

            // A shadow is as long as its caster is tall with the light 45 degrees up, and longer the lower
            // it is (the cotangent of its height): the trace follows, from its usual 60 samples up to 188
            // (45 degrees and 188 are picked). The shortest kernel that reads that far does it.
            float up = Mathf.Max(toSun.y, .01f);
            float length = Mathf.Clamp(Reach[0] * Mathf.Sqrt(Mathf.Max(0f, 1f - up * up)) / up, Reach[0], Reach[Reach.Length - 1]);
            int which = 0;
            while (Reach[which] < length) which++;
            int trace = s_trace[which];

            s_cb.Clear();
            GpuBench.BeginRetained(s_cb,GpuBench.Scope.Contact);
            Wave[0] = 0; Wave[1] = 0; Wave[2] = w; Wave[3] = h;

            s_cb.SetComputeFloatParam(Compute, LengthId, length);
            s_cb.SetComputeTextureParam(Compute, trace, DepthId, BuiltinRenderTextureType.ResolvedDepth);
            s_cb.SetComputeTextureParam(Compute, trace, OutId, s_rt);
            s_cb.SetComputeVectorParam(Compute, DepthValuesId, new Vector4(reversed ? 0f : 1f, reversed ? 1f : 0f, 0f, 0f));
            // for skipping what the sun can't shadow: its direction, the game's sun shadow distance, raw depth to eye depth
            s_cb.SetComputeTextureParam(Compute, trace, NormalId, BuiltinRenderTextureType.GBuffer2);
            s_cb.SetComputeVectorParam(Compute, SunId, new Vector4(toSun.x, toSun.y, toSun.z, QualitySettings.shadowDistance));
            float near = cam.nearClipPlane, far = cam.farClipPlane;
            float zx = reversed ? -1f + far / near : 1f - far / near, zy = reversed ? 1f : far / near;
            s_cb.SetComputeVectorParam(Compute, EyeId, new Vector4(zx / far, zy / far, 0f, 0f));
            // each pixel's view ray, for lifting the ray's start off its surface (StartDepth). Rows run
            // up the view, as the sun's position above is worked out (BuildDispatches).
            Transform ct = cam.transform;
            Matrix4x4 proj = cam.projectionMatrix;
            Vector3 across = ct.right * (2f / (proj.m00 * w)), down = ct.up * (2f / (proj.m11 * h));
            Vector3 ray0 = ct.forward + (across * (1f - w) + down * (1f - h)) * .5f;
            s_cb.SetComputeVectorParam(Compute, Ray0Id, ray0);
            s_cb.SetComputeVectorParam(Compute, RayXId, across);
            s_cb.SetComputeVectorParam(Compute, RayYId, down);
            // Where the sun's mask is in full shadow already, the apply below cannot darken it: it
            // writes lerp(1, contact, strength), never under 1 - strength, into 8 bits and keeps the
            // darker one. The active target here is that mask. .4: the lowest byte Direct3D may round it to.
            s_cb.SetComputeTextureParam(Compute, trace, MaskId, BuiltinRenderTextureType.CurrentActive);
            s_cb.SetComputeFloatParam(Compute, FloorId, (Mathf.Floor((1f - sun.shadowStrength) * 255f + .4f) + .25f) / 255f);
            BuildDispatches(lp, w, h);
            s_cb.SetComputeVectorParam(Compute, LightId, s_light);
            for (int i = 0; i < s_count; i++)
            {
                Wave[0] = s_offset[i * 2]; Wave[1] = s_offset[i * 2 + 1];
                s_cb.SetComputeIntParams(Compute, WaveId, Wave);
                s_cb.DispatchCompute(Compute, trace, s_waves[i * 3], s_waves[i * 3 + 1], s_waves[i * 3 + 2]);
            }
            s_apply.SetFloat(SunStrengthId, sun.shadowStrength); // as dark as the sun's own shadows, no darker
            s_cb.Blit(s_rt, BuiltinRenderTextureType.CurrentActive, s_apply);
            GpuBench.EndRetained(s_cb,GpuBench.Scope.Contact);
        }

        // ---- Bend's BuildDispatchList (bend_sss_cpu.h, Apache 2.0, Sony Interactive Entertainment 2023),
        // ported to C# as is: the dispatches needed to cover the screen, the light's pixel position. ----
        private static Vector4 s_light;
        private static readonly int[] s_waves = new int[8 * 3], s_offset = new int[8 * 2];
        private static int s_count;
        private static readonly int[] s_bb = new int[4], s_cur = new int[5], s_nxt = new int[5];

        private static void BuildDispatches(Vector4 lp, int width, int height)
        {
            s_count = 0;
            float xyW = lp.w, fpLimit = .000002f * WaveSize;
            if (xyW >= 0 && xyW < fpLimit) xyW = fpLimit;
            else if (xyW < 0 && xyW > -fpLimit) xyW = -fpLimit;
            s_light = new Vector4(
                (lp.x / xyW * .5f + .5f) * width,
                (lp.y / xyW * -.5f + .5f) * height,
                lp.w == 0 ? 0 : lp.z / lp.w,
                lp.w > 0 ? 1 : -1);

            int lx = (int)(s_light.x + .5f), ly = (int)(s_light.y + .5f);
            // the whole screen, inclusive
            int[] bb = s_bb, cur = s_cur, nxt = s_nxt; // cur, nxt: waves x,y,z, offset x,y
            bb[0] = 0 - lx; bb[1] = -(height - ly); bb[2] = width - lx; bb[3] = -(0 - ly);

            for (int q = 0; q < 4; q++)
            {
                bool vertical = q == 0 || q == 3;
                int b0 = Mathf.Max(0, (q & 1) != 0 ? bb[0] : -bb[2]) / WaveSize;
                int b1 = Mathf.Max(0, (q & 2) != 0 ? bb[1] : -bb[3]) / WaveSize;
                int b2 = Mathf.Max(0, ((q & 1) != 0 ? bb[2] : -bb[0]) + WaveSize * (vertical ? 1 : 2) - 1) / WaveSize;
                int b3 = Mathf.Max(0, ((q & 2) != 0 ? bb[3] : -bb[1]) + WaveSize * (vertical ? 2 : 1) - 1) / WaveSize;
                if (b2 - b0 <= 0 || b3 - b1 <= 0) continue;

                int biasX = (q == 2 || q == 3) ? 1 : 0, biasY = (q == 1 || q == 3) ? 1 : 0;
                cur[0] = WaveSize; cur[1] = b2 - b0; cur[2] = b3 - b1;
                cur[3] = ((q & 1) != 0 ? b0 : -b2) + biasX;
                cur[4] = ((q & 2) != 0 ? -b3 : b1) + biasY;
                bool keepCur = true, keepNxt = false;

                int axisDelta = +bb[0] - bb[1];
                if (q == 1) axisDelta = +bb[2] + bb[1];
                if (q == 2) axisDelta = -bb[0] - bb[3];
                if (q == 3) axisDelta = -bb[2] + bb[3];
                axisDelta = (axisDelta + WaveSize - 1) / WaveSize;

                if (axisDelta > 0)
                {
                    System.Array.Copy(cur, nxt, 5);
                    keepNxt = true;
                    if (q == 0) { nxt[2] = Mathf.Min(cur[2], axisDelta); cur[2] -= nxt[2]; nxt[4] = cur[4] + cur[2]; nxt[3]--; nxt[1]++; }
                    if (q == 1) { nxt[1] = Mathf.Min(cur[1], axisDelta); cur[1] -= nxt[1]; nxt[3] = cur[3] + cur[1]; nxt[2]++; }
                    if (q == 2) { nxt[1] = Mathf.Min(cur[1], axisDelta); cur[1] -= nxt[1]; cur[3] += nxt[1]; nxt[2]++; nxt[4]--; }
                    if (q == 3) { nxt[2] = Mathf.Min(cur[2], axisDelta); cur[2] -= nxt[2]; cur[4] += nxt[2]; nxt[1]++; }
                    if (nxt[1] <= 0 || nxt[2] <= 0) keepNxt = false;
                    if (cur[1] <= 0 || cur[2] <= 0) keepCur = false;
                }
                if (keepCur) Add(cur);
                if (keepNxt) Add(nxt);
            }
        }

        private static void Add(int[] d)
        {
            if (s_count >= 8) return;
            s_waves[s_count * 3] = d[0]; s_waves[s_count * 3 + 1] = d[1]; s_waves[s_count * 3 + 2] = d[2];
            s_offset[s_count * 2] = d[3] * WaveSize; s_offset[s_count * 2 + 1] = d[4] * WaveSize;
            s_count++;
        }
    }


    // Hands the sun's light pass what it needs to shade the land under Valheim's clouds
    // (WireCloudShadow.cginc): the cloud material's textures and values, and where the dome is.
    // The clouds drift by EnvMan's own _CloudOffset, which the shader reads directly.
    internal static class CloudShadows
    {
        private static bool s_on;
        private static Material s_material;
        private static Vector4 s_centre, s_radii, s_clear, s_rain, s_refract;

        private static readonly int CentreId = Shader.PropertyToID("_WireCloudCentre"), RadiiId = Shader.PropertyToID("_WireCloudRadii"),
            ClearId = Shader.PropertyToID("_WireCloudClear"), RainId = Shader.PropertyToID("_WireCloudRain"),
            RefractId = Shader.PropertyToID("_WireCloudRefract");

        private static bool Wanted => Plugin.CloudShadowsOn != null && Plugin.CloudShadowsOn.Value && Plugin.UseShader.Value;

        internal static void Apply()
        {
            if (Wanted == s_on) return;
            s_on = Wanted;
            if (s_on) Camera.onPreRender += Frame;
            else
            {
                Camera.onPreRender -= Frame;
                s_material = null;
                Off();
            }
        }

        private static void Off() => Set(CentreId, ref s_centre, Vector4.zero);

        private static void Set(int id, ref Vector4 sent, Vector4 now)
        {
            if (sent.x == now.x && sent.y == now.y && sent.z == now.z && sent.w == now.w) return;
            sent = now;
            Shader.SetGlobalVector(id, now);
        }

        private static void Frame(Camera cam)
        {
            if (cam != Utils.GetMainCamera()) return;
            MeshRenderer clouds = EnvMan.instance != null ? EnvMan.instance.m_clouds : null;
            // not while the benchmark measures vanilla (Plugin.CachedShadows off)
            if (!Plugin.CachedShadows || clouds == null || !clouds.enabled || !clouds.gameObject.activeInHierarchy) { Off(); return; }
            Material m = clouds.sharedMaterial; // the instance EnvMan writes the weather into
            MeshFilter filter = clouds.GetComponent<MeshFilter>();
            if (m == null || filter == null || filter.sharedMesh == null) { Off(); return; }
            if (m != s_material)
            {
                s_material = m;
                Shader.SetGlobalTexture("_WireCloudTex", m.GetTexture("_MainTex"));
                Shader.SetGlobalTexture("_WireCloudRainTex", m.GetTexture("_RainTex"));
                Shader.SetGlobalTexture("_WireCloudRefractTex", m.GetTexture("_RefractionNormal"));
            }
            // the mesh is half an ellipsoid: its bounds give the centre and both radii
            Transform t = clouds.transform;
            Bounds b = filter.sharedMesh.bounds;
            Vector3 at = t.position, scale = t.lossyScale;
            Set(RadiiId, ref s_radii, new Vector4(b.extents.x * scale.x, b.size.y * scale.y, 0f, 0f));
            Set(ClearId, ref s_clear, new Vector4(m.GetFloat("_UVScale"), m.GetFloat("_Opacity"), 0f, 0f));
            Set(RainId, ref s_rain, new Vector4(m.GetFloat("_RainUVScale"), m.GetFloat("_Rain") * m.GetFloat("_RainOpacity"), 0f, 0f));
            Set(RefractId, ref s_refract, new Vector4(m.GetFloat("_RefractionScale"), m.GetFloat("_RefractionIntensity"), m.GetFloat("_RefractionSpeed"), 0f));
            Set(CentreId, ref s_centre, new Vector4(at.x, at.y + b.min.y * scale.y, at.z, 1f));
        }
    }

    internal static class PreviewSunShadow
    {
        private static GameObject s_preview;
        private static Light s_sun;
        private static CommandBuffer s_commands;
        private static bool s_visible;

        [HarmonyPatch(typeof(Player), "SetupPlacementGhost")]
        private static class PreviewCreated
        {
            private static void Postfix(Player __instance, GameObject ___m_placementGhost)
            {
                if (__instance != Player.m_localPlayer) return;
                Clear();
                s_preview = ___m_placementGhost;
                Refresh();
            }
        }

        [HarmonyPatch(typeof(Player), "UpdatePlacementGhost")]
        private static class PreviewVisibilityChanged
        {
            private static void Postfix(Player __instance)
            {
                if (__instance == Player.m_localPlayer) Refresh();
            }
        }

        [HarmonyPatch(typeof(Player), "OnDestroy")]
        private static class PlayerGone
        {
            private static void Prefix(Player __instance)
            {
                if (__instance == Player.m_localPlayer) Clear();
            }
        }

        [HarmonyPatch(typeof(Plugin), "OnDestroy")]
        private static class PluginGone
        {
            private static void Prefix() => Clear();
        }

        private static void Refresh()
        {
            Light sun = EnvMan.instance != null ? EnvMan.instance.m_dirLight : null;
            bool visible = s_preview != null && s_preview.activeInHierarchy && sun != null;
            if (s_visible == visible && (!visible || s_sun == sun)) return;
            Detach();
            s_visible = visible;
            if (!visible) return;

            if (s_commands == null) s_commands = new CommandBuffer { name = "Wire's Shadows: preview sun shadow" };
            s_commands.Clear();
            // The held preview uses its detailed mesh. A direct draw would also submit the fallback LODs.
            var lowerLods = new HashSet<Renderer>();
            foreach (LODGroup group in s_preview.GetComponentsInChildren<LODGroup>())
            {
                if (!group.enabled) continue;
                LOD[] lods = group.GetLODs();
                for (int i = 1; i < lods.Length; i++)
                    foreach (Renderer renderer in lods[i].renderers)
                        if (System.Array.IndexOf(lods[0].renderers, renderer) < 0)
                            lowerLods.Add(renderer);
            }

            foreach (Renderer renderer in s_preview.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled || lowerLods.Contains(renderer) || !(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
                Material[] materials = renderer.sharedMaterials;
                for (int sub = 0; sub < materials.Length; sub++)
                {
                    Material material = materials[sub];
                    if (material == null) continue;
                    int pass = material.FindPass("ShadowCaster");
                    if (pass >= 0) s_commands.DrawRenderer(renderer, material, sub, pass);
                }
            }

            s_sun = sun;
            s_sun.AddCommandBuffer(LightEvent.AfterShadowMapPass, s_commands, ShadowMapPass.Directional);
        }

        private static void Detach()
        {
            if (s_sun != null && s_commands != null)
                s_sun.RemoveCommandBuffer(LightEvent.AfterShadowMapPass, s_commands);
            s_sun = null;
        }

        private static void Clear()
        {
            Detach();
            if (s_commands != null) s_commands.Clear();
            s_preview = null;
            s_visible = false;
        }
    }
}
