using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace ValheimWirePatches
{
    // While a piece is held, Player.FindClosestSnapPoints gathers the snap points of every piece within
    // 10 m, every frame, though a snap reaches 0.5 m. A piece farther off than the held piece's reach,
    // the snap's reach and its own reach together has nothing to snap to, and isn't gathered.
    internal static class SnapSearch
    {
        // How far a piece's snap points are from its origin, worked out again when its children change
        // (other mods add snap points as children)
        private sealed class Known
        {
            internal Piece Piece;
            internal int Children;
            internal float Reach;
        }

        private static readonly ConditionalWeakTable<Collider, Known> Colliders = new ConditionalWeakTable<Collider, Known>();
        private static readonly Collider[] Found = new Collider[2000]; // as many as Valheim's search takes
        private static int s_mask;
        private static List<Transform> s_held; // the held piece's snap points, while its search runs
        private static float s_snap;

        [HarmonyPatch(typeof(Player), "FindClosestSnapPoints")]
        private static class Searching
        {
            private static void Prefix(float maxSnapDistance, List<Transform> ___m_tempSnapPoints1)
            {
                if (!Plugin.SnapSearch.Value) return;
                s_held = ___m_tempSnapPoints1;
                s_snap = maxSnapDistance;
            }

            private static void Finalizer() => s_held = null;
        }

        [HarmonyPatch(typeof(Piece), nameof(Piece.GetSnapPoints), typeof(Vector3), typeof(float), typeof(List<Transform>), typeof(List<Piece>))]
        private static class Gathering
        {
            private static bool Prefix(Vector3 point, float radius, List<Transform> points, List<Piece> pieces)
            {
                if (s_held == null) return true;
                float held = 0f;
                foreach (Transform snap in s_held) held = Mathf.Max(held, Vector3.Distance(snap.position, point));
                // 0.05: how close Valheim counts a piece as already standing where the held one would go
                float near = held + s_snap + 0.05f;

                if (s_mask == 0) s_mask = LayerMask.GetMask("piece", "piece_nonsolid");
                int count = Physics.OverlapSphereNonAlloc(point, radius, Found, s_mask);
                for (int i = 0; i < count; i++)
                {
                    Known known = Colliders.GetOrCreateValue(Found[i]);
                    if (known.Piece == null)
                    {
                        known.Piece = Found[i].GetComponentInParent<Piece>();
                        if (known.Piece == null) continue;
                        known.Children = -1;
                    }
                    Transform at = known.Piece.transform;
                    if (known.Children != at.childCount)
                    {
                        known.Children = at.childCount;
                        known.Reach = Reach(at);
                    }
                    float far = near + known.Reach;
                    if ((at.position - point).sqrMagnitude > far * far) continue;
                    known.Piece.GetSnapPoints(points);
                    pieces.Add(known.Piece);
                }
                return false;
            }
        }

        private static float Reach(Transform piece)
        {
            float reach = 0f;
            for (int i = piece.childCount - 1; i >= 0; i--)
            {
                Transform child = piece.GetChild(i);
                if (child.CompareTag("snappoint")) reach = Mathf.Max(reach, Vector3.Distance(child.position, piece.position));
            }
            return reach;
        }
    }
}
