using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

// What the script says is on the HUD right now. Which parts are wanted follows Smooth UI's own rules.
public sealed class HudState
{
    public bool Bar, Health, Food, Power, Stamina, Map, Rested, Mead, Eikthyr, Activator;
    public float Action = -1;                       // equip progress, -1 when not equipping
    public string ActionName;
    public bool ActionSword;                        // the thing being equipped is the one in slot 1
    public bool Holding;                            // the sword from slot 1 is in hand
    public (string icon, string amount, float wear)[] Slots;
    public (string icon, float left, bool again)[] Foods;
    public float HealthNow, HealthMax, StaminaNow, StaminaMax;
    public float Flash;                             // the red screen of a hit, 1 and fading
    public float Stagger;                           // how full the stagger bar is
    public bool Staggered;                          // the game shows it until a second after it empties
    public float MeadLeft = -1;                     // the potion's effect, -1 before it is drunk
    public float Cooldown;                          // Forsaken power, seconds left
    public float EikthyrLeft, RestedLeft;
}

// Valheim's HUD, where the game puts it.
public static class HudClip
{
    static void Stretch(Transform t)
    {
        var r = (RectTransform)t;
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = r.offsetMax = Vector2.zero;
        r.localScale = Vector3.one;
    }

    static void Width(Transform t, float w) => ((RectTransform)t).SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w);

    // StatusEffect.GetTimeString
    static string Clock(float left)
    {
        int n = Mathf.CeilToInt(left), m = n / 60;
        return m > 0 ? $"{m}:{n - m * 60:00}" : n.ToString();
    }

    // the grey portrait Smooth UI draws while the power cools down
    static Sprite Greyed(Sprite source)
    {
        var rect = source.textureRect;
        var rt = RenderTexture.GetTemporary((int)rect.width, (int)rect.height, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(source.texture, rt, new Vector2(rect.width / source.texture.width, rect.height / source.texture.height),
            new Vector2(rect.x / source.texture.width, rect.y / source.texture.height));
        var before = RenderTexture.active;
        RenderTexture.active = rt;
        var copy = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
        copy.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        RenderTexture.active = before;
        RenderTexture.ReleaseTemporary(rt);
        var pixels = copy.GetPixels32();
        for (int i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            byte dark = (byte)Mathf.RoundToInt(((54 * p.r + 183 * p.g + 19 * p.b) >> 8) * .58f);
            pixels[i] = new Color32(dark, dark, dark, p.a);
        }
        copy.SetPixels32(pixels);
        copy.Apply();
        return Sprite.Create(copy, new Rect(0, 0, copy.width, copy.height), new Vector2(.5f, .5f), source.pixelsPerUnit);
    }

    // several pieces faded as one
    sealed class Part
    {
        readonly CanvasGroup[] groups;
        float a;
        public Part(params Transform[] ts) { groups = ts.Where(t => t).Select(t => Kit.Group(t)).ToArray(); Set(0); }
        public void Step(bool wanted, float seconds) => Set(Mathf.MoveTowards(a, wanted ? 1 : 0, Kit.Dt / seconds));
        void Set(float v) { a = v; foreach (var g in groups) g.alpha = v; }
    }

    // GuiBar, as the game animates its health and stamina bars
    sealed class Gauge
    {
        readonly bool drain, fill; readonly float speed, delay;
        float value, max = 1, timer; public float Smooth; bool first = true;
        public Gauge(bool drain, bool fill, float speed, float delay) { this.drain = drain; this.fill = fill; this.speed = speed; this.delay = delay; }
        public float Step(float now, float of)
        {
            if (first) { first = false; value = now; max = of; return Smooth = Mathf.Clamp01(now / of); }
            if (max != of) { float held = Smooth * max; max = of; Smooth = Mathf.Clamp01(held / max); }
            if (value != now)
            {
                if ((now < value && drain) || (now > value && fill)) timer = delay;
                value = now;
            }
            timer -= Kit.Dt;
            if (timer > 0) return Smooth;
            float to = Mathf.Clamp01(value / max);
            Smooth = (to > Smooth && fill) || (to < Smooth && drain) ? Mathf.MoveTowards(Smooth, to, speed * Kit.Dt) : to;
            return Smooth;
        }
    }

    // Builds it all hidden; the returned step draws the state at time t.
    public static Action<float, HudState> Build(Transform root)
    {
        var hud = Stage.Spawn("IngameGui_HUD", root);
        Stretch(hud.transform);
        var hr = hud.transform.Find("hudroot");
        Stretch(hr);
        var keep = new[] { "HotKeyBar", "staminapanel", "healthpanel", "GuardianPower", "StatusEffects", "action_progress", "staggerpanel" };
        foreach (Transform c in hr) c.gameObject.SetActive(keep.Contains(c.name));
        foreach (Transform c in hud.transform) if (c != hr) c.gameObject.SetActive(false);

        // hotbar, as HotkeyBar fills it
        var bar = hr.Find("HotKeyBar");
        var slots = new Transform[8];
        float wearFull = 0;
        for (int i = 0; i < 8; i++)
        {
            var e = Stage.Spawn("HotKeyElement", bar).transform;
            var r = (RectTransform)e;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0, 1);
            r.anchoredPosition = new Vector2(i * 70, 0);
            Kit.Off(e, "equiped", "queued", "selected", "durability", "amount");
            e.Find("binding").GetComponent<TMP_Text>().text = (i + 1).ToString();
            wearFull = ((RectTransform)e.Find("durability/bar")).sizeDelta.x;
            slots[i] = e;
        }

        var panel = hr.Find("healthpanel");
        var health = panel.Find("Health");
        var fast = health.Find("fast/bar");
        var slow = health.Find("slow/bar");
        var hp = health.GetComponentsInChildren<TextMeshProUGUI>(true).First();

        var stamina = (RectTransform)hr.Find("staminapanel");
        stamina.anchoredPosition = new Vector2(0, 130);
        var stFast = stamina.Find("Stamina/stamina_fast/bar");
        var stSlow = stamina.Find("Stamina/stamina_slow/bar");
        var stText = stamina.Find("Stamina/StaminaText").GetComponent<TextMeshProUGUI>();

        var power = hr.Find("GuardianPower");
        power.Find("Name").GetComponent<TMP_Text>().text = "Eikthyr";
        var powerTime = power.Find("TimeText").GetComponent<TMP_Text>();
        var powerIcon = power.Find("Icon").GetComponent<Image>();
        Kit.Off(power, "selected", "TimeBar");
        var whole = powerIcon.sprite;
        var grey = Greyed(whole);

        // the bars' own speeds, from the HUD prefab
        Gauge healthFast = new Gauge(false, true, .25f, .5f), healthSlow = new Gauge(true, false, .25f, .5f),
            staminaFast = new Gauge(false, true, .25f, 0), staminaSlow = new Gauge(true, false, .5f, .25f);

        // the red screen a hit flashes
        var red = hud.GetComponentsInChildren<Image>(true).First(i => i.name == "Damaged");
        for (var up = red.transform.parent; up && up != hud.transform; up = up.parent) up.gameObject.SetActive(true);
        red.sprite = Stage.At("UI/textures/small/damage.asset");
        red.material = null;
        red.gameObject.SetActive(false);

        // status effects, placed as Hud.UpdateStatusEffects does
        var effects = hr.Find("StatusEffects");
        var template = effects.Find("SE_Template").gameObject;
        template.SetActive(false);
        var names = new[] { (Kit.StatusIcon("rested"), "Rested"), (Stage.Icon("potion_health_minor"), Data.Items["MeadHealthMinor"].Name), (whole, "Eikthyr") };
        var statuses = new List<Transform>();
        for (int i = 0; i < names.Length; i++)
        {
            var e = Object.Instantiate(template, effects, false).transform;
            e.gameObject.SetActive(true);
            ((RectTransform)e).anchoredPosition = new Vector2(-4 - i * 100, 0);
            e.Find("Icon").GetComponent<Image>().sprite = names[i].Item1;
            e.Find("Name").GetComponent<TMP_Text>().text = names[i].Item2;
            e.Find("Cooldown").gameObject.SetActive(i == 1);       // potions wear the cooldown frame
            statuses.Add(e);
        }
        var statusTime = statuses.Select(s => s.Find("TimeText").GetComponent<TMP_Text>()).ToArray();

        var action = hr.Find("action_progress");
        var actionBar = (RectTransform)action.Find("bar");
        float actionFull = actionBar.rect.width;
        var actionText = action.Find("Text").GetComponent<TMP_Text>();

        var mini = Stage.Spawn("IngameGui_HUD_Minimap", root);
        Stretch(mini.transform);
        Kit.Off(mini.transform, "large");
        var small = (RectTransform)mini.transform.Find("small");
        small.gameObject.SetActive(true);
        Kit.Off(small, "Key tip");
        Canvas.ForceUpdateCanvases();
        Map.Fill(small);
        Vector2 miniRest = small.anchoredPosition;
        var mapInfo = Kit.Group(small.Find("small_biome"));

        Part gBar = new Part(bar), gHealth = new Part(health, panel.Find("healthicon")),
            gFood = new Part(panel.Find("food0"), panel.Find("food1"), panel.Find("food2"), panel.Find("foodicon"), panel.Find("foodicon (1)")),
            gPower = new Part(power), gStagger = new Part(hr.Find("staggerpanel")), gStamina = new Part(stamina), gAction = new Part(action);
        var gStatus = statuses.Select(s => new Part(s)).ToArray();
        float aMap = 0;

        return (t, s) =>
        {
            gBar.Step(s.Bar, .2f);
            gHealth.Step(s.Health, .2f);
            gFood.Step(s.Food, .2f);
            gPower.Step(s.Power, .2f);
            gStamina.Step(s.Stamina, .2f);
            gStagger.Step(s.Staggered, .2f);
            var staggerBar = (RectTransform)hr.Find("staggerpanel/staggerbar/bar");
            staggerBar.sizeDelta = new Vector2(100 * s.Stagger, staggerBar.sizeDelta.y);
            gAction.Step(s.ActionName != null, .1f);
            aMap = Mathf.MoveTowards(aMap, s.Map ? 1 : 0, Kit.Dt / .1f);
            float slide = s.Map ? Mathf.Sin(aMap * Mathf.PI / 2) : 1 - Mathf.Cos(aMap * Mathf.PI / 2);
            small.anchoredPosition = miniRest + new Vector2((1 - slide) * (small.rect.width + 60), 0);
            small.gameObject.SetActive(aMap > 0);
            mapInfo.alpha = aMap;
            var shown = new[] { s.Rested, s.Mead, s.Eikthyr };
            for (int i = 0; i < 3; i++) gStatus[i].Step(shown[i], s.Activator ? .1f : .2f);
            statusTime[0].text = Clock(s.RestedLeft);
            statusTime[1].text = Clock(Mathf.Max(0, s.MeadLeft));
            // the list is packed in the order the effects arrived
            ((RectTransform)statuses[2]).anchoredPosition = new Vector2(-4 - 100, 0);
            ((RectTransform)statuses[1]).anchoredPosition = new Vector2(-4 - (s.EikthyrLeft > 0 ? 2 : 1) * 100, 0);
            red.gameObject.SetActive(s.Flash > 0);
            red.color = new Color(.53676474f, .53676474f, .53676474f, s.Flash);
            statusTime[2].text = Clock(Mathf.Max(0, s.EikthyrLeft));

            for (int i = 0; i < 8; i++)
            {
                var (icon, amount, wear) = s.Slots[i];
                var e = slots[i];
                var image = e.Find("icon").GetComponent<Image>();
                image.gameObject.SetActive(icon != null);
                if (icon != null) image.sprite = Stage.Icon(icon);
                e.Find("amount").gameObject.SetActive(amount != "");
                e.Find("amount").GetComponent<TMP_Text>().text = amount;
                var d = e.Find("durability");
                d.gameObject.SetActive(wear < 1);
                var db = (RectTransform)d.Find("bar");
                db.sizeDelta = new Vector2(wearFull * wear, db.sizeDelta.y);
            }
            var queued = slots[0].Find("queued").GetComponent<Image>();
            queued.gameObject.SetActive(s.Action >= 0 && s.ActionSword);
            if (s.Action >= 0)
            {
                Kit.Fill(queued, s.Action);
                if (s.ActionName != null)
                {
                    // the game draws this bar only for equips that take longer than half a second
                    Width(actionBar, actionFull * s.Action);
                    actionText.text = Data.Text["$hud_equipping"] + " " + s.ActionName;
                }
            }
            slots[0].Find("equiped").gameObject.SetActive(s.Holding);

            // health, food and stamina, sized as Hud.UpdateHealth, UpdateFood and UpdateStamina do
            float healthSize = Mathf.Ceil(s.HealthMax / 25 * 32);
            Width(health, healthSize);
            Width(fast, healthSize * healthFast.Step(s.HealthNow, s.HealthMax));
            Width(slow, healthSize * healthSlow.Step(s.HealthNow, s.HealthMax));
            hp.text = Mathf.CeilToInt(s.HealthNow).ToString();
            float staminaSize = s.StaminaMax / 25 * 32;
            Width(stamina, staminaSize + 16);
            Width(stFast, staminaSize * staminaFast.Step(s.StaminaNow / s.StaminaMax, 1));
            Width(stSlow, staminaSize * staminaSlow.Step(s.StaminaNow / s.StaminaMax, 1));
            stText.text = Mathf.CeilToInt(s.StaminaNow).ToString();
            for (int i = 0; i < 3; i++)
            {
                var (icon, left, again) = s.Foods[i];
                var f = panel.Find("food" + i);
                var image = f.Find("foodicon" + i).GetComponent<Image>();
                image.gameObject.SetActive(true);
                image.sprite = Stage.Icon(icon);
                image.color = again ? new Color(1, 1, 1, .7f + Mathf.Sin(t * 5) * .3f) : Color.white;
                var time = f.Find("time").GetComponent<TMP_Text>();
                time.gameObject.SetActive(true);
                time.text = left >= 60 ? Mathf.CeilToInt(left / 60) + "m" : Mathf.FloorToInt(left) + "s";
                time.color = left >= 60 ? Color.white : new Color(1, 1, 1, Mathf.Clamp01(.4f + Mathf.Sin(t * 10) * .6f));
            }

            bool cooling = s.Cooldown > 0;
            powerTime.text = cooling ? Clock(s.Cooldown) : Data.Text["$hud_ready"];
            powerIcon.sprite = cooling ? grey : whole;
        };
    }
}
