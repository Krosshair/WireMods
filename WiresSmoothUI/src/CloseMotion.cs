using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace WiresSmoothUI
{
    // Menus ease out as well as in. Valheim counts a menu as open, and holds your input, for as long as
    // it is switched on, so the menu itself goes at once. What fades is a picture of it: a copy made
    // switched off (none of its scripts wake), stripped down to what draws, shown, and thrown away.
    internal static class CloseMotion
    {
        private const float Duration = 0.12f;
        private const float EndScale = 0.97f;

        private sealed class Ghost
        {
            internal Transform Source;
            internal GameObject Copy;
            internal CanvasGroup Group;
            internal Vector3 Scale;
            internal float Alpha, Time;
        }

        private static readonly List<Transform> Leaving = new List<Transform>();
        private static readonly List<Ghost> Ghosts = new List<Ghost>();
        private static readonly List<MonoBehaviour> Scripts = new List<MonoBehaviour>();

        internal static bool Busy => Leaving.Count > 0 || Ghosts.Count > 0;

        // Switched off just now. The copy is made later this frame: nothing can be added mid-switch.
        internal static void Leave(Transform panel)
        {
            if (!Leaving.Contains(panel))
                Leaving.Add(panel);
            SmoothUIDriver.Wake();
        }

        // Opened again: any picture of it goes.
        internal static void Back(Transform panel)
        {
            Leaving.Remove(panel);
            for (int i = Ghosts.Count - 1; i >= 0; i--)
                if (Ghosts[i].Source == panel)
                    Drop(i);
        }

        internal static void Tick()
        {
            foreach (Transform panel in Leaving)
            {
                // gone, back on, or going down with everything above it: nothing to show
                if (panel == null || panel.gameObject.activeSelf || panel.parent == null
                    || !panel.parent.gameObject.activeInHierarchy)
                    continue;
                try { Show(panel); }
                catch (Exception e) { Debug.LogWarning("[Wire's Smooth UI] Closing " + panel.name + ": " + e.Message); }
            }
            Leaving.Clear();

            float dt = WiresSmoothUIPlugin.Dt;
            for (int i = Ghosts.Count - 1; i >= 0; i--)
            {
                Ghost g = Ghosts[i];
                g.Time += dt;
                if (g.Copy == null || g.Time >= Duration)
                {
                    Drop(i);
                    continue;
                }
                float left = 1f - WiresSmoothUIPlugin.EaseOutCubic(g.Time / Duration);
                g.Group.alpha = g.Alpha * left;
                g.Copy.transform.localScale = g.Scale * Mathf.Lerp(EndScale, 1f, left);
            }
        }

        private static void Show(Transform panel)
        {
            GameObject copy = UnityEngine.Object.Instantiate(panel.gameObject, panel.parent, false);
            copy.name = panel.name + " (leaving)";
            copy.transform.SetSiblingIndex(panel.GetSiblingIndex() + 1);
            Grey(copy);
            Strip(copy);

            CanvasGroup group = copy.GetComponent<CanvasGroup>();
            if (group == null)
                group = copy.AddComponent<CanvasGroup>();
            group.interactable = false;
            group.blocksRaycasts = false;
            // a row of things that lays its children out leaves this one where it is
            copy.AddComponent<LayoutElement>().ignoreLayout = true;

            copy.SetActive(true);
            Ghosts.Add(new Ghost
            {
                Source = panel, Copy = copy, Group = group,
                Scale = copy.transform.localScale, Alpha = group.alpha
            });
        }

        // Everything but what draws comes off. A script another one needs waits until that one is gone.
        internal static void Strip(GameObject copy)
        {
            bool removed;
            do
            {
                removed = false;
                copy.GetComponentsInChildren(true, Scripts);
                for (int i = Scripts.Count - 1; i >= 0; i--)
                {
                    MonoBehaviour script = Scripts[i];
                    if (script == null || Draws(script) || Needed(script))
                        continue;
                    UnityEngine.Object.DestroyImmediate(script);
                    removed = true;
                }
            }
            while (removed);
            Scripts.Clear();
        }

        private static bool Draws(MonoBehaviour m) =>
            m is Graphic || m is Mask || m is RectMask2D || m is BaseMeshEffect;

        private static readonly Dictionary<Type, Type[]> Requires = new Dictionary<Type, Type[]>();
        private static readonly List<Component> Beside = new List<Component>();

        private static bool Needed(MonoBehaviour script)
        {
            Type type = script.GetType();
            script.GetComponents(Beside);
            foreach (Component other in Beside)
            {
                if (other == null || ReferenceEquals(other, script))
                    continue;
                if (!Requires.TryGetValue(other.GetType(), out Type[] needs))
                {
                    var found = new List<Type>();
                    foreach (RequireComponent r in other.GetType().GetCustomAttributes(typeof(RequireComponent), true))
                    {
                        if (r.m_Type0 != null) found.Add(r.m_Type0);
                        if (r.m_Type1 != null) found.Add(r.m_Type1);
                        if (r.m_Type2 != null) found.Add(r.m_Type2);
                    }
                    Requires[other.GetType()] = needs = found.ToArray();
                }
                foreach (Type need in needs)
                    if (need.IsAssignableFrom(type))
                        return true;
            }
            return false;
        }

        // A button forgets it was greyed the moment it is switched off, so its picture is greyed from
        // what it says, before its script comes off.
        private static void Grey(GameObject copy)
        {
            foreach (Selectable button in copy.GetComponentsInChildren<Selectable>(true))
            {
                Graphic face = button.targetGraphic;
                if (button.interactable || face == null)
                    continue;
                if (button.transition == Selectable.Transition.ColorTint)
                    face.canvasRenderer.SetColor(button.colors.disabledColor * button.colors.colorMultiplier);
                else if (button.transition == Selectable.Transition.SpriteSwap && face is Image image)
                    image.overrideSprite = button.spriteState.disabledSprite;
            }
        }

        private static void Drop(int i)
        {
            if (Ghosts[i].Copy != null)
                UnityEngine.Object.Destroy(Ghosts[i].Copy);
            Ghosts.RemoveAt(i);
        }

        internal static void RestoreAll()
        {
            Leaving.Clear();
            for (int i = Ghosts.Count - 1; i >= 0; i--)
                Drop(i);
        }
    }
}
