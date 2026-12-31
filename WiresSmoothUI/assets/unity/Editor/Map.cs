using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

// The game's small minimap, drawing a world from its own cache, explored area and pins (../map, read only).
public static class Map
{
    const int Size = 2048;
    const float Metres = 12, Zoom = .03f;   // zoomed out one step or so, as a player would

    static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    static Texture2D Load(string file, TextureFormat format, bool linear)
    {
        var tex = new Texture2D(Size, Size, format, false, linear) { wrapMode = TextureWrapMode.Clamp };
        tex.LoadRawTextureData(File.ReadAllBytes("../map/" + file));
        tex.Apply();
        return tex;
    }

    public static void Fill(RectTransform small)
    {
        var spot = File.ReadAllText("../map/spot.txt").Split('\t');
        var centre = new Vector2(F(spot[0]) / Metres + Size / 2, F(spot[1]) / Metres + Size / 2) / Size;
        var uv = new Rect(centre.x - Zoom / 2, centre.y - Zoom / 2, Zoom, Zoom);

        var map = small.Find("map");
        var raw = map.GetComponent<RawImage>() ? map.GetComponent<RawImage>() : map.gameObject.AddComponent<RawImage>();
        var mat = new Material(Stage.Real("minimap"));   // the game's own material, as it ships
        var biomes = Load("Biome.bin", TextureFormat.RGBA32, false);
        var height = Load("Height.bin", TextureFormat.RHalf, true);
        mat.SetTexture("_MainTex", biomes);
        mat.SetTexture("_MaskTex", Load("Mask.bin", TextureFormat.RGBA32, true));
        mat.SetTexture("_HeightTex", height);
        mat.SetTexture("_FogTex", Load("Fog.bin", TextureFormat.RGBA32, true));
        mat.SetFloat("_zoom", Zoom);
        mat.SetFloat("_pixelSize", 200 / Zoom);
        mat.SetFloat("_SharedFade", 1);
        Stage.Log.WriteLine($"map material: light {mat.GetColor("_lightColor")} ambient {mat.GetColor("_ambientLightColor")} normal {mat.GetFloat("_normalIntensity")}");
        // the map is lit by the world's sun and sky: clear weather at midday, as scenes/main has it
        Shader.SetGlobalColor("_SunColor", new Color(1f, .77224827f, .484f) * 1.7f);
        Shader.SetGlobalColor("_AmbientColor", new Color(.462623f, .57375675f, .7058976f));
        Shader.SetGlobalColor("_SunFogColor", new Color(.8014706f, .6871625f, .4302011f));
        Shader.SetGlobalVector("_SunDir", new Vector3(0, .7071f, -.7071f));
        raw.material = mat;
        raw.texture = null;
        raw.color = Color.white;
        raw.uvRect = uv;
        raw.enabled = true;
        var mask = map.GetComponent<Mask>();
        if (mask && Environment.GetEnvironmentVariable("NOMASK") != null) mask.enabled = false;
        Stage.Log.WriteLine($"map: mask {(mask != null)} passes {mat.passCount} supported {mat.shader.isSupported} rect {((RectTransform)map).rect.size} colour {raw.color} canvasgroup {map.GetComponentInParent<CanvasGroup>()}");

        // pins, placed as Minimap.UpdatePins places them
        var icons = File.ReadAllLines("../map/icons.txt").Select(l => l.Split('\t')).ToDictionary(p => p[0], p => p[1]);
        var pinRoot = (RectTransform)map.Find("small_mapPin_root");
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(icons["pin"]);
        var size = pinRoot.rect.size;
        int shown = 0;
        foreach (var line in File.ReadAllLines("../map/pins.txt"))
        {
            var p = line.Split('\t');
            var at = new Vector2(F(p[0]) / Metres + Size / 2, F(p[1]) / Metres + Size / 2) / Size;
            if (at.x <= uv.xMin || at.x >= uv.xMax || at.y <= uv.yMin || at.y >= uv.yMax || !icons.ContainsKey(p[2])) continue;
            var go = Object.Instantiate(prefab, pinRoot, false);
            Stage.Fix(go);
            var r = (RectTransform)go.transform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(.5f, .5f);
            r.sizeDelta = new Vector2(16, 16);
            r.anchoredPosition = new Vector2(((at.x - uv.xMin) / uv.width - .5f) * size.x, ((at.y - uv.yMin) / uv.height - .5f) * size.y);
            var image = go.GetComponent<Image>();
            image.sprite = AssetDatabase.LoadAllAssetsAtPath(icons[p[2]]).OfType<Sprite>().First();
            image.color = p[4] == "1" ? new Color(.7f, .7f, .7f, .8f) : Color.white;
            var check = go.transform.Find("Checked");
            if (check) check.gameObject.SetActive(p[3] == "1");
            shown++;
        }
        Stage.Log.WriteLine("pins on the small map: " + shown);

        // the marker, the wind arrow and the biome under the player
        var marker = map.Find("player_marker");
        if (marker) marker.localRotation = Quaternion.Euler(0, 0, 35);
        var wind = map.Find("wind_marker");
        if (wind) wind.localRotation = Quaternion.Euler(0, 0, -50);
        Kit.Off(map, "ship_marker");
        int x = (int)(centre.x * Size), y = (int)(centre.y * Size);
        Color32 c = biomes.GetPixel(x, y);
        var names = new (int r, int g, int b, string n)[] { (146, 167, 92, "Meadows"), (107, 116, 63, "Black Forest"), (163, 114, 88, "Swamp"),
            (231, 171, 120, "Plains"), (123, 32, 32, "Ashlands"), (255, 255, 255, "Mountain") };
        var near = names.OrderBy(n => Mathf.Abs(n.r - c.r) + Mathf.Abs(n.g - c.g) + Mathf.Abs(n.b - c.b)).First().n;
        if (height.GetPixel(x, y).r < 30) near = "Ocean";
        small.Find("small_biome").GetComponent<TextMeshProUGUI>().text = near;
    }
}
