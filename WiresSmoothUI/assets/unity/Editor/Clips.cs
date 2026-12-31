using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

// The showcase clips, on transparency.
// Every clip ends as it began, so it loops cleanly.
public static class Clips
{
    const float W = 840, H = 360, Zoom = 1.5f;

    public static void Run()
    {
        Stage.Log = new StreamWriter("clips.log") { AutoFlush = true };
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Stage.LoadPaddings();
            Data.Load();
            Tips.Load();
            Stage.LoadMaterials("litpanel", "lithud", "item_icon", "minimap", "statuseffect_icon", "Valheim-AveriaSansLibre", "Valheim-AveriaSansLibre - Outline",
                "Valheim-AveriaSerifLibre", "Valheim-AveriaSerifLibre - Outline", "Valheim-AveriaSerifLibre - Outline (Thin)", "Valheim-Norsebold", "Valheim-Norsebold - Outline");
            var wanted = (Environment.GetEnvironmentVariable("CLIPS") ?? "menus").Split(',');
            foreach (var clip in wanted)
            {
                Clear();
                if (clip == "menus") Stage.Build(Screens.W, Screens.H, Screens.Zoom);
                else Stage.Build(W, H, Zoom);
                if (clip == "banner") Banner();
                if (clip == "menus") Screens.Run();
            }
            Stage.Log.WriteLine("done");
        }
        catch (Exception e) { Stage.Log.WriteLine(e.ToString()); }
    }

    static void Clear()
    {
        foreach (var go in Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (go && !go.transform.parent) Object.DestroyImmediate(go);
    }

    // ---- banner ----

    static void Banner()
    {
        var root = Stage.Root;
        Kit.Board(root, 0, 0, W, H);
        Kit.Label(root, "Wire's Smooth UI", 0, 62, W, 110, 100, Kit.Gold, "Valheim-Norsebold");

        const float Left = 143, Top = 226;
        Kit.Inset(root, Left - 16, Top - 16, 8 * 70 - 6 + 32, 96, .35f);
        var items = new[] { "SwordIron", "shield_banded1", "bow", "hammer", "torch", null, "Sausages", "honey" };
        var slots = new List<Kit.Slot>();
        for (int i = 0; i < 8; i++)
        {
            var s = Kit.Slot.Make(root, Left + i * 70, Top, 0, 0);
            s.Set(items[i], i == 6 ? "12/20" : i == 7 ? "4/50" : "");
            slots.Add(s);
        }
        var drag = new Kit.Drag(root);
        Vector2 A = slots[0].Centre, B = slots[5].Centre;
        var p = new Kit.Pointer()
            .At(0, 780, 345).At(.9f, A.x + 6, A.y + 8).At(1.3f, A.x + 6, A.y + 8)
            .At(2.3f, B.x + 4, B.y + 6).At(2.8f, B.x + 4, B.y + 6)
            .At(2.95f, B.x + 4, B.y + 6).At(3.12f, B.x + 150, B.y - 70).At(3.45f, B.x + 150, B.y - 70).At(3.9f, B.x + 4, B.y + 6).At(4.2f, B.x + 4, B.y + 6)
            .At(5.2f, A.x + 6, A.y + 8).At(5.6f, A.x + 6, A.y + 8).At(6.6f, 780, 345)
            .Wiggle(.85f, .45f, 11, 4.5f).Circle(1.55f, .7f, 24).Wiggle(4.35f, .7f, 46, 3);
        p.Show(root);
        Kit.Film("banner", 7.0f, t =>
        {
            p.Step(t);
            if (At(t, 1.1f)) { drag.Take("SwordIron", p); slots[0].Lifted = true; }
            if (At(t, 2.5f)) DropInto(slots[0], slots[5], drag);
            if (At(t, 4.0f)) { drag.Take("SwordIron", p); slots[5].Lifted = true; }
            if (At(t, 5.4f)) DropInto(slots[5], slots[0], drag);
            foreach (var s in slots) s.Step(p, drag.Active);
            drag.Step(p);
        });
    }

    static bool At(float t, float when) => Mathf.RoundToInt(t / Kit.Dt) == Mathf.RoundToInt(when / Kit.Dt);

    static void DropInto(Kit.Slot from, Kit.Slot to, Kit.Drag drag)
    {
        var at = drag.Drop();
        var item = from.Item;
        var amount = from.Amount.text;
        from.Lifted = false;
        from.Set(null);
        to.Set(item, amount);
        to.From = at;
        to.Move = 0;
    }
}
