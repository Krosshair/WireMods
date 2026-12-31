using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace WiresSmoothUI
{
    internal static class ButtonAnimationSystem
    {
        internal sealed class State
        {
            internal Button Button;
            internal float Scale = 1f;
            internal Pose Pose;
            internal bool Hovered;
            internal bool Pressed;
            internal int ActiveIndex = -1;
        }

        private static readonly Dictionary<Button, State> States = new Dictionary<Button, State>();
        private static readonly List<State> Active = new List<State>();

        internal static void Register(Button button)
        {
            if (button == null || States.ContainsKey(button))
                return;

            // Inventory slots have their own single-owner motion system.
            // This is especially important for AzuEPI equipment/quick slots:
            // Azu reparents real InventoryElements outside InventoryGrid, so checking
            // InventoryGrid alone would make those slots receive two scale animations.
            if (button.GetComponentInParent<InventoryElement>() != null
                || button.GetComponentInParent<InventoryGrid>() != null
                || button.GetComponentInParent<HotkeyBar>() != null
                || BuildMenuAnimationSystem.OwnsButton(button))
                return;

            State state = new State { Button = button };

            States.Add(button, state);
            ButtonMotionHook hook = button.GetComponent<ButtonMotionHook>();
            if (hook == null)
                hook = button.gameObject.AddComponent<ButtonMotionHook>();
            hook.Bind(button);
        }

        internal static void Unregister(Button button)
        {
            if (ReferenceEquals(button, null) || !States.TryGetValue(button, out State state))
                return;

            RestoreState(state);
            Deactivate(state);
            States.Remove(button);
        }

        internal static void SetHovered(Button button, bool hovered)
        {
            if (button == null || !States.TryGetValue(button, out State state))
                return;

            state.Hovered = hovered;
            if (!hovered)
                state.Pressed = false;

            if (WiresSmoothUIPlugin.ButtonAnimations.Value)
                Activate(state);
        }

        internal static void SetPressed(Button button, bool pressed)
        {
            if (button == null || !States.TryGetValue(button, out State state))
                return;

            state.Pressed = pressed;
            if (WiresSmoothUIPlugin.ButtonAnimations.Value)
                Activate(state);
        }

        internal static bool Busy => Active.Count > 0;

        internal static void Tick()
        {
            if (!WiresSmoothUIPlugin.ButtonAnimations.Value)
            {
                RestoreActive();
                return;
            }

            if (Active.Count == 0)
                return;

            for (int i = Active.Count - 1; i >= 0; i--)
            {
                State state = Active[i];
                Button button = state.Button;
                if (button == null)
                {
                    DeactivateAt(i);
                    continue;
                }

                if (!button.gameObject.activeInHierarchy || !button.interactable)
                {
                    state.Hovered = false;
                    state.Pressed = false;
                }

                float target = state.Pressed
                    ? 0.975f
                    : state.Hovered
                        ? Mathf.Clamp(WiresSmoothUIPlugin.ButtonHoverScale.Value, 1f, 1.15f)
                        : 1f;

                state.Scale = WiresSmoothUIPlugin.Damp(
                    state.Scale,
                    target,
                    WiresSmoothUIPlugin.ButtonResponse.Value);

                if (!state.Hovered && !state.Pressed && Mathf.Abs(state.Scale - 1f) < 0.001f)
                {
                    state.Scale = 1f;
                    RestoreState(state);
                    DeactivateAt(i);
                    continue;
                }

                // Reached the hover/press size: hold it without ticking until the
                // pointer leaves or lets go.
                bool there = Mathf.Abs(state.Scale - target) < 0.001f;
                if (there)
                    state.Scale = target;
                state.Pose.Size(button.transform, state.Scale);
                if (there)
                    DeactivateAt(i);
            }
        }

        private static void RestoreState(State state)
        {
            if (state != null && state.Button != null)
                state.Pose.Off(state.Button.transform);
        }

        private static void Activate(State state)
        {
            if (state.ActiveIndex >= 0)
                return;

            state.ActiveIndex = Active.Count;
            Active.Add(state);
            SmoothUIDriver.Wake();
        }

        private static void Deactivate(State state)
        {
            if (state.ActiveIndex >= 0)
                DeactivateAt(state.ActiveIndex);
        }

        private static void DeactivateAt(int index)
        {
            int last = Active.Count - 1;
            State removed = Active[index];
            if (index != last)
            {
                State moved = Active[last];
                Active[index] = moved;
                moved.ActiveIndex = index;
            }

            Active.RemoveAt(last);
            removed.ActiveIndex = -1;
        }

        private static void RestoreActive()
        {
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                State state = Active[i];
                RestoreState(state);
                state.Scale = 1f;
                state.Hovered = false;
                state.Pressed = false;
                DeactivateAt(i);
            }
        }

        // Also settles buttons resting at their hover size.
        internal static void RestoreAll()
        {
            RestoreActive();
            foreach (State state in States.Values)
            {
                RestoreState(state);
                state.Scale = 1f;
                state.Hovered = false;
                state.Pressed = false;
            }
        }

        internal static void Shutdown()
        {
            RestoreActive();
            States.Clear();
        }
    }

    internal sealed class ButtonMotionHook : MonoBehaviour,
        IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
    {
        private Button _button;

        internal void Bind(Button button)
        {
            _button = button;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            ButtonAnimationSystem.SetHovered(_button, true);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            ButtonAnimationSystem.SetHovered(_button, false);
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left)
                ButtonAnimationSystem.SetPressed(_button, true);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left)
                ButtonAnimationSystem.SetPressed(_button, false);
        }

        private void OnDisable()
        {
            ButtonAnimationSystem.SetHovered(_button, false);
            ButtonAnimationSystem.SetPressed(_button, false);
        }

        private void OnDestroy()
        {
            ButtonAnimationSystem.Unregister(_button);
        }
    }

    [HarmonyPatch(typeof(Selectable), "OnEnable")]
    internal static class SmoothUIButtonEnablePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Selectable __instance)
        {
            if (__instance is Button button)
                ButtonAnimationSystem.Register(button);
        }
    }
}
