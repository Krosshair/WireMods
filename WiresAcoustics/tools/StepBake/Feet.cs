using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

public static class Feet
{
    public static void Go()
    {
        var want = File.ReadAllLines("feet.txt").Select(l => l.Split('|')).ToDictionary(a => a[0].ToLowerInvariant(), a => a);
        var bundles = new List<AssetBundle>();
        foreach (string f in Directory.GetFiles("D:/SteamLibrary/steamapps/common/Valheim/valheim_Data/StreamingAssets/SoftRef/Bundles"))
        { var b = AssetBundle.LoadFromFile(f); if (b != null) bundles.Add(b); }
        var outp = new StreamWriter("clips.txt");
        var done = new HashSet<string>();
        foreach (var b in bundles)
            foreach (string path in b.GetAllAssetNames())
                if (path.EndsWith(".prefab")) b.LoadAsset<GameObject>(path);
        {
            foreach (var prefab in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (prefab.transform.parent != null || prefab.scene.IsValid()) continue;
                string key = prefab.name.ToLowerInvariant();
                string[] w;
                if (!want.TryGetValue(key, out w) || done.Contains(key)) continue;
                var go = Object.Instantiate(prefab, Vector3.zero, Quaternion.identity);
                var anim = go.GetComponentsInChildren<Animator>(true).FirstOrDefault(a => a.runtimeAnimatorController != null);
                if (anim == null) { Debug.Log("FEET no animator " + key); Object.DestroyImmediate(go); continue; }
                done.Add(key);
                anim.gameObject.SetActive(true);
                var all = go.GetComponentsInChildren<Transform>(true);
                var feet = w[1].Split(',').Select(n => all.FirstOrDefault(t => t.name == n)).ToArray();
                if (feet.Any(t => t == null)) Debug.Log("FEET missing bone " + key + " " + w[1]);
                var rest = feet.Select(t => t == null ? Vector3.zero : t.position).ToArray();
                var soles = new Soles(go, anim, feet);
                anim.applyRootMotion = false;
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                var clips = anim.runtimeAnimatorController.animationClips.Distinct().ToArray();
                // which two clips the controller blends on its base layer, over every speed
                var mixes = new Dictionary<string, AnimationClip[]>();
                anim.Rebind();
                for (float side = -4f; side <= 4f; side += 4f)
                    for (float speed = -8f; speed <= 10f; speed += 0.5f)
                    {
                        foreach (var q in anim.parameters)
                        {
                            if (q.name == "forward_speed") anim.SetFloat(q.nameHash, speed);
                            if (q.name == "sideway_speed") anim.SetFloat(q.nameHash, side);
                            if (q.name == "onGround") anim.SetBool(q.nameHash, true);
                        }
                        for (int i = 0; i < 20; i++) anim.Update(0.1f);
                        var now = anim.GetCurrentAnimatorClipInfo(0).Where(c => c.weight > 0.02f).ToArray();
                        if (now.Length == 2 && now[0].clip.name != now[1].clip.name)
                        {
                            var two = now.Select(c => c.clip).OrderBy(c => c.name, System.StringComparer.Ordinal).ToArray();
                            mixes[two[0].name + "^" + two[1].name] = two;
                        }
                    }
                anim.runtimeAnimatorController = null;
                foreach (var clip in clips)
                {
                    int n = Mathf.Max(2, Mathf.CeilToInt(clip.length * 100f));
                    var graph = PlayableGraph.Create();
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var p = AnimationClipPlayable.Create(graph, clip);
                    p.SetApplyFootIK(false);
                    AnimationPlayableOutput.Create(graph, "o", anim).SetSourcePlayable(p);
                    var s = feet.Select(t => new StringBuilder()).ToArray();
                    for (int i = 0; i < n; i++)
                    {
                        p.SetTime(clip.length * i / n);
                        graph.Evaluate(i == 0 ? 0f : 0.0001f);
                        var low = soles.Now();
                        for (int k = 0; k < feet.Length; k++)
                        {
                            Vector3 v = feet[k] == null ? Vector3.zero : anim.transform.InverseTransformPoint(feet[k].position);
                            s[k].AppendFormat(CultureInfo.InvariantCulture, "{0:0.####} {1:0.####} {2:0.####};", v.x, low[k], v.z);
                        }
                    }
                    graph.Destroy();
                    for (int k = 0; k < feet.Length; k++)
                        outp.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}|{4}|{5:0.####}|{6}|{7}", key, clip.name, clip.length, clip.isLooping ? 1 : 0, k, rest[k].y, anim.transform.lossyScale.y, s[k]));
                }
                foreach (var mix in mixes)
                    for (float share = 0.125f; share < 1f; share += 0.125f)
                    {
                        var a = mix.Value[0];
                        var b = mix.Value[1];
                        float length = Mathf.Lerp(a.length, b.length, share);
                        int n = Mathf.Max(2, Mathf.CeilToInt(length * 100f));
                        var graph = PlayableGraph.Create();
                        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                        var mixer = AnimationMixerPlayable.Create(graph, 2);
                        var pa = AnimationClipPlayable.Create(graph, a);
                        var pb = AnimationClipPlayable.Create(graph, b);
                        pa.SetApplyFootIK(false);
                        pb.SetApplyFootIK(false);
                        graph.Connect(pa, 0, mixer, 0);
                        graph.Connect(pb, 0, mixer, 1);
                        mixer.SetInputWeight(0, 1f - share);
                        mixer.SetInputWeight(1, share);
                        AnimationPlayableOutput.Create(graph, "o", anim).SetSourcePlayable(mixer);
                        var s = feet.Select(t => new StringBuilder()).ToArray();
                        for (int i = 0; i < n; i++)
                        {
                            pa.SetTime(a.length * i / n);
                            pb.SetTime(b.length * i / n);
                            graph.Evaluate(i == 0 ? 0f : 0.0001f);
                        var low = soles.Now();
                            for (int k = 0; k < feet.Length; k++)
                            {
                                Vector3 v = feet[k] == null ? Vector3.zero : anim.transform.InverseTransformPoint(feet[k].position);
                                s[k].AppendFormat(CultureInfo.InvariantCulture, "{0:0.####} {1:0.####} {2:0.####};", v.x, low[k], v.z);
                            }
                        }
                        graph.Destroy();
                        for (int k = 0; k < feet.Length; k++)
                            outp.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}|{1}^{2}|{3}|1|{4}|{5:0.####}|{6}|{7}", key, mix.Key, share.ToString(CultureInfo.InvariantCulture), length, k, rest[k].y, anim.transform.lossyScale.y, s[k]));
                    }
                Object.DestroyImmediate(go);
            }
        }
        outp.Close();
        Debug.Log("FEET done " + done.Count + " of " + want.Count + " missing " + string.Join(",", want.Keys.Where(k => !done.Contains(k)).ToArray()));
    }
}
