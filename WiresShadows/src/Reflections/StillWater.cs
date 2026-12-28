using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows.Reflections
{
    // Water that isn't the sea: a forge's cooling trough, a bathtub, a hot spring. Flat and still, so the water's own
    // ray walk is drawn straight over it (pass 16). What it walks is copied only where a reflection off these
    // pools can reach, and the card skips that while none of them is in front of the scene (Water.Gate).
    internal static class StillWater
    {
        private struct Pool
        {
            internal Renderer Renderer;
            internal int Part; // the submesh that is water
            internal Bounds Box; // its own, in the model
        }

        private static readonly List<Pool> All = new List<Pool>();
        private static readonly HashSet<int> Dry = new HashSet<int>(); // prefabs seen to have none
        private static List<Pool> s_seen = new List<Pool>(), s_drawn = new List<Pool>();
        private static readonly List<MeshRenderer> Renderers = new List<MeshRenderer>();
        private static readonly List<Material> Materials = new List<Material>();
        private static readonly List<WaterVolume> Volumes = new List<WaterVolume>();
        private static Camera s_cam;
        private static CommandBuffer s_draw, s_walk;
        private static RenderTexture s_colour, s_depth;
        private static RenderTexture s_shape; // where these pools are, for the gate
        private static GraphicsBuffer s_draws;
        private static RectInt s_shown, s_reach; // where the pools are on screen, and where their reflections can come from

        // Takes on the still water under this object; false if it has none.
        private static bool Add(GameObject root)
        {
            bool found = false;
            root.GetComponentsInChildren(true, Renderers);
            root.GetComponentsInChildren(true, Volumes);
            foreach (MeshRenderer r in Renderers)
            {
                r.GetSharedMaterials(Materials);
                for (int i = 0; i < Materials.Count; i++)
                {
                    Material m = Materials[i];
                    if (m == null || m.shader == null || Util.NameOf(m.shader) != "Custom/Water" || Swum(r)) continue;
                    found = true;
                    if (All.Exists(p => p.Renderer == r && p.Part == i)) continue;
                    Mesh mesh = r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                    if (mesh == null) continue;
                    All.Add(new Pool { Renderer = r, Part = i, Box = mesh.GetSubMesh(Mathf.Min(i, mesh.subMeshCount - 1)).bounds });
                }
            }
            return found;
        }

        // Water.cs has the surfaces of water volumes already
        private static bool Swum(Renderer r)
        {
            foreach (WaterVolume v in Volumes)
                if (v.m_waterSurface == r) return true;
            return false;
        }

        internal static void Frame(Camera cam, Material mat, RenderTexture colour, RenderTexture depth)
        {
            s_seen.Clear();
            GeometryUtility.CalculateFrustumPlanes(cam, s_view);
            for (int i = All.Count - 1; i >= 0; i--)
            {
                Renderer r = All[i].Renderer;
                if (r == null) All.RemoveAt(i);
                // (Unity counts it visible when only a shadow or a probe sees it)
                else if (r.enabled && r.isVisible && GeometryUtility.TestPlanesAABB(s_view, r.bounds)) s_seen.Add(All[i]);
            }
            if (s_seen.Count == 0) { Detach(); return; }
            Areas(cam, colour.width, colour.height, out RectInt shown, out RectInt reach);
            if (s_cam == cam && s_colour == colour && s_depth == depth && Same() && shown.Equals(s_shown) && reach.Equals(s_reach)) return;
            if (s_cam != cam || s_colour != colour) Detach();
            if (s_draw == null)
            {
                s_cam = cam;
                s_draw = new CommandBuffer { name = "Wire's reflections: still water" };
                cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, s_draw);
            }
            s_colour = colour;
            s_depth = depth;
            s_shown = shown;
            s_reach = reach;
            (s_drawn, s_seen) = (s_seen, s_drawn);
            s_draw.Clear();
            // the sea's copies are only made while the sea shows: their own
            if (s_walk == null)
            {
                s_shape = new RenderTexture(colour.width, colour.height, 24, RenderTextureFormat.Depth) { filterMode = FilterMode.Point };
                s_shape.Create();
                s_draws = Water.NewDraws();
                s_walk = new CommandBuffer { name = "Wire's reflections: still water's depth" };
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, s_walk);
            }
            s_walk.Clear();
            Water.Start(s_walk, s_draws, colour.width, colour.height);
            s_walk.SetRenderTarget(s_shape);
            s_walk.ClearRenderTarget(true, false, Color.clear);
            foreach (Pool p in s_drawn) s_walk.DrawRenderer(p.Renderer, mat, p.Part, 17);
            Water.Gate(s_walk, s_draws, s_shape, shown);
            // the screen where a ray can end, sharp: these pools ask for no blurrier copies
            s_walk.SetGlobalTexture("_WireScreen", BuiltinRenderTextureType.CameraTarget);
            s_walk.SetRenderTarget(colour);
            s_walk.EnableScissorRect(new Rect(reach.x, reach.y, reach.width, reach.height));
            s_walk.SetGlobalBuffer("_Reach", Water.Whole);
            s_walk.DrawProceduralIndirect(Matrix4x4.identity, mat, 11, MeshTopology.Triangles, s_draws, 0);
            s_walk.SetGlobalFloat("_WireDry", 1f);
            Water.Pyramid(s_walk, mat, s_draws, depth, reach);
            s_walk.SetGlobalFloat("_WireDry", 0f);
            s_walk.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            s_draw.SetGlobalTexture("_WireColour", colour);
            s_draw.SetGlobalTexture("_WireDepth", depth);
            s_draw.SetGlobalFloat("_WireDry", 1f);
            foreach (Pool p in s_drawn) s_draw.DrawRenderer(p.Renderer, mat, p.Part, 16);
            s_draw.SetGlobalFloat("_WireDry", 0f);
        }

        private static readonly Plane[] s_view = new Plane[6], s_bounds = new Plane[11];
        private static readonly Vector3[] s_top = new Vector3[4];

        // Where the pools drawn are on screen, and where what they can reflect is. Off a flat mirror a ray goes on as
        // if it came from your eye's image under it, so what can be seen in a pool is what lies in the pyramid from
        // that image through the pool, above the water. The part of the camera's view inside it has a corner wherever
        // three of their sides meet. All measured from your eye.
        private static void Areas(Camera cam, int width, int height, out RectInt shown, out RectInt reach)
        {
            Matrix4x4 view = cam.projectionMatrix * cam.worldToCameraMatrix;
            Vector3 eye = cam.transform.position;
            float near = cam.nearClipPlane;
            for (int k = 0; k < 6; k++)
                s_bounds[k] = new Plane { normal = s_view[k].normal, distance = s_view[k].GetDistanceToPoint(eye) };
            var on = new Vector4(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
            Vector4 seen = on;
            bool all = false; // a corner behind you: the pool itself is looked for everywhere
            foreach (Pool p in s_seen)
            {
                Transform t = p.Renderer.transform;
                Vector3 low = Vector3.positiveInfinity, high = Vector3.negativeInfinity;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 at = t.TransformPoint(p.Box.center + Vector3.Scale(p.Box.extents,
                        new Vector3((c & 1) * 2 - 1, (c & 2) - 1, (c >> 1 & 2) - 1))) - eye;
                    low = Vector3.Min(low, at);
                    high = Vector3.Max(high, at);
                }
                s_top[0] = new Vector3(low.x, high.y, low.z);
                s_top[1] = new Vector3(high.x, high.y, low.z);
                s_top[2] = high;
                s_top[3] = new Vector3(low.x, high.y, high.z);
                foreach (Vector3 corner in s_top)
                {
                    Vector3 at = corner + eye;
                    Vector4 clip = view * new Vector4(at.x, at.y, at.z, 1f);
                    if (clip.w <= near) all = true;
                    else Add(ref on, clip);
                }
                if (high.y >= 0f) continue; // your eye is under its surface: nothing shows in it
                var image = new Vector3(0f, 2f * high.y, 0f);
                for (int k = 0; k < 4; k++)
                {
                    var side = new Plane(image, s_top[k], s_top[(k + 1) & 3]);
                    s_bounds[6 + k] = side.GetSide(s_top[(k + 2) & 3]) ? side : side.flipped;
                }
                s_bounds[10] = new Plane { normal = Vector3.up, distance = -high.y };
                Corners(view, eye, ref seen);
            }
            var screen = new RectInt(0, 0, width, height);
            shown = all ? screen : Pixels(on, width, height, 2);
            // whole cells of the coarsest depth level, so none the ray asks about is half filled
            if (seen.x > seen.z) seen = on;
            if (seen.x > seen.z) { reach = shown; return; }
            seen = new Vector4(Mathf.Min(seen.x, on.x), Mathf.Min(seen.y, on.y), Mathf.Max(seen.z, on.z), Mathf.Max(seen.w, on.w));
            reach = Pixels(seen, width, height, 1 << Reflect.Levels);
        }

        // Every point where three of s_bounds meet and none of the others shuts it out, into the box on screen.
        private static void Corners(Matrix4x4 view, Vector3 eye, ref Vector4 box)
        {
            int count = s_bounds.Length;
            for (int a = 0; a < count - 2; a++)
                for (int b = a + 1; b < count - 1; b++)
                {
                    Vector3 across = Vector3.Cross(s_bounds[a].normal, s_bounds[b].normal);
                    for (int c = b + 1; c < count; c++)
                    {
                        float volume = Vector3.Dot(s_bounds[c].normal, across);
                        if (Mathf.Abs(volume) < 1e-6f) continue;
                        Vector3 at = -(s_bounds[a].distance * Vector3.Cross(s_bounds[b].normal, s_bounds[c].normal) +
                            s_bounds[b].distance * Vector3.Cross(s_bounds[c].normal, s_bounds[a].normal) +
                            s_bounds[c].distance * across) / volume;
                        float slack = .01f + at.magnitude * 1e-4f; // rounding, more the further out
                        bool inside = true;
                        for (int k = 0; k < count && inside; k++) inside = s_bounds[k].GetDistanceToPoint(at) >= -slack;
                        if (!inside) continue;
                        Vector3 world = at + eye;
                        Vector4 clip = view * new Vector4(world.x, world.y, world.z, 1f);
                        if (clip.w > 0f) Add(ref box, clip);
                    }
                }
        }

        private static void Add(ref Vector4 box, Vector4 clip)
        {
            float x = clip.x / clip.w * .5f + .5f, y = clip.y / clip.w * .5f + .5f;
            box = new Vector4(Mathf.Min(box.x, x), Mathf.Min(box.y, y), Mathf.Max(box.z, x), Mathf.Max(box.w, y));
        }

        // The box in pixels, 2 more each side, out to whole steps and kept on screen.
        private static RectInt Pixels(Vector4 box, int width, int height, int step)
        {
            int Low(float v, int size) => Mathf.Clamp(Mathf.FloorToInt((Mathf.Clamp01(v) * size - 2) / step) * step, 0, size - 1);
            int High(float v, int size, int low) => Mathf.Clamp(Mathf.CeilToInt((Mathf.Clamp01(v) * size + 2) / step) * step, low + 1, size);
            int x = Low(box.x, width), y = Low(box.y, height);
            return new RectInt(x, y, High(box.z, width, x) - x, High(box.w, height, y) - y);
        }

        private static bool Same()
        {
            if (s_seen.Count != s_drawn.Count) return false;
            for (int i = 0; i < s_seen.Count; i++)
                if (s_seen[i].Renderer != s_drawn[i].Renderer || s_seen[i].Part != s_drawn[i].Part) return false;
            return true;
        }

        internal static void Detach()
        {
            if (s_draw == null) return;
            if (s_cam != null) s_cam.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, s_draw);
            s_draw.Release();
            s_draw = null;
            if (s_walk != null)
            {
                if (s_cam != null) s_cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, s_walk);
                s_walk.Release();
                s_walk = null;
            }
            Util.Free(ref s_shape);
            s_draws?.Release(); s_draws = null;
            s_cam = null;
            s_colour = null;
            s_drawn.Clear();
        }

        // pieces and everything else the world keeps
        [HarmonyPatch(typeof(ZNetView), "Awake")]
        private static class Built
        {
            private static void Postfix(ZNetView __instance)
            {
                ZDO zdo = __instance.GetZDO();
                if (zdo == null) return;
                int prefab = zdo.GetPrefab();
                if (!Dry.Contains(prefab) && !Add(__instance.gameObject)) Dry.Add(prefab);
            }
        }

        // hot springs and the like, part of a place
        [HarmonyPatch(typeof(Location), "Awake")]
        private static class Placed
        {
            private static void Postfix(Location __instance) => Add(__instance.gameObject);
        }
    }
}
