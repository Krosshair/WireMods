using UnityEngine;

namespace WiresAcoustics
{
    // Volumetric sampled occlusion using actual cached owner geometry.
    // Known emitted areas use their rotated/scaled local box, regardless of
    // playback duration; positioned events stay points, not whole objects.
    // Unknown sounds are points by default, with an explicit optional sphere.
    // This reuses Area's cached collider bounds and the existing ray count;
    // no new game-frame work, scans, or physics casts.
    internal static class SourceVolume
    {
        internal const int MaxSamples = 32;

        internal struct Projection
        {
            internal Vector3 Center, Right, Up, Forward;
            internal float X, Y, Depth;
            internal float Radius;
            internal bool Box;
            internal Vector3 AxisX, AxisY, AxisZ; // world-space box half-axes
        }

        private static float Halton(int index, int basis)
        {
            float result = 0f, fraction = 1f;
            while (index > 0)
            {
                fraction /= basis;
                result += fraction * (index % basis);
                index /= basis;
            }
            return result;
        }

        internal struct Sample
        {
            internal float X, Y, Z, Radius, Horizontal, Cos, Sin;
        }
        private static readonly Sample[] Samples = MakeSamples();
        private static Sample[] MakeSamples()
        {
            var samples = new Sample[MaxSamples];
            for (int i = 1; i <= samples.Length; i++)
            {
                float a = Halton(i, 2), b = Halton(i, 3), c = Halton(i, 5);
                float phi = 2f * Mathf.PI * a, z = 2f * b - 1f;
                samples[i - 1] = new Sample { X = 2f * a - 1f, Y = z, Z = 2f * c - 1f,
                    Radius = Mathf.Pow(c, 1f / 3f), Horizontal = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z)),
                    Cos = Mathf.Cos(phi), Sin = Mathf.Sin(phi) };
            }
            return samples;
        }

        internal static Projection Project(AcousticFilter f,
            Vector3 listener, Vector3 source)
        {
            Vector3 forward = source - listener;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            if (right.sqrMagnitude < 1e-8f)
                right = Vector3.Cross(Vector3.right, forward);
            right.Normalize();
            Vector3 up = Vector3.Cross(forward, right).normalized;
            forward.Normalize();

            Extent(f, source, out Vector3 center, out float radius, out bool knownBox,
                out Vector3 boxX, out Vector3 boxY, out Vector3 boxZ);
            Projection p;
            p.Center = center;
            p.Right = right; p.Up = up; p.Forward = forward;
            p.Radius = radius;
            p.X = p.Y = p.Depth = p.Radius;
            p.Box = knownBox;
            p.AxisX = boxX; p.AxisY = boxY; p.AxisZ = boxZ;
            return p;
        }

        internal static void CenterRadius(AcousticFilter f, Vector3 source,
            out Vector3 center, out float radius)
        {
            Extent(f, source, out center, out radius, out _, out _, out _, out _);
        }

        private static void Extent(AcousticFilter f, Vector3 source, out Vector3 center,
            out float radius, out bool knownBox, out Vector3 boxX, out Vector3 boxY, out Vector3 boxZ)
        {
            // No owner: a point, not an invented 30cm sphere. A user
            // can explicitly opt into a finite volume for otherwise unknown
            // sources via the optional radius tuning setting. Known localized
            // events remain true points regardless of that global preference.
            radius = f != null && f.LocalizedEvent ? 0f :
                Plugin.SourceSphereRadius != null
                    ? Plugin.SourceSphereRadius.Value : 0f;
            center = source;
            boxX = Vector3.zero; boxY = Vector3.zero; boxZ = Vector3.zero;
            knownBox = false;

            // Whether a sound loops says nothing about its physical extent.
            // A known distributed source uses its real owner box for loops
            // AND one-shots; a known localized event uses its event origin.
            if (f != null && !f.LocalizedEvent && f.AreaKnown &&
                f.ShapeRoot != null && f.ShapeHalf.sqrMagnitude > 1e-4f)
            {
                Vector3 h = f.ShapeHalf;
                Transform root = f.ShapeRoot;
                boxX = root.TransformVector(new Vector3(h.x, 0f, 0f));
                boxY = root.TransformVector(new Vector3(0f, h.y, 0f));
                boxZ = root.TransformVector(new Vector3(0f, 0f, h.z));
                radius = Mathf.Sqrt(boxX.sqrMagnitude +
                                    boxY.sqrMagnitude + boxZ.sqrMagnitude);
                center = root.TransformPoint(f.ShapeCenter);
                knownBox = true;
            }

            radius = Mathf.Max(.01f, radius);
        }
        internal static int Count(AcousticFilter f, Vector3 listener,
            Vector3 source, int maxSamples, out Projection p)
        {
            p = default;
            if (maxSamples <= 0) return 0;
            // A point source has no extra samples; its projection is never
            // consumed by the ray builder. Avoid constructing a basis for it.
            bool localized = f != null && f.LocalizedEvent;
            if (localized) return 0;
            float radius = Plugin.SourceSphereRadius != null ? Plugin.SourceSphereRadius.Value : 0f;
            if (radius <= .010001f && !(f != null && f.AreaKnown &&
                f.ShapeRoot != null && f.ShapeHalf.sqrMagnitude > 1e-4f)) return 0;
            p = Project(f, listener, source);
            // A sound authored at an object's pivot need not be near the
            // actual emitting shape. Budget rays by the measured geometry,
            // not the (possibly hidden or offset) arbitrary spawn point.
            float dist = (p.Center - listener).magnitude;
            if (dist < .15f) return 0;
            // No emitter volume means the existing three direct rays are
            // sufficient; never spend 4-32 more rays on a fabricated sphere.
            // The 1cm numerical radius in Project protects the analytic
            // screen-coverage solver, but is not treated as source extent.
            if (!p.Box && p.Radius <= .010001f) return 0;
            float angularRadius = p.Radius / dist;
            // Preserve the same angular-size ray-budget heuristic as the
            // previous version; shape-aware samples do not cost more rays.
            int n = angularRadius > .35f ? 32 :
                    angularRadius > .16f ? 16 :
                    angularRadius > .045f ? 8 : 4;
            return Mathf.Min(n, Mathf.Min(MaxSamples, maxSamples));
        }

        internal static Vector3 Point(in Projection p, Vector3 source,
            int index, int count)
        {
            return Point(in p, Samples[index]);
        }

        // Exact world-sample identity, independent of the source's owner.
        // Box sampling does not consume Radius or the directional basis.
        internal static (Vector3 Eye, Vector3 Center, Vector3 X, Vector3 Y, Vector3 Z, float Radius, int Count)
            Key(Vector3 eye, in Projection p, int count) =>
            (eye, p.Center, p.Box ? p.AxisX : p.Right, p.Box ? p.AxisY : p.Up,
             p.Box ? p.AxisZ : p.Forward, p.Box ? 0f : p.Radius, count);

        internal static Sample SampleAt(int index) => Samples[index];

        internal static Vector3 Point(in Projection p, Sample sample)
        {
            if (p.Box)
            {
                // Halton lattice inside the cached oriented volume.
                // The three transformed half-axes already include scale.
                return p.Center + p.AxisX * sample.X + p.AxisY * sample.Y + p.AxisZ * sample.Z;
            }
            float r = p.Radius * sample.Radius;
            float radial = r * sample.Horizontal;
            return p.Center + p.Right * (radial * sample.Cos) +
                   p.Up * (radial * sample.Sin) +
                   p.Forward * (r * sample.Y);
        }
    }
}
