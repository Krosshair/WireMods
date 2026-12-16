using UnityEngine;

namespace WiresAcoustics
{
    // Sound bending round an edge (a doorway's side, a window's frame, a wall's corner): the
    // barrier formula of Maekawa as Kurze and Anderson wrote it, D = 5 + 20 lg(x / tanh x) with
    // x = sqrt(2 pi N) and the Fresnel number N = 2 delta / wavelength, delta being how much longer
    // the way round the edge is than the straight line. Capped at 20 dB, as ISO 9613-2 does for one
    // edge. The longer the detour, the more it takes, and more from the highs than the lows: here
    // as the loss at 125 Hz (the gain) and a low-pass taking the rest of the loss at 2 kHz.
    internal static class Diffraction
    {
        private const float Step = .05f, Max = 50f, Cap = 20f, Sound = 343.4f;
        private static readonly float[] Gains, MidEnergies, TopEnergies;

        static Diffraction()
        {
            int n = (int)(Max / Step) + 1;
            Gains = new float[n];
            MidEnergies = new float[n];
            TopEnergies = new float[n];
            for (int i = 0; i < n; i++)
            {
                float delta = i * Step;
                float low = Loss(delta, 125f);
                Gains[i] = Mathf.Pow(10f, -low / 20f);
                // Store the physically calculated high-band ENERGY, not a
                // cutoff fitted to an unrelated one-pole response.
                MidEnergies[i] = Mathf.Pow(10f, -Loss(delta, 2000f) / 10f);
                TopEnergies[i] = Mathf.Pow(10f, -Loss(delta, 16000f) / 10f);
            }
        }

        internal static float Loss(float delta, float f)
        {
            float n = 2f * delta * f / Sound;
            if (n <= 1e-6f) return 5f;
            float x = Mathf.Sqrt(2f * Mathf.PI * n);
            float t = (float)System.Math.Tanh(x);
            return Mathf.Min(Cap, 5f + 20f * Mathf.Log10(x / t));
        }

        // Something in the way that sound can go over and round both sides of (a rock, furniture, a
        // trunk): the three ways added by energy, as ISO 9613-2 does for a barrier of limited width
        // (over the top and round each vertical edge). Each way by the formula above, from the thing's
        // box. A thin trunk barely matters (all three ways are short), a boulder does.
        internal static bool RoundObstacle(Bounds b, Vector3 listener, Vector3 sound, out float gain, out Tone cutoff)
        {
            gain = 1f; cutoff = 22000f;
            if (b.Contains(listener) || b.Contains(sound)) return false;
            Vector3 d = sound - listener;
            float len2 = d.sqrMagnitude;
            if (len2 < 1e-4f) return false;
            Vector3 p = listener + d * Mathf.Clamp01(Vector3.Dot(b.center - listener, d) / len2);
            Vector3 perp = Vector3.Cross(Vector3.up, d);
            perp = perp.sqrMagnitude > 1e-6f ? perp.normalized : Vector3.right;
            float w = Mathf.Abs(b.extents.x * perp.x) + Mathf.Abs(b.extents.z * perp.z);
            float off = Vector3.Dot(b.center - p, perp);
            float direct = Mathf.Sqrt(len2);
            float low = 0f, mid = 0f, top = 0f;
            for (int k = 0; k < 3; k++)
            {
                Vector3 e = k == 0 ? new Vector3(p.x, Mathf.Max(p.y, b.max.y), p.z) : p + perp * (k == 1 ? off + w : off - w);
                float delta = Mathf.Max(0f, (e - listener).magnitude + (sound - e).magnitude - direct);
                low += Mathf.Pow(10f, -Loss(delta, 125f) / 10f);
                mid += Mathf.Pow(10f, -Loss(delta, 2000f) / 10f);
                top += Mathf.Pow(10f, -Loss(delta, 16000f) / 10f);
            }
            // Three distinct paths can sum above unity. Do not cap
            // 125-Hz and 2-kHz energies separately: that alters the
            // spectral ratio. Decode applies one common energy scale.
            SpectralPaths.Decode(low, mid, top, out gain, out cutoff);
            return true;
        }

        // Through an opening (a door, a window) seen from the listener: a disc round its middle, facing
        // you, as wide as the opening looks (Portals). Sound bends round its nearest edge, not round
        // its middle. If the straight line from you to the sound passes through it, the sound isn't
        // in the edge's shadow and loses only what Kurze and Anderson give for the lit side: from
        // 5 dB right at the edge to nothing from N = 0.2 on (N from how far the line clears it).
        internal static void Opening(Vector3 listener, Vector3 middle, Vector3 facing, float radius, Vector3 sound, out float gain, out Tone cutoff)
        {
            Vector3 d = sound - listener;
            float along = Vector3.Dot(d, facing), at = Vector3.Dot(middle - listener, facing);
            Vector3 q = along > 1e-4f ? listener + d * Mathf.Clamp01(at / along) : sound;
            Vector3 off = Vector3.ProjectOnPlane(q - middle, facing);
            float o = off.magnitude;
            Vector3 side = o > 1e-4f ? off / o : Vector3.ProjectOnPlane(Vector3.up, facing);
            if (side.sqrMagnitude < .25f) side = Vector3.Cross(facing, Vector3.right);
            side.Normalize();
            Vector3 edge = middle + side * radius;
            float delta = Mathf.Max(0f, (edge - listener).magnitude + (sound - edge).magnitude - d.magnitude);
            bool lit = along > 1e-4f && at < along && o <= radius;
            float low = lit ? Lit(delta, 125f) : Loss(delta, 125f);
            float mid = lit ? Lit(delta, 2000f) : Loss(delta, 2000f);
            float top = lit ? Lit(delta, 16000f) : Loss(delta, 16000f);
            SpectralPaths.Decode(Mathf.Pow(10f, -low / 10f),
                                 Mathf.Pow(10f, -mid / 10f),
                                 Mathf.Pow(10f, -top / 10f), out gain, out cutoff);
        }

        // Kurze and Anderson on the lit side of an edge (a negative Fresnel number, as |N| here).
        private static float Lit(float delta, float f)
        {
            float n = 2f * delta * f / Sound;
            if (n >= .2f) return 0f;
            if (n <= 1e-6f) return 5f;
            float x = Mathf.Sqrt(2f * Mathf.PI * n);
            return Mathf.Max(0f, 5f + 20f * Mathf.Log10(x / Mathf.Tan(x)));
        }

        // Illuminated side of a measured edge. The same diffraction
        // formula used by Opening approaches 5 dB at the geometrical
        // shadow boundary, falling continuously to 0 dB as clearance
        // grows. This complements Round() on the shadowed side; no
        // arbitrary binary blocked/clear crossfade is involved.
        internal static void LitEdge(float detour, out float gain, out Tone cutoff)
        {
            float low = Lit(detour, 125f);
            float high = Lit(detour, 2000f);
            float top = Lit(detour, 16000f);
            SpectralPaths.Decode(Mathf.Pow(10f, -low / 10f),
                                 Mathf.Pow(10f, -high / 10f),
                                 Mathf.Pow(10f, -top / 10f), out gain, out cutoff);
        }

        // The detour round an edge that loses as much at 125 Hz as "gain" (amplitude). Past the
        // formula's 20 dB cap, as far as it goes.
        internal static float DetourFor(float gain)
        {
            // Gains are monotonically non-increasing: increasing the
            // detour cannot improve transmission. Find the first table
            // entry at or below the requested gain without walking every
            // sample (up to 1001 comparisons per new wall probe).
            // The comparison and returned table index match the former
            // forward scan, including its behavior for NaN.
            int low = 0, high = Gains.Length;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (Gains[mid] <= gain) high = mid;
                else low = mid + 1;
            }
            return low < Gains.Length ? low * Step : Max;
        }

        // Shadow-side diffraction evaluated from a geometric detour, independent
        // of any discrete blocked/clear state or a raycast result.
        internal static void RoundDetour(float delta, out float gain, out Tone cutoff)
        {
            float x = Mathf.Clamp(delta, 0f, Max) / Step;
            int i = Mathf.Min((int)x, Gains.Length - 2);
            float t = x - i;
            gain = Mathf.Lerp(Gains[i], Gains[i + 1], t);
            float high = Mathf.Lerp(MidEnergies[i], MidEnergies[i + 1], t);
            float top = Mathf.Lerp(TopEnergies[i], TopEnergies[i + 1], t);
            SpectralPaths.Decode(gain * gain, high, top, out gain, out cutoff);
        }

        // Existing API retained for routed geometry checks.
        internal static void Round(Vector3 listener, Vector3 edge, Vector3 sound, out float gain, out Tone cutoff)
        {
            float delta = (edge - listener).magnitude + (sound - edge).magnitude - (sound - listener).magnitude;
            RoundDetour(delta, out gain, out cutoff);
        }
    }
}
