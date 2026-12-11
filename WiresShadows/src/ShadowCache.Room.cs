using UnityEngine;

namespace WiresShadows
{
    // For Wire's Radiance, when it asks (_WireWantsRoom): the lights round the camera, each with
    // its cached shadow, which says how far the walls are every way from it. Reflections follows a
    // reflected ray to those walls and lights the spot it reaches.
    internal sealed partial class ShadowCache
    {
        private const int RoomLights = 8; // as in WireScreenReflections.shader; each costs it a map read per pixel
        private readonly Vector4[] _roomPos = new Vector4[RoomLights], _roomColor = new Vector4[RoomLights];
        private readonly float[] _roomBeyond = new float[RoomLights];
        private static readonly int RoomWantedId = Shader.PropertyToID("_WireWantsRoom"),
            RoomPosId = Shader.PropertyToID("_WireRoomPos"), RoomColorId = Shader.PropertyToID("_WireRoomColor"),
            RoomCountId = Shader.PropertyToID("_WireRoomCount");

        private void RoomFrame(Camera cam)
        {
            if (Shader.GetGlobalFloat(RoomWantedId) < .5f) return;
            int n = 0;
            // (the falloff is Unity's, copied for the tiled lights; none until that's done)
            if (_tHaveLut && _tiered)
            {
                bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
                bool temperature = UnityEngine.Rendering.GraphicsSettings.lightsUseColorTemperature;
                bool linearIntensity = UnityEngine.Rendering.GraphicsSettings.lightsUseLinearIntensity;
                Vector3 eye = cam.transform.position;
                for (int sl = 0; sl < _slots.Length; sl++)
                {
                    Tracked t = _slots[sl];
                    if (t == null || !t.Ready || t.Tiny || _mapTier[sl] < 0f) continue;
                    Light l = t.Light;
                    if (l == null || !l.isActiveAndEnabled || l.intensity <= 0f || l.range <= 0f) continue;
                    // the nearest by how far you are from what they light
                    float beyond = Vector3.Distance(t.CacheCenter, eye) - l.range;
                    int at = n;
                    while (at > 0 && _roomBeyond[at - 1] > beyond) at--;
                    if (at == RoomLights) continue;
                    for (int k = Mathf.Min(n, RoomLights - 1); k > at; k--)
                    {
                        _roomBeyond[k] = _roomBeyond[k - 1];
                        _roomPos[k] = _roomPos[k - 1];
                        _roomColor[k] = _roomColor[k - 1];
                    }
                    Vector3 c = t.CacheCenter;
                    Vector4 colour = UnityLightColor(l, linear, temperature, linearIntensity);
                    colour.w = sl;
                    _roomBeyond[at] = beyond;
                    _roomPos[at] = new Vector4(c.x, c.y, c.z, 1f / (l.range * l.range));
                    _roomColor[at] = colour;
                    if (n < RoomLights) n++;
                }
            }
            if (n > 0)
            {
                Shader.SetGlobalVectorArray(RoomPosId, _roomPos);
                Shader.SetGlobalVectorArray(RoomColorId, _roomColor);
                Shader.SetGlobalTexture(AttenId, _tLut);
            }
            Shader.SetGlobalFloat(RoomCountId, n);
        }
    }
}
