using HarmonyLib;
using UnityEngine;

namespace WiresSmoothUI
{
    // Valheim slides the inventory's three panels in from the screen edges and out again. With
    // menu animations on they stay where they are: they fade in, growing into place a beat
    // apart, and fade out shrinking a little.
    internal static class InventoryMotion
    {
        private const float Duration = 0.18f;
        private const float Small = 0.95f;

        private sealed class Panel
        {
            internal RectTransform Rect;
            internal CanvasGroup Group;
            internal Vector2 Rest;          // where Valheim's animation leaves it
            internal Vector3 Scale;
            internal float Late;
            internal float Alpha = 1f, Size = 1f, FromAlpha, FromSize;
        }

        private static Panel[] _panels;
        private static float _time;
        private static bool _open;

        internal static bool Busy { get; private set; }

        // The paths Valheim's inventory animation moves. The chest window is part of Player.
        internal static void Find(InventoryGui gui)
        {
            _panels = null;
            Busy = false;
            string[] paths = { "root/Player", "root/Info", "root/Crafting" };
            var found = new Panel[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                var rect = gui.transform.Find(paths[i]) as RectTransform;
                if (rect == null)
                    return; // not the inventory we know: leave Valheim's slide
                found[i] = new Panel { Rect = rect, Rest = rect.anchoredPosition, Late = 0.03f * i };
            }
            _panels = found;
        }

        internal static void Start(bool open)
        {
            if (_panels == null || !PanelMotionSystem.On)
                return;
            foreach (Panel p in _panels)
            {
                if (p.Rect == null)
                    return;
                if (p.Group == null)
                {
                    p.Group = p.Rect.GetComponent<CanvasGroup>();
                    if (p.Group == null)
                        p.Group = p.Rect.gameObject.AddComponent<CanvasGroup>();
                }
                if (!Busy)
                {
                    // at rest: whatever it is now is what it goes back to
                    p.Scale = p.Rect.localScale;
                    if (!open)
                        p.Rest = p.Rect.anchoredPosition;
                    p.Alpha = open ? 0f : 1f;
                    p.Size = open ? Small : 1f;
                }
                p.FromAlpha = p.Alpha;
                p.FromSize = p.Size;
                p.Group.blocksRaycasts = open; // a closing panel takes no more clicks
            }
            _open = open;
            _time = 0f;
            Busy = true;
            Apply();
            SmoothUIDriver.Wake();
        }

        // Runs after Valheim's animation each frame, so what is written here is what shows.
        internal static void Tick()
        {
            if (!Busy)
                return;
            _time += WiresSmoothUIPlugin.Dt;
            bool done = true;
            foreach (Panel p in _panels)
            {
                if (p.Rect == null)
                {
                    Busy = false;
                    return;
                }
                // closing holds until Valheim has switched the inventory off
                if (_open ? _time < p.Late + Duration : p.Rect.gameObject.activeInHierarchy)
                    done = false;
            }
            if (done)
                RestoreAll();
            else
                Apply();
        }

        private static void Apply()
        {
            foreach (Panel p in _panels)
            {
                float k = WiresSmoothUIPlugin.EaseOutCubic(Mathf.Clamp01((_time - (_open ? p.Late : 0f)) / Duration));
                p.Alpha = Mathf.Lerp(p.FromAlpha, _open ? 1f : 0f, k);
                p.Size = Mathf.Lerp(p.FromSize, _open ? 1f : Small, k);
                p.Group.alpha = p.Alpha;
                p.Rect.localScale = p.Scale * p.Size;
                p.Rect.anchoredPosition = p.Rest;
            }
        }

        internal static void RestoreAll()
        {
            if (!Busy)
                return;
            Busy = false;
            foreach (Panel p in _panels)
            {
                if (p.Rect == null || p.Group == null)
                    continue;
                p.Group.alpha = 1f;
                p.Group.blocksRaycasts = true;
                p.Rect.localScale = p.Scale;
            }
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "Awake")]
    internal static class SmoothUIInventoryMotionAwakePatch
    {
        [HarmonyPostfix]
        private static void Postfix(InventoryGui __instance) => InventoryMotion.Find(__instance);
    }

    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Show))]
    internal static class SmoothUIInventoryMotionShowPatch
    {
        // Show also runs on an inventory that's already open (another chest): that doesn't replay.
        [HarmonyPrefix]
        private static void Prefix(Animator ___m_animator, out bool __state) => __state = ___m_animator.GetBool("visible");

        [HarmonyPostfix]
        private static void Postfix(bool __state)
        {
            if (!__state)
                InventoryMotion.Start(true);
        }
    }

    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Hide))]
    internal static class SmoothUIInventoryMotionHidePatch
    {
        [HarmonyPrefix]
        private static void Prefix(Animator ___m_animator)
        {
            if (___m_animator.GetBool("visible"))
                InventoryMotion.Start(false);
        }
    }
}
