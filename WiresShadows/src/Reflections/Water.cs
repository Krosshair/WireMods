using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows.Reflections
{
    // Water. Valheim's own shader draws all of it: waves, foam, shore, shine, fog. All that's changed is what it reflects:
    // where it reads its reflection it's handed the mod's sky (SkyRaster.cs draws it) and over that what's on screen, found
    // by rays (passes 2, 8 and 9 of WireScreenReflections). It's also told where the sun's glint shows (pass 10) and where
    // rain rings are. SunPass.cs has the one pass that asks for all this.
    // The rays and the caustics need to know where the water is and which way it faces, which Valheim's water doesn't leave
    // behind, so its meshes are drawn once more, aside, for that (WireWaterShape.shader).
    // The buffers are rebuilt only when the water in view changes. Every zone has water under it, so "in view" is mostly
    // water behind walls or under the ground: once its shape is drawn we look if any of it really shows, and everything after it is
    // drawn as often as that says (s_draws), once or not at all, the same frame.
    internal static class Water
    {
        internal static Shader Shape; // WireWaterShape
        internal static ComputeShader Copy; // WireWaterCopy
        private static Camera s_cam;
        private static int s_width, s_height;
        private static CommandBuffer s_shape, s_shows, s_caustics, s_before;
        private static RenderTexture s_depth, s_facing;
        private static RenderTexture s_colour; // the screen under the water, blurrier copies and all: Reflect's, free again by then
        private static RenderTexture s_mirror; // the scene flipped in the water, half size
        // what the rays found: its colour and how much it counts, and how long each ray was
        private static RenderTexture s_wet, s_mark;
        // half the rays are marched, in targets half as wide, the rest go by those and by last frame's
        private static RenderTexture s_halfWet, s_halfMark, s_lastWet, s_lastMark;
        private static Matrix4x4 s_lastToCamera;
        private static RenderTexture s_glint; // r: how much of the glint shows, gba: the light on rain rings
        private static RenderTexture s_rings; // the rings' slope, and how much of the water they cover: only while it rains
        private static GraphicsBuffer s_draws, s_small; // the counts of the draws below; the smallest copies of the screen
        // Where on screen the water's rays can end, found by the card as it finds out whether any shows (Reach in
        // WireWaterCopy): the screen is only got ready for them there. Whole: everywhere, for whoever doesn't ask.
        private static GraphicsBuffer s_area, s_whole;
        private static readonly uint[] Nowhere = { uint.MaxValue, uint.MaxValue, 0, 0 };
        internal static GraphicsBuffer Whole
        {
            get
            {
                if (s_whole != null) return s_whole;
                s_whole = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 4);
                s_whole.SetData(new uint[] { 0, 0, 1u << 20, 1u << 20 });
                return s_whole;
            }
        }
        private const int Points = 16, Tiles = 32, Shrinks = 44, Unseen = 56; // where each count starts, in bytes; a full screen triangle's is first
        private static bool s_lines;   // the buffers were built with the caustics in
        private static bool s_bare;    // refraction alone: only the water's pass is swapped, nothing drawn aside
        private static bool s_waiting; // some water wasn't set up yet when they were built
        private static Texture2D s_blank;

        private static EnvMan s_env;
        private static readonly List<Renderer> Distant = new List<Renderer>(); // the far water plane
        private static List<Renderer> s_seen = new List<Renderer>(), s_drawn = new List<Renderer>();
        // each water renderer's material for the shape draw, with what Valheim set on the renderer's own
        private static readonly Dictionary<Renderer, Material> Shapes = new Dictionary<Renderer, Material>();
        private static readonly List<Renderer> Gone = new List<Renderer>();
        private static readonly List<float> Depths = new List<float>(4);
        private static readonly string[] Copied = { "_UseGlobalWind", "_IsLod", "_VisibleMaxDistance", "_WaterEdge", "_Tess", "_NormalScale", "_NormalPower", "_WaveVel" };

        private static float Level => ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;

        // Under the water as it stands here, waves and all: Valheim's camera rides just above them,
        // often below flat sea level. Asked once a frame.
        internal static bool Under(Camera cam)
        {
            if (s_underFrame != Time.frameCount)
            {
                s_underFrame = Time.frameCount;
                Vector3 p = cam.transform.position;
                s_under = p.y < Floating.GetLiquidLevel(p);
            }
            return s_under;
        }
        private static int s_underFrame = -1;
        private static bool s_under;

        internal static bool IsWater(Renderer r)
        {
            Material m = r.sharedMaterial;
            return m != null && m.shader != null && Util.NameOf(m.shader) == "Custom/Water";
        }

        internal static void Frame(Camera cam, Material mat, RenderTexture colour, RenderTexture depth)
        {
            Shader.SetGlobalFloat("_WireWaterLevel", Level);
            Look();
            if (s_seen.Count == 0 && s_shape != null) { Rest(); return; }
            if (s_seen.Count == 0 || Shape == null || Copy == null) { Detach(); return; }
            if (!Want.Water && !Want.Caustics) { Bare(cam); return; }
            if (s_bare || s_cam != cam || s_colour != colour || s_width != cam.pixelWidth || s_height != cam.pixelHeight || s_lines != Want.Caustics) Detach();
            if (s_cam == null) Attach(cam, mat, colour);
            if (s_resting) Wake();
            if (Want.Water && (s_glint == null || (s_rings != null) != Precipitation.Active)) Rings(Precipitation.Active);
            if (s_wet != null)
            {
                // which half marches its rays this frame, and where the camera was for the last one
                Shader.SetGlobalFloat("_WireHalfFrame", Time.frameCount & 1);
                Shader.SetGlobalMatrix("_WireLastToCamera", s_lastToCamera);
                s_lastToCamera = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * cam.worldToCameraMatrix;
                // the camera, for where this frame's rays can end
                Matrix4x4 lens = cam.projectionMatrix;
                float near = cam.nearClipPlane, far = cam.farClipPlane;
                Shader.SetGlobalMatrix("_WireReachToWorld", cam.cameraToWorldMatrix);
                Shader.SetGlobalMatrix("_WireReachToView", cam.worldToCameraMatrix);
                Shader.SetGlobalVector("_WireReachLens", new Vector4(lens.m00, lens.m11, lens.m02, lens.m12));
                Shader.SetGlobalVector("_WireReachDeep", new Vector4((far / near - 1f) / far, 1f / far, near, 0f));
            }
            Sun();
            Glint.Frame(cam);
            WaterTime();
            if (s_waiting || !Same(s_seen, s_drawn))
            {
                (s_drawn, s_seen) = (s_seen, s_drawn);
                Build(mat, depth);
            }
            if (Want.Water && s_drawn.Count > 0 && s_drawn[0] != null) SkyRaster.Frame(cam, Level, mat, s_draws, Unseen);
            else SkyRaster.Idle();
        }

        // No water on screen: the buffers come off the camera and what was made for them stays. Made again each time,
        // looking up and down by the sea remade every picture.
        private static bool s_resting;
        private static void Rest()
        {
            if (s_resting) return;
            s_resting = true;
            Camera.onPreCull -= BeforeCull;
            SunPass.Leave();
            SkyRaster.Idle();
            Untouched();
            Hang(false);
            s_draws.SetData(new uint[18]); // the glint's draws, still on the sun, now draw nothing
        }

        private static void Wake()
        {
            s_resting = false;
            Camera.onPreCull += BeforeCull;
            Hang(true);
        }

        private static void Hang(bool on)
        {
            if (s_cam == null) return;
            void One(CameraEvent at, CommandBuffer cb)
            {
                if (cb == null) return;
                if (on) s_cam.AddCommandBuffer(at, cb); else s_cam.RemoveCommandBuffer(at, cb);
            }
            One(CameraEvent.BeforeReflections, s_shape);
            One(CameraEvent.BeforeForwardAlpha, s_before);
            One(CameraEvent.BeforeReflections, s_shows);
            One(CameraEvent.AfterLighting, s_caustics);
        }

        private static void Bare(Camera cam)
        {
            if (!s_bare || s_cam != cam)
            {
                Detach();
                s_cam = cam;
                s_bare = true;
                Blank();
                Camera.onPreCull += BeforeCull;
            }
            WaterTime();
            if (!Same(s_seen, s_drawn))
            {
                (s_drawn, s_seen) = (s_seen, s_drawn);
                SunPass.Check();
            }
        }

        // Before the camera looks at what to draw: any later and it isn't drawn until next frame.
        private static void BeforeCull(Camera cam)
        {
            if (cam != s_cam) return;
            if (!Want.Enabled || cam.actualRenderingPath != RenderingPath.DeferredShading ||
                s_drawn.Count == 0 || s_drawn[0] == null || s_drawn[0].sharedMaterial == null) { SunPass.Leave(); return; }
            if (!Want.Water && !Want.Refraction) { SunPass.Leave(); return; }
            SunPass.On(Distant);
            SunPass.Follow(s_drawn[0].sharedMaterial.shader);
        }

        // The sun, for its glint, the caustics and the light on rain rings.
        private static void Sun()
        {
            Light sun = EnvMan.instance != null ? EnvMan.instance.m_dirLight : null;
            if (sun == null) { Shader.SetGlobalVector("_WireSunLight", Vector4.zero); GlintClouds.Release(); return; }
            GlintClouds.Frame();
            Shader.SetGlobalVector("_WireSunDir", -sun.transform.forward);
            Shader.SetGlobalVector("_WireSunLight", sun.isActiveAndEnabled ? Linear(sun) : Color.black);
        }

        // A light's colour as Unity hands it to shaders.
        private static Color Linear(Light l) => GraphicsSettings.lightsUseLinearIntensity
            ? l.color.linear * l.intensity : (l.color * l.intensity).linear;

        // The water on screen: every zone's surface, and the far plane past them.
        private static void Look()
        {
            s_seen.Clear();
            if (EnvMan.instance != s_env)
            {
                s_env = EnvMan.instance;
                Distant.Clear();
                if (s_env != null)
                    foreach (MeshRenderer r in s_env.transform.root.GetComponentsInChildren<MeshRenderer>(true))
                        if (IsWater(r)) Distant.Add(r);
            }
            List<WaterVolume> zones = WaterVolume.Instances;
            for (int i = 0; i < zones.Count; i++)
                if (zones[i] != null) See(zones[i].m_waterSurface);
            for (int i = 0; i < Distant.Count; i++) See(Distant[i]);
        }

        private static void See(Renderer r)
        {
            if (r != null && r.enabled && r.isVisible && !s_seen.Contains(r) && IsWater(r)) s_seen.Add(r);
        }

        private static bool Same(List<Renderer> now, List<Renderer> was)
        {
            if (now.Count != was.Count) return false;
            for (int i = 0; i < now.Count; i++)
                if (now[i] != was[i]) return false;
            return true;
        }

        // Valheim keeps the water's clock on every tile's material; the shape draw and SunPass read it as one global
        private static void WaterTime()
        {
            foreach (Renderer r in s_seen)
            {
                Material m = r != null ? r.sharedMaterial : null;
                if (m == null || !m.HasProperty("_WaterTime")) continue;
                Shader.SetGlobalFloat("_WaterTime", m.GetFloat("_WaterTime"));
                return;
            }
        }

        // The shape shader's material for one water renderer, or null while Valheim hasn't set its water up
        // (WaterVolume.Start). These values never change after that; the renderer's own property block goes over them.
        private static Material ShapeOf(Renderer r)
        {
            if (Shapes.TryGetValue(r, out Material mine) && mine != null) return mine;
            Material m = r.sharedMaterial;
            if (m == null) return null;
            Depths.Clear();
            if (m.HasProperty("_depth")) m.GetFloatArray("_depth", Depths);
            if (Depths.Count < 4 && m.GetFloat("_IsLod") < 0.5f) return null;
            mine = new Material(Shape) { hideFlags = HideFlags.HideAndDontSave };
            if (Depths.Count >= 4) mine.SetFloatArray("_depth", Depths);
            if (m.HasProperty("_Normal")) mine.SetTexture("_Normal", m.GetTexture("_Normal"));
            foreach (string name in Copied)
                if (m.HasProperty(name)) mine.SetFloat(name, m.GetFloat(name));
            Shapes[r] = mine;
            return mine;
        }

        private static void DropShapes(bool all)
        {
            Gone.Clear();
            foreach (var pair in Shapes)
                if (all || pair.Key == null) { Object.Destroy(pair.Value); Gone.Add(pair.Key); }
            for (int i = 0; i < Gone.Count; i++) Shapes.Remove(Gone[i]);
        }

        private static void Attach(Camera cam, Material mat, RenderTexture colour)
        {
            s_cam = cam;
            s_colour = colour;
            s_width = cam.pixelWidth;
            s_height = cam.pixelHeight;
            s_lines = Want.Caustics;
            Blank();
            Camera.onPreCull += BeforeCull;
            Camera.onPostRender += AfterMain;
            s_draws = NewDraws();
            s_small = NewSmall(s_width, s_height);
            s_area = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 4);

            s_depth = new RenderTexture(s_width, s_height, 24, RenderTextureFormat.Depth) { filterMode = FilterMode.Point };
            s_depth.Create();
            s_facing = Picture(s_width, s_height, RenderTextureFormat.RGHalf);
            // where the water is goes down before the lights: the sun's shadows need it (Glint.cs). Just after
            // Valheim's depth can be read, so water under the ground or behind a wall is known as hidden.
            s_shape = new CommandBuffer { name = "Wire's reflections: where the water is" };
            cam.AddCommandBuffer(CameraEvent.BeforeReflections, s_shape); // (before s_shows, added below)
            if (Want.WaterTrace)
            {
                int half = (s_width + 1) / 2;
                s_mirror = Picture(half, (s_height + 1) / 2, RenderTextureFormat.R8);
                s_wet = Picture(s_width, s_height, RenderTextureFormat.ARGBHalf);
                s_mark = Picture(s_width, s_height, RenderTextureFormat.RGHalf);
                s_halfWet = Picture(half, s_height, RenderTextureFormat.ARGBHalf);
                s_halfMark = Picture(half, s_height, RenderTextureFormat.RGHalf);
                s_lastWet = Picture(half, s_height, RenderTextureFormat.ARGBHalf);
                s_lastMark = Picture(half, s_height, RenderTextureFormat.RGHalf);
            }
            // once Valheim has put its fog on the screen, right before anything see-through is drawn
            s_shows = new CommandBuffer { name = "Wire's reflections: whether water shows" };
            cam.AddCommandBuffer(CameraEvent.BeforeReflections, s_shows); // (the scene's depth can't be read before)
            s_before = new CommandBuffer { name = "Wire's reflections: before the water" };
            cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, s_before);
            Glint.Attach(cam, mat, s_width, s_height, s_draws);
            if (!s_lines) return;
            // the sun's wavering lines go onto what's under the water once it's lit
            s_caustics = new CommandBuffer { name = "Wire's reflections: caustics" };
            cam.AddCommandBuffer(CameraEvent.AfterLighting, s_caustics);
        }

        // SunPass leaves the reflection, the glint and the ripples as Valheim has them while these are 1 by 1
        private static void Blank()
        {
            if (s_blank == null)
            {
                s_blank = new Texture2D(1, 1, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
                s_blank.SetPixel(0, 0, Color.clear);
                s_blank.Apply(false, true);
            }
            Untouched();
        }

        // The rings need somewhere to go while it rains. Only that changes, the sky and the rest carry on.
        private static void Rings(bool rain)
        {
            Util.Free(ref s_glint);
            Util.Free(ref s_rings);
            if (rain) s_rings = Picture(s_width, s_height, RenderTextureFormat.ARGBHalf);
            s_glint = Picture(s_width, s_height, rain ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.RHalf);
            s_waiting = true; // (the buffers have to be built again)
        }

        // Valheim's water as Valheim has it, for any other camera.
        private static void Untouched()
        {
            Shader.SetGlobalTexture("_WireWet", s_blank);
            Shader.SetGlobalTexture("_WireGlint", s_blank);
            Shader.SetGlobalTexture("_WireRainSlope", s_blank);
        }

        // An empty one.
        private static RenderTexture Picture(int w, int h, RenderTextureFormat format)
        {
            var t = new RenderTexture(w, h, 0, format, RenderTextureReadWrite.Linear)
                { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            t.Create();
            RenderTexture was = RenderTexture.active;
            RenderTexture.active = t;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = was;
            return t;
        }

        private static void Build(Material mat, RenderTexture depth)
        {
            DropShapes(false);
            SunPass.Check();
            s_waiting = false;
            s_shape.Clear();
            // no water shows until some does (Shows in WireWaterCopy writes the 1s)
            Start(s_shape, s_draws, s_width, s_height);
            s_shape.SetBufferData(s_area, Nowhere);
            s_shape.SetGlobalTexture("_WireSceneZ", BuiltinRenderTextureType.ResolvedDepth);
            if (s_rings != null) s_shape.SetRenderTarget(new RenderTargetIdentifier[] { s_facing, s_rings }, s_depth);
            else s_shape.SetRenderTarget(s_facing, s_depth);
            s_shape.ClearRenderTarget(true, true, Color.clear);
            foreach (Renderer r in s_drawn)
            {
                Material shape = ShapeOf(r);
                if (shape == null) s_waiting = true;
                else s_shape.DrawRenderer(r, shape, 0, 0);
            }
            s_shape.SetGlobalTexture("_WireWaterZ", s_depth);
            s_shape.SetGlobalTexture("_WireWaterN", s_facing);
            // how the water ripples and shines, from its material (the zones' water comes first)
            Material water = s_drawn[0].sharedMaterial;
            s_shape.SetGlobalVector("_WireRipple", new Vector4(water.GetFloat("_NormalScale"),
                water.GetFloat("_NormalPower"), water.GetFloat("_WaveVel"), water.GetFloat("_Glossiness")));
            s_shows.Clear();
            Gate(s_shows, s_draws, s_depth, new RectInt(0, 0, s_width, s_height), s_wet != null ? s_area : null);
            s_before.Clear();
            if (s_wet != null) Rays(mat, depth);
            else s_before.SetGlobalTexture("_WireMark", s_blank);
            if (s_rings != null) s_before.SetGlobalTexture("_WireRainSlope", s_rings);
            if (s_glint != null)
            {
                s_before.SetRenderTarget(s_glint);
                s_before.ClearRenderTarget(false, true, Color.clear);
                s_before.DrawProceduralIndirect(Matrix4x4.identity, mat, 10, MeshTopology.Triangles, s_draws, 0);
                s_before.SetGlobalTexture("_WireGlint", s_glint);
                s_before.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }
            if (!s_lines) return;
            Texture waves = water.GetTexture("_Normal");
            s_caustics.Clear();
            s_caustics.SetGlobalTexture("_WireWaves", waves);
            s_caustics.SetGlobalFloat("_WireTexel", 1f / (waves.width * water.GetFloat("_NormalScale")));
            s_caustics.DrawProceduralIndirect(Matrix4x4.identity, mat, 5, MeshTopology.Triangles, s_draws, 0);
        }

        // The screen into s_colour, and each blurrier copy of it.
        // names and target lists made once: the commands are written again every frame
        private static readonly int[] s_mips = Named("_M", 7), s_depths = Named("_WireLevel", Reflect.MaxLevels);
        private static readonly RenderTargetIdentifier[] s_pair = new RenderTargetIdentifier[2];

        private static int[] Named(string name, int count)
        {
            var ids = new int[count];
            for (int i = 0; i < count; i++) ids[i] = Shader.PropertyToID(name + i);
            return ids;
        }

        // The counts every draw and dispatch that goes through them starts with: nothing drawn until Gate finds water.
        private static uint[] Counts(int w, int h)
        {
            int points = (w + 1) / 2 * ((h + 1) / 2);
            return new uint[] { 3, 0, 0, 0, (uint)points, 0, 0, 0,
                (uint)(w + 63) >> 6, (uint)(h + 63) >> 6, 0, (uint)((w >> 7) + 7) >> 3, (uint)((h >> 7) + 7) >> 3, 0, 3, 1, 0, 0 };
        }

        internal static GraphicsBuffer NewDraws() => new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, 18, 4);
        private static GraphicsBuffer NewSmall(int w, int h) =>
            new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2 * (((w + 63) >> 6) + 1) * (((h + 63) >> 6) + 1), 16);

        internal static void Start(CommandBuffer cb, GraphicsBuffer draws, int w, int h) => cb.SetBufferData(draws, Counts(w, h));

        // Lets the draws through if any of the water whose depth is in `water` is in front of the scene, in this area of it.
        // With `reach`, the sea's: also where the rays off what shows can end.
        internal static void Gate(CommandBuffer cb, GraphicsBuffer draws, RenderTexture water, RectInt area, GraphicsBuffer reach = null)
        {
            int kernel = reach != null ? 3 : 2;
            cb.SetComputeIntParams(Copy, "_Full", area.xMax, area.yMax, area.x, area.y);
            cb.SetComputeTextureParam(Copy, kernel, "_Water", water);
            cb.SetComputeTextureParam(Copy, kernel, "_Scene", BuiltinRenderTextureType.ResolvedDepth);
            cb.SetComputeBufferParam(Copy, kernel, "_Draws", draws);
            if (reach != null)
            {
                cb.SetComputeTextureParam(Copy, kernel, "_Facing", s_facing);
                cb.SetComputeBufferParam(Copy, kernel, "_Area", reach);
            }
            cb.DispatchCompute(Copy, kernel, (area.width + 31) / 32, (area.height + 31) / 32, 1);
        }

        private static void CopyScreen(CommandBuffer cb, Material mat, GraphicsBuffer draws, GraphicsBuffer small, RenderTexture colour,
            GraphicsBuffer reach)
        {
            int width = colour.width, height = colour.height;
            cb.SetGlobalTexture("_WireScreen", BuiltinRenderTextureType.CameraTarget);
            cb.SetRenderTarget(colour);
            cb.SetGlobalBuffer("_Reach", reach);
            cb.DrawProceduralIndirect(Matrix4x4.identity, mat, 11, MeshTopology.Triangles, draws, 0);
            int levels = colour.mipmapCount, w = Mathf.Max(1, width >> 6), h = Mathf.Max(1, height >> 6), at = 0;
            cb.SetComputeIntParams(Copy, "_Full", width, height, w, h);
            cb.SetComputeTextureParam(Copy, 0, "_From", BuiltinRenderTextureType.CameraTarget);
            cb.SetComputeTextureParam(Copy, 0, "_Scene", BuiltinRenderTextureType.ResolvedDepth);
            for (int level = 1; level < 7; level++) cb.SetComputeTextureParam(Copy, 0, s_mips[level], colour, Mathf.Min(level, levels - 1));
            cb.SetComputeBufferParam(Copy, 0, "_Small", small);
            cb.SetComputeBufferParam(Copy, 0, "_Reach", reach);
            cb.DispatchCompute(Copy, 0, draws, (uint)Tiles);
            cb.SetComputeBufferParam(Copy, 1, "_Small", small);
            for (int level = 7; level < levels; level++)
            {
                cb.SetComputeIntParams(Copy, "_Below", w, h, at, 0);
                at += w * h;
                w = Mathf.Max(1, w >> 1); h = Mathf.Max(1, h >> 1);
                cb.SetComputeIntParams(Copy, "_Here", w, h, at, 0);
                cb.SetComputeTextureParam(Copy, 1, "_To", colour, level);
                cb.DispatchCompute(Copy, 1, draws, (uint)Shrinks);
            }
        }

        // A copy drawn like the rest, so the card skips it too while no water shows (CopyTexture it can't).
        private static void CopyShown(CommandBuffer cb, Material mat, GraphicsBuffer draws, RenderTargetIdentifier from,
            RenderTargetIdentifier to, int level, RectInt area = default, int shift = 0, GraphicsBuffer reach = null)
        {
            cb.SetGlobalBuffer("_Reach", reach ?? Whole);
            cb.SetGlobalTexture("_WireSrc", from);
            cb.SetRenderTarget(to, level);
            Within(cb, area, shift);
            cb.DrawProceduralIndirect(Matrix4x4.identity, mat, 14, MeshTopology.Triangles, draws, 0);
        }

        // Draws from here on keep to this area of the screen, on a target 1 << shift times smaller. None: everywhere.
        private static void Within(CommandBuffer cb, RectInt area, int shift)
        {
            if (area.width == 0) return;
            int up = (1 << shift) - 1, x = area.x >> shift, y = area.y >> shift;
            cb.EnableScissorRect(new Rect(x, y, ((area.xMax + up) >> shift) - x, ((area.yMax + up) >> shift) - y));
        }

        // What the water's rays walk: the depth, merged into coarser and coarser copies. Each level is
        // drawn on its own, then copied in; nothing is drawn while no water shows.
        internal static void Pyramid(CommandBuffer cb, Material mat, GraphicsBuffer draws, RenderTexture depth, RectInt area = default,
            GraphicsBuffer reach = null)
        {
            cb.SetGlobalBuffer("_Reach", reach ?? Whole);
            int below = 0;
            for (int level = 0; level < Reflect.Levels; level++)
            {
                int id = s_depths[level];
                cb.GetTemporaryRT(id, Mathf.Max(1, depth.width >> level), Mathf.Max(1, depth.height >> level), 0, FilterMode.Point, depth.format);
                if (level > 0) cb.SetGlobalTexture("_WireSrc", below);
                cb.SetRenderTarget(id);
                Within(cb, area, level + 1); // (the first level is half the screen)
                cb.DrawProceduralIndirect(Matrix4x4.identity, mat, level == 0 ? 0 : 1, MeshTopology.Triangles, draws, 0);
                if (level > 0) cb.ReleaseTemporaryRT(below);
                CopyShown(cb, mat, draws, id, new RenderTargetIdentifier(depth), level, area, level + 1, reach);
                below = id;
            }
            cb.ReleaseTemporaryRT(below);
            if (area.width > 0) cb.DisableScissorRect();
        }

        private static void Rays(Material mat, RenderTexture depth)
        {
            CopyScreen(s_before, mat, s_draws, s_small, s_colour, s_area);
            Pyramid(s_before, mat, s_draws, depth, reach: s_area);
            s_before.SetGlobalTexture("_WireColour", s_colour);
            s_before.SetGlobalTexture("_WireDepth", depth);
            // which misses the water could show at all
            s_before.SetRenderTarget(s_mirror);
            s_before.ClearRenderTarget(false, true, Color.clear);
            s_before.DrawProceduralIndirect(Matrix4x4.identity, mat, 8, MeshTopology.Points, s_draws, Points);
            s_before.SetGlobalTexture("_WireMirror", s_mirror);
            // the rays for every other water pixel, then all of them
            s_before.SetGlobalTexture("_WireLastWet", s_lastWet);
            s_before.SetGlobalTexture("_WireLastMark", s_lastMark);
            s_before.SetGlobalFloat("_WireHalfPass", 1f);
            s_pair[0] = s_halfWet; s_pair[1] = s_halfMark;
            s_before.SetRenderTarget(s_pair, s_halfWet);
            s_before.ClearRenderTarget(false, true, Color.clear);
            s_before.DrawProceduralIndirect(Matrix4x4.identity, mat, 2, MeshTopology.Triangles, s_draws, 0);
            s_before.SetGlobalFloat("_WireHalfPass", 0f);
            s_before.SetGlobalTexture("_HalfWet", s_halfWet);
            s_before.SetGlobalTexture("_HalfMark", s_halfMark);
            s_pair[0] = s_wet; s_pair[1] = s_mark;
            s_before.SetRenderTarget(s_pair, s_wet);
            s_before.ClearRenderTarget(false, true, Color.clear);
            s_before.DrawProceduralIndirect(Matrix4x4.identity, mat, 2, MeshTopology.Triangles, s_draws, 0);
            // and the fill that turned out to be sky goes again
            s_before.SetGlobalTexture("_WireMark", s_mark);
            s_before.SetRenderTarget(s_wet);
            s_before.DrawProceduralIndirect(Matrix4x4.identity, mat, 9, MeshTopology.Triangles, s_draws, 0);
            // kept for the next frame; cleared first, so no water now means nothing to remember
            s_before.SetRenderTarget(s_lastWet);
            s_before.ClearRenderTarget(false, true, Color.clear);
            CopyShown(s_before, mat, s_draws, s_halfWet, s_lastWet, 0, reach: s_area);
            s_before.SetRenderTarget(s_lastMark);
            s_before.ClearRenderTarget(false, true, Color.clear);
            CopyShown(s_before, mat, s_draws, s_halfMark, s_lastMark, 0, reach: s_area);
            s_before.SetGlobalTexture("_WireWet", s_wet);
        }

        private static void AfterMain(Camera cam)
        {
            if (cam != s_cam) return;
            Untouched();
        }

        internal static void Detach()
        {
            if (s_bare)
            {
                Camera.onPreCull -= BeforeCull;
                SunPass.Leave();
                s_drawn.Clear();
                s_cam = null;
                s_bare = false;
                return;
            }
            if (s_shape == null) return;
            Camera.onPreCull -= BeforeCull;
            bool resting = s_resting;
            s_resting = false;
            Camera.onPostRender -= AfterMain;
            SkyRaster.Release();
            SunPass.Leave();
            Glint.Release();
            GlintClouds.Release();
            if (!resting) Hang(false);
            s_shape.Release();
            s_caustics?.Release();
            s_before.Release();
            s_shows.Release();
            s_shape = s_shows = s_caustics = s_before = null;
            Untouched();
            s_colour = null; // (not ours to free)
            s_draws?.Release(); s_small?.Release(); s_area?.Release(); s_draws = s_small = s_area = null;
            Util.Free(ref s_depth);
            Util.Free(ref s_facing);
            Util.Free(ref s_mirror);
            Util.Free(ref s_wet);
            Util.Free(ref s_mark);
            Util.Free(ref s_halfWet);
            Util.Free(ref s_halfMark);
            Util.Free(ref s_lastWet);
            Util.Free(ref s_lastMark);
            Util.Free(ref s_glint);
            Util.Free(ref s_rings);
            DropShapes(true);
            s_drawn.Clear();
            s_waiting = false;
            s_cam = null;
        }
    }
}
