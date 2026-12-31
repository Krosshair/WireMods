using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

// A canvas with Valheim's own UI prefabs on it, photographed frame by frame. No play mode: everything is
// posed by hand and the canvas is rebuilt before each picture.
public static class Stage
{
    const string Bundles = "D:/SteamLibrary/steamapps/common/Valheim/valheim_Data/StreamingAssets/SoftRef/Bundles/";
    public const string UI = "Assets/V/UI/prefabs/IngameGui/";
    public static StreamWriter Log;
    static readonly string[] WantedFonts = { "Valheim-AveriaSansLibre", "Valheim-AveriaSerifLibre", "Valheim-Norsebold" };
    public static readonly Dictionary<string, TMP_FontAsset> fonts = new Dictionary<string, TMP_FontAsset>();
    static readonly Dictionary<string, Material> materials = new Dictionary<string, Material>();
    public static Camera Cam;
    public static RectTransform Root;
    static RenderTexture rt;
    static Texture2D read, made;

    // The exported shaders are empty shells, so every material is swapped for the game's own of the same name.
    public static void LoadMaterials(params string[] wanted)
    {
        AssetBundle.UnloadAllAssetBundles(true);
        materials.Clear();
        fonts.Clear();
        var missing = new HashSet<string>(wanted);
        foreach (var file in Directory.GetFiles(Bundles).OrderByDescending(f => f.EndsWith("8d5dbad8") || f.EndsWith("9fe0899c")))
        {
            if (missing.Count == 0 && WantedFonts.All(fonts.ContainsKey)) break;
            var bundle = AssetBundle.LoadFromFile(file);
            if (bundle == null) continue;
            foreach (var path in bundle.GetAllAssetNames())
            {
                bool isFont = path.ToLower().Contains("valheim_fonts/");
                var name = Path.GetFileNameWithoutExtension(path);
                if (!isFont && !(path.ToLower().EndsWith(".mat") && missing.Contains(name))) continue;
                foreach (var asset in bundle.LoadAssetWithSubAssets(path))
                {
                    if (asset is TMP_FontAsset font && !fonts.ContainsKey(font.name)) { fonts[font.name] = font; Log.WriteLine("font " + font.name); }
                    var mat = asset as Material;
                    // a font's own material carries the font's name or "<name> Material"
                    var key = mat == null ? null : missing.FirstOrDefault(w => mat.name == w || mat.name == w + " Material" || (name == w && !path.ToLower().EndsWith(".png")));
                    if (key == null) continue;
                    materials[key] = mat;
                    missing.Remove(key);
                    Log.WriteLine($"material {key} <- {Path.GetFileName(file)} '{mat.name}' {mat.shader.name}");
                }
            }
        }
        foreach (var m in missing) Log.WriteLine("material missing " + m);
        foreach (var bundle in AssetBundle.GetAllLoadedAssetBundles().Where(b => b.name != null).ToArray())
            if (bundle.GetAllAssetNames().Any(n => n.ToLower().Contains("valheim_fonts/"))) bundle.LoadAllAssets();
        foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            if (!fonts.ContainsKey(f.name)) fonts[f.name] = f;
        AssetDatabase.Refresh();
        foreach (var name in WantedFonts)
            if (!fonts.ContainsKey(name)) fonts[name] = MakeFont(name);
        Log.WriteLine("fonts: " + string.Join(", ", fonts.Keys));
    }

    public static Material Real(string name) => materials.TryGetValue(name, out var m) ? m : null;

    public static void Fix(GameObject go)
    {
        foreach (var image in go.GetComponentsInChildren<Image>(true))
            if (!image.GetComponent<Pad>()) image.gameObject.AddComponent<Pad>();
        foreach (var g in go.GetComponentsInChildren<Graphic>(true))
        {
            if (g is TMP_Text text)
            {
                var wanted = text.fontSharedMaterial ? text.fontSharedMaterial.name : null;
                if (text.font && fonts.TryGetValue(text.font.name, out var font)) text.font = font;
                var want = wanted == null ? null : Real(wanted) ?? Real(wanted.Replace(" Material", "")) ?? (text.font ? text.font.material : null);
                if (want) text.fontSharedMaterial = want;
                continue;
            }
            var m = g.material;
            if (m && m != g.defaultMaterial)
            {
                var real = Real(m.name);
                g.material = real ? real : null;
            }
        }
    }

    public static void Build(float width, float height, float zoom)
    {
        EditorUtility.UnloadUnusedAssetsImmediate();
        var canvas = new GameObject("canvas", typeof(Canvas)).GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.referencePixelsPerUnit = 50;
        canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
        Root = (RectTransform)canvas.transform;
        Root.sizeDelta = new Vector2(width, height);
        Root.position = Vector3.zero;
        Cam = new GameObject("cam").AddComponent<Camera>();
        Cam.orthographic = true;
        Cam.orthographicSize = height / 2;
        Cam.transform.position = new Vector3(0, 0, -1000);
        Cam.nearClipPlane = 1;
        Cam.farClipPlane = 2000;
        Cam.clearFlags = CameraClearFlags.SolidColor;
        Cam.backgroundColor = new Color(0.05f, 0.04f, 0.035f, 1);
        canvas.worldCamera = Cam;
        int w = Mathf.RoundToInt(width * zoom), h = Mathf.RoundToInt(height * zoom);
        rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
        Cam.targetTexture = rt;
        read = new Texture2D(w, h, TextureFormat.RGBA32, false);
        made = new Texture2D(w, h, TextureFormat.RGBA32, false);
    }

    // The game's own font files, drawn into an atlas the way its font assets are (48 pt, 10 padding).
    static TMP_FontAsset MakeFont(string name)
    {
        var path = Directory.GetFiles("Assets/Fonts", name + ".*").First(f => !f.EndsWith(".meta"));
        var font = TMP_FontAsset.CreateFontAsset(AssetDatabase.LoadAssetAtPath<Font>(path.Replace('\\', '/')), 48, 10,
            UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024);
        font.name = name;
        font.TryAddCharacters(new string(Enumerable.Range(32, 95).Select(c => (char)c).ToArray()));
        // the export's copy of the game's font asset holds no glyphs, but it has the game's spacing, bold weight,
        // line heights and kerning; a font made from the .ttf alone sets text wider than the game does
        var game = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>($"Assets/V/Resources/fonts & materials/valheim_fonts/{name}.asset");
        if (game)
        {
            font.faceInfo = game.faceInfo;
            font.normalStyle = game.normalStyle;
            font.normalSpacingOffset = game.normalSpacingOffset;
            font.boldStyle = game.boldStyle;
            font.boldSpacing = game.boldSpacing;
            font.italicStyle = game.italicStyle;
            font.tabSize = game.tabSize;
            font.fontFeatureTable.glyphPairAdjustmentRecords.Clear();
            font.fontFeatureTable.glyphPairAdjustmentRecords.AddRange(game.fontFeatureTable.glyphPairAdjustmentRecords);
            font.ReadFontAssetDefinition();
        }
        else Log.WriteLine(name + ": no game font asset, spacing is TextMeshPro's default");
        foreach (var variant in new[] { name, name + " - Outline", name + " - Outline (Thin)" })
        {
            var mat = Real(variant);
            if (!mat) continue;
            mat.SetTexture("_MainTex", font.atlasTexture);
            mat.SetFloat("_TextureWidth", 1024);
            mat.SetFloat("_TextureHeight", 1024);
            mat.SetFloat("_GradientScale", 11);
        }
        font.material = Real(name);
        return font;
    }

    static float[] toLinear;

    static Color32[] Grab(Color back)
    {
        Cam.backgroundColor = back;
        Cam.Render();
        RenderTexture.active = rt;
        read.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        read.Apply();
        RenderTexture.active = null;
        return read.GetPixels32();
    }

    // Drawn over black and over white: the difference is what showed through, mixed in linear light.
    public static void Shoot(string file)
    {
        if (toLinear == null) toLinear = Enumerable.Range(0, 256).Select(i => Mathf.GammaToLinearSpace(i / 255f)).ToArray();
        foreach (var t in Root.GetComponentsInChildren<TMP_Text>()) t.ForceMeshUpdate();
        Canvas.ForceUpdateCanvases();
        var black = Grab(Color.black);
        var white = Grab(Color.white);
        for (int i = 0; i < black.Length; i++)
        {
            float a = Mathf.Clamp01(1 - (toLinear[white[i].g] - toLinear[black[i].g]));
            if (a < .004f) { black[i] = new Color32(0, 0, 0, 0); continue; }
            var c = new Color(toLinear[black[i].r] / a, toLinear[black[i].g] / a, toLinear[black[i].b] / a).gamma;
            c.a = a;
            black[i] = c;
        }
        made.SetPixels32(black);
        File.WriteAllBytes(file, made.EncodeToPNG());
    }

    // ---- placing things, in canvas units from the top left ----

    public static RectTransform Place(Transform parent, string name, float x, float y, float w, float h)
    {
        var r = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        r.SetParent(parent, false);
        r.anchorMin = r.anchorMax = new Vector2(0, 1);
        r.pivot = new Vector2(.5f, .5f);
        r.sizeDelta = new Vector2(w, h);
        r.anchoredPosition = new Vector2(x + w / 2, -y - h / 2);
        return r;
    }

    public static GameObject Spawn(string prefab, Transform parent)
    {
        var p = AssetDatabase.LoadAssetAtPath<GameObject>(UI + prefab + ".prefab");
        var go = Object.Instantiate(p, parent, false);
        go.name = prefab;
        // the frames round a panel the gamepad is on, and its button hints
        foreach (var t in go.GetComponentsInChildren<Transform>(true))
            if (t.name == "selected_frame" || t.name.StartsWith("gamepad_hint")) t.gameObject.SetActive(false);
        Fix(go);
        return go;
    }

    // a sprite copied out of the export, by its path there
    public static Sprite At(string path) => AssetDatabase.LoadAllAssetsAtPath("Assets/V/" + path).OfType<Sprite>().First();

    public static void LoadPaddings()
    {
        foreach (var line in File.ReadAllLines("Assets/paddings.txt"))
        {
            var p = line.Split('|');
            Pad.Table[p[0]] = p.Skip(1).Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        }
    }

    public static Sprite Icon(string name) =>
        AssetDatabase.LoadAllAssetsAtPath($"Assets/V/Editor/GameElements/Items/_icons/{name}.asset").OfType<Sprite>().First();
}

