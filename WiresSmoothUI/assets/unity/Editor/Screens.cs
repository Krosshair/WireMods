using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

// One play session of a swamp-tier character, on one screen as the game lays it out (21:9, GUI scale 100%):
// the pack and a chest beside a forge, then the HUD while walking around, twice over, and round again.
// What happens follows the game's rules, and the HUD shows what Smooth UI would show.
public static class Screens
{
    public const float W = 2520, H = 1080, Zoom = 2 / 3f;
    const float Half = 8.5f, Seconds = Half * 4;
    const float Open1 = .35f, Close1 = Open1 + Half, Open2 = Close1 + Half, Close2 = Open2 + Half;
    const float Walk1 = Close1, Walk2 = Close2;          // HUD halves
    const float MaxCarry = 450;                          // 300 and the Megingjord

    // ---- small helpers ----

    static Transform T(Transform root, string path) => root.Find(path) ?? throw new Exception("no " + path + " under " + root.name);

    static void Say(Transform root, string path, string words)
    {
        var t = root.Find(path);
        var text = t ? t.GetComponent<TMP_Text>() : null;
        if (text) text.text = words; else Stage.Log.WriteLine("no text at " + path);
    }

    static Rect Box(Component c)
    {
        var corners = new Vector3[4];
        ((RectTransform)c.transform).GetWorldCorners(corners);
        return new Rect(corners[1].x + W / 2, H / 2 - corners[1].y, corners[2].x - corners[1].x, corners[1].y - corners[0].y);
    }

    // true on exactly one frame: the first that has reached the moment. (Rounding both to frame numbers
    // fired some moments twice and others never, because the halves start between two frames.)
    static bool At(float t, float when) => t >= when - .001f && t < when - .001f + Kit.Dt;
    static bool Between(float t, float a, float b) => t >= a && t < b;
    static float Out(float since, float over) => Kit.EaseOutCubic(since / over);

    // what lies in a slot
    sealed class It
    {
        public Data.Item D; public int N = 1, Q = 1; public float Wear = 1; public bool Worn;
        public It(string id, int n = 1, int q = 1) { D = Data.Items[id]; N = n; Q = q; }
        public string Amount => D.Stack > 1 ? $"{N}/{D.Stack}" : "";
    }

    sealed class Row
    {
        public RectTransform R; public CanvasGroup G; public Image Icon; public GameObject Mark; public Vector2 Rest;
        public Data.Recipe Recipe; public It Item;
        public Row(RectTransform r)
        {
            R = r; G = Kit.Group(r); Rest = r.anchoredPosition;
            Icon = T(r, "icon").GetComponent<Image>(); Mark = T(r, "selected").gameObject;
        }
        public void Step(float since, bool picked, float pickedSince)
        {
            float k = Out(since, .22f);
            R.anchoredPosition = Rest + new Vector2(-16 * (1 - k), 0);
            G.alpha = k;
            Mark.SetActive(picked);
            if (picked) Kit.Group(Mark.transform).alpha = Out(pickedSince, .2f);
            Icon.rectTransform.localScale = Vector3.one * (picked ? Kit.Pop(pickedSince, .2f, 1, 1.14f) : 1);
        }
    }

    sealed class Panel
    {
        readonly RectTransform r; readonly CanvasGroup g;
        public Panel(RectTransform r) { this.r = r; g = Kit.Group(r); }
        public void Step(float open, float shut)
        {
            float k = Out(open, .18f), s = Out(shut, .18f);
            g.alpha = k * (1 - s);
            r.localScale = Vector3.one * (Mathf.Lerp(.95f, 1, k) - .05f * s);
        }
    }

    sealed class Scroller
    {
        public float Value, Target; float speed; public float Max;
        public void Notch(float by) => Target = Mathf.Clamp(Target + by, 0, Max);
        public void Step()
        {
            const float omega = 5f / .3f;
            for (int i = 0; i < 4; i++)
            {
                speed += ((Target - Value) * omega * omega - speed * 2 * omega) * (Kit.Dt / 4);
                Value += speed * (Kit.Dt / 4);
            }
        }
    }

    public static void Run()
    {
        var root = Stage.Root;
        var hud = HudClip.Build(root);

        var screen = Stage.Spawn("IngameGui_Inventory", root);
        var sr = (RectTransform)screen.transform;
        sr.anchorMin = Vector2.zero; sr.anchorMax = Vector2.one;
        sr.offsetMin = sr.offsetMax = Vector2.zero;
        sr.localScale = Vector3.one;
        var frame = T(screen.transform, "root");
        var shown = new[] { "Player", "Info", "Crafting", "SplitDialog", "Skills" };
        foreach (Transform child in frame) child.gameObject.SetActive(shown.Contains(child.name));
        var player = (RectTransform)T(frame, "Player");
        var info = (RectTransform)T(frame, "Info");
        var crafting = (RectTransform)T(frame, "Crafting");
        var dialog = T(frame, "SplitDialog");
        var split = (RectTransform)T(dialog, "win_bkg");
        var container = T(player, "Container");
        var skills = T(frame, "Skills");
        Canvas.ForceUpdateCanvases();

        // ---- what is carried, and what the chest holds ----
        var pack = new It[8, 4];
        var box = new It[6, 4];   // a reinforced chest
        void Put(It[,] g, int x, int y, string id, int n = 1, int q = 1) => g[x, y] = new It(id, n, q);
        Put(pack, 0, 0, "SwordIron", 1, 2); Put(pack, 1, 0, "ShieldBanded", 1, 2); Put(pack, 2, 0, "BowHuntsman"); Put(pack, 3, 0, "Hammer", 1, 3);
        Put(pack, 4, 0, "Torch"); Put(pack, 5, 0, "Sausages", 8); Put(pack, 6, 0, "BlackSoup", 4); Put(pack, 7, 0, "MeadHealthMinor", 2);
        Put(pack, 0, 1, "Wood", 4); Put(pack, 1, 1, "Resin", 22); Put(pack, 2, 1, "LeatherScraps", 14); Put(pack, 4, 1, "Iron", 30);
        Put(pack, 5, 1, "Bloodbag", 6); Put(pack, 6, 1, "Entrails", 4); Put(pack, 7, 1, "Amber", 6); Put(pack, 0, 2, "TurnipStew", 2);
        Put(pack, 0, 3, "HelmetIron", 1, 2); Put(pack, 1, 3, "ArmorIronChest", 1, 2); Put(pack, 2, 3, "ArmorIronLegs", 1, 2);
        Put(pack, 3, 3, "CapeTrollHide"); Put(pack, 4, 3, "BeltStrength");
        foreach (var (x, y) in new[] { (0, 3), (1, 3), (2, 3), (4, 3) }) pack[x, y].Worn = true;
        pack[1, 0].Wear = .45f;
        Put(box, 0, 0, "Resin", 40); Put(box, 1, 0, "Entrails", 50); Put(box, 2, 0, "ElderBark", 40); Put(box, 3, 0, "IronScrap", 24);
        Put(box, 4, 0, "Turnip", 8); Put(box, 5, 0, "WitheredBone", 12); Put(box, 3, 1, "Guck", 17); Put(box, 0, 1, "SurtlingCore", 9);
        Put(box, 1, 1, "Ruby", 3); Put(box, 2, 1, "Flint", 30); Put(box, 0, 2, "ArrowIron", 64); Put(box, 1, 2, "PickaxeIron"); Put(box, 2, 2, "AxeIron");

        IEnumerable<It> Carried() => pack.Cast<It>().Where(i => i != null);
        int Armor() => Mathf.RoundToInt(Carried().Where(i => i.Worn && Tips.Type(i.D.Id) is 6 or 7 or 11 or 17).Sum(i => i.D.Armor + (i.Q - 1) * i.D.ArmorPerLevel));
        float Weight(It[,] g) => g.Cast<It>().Where(i => i != null).Sum(i => i.N * i.D.Weight);

        var levels = new[] { ("run", 39), ("jump", 34), ("unarmed", 8), ("woodcutting", 46), ("axes", 24), ("clubs", 31), ("bows", 37), ("knives", 9), ("blocking", 38),
            ("sneak", 17), ("swim", 14), ("pickaxes", 33), ("swords", 42), ("spears", 6), ("cooking", 29), ("fishing", 5), ("crafting", 21), ("farming", 12), ("dodge", 19) };
        Tips.SkillByType.Clear();
        var skillTypes = new Dictionary<string, int> { { "swords", 1 }, { "knives", 2 }, { "clubs", 3 }, { "polearms", 4 }, { "spears", 5 }, { "blocking", 6 }, { "axes", 7 },
            { "bows", 8 }, { "unarmed", 11 }, { "pickaxes", 12 }, { "woodcutting", 13 } };
        foreach (var (name, level) in levels)
            if (skillTypes.TryGetValue(name, out var type)) Tips.SkillByType[type] = level;

        // what counts towards the equipment totals, and which things a player made
        IEnumerable<string> WornIds() => Carried().Where(i => i.Worn && Tips.Type(i.D.Id) != 9).Select(i => i.D.Id);
        bool Made(string id) => Data.Recipes.Any(r => r.Item.Id == id) || Tips.Type(id) is 6 or 7 or 11 or 17 or 18 || id is "Hammer" or "Torch" or "Sausages" or "BlackSoup" or "TurnipStew";

        // ---- the slots ----
        Say(player, "Armor/ac_text", "48");
        Kit.Off(player, "help_Text");
        Say(container, "container_name", "Reinforced Chest");
        Kit.Off(container, "ContainerScroll");   // four rows fit: the game hides it
        Say(container, "TakeAll/Text", Data.Text["$inventory_takeall"]);
        Say(container, "StackAll/Text", Data.Text["$inventory_stackall"]);
        Say(info, "TitlePanel/charactername", "Viking");
        Kit.Off(info, "PVP/Checked");
        var armorText = T(player, "Armor/ac_text").GetComponent<TMP_Text>();
        var weightText = T(player, "Weight/weight_text").GetComponent<TMP_Text>();
        var chestWeight = container.Find("Weight")?.GetComponentInChildren<TMP_Text>(true);

        Kit.Slot[,] Grid(Transform grid, int width)
        {
            var at = grid.Find("Root") ?? grid;
            var area = Box(at);
            float left = (area.width - width * 70) / 2;
            var slots = new Kit.Slot[width, 4];
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < width; x++)
                    slots[x, y] = Kit.Slot.Make(at, left + x * 70, y * 70, area.x, area.y).Within(area.x, area.y);
            return slots;
        }
        var mine = Grid(T(player, "PlayerGrid"), 8);
        var theirs = Grid(T(container, "ContainerGrid"), 6);
        var all = mine.Cast<Kit.Slot>().Concat(theirs.Cast<Kit.Slot>()).ToArray();
        for (int x = 0; x < 8; x++)
        {
            var bind = mine[x, 0].Root.Find("binding");
            bind.gameObject.SetActive(true);
            bind.GetComponent<TMP_Text>().text = (x + 1).ToString();
        }
        float wearFull = ((RectTransform)mine[0, 0].Root.Find("durability/bar")).sizeDelta.x;
        void Show(Kit.Slot s, It it)
        {
            s.Set(it?.D.Icon, it?.Amount ?? "");
            var quality = s.Root.Find("quality");
            quality.gameObject.SetActive(it != null && it.D.MaxQuality > 1);
            if (it != null) quality.GetComponent<TMP_Text>().text = it.Q.ToString();
            s.Equiped.gameObject.SetActive(it != null && it.Worn);
            var wear = s.Root.Find("durability");
            wear.gameObject.SetActive(it != null && it.Wear < 1);
            if (it == null) return;
            var bar = (RectTransform)wear.Find("bar");
            bar.sizeDelta = new Vector2(wearFull * it.Wear, bar.sizeDelta.y);
        }
        for (int x = 0; x < 8; x++)
            for (int y = 0; y < 4; y++) { Show(mine[x, y], pack[x, y]); if (x < 6) Show(theirs[x, y], box[x, y]); }

        // ---- the split dialog ----
        Say(split, "Text", Data.Text["$inventory_splitstack"]);
        var splitAmount = T(split, "amount").GetComponent<TMP_Text>();
        T(split, "Icon_bkg/Icon").GetComponent<Image>().sprite = Stage.Icon(Data.Items["ArrowIron"].Icon);
        var splitName = split.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(c => c.name == "res_name");
        if (splitName) splitName.text = Data.Items["ArrowIron"].Name;
        Say(split, "Button_cancel/Text", "Cancel");
        Say(split, "Button_ok/Text", "OK");
        var slider = T(split, "Slider").GetComponent<Slider>();
        slider.wholeNumbers = true; slider.minValue = 1; slider.maxValue = 64;
        var splitPanel = new Panel(split);
        var splitShade = Kit.Group(T(dialog, "darken"));

        // ---- the forge ----
        const int Forge = 3;
        Say(crafting, "topic", Data.Text["$piece_forge"]);
        Say(crafting, "Level/level_text", Forge.ToString());
        var stationIcon = crafting.GetComponentsInChildren<Image>(true).FirstOrDefault(i => i.sprite && i.sprite.name.ToLower().Contains("workbench"))
            ?? (crafting.Find("station_icon") ? crafting.Find("station_icon").GetComponent<Image>() : null);
        Stage.Log.WriteLine("crafting children: " + string.Join(", ", crafting.Cast<Transform>().Select(c => c.name + (c.GetComponent<Image>() && c.GetComponent<Image>().sprite ? "=" + c.GetComponent<Image>().sprite.name : ""))));
        if (stationIcon) stationIcon.sprite = Stage.At(Data.Text["forgeicon"]);
        Say(crafting, "TabsButtons/Craft/Text", Data.Text["$inventory_craftbutton"].ToUpper());
        Say(crafting, "TabsButtons/UPGRADE/Text", Data.Text["$inventory_upgradebutton"].ToUpper());
        var craftTab = T(crafting, "TabsButtons/Craft").GetComponent<Button>();
        var upgradeTab = T(crafting, "TabsButtons/UPGRADE").GetComponent<Button>();
        void Tab(int which) { craftTab.interactable = which != 0; upgradeTab.interactable = which != 1; }

        // the player counts only what is in the pack
        int Have(Data.Item d, Dictionary<string, int> less) => Carried().Where(i => i.D == d).Sum(i => i.N) - (less != null && less.TryGetValue(d.Id, out var l) ? l : 0);
        int Cost((Data.Item item, int amount, int perLevel) n, int q) => q <= 1 ? n.amount : (q - 1) * n.perLevel;
        int StationFor(Data.Recipe r, int q) => Mathf.Max(1, r.Level) + q - 1;
        bool Can(Data.Recipe r, int q, Dictionary<string, int> less = null) => StationFor(r, q) <= Forge && r.Needs.All(n => Have(n.item, less) >= Cost(n, q));
        List<(Data.Recipe r, It it, bool can)> Listing(int tab, Dictionary<string, int> less, It extra)
        {
            var rows = tab == 0
                ? Data.Recipes.Select(r => (r, it: (It)null, can: Can(r, 1, less)))
                : Data.Recipes.Where(r => r.Item.MaxQuality > 1).SelectMany(r => Carried().Append(extra).Where(i => i != null && i.D == r.Item && i.Q < r.Item.MaxQuality)
                    .Select(i => (r, it: i, can: Can(r, i.Q + 1, less))));
            return rows.OrderByDescending(x => x.can).ThenBy(x => x.r.Item.Token).ThenBy(x => x.it?.Q ?? 0).ToList();
        }

        var list = (RectTransform)T(crafting, "RecipeList/Recipes");
        var template = T(list, "RecipeElement").gameObject;
        if (!list.parent.GetComponent<RectMask2D>()) list.parent.gameObject.AddComponent<RectMask2D>();
        list.anchorMin = list.anchorMax = new Vector2(0, 1);
        list.pivot = new Vector2(0, 1);
        list.anchoredPosition = Vector2.zero;
        var made = new List<Row>();
        var scroll = new Scroller();
        void Fill(int tab)
        {
            foreach (var old in made) Object.DestroyImmediate(old.R.gameObject);
            made.Clear();
            foreach (var (r, it, can) in Listing(tab, null, null))
            {
                var go = Object.Instantiate(template, list, false);
                go.SetActive(true);
                var rt = (RectTransform)go.transform;
                rt.anchoredPosition = new Vector2(0, -34 * made.Count);
                var icon = T(rt, "icon").GetComponent<Image>();
                icon.sprite = Stage.Icon(r.Item.Icon);
                // uncraftable: the grey copy of the icon material the mod uses, which fades with its row
                icon.color = can ? Color.white : new Color(.485f, .485f, .485f, 1);
                if (!can) { var grey = new Material(icon.material); grey.SetFloat("_Saturation", -1); icon.material = grey; }
                Say(rt, "name", r.Item.Name + (r.Amount > 1 ? " x" + r.Amount : ""));
                T(rt, "name").GetComponent<TMP_Text>().color = can ? Color.white : new Color(.66f, .66f, .66f);
                Kit.Off(rt, "Durability", "QualityLevel");
                if (it != null)
                {
                    var level = T(rt, "QualityLevel");
                    level.gameObject.SetActive(true);
                    level.GetComponent<TMP_Text>().text = it.Q.ToString();
                }
                made.Add(new Row(rt) { Recipe = r, Item = it });
            }
            float tall = Mathf.Max(545, made.Count * 34);
            list.sizeDelta = new Vector2(187, tall);
            scroll.Max = tall - 545;
            scroll.Target = Mathf.Min(scroll.Target, scroll.Max);
            scroll.Value = Mathf.Min(scroll.Value, scroll.Max);
        }
        var bar = T(crafting, "RecipeList/RecipeScroll").GetComponent<Scrollbar>();

        var about = T(crafting, "Decription");
        Kit.Off(about, "SelectVariant", "UpgradePanel", "OLD_QualityPanel");
        var craftType = about.Find("CraftType") ? about.Find("CraftType").GetComponent<TMP_Text>() : null;
        var bigIcon = T(about, "Icon").GetComponent<Image>();
        var bigName = T(about, "Name").GetComponent<TMP_Text>();
        var words = T(about, "Description").GetComponent<TMP_Text>();
        var needs = T(about, "requirements");
        var needSlots = new[] { "res_bkg", "res_bkg (1)", "res_bkg (2)", "res_bkg (3)" }.Select(n => T(needs, n)).ToArray();
        var stationLevel = T(needs, "level/MinLevel/level_text").GetComponent<TMP_Text>();
        var craftButton = (RectTransform)T(about, "craft_button_panel/CraftButton");
        var craftWords = T(craftButton, "Text").GetComponent<TMP_Text>();
        var craftColour = craftWords.color;
        var progress = T(about, "craft_button_panel/Progress");
        Say(progress, "Text", "Crafting");
        var fill = (RectTransform)T(progress, "progressbar/bar");
        float fillWidth = fill.sizeDelta.x;
        var progressGroup = Kit.Group(progress);
        Data.Recipe chosen = null; It chosenItem = null;
        var short_ = new bool[4];
        void Details()
        {
            var d = chosen.Item;
            int q = chosenItem == null ? 1 : chosenItem.Q + 1;
            bigIcon.sprite = Stage.Icon(d.Icon);
            bigName.text = d.Name + (chosen.Amount > 1 ? " x" + chosen.Amount : "");
            words.text = Tips.Tooltip(d.Id, q, true, chosen.Amount, 1, false, WornIds());
            if (craftType)
            {
                craftType.gameObject.SetActive(chosenItem != null);
                craftType.text = Data.Text["$inventory_upgrade"].Replace("$1", d.Name).Replace("$2", q.ToString());
            }
            var list4 = chosen.Needs.Select(n => (n.item, amount: Cost(n, q))).Where(n => n.amount > 0).ToList();
            for (int i = 0; i < 4; i++)
            {
                short_[i] = false;
                needSlots[i].gameObject.SetActive(i < list4.Count);
                if (i >= list4.Count) continue;
                T(needSlots[i], "res_icon").GetComponent<Image>().sprite = Stage.Icon(list4[i].item.Icon);
                Say(needSlots[i], "res_name", list4[i].item.Name);
                Say(needSlots[i], "res_amount", list4[i].amount.ToString());
                short_[i] = Have(list4[i].item, null) < list4[i].amount;
            }
            stationLevel.text = StationFor(chosen, q).ToString();
            craftWords.text = Data.Text[q > 1 ? "$inventory_upgradebutton" : "$inventory_craftbutton"];
            var button = craftButton.GetComponent<Button>();
            button.interactable = Can(chosen, q);
            craftWords.color = button.interactable ? craftColour : new Color(.5f, .5f, .5f);
        }
        var sliding = new[] { bigIcon.rectTransform, bigName.rectTransform, words.rectTransform }.Concat(needSlots.Select(s => (RectTransform)s)).ToArray();
        var slidingRest = sliding.Select(s => s.anchoredPosition).ToArray();
        var repair = (RectTransform)T(crafting, "RepairButton");

        // ---- the skills of someone who has got as far as the swamp ----
        var skillsFrame = (RectTransform)T(skills, "SkillsFrame");
        Say(skillsFrame, "topic", "Skills");
        Say(skillsFrame, "Closebutton/Text", "Close");
        Kit.Off(skills, "blur");
        var skillList = (RectTransform)T(skillsFrame, "Skills/SkillList");
        if (!skillList.GetComponent<RectMask2D>()) skillList.gameObject.AddComponent<RectMask2D>();
        var skillRoot = (RectTransform)T(skillList, "ListRoot");
        var skillTemplate = T(skillList, "SkillElement").gameObject;
        skillRoot.anchorMin = new Vector2(0, 1); skillRoot.anchorMax = new Vector2(1, 1); skillRoot.pivot = new Vector2(.5f, 1);
        skillRoot.sizeDelta = new Vector2(-10, levels.Length * 36);
        skillRoot.anchoredPosition = Vector2.zero;
        for (int i = 0; i < levels.Length; i++)
        {
            var skill = Data.Skills[levels[i].Item1];
            var e = (RectTransform)Object.Instantiate(skillTemplate, skillRoot, false).transform;
            e.gameObject.SetActive(true);
            e.anchorMin = e.anchorMax = e.pivot = new Vector2(0, 1);
            e.anchoredPosition = new Vector2(0, -36 * i);
            T(e, "icon_bkg/icon").GetComponent<Image>().sprite = Stage.At(skill.Icon);
            Say(e, "name", skill.Name);
            Say(e, "levelbar/leveltext", levels[i].Item2.ToString());
            Kit.Off(e, "levelbar/bonustext", "description");
            foreach (var (path, value) in new[] { ("levelbar_total/bar", levels[i].Item2 / 100f), ("levelbar/bar", levels[i].Item2 / 100f), ("currentlevel/bar", (i * 37 % 89 + 8) / 100f) })
            {
                var g = (RectTransform)T(e, path);
                g.sizeDelta = new Vector2(160 * value, g.sizeDelta.y);
            }
        }
        var skillScroll = new Scroller { Max = levels.Length * 36 - skillList.rect.height };
        var skillBar = T(skillsFrame, "Skills/SkillListScroll").GetComponent<Scrollbar>();
        var skillPanel = new Panel(skillsFrame);
        var skillShade = Kit.Group(T(skills, "darken"));

        var panels = new[] { (p: new Panel(player), at: 0f), (p: new Panel(info), at: .03f), (p: new Panel(crafting), at: .06f) };

        // ---- the keys, the message and the tooltip ----
        var key = Stage.Place(root, "key", W / 2 - 60, H / 2 - 60, 120, 120);
        var cap = Kit.Picture(key, "button", 0, 0, 120, 120);
        var label = Kit.Label(key, "", 0, 0, 120, 120, 44, Color.white);
        label.lineSpacing = -30;
        var keys = new (string name, float from, float to)[] { ("~\n`", Walk2 + 4.5f, Walk2 + 6.9f) };
        var keyShown = Kit.Group(key);
        keyShown.alpha = 0;
        float down = 0;
        // MessageCenter as the HudMessage prefab has it
        var message = Kit.Label(root, "", 0, H / 2 - 148 - 15, W, 30, 40, new Color(1, .80689657f, 0), "Valheim-AveriaSerifLibre");
        var thin = Stage.Real("Valheim-AveriaSerifLibre - Outline (Thin)");
        if (thin) message.fontSharedMaterial = thin;
        var messageShown = Kit.Group(message);
        var said = new List<(float at, string words)>();
        var glow = T(repair, "Glow").GetComponent<Image>();
        // the top left line, where MessageHud puts it
        var corner = Kit.Label(root, "", 46.5f, 124, 479, 30, 20, new Color(.8603f, .8603f, .8603f), "Valheim-AveriaSerifLibre", TextAlignmentOptions.MidlineLeft);
        var cornerShown = Kit.Group(corner);
        cornerShown.alpha = 0;

        // Health and stamina as the game keeps them, and food healing him all along.
        // First walk: he runs into a two star draugr, calls on Eikthyr, is hit, drinks a mead and fights it down.
        const float Sense = Walk1 + 1.8f, Press = Walk1 + 2.4f, Shout = Press + .5377f, Hit = Walk1 + 3.4f;
        const float Drink = Walk1 + 4.4f, Dead = Walk1 + 6.5f, Stow = Walk1 + 7.5f;
        var swings = new[] { Walk1 + 5.1f, Walk1 + 5.7f, Walk1 + 6.3f };
        // Second walk: he runs home, the sausages run low, he draws the sword so the hotbar is up,
        // and eats one from it.
        const float Low = Walk2 + 1.6f, Draw = Walk2 + 2.3f, Snack = Walk2 + 2.95f, Away = Walk2 + 7.4f;
        const float Regen = 8 * 1.5f;                    // sausages 3, turnip stew 2, black soup 3, and Rested
        float hp = -1, sp = -1, spRest = 0, spShown = -9, hitAt = -9, drunkAt = -1, nextFood = 3.5f;
        float stagger = 0, staggerShown = -9, snack = -1;
        int sipped = 0;
        Canvas.ForceUpdateCanvases();
        Vector2 Mid(Component c) => Box(c).center;
        Vector2 S(Kit.Slot s) => s.Centre + new Vector2(6, 8);
        var stackAll = (RectTransform)T(container, "StackAll");
        var ok = (RectTransform)T(split, "Button_ok");
        var skillsButton = (RectTransform)T(info, "Skills");
        var close = (RectTransform)T(skillsFrame, "Closebutton");
        var sliderBox = Box(slider);
        float Knob(float amount) => sliderBox.x + 5 + (sliderBox.width - 10) * (amount - 1) / 63;
        var listBox = Box(list.parent);

        // where each recipe will be when the mouse goes for it
        var craftRows = Listing(0, null, null);
        int RowOf(string id) => craftRows.FindIndex(x => x.r.Item.Id == id);
        float craftMax = Mathf.Max(0, craftRows.Count * 34 - 545);
        float down1 = Mathf.Clamp(RowOf("ShieldBanded") * 34 - 260, 0, craftMax);
        var after = Listing(1, new Dictionary<string, int> { { "Iron", 20 }, { "Wood", 4 }, { "LeatherScraps", 3 } }, new It("MaceIron"));
        int helmetRow = after.FindIndex(x => x.r.Item.Id == "HelmetIron");
        Stage.Log.WriteLine("craft: " + string.Join(", ", craftRows.Select(x => x.r.Item.Id + (x.can ? "*" : ""))));
        Stage.Log.WriteLine("upgrade after: " + string.Join(", ", after.Select(x => x.r.Item.Id + x.it.Q + (x.can ? "*" : ""))));
        Vector2 RowAt(int row, float scrolled) => new Vector2(listBox.x + 90, listBox.y + row * 34 - scrolled + 17);

        var centre = new Vector2(W / 2 + 40, H / 2 + 110);
        var m = new Kit.Pointer { Size = 46 };
        void Path(float from, params (float t, Vector2 p)[] points) { foreach (var (t, p) in points) m.At(from + t, p.x, p.y); }
        m.At(0, centre.x, centre.y);
        Path(Open1,
            (0, centre), (.45f, S(mine[0, 0])), (1.6f, S(mine[0, 0])), (1.92f, S(mine[5, 1])), (2.05f, S(mine[5, 1])),
            (2.5f, S(theirs[3, 2])), (2.6f, S(theirs[3, 2])), (2.92f, S(mine[3, 3])), (3.06f, S(mine[3, 3])),
            (3.38f, Mid(stackAll)), (3.55f, Mid(stackAll)), (3.86f, S(theirs[0, 2])), (4.0f, S(theirs[0, 2])),
            (4.22f, new Vector2(Knob(32), sliderBox.center.y)), (4.3f, new Vector2(Knob(32), sliderBox.center.y)),
            (4.52f, new Vector2(Knob(40), sliderBox.center.y)), (4.6f, new Vector2(Knob(40), sliderBox.center.y)), (4.78f, Mid(ok)), (4.9f, Mid(ok)),
            (5.2f, S(mine[3, 2])), (5.75f, S(mine[3, 2])), (6.45f, Mid(skillsButton)), (6.62f, Mid(skillsButton)),
            (6.95f, new Vector2(Box(skillList).xMax - 40, Box(skillList).center.y)), (7.55f, new Vector2(Box(skillList).xMax - 40, Box(skillList).center.y)),
            (7.85f, Mid(close)), (8.0f, Mid(close)), (8.4f, centre));
        Path(Open2,
            (0, centre), (.45f, RowAt(RowOf("IronNails"), 0)), (.6f, RowAt(RowOf("IronNails"), 0)), (.95f, RowAt(RowOf("BowHuntsman"), 0)),
            (1.1f, RowAt(RowOf("BowHuntsman"), 0)), (1.3f, new Vector2(listBox.x + 110, listBox.y + 300)), (1.55f, new Vector2(listBox.x + 110, listBox.y + 300)),
            (1.9f, RowAt(RowOf("ShieldBanded"), down1)), (2.15f, RowAt(RowOf("ShieldBanded"), down1)), (2.35f, new Vector2(listBox.x + 110, listBox.y + 200)),
            (2.55f, new Vector2(listBox.x + 110, listBox.y + 200)), (2.88f, RowAt(RowOf("MaceIron"), 0)), (3f, RowAt(RowOf("MaceIron"), 0)),
            (3.3f, Mid(craftButton)), (3.5f, Mid(craftButton)), (4.15f, S(mine[6, 0])), (4.48f, S(mine[6, 0])), (5.05f, Mid(bigIcon)), (5.3f, Mid(bigIcon)),
            (5.75f, Mid(repair)), (5.9f, Mid(repair)),
            (6.3f, Mid(upgradeTab)), (6.45f, Mid(upgradeTab)), (6.95f, RowAt(helmetRow, 0)), (7.1f, RowAt(helmetRow, 0)),
            (7.65f, Mid(craftTab)), (7.8f, Mid(craftTab)), (8.3f, centre));
        m.At(Seconds, centre.x, centre.y);
        m.Wiggle(Open1 + .8f, .35f, 12, 5).Wiggle(Open1 + 5.95f, .2f, 10, 5)
         .Circle(Open2 + .12f, .3f, 14, 1.5f).Circle(Open2 + 4.65f, .35f, 26, 1f).Wiggle(Open2 + 5.35f, .25f, 14, 5);
        m.Show(root);
        var pointer = m.Arrow.GetComponent<RawImage>();

        // the game's item tooltip: half a second on a slot, then it rides along with the mouse
        var tip = (RectTransform)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Stage.UI + "InventoryTooltip.prefab"), root, false).transform;
        Stage.Fix(tip.gameObject);
        tip.anchorMin = tip.anchorMax = new Vector2(0, 1);
        var tipBody = (RectTransform)T(tip, "Bkg");
        var tipGroup = Kit.Group(tip);
        tipGroup.alpha = 0;
        It hovered = null; float hoveredFor = 0, maxHealth = 0, maxStamina = 0;

        void Button(RectTransform r, bool pressed)
        {
            var b = r.GetComponent<Button>();
            bool usable = !b || b.interactable;
            bool over = usable && !pressed && pointer.color.a > .5f && Box(r).Contains(m.Position);
            r.localScale = Vector3.one * (pressed && usable ? .95f : over ? 1.025f : 1);
            if (!b || !b.targetGraphic) return;
            // a tab that is switched off keeps its own look
            if (!b.interactable && (b == craftTab || b == upgradeTab)) return;
            if (b.transition == Selectable.Transition.SpriteSwap && b.targetGraphic is Image image)
                image.overrideSprite = !usable ? b.spriteState.disabledSprite : pressed ? b.spriteState.pressedSprite : over ? b.spriteState.highlightedSprite : null;
            else if (b.transition == Selectable.Transition.ColorTint)
                b.targetGraphic.canvasRenderer.SetColor(!usable ? b.colors.disabledColor : pressed ? b.colors.pressedColor : over ? b.colors.highlightedColor : b.colors.normalColor);
        }
        var clicks = new (float at, Kit.Slot slot)[]
        {
            (Open1 + 1.98f, mine[5, 1]), (Open1 + 2.55f, theirs[3, 2]), (Open1 + 3f, mine[3, 3]), (Open1 + 3.95f, theirs[0, 2]), (Open1 + 5.15f, mine[3, 2]),
            (Open1 + 5.55f, mine[3, 2]), (Open2 + 4.35f, mine[6, 0]), (Open2 + 5.82f, mine[1, 0]),
        };
        var drag = new Kit.Drag(root);

        foreach (var own in root.GetComponentsInChildren<Canvas>(true))
            if (own.transform != root) own.overrideSorting = false;

        // ---- the show ----
        int tab = 0; float tabAt = -9, pickedAt = -9, armorAt = -9;
        var carried = new Kit.Roll(Mathf.Ceil(Weight(pack)));
        var stored = new Kit.Roll(Mathf.Ceil(Weight(box)));
        float amount = 32;
        It onCursor = null;
        // timed things: an equip in progress, and how long the HUD parts stay after their cause
        (Kit.Slot slot, It it, float from, float takes, bool off)? action = null;
        bool holding = false;
        float hotbarUntil = -9, ateUntil = -9, againUntil = -9, usedUntil = -9, newEikthyr = -9, ate = -1, used = -1;

        void Equip(Kit.Slot slot, It it, float t, bool off = false)
        {
            action = (slot, it, t, it.D.Id.StartsWith("Cape") ? 2f : .2f, off);
            if (off) { it.Worn = false; Show(slot, it); }
            if (slot != null) slot.Queued.gameObject.SetActive(true);
        }
        void Pick(Data.Recipe r, It it, float t) { chosen = r; chosenItem = it; pickedAt = t; Details(); }
        void Weigh(float t) { carried.To(t, Mathf.Ceil(Weight(pack))); stored.To(t, Mathf.Ceil(Weight(box))); }
        void Pop(Kit.Slot s, It it) { Show(s, it); s.Pulse = 0; }

        Fill(0);
        Tab(0);
        Pick(made[0].Recipe, null, -9);
        Stage.Log.WriteLine($"weight {Weight(pack)} armor {Armor()}");

        Kit.Film("menus", Seconds, t =>
        {
            if (At(t, Seconds - .05f))
            {
                Stage.Log.WriteLine($"end: chest arrows {box[0, 2].N}, pack arrows {pack[3, 2]?.N}, soup {pack[6, 0]?.N}, mead {pack[7, 0]?.N}, health {hp:0}, sword {pack[0, 0]?.Wear:0.000}, chest {pack[1, 3]?.Wear:0.000}, iron {pack[4, 1]?.N}, resin {pack[1, 1]?.D.Id}, repaired {pack[1, 0].Wear}");
                foreach (var x in said) Stage.Log.WriteLine($"message {x.at:0.00} {x.words}");
            }
            float a = t - Open1, b = t - Open2;
            m.Step(t);
            bool second = t >= (Close1 + Open2) / 2;
            float opened = second ? Open2 : Open1, closed = second ? Close2 : Close1;
            bool open = t >= opened && t < closed;
            foreach (var (p, late) in panels) p.Step(t - opened - late, t - closed);
            pointer.color = new Color(1, 1, 1, Out(t - opened, .1f) * (1 - Out(t - closed, .1f)));

            // ---- the pack and the chest ----
            if (At(a, 1.98f)) { drag.Take(pack[5, 1].D.Icon, m, pack[5, 1].Amount); mine[5, 1].Lifted = true; }
            if (At(a, 2.55f))
            {
                var from = drag.Drop();
                mine[5, 1].Lifted = false;
                box[3, 2] = pack[5, 1]; pack[5, 1] = null;
                Show(mine[5, 1], null); Show(theirs[3, 2], box[3, 2]);
                theirs[3, 2].From = from; theirs[3, 2].Move = 0;
                Weigh(t);
            }
            if (At(a, 3f)) Equip(mine[3, 3], pack[3, 3], t);
            splitPanel.Step(a - 3.95f, a - 4.86f);
            splitShade.alpha = Out(a - 3.95f, .18f) * (1 - Out(a - 4.86f, .18f));
            if (Between(a, 4.3f, 4.6f)) amount = Mathf.Clamp(Mathf.Round(1 + (m.Position.x - sliderBox.x - 5) / (sliderBox.width - 10) * 63), 1, 64);
            slider.value = amount;
            splitAmount.text = $"{amount}/64";
            if (At(a, 4.88f))
            {
                onCursor = new It("ArrowIron", (int)amount);
                box[0, 2].N -= onCursor.N; Pop(theirs[0, 2], box[0, 2]);
                Weigh(t);
                drag.Take(onCursor.D.Icon, m, onCursor.Amount);
            }
            if (At(a, 5.15f) && onCursor != null)
            {
                var from = drag.Drop();
                pack[3, 2] = onCursor; onCursor = null;
                Show(mine[3, 2], pack[3, 2]); mine[3, 2].From = from; mine[3, 2].Move = 0;
                Weigh(t);
            }
            // ammunition is equipped at once
            if (At(a, 5.55f)) { pack[3, 2].Worn = true; Show(mine[3, 2], pack[3, 2]); mine[3, 2].Worn = 0; }
            if (At(a, 3.45f))
            {
                // place stacks: matching things join the chest's stacks, and what doesn't fit starts a new one
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 8; x++)
                    {
                        var it = pack[x, y];
                        if (it == null || it.Worn || !box.Cast<It>().Any(c => c != null && c.D == it.D)) continue;
                        for (int cy = 0; cy < 4; cy++)
                            for (int cx = 0; cx < 6; cx++)
                            {
                                var c = box[cx, cy];
                                if (c == null || c.D != it.D || c.N >= c.D.Stack || it.N == 0) continue;
                                int move = Mathf.Min(it.N, c.D.Stack - c.N);
                                c.N += move; it.N -= move;
                                Pop(theirs[cx, cy], c);
                            }
                        for (int cy = 3; cy >= 0 && it.N > 0; cy--)
                            for (int cx = 0; cx < 6 && it.N > 0; cx++)
                                if (box[cx, cy] == null)
                                {
                                    box[cx, cy] = new It(it.D.Id, it.N); it.N = 0;
                                    Show(theirs[cx, cy], box[cx, cy]);
                                    theirs[cx, cy].From = mine[x, y].Centre; theirs[cx, cy].Move = 0;
                                }
                        pack[x, y] = null;
                        Show(mine[x, y], null);
                    }
                Weigh(t);
            }
            skillPanel.Step(a - 6.58f, a - 7.95f);
            skillShade.alpha = Out(a - 6.58f, .18f) * (1 - Out(a - 7.95f, .18f));
            skills.gameObject.SetActive(Between(a, 6.58f, 8.2f));
            if (At(a, 0)) { skillScroll.Value = skillScroll.Target = 0; }
            foreach (float notch in new[] { 7.05f, 7.15f, 7.25f, 7.45f, 7.55f }) if (At(a, notch)) skillScroll.Notch(72);
            skillScroll.Step();
            skillRoot.anchoredPosition = new Vector2(0, skillScroll.Value);
            skillBar.size = skillList.rect.height / (levels.Length * 36);
            skillBar.value = 1 - skillScroll.Value / skillScroll.Max;
            Button(stackAll, Between(a, 3.43f, 3.6f));
            Button(ok, Between(a, 4.82f, 4.94f));
            Button(skillsButton, Between(a, 6.5f, 6.65f));
            Button(close, Between(a, 7.88f, 8.02f));

            // ---- the forge ----
            foreach (float notch in new[] { 1.3f, 1.38f, 1.46f, 1.54f }) if (At(b, notch)) scroll.Notch(down1 / 4);
            foreach (float notch in new[] { 2.3f, 2.38f, 2.46f, 2.54f }) if (At(b, notch)) scroll.Notch(-down1 / 4);
            void Choose(string id) { var row = made.First(r => r.Recipe.Item.Id == id); Pick(row.Recipe, row.Item, t); }
            if (At(b, .55f)) Choose("IronNails");
            if (At(b, 1.05f)) Choose("BowHuntsman");
            if (At(b, 2.05f)) Choose("ShieldBanded");
            if (At(b, 2.95f)) Choose("MaceIron");
            const float Craft = Open2 + 3.35f, Done = Craft + 2;
            if (At(t, Done))
            {
                var free = Enumerable.Range(0, 32).Select(i => (i % 8, i / 8)).First(p => pack[p.Item1, p.Item2] == null);
                pack[free.Item1, free.Item2] = new It(chosen.Item.Id);
                Show(mine[free.Item1, free.Item2], pack[free.Item1, free.Item2]); mine[free.Item1, free.Item2].Appear = 0;
                foreach (var n in chosen.Needs)
                {
                    var (x, y) = Enumerable.Range(0, 32).Select(i => (i % 8, i / 8)).First(p => pack[p.Item1, p.Item2]?.D == n.item);
                    pack[x, y].N -= n.amount;
                    if (pack[x, y].N <= 0) { pack[x, y] = null; Show(mine[x, y], null); }
                    else Pop(mine[x, y], pack[x, y]);
                }
                Weigh(t);
                Fill(tab); tabAt = t; Details();
            }
            // eating from the pack while the forge works: the food is running out
            if (At(b, 4.35f))
            {
                var soup = Data.Items["BlackSoup"];
                ate = t; ateUntil = t + 1; pack[6, 0].N--; Pop(mine[6, 0], pack[6, 0]); Weigh(t);
                said.Add((t, Tips.L($" +{soup.Food} $item_food_health  +{soup.FoodStamina} $item_food_stamina ")));
            }
            if (At(b, 5.82f))
            {
                pack[1, 0].Wear = 1; Show(mine[1, 0], pack[1, 0]); mine[1, 0].Worn = 0;
                said.Add((t, Tips.L("$msg_repaired").Replace("$1", pack[1, 0].D.Name)));
            }
            if (At(b, 6.38f)) { tab = 1; Tab(1); scroll.Value = scroll.Target = 0; Fill(1); tabAt = t; Pick(made[0].Recipe, made[0].Item, t); }
            if (At(b, 7.02f)) Choose("HelmetIron");
            if (At(b, 7.72f)) { tab = 0; Tab(0); scroll.Value = scroll.Target = 0; Fill(0); tabAt = t; Pick(made[0].Recipe, made[0].Item, t); }
            scroll.Step();
            list.anchoredPosition = new Vector2(0, scroll.Value);
            bar.size = 545f / Mathf.Max(545, made.Count * 34);
            bar.value = scroll.Max > 0 ? 1 - scroll.Value / scroll.Max : 1;
            float listAt = Mathf.Max(tabAt, opened);
            for (int i = 0; i < made.Count; i++)
                made[i].Step(t - listAt - Mathf.Min(.3f, i * .025f), made[i].Recipe == chosen && made[i].Item == chosenItem, t - pickedAt);
            float detailsAt = Mathf.Max(pickedAt, opened);
            for (int i = 0; i < sliding.Length; i++)
            {
                float k = Out(t - detailsAt - i * .025f, .2f);
                sliding[i].anchoredPosition = slidingRest[i] + new Vector2(14 * (1 - k), 0);
                Kit.Group(sliding[i]).alpha = k;
            }
            for (int i = 0; i < 4; i++)
                if (needSlots[i].gameObject.activeSelf)
                    T(needSlots[i], "res_amount").GetComponent<TMP_Text>().color = short_[i] && Mathf.Sin(t * 10) > 0 ? Color.red : Color.white;
            bigIcon.rectTransform.localScale = Vector3.one * Kit.Pop(t - pickedAt, .2f, 1, 1.14f);
            Button(craftButton, Between(b, 3.3f, 3.48f));
            Button((RectTransform)upgradeTab.transform, Between(b, 6.3f, 6.46f));
            Button((RectTransform)craftTab.transform, Between(b, 7.64f, 7.8f));
            bool repairable = Carried().Any(i => i.Wear < 1);
            repair.GetComponent<Button>().interactable = repairable;
            glow.gameObject.SetActive(repairable);
            var shine = glow.color; shine.a = .5f + Mathf.Sin(t * 5) * .5f; glow.color = shine;
            Button(repair, Between(b, 5.76f, 5.92f));
            progress.gameObject.SetActive(t >= Craft && t < Done + .2f);
            craftButton.gameObject.SetActive(!(t >= Craft && t < Done));
            progressGroup.alpha = 1 - Out(t - Done, .18f);
            fill.sizeDelta = new Vector2(fillWidth * Mathf.Clamp01((t - Craft) / (Done - Craft)), fill.sizeDelta.y);

            // ---- walking about: the keys ----
            if (At(t, Walk1 + .1f) || At(t, Draw)) { action = (null, pack[0, 0], t, .2f, false); }
            if (At(t, Stow) || At(t, Away)) { action = (null, pack[0, 0], t, .2f, true); holding = false; }   // the slot drains, the hotbar stays up
            foreach (float swing in swings)
                if (At(t, swing))
                {
                    // ten stamina a swing, a third less at full skill, and one point off the sword
                    sp -= 10 * (1 - .33f * .42f); spRest = 1;
                    pack[0, 0].Wear -= 1f / 250; Show(mine[0, 0], pack[0, 0]);
                }
            if (At(t, Drink)) { drunkAt = t; pack[7, 0].N--; Pop(mine[7, 0], pack[7, 0]); Weigh(t); }
                        if (At(t, Shout)) { used = t; usedUntil = t + 1.25f; newEikthyr = t + 1; said.Add((t, Tips.L("$se_eikthyr_start"))); }

            // an equip takes its time, and fills the slot meanwhile
            float progressed = -1; string equipping = null; bool sword = false;
            if (action is var (slot, thing, since, takes, off) && action != null)
            {
                float k = (t - since) / takes;
                if (k < 1)
                {
                    float f = Mathf.SmoothStep(0, 1, k);
                    progressed = off ? 1 - f : f;
                    equipping = takes > .5f ? thing.D.Name : null; sword = thing == pack[0, 0];
                    if (slot != null) Kit.Fill(slot.Queued, progressed);
                }
                else
                {
                    if (slot != null) slot.Queued.gameObject.SetActive(false);
                    if (!off)
                    {
                        if (slot == null) { holding = true; hotbarUntil = t + .25f; }
                        else { thing.Worn = true; Show(slot, thing); slot.Worn = 0; }
                        if (thing.D.Id.StartsWith("Cape")) armorAt = t;
                    }
                    else if (slot == null) hotbarUntil = t + .25f;
                    action = null;
                }
            }
            armorText.text = Armor().ToString();
            armorText.rectTransform.localScale = Vector3.one * Kit.Pop(t - armorAt, .2f, 1, 1.25f);
            weightText.text = $"{Mathf.Ceil(Weight(pack))}/{MaxCarry}";
            if (chestWeight) chestWeight.text = Mathf.Ceil(Weight(box)).ToString();

            // ---- the HUD, by Smooth UI's own rules ----
            var now = keys.FirstOrDefault(k => Between(t, k.from - .15f, k.to + .15f));
            bool activator = now.name != null && now.name.Contains("`") && Between(t, now.from, now.to);
            var foods = new (string icon, float left, bool again)[3];

            float health = 25, stamina = 50;
            var eaten = new[] { ("Sausages", snack < 0 ? 750 + Low - t : 1500 - (t - snack)), ("TurnipStew", 1200 - t), ("BlackSoup", ate < 0 ? 60 + Walk1 + 7.6f - t : 1200 - (t - ate)) };
            for (int i = 0; i < 3; i++)
            {
                var d = Data.Items[eaten[i].Item1];
                float left = eaten[i].Item2, strength = Mathf.Pow(Mathf.Clamp01(left / d.Burn), .3f);
                health += d.Food * strength;
                stamina += d.FoodStamina * strength;
                foods[i] = (d.Icon, left, left < d.Burn / 2);
            }
            if (At(t, Low)) againUntil = t + 1;
            if (At(t, Snack))
            {
                var food = Data.Items["Sausages"];
                snack = t; ateUntil = t + 1; pack[5, 0].N--; Pop(mine[5, 0], pack[5, 0]); Weigh(t);
                said.Add((t, Tips.L($" +{food.Food} $item_food_health  +{food.FoodStamina} $item_food_stamina ")));
            }
            bool expiring = foods.Any(f => f.left < 60);
            float cooldown = used < 0 ? 0 : 1200 - (t - used);

            // the body: full at the start, then whatever happens to it
            if (hp < 0) { hp = health; sp = stamina; }
            hp = Mathf.Min(hp, health); sp = Mathf.Min(sp, stamina);
            bool combat = t >= Sense && t < Dead + 1;          // a second after it stops sensing him
            float threshold = .4f * health;
            stagger = Mathf.Max(0, stagger - threshold / 5 * Kit.Dt);
            if (At(t, Hit))
            {
                // a two star draugr's sword: 58 doubled, the game's random share of it, then his armour
                float raw = 58 * 2 * .87f, armor = Armor();
                float dealt = armor < raw / 2 ? raw - armor : Mathf.Clamp01(raw / (armor * 4)) * raw;
                hp -= dealt; hitAt = t; stagger = Mathf.Min(threshold, stagger + dealt);
                pack[1, 3].Wear -= dealt / 1200; Show(mine[1, 3], pack[1, 3]);       // the chest piece takes the wear
                Stage.Log.WriteLine($"hit at {t:0.00} for {dealt:0}: {hp:0}/{health:0}, armor {armor}");
            }
            if (stagger > 0) staggerShown = t + 1;
            // the potion's 50, five a second for ten seconds
            if (drunkAt >= 0 && sipped < 10 && t - drunkAt > sipped + 1) { sipped++; hp = Mathf.Min(health, hp + 5); }
            if (t >= nextFood) { nextFood += 10; hp = Mathf.Min(health, hp + Regen); Stage.Log.WriteLine($"food tick {t:0.00}: {hp:0}/{health:0}"); }
            // running: sword and iron slow him, and Eikthyr takes six tenths off what it costs
            float runs = 8 * Mathf.Lerp(1, .5f, .39f) * Kit.Dt;
            if (t >= Walk1 + .32f && t < Sense) { sp -= runs * 1.15f; spRest = 1; }
            if (t >= Walk2 + .1f && t < Walk2 + 2.2f) { sp -= runs * 1.1f * .4f; spRest = 1; }
            spRest -= Kit.Dt;
            if (sp < stamina && spRest <= 0) sp = Mathf.Min(stamina, sp + (6 + (1 - sp / stamina) * 6) * 2 * Kit.Dt);
            if (activator || sp < stamina - .001f) spShown = t + 1;
            var hotSlots = new (string, string, float)[8];
            for (int x = 0; x < 8; x++) hotSlots[x] = (pack[x, 0]?.D.Icon, pack[x, 0]?.Amount.Replace("/", " / ") ?? "", pack[x, 0]?.Wear ?? 1);
            hud(t, new HudState
            {
                Slots = hotSlots, Foods = foods, HealthNow = hp, HealthMax = health, StaminaNow = sp, StaminaMax = stamina,
                Flash = hitAt < 0 ? 0 : Mathf.Clamp01(1 - (t - hitAt) * 4),
                Stagger = stagger / threshold, Staggered = t < staggerShown,
                Mead = drunkAt >= 0 && (activator || t < drunkAt + 1), MeadLeft = drunkAt < 0 ? -1 : 120 - (t - drunkAt),
                Holding = holding, Action = progressed, ActionName = equipping, ActionSword = sword,
                Activator = activator,
                Bar = combat || activator || holding || (progressed >= 0 && sword) || t < hotbarUntil,
                Health = open || combat || activator || hp < health * .951f,
                Food = open || combat || activator || expiring || t < ateUntil || t < againUntil,
                Power = open || combat || activator || t < usedUntil,
                Stamina = t < spShown,
                Map = activator,
                Rested = activator, Eikthyr = used >= 0 && (activator || t < newEikthyr),
                Cooldown = cooldown, EikthyrLeft = used < 0 ? 0 : 300 - (t - used), RestedLeft = 839 - t,
            });

            // the keycap comes up only to be pressed
            keyShown.alpha = 0;                              // the pull-up is shown without its key; the description has it
            if (now.name != null)
            {
                label.text = now.name;
                label.fontSize = 56;
            }
            down = Mathf.MoveTowards(down, now.name != null && Between(t, now.from, now.to) ? 1 : 0, Kit.Dt / .05f);
            key.localScale = Vector3.one * (1 - .1f * down);
            cap.color = Color.Lerp(Color.white, new Color(.72f, .64f, .52f), down);
            label.color = Color.Lerp(Color.white, Kit.Gold, down);
            if (drunkAt >= 0) corner.text = Tips.L("$se_potion_start");
            cornerShown.alpha = drunkAt < 0 ? 0 : Mathf.Clamp01(1 - (t - drunkAt) / 4);
            // shown at once, then fading over four seconds
            var last = said.LastOrDefault(x => x.at <= t);
            if (last.words != null) message.text = last.words;
            messageShown.alpha = last.words == null ? 0 : Mathf.Clamp01(1 - (t - last.at) / 4);

            // ---- slots, the cursor's item, the tooltip ----
            foreach (var s in all) s.Pressed = clicks.Any(c => c.slot == s && Between(t, c.at - .08f, c.at + .14f));
            foreach (var s in all) s.Step(open ? m : null, drag.Active);
            drag.Step(m);

            maxHealth = health; maxStamina = stamina;
            It under = null;
            bool covered = Between(a, 3.95f, 4.86f) || Between(a, 6.58f, 7.95f) || drag.Active || !open;
            if (!covered)
                for (int x = 0; x < 8; x++)
                    for (int y = 0; y < 4; y++)
                    {
                        if (mine[x, y].Over(m)) under = pack[x, y];
                        if (x < 6 && theirs[x, y].Over(m)) under = box[x, y];
                    }
            if (under != hovered) { hovered = under; hoveredFor = 0; }
            else if (under != null) hoveredFor += Kit.Dt;
            float since2 = hoveredFor - .5f;
            tipGroup.alpha = hovered != null && since2 >= 0 ? Out(since2, .12f) : 0;
            if (hovered != null && Mathf.Abs(since2) < Kit.Dt * .5f)
            {
                Say(tipBody, "Topic", hovered.D.Name);
                Say(tipBody, "Text", Tips.Tooltip(hovered.D.Id, hovered.Q, false, hovered.N, hovered.Wear, Made(hovered.D.Id), WornIds(), maxHealth, maxStamina));
                Stage.Log.WriteLine($"tooltip {hovered.D.Id} at {t:0.00}");
                LayoutRebuilder.ForceRebuildLayoutImmediate(tipBody);
                LayoutRebuilder.ForceRebuildLayoutImmediate(tipBody);
                // the parent's corner is 5 from the mouse, the body hangs from it; kept on screen as the game keeps it
                float tx = Mathf.Min(m.Position.x + 5, W - tipBody.rect.width), ty = Mathf.Min(m.Position.y + 35, H - tipBody.rect.height);
                tip.anchoredPosition = new Vector2(tx - 5, -(ty - 35));
                tip.localScale = Vector3.one * Mathf.Lerp(.96f, 1, Out(since2, .12f));
            }
            m.Arrow.SetAsLastSibling();
        });
    }
}
