using HarmonyLib;
using UnityEngine;

namespace WiresSmoothUI
{
    // Valheim slides the inventory's three panels in from the screen edges and out again. With
    // menu animations on that slide never plays: its animator only holds a still pose (open, or
    // the first frame of closing), and the panels fade in, growing into place a beat apart, and
    // fade out shrinking a little.
    internal static class InventoryMotion
    {
        private const float Duration = 0.18f;
        private const float Small = 0.95f;

        private sealed class Panel
        {
            internal RectTransform Rect;
            internal CanvasGroup Group;
            internal Vector3 Scale;
            internal float Late;
            internal float Alpha = 1f, Size = 1f, FromAlpha, FromSize;
        }

        private static Panel[] _panels;
        private static Animator _animator;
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
                found[i] = new Panel { Rect = rect, Late = 0.03f * i };
            }
            _panels = found;
        }

        // Valheim has just set its animator's "visible"; this takes over from there.
        internal static void Start(bool open, Animator animator)
        {
            if (_panels == null || !PanelMotionSystem.On || !animator.isActiveAndEnabled)
                return;
            _animator = animator;
            // Open: straight to the end of Valheim's slide. Closing: held at its first frame,
            // still on screen. Applied now, so the panels are never drawn anywhere else.
            animator.speed = open ? 1f : 0f;
            animator.Play(open ? "inventory_show" : "inventory_hide", 0, open ? 1f : 0f);
            animator.Update(0f);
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
                if (_time < (_open ? p.Late : 0f) + Duration)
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
            }
        }

        internal static void RestoreAll()
        {
            if (!Busy)
                return;
            Busy = false;
            // switched off first, so a faded panel is never drawn solid again
            if (_animator != null)
            {
                _animator.speed = 1f;
                if (!_open && _animator.isActiveAndEnabled)
                {
                    _animator.Play("inventory_hidden", 0, 0f);
                    _animator.Update(0f);
                }
            }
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
        private static void Postfix(InventoryGui __instance, Container container, Animator ___m_animator, bool __state)
        {
            // The chest just closed is still switched on until Valheim's next frame: opening
            // without one must not fade it back in.
            if (container == null)
                __instance.m_container.gameObject.SetActive(false);
            ItemAnimationSystem.Opened();
            if (!__state)
                InventoryMotion.Start(true, ___m_animator);
        }
    }

    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Hide))]
    internal static class SmoothUIInventoryMotionHidePatch
    {
        [HarmonyPrefix]
        private static void Prefix(Animator ___m_animator, out bool __state) => __state = ___m_animator.GetBool("visible");

        [HarmonyPostfix]
        private static void Postfix(Animator ___m_animator, bool __state)
        {
            if (__state)
                InventoryMotion.Start(false, ___m_animator);
        }
    }
}
