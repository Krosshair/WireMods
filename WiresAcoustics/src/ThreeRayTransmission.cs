namespace WiresAcoustics
{
    // Small finite-aperture quadrature for the three existing, spatially
    // offset direct rays. They are alternative regions, not THREE
    // simultaneous full-strength sound paths. We average spectral ENERGY.
    // Center 1/2, lateral 1/4, upper 1/4. No extra raycasts or frame hooks.
    internal static class ThreeRayTransmission
    {
        // A spatially extended sound can expose a visible face while its
        // authored pivot sits behind geometry. Both areas contribute.


        // Indirect routes carry only the obstructed fraction of a
        // partially visible emitter. Scale AMPLITUDE by sqrt(coverage)
        // so its acoustic ENERGY is proportional to hidden area.
        internal static float IndirectAmplitude(float coverage) =>
            UnityEngine.Mathf.Sqrt(UnityEngine.Mathf.Clamp01(coverage));

        internal static void Combine(
            float g0, Tone c0, float g1, Tone c1, float g2, Tone c2,
            bool hit0, bool hit1, bool hit2,
            out float gain, out Tone cutoff, out float coverage)
        {
            const float center = .5f, other = .25f;
            float dc = center * g0 * g0 +
                       other * g1 * g1 + other * g2 * g2;
            float high = center * SpectralPaths.HighEnergy(g0, c0) +
                         other * SpectralPaths.HighEnergy(g1, c1) +
                         other * SpectralPaths.HighEnergy(g2, c2);
            float top = center * SpectralPaths.TopEnergy(g0, c0) +
                        other * SpectralPaths.TopEnergy(g1, c1) +
                        other * SpectralPaths.TopEnergy(g2, c2);
            SpectralPaths.Decode(dc, high, top, out gain, out cutoff);
            coverage = (hit0 ? center : 0f) +
                       (hit1 ? other : 0f) + (hit2 ? other : 0f);
        }
    }
}
