using System;
using UnityEngine;

namespace WiresShadows
{
    // What several parts work out from a camera, worked out once for each place it looks from: kept until
    // its matrices change.
    internal static class View
    {
        private static Matrix4x4 s_view, s_projection, s_inverse;
        private static readonly Plane[] s_planes = new Plane[6];
        private static bool s_havePlanes, s_haveInverse;

        private static void Look(Camera camera)
        {
            Matrix4x4 view = camera.worldToCameraMatrix, projection = camera.projectionMatrix;
            if (view.Equals(s_view) && projection.Equals(s_projection)) return;
            s_view = view;
            s_projection = projection;
            s_havePlanes = s_haveInverse = false;
        }

        // the same six GeometryUtility.CalculateFrustumPlanes(camera) gives
        internal static void Planes(Camera camera, Plane[] into)
        {
            Look(camera);
            if (!s_havePlanes)
            {
                GeometryUtility.CalculateFrustumPlanes(s_projection * s_view, s_planes);
                s_havePlanes = true;
            }
            Array.Copy(s_planes, into, 6);
        }

        // from the depth texture's clip space back to the world
        internal static Matrix4x4 InverseViewProjection(Camera camera)
        {
            Look(camera);
            if (!s_haveInverse)
            {
                s_inverse = (GL.GetGPUProjectionMatrix(s_projection, false) * s_view).inverse;
                s_haveInverse = true;
            }
            return s_inverse;
        }
    }
}
