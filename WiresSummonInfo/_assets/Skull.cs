using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

// The Dead Raiser's own skull from the installed game's bundles, photographed from given angles.
public static class SunsetPanel
{
    const string Bundles = "D:/SteamLibrary/steamapps/common/Valheim/valheim_Data/StreamingAssets/SoftRef/Bundles/";

    public static void Run()
    {
        var into = Environment.GetEnvironmentVariable("INTO");
        var log = new StringBuilder();
        AssetBundle.UnloadAllAssetBundles(true);
        GameObject staff = null;
        var all = new List<AssetBundle>();
        foreach (var file in Directory.GetFiles(Bundles))
        {
            var bundle = AssetBundle.LoadFromFile(file);
            if (bundle) all.Add(bundle);
        }
        foreach (var bundle in all)
        {
            var name = bundle.GetAllAssetNames().FirstOrDefault(n => n.EndsWith("/staffskeleton.prefab", StringComparison.OrdinalIgnoreCase));
            if (name != null) { staff = bundle.LoadAsset<GameObject>(name); break; }
        }
        if (!staff) { File.WriteAllText(into + "/skull.log", "no staff in " + all.Count + " bundles"); return; }

        var copy = Object.Instantiate(staff);
        foreach (var t in copy.GetComponentsInChildren<Transform>(true))
        {
            var r = t.GetComponent<Renderer>();
            var l = t.GetComponent<Light>();
            log.AppendLine($"{Path(t)} active={t.gameObject.activeInHierarchy} {(r ? r.GetType().Name + " " + string.Join(",", r.sharedMaterials.Select(m => m ? m.name + ":" + m.shader.name : "-")) : "")}{(l ? " light " + l.color + " " + l.intensity + " " + l.range : "")}");
        }
        File.WriteAllText(into + "/skull.log", log.ToString());

        var skulls = copy.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name.Contains("skull")).ToArray();
        var bounds = skulls[0].bounds;
        foreach (var r in skulls) bounds.Encapsulate(r.bounds);
        var keep = new HashSet<Renderer>(skulls);
        var fire = copy.GetComponentsInChildren<ParticleSystem>(true)
            .Where(p => Path(p.transform).Contains("equiped/") && (p.name == "flames" || p.name == "embers")).ToArray();
        foreach (var p in fire) keep.Add(p.GetComponent<Renderer>());
        foreach (var r in copy.GetComponentsInChildren<Renderer>(true)) r.enabled = keep.Contains(r);
        foreach (var l in copy.GetComponentsInChildren<Light>(true)) l.enabled = false;

        // the inventory icons' studio light: a key from above and in front, a soft fill, the staff's purple glow
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(.68f, .64f, .68f);
        var key = new GameObject("key").AddComponent<Light>();
        key.type = LightType.Directional; key.intensity = 1.6f; key.color = new Color(1f, .96f, .9f);
        var rim = new GameObject("rim").AddComponent<Light>();
        rim.type = LightType.Directional; rim.intensity = .8f; rim.color = new Color(.86f, .15f, .89f);
        Shader.SetGlobalColor("_SunColor", Color.white);
        Shader.SetGlobalColor("_AmbientColor", RenderSettings.ambientLight);

        // one line per shot: name yaw pitch roll fire(0/1) size
        foreach (var line in File.ReadAllLines(Environment.GetEnvironmentVariable("SHOTS")))
        {
            var p = line.Split(' ');
            float F(int i) => float.Parse(p[i], CultureInfo.InvariantCulture);
            var look = Quaternion.Euler(F(2), F(1), F(3));
            int size = (int)F(5);
            foreach (var r in skulls) if (r.name.Contains("(1)")) r.enabled = F(4) < 2;
            foreach (var system in fire)
            {
                system.gameObject.SetActive(F(4) == 1);
                if (F(4) == 1) { system.useAutoRandomSeed = false; system.randomSeed = 7; system.Simulate(3f, false, true); }
            }
            var cam = new GameObject("cam").AddComponent<Camera>();
            cam.fieldOfView = 12;
            float half = bounds.extents.magnitude * 1.15f;
            float away = half / Mathf.Tan(cam.fieldOfView * .5f * Mathf.Deg2Rad);
            cam.transform.rotation = look;
            cam.transform.position = bounds.center - look * Vector3.forward * away;
            cam.nearClipPlane = .05f; cam.farClipPlane = away + 10;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.depthTextureMode = DepthTextureMode.Depth;
            key.transform.rotation = look * Quaternion.Euler(35, 30, 0);
            rim.transform.rotation = look * Quaternion.Euler(-10, -120, 0);
            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 8 };
            cam.targetTexture = rt;
            Color[] Shot(Color back)
            {
                cam.backgroundColor = back;
                cam.Render();
                RenderTexture.active = rt;
                var t = new Texture2D(size, size, TextureFormat.RGBA32, false);
                t.ReadPixels(new Rect(0, 0, size, size), 0, 0); t.Apply();
                return t.GetPixels();
            }
            // drawn over black and over white, which gives each pixel's opacity back
            var black = Shot(Color.black);
            var white = Shot(Color.white);
            for (int i = 0; i < black.Length; i++)
            {
                float a = 1 - Mathf.Clamp01(white[i].linear.g - black[i].linear.g);
                var c = black[i].linear;
                black[i] = a > .004f ? new Color(c.r / a, c.g / a, c.b / a).gamma : Color.clear;
                black[i].a = a;
            }
            var made = new Texture2D(size, size, TextureFormat.RGBA32, false);
            made.SetPixels(black); made.Apply();
            File.WriteAllBytes(into + "/" + p[0] + ".png", made.EncodeToPNG());
            RenderTexture.active = null; cam.targetTexture = null;
            Object.DestroyImmediate(cam.gameObject);
        }
    }

    static string Path(Transform t) => t.parent ? Path(t.parent) + "/" + t.name : t.name;
}
