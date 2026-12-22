using UnityEngine;

namespace WiresAcoustics
{
    // Distributed exterior sound is an INCIDENT FIELD, not a ring of
    // invented sources around the player. The existing 64-direction
    // room survey already measures how exterior sound reaches the listener:
    // through an opening (unity) or through the actual first boundary
    // material (Steam Audio material transmission).
    //
    // Integrate received LOW and HIGH energy over solid angle. This is
    // the correct compact representation of a dense spatially extended
    // source when playback must stay ONE unspatialized Valheim ambient loop.
    // The transfer below itself has no rain-specific rules.
    internal static class EnvironmentalField
    {
        internal static bool Ready { get; private set; }
        internal static float Gain { get; private set; } = 1f;
        internal static Tone Cutoff { get; private set; } = new Tone(22000f, 1f);

        // A uniform Fibonacci sphere already built by Room is a solid-angle
        // quadrature. Exterior impact surfaces are in the outdoor region;
        // the relevant hemisphere is the horizon and above, with a modest
        // lower sightline to include ground visible through elevated arches.
        // The outdoor reference uses the same extended angular domain
        // as the received field, NOT only the upper hemisphere. Otherwise
        // 48 incident directions are divided by 32 and outdoor gain clips
        // prematurely. An isolated gap contributes just its solid angle.
        internal static float AngularWeight(float directionY) =>
            directionY >= -.5f ? 1f : 0f;

        // An actual cached wall's source-to-receiver material spectrum:
        // use the same Occlusion.Wall and SpectralPaths coefficients as
        // sound effects. No new physics and no artificial weather bass bed.
        internal static void Transfer(Solids.Info material,
            out float gain, out Tone cutoff)
        {
            if (material == null)
            {
                gain = 0f;
                cutoff = 500f;
                return;
            }
            if (material.Ground)
            {
                // Ground immediately below a cellar is not automatically
                // a rain-emitting EXTERIOR surface. It is a boundary.
                gain = 0f;
                cutoff = 500f;
                return;
            }
            Occlusion.Block block = Occlusion.Block.Clear;
            if (material.Wall)
            {
                block.Walls = 1;
                block.Through = material.First;
                block.ThroughHigh = SpectralPaths.Response(material.Cut.Cut);
                block.ThroughTop = material.Cut.Top;
            }
            else
                block.Soft = material.Weight;
            Occlusion.Wall(block, out gain, out cutoff);
        }

        internal static float Normalize(float received, float reference) =>
            reference > 1e-6f ?
                Mathf.Clamp01(Mathf.Max(0f, received) / reference) : 0f;

        // Called ONCE after each existing Room.Measure. Each direction
        // has already consumed its 3 physics rays, cached material and
        // seam/portal classification. No extra RaycastCommands, heightmap
        // calls, audio sources, native arrays or frame hooks.
        internal static void Measure(Vector3[] directions,
            RaycastHit[] picked, bool[] hit)
        {
            float low = 0f, high = 0f, top = 0f, reference = 0f;
            // Incoming energy and the fully open outdoor reference
            // must have identical integration weights.
            for (int i = 0; i < directions.Length; i++)
                reference += AngularWeight(directions[i].y);

            for (int i = 0; i < directions.Length; i++)
            {
                float w = AngularWeight(directions[i].y);
                if (w <= 0f) continue;
                bool open = Room.Out(i);
                float gain;
                Tone cutoff;
                if (open)
                {
                    // A ray through a real arch, window or exterior region
                    // carries the field at its full direct transfer. Its
                    // actual angular share supplies the emitting AREA:
                    // a tiny hole never gets the level of a broad courtyard.
                    gain = 1f;
                    cutoff = 22000f;
                }
                else
                {
                    // A one-ray seam is classified by the adjacent real
                    // boundary, not by distant terrain behind the gap.
                    int boundary = Room.AcousticBoundary(i);
                    Solids.Info material = boundary >= 0 &&
                        boundary < picked.Length ?
                        Solids.Of(picked[boundary]) : null;
                    Transfer(material, out gain, out cutoff);
                }
                float energy = w * gain * gain;
                low += energy;
                high += w * SpectralPaths.HighEnergy(gain, cutoff);
                top += w * SpectralPaths.TopEnergy(gain, cutoff);
            }

            // The same low/high energy fit used by normal WA multipath
            // SFX. Material and aperture contributions share one filter.
            SpectralPaths.Decode(Normalize(low, reference),
                Normalize(high, reference), Normalize(top, reference), out float outputGain,
                out Tone outputCutoff);
            Gain = outputGain;
            Cutoff = outputCutoff;
            Ready = true;
        }

        internal static void Reset()
        {
            Ready = false;
            Gain = 1f;
            Cutoff = 22000f;
        }
    }
}
