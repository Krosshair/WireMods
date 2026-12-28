using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // Building pieces unloaded with their zone, a few a round (Streaming). Were each to look for its
    // lights and item stands and go through every light's map by itself, those lights would draw again
    // and again as the rest went. So where the pieces near a light that stays stood is noted as they
    // go, and once the last is gone those lights look at it, one a frame.
    internal sealed partial class ShadowCache
    {
        private struct Staying { internal Vector3 Center; internal float Radius; }
        private static readonly List<Bounds> s_left = new List<Bounds>();
        private static readonly List<Light> s_leftLights = new List<Light>();
        private static readonly List<ItemStand> s_leftStands = new List<ItemStand>();
        private static readonly List<Staying> s_staying = new List<Staying>();
        // How far a kind of piece goes from its own spot, at scale 1
        private static readonly Dictionary<int, float> s_pieceReach = new Dictionary<int, float>();
        private static Piece s_leftLast; // the last one Unity takes away
        private static bool s_leaving;
        private static int s_stayingFrame = -1;
        private static int s_leftRound = 1; // which boxes a light has looked at (Tracked.LeftSeen)

        // The lights whose own object isn't out of range too (it has no mark), before a round takes anything
        internal static void LightsStaying(byte mark)
        {
            s_stayingFrame = Time.frameCount;
            s_staying.Clear();
            ShadowCache cache = Instance;
            if (cache == null) return;
            foreach (Tracked t in cache._slots) if (t != null) Stays(t, t.Center, mark);
            foreach (Tracked t in cache._kept) Stays(t, t.CacheCenter, mark);
        }

        private static void Stays(Tracked t, Vector3 center, int mark)
        {
            if (t.Light == null) return;
            if (mark >= 0)
            {
                ZNetView view = t.Light.GetComponentInParent<ZNetView>();
                ZDO zdo = view != null ? view.GetZDO() : null;
                if (zdo != null && zdo.TempRemoveEarmark != mark) return;
            }
            s_staying.Add(new Staying { Center = center, Radius = Range(t) + 4f });
        }

        internal static void Leaving(List<(Piece Piece, int Type)> pieces)
        {
            if (pieces.Count == 0) return;
            AfterLeaving();
            s_leaving = true;
            s_leftLast = pieces[pieces.Count - 1].Piece;
            ShadowCache cache = Instance;
            if (cache == null) return;
            if (s_stayingFrame != Time.frameCount) // a stray one, without a zone leaving: any light
            {
                s_staying.Clear();
                foreach (Tracked t in cache._slots) if (t != null) Stays(t, t.Center, -1);
                foreach (Tracked t in cache._kept) Stays(t, t.CacheCenter, -1);
            }
            if (s_staying.Count == 0) return;
            int before = s_left.Count;
            foreach ((Piece piece, int type) in pieces)
            {
                if (piece == null || Ghosts.Contains(piece) || !NearStaying(piece, type)) continue;
                piece.GetComponentsInChildren(true, ChangedPieceRenderers);
                Bounds box = default;
                bool any = false;
                foreach (Renderer r in ChangedPieceRenderers)
                {
                    if (!CastsHere(r)) continue;
                    if (any) box.Encapsulate(r.bounds); else { box = r.bounds; any = true; }
                }
                if (any) s_left.Add(box);
            }
            ChangedPieceRenderers.Clear();
            if (s_left.Count != before) s_leftRound++;
        }

        private static bool NearStaying(Piece piece, int type)
        {
            Transform at = piece.transform;
            Vector3 scale = at.lossyScale;
            float size = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            float far;
            if (type == 0 || size == 0f) return true;
            if (!s_pieceReach.TryGetValue(type, out far)) s_pieceReach[type] = far = PieceReach(piece, at.position) / size;
            // its box in the world can stick out of the ball round it, to the corners of a cube
            far *= size * 1.7321f;
            Vector3 spot = at.position;
            foreach (Staying r in s_staying)
                if ((r.Center - spot).sqrMagnitude <= (r.Radius + far) * (r.Radius + far)) return true;
            return false;
        }

        // Every model it has, switched on or not: a worn or broken one is another copy's look.
        private static float PieceReach(Piece piece, Vector3 spot)
        {
            piece.GetComponentsInChildren(true, ChangedPieceRenderers);
            float far = 0f;
            foreach (Renderer r in ChangedPieceRenderers)
            {
                if (r is ParticleSystemRenderer) continue;
                Bounds b = r.localBounds;
                Matrix4x4 m = r.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                    far = Mathf.Max(far, (m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents,
                        new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1))) - spot).magnitude);
            }
            return far;
        }

        private static void AfterLeaving()
        {
            if (s_leaving && s_leftLast == null) // Unity takes them away at the end of the frame
            {
                s_leaving = false;
                foreach (Tracked t in Lights) // the ones with a LightLod told it themselves (LightLodDestroy)
                    if (t.Light == null) s_leftLights.Add(t.Light);
                foreach (Light light in s_leftLights) Unregister(light);
                s_leftLights.Clear();
                foreach (StandCaster s in Stands)
                    if (s.Stand == null) s_leftStands.Add(s.Stand);
                foreach (ItemStand stand in s_leftStands) UnregisterStand(stand);
                s_leftStands.Clear();
                if (Instance != null) Instance.WakeAt(Time.frameCount + 2);
            }
            if (s_left.Count == 0 || s_leaving || Streaming.MoreLeaving || s_leftFrame == Time.frameCount) return;
            s_leftFrame = Time.frameCount;
            if (Instance == null || !Instance.NextLooksAtLeft()) s_left.Clear();
        }
        private static int s_leftFrame = -1;

        // One light that hasn't yet; false: all have
        private bool NextLooksAtLeft()
        {
            foreach (Tracked t in _slots)
                if (t != null && t.Light != null && t.LeftSeen != s_leftRound) { t.LeftSeen = s_leftRound; LookAtLeft(t); return true; }
            // and the maps kept for lights without a slot (KeptMaps)
            for (int i = _kept.Count - 1; i >= 0; i--)
            {
                Tracked t = _kept[i];
                if (t.LeftSeen == s_leftRound) continue;
                t.LeftSeen = s_leftRound;
                LookAtLeft(t, true);
                return true;
            }
            return false;
        }

        private void LookAtLeft(Tracked t, bool kept = false)
        {
            if (s_sharedGeometry) ClearRootGeometry();
            ChangeKind previous = s_change;
            s_change = ChangeKind.Broken;
            SwapPatch patch = default;
            bool dirtied = false;
            try
            {
                foreach (Bounds box in s_left)
                {
                    var hit = new Hit { Affected = box, HasBounds = true, Position = box.center, Center = box.center, Radius = box.extents.magnitude + 0.05f, Settle = SettleSeconds };
                    if (!kept) dirtied |= Touch(this, t, hit, ref patch);
                    else EditKept(t, hit, ref patch);
                }
            }
            finally { patch.Release(); s_change = previous; }
            if (dirtied) WakeAt(Time.frameCount + 1);
        }
    }
}
