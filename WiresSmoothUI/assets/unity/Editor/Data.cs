using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

// Items, recipes, achievements and skills as the game has them (written by gamedata.py).
public static class Data
{
    public sealed class Item
    {
        public string Id, Token, Name, Icon, Words;
        public int Stack, MaxQuality;
        public float Weight, Durability, DurabilityPerLevel, Slash, Blunt, Pierce, Armor, ArmorPerLevel, Block, Knockback, Backstab, Food, FoodStamina, Burn, Move;
    }
    public sealed class Recipe { public Item Item; public int Amount, Level; public List<(Item item, int amount, int perLevel)> Needs; }
    public sealed class Ach { public string Id, Tier, Icon, Locked, Name, Words; public bool Secret, Unlocked; }
    public sealed class Skill { public string Id, Name, Icon, Words; }

    public static readonly Dictionary<string, Item> Items = new Dictionary<string, Item>();
    public static readonly List<Recipe> Recipes = new List<Recipe>();
    public static readonly List<Ach> Achievements = new List<Ach>();
    public static readonly Dictionary<string, Skill> Skills = new Dictionary<string, Skill>();
    public static readonly Dictionary<string, string> Text = new Dictionary<string, string>();

    public static void Load()
    {
        Items.Clear(); Recipes.Clear(); Achievements.Clear(); Skills.Clear(); Text.Clear();
        float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
        foreach (var line in File.ReadAllLines("Assets/gamedata.tsv"))
        {
            var p = line.Split('\t');
            if (p[0] == "item")
                Items[p[1]] = new Item
                {
                    Id = p[1], Token = p[2], Name = p[3], Icon = p[4], Stack = int.Parse(p[5]), Weight = F(p[6]), MaxQuality = int.Parse(p[7]), Words = p[8],
                    Durability = F(p[9]), DurabilityPerLevel = F(p[10]), Slash = F(p[11]), Blunt = F(p[12]), Pierce = F(p[13]), Armor = F(p[14]), ArmorPerLevel = F(p[15]),
                    Block = F(p[16]), Knockback = F(p[17]), Backstab = F(p[18]), Food = F(p[19]), FoodStamina = F(p[20]), Burn = F(p[21]), Move = F(p[22]),
                };
            else if (p[0] == "recipe")
                Recipes.Add(new Recipe
                {
                    Item = Items[p[1]], Amount = int.Parse(p[2]), Level = int.Parse(p[3]),
                    Needs = p[4].Split(';').Select(n => n.Split(',')).Select(n => (Items[n[0]], int.Parse(n[1]), int.Parse(n[2]))).ToList(),
                });
            else if (p[0] == "ach")
                Achievements.Add(new Ach { Id = p[1], Tier = p[2], Icon = p[3], Locked = p[4], Name = p[5], Words = p[6], Secret = p[7] == "1", Unlocked = p[8] == "1" });
            else if (p[0] == "skill") Skills[p[1]] = new Skill { Id = p[1], Name = p[2], Icon = p[3], Words = p[4] };
            else if (p[0] == "text") Text[p[1]] = p[2];
        }
    }
}
