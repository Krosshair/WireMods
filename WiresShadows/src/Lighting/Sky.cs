using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Global illumination: Valheim lights every surface with the same ambient colour, indoors or out. This
    // tells SkyRuntime what stands in the world, where the ground is, what lights it and what
    // changed, and hangs its pass on the camera. Off by default; nothing is kept while it is off.
    internal static class Sky
    {
        private const string BundleResource = "wiressky.bundle";
        // Valheim's ground comes in squares: 64 m in a world, 128 m in the main menu, where they don't start
        // at a round number either. Taken from the first one that arrives.
        private static float s_zone = 64f;
        private static Vector2 s_zoneFrom;

        private static ComputeShader s_grid, s_fill;
        private static Shader s_apply;
        private static SkyRuntime s_run;
        private static Driver s_driver;
        private static readonly List<ZNetView> s_new = new List<ZNetView>();
        private static readonly HashSet<ZNetView> s_yours = new HashSet<ZNetView>(); // of those, what you just placed
        private static readonly HashSet<SkyThing> s_changed = new HashSet<SkyThing>();
        private static readonly Dictionary<SkyThing, int> s_doors = new Dictionary<SkyThing, int>();
        private static readonly HashSet<SkyThing> s_afloat = new HashSet<SkyThing>(); // they move by themselves
        private sealed class Ground { internal Heightmap Map; internal float[] Heights; internal Vector3 At; internal int Width; internal float Scale; internal Color32[] Colours; internal bool[] Lava; }
        private static int s_drawing; // zones whose ground colours are on their way back
        private static readonly HashSet<SkyThing> s_lit = new HashSet<SkyThing>();
        private static readonly List<Vector4> s_points = new List<Vector4>();
        // the lamps are read again only when told one has changed, or you've gone far enough that one without
        // a distance of its own could be in or out of GI's reach
        private static bool s_relamp = true;
        private static Vector3 s_lampsFrom;
        private static float s_lampsRoom;
        // The lamps in s_points, and the colour each is handed to the bounced light at: the most it
        // has shone, so that dimming, flicker and changes of colour need no ray cast again (w: the bit
        // a probe marks it by, its own for 32 lamps in a row).
        private static readonly List<Light> s_lamps = new List<Light>();
        private static readonly Dictionary<Light, Vector4> s_shone = new Dictionary<Light, Vector4>();
        private static readonly List<Vector4> s_now = new List<Vector4>();
        private static int s_ids;
        // every point light there is (kept while off too, so turning GI on finds those already
        // there), and those the things standing in the world hold: the rest can move
        private static readonly HashSet<Light> s_seen = new HashSet<Light>();
        private static readonly HashSet<Light> s_standing = new HashSet<Light>();
        private static readonly List<Vector4> s_movers = new List<Vector4>();

        internal static void Seen(Light light)
        {
            if (light == null || light.type != LightType.Point || ZNetView.m_forceDisableInit || !s_seen.Add(light)) return;
            // lights that are gone are dropped each time the list has doubled, on or off
            if (s_seen.Count < s_tidyAt) return;
            s_seen.RemoveWhere(Gone);
            s_tidyAt = Math.Max(64, s_seen.Count * 2);
        }
        private static int s_tidyAt = 64;
        private static readonly Dictionary<Vector2Int, Ground> s_ground = new Dictionary<Vector2Int, Ground>();

        private static readonly AccessTools.FieldRef<Heightmap, List<float>> Heights = AccessTools.FieldRefAccess<Heightmap, List<float>>("m_heights");
        private static readonly AccessTools.FieldRef<Heightmap, bool> Distant = AccessTools.FieldRefAccess<Heightmap, bool>("m_isDistantLod");

        private static Camera s_camera;
        private static CommandBuffer s_pass, s_shine;
        private static int s_width, s_height;

        // Valheim lets a fifth of the sun and moon through their shadows, to stand in for bounced
        // light. With the light really bounced that counts twice and reaches into roofed rooms.
        private static Light s_sun;
        private static float s_sunShade;

        private static Light Sun => EnvMan.instance != null ? EnvMan.instance.m_dirLight : s_menu != null ? s_menu.m_dirLight : null;

        private static void FullShade()
        {
            Light sun = Sun;
            if (sun != s_sun) GiveShadeBack();
            if (sun == null || sun.shadowStrength == 1f) return;
            s_sun = sun;
            s_sunShade = sun.shadowStrength;
            sun.shadowStrength = 1f;
        }

        private static void GiveShadeBack()
        {
            if (s_sun != null) s_sun.shadowStrength = s_sunShade;
            s_sun = null;
            s_skyPerUp = Color.black; // Valheim sets the sun's colour again itself
        }

        // Valheim's sun is open sun with its sky already in it. With GI's solid shadows the sky is a
        // light of its own, in the colour Valheim draws it (SkyTone.cs), as bright as the ambient light and
        // the share of sun Valheim lets through shadows, and the sun gives up that much brightness (SkyRuntime.Split). Valheim sets the sun afresh
        // before each call.
        private static Color s_skyPerUp;
        private static Color SkyLight => SkyRuntime.Toned(RenderSettings.ambientLight, SkyTone.Now);

        private static void ShareSun()
        {
            if (s_sun == null || s_pass == null) return;
            if (s_sun.intensity <= 0f) { s_skyPerUp = Color.black; return; }
            SkyRuntime.Split(s_sun.color * s_sun.intensity, SkyLight,
                (1f - s_sunShade), out Color direct, out s_skyPerUp);
            s_sun.color = direct / s_sun.intensity;
        }

        [HarmonyPatch(typeof(EnvMan), "SetEnv")]
        private static class SunSet
        {
            private static void Postfix(EnvMan __instance)
            {
                ShareSun();
            }
        }

        // shbench's "gi" off runs: GI is put aside, what it built is kept
        internal static bool BenchOff = false;
        internal static bool Busy => s_run != null && !BenchOff && !s_run.Idle;

        internal static void Apply()
        {
            bool wanted = Plugin.ImprovedGI.Value && Plugin.UseShader.Value && !BenchOff;
            if (wanted && s_run == null) Start();
            GiParticles.Set(wanted && s_run != null);
            if (!wanted)
            {
                // the benchmark's off phase keeps what was built, like the shadow maps
                if (Plugin.ImprovedGI.Value && (Plugin.BenchKeepMaps || BenchOff)) Detach();
                else Stop();
            }
        }

        private static bool Load()
        {
            if (s_apply != null) return true;
            using (Stream stream = typeof(Sky).Assembly.GetManifestResourceStream(BundleResource))
            {
                if (stream == null) return false;
                var bytes = new byte[stream.Length];
                for (int at = 0; at < bytes.Length;)
                {
                    int got = stream.Read(bytes, at, bytes.Length - at);
                    if (got <= 0) return false;
                    at += got;
                }
                AssetBundle bundle = AssetBundle.LoadFromMemory(bytes);
                if (bundle == null) return false;
                foreach (ComputeShader cs in bundle.LoadAllAssets<ComputeShader>())
                    if (cs.name == "WireSkyGrid") s_grid = cs;
                    else if (cs.name == "WireSkyFill") s_fill = cs;
                    else if (cs.name == "WireGiAt") GiPoints.Shader = cs;
                foreach (Shader s in bundle.LoadAllAssets<Shader>())
                    if (s.name == "Hidden/WireSkyApply") s_apply = s;
            }
            return s_grid != null && s_fill != null && s_apply != null && s_apply.isSupported;
        }

        private static void Start()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback || !Load())
            {
                Plugin.Log.LogError("Improved GI: shaders not found or not supported. Valheim's ambient light stays.");
                return;
            }
            s_run = new SkyRuntime(s_grid, s_fill, s_apply, GroundRow) { MapPool = ShadowCache.MapPool, Shared = Instancing.Shape };
            s_relamp = true;
            // what is already standing
            foreach (Heightmap map in UnityEngine.Object.FindObjectsByType<Heightmap>(FindObjectsSortMode.None)) GroundChanged(map);
            foreach (ZNetView view in UnityEngine.Object.FindObjectsByType<ZNetView>(FindObjectsSortMode.None)) s_new.Add(view);
            s_menuNew = true;
            s_driver = new GameObject("WireSky").AddComponent<Driver>();
            UnityEngine.Object.DontDestroyOnLoad(s_driver.gameObject);
            Camera.onPreRender += PreRender;
        }

        internal static void Stop()
        {
            if (s_run == null) return;
            Camera.onPreRender -= PreRender;
            Detach();
            GiClear.Release();
            s_run.Dispose();
            s_run = null;
            SkyTone.Release();
            GroundColour.Release();
            foreach (SkyThing t in UnityEngine.Object.FindObjectsByType<SkyThing>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                UnityEngine.Object.Destroy(t);
            foreach (LightWatch w in UnityEngine.Object.FindObjectsByType<LightWatch>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                UnityEngine.Object.Destroy(w);
            if (s_driver != null) UnityEngine.Object.Destroy(s_driver.gameObject);
            s_driver = null;
            s_new.Clear(); s_yours.Clear(); s_changed.Clear(); s_doors.Clear(); s_afloat.Clear(); s_ground.Clear(); s_lit.Clear(); s_points.Clear(); s_lamps.Clear(); s_shone.Clear(); s_standing.Clear(); s_movers.Clear();
        }

        // ---- the ground ----
        private static Vector2Int ZoneOf(float x, float z) => new Vector2Int(Mathf.RoundToInt((x - s_zoneFrom.x) / s_zone), Mathf.RoundToInt((z - s_zoneFrom.y) / s_zone));

        // A row of GI's columns: how high the ground is and its colour. Neighbours are nearly always in
        // the same zone, so it's looked up again only when that changes.
        private static void GroundRow(float[] heights, uint[] tints, int at, int count, int first, float cell, float z)
        {
            Ground g = null;
            var last = new Vector2Int(int.MinValue, 0);
            for (int k = 0; k < count; k++)
            {
                float x = (first + k + 0.5f) * cell;
                Vector2Int zone = ZoneOf(x, z);
                if (zone != last) { last = zone; s_ground.TryGetValue(zone, out g); }
                heights[at + k] = g == null ? float.MinValue : HeightIn(g, x, z) - 0.01f;
                tints[at + k] = g == null ? 0u : TintIn(g, x, z);
            }
        }

        private static float HeightIn(Ground g, float x, float z)
        {
            int n = g.Width + 1;
            float u = Mathf.Clamp((x - g.At.x) / g.Scale + g.Width * 0.5f, 0f, g.Width - 0.001f);
            float v = Mathf.Clamp((z - g.At.z) / g.Scale + g.Width * 0.5f, 0f, g.Width - 0.001f);
            int i = (int)u, j = (int)v;
            u -= i; v -= j;
            float[] h = g.Heights;
            return g.At.y + Mathf.Lerp(Mathf.Lerp(h[j * n + i], h[j * n + i + 1], u), Mathf.Lerp(h[(j + 1) * n + i], h[(j + 1) * n + i + 1], u), v);
        }

        private static uint TintIn(Ground g, float x, float z)
        {
            float span = g.Width * g.Scale;
            if (g.Lava != null)
            {
                // the point Heightmap.GetVegetationMask reads
                int points = g.Width + 1;
                int px = Mathf.Clamp(Mathf.FloorToInt((x - g.At.x - 0.5f) / g.Scale + 0.5f + points / 2), 0, points - 1);
                int pz = Mathf.Clamp(Mathf.FloorToInt((z - g.At.z - 0.5f) / g.Scale + 0.5f + points / 2), 0, points - 1);
                if (g.Lava[pz * points + px]) return LavaLight;
            }
            const int across = GroundColour.Across;
            int i = Mathf.Clamp((int)(((x - g.At.x) / span + 0.5f) * across), 0, across - 1);
            int j = Mathf.Clamp((int)(((z - g.At.z) / span + 0.5f) * across), 0, across - 1);
            return SkyRuntime.Pack(g.Colours[j * across + i]);
        }

        // ground is solid from its surface down, so a new or lost zone changes everything below it
        private static void ZoneChanged(Ground g, float top)
        {
            var box = new Bounds();
            float half = g.Width * g.Scale * 0.5f;
            box.SetMinMax(new Vector3(g.At.x - half, -10000f, g.At.z - half), new Vector3(g.At.x + half, g.At.y + top, g.At.z + half));
            s_run.Dirty(box);
        }

        // Lava gives light of its own: what Valheim's terrain shader draws on a lava patch with no
        // light on it (0.263 0.022 0, linear), thirty times over, or it barely shows on dark stone.
        // The top byte says how strong, in 16ths (WireSkyGrid's Glow).
        private const uint LavaLight = 255u | 83u << 8 | 126u << 24;
        private static readonly AccessTools.FieldRef<Heightmap, Texture2D> PaintMask = AccessTools.FieldRefAccess<Heightmap, Texture2D>("m_paintMask");

        // which of the zone's paint mask points are lava, as Heightmap.IsLava tells; null: none
        private static bool[] LavaIn(Heightmap map)
        {
            Texture2D paint = PaintMask(map);
            Vector3 at = map.transform.position;
            float half = map.m_width * map.m_scale * 0.5f;
            bool ash = false;
            for (int k = 0; k < 5 && !ash; k++) // the corners and the middle
                ash = map.GetBiome(at + (k == 4 ? Vector3.zero : new Vector3((k & 1) * 2 - 1, 0f, (k & 2) - 1) * half)) == Heightmap.Biome.AshLands;
            if (!ash || !paint) return null;
            Color32[] mask = paint.GetPixels32();
            bool[] lava = null;
            for (int i = 0; i < mask.Length; i++)
            {
                if (mask[i].a <= 153 || map.GetBiome(map.VertexMaskToWorld(i % paint.width, i / paint.width)) != Heightmap.Biome.AshLands) continue;
                if (lava == null) lava = new bool[mask.Length];
                lava[i] = true;
            }
            return lava;
        }

        private static void GroundChanged(Heightmap map)
        {
            if (s_run == null || map == null || !map.gameObject.activeInHierarchy || Distant(map)) return;
            List<float> heights = Heights(map);
            int n = map.m_width + 1;
            if (heights == null || heights.Count < n * n) return;
            var now = new Ground { Map = map, Heights = heights.ToArray(), At = map.transform.position, Width = map.m_width, Scale = map.m_scale };
            now.Lava = LavaIn(map);
            SkyRuntime run = s_run;
            if (!map.TryGetComponent(out MeshFilter mesh) || !map.TryGetComponent(out MeshRenderer renderer)) return;
            if (GroundColour.Draw(mesh.sharedMesh, renderer.sharedMaterial, map.transform.localToWorldMatrix, now.At, now.Width * now.Scale, colours =>
                {
                    s_drawing--;
                    if (run != s_run || map == null || !map.gameObject.activeInHierarchy || colours == null) return; // GI went off, or the zone is gone
                    now.Colours = colours;
                    GroundReady(now);
                })) s_drawing++;
        }

        // A zone's shape and colours are both in: hand GI what changed.
        private static void GroundReady(Ground now)
        {
            int n = now.Width + 1;
            if (s_ground.Count == 0)
            {
                s_zone = now.Width * now.Scale;
                s_zoneFrom = new Vector2(now.At.x, now.At.z);
            }
            Vector2Int key = ZoneOf(now.At.x, now.At.z);
            s_ground.TryGetValue(key, out Ground was);
            s_ground[key] = now;
            s_run.GroundMoved();
            if (was == null || was.Heights.Length != now.Heights.Length || was.At != now.At)
            {
                float top = float.MinValue;
                foreach (float h in now.Heights) top = Mathf.Max(top, h);
                ZoneChanged(now, top);
                return;
            }
            // only the vertices that moved or were painted, with the ground either side of them
            var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max = -min;
            for (int k = 0; k < now.Heights.Length; k++)
            {
                float a = was.Heights[k], b = now.Heights[k];
                if (a == b && !Repainted(was, now, k % n, k / n)) continue;
                float x = now.At.x + (k % n - now.Width * 0.5f) * now.Scale, z = now.At.z + (k / n - now.Width * 0.5f) * now.Scale;
                min = Vector3.Min(min, new Vector3(x - now.Scale, now.At.y + Mathf.Min(a, b), z - now.Scale));
                max = Vector3.Max(max, new Vector3(x + now.Scale, now.At.y + Mathf.Max(a, b), z + now.Scale));
            }
            if (min.x > max.x) return;
            var box = new Bounds();
            box.SetMinMax(min, max);
            s_run.Edited(box);
        }

        // is the ground another colour by this vertex, or lava where it wasn't
        private static bool Repainted(Ground was, Ground now, int x, int z)
        {
            const int across = GroundColour.Across;
            int i = Mathf.Min(x * across / now.Width, across - 1), j = Mathf.Min(z * across / now.Width, across - 1);
            Color32 a = was.Colours[j * across + i], b = now.Colours[j * across + i];
            if (a.r != b.r || a.g != b.g || a.b != b.b) return true;
            int k = z * (now.Width + 1) + x;
            return (was.Lava != null && was.Lava[k]) != (now.Lava != null && now.Lava[k]);
        }

        private static void GroundGone(Heightmap map)
        {
            if (s_run == null || map == null) return;
            Vector2Int key = ZoneOf(map.transform.position.x, map.transform.position.z);
            if (!s_ground.TryGetValue(key, out Ground g) || g.Map != map) return;
            s_ground.Remove(key);
            s_run.GroundMoved();
            ZoneChanged(g, s_zone);
        }

        // ---- what stands on it ----
        // Building pieces, trees, rocks and the like; not what walks, flies, sails or lies loose.
        private static bool Stands(GameObject go)
        {
            if (go.GetComponent<Character>() || go.GetComponent<ItemDrop>() || go.GetComponent<Fish>() || go.GetComponent<Projectile>() ||
                go.GetComponent<Ship>() || go.GetComponent<Vagon>()) return false;
            // a spawned effect (a hit's flash, a blast) is soon gone: its light is a moving one, not a lamp put up
            if ((go.GetComponent<TimedDestruction>() || go.GetComponent<Aoe>()) && !go.GetComponent<Piece>()) return false;
            // what Valheim sends the position of moves about (wisps, birds); leviathans are followed
            if (go.GetComponent<ZSyncTransform>() && !go.GetComponent<Piece>() && !go.GetComponent<Leviathan>()) return false;
            var body = go.GetComponent<Rigidbody>();
            return !body || body.isKinematic;
        }

        private static readonly List<MeshRenderer> s_renderers = new List<MeshRenderer>();
        private static readonly List<MeshRenderer> s_kept = new List<MeshRenderer>();
        private static readonly List<bool> s_groupOn = new List<bool>();
        private static readonly List<bool> s_groupFull = new List<bool>();

        internal static bool Running => s_run != null;
        private static readonly List<LODGroup> s_groups = new List<LODGroup>();

        // type: the kind of object, for the list kept per type (Parts.cs); 0 reads it as it is
        private static List<MeshRenderer> Renderers(GameObject go, int type)
        {
            Parts.Of(go, s_renderers, s_groups);
            Parts.Recipe recipe = Parts.LodsOf(type, true, s_renderers, s_groups);
            if (!Keep(recipe, type != 0)) Keep(Parts.Read(s_renderers, s_groups), false);
            s_renderers.Clear();
            s_renderers.AddRange(s_kept);
            s_kept.Clear();
            // a windmill's sails never stop turning: left out, not caught at one angle
            Windmill mill = go.GetComponent<Windmill>();
            if (mill && mill.m_propeller) s_renderers.RemoveAll(r => r.transform.IsChildOf(mill.m_propeller));
            return s_renderers;
        }

        // Of each LOD group the simplest level that's still a model: GI's cubes are no finer than 25 cm.
        // See-through things in full: a crystal wall's simple model is a solid cube.
        // Rocks in full: a big cliff's simple model bulges more than that past the drawn one, which then
        // lies inside the rock, in black patches. They have few triangles either way.
        // False: a model isn't the one the list was made from.
        private static bool Keep(Parts.Recipe recipe, bool check)
        {
            s_kept.Clear();
            s_groupOn.Clear();
            foreach (LODGroup group in s_groups) s_groupOn.Add(group.gameObject.activeInHierarchy);
            s_groupFull.Clear();
            for (int g = 0; g < s_groups.Count; g++) s_groupFull.Add(false);
            for (int i = 0; i < s_renderers.Count; i++)
            {
                Material m = recipe.In[i] != null ? s_renderers[i].sharedMaterial : null;
                if (!m || !m.shader || (m.renderQueue < 3000 && Reflections.Util.NameOf(m.shader) != "Custom/StaticRock")) continue;
                foreach ((int group, int mask) in recipe.In[i])
                    if ((mask & 1) != 0) s_groupFull[group] = true;
            }
            for (int i = 0; i < s_renderers.Count; i++)
            {
                MeshRenderer r = s_renderers[i];
                if (!r.gameObject.activeInHierarchy || !r.enabled || r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue;
                if (check && !Parts.Same(recipe, i, r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null)) return false;
                bool other = false;
                if (recipe.In[i] != null)
                    foreach ((int group, int mask) in recipe.In[i])
                        if (s_groupOn[group]) other = (mask & (1 << (s_groupFull[group] ? 0 : recipe.Simplest[group]))) == 0;
                if (!other) s_kept.Add(r);
            }
            return true;
        }

        private static readonly List<Collider> s_colliders = new List<Collider>();
        private static readonly List<SkyRuntime.BoxShape> s_boxes = new List<SkyRuntime.BoxShape>();

        // A building piece's colliders as boxes, mesh ones filled with boxes (SkyRuntime.Fill); none unless
        // every solid collider gives them. What can be walked through (garlands, rugs) is no wall.
        private static SkyRuntime.BoxShape[] Boxes(GameObject go, bool natural)
        {
            if (natural) return null;
            int nonsolid = LayerMask.NameToLayer("piece_nonsolid");
            go.GetComponentsInChildren(false, s_colliders);
            s_boxes.Clear();
            Windmill mill = go.GetComponent<Windmill>();
            Transform sails = mill ? mill.m_propeller : null;
            foreach (Collider c in s_colliders)
            {
                if (!c.enabled || c.isTrigger || c.gameObject.layer == nonsolid || sails && c.transform.IsChildOf(sails)) continue;
                if (c is BoxCollider box) s_boxes.Add(SkyRuntime.BoxOf(box.transform, box.center, box.size));
                else if (c is MeshCollider shaped && SkyRuntime.Fill(shaped.sharedMesh, shaped.transform.lossyScale) is (Vector3 centre, Vector3 size)[] parts)
                    foreach (var part in parts) s_boxes.Add(SkyRuntime.BoxOf(shaped.transform, part.centre, part.size));
                else return null;
            }
            return s_boxes.ToArray();
        }

        private static void Track(ZNetView view)
        {
            if (view == null || view.GetZDO() == null) return;
            GameObject go = view.gameObject;
            if (go.GetComponent<SkyThing>()) return;
            // what doesn't stand (carts, loose items, creatures) is only here for its lights
            if (!Stands(go))
            {
                foreach (Light light in go.GetComponentsInChildren<Light>(true)) Seen(light);
                GiClear.TakeMoving(go);
                return;
            }
            var t = go.AddComponent<SkyThing>();
            t.Natural = !go.GetComponent<Piece>();
            List<MeshRenderer> renderers = Renderers(go, Parts.TypeOf(view));
            t.Thing = s_run.Add(renderers, t.Natural, Boxes(go, t.Natural), s_yours.Contains(view));
            GiClear.Take(renderers);
            // leviathans ride the water and dive: followed (Drifted)
            if (go.GetComponent<Leviathan>() && (t.Body = go.GetComponentInChildren<MeshRenderer>()))
            {
                t.At = t.Body.bounds;
                s_afloat.Add(t);
            }
            // the point lights it carries, lit or not just now
            foreach (Light light in go.GetComponentsInChildren<Light>(true)) Holds(t, light);
            if (t.Lights.Count > 0) { s_lit.Add(t); s_relamp = true; }
        }

        private static void Holds(SkyThing t, Light light)
        {
            if (light.type != LightType.Point) return;
            t.Lights.Add(light);
            s_standing.Add(light);
            // LightLod and LightFlicker tell of on and off (Hooks.cs); the few without either are watched
            if (!light.GetComponent<LightLod>() && !light.GetComponent<LightFlicker>() && !light.GetComponent<LightWatch>())
                light.gameObject.AddComponent<LightWatch>();
        }

        // ---- the main menu ----
        // Its trees, rocks and fire are plain objects of the scene, none of them Valheim's networked
        // ones, and nothing there is built or broken: read once, as one thing.
        private static MenuScene s_menu;
        private static bool s_menuNew;
        private static float s_menuWater;
        private static Transform s_menuShot;
        private static GameObject s_menuThing;

        [HarmonyPatch(typeof(MenuScene), "Awake")]
        private static class MenuLoaded
        {
            private static void Postfix(MenuScene __instance) { s_menu = __instance; s_menuNew = true; }
        }

        private static void TrackMenu()
        {
            s_menuNew = false;
            s_menuWater = -1e9f;
            if (s_menuThing) UnityEngine.Object.Destroy(s_menuThing);
            if (s_menu == null) return;
            // the ground anew: scenery hidden in the menu leaves its own behind, in squares of another size
            foreach (Ground g in s_ground.Values) ZoneChanged(g, s_zone);
            s_ground.Clear();
            s_run.GroundMoved();
            foreach (Heightmap map in UnityEngine.Object.FindObjectsByType<Heightmap>(FindObjectsSortMode.None)) GroundChanged(map);
            var go = s_menuThing = new GameObject("WireSky menu");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, s_menu.gameObject.scene); // goes when the menu does
            var t = go.AddComponent<SkyThing>();
            t.Natural = true;
            var all = new List<MeshRenderer>();
            foreach (GameObject root in s_menu.gameObject.scene.GetRootGameObjects())
            {
                foreach (MeshRenderer r in Renderers(root, 0))
                {
                    string shader = r.sharedMaterial && r.sharedMaterial.shader ? Reflections.Util.NameOf(r.sharedMaterial.shader) : "";
                    if (shader == "Custom/Water") s_menuWater = r.transform.position.y;
                    // the ground is read from its heights, and the clouds stand round everything
                    else if (shader != "Custom/SkyObject" && shader != "Custom/Clouds" && !r.GetComponentInParent<Heightmap>() && !r.GetComponentInParent<Character>()) all.Add(r);
                }
                foreach (Light light in root.GetComponentsInChildren<Light>(true)) Holds(t, light);
            }
            t.Thing = s_run.Add(all, true);
            if (t.Lights.Count > 0) { s_lit.Add(t); s_relamp = true; }
        }

        // Lightning: a flickering light with no place, only a direction, that isn't the sun or moon.
        // Its direction is set after it wakes, so it is taken up at the end of the frame.
        private static Light s_flash;
        private static bool s_struck;

        internal static void Flickering(LightFlicker flicker)
        {
            Light light = flicker.GetComponent<Light>();
            if (light == null || light.type != LightType.Directional || light == Sun) return;
            s_flash = light;
            s_struck = true;
        }

        private static void Flash()
        {
            bool lit = s_flash != null && s_flash.isActiveAndEnabled;
            if (s_struck && lit) s_run.Strike(-s_flash.transform.forward);
            s_struck = false;
            s_run.Flashing(lit ? s_flash.color * s_flash.intensity : Color.black);
        }

        // the sun or moon, Valheim's ambient colour, and the point lights that are on round the player
        private static void Lighting(Vector3 player)
        {
            if (GiClear.Wanted(s_run.Idle) && Utils.GetMainCamera() is Camera eye) GiClear.Ask(eye.transform.position);
            bool read = s_relamp || (player - s_lampsFrom).sqrMagnitude > s_lampsRoom * s_lampsRoom;
            if (read)
            {
                s_relamp = false;
                s_lampsFrom = player;
                s_lampsRoom = float.MaxValue;
                s_points.Clear();
                s_maps.Clear();
                s_lamps.Clear();
                foreach (SkyThing t in s_lit)
                    foreach (Light light in t.Lights)
                    {
                        int had = s_points.Count;
                        if (light && light.isActiveAndEnabled)
                            s_lampsRoom = Mathf.Min(s_lampsRoom, Mathf.Abs(Vector3.Distance(light.transform.position, player) - (48f + ShadowCache.FullRange(light))));
                        Point(light, player, s_points);
                        if (s_points.Count == had) continue;
                        Map(light, s_maps);
                        Vector4 shines = s_points[s_points.Count - 1];
                        if (s_shone.TryGetValue(light, out Vector4 was)) was = new Vector4(Mathf.Max(was.x, shines.x), Mathf.Max(was.y, shines.y), Mathf.Max(was.z, shines.z), was.w);
                        else was = new Vector4(shines.x, shines.y, shines.z, s_ids++ & 31);
                        s_shone[light] = s_points[s_points.Count - 1] = was;
                        s_lamps.Add(light);
                    }
                if (s_shone.Count > 2 * s_lamps.Count + 32)
                {
                    // those gone or out of reach: forgotten, so a long session doesn't pile them up
                    var keep = new HashSet<Light>(s_lamps);
                    foreach (Light light in new List<Light>(s_shone.Keys))
                        if (!keep.Contains(light)) s_shone.Remove(light);
                }
            }
            Light sun = Sun;
            s_run.SkyPerUp = s_skyPerUp;
            s_run.Lighting(SkyLight, sun ? sun.color * sun.intensity : Color.black, sun ? -sun.transform.forward : Vector3.up, s_points, s_maps, !read);
            // what each shines this frame, flicker and all, and where its shadow cube is
            s_now.Clear();
            s_mapsNow.Clear();
            float come = 1f; // how far the least far of the lamps coming on has come
            for (int i = 0; i < s_lamps.Count; i++)
            {
                Light light = s_lamps[i];
                bool on = light && light.isActiveAndEnabled;
                s_now.Add(on ? (Vector4)(light.color * light.intensity).linear : Vector4.zero);
                Map(light, s_mapsNow);
                // its shadow map came, went or was drawn anew: lit by it from the next frame
                if (s_mapsNow[2 * i] != s_maps[2 * i] || s_mapsNow[2 * i + 1] != s_maps[2 * i + 1]) s_relamp = true;
                // Valheim grows a lamp's range as it lights it (s_points: two a lamp, its full range first)
                float full = s_points[2 * i].w;
                if (on && light.range < full && ShadowCache.ComingOn(light, player)) come = Mathf.Min(come, light.range / full);
            }
            s_run.Coming(come);
            s_run.Live(s_now);
            s_run.Maps(s_mapsNow);
        }

        private static readonly List<Vector4> s_maps = new List<Vector4>(), s_mapsNow = new List<Vector4>();

        // what SkyRuntime.Lighting takes about a light's shadow cube
        private static void Map(Light light, List<Vector4> into)
        {
            // A spot in a dungeon or cave is Valheim's daylight from outside: a hole in the roof, the way
            // out. The grid lets it fill its cone with nothing in its way (tier -2: WireSkyGrid, Light).
            if (light.type == LightType.Spot && Character.InInterior(light.transform.position))
            {
                Vector3 way = light.transform.forward;
                into.Add(new Vector4(way.x, way.y, way.z, Mathf.Cos(0.5f * light.spotAngle * Mathf.Deg2Rad)));
                into.Add(new Vector4(0f, -2f, 0f, 0f));
                return;
            }
            bool has = ShadowCache.MapOf(light, out Vector3 center, out float range, out int tier, out int cube, out int stamp);
            into.Add(has ? new Vector4(center.x, center.y, center.z, 1f / Mathf.Max(0.01f, range)) : Vector4.zero);
            into.Add(has ? new Vector4(cube, tier, stamp, 0f) : new Vector4(0f, -1f, 0f, 0f));
        }

        private static readonly AccessTools.FieldRef<LightFlicker, Vector3> HungAt = AccessTools.FieldRefAccess<LightFlicker, Vector3>("m_basePosition");

        private static void Point(Light light, Vector3 player, List<Vector4> into)
        {
            // (at no range it lights nothing: Valheim has it out, whatever else switches it on)
            if (!light || !light.isActiveAndEnabled || light.range <= 0f) return;
            Vector3 at = light.transform.position;
            float range = ShadowCache.FullRange(light); // one just lit is still growing
            if ((at - player).sqrMagnitude > (48f + range) * (48f + range)) return;
            // a flickering light's steady strength, not this frame's
            var flicker = ShadowCache.FlickerOf(light);
            // where it hangs, whether it sways or not (StationaryFireFlicker)
            if (flicker) { Vector3 hung = HungAt(flicker); at = light.transform.parent ? light.transform.parent.TransformPoint(hung) : hung; }
            float intensity = Full(light, flicker);
            if (intensity <= 0f) return;
            into.Add(new Vector4(at.x, at.y, at.z, range));
            into.Add((Vector4)(light.color * intensity).linear);
        }

        private static readonly AccessTools.FieldRef<EffectFade, Light> Faded = AccessTools.FieldRefAccess<EffectFade, Light>("m_light");
        private static readonly AccessTools.FieldRef<EffectFade, float> FadedTo = AccessTools.FieldRefAccess<EffectFade, float>("m_lightBaseIntensity");

        // How bright a lamp is once it is fully lit: what each frame's strength is scaled against. Read off one
        // half way through fading in, the rest of the fade would count many times over. A flash (a flicker that
        // runs out) has no such strength: its bounce follows it.
        private static float Full(Light light, LightFlicker flicker)
        {
            if (flicker) return flicker.m_ttl > 0f ? light.intensity : ShadowCache.FlickerBaseIntensity(flicker);
            EffectFade fade = light.GetComponentInParent<EffectFade>();
            return fade && Faded(fade) == light ? FadedTo(fade) : light.intensity;
        }

        // lights that nothing standing holds: carried, dropped, on a cart. Read every frame, as
        // they move; the grid only works them out again when one has.
        private static readonly System.Predicate<Light> Gone = light => !light;

        private static void Movers(Vector3 player)
        {
            s_movers.Clear();
            bool gone = false;
            foreach (Light light in s_seen)
            {
                if (!light) gone = true;
                else if (!s_standing.Contains(light)) Point(light, player, s_movers);
            }
            if (gone) { s_seen.RemoveWhere(Gone); s_standing.RemoveWhere(Gone); }
            s_run.Moving(s_movers);
        }

        private static void Read(SkyThing t)
        {
            if (t == null || t.Thing == null) return;
            List<MeshRenderer> renderers = Renderers(t.gameObject, Parts.TypeOf(t.GetComponent<ZNetView>()));
            // rooms and ruins that have come in since bring lamps of their own
            if (t.Again)
            {
                foreach (Light light in t.GetComponentsInChildren<Light>(true))
                    if (!t.Lights.Contains(light)) Holds(t, light);
                if (t.Lights.Count > 0) { s_lit.Add(t); s_relamp = true; }
            }
            if (!t.Again && SkyRuntime.Signature(renderers) == t.Thing.Signature) return;
            t.Again = false;
            bool yours = t.Mined;
            t.Mined = false;
            s_run.Remove(t.Thing, yours);
            t.Thing = s_run.Add(renderers, t.Natural, Boxes(t.gameObject, t.Natural), yours);
            GiClear.Take(renderers);
        }

        internal static void Changed(Component c)
        {
            if (s_run == null || c == null) return;
            var t = c.GetComponentInParent<SkyThing>();
            if (t != null) s_changed.Add(t);
        }

        internal static void LightsChanged() => s_relamp = true;

        // A ruin's or a camp's walls are loaded in the background and can land under an object that
        // was already read, empty: read it again. One not read yet takes them when it is.
        internal static void Arrived(Component at)
        {
            GiParticles.Arrived(at);
            if (s_run == null || at == null) return;
            var t = at.GetComponent<SkyThing>();
            if (t == null) return;
            t.Again = true;
            s_changed.Add(t);
        }

        [HarmonyPatch(typeof(LocationProxy), "SpawnLocation")]
        private static class LocationLoaded
        {
            private static void Postfix(LocationProxy __instance, bool __result) { if (__result) Arrived(__instance); }
        }

        [HarmonyPatch(typeof(DungeonGenerator), "Spawn")]
        private static class RoomsLoaded
        {
            private static void Postfix(DungeonGenerator __instance) => Arrived(__instance);
        }

        // a fire lit or put out is read the same frame, not at the next look round
        internal sealed class LightWatch : MonoBehaviour
        {
            private void OnEnable() => s_relamp = true;
            private void OnDisable() => s_relamp = true;
        }

        internal sealed class SkyThing : MonoBehaviour
        {
            internal SkyRuntime.Thing Thing;
            internal bool Natural, Again, Mined;
            internal MeshRenderer Body; // of one that moves by itself, and where it was read
            internal Bounds At;
            internal readonly List<Light> Lights = new List<Light>();
            private void OnDestroy()
            {
                // broken or felled, not just unloaded as you move away
                s_run?.Remove(Thing, !StreamingRemoval.IsUnloading(this));
                // a mined deposit's model is its own: nothing else will ever ask for it
                if (s_run != null && TryGetComponent(out MineRock5 _) && TryGetComponent(out MeshFilter filter) && filter.sharedMesh)
                    s_run.Forget(filter.sharedMesh);
                s_lit.Remove(this);
                s_relamp = true;
                s_afloat.Remove(this);
            }
        }

        private sealed class Driver : MonoBehaviour
        {
            private readonly List<SkyThing> _done = new List<SkyThing>();

            private void LateUpdate()
            {
                if (s_run == null) return;
                if (s_new.Count > 0)
                {
                    // (one object that can't be read must not stop GI for the rest, every frame after)
                    foreach (ZNetView view in s_new)
                        try { Track(view); } catch (System.Exception e) { Plugin.Log.LogError(e); }
                    s_new.Clear();
                    s_yours.Clear();
                }
                if (s_changed.Count > 0)
                {
                    foreach (SkyThing t in s_changed)
                        try { Read(t); } catch (System.Exception e) { Plugin.Log.LogError(e); }
                    s_changed.Clear();
                }
                // a mod can build the menu's scenery anew (MenuScenes): the camera's marker moves with it
                Transform shot = s_menu != null && FejdStartup.instance != null ? FejdStartup.instance.m_cameraMarkerMain : null;
                if (shot != s_menuShot) { s_menuShot = shot; s_menuNew = true; }
                if (s_menuNew) TrackMenu();
                if (s_doors.Count > 0) Doors();
                if (s_afloat.Count > 0) Drifted();
                Player player = Player.m_localPlayer;
                Camera camera = Utils.GetMainCamera();
                // round you, or round the camera in the main menu
                if (!Plugin.UseShader.Value || BenchOff || camera == null || player == null && s_menu == null) { Detach(); SkyTone.Clear(); return; }
                Vector3 at = player != null ? player.transform.position : camera.transform.position;
                SkyTone.Frame(camera, Sun);
                Lighting(at);
                Movers(at);
                Flash();
                s_run.Water = ZoneSystem.instance ? ZoneSystem.instance.m_waterLevel : s_menu != null ? s_menuWater : -1e9f;
                s_run.Hidden = ShadowCache.ScreenOpaque(); // Shadows finishes its maps behind it too
                // behind the loading screen the ground's colours are waited for, so it's filled once
                s_run.Hold = player != null && player.IsTeleporting() || s_run.Hidden && s_drawing > 0;
                s_run.Tick(at);
                Attach(camera);
                if (s_pass != null) FullShade();
            }

            // read again each time one has moved a cell of GI's finest grid since
            private void Drifted()
            {
                const float Step = SkyRuntime.FinestCell * SkyRuntime.FinestCell;
                foreach (SkyThing t in s_afloat)
                {
                    if (t == null || !t.Body) continue;
                    Bounds now = t.Body.bounds;
                    if ((now.min - t.At.min).sqrMagnitude < Step && (now.max - t.At.max).sqrMagnitude < Step) continue;
                    t.At = now;
                    Read(t);
                }
            }

            // a swinging door is read once it has stopped
            private void Doors()
            {
                _done.Clear();
                foreach (var pair in s_doors)
                {
                    if (pair.Key == null) { _done.Add(pair.Key); continue; }
                    if (Time.frameCount - pair.Value < 2) continue; // the swing starts the frame after it is asked for
                    var animator = pair.Key.GetComponentInChildren<Animator>();
                    if (animator && animator.runtimeAnimatorController && (animator.IsInTransition(0) || animator.GetCurrentAnimatorStateInfo(0).normalizedTime < 1f)) continue;
                    Read(pair.Key);
                    _done.Add(pair.Key);
                }
                foreach (SkyThing t in _done) s_doors.Remove(t);
            }
        }

        // ---- the pass ----
        private static void Attach(Camera camera)
        {
            // the pass blends into an HDR light buffer
            if (!camera.allowHDR || camera.actualRenderingPath != RenderingPath.DeferredShading) { Detach(); return; }
            if (s_camera == camera && s_width == camera.pixelWidth && s_height == camera.pixelHeight) { Shine(); return; }
            Detach();
            s_camera = camera;
            s_width = camera.pixelWidth;
            s_height = camera.pixelHeight;
            s_pass = s_run.Commands(s_width, s_height);
            camera.AddCommandBuffer(CameraEvent.BeforeReflections, s_pass);
            Shine();
            AmbientOcclusion.ForGI(camera);
        }

        // The sky's shine in the reflections buffer, shut out where its light doesn't come. The water's reflections
        // pass, over solid surfaces, puts what's round each spot there as bright as it finds that buffer.
        private static void Shine()
        {
            if (s_shine != null) return;
            s_shine = s_run.ShineCommands();
            s_camera.AddCommandBuffer(CameraEvent.AfterReflections, s_shine);
        }

        // behind whatever else was put at that point since
        internal static void ShineLast()
        {
            if (s_shine == null || s_camera == null) return;
            s_camera.RemoveCommandBuffer(CameraEvent.AfterReflections, s_shine);
            s_camera.AddCommandBuffer(CameraEvent.AfterReflections, s_shine);
        }

        private static void Detach()
        {
            GiveShadeBack();
            SkyRuntime.Off();
            GiClear.GiveBack();
            if (s_pass == null) return;
            AmbientOcclusion.ForGI(null);
            if (s_camera != null)
            {
                s_camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, s_pass);
                if (s_shine != null) s_camera.RemoveCommandBuffer(CameraEvent.AfterReflections, s_shine);
            }
            s_shine?.Release();
            s_shine = null;
            s_pass.Release();
            s_pass = null;
            s_camera = null;
        }

        private static void PreRender(Camera camera)
        {
            if (camera != s_camera || s_run == null) return;
            s_run.Frame(camera, RenderSettings.ambientLight, 1f, SkyLight);
        }

        // ---- what changes ----
        // Shadows' own hooks call these, where it sees the same changes
        internal static void Appeared(ZNetView view)
        {
            if (s_run == null) return;
            s_new.Add(view);
            if (ShadowCache.Yours) s_yours.Add(view);
        }

        internal static void Swung(Door door)
        {
            if (s_run == null) return;
            var t = door.GetComponent<SkyThing>();
            if (t != null) s_doors[t] = Time.frameCount;
        }

        // a rock mined down: its one model is made again in place
        internal static void Remade(MineRock5 rock)
        {
            if (s_run == null) return;
            var filter = rock.GetComponent<MeshFilter>();
            if (filter) s_run.Forget(filter.sharedMesh);
            var t = rock.GetComponent<SkyThing>();
            if (t == null) return;
            t.Again = true;
            t.Mined = true;
            s_changed.Add(t);
        }

        // after the mesh, and also when only the paint changed
        [HarmonyPatch(typeof(Heightmap), "Regenerate")]
        private static class Reshaped
        {
            private static void Postfix(Heightmap __instance) => GroundChanged(__instance);
        }

        [HarmonyPatch(typeof(Heightmap), "OnDestroy")]
        private static class Unloaded
        {
            private static void Prefix(Heightmap __instance) => GroundGone(__instance);
        }
    }
}
