using System.IO;
using UnityEditor;
using UnityEngine;

public static class BuildWireLightBundle
{
    private static readonly string[] ShaderPaths =
    {
        "Assets/Shaders/WireToonDeferredShading.shader",
        "Assets/Shaders/WireShadowCombine.shader",
        "Assets/Shaders/WireAO/WireAOApply.shader",
        "Assets/Shaders/WireShadowFrontBack.shader",
        "Assets/Shaders/WireTiledLights.shader",
        "Assets/Shaders/WireTiledLights.compute",
        "Assets/Shaders/WireLitParticles.shader",
        "Assets/Shaders/WireSmoke.shader",
        "Assets/Shaders/WireSplash.shader",
        "Assets/Shaders/WireContactShadows.compute",
        "Assets/Shaders/WireContactApply.shader",
        "Assets/Shaders/WirePiece.shader",
        "Assets/Shaders/WireRock.shader",
        "Assets/Shaders/WireVegetation.shader",
        "Assets/Shaders/WireCreature.shader",
        "Assets/Shaders/WireRug.shader",
        "Assets/Shaders/WireTwoSided.shader",
        "Assets/Shaders/WireGrass.shader",
        "Assets/Shaders/WireFlow.shader",
        "Assets/Shaders/WirePieceCull.compute",
        "Assets/Shaders/WireSunProjection.shader",
        "Assets/Shaders/WireRainMask.shader",
        "Assets/Shaders/WireOcclusion.compute",
        "Assets/Shaders/WireOcclusionMask.shader",
        "Assets/Shaders/WireShadowReach.compute",
    };
    // Replacement shaders whose instancing variant must stay in the bundle
    // (it's stripped when no material in the bundle uses it).
    private static readonly string[] Instanced =
    {
        "Assets/Shaders/WireShadowFrontBack.shader",
    };
    private const string BundleName = "wirelightocclusion";
    private const string OutDir = @"C:\Users\kajet\WireMods\WiresShadows\build";

    [MenuItem("Wire/Build Light Occlusion bundle")]
    public static void Build()
    {
        string validated = Path.Combine(OutDir, BundleName + ".validated");
        if (File.Exists(validated)) File.Delete(validated);
        Debug.Log("Wire: begin validated light bundle build");
        // Anything still marked for this bundle that the lists above no longer name (shaders and
        // their instancing materials the mod stopped using) is taken out of it.
        var keep = new System.Collections.Generic.HashSet<string>(ShaderPaths);
        foreach (string path in Instanced) keep.Add(path.Replace(".shader", "Instanced.mat"));
        foreach (string path in AssetDatabase.GetAssetPathsFromAssetBundle(BundleName))
            if (!keep.Contains(path))
                AssetImporter.GetAtPath(path).SetAssetBundleNameAndVariant("", "");
        // Pick up shader edits made outside Unity, and never reuse an old build.
        foreach (string path in ShaderPaths)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            AssetImporter.GetAtPath(path).SetAssetBundleNameAndVariant(BundleName, "");
        }
        foreach (string path in Instanced)
        {
            string matPath = path.Replace(".shader", "Instanced.mat");
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                mat = new Material(AssetDatabase.LoadAssetAtPath<Shader>(path));
                AssetDatabase.CreateAsset(mat, matPath);
            }
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            AssetImporter.GetAtPath(matPath).SetAssetBundleNameAndVariant(BundleName, "");
        }
        AssetDatabase.SaveAssets();
        Directory.CreateDirectory(OutDir);
        var result = BuildPipeline.BuildAssetBundles(OutDir, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle, BuildTarget.StandaloneWindows64);
        if (result == null) throw new System.InvalidOperationException("Wire bundle build failed.");
        foreach (string path in ShaderPaths)
        {
            if (!path.EndsWith(".shader", System.StringComparison.Ordinal)) continue;
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (shader == null) throw new System.InvalidOperationException("Missing shader " + path);
            foreach (var message in ShaderUtil.GetShaderMessages(shader))
                if (message.severity.ToString() == "Error")
                    throw new System.InvalidOperationException(path + ": " + message.message);
        }
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (var stream = File.OpenRead(Path.Combine(OutDir, BundleName)))
            File.WriteAllText(validated, System.BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""));
        Debug.Log("Wire: built " + Path.Combine(OutDir, BundleName));
    }
}

