using System;
using System.Collections.Generic;
using UnityEngine;

namespace WiresStackify
{
    // Takes back your last quick stack, or puts back your last restock. Only what
    // that one moved, only with chests in reach; anything else is kept for later.
    internal static class StackifyUndo
    {
        private sealed class Move
        {
            public Container Chest;
            public string Name;
            public int Quality, Amount;
            public Vector2i Slot; // where it was (stacked) or went (restocked) in your inventory
        }

        private static List<Move> _stacked = new List<Move>(), _restocked = new List<Move>();
        private static readonly List<Move> Noting = new List<Move>(), Action = new List<Move>();
        private static long _who;

        // While a quick stack or restock runs: what moved, then which chest it was.
        internal static void Note(ItemDrop.ItemData item, int amount, Vector2i slot)
        {
            if (amount > 0)
                Noting.Add(new Move { Name = item.m_shared.m_name, Quality = item.m_quality, Amount = amount, Slot = slot });
        }

        internal static void Start()
        {
            Noting.Clear();
            Action.Clear();
        }

        internal static void Chest(Container chest)
        {
            foreach (Move m in Noting) { m.Chest = chest; Action.Add(m); }
            Noting.Clear();
        }

        // An action that moved nothing leaves the last one to be undone.
        internal static void Done(Player player, bool stack)
        {
            if (Action.Count == 0) return;
            if (_who != player.GetPlayerID()) { _stacked.Clear(); _restocked.Clear(); _who = player.GetPlayerID(); }
            if (stack) _stacked = new List<Move>(Action);
            else _restocked = new List<Move>(Action);
            Action.Clear();
        }

        internal static int QuickStack(Player player, bool chestButton)
        {
            return Run(player, chestButton, _stacked, StackifyEffects.Kind.Restock, StackifyPlugin.QuickStackRange.Value, TakeBack);
        }

        internal static int Restock(Player player, bool chestButton)
        {
            return Run(player, chestButton, _restocked, StackifyEffects.Kind.Stack, StackifyPlugin.RestockRange.Value, PutBack);
        }

        // Returns how many moves were taken back, at least partly. kind: the way the items fly.
        private static int Run(Player player, bool chestButton, List<Move> record, StackifyEffects.Kind kind, float range,
            Func<Player, Inventory, Move, int> one)
        {
            if (player.GetPlayerID() != _who || record.Count == 0 || player.IsTeleporting() || InventoryGui.instance == null) return 0;
            Container current = StackifyPlugin.CurrentContainer(InventoryGui.instance);
            if (chestButton && current == null) return 0;
            StackifyPlugin.DropDragItem();
            Inventory inv = player.GetInventory();
            int done = 0;
            List<StackifyEffects.Hit> hits = new List<StackifyEffects.Hit>();
            foreach (Container c in StackifyNearbyChests.ForPouch(player, chestButton, current, range))
            {
                if (!record.Exists(m => m.Chest == c)) continue;
                bool claim = c != current && !StackifyPlugin.HasMuc;
                if (claim) StackifyNearbyChests.Claim(c, true);
                int here = 0;
                for (int i = record.Count - 1; i >= 0; i--)
                {
                    Move m = record[i];
                    if (m.Chest != c) continue;
                    int moved = one(player, c.GetInventory(), m);
                    if (moved == 0) continue;
                    here++;
                    m.Amount -= moved;
                    if (m.Amount <= 0) record.RemoveAt(i);
                }
                if (claim) StackifyNearbyChests.Claim(c, false);
                if (here > 0) { done += here; hits.Add(new StackifyEffects.Hit { Chest = c, Count = here }); }
            }
            if (done == 0) return 0;
            StackifyPlugin.Changed(inv);
            StackifyButtons.Feedback(kind, done, chestButton);
            StackifyEffects.Play(kind, hits, current, player, chestButton);
            return done;
        }

        private static bool Same(ItemDrop.ItemData item, Move m)
        {
            return item.m_shared.m_name == m.Name && item.m_quality == m.Quality;
        }

        // Out of the chest, into the slot it left if that's still possible.
        private static int TakeBack(Player player, Inventory chest, Move m)
        {
            Inventory inv = player.GetInventory();
            int moved = 0;
            List<ItemDrop.ItemData> inChest = chest.GetAllItems();
            for (int i = inChest.Count - 1; i >= 0 && moved < m.Amount; i--)
            {
                if (i >= inChest.Count) continue;
                ItemDrop.ItemData it = inChest[i];
                if (!Same(it, m)) continue;
                int want = Math.Min(m.Amount - moved, it.m_stack), before = it.m_stack;
                ItemDrop.ItemData there = inv.GetItemAt(m.Slot.x, m.Slot.y);
                if (there == null || (Same(there, m) && there.m_stack < there.m_shared.m_maxStackSize))
                {
                    int room = there == null ? want : Math.Min(want, there.m_shared.m_maxStackSize - there.m_stack);
                    inv.MoveItemToThis(chest, it, room, m.Slot.x, m.Slot.y);
                }
                int got = before - it.m_stack;
                if (got < want)
                {
                    ItemDrop.ItemData rest = it.Clone();
                    rest.m_stack = want - got;
                    if (inv.CanAddItem(rest, rest.m_stack))
                    {
                        int n = rest.m_stack;
                        if (inv.AddItem(rest)) { chest.RemoveItem(it, n); got += n; }
                    }
                }
                if (got > 0) moved += got;
            }
            return moved;
        }

        // Out of your inventory, the stack it topped up first, back into the chest.
        private static int PutBack(Player player, Inventory chest, Move m)
        {
            Inventory inv = player.GetInventory();
            List<ItemDrop.ItemData> mine = new List<ItemDrop.ItemData>();
            foreach (ItemDrop.ItemData it in inv.GetAllItems())
                if (Same(it, m) && (it.m_customData == null || it.m_customData.Count == 0)) mine.Add(it);
            mine.Sort((a, b) => (b.m_gridPos == m.Slot).CompareTo(a.m_gridPos == m.Slot));
            int moved = 0;
            foreach (ItemDrop.ItemData it in mine)
            {
                if (moved >= m.Amount) break;
                int want = Math.Min(m.Amount - moved, it.m_stack);
                ItemDrop.ItemData copy = it.Clone();
                copy.m_stack = want;
                copy.m_equipped = false;
                int got = chest.AddItem(copy) ? want : want - copy.m_stack;
                if (got <= 0) continue;
                if (got >= it.m_stack && it.m_equipped) player.UnequipItem(it, false);
                inv.RemoveItem(it, got);
                moved += got;
            }
            return moved;
        }
    }
}
