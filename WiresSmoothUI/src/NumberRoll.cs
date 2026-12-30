using UnityEngine;

namespace WiresSmoothUI
{
    // A shown number that counts to its new value instead of jumping.
    internal sealed class NumberRoll
    {
        private const float Duration = 0.28f;

        private object _of;
        private int _from, _to, _shown, _frame = -2;
        private float _time;

        // Call every frame the number is on screen. Returns what to show. Something not shown the frame
        // before, or another thing's number (`of`), is shown as it is.
        internal int Step(int real, object of = null)
        {
            bool fresh = Time.frameCount - _frame > 1 || !ReferenceEquals(of, _of);
            _frame = Time.frameCount;
            _of = of;
            if (fresh)
            {
                _from = _to = _shown = real;
                _time = Duration;
                return real;
            }
            if (real != _to)
            {
                _from = _shown;
                _to = real;
                _time = 0f;
            }
            if (_time < Duration)
            {
                _time += WiresSmoothUIPlugin.Dt;
                _shown = Mathf.RoundToInt(Mathf.Lerp(_from, _to, WiresSmoothUIPlugin.EaseOutCubic(Mathf.Clamp01(_time / Duration))));
            }
            return _shown;
        }
    }
}
