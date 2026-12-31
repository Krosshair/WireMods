using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

// The inventory panel and a slot with the game's own lit panel material, under the light EnvMan sets.
public static class SunsetPanel
{
    const string Bundles = "D:/SteamLibrary/steamapps/common/Valheim/valheim_Data/StreamingAssets/SoftRef/Bundles/";

    public static void Run()
    {
        var into = Environment.GetEnvironmentVariable("INTO");
        AssetBundle.UnloadAllAssetBundles(true);
        var lit = AssetBundle.LoadFromFile(Bundles + "8d5dbad8").LoadAllAssets<Material>().First(m => m.name == "litpanel");
        AssetBundle.LoadFromFile(Bundles + "9fe0899c").LoadAllAssets();
        var page = Resources.FindObjectsOfTypeAll<Texture2D>().First(t => t.name.StartsWith("sactx-2-") && t.name.Contains("UIAtlas"));
        var copy = RenderTexture.GetTemporary(page.width, page.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        Graphics.Blit(page, copy); RenderTexture.active = copy;
        var atlas = new Texture2D(page.width, page.height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        atlas.ReadPixels(new Rect(0, 0, page.width, page.height), 0, 0); atlas.Apply();
        RenderTexture.active = null;
        Sprite Cut(Rect at, float border) => Sprite.Create(atlas, at, new Vector2(.5f, .5f), 50, 1, SpriteMeshType.FullRect, Vector4.one * border);
        var wood = Cut(new Rect(289, 676, 295, 154), 10);
        var slot = Cut(new Rect(869, 1520, 64, 64), 2);

        // EnvMan's weighting of morning, day, evening and night, with Clear weather's colours (_Environment.prefab)
        Shader.SetGlobalFloat("_LitUIEnabled", 1);
        Shader.SetGlobalInt("_LitUIEnabled", 1);
        foreach (var line in File.ReadAllLines(Environment.GetEnvironmentVariable("LIGHTS")))
        {
            var p = line.Split(' ');
            float F(int i) => float.Parse(p[i], System.Globalization.CultureInfo.InvariantCulture);
            Shader.SetGlobalColor("_SunColor", new Color(F(1), F(2), F(3), 1));
            Shader.SetGlobalColor("_AmbientColor", new Color(F(4), F(5), F(6), 1));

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
            Save(canvas, into + "/" + p[0] + ".png");
        }
    }

    // drawn over black and over white, which gives each pixel's opacity back
    static void Save(Canvas canvas, string file)
    {
        var cam = new GameObject("cam").AddComponent<Camera>();
        cam.orthographic = true; cam.orthographicSize = 64; cam.transform.position = new Vector3(0, 0, -1000);
        cam.nearClipPlane = 1; cam.farClipPlane = 2000; cam.clearFlags = CameraClearFlags.SolidColor;
        canvas.worldCamera = cam;
        var rt = new RenderTexture(256, 256, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
        cam.targetTexture = rt;
        Color[] Shot(Color back)
        {
            cam.backgroundColor = back;
            Canvas.ForceUpdateCanvases();
            cam.Render();
            RenderTexture.active = rt;
            var t = new Texture2D(256, 256, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, 256, 256), 0, 0); t.Apply();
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
        var made = new Texture2D(256, 256, TextureFormat.RGBA32, false);
        made.SetPixels(black); made.Apply();
        File.WriteAllBytes(file, made.EncodeToPNG());
        RenderTexture.active = null; cam.targetTexture = null;
        UnityEngine.Object.DestroyImmediate(cam.gameObject);
        UnityEngine.Object.DestroyImmediate(canvas.gameObject);
    }
}
