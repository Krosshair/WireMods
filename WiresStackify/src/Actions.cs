using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace WiresStackify
{
    internal enum StackifyStackAction { None, Sort, SortByWeight, QuickStack, Restock, QuickStackAndRestock, Everything, UndoQuickStack, UndoRestock }

    // Every action from the pouches and the panels goes through here, so
    // they all sound and move the same way:
    //  the rustle  the empty-bag shake plays the moment you click, always
    //  the result  a moment later its own sound follows if anything
    //              happened (pick up for quick stack, put down for
    //              restock, the item move sound for a sort), then each
    //              chest it used, in turn
    //  nothing     just the rustle, and the pouch gives a quick squeeze
    internal static class StackifyActions
    {
        internal const float ResultDelay = 0.1f; // rustle first, then the result

        internal static void Do(StackifyStackAction action, bool chest)
        {
            Player p = Player.m_localPlayer;
            if (action == StackifyStackAction.None || p == null || p.IsTeleporting()) return;
            Rustle();
            bool any = false;
            try
            {
                switch (action)
                {
                    case StackifyStackAction.Sort:
                    case StackifyStackAction.SortByWeight:
                        bool weight = action == StackifyStackAction.SortByWeight;
                        any = StackifySorting.Run(chest, weight ? StackifySorting.Mode.Weight : StackifySorting.Mode.Type);
                        if (any)
                        {
                            StackifyButtonFeel.Wiggle(chest, weight ? -1f : 1f);
                            if (weight) StackifyWeightShake.Shake(chest);
                        }
                        break;
                    case StackifyStackAction.QuickStack:
                        any = StackifyQuickStack.Run(p, chest) > 0;
                        if (any) Later(p.m_pickupEffects);
                        else Say(p, StackifyQuickStack.Why(p, chest, Open()));
                        break;
                    case StackifyStackAction.Restock:
                        any = StackifyRestock.Run(p, chest) > 0;
                        if (any) Later(p.m_dropEffects);
                        else Say(p, StackifyRestock.Why(p, chest, Open()));
                        break;
                    case StackifyStackAction.QuickStackAndRestock:
                        int stacked = StackifyQuickStack.Run(p, chest);
                        int restocked = StackifyRestock.Run(p, chest);
                        any = stacked > 0 || restocked > 0;
                        if (any) Later(stacked > 0 ? p.m_pickupEffects : p.m_dropEffects);
                        else Say(p, StackifyQuickStack.Why(p, chest, Open()), StackifyRestock.Why(p, chest, Open()));
                        break;
                    case StackifyStackAction.UndoQuickStack:
                        any = StackifyUndo.QuickStack(p, chest) > 0;
                        if (any) Later(p.m_dropEffects);
                        break;
                    case StackifyStackAction.UndoRestock:
                        any = StackifyUndo.Restock(p, chest) > 0;
                        if (any) Later(p.m_pickupEffects);
                        break;
                    case StackifyStackAction.Everything:
                        // Quick stack, restock, then sort your inventory and
                        // every chest either of them used.
                        StackifyEffects.Used.Clear();
                        int s1 = StackifyQuickStack.Run(p, chest);
                        int r1 = StackifyRestock.Run(p, chest);
                        List<Container> used = new List<Container>(StackifyEffects.Used);
                        StackifyEffects.Used.Clear();
                        int sorted = StackifySorting.RunAll(used, StackifySorting.Mode.Type);
                        any = s1 > 0 || r1 > 0 || sorted > 0;
                        if (s1 > 0 || r1 > 0) Later(s1 > 0 ? p.m_pickupEffects : p.m_dropEffects);
                        if (sorted > 0) StackifyButtonFeel.Wiggle(chest, 1f);
                        if (!any) Say(p, StackifyQuickStack.Why(p, chest, Open()), StackifyRestock.Why(p, chest, Open()));
                        break;
                }
            }
            catch (Exception e) { StackifyPlugin.Log.LogWarning("Stackify action failed: " + e); }
            if (!any) StackifyButtonFeel.Squeeze(chest);
            StackifyButtons.RefreshHover();
        }

        // Holding an item and clicking a pouch. The inventory pouch: every
        // stack of that kind goes into chests (the open one and nearby
        // ones). The chest pouch: every stack of that kind you carry is
        // topped up from that chest. Can't: it stays in your hand.
        internal static void DropOn(bool chest, ItemDrop.ItemData item, Inventory from)
        {
            Player p = Player.m_localPlayer;
            if (p == null || item == null) return;
            Rustle();
            int moved = 0;
            try
            {
                if (chest)
                {
                    Container c = InventoryGui.instance != null ? StackifyPlugin.CurrentContainer(InventoryGui.instance) : null;
                    moved = StackifyRestock.RunOnly(p, c, item);
                }
                else if (from == p.GetInventory()) moved = StackifyQuickStack.Run(p, false, null, item);
            }
            catch (Exception e) { StackifyPlugin.Log.LogWarning("Stackify drop failed: " + e); }
            if (moved > 0)
            {
                StackifyPlugin.DropDragItem();
                Later(chest ? p.m_dropEffects : p.m_pickupEffects);
            }
            else
            {
                StackifyButtonFeel.Squeeze(chest);
                if (chest) Say(p, StackifyRestock.Why(p, true, Open(), item));
                else if (from == p.GetInventory()) Say(p, StackifyQuickStack.Why(p, false, null, item));
            }
            StackifyButtons.RefreshHover();
        }

        private static Container Open()
        {
            return InventoryGui.instance != null ? StackifyPlugin.CurrentContainer(InventoryGui.instance) : null;
        }

        // Valheim's yellow message in the middle of the screen.
        private static void Say(Player p, string why, string also = null)
        {
            p.Message(MessageHud.MessageType.Center, also == null || also == why ? why : why + "\n" + also);
        }

        // The empty-bag shake: the game's inventory closing rustle, light
        // and quick.
        private static GameObject _rustle;
        internal static void Rustle()
        {
            InventoryGui gui = InventoryGui.instance;
            if (_rustle == null && gui != null && gui.m_closeInventoryEffects != null)
                foreach (EffectList.EffectData d in gui.m_closeInventoryEffects.m_effectPrefabs)
                    if (d != null && d.m_enabled && d.m_prefab != null && d.m_prefab.GetComponentInChildren<ZSFX>(true) != null)
                    { _rustle = d.m_prefab; break; }
            if (_rustle != null) StackifyEffects.PlayUi(_rustle, 1.25f);
        }

        // A game sound a moment after the rustle.
        internal static void Later(EffectList sound)
        {
            StackifyEffects.Runner.Get().StartCoroutine(After(ResultDelay, () =>
                StackifyEffects.PlayUi(sound)));
        }

        internal static IEnumerator After(float seconds, Action then)
        {
            yield return new WaitForSecondsRealtime(seconds);
            then();
        }

        // ---- Which click does what (from the config) ----

        internal static StackifyStackAction ForButton(int button, bool shift)
        {
            switch (button)
            {
                case 0: return (shift ? StackifyPlugin.ShiftLeftClick : StackifyPlugin.LeftClick).Value;
                case 1:
                    if (shift) return StackifyPlugin.ShiftRightClick.Value;
                    bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
                    return (ctrl ? StackifyPlugin.CtrlRightClick : StackifyPlugin.RightClick).Value;
                case 2: return (shift ? StackifyPlugin.ShiftMiddleClick : StackifyPlugin.MiddleClick).Value;
            }
            return StackifyStackAction.None;
        }

        internal static bool Shift()
        {
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        }

        // Short: the container's pouch says once that it only works with
        // that container.
        internal static string Describe(StackifyStackAction a)
        {
            switch (a)
            {
                case StackifyStackAction.Sort: return "sort by type";
                case StackifyStackAction.SortByWeight: return "sort by weight";
                case StackifyStackAction.QuickStack: return "quick stack";
                case StackifyStackAction.Restock: return "restock";
                case StackifyStackAction.QuickStackAndRestock: return "quick stack, restock";
                case StackifyStackAction.Everything: return "quick stack, restock, sort all used";
                case StackifyStackAction.UndoQuickStack: return "undo last quick stack";
                case StackifyStackAction.UndoRestock: return "undo last restock";
            }
            return null;
        }

        // ---- Middle click on a panel ----
        // Almost anywhere on screen counts. With a chest open the screen is
        // split halfway between your inventory and the chest. Nothing runs
        // per frame: it listens to the clicks themselves, on the game's
        // full-screen backdrop behind the panels, on the two panels, and on
        // anything inside them that takes clicks (slots).
        internal sealed class PanelMiddleClick : MonoBehaviour, IPointerDownHandler
        {
            public void OnPointerDown(PointerEventData e)
            {
                if (e.button == PointerEventData.InputButton.Middle) Clicked(gameObject, e.position);
            }
        }

        [HarmonyPatch(typeof(InventoryGui), "Awake")]
        private static class PanelClickSetup
        {
            private static void Postfix(InventoryGui __instance)
            {
                if (__instance.m_dropButton != null) Add(__instance.m_dropButton.gameObject);
                if (__instance.m_player != null) Add(__instance.m_player.gameObject);
                if (__instance.m_container != null) Add(__instance.m_container.gameObject);
            }

            private static void Add(GameObject go)
            {
                if (go.GetComponent<PanelMiddleClick>() == null) go.AddComponent<PanelMiddleClick>();
            }
        }

        // Slots and other clickable things inside the panels take the click
        // themselves; the game's own click handler tells us about it.
        [HarmonyPatch(typeof(UIInputHandler), "OnPointerDown")]
        private static class SlotMiddleClick
        {
            private static void Postfix(UIInputHandler __instance, PointerEventData eventData)
            {
                if (eventData.button == PointerEventData.InputButton.Middle && __instance.GetComponent<PanelMiddleClick>() == null)
                    Clicked(__instance.gameObject, eventData.position);
            }
        }

        private static void Clicked(GameObject source, Vector2 mouse)
        {
            InventoryGui gui = InventoryGui.instance;
            if (gui == null || !InventoryGui.IsVisible() || source == null) return;
            StackifyStackAction a = (Shift() ? StackifyPlugin.PanelShiftMiddleClick : StackifyPlugin.PanelMiddleClick).Value;
            if (a == StackifyStackAction.None || StackifyPlugin.DragGo(gui) != null) return;
            RectTransform inv = gui.m_player, chest = gui.m_container;
            if (inv == null) return;
            bool chestOpen = StackifyPlugin.CurrentContainer(gui) != null && chest != null && chest.gameObject.activeInHierarchy;
            Transform t = source.transform;
            bool backdrop = gui.m_dropButton != null && t == gui.m_dropButton.transform;
            int target;
            if (chestOpen && t.IsChildOf(chest)) target = 2;          // the chest's panel sits inside the inventory's
            else if (t.IsChildOf(inv)) target = 1;
            else if (backdrop) target = !chestOpen ? 1 : mouse.y >= (Edge(inv, false) + Edge(chest, true)) * 0.5f ? 1 : 2;
            else return; // another window
            Do(a, target == 2);
        }

        // A panel's top or bottom edge in screen pixels.
        private static float Edge(RectTransform r, bool top)
        {
            Vector3[] c = new Vector3[4];
            r.GetWorldCorners(c);
            Camera cam = Cam(r);
            float v = top ? float.MinValue : float.MaxValue;
            foreach (Vector3 p in c)
            {
                float y = RectTransformUtility.WorldToScreenPoint(cam, p).y;
                v = top ? Mathf.Max(v, y) : Mathf.Min(v, y);
            }
            return v;
        }

        private static Camera Cam(RectTransform r)
        {
            Canvas canvas = r.GetComponentInParent<Canvas>();
            return canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.rootCanvas.worldCamera : null;
        }
    }
}
