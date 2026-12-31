using UnityEngine;

namespace WiresSmoothUI
{
    // Moves, sizes and turns something that belongs to the game by adding on top of it, and takes
    // that off again exactly. Each of the three is independent. If the game or another mod writes
    // one of them meanwhile, what they wrote is how it is from then on.
    internal struct Pose
    {
        private Vector3 _shift, _placed;
        private Vector3 _size, _sized;
        private Quaternion _turn, _turned;
        private bool _sizing, _turning;

        // How far it is shifted right now.
        internal Vector3 Shift => _shift;

        internal void Set(Transform t, Vector3 shift, float scale, float degrees)
        {
            Move(t, shift);
            Size(t, scale);
            Turn(t, degrees);
        }

        internal void Move(Transform t, Vector3 shift)
        {
            // laid out again since: our shift went with the old place
            if (_shift != Vector3.zero && Place(t) != _placed)
                _shift = Vector3.zero;
            if (shift == _shift)
                return;
            Vector3 to = Place(t) + shift - _shift;
            if (t is RectTransform rect)
                rect.anchoredPosition3D = to;
            else
                t.localPosition = to;
            _shift = shift;
            _placed = Place(t);
        }

        internal void Size(Transform t, float scale)
        {
            if (!_sizing || t.localScale != _sized)
                _size = t.localScale;
            t.localScale = _size * scale;
            _sized = t.localScale;
            _sizing = true;
        }

        internal void Turn(Transform t, float degrees)
        {
            if (!_turning || t.localRotation != _turned)
                _turn = t.localRotation;
            t.localRotation = degrees != 0f ? _turn * Quaternion.Euler(0f, 0f, degrees) : _turn;
            _turned = t.localRotation;
            _turning = true;
        }

        internal void Unsize(Transform t)
        {
            if (_sizing && t != null && t.localScale == _sized)
                t.localScale = _size;
            _sizing = false;
        }

        internal void Off(Transform t)
        {
            if (t != null)
                Move(t, Vector3.zero);
            _shift = Vector3.zero;
            Unsize(t);
            if (_turning && t != null && t.localRotation == _turned)
                t.localRotation = _turn;
            _turning = false;
        }

        // What layouts write: the anchored position, which a resized parent leaves alone.
        private static Vector3 Place(Transform t) =>
            t is RectTransform rect ? rect.anchoredPosition3D : t.localPosition;
    }
}
