using UnityEngine;
using UnityEngine.UI;

namespace WiresSmoothUI
{
    // Tabs with a highlight of their own ("Selected", as in settings): it glides over from the tab you
    // left instead of jumping, its label staying where it belongs.
    internal static class TabGlide
    {
        private const float Duration = 0.18f;

        internal static void From(Button left, Button picked)
        {
            if (!PanelMotionSystem.On || left == null || picked == null)
                return;
            Transform marker = picked.transform.Find("Selected");
            if (marker == null || !marker.gameObject.activeInHierarchy || !left.gameObject.activeInHierarchy)
                return;

            Vector3 from = picked.transform.InverseTransformVector(left.transform.position - picked.transform.position);
            from.z = 0f;
            if (from.sqrMagnitude < 1f)
                return;

            Canvas over = Above(marker);
            UiMotion.Enter(marker, 0f, Duration, from, 1f, false);
            foreach (Transform label in marker)
                UiMotion.Enter(label, 0f, Duration, -from, 1f, false);
            if (over != null)
                UiMotion.Then(marker, () => { if (over != null) over.overrideSorting = false; });
        }

        // While it glides it is drawn over the other tabs, which would otherwise hide it going leftwards.
        private static Canvas Above(Transform marker)
        {
            Canvas under = marker.parent != null ? marker.parent.GetComponentInParent<Canvas>() : null;
            if (under == null)
                return null;
            Canvas own = marker.GetComponent<Canvas>();
            if (own == null)
            {
                own = marker.gameObject.AddComponent<Canvas>();
                own.additionalShaderChannels = under.additionalShaderChannels;
            }
            own.overrideSorting = true;
            own.sortingLayerID = under.sortingLayerID;
            own.sortingOrder = under.sortingOrder + 1;
            return own;
        }
    }
}
