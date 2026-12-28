using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // ---- Doors, gates, hatches, drawbridges ----
    // Batched like any still piece. Valheim swings one with its Animator (the parts' transforms), so while
    // a door swings its parts' matrices are read again each frame; a door at rest costs nothing.
    // The cached light maps are unchanged: a door is never in their batches (Face off), the moving maps
    // draw it while it swings (ShadowCache.DoorMoved) and the cached maps draw it directly after.
    internal static partial class Instancing
    {
        private static readonly List<Owned> s_swinging = new List<Owned>();
        private static readonly List<Door> s_doorFound = new List<Door>(4);
        private static readonly List<Animator> s_animFound = new List<Animator>(4);
        private static readonly Dictionary<int, bool> s_doorType = new Dictionary<int, bool>();

        private static bool IsDoorType(Piece p, int type)
        {
            if (!s_doorType.TryGetValue(type, out bool door)) s_doorType[type] = door = p.GetComponentInChildren<Door>(true) != null;
            return door;
        }

        // An Animator that isn't a door's (a ladder, a turret, a loom): those parts still move some other way.
        private static bool AnimatorBesidesDoors(Piece p)
        {
            p.GetComponentsInChildren(true, s_animFound);
            if (s_animFound.Count == 0) return false;
            p.GetComponentsInChildren(true, s_doorFound);
            bool other = false;
            foreach (Animator a in s_animFound)
            {
                bool ofDoor = false;
                foreach (Door d in s_doorFound)
                    if (d.GetComponentInChildren<Animator>(true) == a) { ofDoor = true; break; }
                if (!ofDoor) { other = true; break; }
            }
            s_animFound.Clear(); s_doorFound.Clear();
            return other;
        }

        // The parts under each door's Animator are the ones that move.
        private static Owned RegisterDoor(Piece p, int type)
        {
            Owned o = Register(p, type, true, PieceKey(p), false);
            if (o == null) return null;
            p.GetComponentsInChildren(true, s_doorFound);
            foreach (Door d in s_doorFound)
            {
                Animator a = d.GetComponentInChildren<Animator>(true);
                if (a == null) continue;
                o.Animators.Add(a);
                foreach (Inst i in o.Insts)
                    if (i.R != null && i.R.transform.IsChildOf(a.transform) && !o.Moving.Contains(i)) o.Moving.Add(i);
            }
            s_doorFound.Clear();
            if (o.Moving.Count > 0) Swings(o);
            return o;
        }

        // Follow it from now on until it has settled. The Animator starts its transition at the next
        // physics step (the doors are AnimatePhysics), so it's followed for two steps whatever it reports.
        private static void Swings(Owned o)
        {
            o.Until = Time.time + 2f * Time.fixedDeltaTime;
            if (o.Following) return;
            o.Following = true;
            s_swinging.Add(o);
        }

        // Door.SetState changed its Animator's state (Hooks.DoorState).
        internal static void DoorMoved(Door door)
        {
            if (!s_active) return;
            Piece p = door.GetComponentInParent<Piece>();
            if (p != null && s_byPiece.TryGetValue(p, out Owned o) && o.Moving.Count > 0) Swings(o);
        }

        private static void StopFollowing(Owned o)
        {
            if (!o.Following) return;
            o.Following = false;
            s_swinging.Remove(o);
        }

        private static void DoorsFollow()
        {
            for (int n = s_swinging.Count - 1; n >= 0; n--)
            {
                Owned o = s_swinging[n];
                bool moved = false;
                foreach (Inst i in o.Moving) if (MoveInst(i)) moved = true;
                if (moved || Time.time < o.Until) continue;
                bool animating = false;
                foreach (Animator a in o.Animators)
                    if (a != null && a.isActiveAndEnabled && a.runtimeAnimatorController != null &&
                        (a.IsInTransition(0) || a.GetCurrentAnimatorStateInfo(0).normalizedTime < 1f)) { animating = true; break; }
                if (!animating) { o.Following = false; s_swinging.RemoveAt(n); }
            }
        }

        // Its renderer's matrix and box into the slot, when they differ from what's there.
        // number by number: Matrix4x4.Equals builds eight columns to find the same
        private static bool Same(in Matrix4x4 a, in Matrix4x4 b) =>
            a.m03 == b.m03 && a.m13 == b.m13 && a.m23 == b.m23 &&
            a.m00 == b.m00 && a.m01 == b.m01 && a.m02 == b.m02 &&
            a.m10 == b.m10 && a.m11 == b.m11 && a.m12 == b.m12 &&
            a.m20 == b.m20 && a.m21 == b.m21 && a.m22 == b.m22 &&
            a.m30 == b.m30 && a.m31 == b.m31 && a.m32 == b.m32 && a.m33 == b.m33;

        private static bool MoveInst(Inst i)
        {
            Renderer r = i.R;
            if (r == null) return false;
            Matrix4x4 m = r.localToWorldMatrix;
            int slot = i.Slot;
            if (Same(in s_inst[slot].O2W, in m)) return false; // most of those watched haven't moved
            var gi = new GpuInst { O2W = m, W2O = r.worldToLocalMatrix };
            gi.W2O.m33 = m.determinant < 0f ? -1f : 1f;
            s_inst[slot] = gi; s_matrixDirty.Add(slot);
            Bounds box = r.bounds;
            if (!box.Equals(i.Box))
            {
                Bounds from = i.Box;
                i.Box = box; NearMoved(i, from);
                s_items[slot].Center = box.center; s_items[slot].Extents = box.extents;
                Touch(slot);
                GrowBounds(i.B.G, box);
            }
            s_cull = true;
            return true;
        }
    }
}
