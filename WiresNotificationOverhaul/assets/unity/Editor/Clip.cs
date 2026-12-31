using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using WiresNotificationOverhaul;
using Plugin = WiresNotificationOverhaul.WiresNotificationOverhaulPlugin;

// The showcase: one stretch of chores at a base, filmed with the mod's own notification code on its
// default settings. Each message is what the game sends for the thing the player is doing.
public static class Clip
{
    const float Dt = .02f, Seconds = 43f, W = 412, H = 204, Zoom = 2.5f;
    static MessageHud hud;

    public static void Run()
    {
        Stage.Log = new StreamWriter("clip.log") { AutoFlush = true };
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Stage.LoadPaddings();
            Stage.LoadMaterials("Valheim-AveriaSerifLibre", "Valheim-AveriaSerifLibre - Outline");
            ObjectDB.instance.resting.m_icon = Effect("resting");
            if (Environment.GetEnvironmentVariable("ICON") != null) Icon();
            else Film();
            Stage.Log.WriteLine("done");
        }
        catch (Exception e) { Stage.Log.WriteLine(e.ToString()); }
    }

    static Sprite Item(string name) => Stage.Icon(name);
    static Sprite Piece(string name) => Stage.At($"Editor/GameElements/Pieces/icons/{name}.asset");
    static Sprite Effect(string name) => Stage.At($"Editor/GameElements/StatusEffects/icons/{name}.asset");

    // the items the mod looks up by the name in a message
    static void Known(string token, string icon)
    {
        var drop = new GameObject(token).AddComponent<ItemDrop>();
        drop.m_itemData.m_shared.m_name = token;
        drop.m_itemData.m_shared.m_icons = new[] { Item(icon) };
        ObjectDB.instance.m_items.Add(drop.gameObject);
    }

    static void Film()
    {
        Stage.Build(W, H, Zoom);
        MakeHud();
        Known("$item_wood", "wood");
        Known("$item_coal", "coal");
        Known("$item_copperore", "copperore");

        var events = Timeline();
        var dir = "out/frames";
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var still = Environment.GetEnvironmentVariable("STILL");
        int frames = Mathf.RoundToInt(Seconds / Dt), next = 0;
        for (int f = 0; f < frames; f++)
        {
            WiresNotificationOverhaul.Time.unscaledTime = f * Dt;
            while (next < events.Count && Mathf.RoundToInt(events[next].at / Dt) <= f) events[next++].what();
            NotificationSystem.Tick(hud, Dt);
            Arrange();
            if (string.IsNullOrEmpty(still) || Array.Exists(still.Split(','), s => Mathf.RoundToInt(float.Parse(s) / Dt) == f))
                Stage.Shoot($"{dir}/f{f:0000}.png");
        }
    }

    // what the game's own update loop would do to the canvas after a change
    static void Arrange()
    {
        foreach (var canvas in Stage.Root.GetComponentsInChildren<Canvas>())
            canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
        foreach (var image in Stage.Root.GetComponentsInChildren<Image>())
            if (!image.GetComponent<Pad>()) image.gameObject.AddComponent<Pad>();
        foreach (var group in Stage.Root.GetComponentsInChildren<LayoutGroup>())
            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)group.transform);
    }

    // the game's two message texts: font, size, style and colours as in IngameGui.prefab
    static void MakeHud()
    {
        var root = new GameObject("MessageHud", typeof(RectTransform)).GetComponent<RectTransform>();
        root.SetParent(Stage.Root, false);
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = root.offsetMax = Vector2.zero;
        hud = MessageHud.instance = root.gameObject.AddComponent<MessageHud>();

        // drawn outside the game the letters come out a hair thin inside their outline; these two are fitted
        // to the game's own text in icon_scene.png (the material has .175 and .175)
        var outline = Stage.Real("Valheim-AveriaSerifLibre - Outline");
        outline.SetFloat("_FaceDilate", .19f);
        outline.SetFloat("_OutlineWidth", .16f);

        TMP_Text Text(string name, Color colour)
        {
            var text = Stage.Place(root, name, 0, 0, 479, 30).gameObject.AddComponent<TextMeshProUGUI>();
            text.font = Stage.fonts["Valheim-AveriaSerifLibre"];
            text.fontSharedMaterial = Stage.Real("Valheim-AveriaSerifLibre - Outline");
            text.fontSize = 20;
            text.fontStyle = FontStyles.Bold;
            text.color = colour;
            text.alignment = TextAlignmentOptions.Left;
            // the editor hands back a stand-in for a missing component, which the mod's ?? would keep
            text.gameObject.AddComponent<LayoutElement>();
            return text;
        }
        hud.m_messageText = Text("Message", new Color(.86f, .86f, .86f));
        hud.m_messageCenterText = Text("MessageCenter", new Color(1f, .807f, 0f));
    }

    // the mod's icon: the stack under the hotbar (icon_bg.png), at the game's own sizes and default place.
    // The canvas is the 391 HUD units the icon shows; the stack's corner is 40, 160 on screen.
    static void Icon()
    {
        Plugin.MaxVisibleNotifications.Value = 7;
        Plugin.NotificationsPosition.Value = NotificationSystem.DefaultPosition + new Vector2(-22, 29);
        // drawn at his screen's own scale and then shrunk, as a screenshot would be
        Stage.Build(391, 391, 4f / 3);
        // the screenshot is drawn in the same pass, so the text blends into it as it does in game
        var scene = new Texture2D(2, 2);
        scene.LoadImage(File.ReadAllBytes("icon_bg.png"));
        var backdrop = Stage.Place(Stage.Root, "scene", 0, 0, 391, 391).gameObject;
        backdrop.AddComponent<RawImage>().texture = scene;
        // the mod sorts its stack behind the inventory, so the scene has to sort behind that
        var sorting = backdrop.AddComponent<Canvas>();
        sorting.overrideSorting = true;
        sorting.sortingOrder = short.MinValue;
        MakeHud();

        void Send(MessageHud.MessageType type, string text, int amount = 0, Sprite icon = null) =>
            NotificationSystem.TryHandleMessage(hud, type, text, amount, icon, false);
        void Using(string icon, string text)
        {
            ContextIconCapture.Subject = Item(icon);
            Send(MessageHud.MessageType.Center, text);
            ContextIconCapture.Subject = null;
        }
        // oldest first, one bronze-age trip through the rain: a greydwarf, food and mead, then too much copper.
        // The first line is caught half way through fading out.
        Send(MessageHud.MessageType.TopLeft, "$se_wet_start");
        NotificationSystem.Tick(hud, Plugin.NotificationDuration.Value - .5f);
        Send(MessageHud.MessageType.TopLeft, "$msg_skillup $skill_blocking: 19", 0,
            Stage.At("Editor/GameElements/Skills/icons/skill_block.asset"));
        Send(MessageHud.MessageType.TopLeft, "$msg_added $item_greydwarfeye", 2, Item("greydwarf_eye"));
        Using("meat_cooked", " +44 $item_food_health  +50 $item_food_stamina ");
        NotificationSystem.ShowPotionEffectEnded("$item_mead_hp_minor", Item("potion_health_minor"), true);
        Send(MessageHud.MessageType.TopLeft, "$msg_added $item_copperore", 9, Item("copperore"));
        Send(MessageHud.MessageType.Center, "$se_encumbered_start");

        NotificationSystem.Tick(hud, Dt);
        Arrange();
        Directory.CreateDirectory("out");
        Stage.Shoot("out/icon.png");
    }

    static List<(float at, Action what)> Timeline()
    {
        var list = new List<(float, Action)>();
        void At(float t, Action what) => list.Add((t, what));

        void Send(MessageHud.MessageType type, string text, int amount = 0, Sprite icon = null) =>
            NotificationSystem.TryHandleMessage(hud, type, text, amount, icon, false);
        void Pickup(float t, string token, string icon, int amount = 1) =>
            At(t, () => Send(MessageHud.MessageType.TopLeft, "$msg_added " + token, amount, Item(icon)));
        // putting something in a smelter or kiln
        void Load(float t, string token, string called) => At(t, () =>
        {
            ContextIconCapture.Deposit = called;
            Send(MessageHud.MessageType.Center, "$msg_added " + token);
            ContextIconCapture.Deposit = null;
        });
        // a message sent while eating or fuelling: the mod takes the icon from what is being used
        void Using(float t, string icon, string text) => At(t, () =>
        {
            ContextIconCapture.Subject = Item(icon);
            ContextIconCapture.Deposit = icon == "wood" ? "Fueled" : null;
            Send(MessageHud.MessageType.Center, text);
            ContextIconCapture.Subject = null;
            ContextIconCapture.Deposit = null;
        });
        // hammer messages, passed on as the mod's own patch does
        void Hammer(float t, MessageHud.MessageType type, string text, string piece, bool repair, string brief) =>
            At(t, () => NotificationSystem.TryHandleMessage(hud, type, text, 0, Piece(piece), false, repair, brief, true));
        void Repair(float t, string token, string piece) =>
            Hammer(t, MessageHud.MessageType.TopLeft, Localization.instance.Localize("$msg_repaired", token), piece, true, "Repaired");

        // Things done together come close together; between separate jobs the stack empties.
        // chopping wood: the skill goes up on a swing, the wood comes once the logs break
        At(.4f, () => Send(MessageHud.MessageType.TopLeft, "$msg_skillup $skill_woodcutting: 24", 0,
            Stage.At("Editor/GameElements/Skills/icons/skill_woodcutting.asset")));
        Pickup(1.8f, "$item_wood", "wood");
        Pickup(2.0f, "$item_wood", "wood");
        Pickup(2.4f, "$item_roundlog", "roundlog");
        Pickup(2.6f, "$item_wood", "wood");
        Pickup(2.9f, "$item_resin", "resin");
        Pickup(3.3f, "$item_roundlog", "roundlog");

        // home: dropping some wood by the kiln, filling it, feeding the campfire
        At(7.9f, () => Send(MessageHud.MessageType.TopLeft, "$msg_dropped $item_wood", 10, Item("wood")));
        Load(9.0f, "$item_wood", "Filled kiln");
        Load(9.4f, "$item_wood", "Filled kiln");
        Load(9.8f, "$item_wood", "Filled kiln");
        Using(11.0f, "wood", Localization.instance.Localize("$msg_fireadding", "$item_wood"));

        // eating, then resting by the fire
        Using(12.6f, "QueensJam", " +14 $item_food_health  +40 $item_food_stamina ");
        Using(13.3f, "meat_cooked", " +30 $item_food_health  +10 $item_food_stamina ");
        At(17.9f, () => Send(MessageHud.MessageType.Center, "$se_rested_start ($se_rested_comfort:7)"));

        // building work
        Hammer(22.5f, MessageHud.MessageType.Center, "$msg_snapping $msg_snapping_auto", "wood_wall", false, "Auto");
        Repair(23.7f, "$piece_woodwall", "wood_wall");
        Repair(24.3f, "$piece_wooddoor", "wood_door");
        Hammer(24.9f, MessageHud.MessageType.TopLeft, "$piece_woodfloor2x2 $msg_doesnotneedrepair", "wood_floor", true, "No repair needed");

        // the kiln's coal goes into the smelter with copper ore; out comes a bar
        Pickup(29.5f, "$item_coal", "coal");
        Pickup(29.7f, "$item_coal", "coal");
        Load(31.0f, "$item_coal", "Fueled");
        Load(31.3f, "$item_coal", "Fueled");
        Load(31.8f, "$item_copperore", "Filled smelter");
        Pickup(36.4f, "$item_copper", "copper");

        // the first bronze bar at the forge
        At(38.6f, () =>
        {
            NotificationSystem.TryShowGroupedUnlock(hud, "Materials", Item("bronze"));
            // every forge recipe the bar opens up with what has been gathered so far
            foreach (var icon in "SwordBronze axe_bronze MaceBronze AtgeirBronze SpearBronze pickaxe_bronze shield_bronzebuckler HelmetBronze ArmorBronzeChest ArmorBronzeLegs cultivator_bronze bronzenails".Split(' '))
                NotificationSystem.TryShowGroupedUnlock(hud, Localization.instance.Localize("$piece_forge"), Item(icon));
        });
        return list;
    }
}
