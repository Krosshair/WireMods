using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimWirePatches
{
    // Valheim's rugs hover: their edges sit a few cm above the point they're placed at. Each is moved
    // down until the edges meet that point, its folds and rumples as they were. Done on the prefab, so
    // every rug placed or loaded from then on lies on the floor. Collision stays.
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    internal static partial class RugFloor
    {
        // just enough above the floor not to flicker against it
        private const float Gap = 0.002f;
        // The bear's corners are this high (its claws and jaw reach lower).
        private const float BearCorners = 0.05f;

        // a part of a rug prefab, where Valheim has it and where it lies on the floor
        private struct Part
        {
            public Transform T;
            public Vector3 Floating, Lowered;
        }

        private static readonly List<Part> s_moved = new List<Part>();
        private static readonly HashSet<GameObject> s_done = new HashSet<GameObject>();
        private static readonly List<MeshRenderer> s_parts = new List<MeshRenderer>();

        private static void Postfix(ZNetScene __instance)
        {
            foreach (GameObject prefab in __instance.m_prefabs)
                if (prefab != null && IsRug(prefab.name) && prefab.GetComponent<Piece>() != null && s_done.Add(prefab))
                {
                    Lower(prefab.transform);
                    prefab.AddComponent<RugBumps>();
                }
            Place(Plugin.RugsOnFloor.Value);
        }

        private static void Place(bool onFloor)
        {
            foreach (Part p in s_moved)
                if (p.T != null)
                    p.T.localPosition = onFloor ? p.Lowered : p.Floating;
        }

        private static bool IsRug(string name) =>
            name.StartsWith("rug_", System.StringComparison.Ordinal) || name.IndexOf("carpet", System.StringComparison.OrdinalIgnoreCase) >= 0;

        // Works out how far a rug's parts have to come down.
        private static void Lower(Transform root)
        {
            s_parts.Clear();
            float low = float.MaxValue;
            foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                Material m = r.sharedMaterial;
                MeshFilter filter = r.GetComponent<MeshFilter>();
                // the hare is drawn with the creatures' shader
                if (r.transform == root || m == null || m.shader == null || m.shader.name != "Custom/Rug" && m.shader.name != "Custom/Creature" ||
                    filter == null || filter.sharedMesh == null) continue;
                s_parts.Add(r);
                Heights(root, r.transform, filter.sharedMesh.bounds, out float bottom, out _);
                low = Mathf.Min(low, bottom);
            }
            if (root.name.StartsWith("rug_bjorn", System.StringComparison.OrdinalIgnoreCase)) low = BearCorners;
            // Rugs are placed by their origin (Piece.m_clipEverything), not by their collider, so the
            // floor is at 0. Ones that reach it already (straw) are left alone.
            float drop = low - Gap;
            if (s_parts.Count > 0 && drop > 0f)
            {
                Vector3 down = root.TransformDirection(Vector3.down) * drop;
                foreach (MeshRenderer r in s_parts)
                {
                    Transform t = r.transform;
                    s_moved.Add(new Part { T = t, Floating = t.localPosition, Lowered = t.localPosition + t.parent.InverseTransformVector(down) });
                }
            }
            s_parts.Clear();
        }

        // how low and high a part's box reaches, seen from the piece
        private static void Heights(Transform root, Transform part, Bounds b, out float low, out float high)
        {
            Matrix4x4 toRoot = root.worldToLocalMatrix * part.localToWorldMatrix;
            low = float.MaxValue;
            high = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                float y = toRoot.MultiplyPoint3x4(corner).y;
                low = Mathf.Min(low, y);
                high = Mathf.Max(high, y);
            }
        }
    }
}
