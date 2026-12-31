using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace WiresSmoothUI
{
    internal static class TooltipAnimationSystem
    {
        private static readonly FieldInfo TooltipField =
            AccessTools.Field(typeof(UITooltip), "m_tooltip");

        private static GameObject _tooltip;
        private static Transform _visual;
        private static CanvasGroup _group;
        private static Pose _pose;
        private static float _baseAlpha = 1f;
        private static float _timer;
        private static bool _applied;
        private static bool _started;
        private static bool _finished;

        internal static void NotifyHoverStart()
        {
            RestoreApplied();

            _tooltip = TooltipField?.GetValue(null) as GameObject;
            _visual = null;
            _group = null;
            _timer = 0f;
            _started = false;
            _finished = false;
            SmoothUIDriver.Wake();
        }

        internal static bool Busy => _tooltip != null && !_finished;

        internal static void Tick()
        {
            if (_tooltip == null || _finished)
                return;

            if (!WiresSmoothUIPlugin.TooltipAnimations.Value)
            {
                RestoreApplied();
                _finished = true;
                return;
            }

            if (!_tooltip.activeInHierarchy)
                return;

            if (!_started)
                BeginAnimation();

            if (_visual == null || _group == null)
            {
                _finished = true;
                return;
            }

            float duration = Mathf.Max(0.01f, WiresSmoothUIPlugin.TooltipDuration.Value);
            _timer += WiresSmoothUIPlugin.Dt;
            if (_timer >= duration)
            {
                RestoreApplied();
                _finished = true;
                return;
            }

            float t = WiresSmoothUIPlugin.EaseOutCubic(_timer / duration);
            float startScale = Mathf.Clamp(
                WiresSmoothUIPlugin.TooltipStartScale.Value,
                0.75f,
                1f);

            _pose.Size(_visual, Mathf.Lerp(startScale, 1f, t));
            _group.alpha = Mathf.Lerp(0f, _baseAlpha, t);
            _applied = true;
        }

        private static void BeginAnimation()
        {
            _visual = _tooltip.transform.childCount > 0
                ? _tooltip.transform.GetChild(0)
                : _tooltip.transform;

            _group = _tooltip.GetComponent<CanvasGroup>();
            if (_group == null)
                _group = _tooltip.AddComponent<CanvasGroup>();

            _baseAlpha = _group.alpha;
            _timer = 0f;
            _started = true;
        }

        private static void RestoreApplied()
        {
            if (!_applied)
                return;

            _pose.Off(_visual);
            if (_group != null)
                _group.alpha = _baseAlpha;
            _applied = false;
        }

        internal static void Restore()
        {
            RestoreApplied();
            _tooltip = null;
            _visual = null;
            _group = null;
            _timer = 0f;
            _started = false;
            _finished = false;
        }
    }

    [HarmonyPatch(typeof(UITooltip), "OnHoverStart")]
    internal static class SmoothUITooltipHoverPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            TooltipAnimationSystem.NotifyHoverStart();
        }
    }

    [HarmonyPatch(typeof(UITooltip), "HideTooltip")]
    internal static class SmoothUITooltipHidePatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            TooltipAnimationSystem.Restore();
        }
    }
}
