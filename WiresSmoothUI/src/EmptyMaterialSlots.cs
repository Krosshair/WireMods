using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace WiresSmoothUI
{
    // InventoryGui.HideRequirement deactivates a slot's icon, name and amount
    // but leaves its frame; the station level box keeps its frame when
    // m_minStationLevelIcon is off (no recipe, or no level needed). Crafting from
    // the inventory the box stays, with a star of our own reading 0.
    // Material slots: when nothing inside the slot is active, its frame Image
    // (also its tooltip's raycast target) is turned off. Anything a mod shows
    // in a slot (Forge of Goodtential's idol/trophy names, swap buttons)
    // keeps it as it is. Level box: at a station, hidden whole (CanvasGroup)
    // when no level is needed. Nothing is moved, so a mod that lays the panel
    // out differently has nothing of ours to fight.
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
            if (_level != null)
                _level.Apply();
        }

        private static LevelIconWatcher _level;

        // Opened at a station or from the inventory: the game may not switch the star either way.
        [HarmonyPatch(typeof(InventoryGui), "Show")]
        private static class InventoryGuiShow
        {
            private static void Postfix()
            {
                if (_level != null)
                    _level.Apply();
            }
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
                    CanvasGroup zero = ZeroStar(level, __instance.m_minStationLevelText);
                    LevelIconWatcher w = level.gameObject.AddComponent<LevelIconWatcher>();
                    w.Box = group;
                    w.Zero = zero;
                    _level = w;
                    box.gameObject.AddComponent<LevelBoxWatcher>().Icon = w;
                    w.Apply();
                }
            }
        }

        // Valheim's level star, copied, with a 0 in it. Faded in and out, never switched.
        private static CanvasGroup ZeroStar(Image level, TMP_Text number)
        {
            GameObject copy = Object.Instantiate(level.gameObject, level.transform.parent, false);
            copy.name = "SmoothUIZeroLevel";
            copy.SetActive(true);
            TMP_Text text = copy.GetComponentInChildren<TMP_Text>(true);
            if (text != null)
            {
                text.text = "0";
                if (number != null)
                    text.color = number.color;
            }
            CanvasGroup group = copy.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;
            return group;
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
        internal CanvasGroup Zero;

        internal void Apply()
        {
            if (Box == null)
                return;
            bool none = !gameObject.activeSelf && EmptyMaterialSlots.On;
            Player player = Player.m_localPlayer;
            bool inventory = none && player != null && player.GetCurrentCraftingStation() == null;
            if (Zero != null)
                Zero.alpha = inventory ? 1f : 0f;

            bool show = !none || inventory;
            // A slide-in still running on the box would fade it back in.
            if (!show)
                UiMotion.Cancel(Box.transform);
            Box.alpha = show ? 1f : 0f;
            Box.blocksRaycasts = show;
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
