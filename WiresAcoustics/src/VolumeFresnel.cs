using UnityEngine;

namespace WiresAcoustics
{
    // Knife-edge transfer for a point sound past one validated edge.
    internal static class VolumeFresnel
    {
        internal static bool Transfer(Vector3 listener, Vector3 source,
            Vector3 wallAt, Vector3 wallNormal,
            Vector3 edge, Vector3 openDirection, float maxSpan,
            float wallGain, Tone wall,
            out float gain, out Tone cutoff, out float bent)
        {
            gain = 1f; cutoff = 22000f; bent = 0f;
            Vector3 direct = source - listener;
            float along = Vector3.Dot(direct, wallNormal);
            float before = Vector3.Dot(wallAt - listener, wallNormal);
            if (Mathf.Abs(along) < .0001f) return false;
            float t = before / along;
            if (t <= 0f || t >= 1f) return false;
            Vector3 crossing = listener + direct * t;
            float signed = Vector3.Dot(crossing - edge, openDirection);
            if (Mathf.Abs(signed) > maxSpan) return false;
            FresnelEdge.PathDistances(direct.magnitude, t,
                out float d1, out float d2);
            if (d1 <= .001f || d2 <= .001f) return false;
            FresnelEdge.Transfer(signed, d1, d2,
                wallGain, wall, out gain, out cutoff, out bent);
            return true;
        }
    }
}
