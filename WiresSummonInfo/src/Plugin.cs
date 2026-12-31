using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace WiresSummonInfo
{
    public enum NumberStyle { Current, CurrentAndMax, None }

    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "wire.valheim.summoninfo";
        public const string Name = "Wire's Summon Info";
        public const string Version = "1.0.0";

        private Harmony _harmony;

        internal static ConfigEntry<bool> ShowBar;
        internal static ConfigEntry<NumberStyle> Number;

        private void Awake()
        {
            ShowBar = Config.Bind("General", "Show bar", true, "A bar under each summon staff that fills toward your max.");
            Number = Config.Bind("General", "Number", NumberStyle.CurrentAndMax,
                "Your summons (2), your summons and max (2/3), or no number.");

            Config.SettingChanged += (sender, args) => HotbarCounts.Redraw();

            _harmony = new Harmony(Guid);
            _harmony.PatchAll(typeof(HotbarCounts));
        }

        private void OnDestroy() => _harmony?.UnpatchSelf();
    }

    internal static class HotbarCounts
    {
        private static readonly AccessTools.FieldRef<HotkeyBar, List<ItemDrop.ItemData>> Items =
            AccessTools.FieldRefAccess<HotkeyBar, List<ItemDrop.ItemData>>("m_items");
        private static readonly FieldInfo Elements = AccessTools.Field(typeof(HotkeyBar), "m_elements");
        private static readonly FieldInfo ElementObject =
            AccessTools.Field(AccessTools.Inner(typeof(HotkeyBar), "ElementData"), "m_go");
        private static readonly AccessTools.FieldRef<Character, ZNetView> View =
            AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");

        // What each weapon can summon. Null for items that summon nothing.
        private sealed class Staff
        {
            internal SpawnAbility Ability;
            // Prefab hash of each creature, and whether it takes commands (only those have a per-player limit).
            internal readonly Dictionary<int, bool> Creatures = new Dictionary<int, bool>();
        }

        // By what a weapon throws: that prefab is shared, while each item in a bag has its own stats object.
        private static readonly Dictionary<GameObject, Staff> Thrown = new Dictionary<GameObject, Staff>();

        // Each hotbar slot's bar, once it has needed one.
        private static readonly ConditionalWeakTable<GameObject, SummonBar> Bars =
            new ConditionalWeakTable<GameObject, SummonBar>();

        private static readonly int OwnerKey = "WireSummonOwner".GetStableHashCode();

        // Loaded creatures of a kind some weapon can summon, and how many of each are yours.
        private static readonly List<Character> Marked = new List<Character>();
        private static readonly Dictionary<int, int> Mine = new Dictionary<int, int>();
        private static bool _changed;
        private static Player _countedFor;
        private static int _version, _drawn;

        internal static void Redraw() => _version++;

        private static readonly HashSet<int> AllSummons = new HashSet<int>();
        private static ObjectDB _readFrom;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Character), "Awake")]
        private static void Appeared(Character __instance)
        {
            var view = View(__instance);
            if (!view || !view.IsValid()) return;
            var zdo = view.GetZDO();
            if (!IsSummon(zdo.GetPrefab())) return;

            // Trolls and roots keep no record of who called them. A new creature's id names the game session
            // that created it, so write the summoner on it now, where it also survives a relog.
            var player = Player.m_localPlayer;
            if (player && zdo.IsOwner() && zdo.m_uid.UserID == ZDOMan.GetSessionID())
                zdo.Set(OwnerKey, player.GetPlayerID());

            Marked.Add(__instance);
            _changed = true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Character), "OnDestroy")]
        private static void Gone(Character __instance)
        {
            if (Marked.Remove(__instance)) _changed = true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(HotkeyBar), "UpdateIcons")]
        private static void UpdateCounts(HotkeyBar __instance, Player player)
        {
            if (!player || player.IsDead()) return;
            if (_changed || _countedFor != player) Recount(player);

            // Valheim calls this every frame. The bars only need work when a summon came or went, or what is on
            // the hotbar changed.
            var items = Items(__instance);
            int state = _version * 31 + __instance.GetInstanceID();
            foreach (var item in items)
                state = ((state * 31 + item.GetHashCode()) * 31 + item.m_gridPos.x) * 31 + item.m_quality;
            if (state == _drawn) return;
            _drawn = state;

            var elements = (IList)Elements.GetValue(__instance);
            for (int slot = 0; slot < elements.Count; slot++)
            {
                var cell = (GameObject)ElementObject.GetValue(elements[slot]);

                int count = 0, max = 0;
                foreach (var item in items)
                {
                    if (item.m_gridPos.x != slot) continue;
                    var staff = SummonsOf(item.m_shared);
                    if (staff != null) Tally(player, item, staff, out count, out max);
                    break;
                }

                Show(cell, count, max);
            }
        }

        private static void Recount(Player player)
        {
            _changed = false;
            Redraw();
            _countedFor = player;
            Mine.Clear();
            foreach (var character in Marked)
            {
                var view = View(character);
                if (!view || !view.IsValid()) continue;
                var zdo = view.GetZDO();
                if (!IsMine(player, zdo)) continue;
                Mine.TryGetValue(zdo.GetPrefab(), out int count);
                Mine[zdo.GetPrefab()] = count + 1;
            }
        }

        private static bool IsMine(Player player, ZDO zdo)
        {
            long owner = zdo.GetLong(OwnerKey, 0L);
            if (owner != 0L) return owner == player.GetPlayerID();

            // Skeletons and spirit animals do follow by name, including ones called before this mod.
            return zdo.GetString(ZDOVars.s_follow) == player.GetPlayerName();
        }

        private static bool IsSummon(int prefab)
        {
            var db = ObjectDB.instance;
            if (!db) return false;
            if (_readFrom != db)
            {
                _readFrom = db;
                AllSummons.Clear();
                foreach (var item in db.m_items)
                {
                    var drop = item ? item.GetComponent<ItemDrop>() : null;
                    // Monsters' attacks are listed as items too; only what a player can carry has an icon.
                    var staff = drop && drop.m_itemData.m_shared.m_icons.Length > 0 ? SummonsOf(drop.m_itemData.m_shared) : null;
                    if (staff != null) AllSummons.UnionWith(staff.Creatures.Keys);
                }
            }
            return AllSummons.Contains(prefab);
        }

        private static Staff SummonsOf(ItemDrop.ItemData.SharedData shared)
            => StaffThrowing(shared.m_attack) ?? StaffThrowing(shared.m_secondaryAttack);

        private static Staff StaffThrowing(Attack attack)
        {
            var thrown = attack?.m_attackProjectile;
            if (!thrown) return null;
            if (!Thrown.TryGetValue(thrown, out var staff)) Thrown[thrown] = staff = Read(thrown);
            return staff;
        }

        // Summon staves throw either the summon itself or a projectile that leaves it where it lands.
        private static Staff Read(GameObject thrown)
        {
            var ability = thrown.GetComponent<SpawnAbility>();
            if (!ability)
            {
                var projectile = thrown.GetComponent<Projectile>();
                if (projectile && projectile.m_spawnOnHit)
                    ability = projectile.m_spawnOnHit.GetComponent<SpawnAbility>();
            }
            if (!ability || ability.m_spawnPrefab == null) return null;

            var staff = new Staff { Ability = ability };
            foreach (var prefab in ability.m_spawnPrefab)
                if (prefab && prefab.GetComponent<Character>())
                    staff.Creatures[prefab.name.GetStableHashCode()] =
                        ability.m_commandOnSpawn && prefab.GetComponent<Tameable>();
            return staff.Creatures.Count > 0 ? staff : null;
        }

        // Your summons, and the most this staff lets you keep by the game's own limits. A max of 0 is no limit.
        private static void Tally(Player player, ItemDrop.ItemData item, Staff staff, out int count, out int max)
        {
            // The limit that skill and staff level give. The game only enforces it on creatures that take
            // commands: each cast past it sends the oldest of that kind away.
            var ability = staff.Ability;
            int own = 0;
            for (int i = ability.m_levelUpSettings.Count - 1; i >= 0; i--)
            {
                var step = ability.m_levelUpSettings[i];
                if (player.GetSkills().GetSkillLevel(step.m_skill) < step.m_skillLevel) continue;
                own = ability.m_setMaxInstancesFromWeaponLevel ? item.m_quality : step.m_maxSpawns;
                break;
            }

            count = 0;
            max = 0;
            foreach (var creature in staff.Creatures)
            {
                // Everything else stops at the ability's limit, where a cast is simply refused.
                int limit = ability.m_maxSpawned;
                if (creature.Value && own > 0) limit = limit > 0 ? Mathf.Min(limit, own) : own;
                if (limit <= 0) { max = 0; return; }
                max += limit;
                if (Mine.TryGetValue(creature.Key, out int of)) count += Mathf.Min(of, limit);
            }
        }

        private static void Show(GameObject cell, int count, int max)
        {
            if (!Bars.TryGetValue(cell, out var bar))
            {
                if (count <= 0 || max <= 0) return;
                bar = SummonBar.Create(cell);
                if (!bar) return;
                Bars.Add(cell, bar);
            }
            bar.Set(count, max);
        }

        private sealed class SummonBar : MonoBehaviour
        {
            private RectTransform _filled;
            private float _width;
            private TMP_Text _label;

            // A copy of the slot's durability bar, kept white, where MyLittleUI draws its arrow: top 3 units under
            // the slot. A copy of the stack count goes where MyLittleUI writes the number of arrows.
            internal static SummonBar Create(GameObject cell)
            {
                var durability = cell.transform.Find("durability");
                var amount = cell.transform.Find("amount");
                if (!durability || !amount) return null;

                var copy = Instantiate(durability.gameObject, cell.transform);
                copy.name = "WireSummonBar";
                // Valheim's bar script would ease and recolor it.
                DestroyImmediate(copy.GetComponent("GuiBar"));

                var bar = copy.AddComponent<SummonBar>();
                var back = (RectTransform)copy.transform;
                back.anchoredPosition = new Vector2(0f, -3f - back.sizeDelta.y / 2f);
                bar._width = back.sizeDelta.x;
                bar._filled = (RectTransform)back.Find("bar");
                bar._filled.GetComponent<Image>().color = Color.white;

                bar._label = Instantiate(amount.gameObject, cell.transform).GetComponent<TMP_Text>();
                bar._label.fontSize = 14f;
                bar._label.horizontalAlignment = HorizontalAlignmentOptions.Center;
                bar._label.raycastTarget = false;
                return bar;
            }

            internal void Set(int count, int max)
            {
                bool shown = count > 0 && max > 0;
                bool bar = shown && Plugin.ShowBar.Value;
                var style = Plugin.Number.Value;
                bool number = shown && style != NumberStyle.None;
                gameObject.SetActive(bar);
                _label.gameObject.SetActive(number);
                if (!shown) return;
                _filled.sizeDelta = new Vector2(_width * count / max, _filled.sizeDelta.y);
                // Under the bar, or up where the bar would be: the digits then start 3 units under the slot.
                _label.rectTransform.anchoredPosition = new Vector2(0f, Plugin.ShowBar.Value ? -14f : -5f);
                _label.text = style == NumberStyle.Current ? count.ToString() : count + "/" + max;
            }
        }
    }
}
