using System;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

// The mod page's performance table, drawn like Wire's Shieldmaiden's sheets: its Panel.cs supplies the game's
// wood panel, slots and font. Copy a Shieldmaiden UI render project, add this to its Assets/Editor and run
// Unity with -executeMethod Table.Run, INTO set to the folder for performance.png.
public static class Table
{
    // Width in the game's UI units, drawn out to Pixels wide, as wide as the page's screenshots
    const float Width = 760, Pixels = 3440, Margin = 16, Gap = 4, Title = 40, Zoom = Pixels / Width;
    static readonly float[] Columns = { 356, 180, 100, 80 };
    static readonly Color Head = new Color(1f, .72f, .30f), Plain = Color.white,
        Good = new Color(.63f, .88f, .47f), Bad = new Color(1f, .75f, .44f), Quiet = new Color(.80f, .76f, .70f);
    static Font font;

    static object Call(string name, params object[] args)
    {
        var method = typeof(Panel).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
        return method.Invoke(null, args);
    }

    public static void Run()
    {
        var log = new StreamWriter("out/panel.log") { AutoFlush = true };
        try
        {
            typeof(Panel).GetField("log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, log);
            Call("Sprites");
            font = UnityEditor.AssetDatabase.LoadAssetAtPath<Font>("Assets/AveriaSansLibre-Bold.ttf");
            Draw(Environment.GetEnvironmentVariable("INTO") + "/performance.png");
            log.WriteLine("done");
        }
        catch (Exception e) { log.WriteLine(e.ToString()); }
    }

    static void Write(Transform canvas, string words, float x, float y, float w, float h, float size, Color colour,
        TextAnchor at = TextAnchor.MiddleCenter)
    {
        var r = (RectTransform)Call("Place", canvas, "text", x, y, w, h);
        var text = r.gameObject.AddComponent<Text>();
        text.font = font; text.fontSize = Mathf.RoundToInt(size * Zoom); text.alignment = at; text.color = colour; text.text = words;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        var shadow = r.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0, 0, 0, .7f); shadow.effectDistance = new Vector2(1.5f * Zoom, -1.5f * Zoom);
        // letters made at the size they end up, so they stay sharp
        r.sizeDelta *= Zoom; r.localScale = Vector3.one / Zoom;
    }

    static void Slot(Transform canvas, float x, float y, float w, float h) =>
        Call("Picture", canvas, "item_background", x, y, w, h, null);

    static void Board(Transform canvas, float y, float h, string title)
    {
        var lit = typeof(Panel).GetField("lit", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        Call("Picture", canvas, "woodpanel_playerinventory", 0f, y, Width, h, lit);
        Write(canvas, title, 0, y + 6, Width, Title - 6, 22, Plain);
    }

    // white at nothing, the full colour at the most
    static Color Shade(Color full, float amount, float most) => Color.Lerp(Plain, full, Mathf.Abs(amount) / most);

    class Row
    {
        public string Setting, Time, Visual;
        public float Ms; // frame time added, the average where it varies; below zero is time saved
        public float Impact, Worth = -1; // worth stays -1 where the visual impact is subjective
        public Row(string setting, string time, float ms, string visual, float worth = -1)
        {
            Setting = setting; Time = time; Ms = ms; Visual = visual; Worth = worth;
        }
    }

    static void Draw(string file)
    {
        Row[] rows =
        {
            new Row("Better point light shadows", "-3 ms", -3, "+10"),
            new Row("Instancing and indirect rendering", "-3 ms", -3, "0", 100),
            new Row("Water SSR, with water in view", "+0.7 to 2.6 ms", 1.65f, "+8", 10), // his own rating
            new Row("Global illumination", "+0.2 to 0.5 ms\n+1 while running", .8f, "+9", 9), // his own rating
            new Row("Screen space contact shadows", "+0.25 to 0.4 ms", .325f, "+6"),
            new Row("Depth-based refraction", "+0.2 ms", .2f, "+5"),
            new Row("Object SSR", "+0.1 ms", .1f, "+4"),
            new Row("Worldspace water reflections", "+0.1 ms", .1f, "+8"),
            new Row("Cloud shadows", "+0.05 ms", .05f, "+7"),
            new Row("Caustics", "+0.06 ms", .06f, "+9"),
            new Row("Coloured GTAO", "+0.09 ms", .09f, "+5"),
            new Row("Burley diffuse", "<0.01 ms", .01f, "+6"),
            new Row("Inverse-square falloff", "0 ms", 0f, "subjective"),
            new Row("Remove toon ramp", "0 ms", 0f, "subjective"),
            new Row("Rain streak variation", "+0.03 ms", .03f, "+3"),
            new Row("Flicker culling", "-0.07 ms", -.07f, "0"),
        };
        float saved = 0, added = 0, better = 0, worse = 0;
        foreach (var row in rows)
        {
            float.TryParse(row.Visual, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out row.Impact);
            saved = Mathf.Max(saved, -row.Ms); added = Mathf.Max(added, row.Ms);
            better = Mathf.Max(better, row.Impact); worse = Mathf.Max(worse, -row.Impact);
        }
        // worth it: the share of gain in gain plus loss, out of 10. Looks count as their score; time counts
        // with the dearest setting as 10, saved as gain and added as loss.
        foreach (var row in rows)
        {
            if (row.Worth >= 0 || row.Visual == "subjective") continue;
            float time = row.Ms / added * 10;
            float gain = Mathf.Max(0, row.Impact) + Mathf.Max(0, -time), loss = Mathf.Max(0, -row.Impact) + Mathf.Max(0, time);
            row.Worth = Mathf.Round(10 * gain / (gain + loss));
        }
        // most worth it first, and of equals the cheaper
        rows = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.ThenByDescending(System.Linq.Enumerable.ThenBy(
            System.Linq.Enumerable.ThenBy(System.Linq.Enumerable.OrderByDescending(rows, r => r.Worth), r => r.Ms >= 0), r => r.Ms), r => r.Impact));

        float[] heights = new float[rows.Length];
        float table = Title + 26 + Margin;
        for (int i = 0; i < rows.Length; i++)
        {
            int lines = rows[i].Time.Split('\n').Length;
            heights[i] = 14 + 19 * lines;
            table += heights[i] + Gap;
        }
        const float Notes = 79, Stat = 92;
        table += Notes;
        float top = Title + Stat + Margin, height = top + 8 + table;

        var canvas = (Transform)Call("Board", Width, height);

        Board(canvas, 0, top, "Inside a base");
        string[][] stats =
        {
            new[] { "Valheim, max settings", "65 fps", "15.4 ms a frame" },
            new[] { "Full preset", "90 fps", "11.1 ms a frame" },
            new[] { "Pure performance preset", "110 fps", "9.1 ms a frame" },
        };
        float[] gained = { 0, 25, 45 }; // fps over Valheim's 65
        float wide = (Width - Margin * 2 - 6 * 2) / 3;
        for (int i = 0; i < stats.Length; i++)
        {
            float x = Margin + i * (wide + 6);
            Slot(canvas, x, Title, wide, Stat);
            Write(canvas, stats[i][0], x, Title + 6, wide, 22, 16, Head);
            Write(canvas, stats[i][1], x, Title + 28, wide, 40, 34, Shade(Good, gained[i], gained[2]));
            Write(canvas, stats[i][2], x, Title + 68, wide, 18, 13, Quiet);
        }

        float y = top + 8;
        Board(canvas, y, table, "Frame time per setting");
        y += Title;
        string[] heads = { "Setting", "Frame time", "Visual impact", "Worth it" };
        float left = Margin;
        for (int c = 0; c < heads.Length; c++)
        {
            Write(canvas, heads[c], left + (c == 0 ? 10 : 0), y, Columns[c], 24, 14, Head, c == 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter);
            left += Columns[c] + Gap;
        }
        y += 26;
        for (int i = 0; i < rows.Length; i++)
        {
            Row row = rows[i];
            bool scored = row.Worth >= 0;
            string[] cells = { row.Setting, row.Time, row.Visual, scored ? row.Worth + "/10" : "-" };
            // each colour is at its full strength at the most of its kind
            Color[] colours =
            {
                Plain,
                row.Ms < 0 ? Shade(Good, row.Ms, saved) : Shade(Bad, row.Ms, added),
                row.Impact < 0 ? Shade(Bad, row.Impact, worse) : Shade(Good, row.Impact, better),
                scored ? Shade(Good, row.Worth, 10) : Plain,
            };
            left = Margin;
            for (int c = 0; c < heads.Length; c++)
            {
                Slot(canvas, left, y, Columns[c], heights[i]);
                Write(canvas, cells[c], left + (c == 0 ? 10 : 0), y, Columns[c], heights[i], c == 0 ? 15 : 14.5f, colours[c],
                    c == 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter);
                left += Columns[c] + Gap;
            }
            y += heights[i] + Gap;
        }
        Write(canvas, "3440 x 1440, RTX 4090, Ryzen 7 9800X3D. Small figures are approximate.\nSettings were timed one at a time in different spots, so they don't add up exactly.\nIf your graphics card is significantly slower than your processor, your game might not gain much.\nVisual impact and \"worth it\" column numbers are made up for dramatic effect.",
            0, y + 2, Width, Notes - 4, 13, Quiet);
        Call("Save", canvas, Width, height, Zoom, file);
    }
}
