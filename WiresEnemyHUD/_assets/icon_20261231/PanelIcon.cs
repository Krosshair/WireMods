using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Object = UnityEngine.Object;

// Mod icons in one style: Valheim's inventory panel under the game's own light for a time of day, with a
// model from the game in front. Settings come from panel-icon.ps1 as environment variables.
public static class PanelIcon
{
    const string Bundles = "D:/SteamLibrary/steamapps/common/Valheim/valheim_Data/StreamingAssets/SoftRef/Bundles/";
    const string Environments = "D:/WireMods/ValheimSOURCE/ValheimProject/ExportedProject/Assets/Systems/_Environment.prefab";

    static void TextSettings()
    {
        if (Resources.Load<TMP_Settings>("TMP Settings")) return;
        Directory.CreateDirectory("Assets/Resources");
        AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<TMP_Settings>(), "Assets/Resources/TMP Settings.asset");
        AssetDatabase.SaveAssets();
    }

    public static void Setup() => PlayerSettings.colorSpace = ColorSpace.Linear;

    public static void Run()
    {
        var log = Arg("PI_LOG");
        try { Go(); File.WriteAllText(log, "done"); }
        catch (Exception e) { File.WriteAllText(log, e.ToString()); }
    }

    static string Arg(string name) => Environment.GetEnvironmentVariable(name) ?? "";
    static float Num(string name) => float.Parse(Arg(name), CultureInfo.InvariantCulture);
    static bool Flag(string name) => Arg(name) == "1";

    static Material lit;
    static Sprite wood, slot;
    static AssetBundle[] bundles;

    static void Go()
    {
        AssetBundle.UnloadAllAssetBundles(true);
        TextSettings();
        bundles = Directory.GetFiles(Bundles).Select(AssetBundle.LoadFromFile).Where(b => b).ToArray();
        PanelParts();

        int size = (int)Num("PI_CANVAS");
        var mode = Arg("PI_MODE");
        if (mode == "gradient")
        {
            // the panel at every hour, six to a row from midnight
            var sheet = new Color[size * 6 * size * 4];
            for (int hour = 0; hour < 24; hour++)
            {
                var tile = Panel(hour / 24f, size);
                for (int y = 0; y < size; y++)
                    Array.Copy(tile, y * size, sheet, ((3 - hour / 6) * size + y) * size * 6 + hour % 6 * size, size);
            }
            Write(Arg("PI_OUT"), sheet, size * 6, size * 4);
            return;
        }

        var back = Panel(Num("PI_TIME"), size);
        if (Arg("PI_MODEL") == "") { Write(Arg("PI_OUT"), back, size, size); return; }

        var model = new Model(Arg("PI_MODEL"), Arg("PI_PARTS"), Flag("PI_PARTICLES"));
        if (mode == "sheet" && Arg("PI_POSES") != "")
        {
            // rows are poses, columns are yaws
            File.WriteAllLines(Arg("PI_OUT") + ".clips.txt", model.Clips());
            var poses = Arg("PI_POSES").Split(';'); var yaws = Arg("PI_YAWS").Split(',').Select(float.Parse).ToArray();
            int C = yaws.Length, R = poses.Length;
            var sheet = new Color[size * C * size * R];
            for (int j = 0; j < R; j++)
            {
                var p = poses[j].Split('@');
                try { model.Pose(p[0], float.Parse(p[1], CultureInfo.InvariantCulture)); } catch (Exception e) { File.AppendAllText(Arg("PI_OUT") + ".clips.txt", poses[j] + ": " + e.Message + "\n"); continue; }
                for (int i = 0; i < C; i++)
                {
                    var tile = Plate(Compose(back, model.Shoot(yaws[i], Num("PI_PITCH"), Num("PI_ROLL")), size), size);
                    for (int y = 0; y < size; y++) Array.Copy(tile, y * size, sheet, ((R - 1 - j) * size + y) * size * C + i * size, size);
                }
            }
            Write(Arg("PI_OUT"), sheet, size * C, size * R);
            return;
        }
        if (Arg("PI_POSES") != "") { var p = Arg("PI_POSES").Split('@'); model.Pose(p[0], float.Parse(p[1], CultureInfo.InvariantCulture)); }
        if (mode == "sheet")
        {
            // the model from every 45 degrees of yaw, to pick an angle from
            var sheet = new Color[size * 4 * size * 2];
            for (int i = 0; i < 8; i++)
            {
                var tile = Compose(back, model.Shoot(i * 45, Num("PI_PITCH"), Num("PI_ROLL")), size);
                for (int y = 0; y < size; y++)
                    Array.Copy(tile, y * size, sheet, ((1 - i / 4) * size + y) * size * 4 + i % 4 * size, size);
            }
            Write(Arg("PI_OUT"), sheet, size * 4, size * 2);
            return;
        }
        var shot = model.Shoot(Num("PI_YAW"), Num("PI_PITCH"), Num("PI_ROLL"));
        foreach (int px in new[] { size, size * 4 })
            Write(px == size ? Arg("PI_OUT") : Arg("PI_OUT").Replace(".png", "_big.png"), Plate(Compose(Panel(Num("PI_TIME"), px), shot, px), px), px, px);
    }

    // ---- the panel

    static void PanelParts()
    {
        lit = bundles.Where(b => b.name.StartsWith("8d5dbad8")).SelectMany(b => b.LoadAllAssets<Material>()).First(m => m.name == "litpanel");
        foreach (var b in bundles.Where(b => b.name.StartsWith("9fe0899c"))) b.LoadAllAssets();
        // the editor doesn't bind the UI atlas's own sprites to it, so they are cut from its page here
        var page = Resources.FindObjectsOfTypeAll<Texture2D>().First(t => t.name.StartsWith("sactx-2-") && t.name.Contains("UIAtlas"));
        var copy = RenderTexture.GetTemporary(page.width, page.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        Graphics.Blit(page, copy); RenderTexture.active = copy;
        var atlas = new Texture2D(page.width, page.height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        atlas.ReadPixels(new Rect(0, 0, page.width, page.height), 0, 0); atlas.Apply();
        RenderTexture.active = null;
        Sprite Cut(Rect at, float border) => Sprite.Create(atlas, at, new Vector2(.5f, .5f), 50, 1, SpriteMeshType.FullRect, Vector4.one * border);
        wood = Cut(new Rect(289, 676, 295, 154), 10);
        slot = Cut(new Rect(869, 1520, 64, 64), 2);
    }

    // EnvMan's weighting of night, day, morning and evening. Time runs 0..1 from midnight, sunrise .25, sunset .75.
    static void Light(float f)
    {
        var text = File.ReadAllText(Environments);
        var block = Regex.Split(text, @"\r?\n  - m_name: ").Skip(1)
            .FirstOrDefault(b => b.Split('\n')[0].Trim().Equals(Arg("PI_WEATHER"), StringComparison.OrdinalIgnoreCase));
        if (block == null) throw new Exception("no weather called " + Arg("PI_WEATHER"));
        Color Colour(string key)
        {
            var m = Regex.Match(block, key + @": \{r: ([\d.e-]+), g: ([\d.e-]+), b: ([\d.e-]+)");
            float V(int i) => float.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
            return new Color(V(1), V(2), V(3));
        }
        float Value(string key) => float.Parse(Regex.Match(block, key + @": ([\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);

        float night = Mathf.Sqrt(Mathf.Max(1 - Mathf.Clamp01(f / .25f), Mathf.Clamp01((f - .75f) / .25f)));
        float day = Mathf.Sqrt(Mathf.Clamp01(1 - Mathf.Abs(f - .5f) / .25f));
        float morning = Mathf.Min(Mathf.Clamp01(1 - (f - .26f) / -.05f), Mathf.Clamp01(1 - (f - .26f) / .06f));
        float evening = Mathf.Min(Mathf.Clamp01(1 - (f - .74f) / -.06f), Mathf.Clamp01(1 - (f - .74f) / .05f));
        float n = 1 / (night + day + morning + evening);
        night *= n; day *= n; morning *= n; evening *= n;
        var sun = Colour("m_sunColorNight") * night;
        if (day > 0) sun += Colour("m_sunColorDay") * day + Colour("m_sunColorMorning") * morning + Colour("m_sunColorEvening") * evening;
        Shader.SetGlobalFloat("_LitUIEnabled", 1);
        Shader.SetGlobalColor("_SunColor", sun * (Value("m_lightIntensityDay") * day + Value("m_lightIntensityNight") * night));
        Shader.SetGlobalColor("_AmbientColor", Color.Lerp(Colour("m_ambColorNight"), Colour("m_ambColorDay"), day));
    }

    static Color[] Panel(float time, int size)
    {
        Light(time);
        var canvas = new GameObject("canvas", typeof(Canvas)).GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.referencePixelsPerUnit = 50;
        ((RectTransform)canvas.transform).sizeDelta = new Vector2(128, 128);
        Image Add(Sprite sprite, float inset)
        {
            var r = new GameObject("i", typeof(RectTransform)).GetComponent<RectTransform>();
            r.SetParent(canvas.transform, false);
            r.sizeDelta = new Vector2(128 - inset * 2, 128 - inset * 2);
            var image = r.gameObject.AddComponent<Image>();
            image.sprite = sprite; image.type = Image.Type.Sliced;
            return image;
        }
        Add(wood, 0).material = lit;
        Add(slot, 10).color = new Color(.1323529f, .1323529f, .1323529f, .5019608f);

        var cam = new GameObject("cam").AddComponent<Camera>();
        cam.orthographic = true; cam.orthographicSize = 64; cam.transform.position = new Vector3(0, 0, -1000);
        cam.nearClipPlane = 1; cam.farClipPlane = 2000;
        canvas.worldCamera = cam;
        Canvas.ForceUpdateCanvases();
        var pixels = Photograph(cam, size);
        Object.DestroyImmediate(cam.gameObject);
        Object.DestroyImmediate(canvas.gameObject);
        return pixels;
    }

    // ---- the nameplate: Valheim's HudBase (main.unity) with what Enemy HUD's code does to it, for a one star
    // greydwarf that has seen you. All in the HUD's own units, scaled as one.
    static Color[] Plate(Color[] under, int size)
    {
        const string mod = "D:/WireMods/WiresEnemyHUD/";
        Light(Num("PI_TIME"));
        var canvas = new GameObject("hud", typeof(Canvas)).GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace; canvas.referencePixelsPerUnit = 50;
        canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2 | AdditionalCanvasShaderChannels.TexCoord3 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
        ((RectTransform)canvas.transform).sizeDelta = new Vector2(128, 128);
        var hud = new GameObject("HudBase", typeof(RectTransform)).GetComponent<RectTransform>();
        hud.SetParent(canvas.transform, false); hud.sizeDelta = new Vector2(400, 52);
        hud.localScale = Vector3.one * (Num("PI_PLATE") / 2f); hud.anchoredPosition = new Vector2(0, Num("PI_PLATEY"));

        RectTransform Box(string name, float x, float y, float w, float h)
        {
            var b = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            b.SetParent(hud, false); b.sizeDelta = new Vector2(w, h); b.anchoredPosition = new Vector2(x, y);
            return b;
        }
        Image Pic(string name, float x, float y, float w, float h, Color colour, string file)
        {
            var image = Box(name, x, y, w, h).gameObject.AddComponent<Image>();
            image.color = colour;
            if (file != null)
            {
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                if (!t.LoadImage(File.ReadAllBytes(mod + file))) throw new Exception("no " + file);
                t.filterMode = FilterMode.Bilinear; t.wrapMode = TextureWrapMode.Clamp;
                image.sprite = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(.5f, .5f), 100);
            }
            return image;
        }
        // Valheim's font asset and the outline material its nameplates use
        T Find<T>(string name) where T : Object => bundles.Where(b => !b.isStreamedSceneAssetBundle && b.GetAllAssetNames().Any(n => Path.GetFileNameWithoutExtension(n).Equals(name, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(b => b.LoadAllAssets<T>()).FirstOrDefault(o => o.name == name)
            ?? Resources.FindObjectsOfTypeAll<T>().FirstOrDefault(o => o.name == name)
            ?? bundles.Where(b => !b.isStreamedSceneAssetBundle).SelectMany(b => b.LoadAllAssets<T>()).FirstOrDefault(o => o.name == name)
            ?? throw new Exception("not in the game's files: " + name);
        font = font ? font : Find<TMP_FontAsset>("Valheim-AveriaSerifLibre");
        ink = ink ? ink : Find<Material>("Valheim-AveriaSerifLibre - Outline");
        lithud = lithud ? lithud : Find<Material>("lithud");
        void Text(string words, float y, float w, float h, float points, Color colour)
        {
            var b = Box("text", 0, y, w, h); b.gameObject.SetActive(false);
            var t = b.gameObject.AddComponent<TextMeshProUGUI>();
            t.font = font; t.fontSharedMaterial = ink; t.text = words; t.fontSize = points; t.color = colour;
            t.fontStyle = FontStyles.Bold; t.alignment = TextAlignmentOptions.Center;
            t.enableAutoSizing = false; t.textWrappingMode = TextWrappingModes.NoWrap; t.overflowMode = TextOverflowModes.Overflow;
            b.gameObject.SetActive(true); t.ForceMeshUpdate(true, true);
            File.AppendAllText(Arg("PI_OUT") + ".text.txt", $"{words}: size {t.fontSize}, bounds {t.textBounds.size}, font {t.font.name}, material {t.fontSharedMaterial.name}, shader {t.fontSharedMaterial.shader.name}\n");
        }

        // Name: y 22, 16 points; the alerted red
        Text("Greydwarf", 22, 400, 52, 16, Alerted);
        // Health: 100 x 5 hung 20 below the top, doubled to 10 by the mod and moved down by half of what it grew
        const float barY = 26 - 20 - 2.5f;
        var dark = Pic("darken", 0, barY, 108, 18, new Color(0, 0, 0, .27450982f), null);
        dark.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/InputFieldBackground.psd"); dark.type = Image.Type.Sliced;
        Pic("bkg", 0, barY, 100, 10, new Color(.17647058f, .17647058f, .17647058f, 1), null);
        Pic("bar", 0, barY, 100, 10, new Color(1, .333f, .333f, 1), "_assets/render/barfill.png").material = lithud;
        Text("80", barY, 100, 10, 16 * .648f * 1.267f, Color.white);
        // level_2: (-41, -7), one star; the mod's row height -2 and the bar's extra 5
        const float rowY = -7 - 2 - 5;
        foreach (float x in new[] { -41f })
        {
            Pic("star", x, rowY, 15, 15, Color.black, "_assets/render/star32.png");
            Pic("star (1)", x, rowY, 12, 12, new Color(1, .81744426f, .33823532f, 1), "_assets/render/star16.png");
        }
        // icons from the bar's right end, a star's size and a 16 step: poison resisted, fire very weak
        void Icon(string kind, float x, Color32 tint)
        {
            Color c = tint;
            Pic(kind, x, rowY, 15, 15, new Color(0, 0, 0, c.a), "src/Assets/" + kind + ".png");
            Pic(kind + "_16", x, rowY, 12, 12, c, "src/Assets/" + kind + "_16.png");
        }
        Icon("fire", 50 - 7.5f, new Color32(255, 140, 40, 255));
        Icon("poison", 50 - 7.5f - 16, new Color32(124, 124, 124, 153));

        var cam = new GameObject("cam").AddComponent<Camera>();
        cam.orthographic = true; cam.orthographicSize = 64; cam.transform.position = new Vector3(0, 0, -1000);
        cam.nearClipPlane = 1; cam.farClipPlane = 2000; canvas.worldCamera = cam;
        Canvas.ForceUpdateCanvases();
        const int over = 4;
        var plate = Photograph(cam, size * over);
        Object.DestroyImmediate(cam.gameObject); Object.DestroyImmediate(canvas.gameObject);
        var made = new Color[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                Color sum = Color.clear; float a = 0;
                for (int j = 0; j < over; j++)
                    for (int i = 0; i < over; i++)
                    {
                        var p = plate[(y * over + j) * size * over + x * over + i]; var c = p.linear;
                        sum += new Color(c.r * p.a, c.g * p.a, c.b * p.a, 0); a += p.a;
                    }
                a /= over * over; sum /= over * over;
                var u = under[y * size + x]; var l = u.linear;
                var o = new Color(l.r * (1 - a) + sum.r, l.g * (1 - a) + sum.g, l.b * (1 - a) + sum.b).gamma;
                o.a = Mathf.Max(u.a, a); made[y * size + x] = o;
            }
        return made;
    }
    static TMP_FontAsset font; static Material ink, lithud;
    static readonly Color Alerted = new Color32(0xFF, 0x7A, 0x76, 255);

    // ---- the model

    class Model
    {
        Bounds bounds;
        GameObject root; List<Renderer> seen;
        readonly Light key, back, fill;
        readonly ParticleSystem[] particles;

        public Model(string name, string parts, bool withParticles)
        {
            var prefabs = bundles.SelectMany(b => b.GetAllAssetNames().Where(n => n.EndsWith(".prefab")).Select(n => (bundle: b, path: n))).ToList();
            var found = prefabs.Where(p => Path.GetFileNameWithoutExtension(p.path).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 0)
            {
                found = prefabs.Where(p => Path.GetFileNameWithoutExtension(p.path).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (found.Count != 1)
                    throw new Exception($"'{name}' matches {found.Count} prefabs. Use an exact name:\n"
                        + string.Join("\n", found.Select(p => Path.GetFileNameWithoutExtension(p.path)).Distinct().OrderBy(n => n)));
            }
            var copy = Object.Instantiate(found[0].bundle.LoadAsset<GameObject>(found[0].path));

            // only the nearest level of detail, and none of the damaged looks a building piece carries
            var hidden = new HashSet<Renderer>();
            foreach (var group in copy.GetComponentsInChildren<LODGroup>(true))
            {
                var lods = group.GetLODs();
                foreach (var r in lods.Skip(1).SelectMany(l => l.renderers)) if (r && !lods[0].renderers.Contains(r)) hidden.Add(r);
            }
            foreach (var t in copy.GetComponentsInChildren<Transform>(true))
                if (t.name.ToLowerInvariant() is "worn" or "broken")
                    foreach (var r in t.GetComponentsInChildren<Renderer>(true)) hidden.Add(r);

            // a fire's flames sit under "_enabled", which the game only switches on once it is lit
            if (withParticles)
                foreach (var t in copy.GetComponentsInChildren<Transform>(true))
                    if (t.name.StartsWith("_enabled")) t.gameObject.SetActive(true);

            var wanted = parts.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            var shown = new List<Renderer>();
            foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
            {
                bool particle = r is ParticleSystemRenderer;
                bool keep = !hidden.Contains(r) && r.gameObject.activeInHierarchy && (particle ? withParticles
                    : wanted.Length == 0 || wanted.Any(w => r.name.IndexOf(w.Trim(), StringComparison.OrdinalIgnoreCase) >= 0));
                r.enabled = keep;
                if (keep && !particle) shown.Add(r);
            }
            root = copy; seen = shown;
            // LevelEffects: the second level's look (one star), from Greydwarf.prefab
            foreach (var r in shown)
            {
                var ms = r.sharedMaterials.Select(m => m ? new Material(m) : m).ToArray();
                foreach (var m in ms) if (m && m.HasProperty("_Hue") && !m.name.StartsWith("eye")) { m.SetFloat("_Hue", -.06f); m.SetFloat("_Saturation", .1f); m.SetFloat("_Value", .05f); }
                r.sharedMaterials = ms;
            }
            if (shown.Count == 0) throw new Exception("nothing to show; parts are: "
                + string.Join(", ", copy.GetComponentsInChildren<Renderer>(true).Select(r => r.name)));
            bounds = shown[0].bounds;
            foreach (var r in shown) bounds.Encapsulate(r.bounds);
            particles = withParticles ? copy.GetComponentsInChildren<ParticleSystem>(true) : new ParticleSystem[0];
            foreach (var l in copy.GetComponentsInChildren<Light>(true)) l.enabled = false;

            // Shieldmaiden's lights: a warm key from the upper left with soft shadows, a cool rim, a faint fill
            QualitySettings.pixelLightCount = 8;
            QualitySettings.shadows = ShadowQuality.All; QualitySettings.shadowResolution = ShadowResolution.VeryHigh;
            QualitySettings.shadowDistance = 100; QualitySettings.shadowCascades = 1;
            Light Sun(Color colour, float intensity, float shadow)
            {
                var light = new GameObject("sun").AddComponent<Light>();
                light.type = LightType.Directional; light.color = colour; light.intensity = intensity;
                if (shadow > 0) { light.shadows = LightShadows.Soft; light.shadowStrength = shadow; light.shadowBias = .02f; light.shadowNormalBias = .2f; }
                return light;
            }
            key = Sun(new Color(1f, .9f, .76f), 1.3f, .7f);
            back = Sun(new Color(.58f, .72f, 1f), 1.2f, 0);
            fill = Sun(new Color(.74f, .8f, .95f), .4f, 0);
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(.66f, .7f, .82f);
            RenderSettings.ambientEquatorColor = new Color(.56f, .53f, .52f);
            RenderSettings.ambientGroundColor = new Color(.36f, .28f, .21f);
        }

        // stands in one of its own animations, at a moment of it
        public string[] Clips() => root.GetComponentInChildren<Animator>(true).runtimeAnimatorController.animationClips.Select(c => c.name + " " + c.length).Distinct().ToArray();
        public void Pose(string clip, float at)
        {
            var a = root.GetComponentInChildren<Animator>(true);
            var c = a.runtimeAnimatorController.animationClips.First(x => x.name == clip);
            a.applyRootMotion = false;
            c.SampleAnimation(a.gameObject, at * c.length);
            bool first = true;
            foreach (var r in seen)
            {
                if (!(r is SkinnedMeshRenderer s)) continue;
                s.updateWhenOffscreen = true;
                var baked = new Mesh(); s.BakeMesh(baked, true);
                foreach (var v in baked.vertices)
                {
                    var w = s.transform.TransformPoint(v);
                    if (first) { bounds = new Bounds(w, Vector3.zero); first = false; } else bounds.Encapsulate(w);
                }
            }
            bounds.Expand(.3f);
        }

        public Color[] Shoot(float yaw, float pitch, float roll)
        {
            const int size = 768;
            Shader.SetGlobalColor("_SunColor", Color.white);
            Shader.SetGlobalColor("_AmbientColor", RenderSettings.ambientLight);
            foreach (var p in particles) { p.useAutoRandomSeed = false; p.randomSeed = 7; p.Simulate(3f, false, true); }
            var look = Quaternion.Euler(pitch, yaw, roll);
            var cam = new GameObject("cam").AddComponent<Camera>();
            cam.fieldOfView = 12;
            float away = bounds.extents.magnitude * 1.15f / Mathf.Tan(cam.fieldOfView * .5f * Mathf.Deg2Rad);
            cam.transform.rotation = look;
            cam.transform.position = bounds.center - look * Vector3.forward * away;
            cam.nearClipPlane = away * .05f; cam.farClipPlane = away * 3;
            cam.depthTextureMode = DepthTextureMode.Depth;
            key.transform.rotation = look * Quaternion.Euler(34, -38, 0);
            back.transform.rotation = look * Quaternion.Euler(22, 145, 0);
            fill.transform.rotation = look * Quaternion.Euler(8, 52, 0);
            var pixels = Photograph(cam, size);
            Object.DestroyImmediate(cam.gameObject);
            return pixels;
        }
    }

    // ---- pictures

    // drawn over black and over white, which gives each pixel's opacity back
    static Color[] Photograph(Camera cam, int size)
    {
        var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 8 };
        cam.targetTexture = rt;
        cam.clearFlags = CameraClearFlags.SolidColor;
        Color[] Shot(Color behind)
        {
            cam.backgroundColor = behind;
            cam.Render();
            RenderTexture.active = rt;
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, size, size), 0, 0); t.Apply();
            return t.GetPixels();
        }
        var black = Shot(Color.black);
        var white = Shot(Color.white);
        for (int i = 0; i < black.Length; i++)
        {
            float a = 1 - Mathf.Clamp01(white[i].linear.g - black[i].linear.g);
            var c = black[i].linear;
            black[i] = a > .004f ? new Color(c.r / a, c.g / a, c.b / a).gamma : Color.clear;
            black[i].a = a;
        }
        RenderTexture.active = null; cam.targetTexture = null;
        return black;
    }

    // the render cropped to what is in it, fitted into a square of PI_SIZE in the middle, with a bloom
    // from Valheim's own settings (posteffect_presets/ingame: intensity 0.3, threshold 0.7, soft knee 0.7)
    static Color[] Compose(Color[] back, Color[] render, int size)
    {
        int n = Mathf.RoundToInt(Mathf.Sqrt(render.Length));
        int x0 = n, y0 = n, x1 = 0, y1 = 0;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                if (render[y * n + x].a > .5f) { x0 = Mathf.Min(x0, x); y0 = Mathf.Min(y0, y); x1 = Mathf.Max(x1, x); y1 = Mathf.Max(y1, y); }
        float w = x1 - x0 + 1, h = y1 - y0 + 1;
        float zoom = Num("PI_SIZE") * size / 256f / Mathf.Max(w, h);
        float left = (size - w * zoom) / 2, bottom = Arg("PI_BOTTOM") != "" ? Num("PI_BOTTOM") * size / 256f : (size - h * zoom) / 2;

        // each picture pixel is the average of the render pixels it covers, in linear light
        int taps = Mathf.Max(1, Mathf.CeilToInt(1 / zoom) * 2);
        var front = new Vector4[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                var sum = Vector4.zero;
                for (int j = 0; j < taps; j++)
                    for (int i = 0; i < taps; i++)
                    {
                        float sx = x0 + (x + (i + .5f) / taps - left) / zoom, sy = y0 + (y + (j + .5f) / taps - bottom) / zoom;
                        if (sx < 0 || sy < 0 || sx >= n || sy >= n) continue;
                        var p = render[(int)sy * n + (int)sx];
                        var c = p.linear;
                        sum += new Vector4(c.r * p.a, c.g * p.a, c.b * p.a, p.a);
                    }
                front[y * size + x] = sum / (taps * taps);
            }

        // cut at the slot's edge, as a bust
        float edge = 20 * size / 256f;
        for (int i = 0; i < front.Length; i++)
            if (i % size < edge || i % size >= size - edge || i / size < edge) front[i] = Vector4.zero;

        var glow = new Vector3[size * size];
        if (!Flag("PI_NOBLOOM"))
        {
            float threshold = Mathf.GammaToLinearSpace(.7f), knee = threshold * .7f;
            var bright = new Vector3[size * size];
            for (int i = 0; i < bright.Length; i++)
            {
                var v = (Vector3)front[i];
                float br = Mathf.Max(v.x, v.y, v.z), q = Mathf.Clamp(br - threshold + knee, 0, 2 * knee);
                bright[i] = v * (Mathf.Max(q * q / (4 * knee), br - threshold) / Mathf.Max(br, 1e-5f));
            }
            foreach (var sigma in new[] { 2f, 6f, 14f })
            {
                var soft = Blur(bright, size, sigma * size / 256f);
                for (int i = 0; i < glow.Length; i++) glow[i] += soft[i] * .3f;
            }
        }

        var made = new Color[size * size];
        for (int i = 0; i < made.Length; i++)
        {
            var under = back[i].linear;
            var f = front[i];
            var c = new Color(under.r * (1 - f.w) + f.x + glow[i].x, under.g * (1 - f.w) + f.y + glow[i].y, under.b * (1 - f.w) + f.z + glow[i].z);
            made[i] = c.gamma;
            made[i].a = Mathf.Max(back[i].a, f.w);
        }
        return made;
    }

    static Vector3[] Blur(Vector3[] a, int size, float sigma)
    {
        int r = Mathf.CeilToInt(sigma * 3);
        var k = new float[2 * r + 1];
        for (int i = -r; i <= r; i++) k[i + r] = Mathf.Exp(-i * i / (2 * sigma * sigma));
        float total = k.Sum();
        var across = new Vector3[a.Length];
        var done = new Vector3[a.Length];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                for (int i = -r; i <= r; i++)
                    across[y * size + x] += a[y * size + Mathf.Clamp(x + i, 0, size - 1)] * (k[i + r] / total);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                for (int i = -r; i <= r; i++)
                    done[y * size + x] += across[Mathf.Clamp(y + i, 0, size - 1) * size + x] * (k[i + r] / total);
        return done;
    }

    static void Write(string file, Color[] pixels, int width, int height)
    {
        var t = new Texture2D(width, height, TextureFormat.RGBA32, false);
        t.SetPixels(pixels); t.Apply();
        File.WriteAllBytes(file, t.EncodeToPNG());
    }
}
