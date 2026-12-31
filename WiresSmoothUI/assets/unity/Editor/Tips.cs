using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

// Item text, built the way ItemData.GetTooltip builds it, from each item's own values (fields.py).
public static class Tips
{
    static readonly Dictionary<string, Dictionary<string, string>> fields = new Dictionary<string, Dictionary<string, string>>();
    static readonly Dictionary<string, string> loc = new Dictionary<string, string>();

    // the character
    public static readonly Dictionary<int, int> SkillByType = new Dictionary<int, int>();   // Skills.SkillType -> level
    public const string Crafter = "Viking";

    static readonly string[] Modifiers = { "m_movementModifier", "m_homeItemsStaminaModifier", "m_heatResistanceModifier", "m_jumpStaminaModifier", "m_attackStaminaModifier",
        "m_blockStaminaModifier", "m_dodgeStaminaModifier", "m_swimStaminaModifier", "m_sneakStaminaModifier", "m_runStaminaModifier", "m_maxAdrenaline" };
    static readonly string[] ModifierWords = { "$item_movement_modifier", "$base_item_modifier", "$item_heat_modifier", "$se_jumpstamina", "$se_attackstamina", "$se_blockstamina",
        "$se_dodgestamina", "$se_swimstamina", "$se_sneakstamina", "$se_runstamina", "$item_maxadrenaline" };

    public static void Load()
    {
        fields.Clear(); loc.Clear();
        foreach (var line in File.ReadAllLines("Assets/fields.tsv"))
        {
            var p = line.Split('\t');
            if (!fields.TryGetValue(p[0], out var f)) fields[p[0]] = f = new Dictionary<string, string>();
            f[p[1]] = p[2];
        }
        foreach (var line in File.ReadAllLines("Assets/loc.tsv"))
        {
            var p = line.Split('\t');
            if (p.Length > 1) loc[p[0]] = p[1].Replace("\\n", "\n");
        }
    }

    public static string L(string words) => Regex.Replace(words, @"\$\w+", m => loc.TryGetValue(m.Value, out var v) ? v : m.Value);

    static string S(string id, string key) => fields[id].TryGetValue(key, out var v) ? v : "";
    public static float F(string id, string key) => float.TryParse(S(id, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    public static int Type(string id) => (int)F(id, "m_itemType");
    public static bool Set(string id, string key) => S(id, key) != "" && !S(id, key).Contains("fileID: 0}");

    static float At(string id, string key, string per, int q) => F(id, key) + Math.Max(0, q - 1) * F(id, per);

    // worn: the ids whose modifiers count towards the totals. maxHealth and maxStamina only matter for food.
    public static string Tooltip(string id, int q, bool crafting, int stack, float wear, bool crafted, IEnumerable<string> worn, float maxHealth = 0, float maxStamina = 0)
    {
        var sb = new StringBuilder();
        sb.Append(S(id, "m_description")).Append("\n");
        int type = Type(id);
        if (type == 3 || type == 5 || type == 15) sb.Append("\n$item_onehanded");
        else if (type == 4 || type == 14 || type == 19 || type == 22) sb.Append("\n$item_twohanded");
        if (crafted && !crafting) sb.Append($"\n$item_crafter: <color=orange>{Crafter}</color>");
        if (F(id, "m_teleportable") == 0) sb.Append("\n<color=orange>$item_noteleport</color>");
        float value = F(id, "m_value");
        if (value > 0) sb.Append($"\n$item_value: <color=orange>{value} ({value * stack} $item_total)</color>");
        float weight = F(id, "m_weight");
        if (F(id, "m_maxStackSize") > 1) sb.Append($"\n$item_weight: <color=orange>{weight:0.0} ({weight * stack:0.0} $item_total)</color>");
        else sb.Append($"\n$item_weight: <color=orange>{weight * stack:0.0}</color>");
        if (F(id, "m_maxQuality") > 1 && !crafting) sb.Append($"\n$item_quality: <color=orange>{q}</color>");
        if (F(id, "m_useDurability") != 0)
        {
            float max = At(id, "m_maxDurability", "m_durabilityPerLevel", q);
            if (crafting) sb.Append($"\n$item_durability: <color=orange>{max}</color>");
            else
            {
                sb.Append($"\n$item_durability: <color=orange>{(wear * 100):0}%</color> <color=yellow>({(max * wear):0}/{max:0})</color>");
                if (F(id, "m_canBeReparied") != 0 && fields[id].ContainsKey("recipe.level")) sb.Append($"\n$item_repairlevel: <color=orange>{S(id, "recipe.level")}</color>");
            }
        }
        int skill = (int)F(id, "m_skillType");
        float factor = SkillByType.TryGetValue(skill, out var level) ? level / 100f : 0;
        float mid = .4f + .6f * factor, min = Math.Min(1, Math.Max(0, mid - .15f)), max2 = Math.Min(1, Math.Max(0, mid + .15f));
        void Damage()
        {
            foreach (var (key, word) in new[] { ("damage", "$inventory_damage"), ("blunt", "$inventory_blunt"), ("slash", "$inventory_slash"), ("pierce", "$inventory_pierce"),
                ("fire", "$inventory_fire"), ("frost", "$inventory_frost"), ("lightning", "$inventory_lightning"), ("poison", "$inventory_poison"), ("spirit", "$inventory_spirit") })
            {
                float v = F(id, "dmg." + key) + (q - 1) * F(id, "per." + key);
                if (v != 0) sb.Append($"\n{word}: <color=orange>{Math.Round(v)}</color> <color=yellow>({Math.Round(v * min)}-{Math.Round(v * max2)}) </color>");
            }
        }
        void Block()
        {
            float block = At(id, "m_blockPower", "m_blockPowerPerLevel", q), force = At(id, "m_deflectionForce", "m_deflectionForcePerLevel", q);
            float blocking = SkillByType.TryGetValue(6, out var b) ? b / 100f : 0;
            if (block > 1) sb.Append($"\n$item_blockarmor: <color=orange>{block}</color> <color=yellow>({(block + block * blocking * .5f):0})</color>");
            if (force > 1) sb.Append($"\n$item_blockforce: <color=orange>{force}</color>");
            if (F(id, "m_timedBlockBonus") > 1) sb.Append($"\n$item_parrybonus: <color=orange>{F(id, "m_timedBlockBonus")}x</color>");
            if (F(id, "m_perfectBlockAdrenaline") > 0) sb.Append($"\n$item_parryadrenaline: <color=orange>{F(id, "m_perfectBlockAdrenaline")}</color>");
        }
        switch (type)
        {
            case 9: case 23:
                Damage();
                sb.Append($"\n$item_knockback: <color=orange>{F(id, "m_attackForce")}</color>");
                break;
            case 3: case 4: case 14: case 15: case 22:
                Damage();
                if (F(id, "attack.m_attackStamina") > 0) sb.Append($"\n$item_staminause: <color=orange>{F(id, "attack.m_attackStamina")}</color>");
                if (F(id, "attack.m_attackEitr") > 0) sb.Append($"\n$item_eitruse: <color=orange>{F(id, "attack.m_attackEitr")}</color>");
                if (F(id, "attack.m_drawStaminaDrain") > 0) sb.Append($"\n$item_staminahold: <color=orange>{F(id, "attack.m_drawStaminaDrain")}</color>/s");
                Block();
                if (F(id, "m_attackForce") > 0) sb.Append($"\n$item_knockback: <color=orange>{F(id, "m_attackForce")}</color>");
                if (F(id, "m_backstabBonus") > 1) sb.Append($"\n$item_backstab: <color=orange>{F(id, "m_backstabBonus")}x</color>");
                break;
            case 6: case 7: case 11: case 17:
                sb.Append($"\n$item_armor: <color=orange>{At(id, "m_armor", "m_armorPerLevel", q)}</color>");
                break;
            case 5:
                Block();
                break;
            case 2:
                if (F(id, "m_food") > 0) sb.Append($"\n$item_food_health: <color=#ff8080ff>{F(id, "m_food")}</color>  ($item_current:<color=yellow>{maxHealth:0}</color>)");
                if (F(id, "m_foodStamina") > 0) sb.Append($"\n$item_food_stamina: <color=#ffff80ff>{F(id, "m_foodStamina")}</color>  ($item_current:<color=yellow>{maxStamina:0}</color>)");
                int burn = (int)Math.Ceiling(F(id, "m_foodBurnTime"));
                if (burn > 0) sb.Append($"\n$item_food_duration: <color=orange>{(burn % 60 > 0 ? burn / 60 + "m " + burn % 60 + "s" : burn / 60 + "m ")}</color>");
                if (F(id, "m_foodRegen") > 0) sb.Append($"\n$item_food_regen: <color=orange>{F(id, "m_foodRegen")} hp/tick</color>");
                break;
        }
        // parts this does not build: say so, so a picture never shows a text with something missing
        foreach (var key in new[] { "m_attackStatusEffect", "m_consumeStatusEffect", "m_equipStatusEffect", "m_setStatusEffect", "m_appendToolTip" })
            if (Set(id, key)) Stage.Log.WriteLine($"tooltip for {id} is missing {key}");
        for (int i = 0; i < Modifiers.Length; i++)
        {
            float mine = F(id, Modifiers[i]);
            if (mine == 0) continue;
            float total = worn.Sum(w => F(w, Modifiers[i]));
            if (i >= 10) { sb.Append($"\n{ModifierWords[i]}: <color=orange>{mine}</color>"); continue; }
            sb.Append($"\n{ModifierWords[i]}: <color=orange>{(mine * 100):+0;-0}%</color>");
            if (Math.Abs(total - mine) > 1e-5f) sb.Append($" ($item_total:<color=yellow>{(total * 100):+0;-0}%</color>)");
        }
        return L(sb.ToString());
    }
}
