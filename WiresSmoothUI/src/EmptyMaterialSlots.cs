using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace WiresSmoothUI
{
    // InventoryGui.HideRequirement deactivates a slot's icon, name and amount
    // but leaves its frame; the station level box keeps its frame when
    // m_minStationLevelIcon is off (no recipe, or no level needed).
    // Material slots: when nothing inside the slot is active, its frame Image
    // (also its tooltip's raycast target) is turned off. Anything a mod shows
    // in a slot (Forge of Goodtential's idol/trophy names, swap buttons)
    // keeps it as it is. Level box: hidden whole (CanvasGroup), since its
    // number sits inside it; with no station the materials move into its place.
    // Everything runs on the children's OnEnable/OnDisable, a slot's children
    // changing, and a slot or the box being switched on: the game can change
    // what a slot shows while the inventory is still off, which the children
    // don't hear about.
    internal static class EmptyMaterialSlots
    {
        internal static bool On =>
            WiresSmoothUIPlugin.Enabled.Value && WiresSmoothUIPlugin.HideEmptyMaterialSlots.Value;

        internal static void Refresh()
        {
            InventoryGui gui = InventoryGui.instance;
            if (gui == null)
                return;
            foreach (MaterialSlotWatcher w in gui.GetComponentsInChildren<MaterialSlotWatcher>(true))
                w.Apply();
            foreach (LevelIconWatcher w in gui.GetComponentsInChildren<LevelIconWatcher>(true))
                w.Apply();
        }

        [HarmonyPatch(typeof(InventoryGui), "Awake")]
        private static class InventoryGuiAwake
        {
            private static void Postfix(InventoryGui __instance)
            {
                CraftingMotion.ResetShown();

                if (__instance.m_recipeRequirementList != null)
                    foreach (GameObject slot in __instance.m_recipeRequirementList)
                    {
                        Image frame = slot != null ? slot.GetComponent<Image>() : null;
                        if (frame == null || slot.GetComponent<MaterialSlotWatcher>() != null)
                            continue;
                        MaterialSlotWatcher w = slot.AddComponent<MaterialSlotWatcher>();
                        w.Frame = frame;
                        foreach (Transform child in slot.transform)
                            child.gameObject.AddComponent<MaterialPartWatcher>().Slot = w;
                        w.Apply();
                    }

                Image level = __instance.m_minStationLevelIcon;
                Transform box = level != null ? level.transform.parent : null;
                if (box != null && box.name == "level" && level.GetComponent<LevelIconWatcher>() == null)
                {
                    CanvasGroup group = box.GetComponent<CanvasGroup>();
                    if (group == null)
                        group = box.gameObject.AddComponent<CanvasGroup>();
                    LevelIconWatcher w = level.gameObject.AddComponent<LevelIconWatcher>();
                    w.Box = group;
                    w.LineUp(__instance.m_recipeRequirementList);
                    box.gameObject.AddComponent<LevelBoxWatcher>().Icon = w;
                    w.Apply();
                }
            }
        }
    }

    internal sealed class MaterialSlotWatcher : MonoBehaviour
    {
        internal Image Frame;
        // Only a frame this turned off is turned back on; one a mod turned off
        // is left to that mod.
        private bool _hidFrame;

        internal bool Empty
        {
            get
            {
                foreach (Transform child in transform)
                    if (child.gameObject.activeSelf)
                        return false;
                return true;
            }
        }

        internal void Apply()
        {
            if (Frame == null)
                return;
            bool show = !EmptyMaterialSlots.On || !Empty;
            if (!show && Frame.enabled)
            {
                Frame.enabled = false;
                _hidFrame = true;
            }
            else if (show && _hidFrame)
            {
                Frame.enabled = true;
                _hidFrame = false;
            }
        }

        private void OnEnable() => Apply();
        private void OnTransformChildrenChanged() => Apply();
    }

    internal sealed class MaterialPartWatcher : MonoBehaviour
    {
        internal MaterialSlotWatcher Slot;

        private void OnEnable() { if (Slot != null) Slot.Apply(); }
        private void OnDisable() { if (Slot != null) Slot.Apply(); }
    }

    internal sealed class LevelIconWatcher : MonoBehaviour
    {
        internal CanvasGroup Box;

        // The row holding the box and the material slots, and where it sits.
        private RectTransform _row;
        private Vector2 _home;
        private float _boxWidth;

        internal void LineUp(GameObject[] slots)
        {
            var box = (RectTransform)Box.transform;
            var first = slots != null && slots.Length > 0 && slots[0] != null ? slots[0].transform as RectTransform : null;
            if (first == null || first.parent != box.parent)
                return;
            _row = (RectTransform)box.parent;
            _home = _row.anchoredPosition;
            _boxWidth = first.anchoredPosition.x - box.anchoredPosition.x;
        }

        internal void Apply()
        {
            if (Box == null)
                return;
            bool show = gameObject.activeSelf || !EmptyMaterialSlots.On;
            // A slide-in still running on the box would fade it back in.
            if (!show)
                UiMotion.Cancel(Box.transform);
            Box.alpha = show ? 1f : 0f;
            Box.blocksRaycasts = show;

            // Crafting from the inventory there is never a level: no gap where its box would be.
            if (_row != null)
            {
                Player player = Player.m_localPlayer;
                bool left = !show && player != null && player.GetCurrentCraftingStation() == null;
                _row.anchoredPosition = left ? _home - new Vector2(_boxWidth, 0f) : _home;
            }
        }

        private void OnEnable() => Apply();
        private void OnDisable() => Apply();
    }

    internal sealed class LevelBoxWatcher : MonoBehaviour
    {
        internal LevelIconWatcher Icon;

        private void OnEnable() { if (Icon != null) Icon.Apply(); }
    }
}
