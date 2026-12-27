// dotnet run -c Release -- <clips.txt> <steps.bin>
// clips.txt: every footed creature's foot positions through every animation (tools/StepBake/Feet.cs,
// run with Soles.cs in a Unity project against Valheim's bundles; y is the sole's height).
// steps.bin: how high each sole is through them, when it touches down, how hard and where.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using WiresAcoustics;

class Bake
{
    static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var rigs = new SortedDictionary<string, SortedDictionary<string, (bool loop, List<float[]> touches, SortedDictionary<int, short[]> heights)>>(StringComparer.Ordinal);
        // the player's backing up plays these backwards (negative speed in its blend tree)
        var reversed = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "../../../reversed.txt")).ToHashSet();
        var seen = new HashSet<string>();
        foreach (string line in File.ReadLines(args[0]))
        {
            // prefab|clip|length|loop|foot|rest height|scale|x y z;...
            string[] a = line.Split('|');
            if (!seen.Add(a[0] + "|" + a[1] + "|" + a[4])) continue;
            float[][] p = a[7].Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Split(' ').Select(float.Parse).ToArray()).ToArray();
            float length = float.Parse(a[2]), scale = float.Parse(a[6]), dt = length / p.Length;
            bool loop = a[3] == "1";
            string prefab = PrefabName(a[0]);
            if (!rigs.TryGetValue(prefab, out var clips)) rigs.Add(prefab, clips = new(StringComparer.Ordinal));
            if (!clips.TryGetValue(a[1], out var clip)) clips.Add(a[1], clip = (loop, new List<float[]>(), new SortedDictionary<int, short[]>()));
            // the height through the clip, 100 times a second, in millimetres
            int n = Math.Max(2, (int)Math.Ceiling(length * 100f));
            var h = new short[n];
            for (int i = 0; i < n; i++)
            {
                float x = i / (float)n * p.Length;
                int j = (int)x, k = loop ? (j + 1) % p.Length : Math.Min(j + 1, p.Length - 1);
                h[i] = (short)Math.Round((p[j][1] + (p[k][1] - p[j][1]) * (x - j)) * scale * 1000f);
            }
            clip.heights[int.Parse(a[4])] = h;
            // where and how hard it lands: a looping clip is run twice and read the second time
            // round, its wrap included
            var foot = new Footfall();
            float floor = p.Min(v => v[1]) * scale;
            int cycles = loop ? 2 : 1;
            for (int i = 0; i < p.Length * cycles; i++)
            {
                int j = i % p.Length;
                if (foot.Landed(p[j][1] * scale, dt, floor) && i >= p.Length * (cycles - 1))
                    clip.touches.Add(new[] { j / (float)p.Length, foot.Strength, p[j][0], p[j][1], p[j][2], int.Parse(a[4]) });
            }
        }
        // the mixes (named a^b^share) apart from the clips
        var mixed = rigs.ToDictionary(r => r.Key, r => r.Value.Where(c => c.Key.Contains('^')).ToDictionary(c => c.Key, c => c.Value));
        foreach (var r in rigs)
            foreach (string key in mixed[r.Key].Keys) r.Value.Remove(key);
        int kept = 0;
        using var w = new BinaryWriter(File.Create(args[1]));
        w.Write(rigs.Count);
        int touches = 0;
        foreach (var rig in rigs)
        {
            float Usual(string gait)
            {
                var s = rig.Value.Where(c => c.Key.Contains(gait, StringComparison.OrdinalIgnoreCase) && !c.Key.Contains("idle", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(c => c.Value.touches).Select(t => t[1]).OrderBy(v => v).ToArray();
                return s.Length == 0 ? 0f : s[s.Length / 2];
            }
            // a creature without a walk takes its next gait
            float walk = Usual("walk");
            if (walk == 0f) walk = Usual("jog");
            if (walk == 0f) walk = Usual("run");
            int feet = rig.Value.Values.Max(c => c.heights.Keys.Max()) + 1;
            w.Write(rig.Key);
            w.Write((byte)feet);
            w.Write(walk);
            w.Write(rig.Value.Count);
            foreach (var c in rig.Value)
            {
                w.Write(c.Key);
                w.Write(c.Value.loop);
                w.Write(rig.Key == "Player" && reversed.Contains(c.Key));
                int n = c.Value.heights.Values.First().Length;
                w.Write((ushort)n);
                for (int f = 0; f < feet; f++)
                    for (int i = 0; i < n; i++) w.Write(c.Value.heights.TryGetValue(f, out var h) ? h[i] : (short)0);
                w.Write((ushort)c.Value.touches.Count);
                foreach (float[] t in c.Value.touches.OrderBy(t => t[0]))
                {
                    w.Write(t[0]);
                    for (int i = 2; i < 5; i++) w.Write(t[i]);
                    w.Write((byte)t[5]);
                }
                touches += c.Value.touches.Count;
            }
            // every mix is stored: blending the two clips' heights lands a humanoid's foot early or late
            var mixes = mixed[rig.Key].Keys.Select(k => k[..k.LastIndexOf('^')]).Distinct()
                .Where(pair => rig.Value.ContainsKey(pair.Split('^')[0]) && rig.Value.ContainsKey(pair.Split('^')[1]))
                .ToList();
            w.Write(mixes.Count);
            kept += mixes.Count;
            foreach (string pair in mixes)
            {
                string[] two = pair.Split('^');
                w.Write(two[0]);
                w.Write(two[1]);
                int n = mixed[rig.Key][Key(pair, 0.5f)].heights.Values.First().Length; // a cycle
                w.Write((ushort)n);
                for (float share = 0.125f; share < 1f; share += 0.125f)
                    for (int f = 0; f < feet; f++)
                        for (int i = 0; i < n; i++)
                        {
                            var h = mixed[rig.Key][Key(pair, share)].heights;
                            w.Write(h.TryGetValue(f, out var row) ? row[i * row.Length / n] : (short)0);
                        }
            }
            if (rig.Key == "Player" || rig.Key == "Boar" || rig.Key == "Troll")
                Console.WriteLine($"{rig.Key}: usual walk {walk:0.00} m/s");
        }
        // how far into each step sound its thud begins (onsets.js)
        string[][] onsets = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "../../../onsets.txt"))
            .Where(l => l.Length > 0).Select(l => l.Split('|')).ToArray();
        w.Write(onsets.Length);
        foreach (string[] o in onsets)
        {
            w.Write(o[0]);
            w.Write(ushort.Parse(o[1]));
        }
        Console.WriteLine($"{rigs.Count} rigs, {touches} touchdowns, {kept} mixes");
    }

    static string Key(string pair, float share) => pair + "^" + share.ToString(CultureInfo.InvariantCulture);

    // clips.txt names prefabs in lower case; the game's own names are kept in feet.txt
    static Dictionary<string, string> s_names;
    static string PrefabName(string lower)
    {
        s_names ??= File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "../../../feet.txt"))
            .Select(l => l.Split('|')[0]).ToDictionary(n => n.ToLowerInvariant());
        return s_names[lower];
    }
}
