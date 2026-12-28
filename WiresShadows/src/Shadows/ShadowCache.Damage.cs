using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // A dirty face has either an exact conservative world-space region or
        // an unknown/full extent. Union multiple edits before drawing. Once
        // full, a later bounded notification cannot narrow it.
        private static void QueueFullFaces(Tracked t, int mask)
        {
            t.BoundedFaces &= ~mask;
            t.DirtyFaces |= mask;
        }

        private static void ClearDirtyFaces(Tracked t)
        {
            t.DirtyFaces = t.BoundedFaces = 0;
        }

        private static void QueueBoundedFaces(Tracked t, int mask, Bounds box)
        {
            if (t.FaceDamage == null) t.FaceDamage = new Bounds[6];
            for (int face = 0; face < 6; face++)
            {
                int bit = 1 << face;
                if ((mask & bit) == 0) continue;
                if ((t.DirtyFaces & bit) == 0)
                {
                    t.FaceDamage[face] = box;
                    t.BoundedFaces |= bit;
                }
                else if ((t.BoundedFaces & bit) != 0)
                    t.FaceDamage[face].Encapsulate(box);
            }
            t.DirtyFaces |= mask;
        }

        private static Matrix4x4 FaceVp(Tracked t, int face, float range) => Matrix4x4.Scale(new Vector3(-1f, -1f, 1f)) *
            Matrix4x4.Perspective(90f, 1f, .05f, range) * FaceViewBasis[face] * Matrix4x4.Translate(-t.Center);

        private Rect? CachedDamageRegion(Tracked t, int tier, int face, float range)
        {
            if (t.Dirty || !t.ListsReady || t.RenderCube >= 0 ||
                (t.BoundedFaces & (1 << face)) == 0 ||
                !t.NativeCacheRange.Equals(range)) return null;
            int size = TierRes(tier);
            Matrix4x4 vp = FaceVp(t, face, range);
            RectInt rect = ScreenRect(vp, vp.GetColumn(0), vp.GetColumn(1), vp.GetColumn(2), t.FaceDamage[face], size);
            return PartialFaceRegion(MirrorFaceRegion(rect, size), size);
        }

        private static readonly List<Renderer> s_damageRenderers = new List<Renderer>(16);
        private static readonly List<Material> s_damageMaterials = new List<Material>(4);
        private static readonly List<Collider> s_damageColliders = new List<Collider>(16);
        private static readonly Dictionary<Piece, Bounds> s_removedBounds = new Dictionary<Piece, Bounds>();
        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        private static Vector3 AbsTransformExtents(Matrix4x4 m, Vector3 e) => new Vector3(
            Mathf.Abs(m.m00)*e.x + Mathf.Abs(m.m01)*e.y + Mathf.Abs(m.m02)*e.z,
            Mathf.Abs(m.m10)*e.x + Mathf.Abs(m.m11)*e.y + Mathf.Abs(m.m12)*e.z,
            Mathf.Abs(m.m20)*e.x + Mathf.Abs(m.m21)*e.y + Mathf.Abs(m.m22)*e.z);

        internal static bool TryBoundMesh(Matrix4x4 o2w, Matrix4x4 w2o, Bounds local,
            float ripple, out Bounds world)
        {
            world = default;
            Vector3 c = o2w.MultiplyPoint3x4(local.center);
            Vector3 ext = AbsTransformExtents(o2w, local.extents);
            if (ripple > 0f)
                ext += AbsTransformExtents(o2w, AbsTransformExtents(w2o, Vector3.one * ripple));
            if (!Finite(c.x) || !Finite(c.y) || !Finite(c.z) ||
                !Finite(ext.x) || !Finite(ext.y) || !Finite(ext.z) || !Finite(ripple)) return false;
            world = new Bounds(c, ext * 2f);
            // Margin is in world units, including large-coordinate rounding.
            world.Expand(0.10f + Mathf.Max(Mathf.Abs(c.x), Mathf.Max(Mathf.Abs(c.y), Mathf.Abs(c.z))) * 0.000002f);
            return true;
        }

        // Bound flat fixed meshes and the actual instanced Piece/Rock ripple
        // geometry. Unverified displacement and animated geometry remain full.
        private static bool BoundedPiece(Piece piece, out Bounds box, bool tinted = false)
        {
            box = default;
            if (piece == null || piece.GetComponent<Rigidbody>() != null ||
                piece.GetComponent<ItemDrop>() != null || piece.GetComponent<Feast>() != null ||
                piece.GetComponentInChildren<Door>(true) != null ||
                piece.GetComponentInChildren<Animator>(true) != null) return false;
            bool any = false;
            piece.GetComponentsInChildren(true, s_damageRenderers);
            try
            {
                foreach (Renderer r in s_damageRenderers)
                {
                    if (r == null || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                    if (!(r is MeshRenderer) || r.isPartOfStaticBatch || r.HasPropertyBlock() && !tinted ||
                        !r.TryGetComponent(out MeshFilter mf) || mf.sharedMesh == null || IsClothRenderer(r)) return false;
                    if (!TryBoundMesh(r.localToWorldMatrix, default, mf.sharedMesh.bounds, 0f, out Bounds world))
                        return false;
                    r.GetSharedMaterials(s_damageMaterials);
                    for (int sub = 0; sub < s_damageMaterials.Count; sub++)
                    {
                        Material m = s_damageMaterials[sub];
                        if (m == null || RippleWay(m, out _) == null) continue;
                        // the looks a piece isn't showing (worn, broken) are in no batch
                        if (!Instancing.TryBoundRippledFacePart(r, sub, out Bounds displaced) &&
                            !TryBoundWavyPart(r, m, out displaced)) return false;
                        world.Encapsulate(displaced);
                    }
                    if (any) box.Encapsulate(world); else { box = world; any = true; }
                }
                // Its colliders too: they may reach beyond a renderer. Bounded by their
                // source meshes even when disabled on removal.
                piece.GetComponentsInChildren(true, s_damageColliders);
                foreach (Collider collider in s_damageColliders)
                {
                    Bounds local;
                    if (collider is BoxCollider bc) local = new Bounds(bc.center, bc.size);
                    else if (collider is MeshCollider mc && mc.sharedMesh != null) local = mc.sharedMesh.bounds;
                    else continue;
                    if (!TryBoundMesh(collider.transform.localToWorldMatrix, default, local, 0f, out Bounds world))
                        return false;
                    if (any) box.Encapsulate(world); else { box = world; any = true; }
                }
                return any;
            }
            finally { s_damageRenderers.Clear(); s_damageMaterials.Clear(); s_damageColliders.Clear(); }
        }
        // Any piece about to be broken or removed, whoever does it. The hammer's highlight only tints it.
        // A part drawn by itself, with room for how far its surface moves. Not for the ground: how high
        // the card pushes it isn't in its box.
        private static bool TryBoundWavyPart(Renderer r, Material wavy, out Bounds box)
        {
            box = default;
            return !Tessellated(wavy) && wavy.HasProperty(RippleDistanceId) && !r.isPartOfStaticBatch &&
                RendererFilter(r) is MeshFilter filter && filter.sharedMesh != null &&
                TryBoundMesh(r.localToWorldMatrix, r.worldToLocalMatrix, filter.sharedMesh.bounds,
                    Mathf.Abs(wavy.GetFloat(RippleDistanceId)), out box);
        }
        internal static void RecordPieceRemoval(Piece piece)
        {
            if (Instance == null || !Instance._active || piece == null) return;
            if (BoundedPiece(piece, out Bounds box, true)) s_removedBounds[piece] = box;
            else s_removedBounds.Remove(piece);
        }

        private static bool TakeBoundedChange(Object who, out Bounds box)
        {
            box = default;
            // A look change: every part of the piece, shown or not. The highlight's property block
            // only tints, so it doesn't widen what has to be redrawn.
            if (s_change == ChangeKind.Swapped)
                return who is Component part && BoundedPiece(part.transform.root.GetComponent<Piece>(), out box, true);
            if (!(who is Piece piece)) return false;
            if (s_change == ChangeKind.Broken)
            {
                if (!s_removedBounds.TryGetValue(piece, out box)) return false;
                s_removedBounds.Remove(piece);
                return true;
            }
            return s_change == ChangeKind.Placed && BoundedPiece(piece, out box);
        }
    }
}
