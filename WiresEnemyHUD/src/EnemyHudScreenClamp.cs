using UnityEngine;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        // Keeps one whole nameplate inside the screen.
        private sealed class ScreenClamp
        {
            private bool _known;
            private Bounds _bounds;

            internal void Place(Transform nameplate, Vector3 projected)
            {
                // Clamp the actual whole nameplate, not just its
                // health line: name, stars, stagger and numbers
                // all stay inside the viewport together.
                // Measuring the whole nameplate walks all its parts, so it's
                // only done near the screen edge, where it matters. Elsewhere
                // the last measurement says it fits with room to spare.
                Vector3 scale = nameplate.lossyScale;
                const float spare = 96f;
                if (_known)
                {
                    Bounds b = _bounds;
                    float sx0 = Mathf.Max(.01f, Mathf.Abs(scale.x));
                    float sy0 = Mathf.Max(.01f, Mathf.Abs(scale.y));
                    if (projected.x + b.min.x * sx0 > spare &&
                        projected.x + b.max.x * sx0 < Screen.width - spare &&
                        projected.y + b.min.y * sy0 > spare &&
                        projected.y + b.max.y * sy0 < Screen.height - spare)
                    {
                        nameplate.position = projected;
                        return;
                    }
                }
                Bounds bounds =
                    RectTransformUtility
                        .CalculateRelativeRectTransformBounds(
                            nameplate,
                            nameplate);
                _bounds = bounds;
                _known = true;
                float sx = Mathf.Max(.01f, Mathf.Abs(scale.x));
                float sy = Mathf.Max(.01f, Mathf.Abs(scale.y));
                const float padding = 8f;

                float minX = padding - bounds.min.x * sx;
                float maxX = Screen.width - padding - bounds.max.x * sx;
                float minY = padding - bounds.min.y * sy;
                float maxY = Screen.height - padding - bounds.max.y * sy;

                if (maxX < minX)
                    minX = maxX = Screen.width * .5f;
                if (maxY < minY)
                    minY = maxY = Screen.height * .5f;

                float x = Mathf.Clamp(projected.x, minX, maxX);
                float y = Mathf.Clamp(projected.y, minY, maxY);

                // Still the same world-space nameplate. As the
                // troll moves or the camera pans, its projected
                // horizontal coordinate keeps moving normally.
                nameplate.position = new Vector3(x, y, projected.z);
            }
        }
    }
}
