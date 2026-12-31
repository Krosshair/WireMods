using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

// Pieces shared by the clips, and Smooth UI's own motion written out from its source (WiresSmoothUI/src)
// so it can be stepped frame by frame. All positions are from the top left, y downwards.
public static class Kit
{
    public const float Dt = 0.02f;   // 50 frames a second
    public static readonly Color Gold = new Color(1f, .72f, .30f), Soft = new Color(.86f, .80f, .70f);

    public static float EaseOutCubic(float t) { t = Mathf.Clamp01(t); float x = 1 - t; return 1 - x * x * x; }
    public static float PopScale(float t, float start) { t = Mathf.Clamp01(t); return Mathf.Lerp(start, 1, EaseOutCubic(t)) + Mathf.Sin(t * Mathf.PI) * .055f; }
    public static float Damp(float c, float to, float response) => Mathf.Lerp(c, to, 1 - Mathf.Exp(-response * Dt));
    public static Vector2 Damp(Vector2 c, Vector2 to, float response) => Vector2.Lerp(c, to, 1 - Mathf.Exp(-response * Dt));
    // UiMotion's pop: up to the peak by 0.44 of the way, then settling
    public static float Pop(float time, float duration, float start, float peak)
    {
        if (time < 0 || time >= duration) return 1;
        float t = time / duration;
        return t < .44f ? Mathf.Lerp(start, peak, EaseOutCubic(t / .44f)) : Mathf.Lerp(peak, 1, Mathf.SmoothStep(0, 1, (t - .44f) / .56f));
    }

    public static Sprite Sprite(string name) =>
        AssetDatabase.LoadAllAssetsAtPath($"Assets/V/UI/textures/small/{name}.asset").OfType<Sprite>().First();

    public static Sprite StatusIcon(string name) =>
        AssetDatabase.LoadAllAssetsAtPath($"Assets/V/Editor/GameElements/StatusEffects/icons/{name}.asset").OfType<Sprite>().First();

    public static Image Picture(Transform parent, string sprite, float x, float y, float w, float h, Color? colour = null, string material = null)
    {
        var image = Stage.Place(parent, sprite, x, y, w, h).gameObject.AddComponent<Image>();
        image.sprite = Sprite(sprite);
        image.type = Image.Type.Sliced;
        if (colour != null) image.color = colour.Value;
        if (material != null) image.material = Stage.Real(material);
        return image;
    }

    // Valheim's wood panel, and a slot-dark inset, as its menus are built
    public static Image Board(Transform parent, float x, float y, float w, float h) =>
        Picture(parent, "woodpanel_playerinventory", x, y, w, h, null, "litpanel");

    public static Image Inset(Transform parent, float x, float y, float w, float h, float alpha = .5f) =>
        Picture(parent, "item_background", x, y, w, h, new Color(0, 0, 0, alpha));

    public static TextMeshProUGUI Label(Transform parent, string words, float x, float y, float w, float h, float size, Color colour,
        string font = "Valheim-AveriaSansLibre", TextAlignmentOptions align = TextAlignmentOptions.Center)
    {
        var text = Stage.Place(parent, "label", x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
        text.font = Stage.fonts[font];
        var outline = Stage.Real(font + " - Outline");
        if (outline) text.fontSharedMaterial = outline;
        text.fontSize = size;
        text.color = colour;
        text.alignment = align;
        text.enableWordWrapping = false;
        text.overflowMode = TextOverflowModes.Overflow;
        text.text = words;
        return text;
    }

    public static CanvasGroup Group(Component c) => c.gameObject.GetComponent<CanvasGroup>() ? c.gameObject.GetComponent<CanvasGroup>() : c.gameObject.AddComponent<CanvasGroup>();

    public static void Off(Transform root, params string[] names)
    {
        foreach (var n in names)
        {
            var t = root.Find(n);
            if (t) t.gameObject.SetActive(false);
        }
    }

    public static Transform Deep(Transform root, string name) =>
        root.GetComponentsInChildren<Transform>(true).First(t => t.name == name);

    // ---- the mouse ----

    public sealed class Pointer
    {
        readonly List<(float t, Vector2 p)> path = new List<(float, Vector2)>();
        public Vector2 Position, Delta;
        public RectTransform Arrow;
        public float Size = 40;

        readonly List<(float from, float time, float size, float rate, bool circle)> play = new List<(float, float, float, float, bool)>();

        public Pointer At(float t, float x, float y) { path.Add((t, new Vector2(x, y))); return this; }
        public Pointer Wiggle(float from, float time, float size, float rate = 4) { play.Add((from, time, size, rate, false)); return this; }
        public Pointer Circle(float from, float time, float size, float turns = 1) { play.Add((from, time, size, turns / time, true)); return this; }

        public void Show(Transform parent)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            tex.LoadImage(File.ReadAllBytes("Assets/cursor.png"));
            Arrow = Stage.Place(parent, "cursor", 0, 0, Size, Size);
            Arrow.pivot = new Vector2(0, 1);
            Arrow.gameObject.AddComponent<RawImage>().texture = tex;
            Position = path[0].p;
        }

        static Vector2 Bezier(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t)
        {
            float u = 1 - t;
            return u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
        }

        // A hand on a mouse: a small pull back, then an arc that always goes up and over (a move down
        // rises first, then drops), a touch too far and a little curl back onto the spot.
        Vector2 Where(float t)
        {
            var at = path[path.Count - 1].p;
            for (int i = 1; i < path.Count; i++)
            {
                if (t > path[i].t) continue;
                var (t0, a) = path[i - 1];
                var (t1, b) = path[i];
                float k = Mathf.InverseLerp(t0, t1, t);
                float far = Vector2.Distance(a, b);
                if (far < 1) { at = b; break; }
                var dir = (b - a) / far;
                float back = Mathf.Min(16, far * .06f);
                var start = a - dir * back + new Vector2(0, back * .4f);
                var past = b + dir * Mathf.Min(12, far * .04f);
                if (k < .14f)
                {
                    float e = Mathf.SmoothStep(0, 1, k / .14f);
                    at = Vector2.Lerp(a, start, e) + new Vector2(0, Mathf.Sin(e * Mathf.PI) * back * .35f);
                }
                else if (k < .86f)
                {
                    float m = (k - .14f) / .72f;
                    float e = m * m * m * (10 + m * (-15 + 6 * m));
                    float lift = Mathf.Max(14, far * .24f);
                    var c1 = start + new Vector2((past.x - start.x) * .12f, -lift);
                    var c2 = past + new Vector2((start.x - past.x) * .28f, -lift * .8f);
                    c1.y = Mathf.Max(6, c1.y);
                    c2.y = Mathf.Max(6, c2.y);
                    at = Bezier(start, c1, c2, past, e);
                }
                else
                {
                    float e = Mathf.SmoothStep(0, 1, (k - .86f) / .14f);
                    at = Vector2.Lerp(past, b, e) + new Vector2(0, -Mathf.Sin(e * Mathf.PI) * Mathf.Min(7, far * .025f));
                }
                break;
            }
            foreach (var (from, time, size, rate, circle) in play)
            {
                if (t < from || t > from + time) continue;
                float u = (t - from) / time, swell = Mathf.Sin(u * Mathf.PI), turn = (t - from) * rate * Mathf.PI * 2;
                at += circle ? new Vector2(Mathf.Sin(turn), 1 - Mathf.Cos(turn)) * size * Mathf.Min(1, swell * 2)
                    : new Vector2(Mathf.Sin(turn), Mathf.Sin(turn * 2) * .12f) * size * swell;
            }
            return at;
        }

        public void Step(float t)
        {
            var next = Where(t);
            Delta = Vector2.ClampMagnitude(next - Position, 40);
            Position = next;
            Arrow.anchoredPosition = new Vector2(Position.x, -Position.y);
            // the arrow leans into quick moves
            tilt = Damp(tilt, Mathf.Clamp(-Delta.x * .9f, -16, 16), 14);
            Arrow.localRotation = Quaternion.Euler(0, 0, tilt);
        }
        float tilt;

        public bool Over(float x, float y, float w, float h) => Position.x >= x && Position.x < x + w && Position.y >= y && Position.y < y + h;
    }

    // ---- an inventory slot: the game's element, moved by SlotAnimationSystem and ItemAnimationSystem ----

    public sealed class Slot
    {
        public RectTransform Root;
        public float X, Y;       // top left on the canvas
        public Image Icon, Equiped, Queued;
        public TextMeshProUGUI Amount;
        public string Item;
        public bool Pressed;
        float scale = 1, rot;
        Vector2 sway;
        public float Appear = 9, Move = 9, Pulse = 9, Worn = 9;
        public Vector2 From;     // where a moving item came from, on the canvas
        public bool Lifted;      // the item on the cursor: left greyed in its slot
        Vector2 iconRest;

        public static Slot Make(Transform parent, float x, float y, float panelX, float panelY, string prefab = "InventoryElement", bool plain = false)
        {
            var go = Stage.Spawn(prefab, parent);
            var s = new Slot { Root = (RectTransform)go.transform, X = panelX + x, Y = panelY + y };
            // pivot in the middle so the slot grows about its centre
            s.Root.anchorMin = s.Root.anchorMax = new Vector2(0, 1);
            s.Root.pivot = new Vector2(.5f, .5f);
            s.Root.sizeDelta = new Vector2(64, 64);
            s.Root.anchoredPosition = new Vector2(x + 32, -y - 32);
            Off(go.transform, "equiped", "queued", "selected", "noteleport", "foodicon", "durability", "quality", "dropFocus", "binding");
            s.Icon = go.transform.Find("icon").GetComponent<Image>();
            s.Equiped = go.transform.Find("equiped").GetComponent<Image>();
            s.Queued = go.transform.Find("queued").GetComponent<Image>();
            s.Amount = go.transform.Find("amount").GetComponent<TextMeshProUGUI>();
            var bkg = go.GetComponent<Image>() ? go.GetComponent<Image>() : go.transform.Find("bkg")?.GetComponent<Image>();
            if (bkg && plain) bkg.color = new Color(.13f, .13f, .13f, .55f);   // on its own, not on a game panel
            s.iconRest = s.Icon.rectTransform.anchoredPosition;
            s.Set(null);
            return s;
        }

        public void Set(string item, string amount = "")
        {
            Item = item;
            Icon.gameObject.SetActive(item != null);
            if (item != null) Icon.sprite = Stage.Icon(item);
            Amount.text = amount;
        }

        public Vector2 Centre => new Vector2(X + 32, Y + 32);
        public bool Over(Pointer p) => p.Over(X - 3, Y - 3, 70, 70);

        public void Step(Pointer p, bool dragging)
        {
            bool mouse = p != null && Over(p);
            float target = Pressed ? .965f : mouse && dragging && Item == null ? 1.11f : mouse ? 1.08f : 1;
            scale = Damp(scale, target, 18);
            Vector2 swayTo = Vector2.zero;
            float rotTo = 0;
            if (mouse)
            {
                var d = Vector2.ClampMagnitude(p.Delta, 18) / 18;
                swayTo = -d * 2.25f;
                rotTo = -d.x * 1.8f;
            }
            sway = Damp(sway, swayTo, 13.5f);
            rot = Damp(rot, rotTo, 12.6f);
            Root.anchoredPosition = new Vector2(X - ox + 32 + sway.x, -(Y - oy) - 32 - sway.y);
            Root.localRotation = Quaternion.Euler(0, 0, rot);
            Root.localScale = Vector3.one * scale;

            // the item inside
            Appear += Dt; Move += Dt; Pulse += Dt; Worn += Dt;
            float item = 1, count = 1, marker = 1, turn = 0;
            if (Appear < .16f) item *= PopScale(Appear / .16f, .78f);
            if (Pulse < .16f) { float s = Mathf.Sin(Pulse / .16f * Mathf.PI); item *= 1 + .08f * s; count *= 1 + .12f * s; }
            if (Worn < .18f)
            {
                float s = Mathf.Sin(Worn / .18f * Mathf.PI);
                item *= 1 + .035f * s;
                turn = -2 * s;
                marker = PopScale(Worn / .18f, .65f);
            }
            Vector2 move = Vector2.zero;
            if (Move < .14f)
            {
                float raw = Move / .14f;
                move = (From - Centre) * (1 - EaseOutCubic(raw));
                if (raw > .55f) item *= 1 + .04f * Mathf.Sin((raw - .55f) / .45f * Mathf.PI);
            }
            Icon.rectTransform.anchoredPosition = iconRest + new Vector2(move.x, -move.y);
            Icon.rectTransform.localScale = Vector3.one * item;
            Icon.rectTransform.localRotation = Quaternion.Euler(0, 0, turn);
            Icon.color = Lifted ? Color.grey : Color.white;
            Amount.rectTransform.localScale = Vector3.one * count;
            Equiped.rectTransform.localScale = Vector3.one * marker;
            // a moving item is drawn over the slots it passes
            if (Move < .14f) Root.SetAsLastSibling();
        }

        float ox, oy;
        public Slot Within(float panelX, float panelY) { ox = panelX; oy = panelY; return this; }
    }

    // ---- a number counting to its new value: NumberRoll ----

    public sealed class Roll
    {
        float from, to, at = -9;
        public Roll(float value) { from = to = value; }
        float Now(float t) => Mathf.Lerp(from, to, EaseOutCubic((t - at) / .28f));
        public void To(float t, float value) { from = Now(t); to = value; at = t; }
        public void Show(float t, Action<int> write) => write(Mathf.RoundToInt(Now(t)));
    }

    public static void Fill(Image image, float amount)
    {
        image.type = Image.Type.Filled;
        image.fillMethod = Image.FillMethod.Vertical;
        image.fillOrigin = (int)Image.OriginVertical.Bottom;
        image.fillAmount = amount;
    }

    // ---- the item on the cursor: DragAnimationSystem ----

    public sealed class Drag
    {
        readonly RectTransform root;
        readonly Image icon;
        Vector2 smooth, offset, velocity;
        float rot, rotVelocity, spawn;
        public bool Active;
        public string Item;
        readonly TextMeshProUGUI count;

        public Drag(Transform parent)
        {
            root = Stage.Place(parent, "drag", 0, 0, 64, 64);
            icon = root.gameObject.AddComponent<Image>();
            icon.material = Stage.Real("item_icon");
            count = Label(root, "", 0, 42, 64, 22, 16, Color.white);
            root.gameObject.SetActive(false);
        }

        public void Take(string item, Pointer p, string amount = "")
        {
            count.text = amount;
            Active = true;
            Item = item;
            icon.sprite = Stage.Icon(item);
            root.gameObject.SetActive(true);
            root.SetAsLastSibling();
            smooth = p.Position;
            offset = velocity = Vector2.zero;
            rot = rotVelocity = spawn = 0;
        }

        public Vector2 Drop()
        {
            Active = false;
            root.gameObject.SetActive(false);
            return smooth + offset;
        }

        static float Spring(float c, ref float v, float to, float f, float damping)
        {
            v += ((to - c) * f * f - 2 * damping * f * v) * Dt;
            return c + v * Dt;
        }

        public void Step(Pointer p)
        {
            if (!Active) return;
            spawn += Dt;
            smooth = Vector2.Lerp(smooth, p.Position, 1 - Mathf.Exp(-26 * Dt));
            var d = Vector2.ClampMagnitude(p.Delta, 24);
            var to = Vector2.ClampMagnitude(-d * .17f, 4.25f);
            offset.x = Spring(offset.x, ref velocity.x, to.x, 15.6f, .68f);
            offset.y = Spring(offset.y, ref velocity.y, to.y, 15.6f, .68f);
            rot = Spring(rot, ref rotVelocity, -Mathf.Clamp(d.x / 18, -1, 1) * 16, 12.48f, .62f);
            var at = smooth + offset;
            root.anchoredPosition = new Vector2(at.x, -at.y);
            float t = Mathf.Clamp01(spawn / .16f);
            root.localScale = Vector3.one * (spawn >= .16f ? 1 : PopScale(t, .88f) + Mathf.Sin(t * Mathf.PI) * .025f);
            root.localRotation = Quaternion.Euler(0, 0, rot);
            p.Arrow.SetAsLastSibling();
        }
    }

    // ---- filming ----

    // Runs `seconds` of the clip, a picture every 1/50 s, into out/<name>/.
    public static void Film(string name, float seconds, Action<float> step)
    {
        var dir = "out/" + name;
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        int frames = Mathf.RoundToInt(seconds / Dt);
        var only = Environment.GetEnvironmentVariable("STILL");
        for (int f = 0; f < frames; f++)
        {
            step(f * Dt);
            if (string.IsNullOrEmpty(only) || only.Split(',').Any(s => Mathf.RoundToInt(float.Parse(s, System.Globalization.CultureInfo.InvariantCulture) / Dt) == f))
                Stage.Shoot($"{dir}/f{f:0000}.png");
        }
        Stage.Log.WriteLine($"{name}: {frames} frames");
    }
}
