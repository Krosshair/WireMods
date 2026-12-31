using System;
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

// The showcase picture: the game's own hotbar slot prefab, laid out as in a screenshot of the mod, at six
// times its size, over another part of that screenshot.
public static class SunsetPanel
{
    const string Bundles = "D:/SteamLibrary/steamapps/common/Valheim/valheim_Data/StreamingAssets/SoftRef/Bundles/";
    const string Atlas = "D:/WireMods/ValheimSOURCE/ValheimProject/ExportedProject/Assets/Texture2D/sactx-0-4096x4096-BC7-IconAtlas-438d18a3.png";
    const float W = 168, H = 116, Zoom = 6;

    public static void Run()
    {
        var into = Environment.GetEnvironmentVariable("INTO");
        var log = new StringBuilder();
        try { Draw(into, log); log.AppendLine("done"); }
        catch (Exception e) { log.AppendLine(e.ToString()); }
        File.WriteAllText(into + "/hotbar.log", log.ToString());
    }

    static void Draw(string into, StringBuilder log)
    {
        // TextMesh Pro lays nothing out until the project has a settings asset
        if (!File.Exists("Assets/Resources/TMP Settings.asset"))
        {
            Directory.CreateDirectory("Assets/Resources");
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<TMP_Settings>(), "Assets/Resources/TMP Settings.asset");
        }
        AssetBundle.UnloadAllAssetBundles(true);
        var all = Directory.GetFiles(Bundles).Select(AssetBundle.LoadFromFile).Where(b => b).ToArray();
        GameObject slot = null;
        foreach (var bundle in all)
        {
            var name = bundle.GetAllAssetNames().FirstOrDefault(n => n.EndsWith("/hotkeyelement.prefab", StringComparison.OrdinalIgnoreCase));
            if (name != null) { slot = bundle.LoadAsset<GameObject>(name); break; }
        }
        if (!slot) throw new Exception("no slot prefab");

        // the editor doesn't bind the UI atlas's own sprites to it, so the two the slot uses are cut here
        foreach (var bundle in all) if (bundle.name.StartsWith("9fe0899c")) bundle.LoadAllAssets();
        AssetBundle held = all.FirstOrDefault(b => b.name.StartsWith("9fe0899c"));
        var page = Resources.FindObjectsOfTypeAll<Texture2D>().First(t => t.name.StartsWith("sactx-2-") && t.name.Contains("UIAtlas"));
        var copy = RenderTexture.GetTemporary(page.width, page.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        Graphics.Blit(page, copy); RenderTexture.active = copy;
        var atlas = new Texture2D(page.width, page.height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        atlas.ReadPixels(new Rect(0, 0, page.width, page.height), 0, 0); atlas.Apply();
        RenderTexture.active = null;
        Sprite Cut(float px, float py, float border) => Sprite.Create(atlas, new Rect(px, py, 64, 64), new Vector2(.5f, .5f), 50, 1, SpriteMeshType.FullRect, Vector4.one * border);
        var plain = Cut(869, 1520, 2);
        var frame = Cut(454, 1924, 3);

        var icons = Load(Atlas);
        var shot = Load(Environment.GetEnvironmentVariable("SHOT"));

        var canvas = new GameObject("canvas", typeof(Canvas)).GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.referencePixelsPerUnit = 50;
        canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2
            | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
        var root = (RectTransform)canvas.transform;
        root.sizeDelta = new Vector2(W, H);

        // a stretch of the screenshot without any HUD on it (pixels from its top left)
        var back = new GameObject("back", typeof(RectTransform)).AddComponent<RawImage>();
        back.rectTransform.SetParent(root, false);
        back.rectTransform.sizeDelta = new Vector2(W, H);
        back.texture = shot;
        float x = 190, y = 0, w = 420, h = w * H / W;
        back.uvRect = new Rect(x / 2000, 1 - (y + h) / 837, w / 2000, h / 837);

        for (int i = 0; i < 2; i++)
        {
            var go = Object.Instantiate(slot, root);
            var r = (RectTransform)go.transform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0, 1);
            r.anchoredPosition = new Vector2(17 + i * 70, -16);
            Transform Child(string name) => go.transform.Find(name);
            foreach (Transform c in go.transform) log.AppendLine($"{i} {c.name} {c.gameObject.activeSelf}");

            Child("selected").gameObject.SetActive(false);
            Child("queued").gameObject.SetActive(false);
            Child("equiped").gameObject.SetActive(i == 0);

            foreach (var image in go.GetComponentsInChildren<Image>(true))
                if (image.sprite && image.sprite.name.StartsWith("item_background")) { image.sprite = plain; image.type = Image.Type.Sliced; }
                else if (image.sprite && image.sprite.name.StartsWith("selection_frame")) { image.sprite = frame; image.type = Image.Type.Sliced; }
            foreach (var t in go.GetComponentsInChildren<TMP_Text>(true))
                log.AppendLine($"text {t.name} font={(t.font ? t.font.name : "-")} shader={(t.fontSharedMaterial ? t.fontSharedMaterial.shader.name : "-")}");

            var icon = Child("icon").GetComponent<Image>();
            var at = i == 0 ? new Rect(2880, 1440, 64, 64) : new Rect(3098, 864, 64, 64);
            icon.sprite = Sprite.Create(icons, at, new Vector2(.5f, .5f), 50);
            icon.gameObject.SetActive(true);

            var durability = Child("durability");
            durability.gameObject.SetActive(true);
            var bar = (RectTransform)durability.Find("bar");
            bar.sizeDelta = new Vector2(54 * (i == 0 ? .6f : 1f), bar.sizeDelta.y);
            bar.GetComponent<Image>().color = i == 0 ? new Color32(205, 160, 20, 255) : new Color32(30, 165, 30, 255);

            Child("binding").GetComponent<TMP_Text>().text = (i + 1).ToString();

            // the summon bar, made the way the mod makes it: 3 of 4 skeletons, 1 of 2 trolls
            var summons = Object.Instantiate(durability.gameObject, go.transform);
            var under = (RectTransform)summons.transform;
            under.anchoredPosition = new Vector2(0, -3 - under.sizeDelta.y / 2);
            var filled = (RectTransform)under.Find("bar");
            filled.sizeDelta = new Vector2(54 * (i == 0 ? .75f : .5f), filled.sizeDelta.y);
            filled.GetComponent<Image>().color = Color.white;
            var count = Object.Instantiate(Child("amount").gameObject, go.transform).GetComponent<TMP_Text>();
            count.gameObject.SetActive(true);
            count.rectTransform.anchoredPosition = new Vector2(0, -14);
            count.fontSize = 14;
            count.horizontalAlignment = HorizontalAlignmentOptions.Center;
            count.text = i == 0 ? "3/4" : "1/2";
            Child("amount").gameObject.SetActive(false);
        }

        var cam = new GameObject("cam").AddComponent<Camera>();
        cam.orthographic = true; cam.orthographicSize = H / 2; cam.transform.position = new Vector3(0, 0, -1000);
        cam.nearClipPlane = 1; cam.farClipPlane = 2000; cam.clearFlags = CameraClearFlags.SolidColor;
        canvas.worldCamera = cam;
        int pw = (int)(W * Zoom), ph = (int)(H * Zoom);
        var rt = new RenderTexture(pw, ph, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
        cam.targetTexture = rt;
        foreach (var t in root.GetComponentsInChildren<TMP_Text>()) { t.ForceMeshUpdate(); }
        Canvas.ForceUpdateCanvases();
        cam.Render();
        RenderTexture.active = rt;
        var made = new Texture2D(pw, ph, TextureFormat.RGB24, false);
        made.ReadPixels(new Rect(0, 0, pw, ph), 0, 0); made.Apply();
        File.WriteAllBytes(into + "/hotbar.png", made.EncodeToPNG());
    }

    static Texture2D Load(string file)
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        tex.LoadImage(File.ReadAllBytes(file));
        return tex;
    }
}
