using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace WiresAcoustics
{
    // When feet touch down, worked out from the animator's clock and a table of how high each sole
    // is through each animation (steps.bin, measured ahead of time), blended the way the
    // animations are. No bones are looked at, so a creature off screen is no different.
    internal sealed class StepClock
    {
        internal struct Touch
        {
            internal float At;     // how far through the animation
            internal Vector3 Foot; // where, in the animator's space
            internal byte Index;   // which of the creature's feet
        }

        internal sealed class Clip
        {
            internal bool Loop;
            internal bool Reversible; // played backwards when backing up
            internal int Samples;
            internal float[] Floor;    // each foot's lowest, metres
            internal short[] Heights; // millimetres, a foot's samples after another's
            internal Touch[] Touches;
        }

        // Two clips blended, where the pose's feet go otherwise than their heights blended would.
        internal sealed class Mix
        {
            internal int Samples;
            internal short[] Heights; // at each eighth of the second clip, one to seven
            internal float[] Floor;
        }

        internal sealed class Rig
        {
            internal readonly Dictionary<(Clip, Clip), Mix> Mixes = new Dictionary<(Clip, Clip), Mix>();
            internal int Feet;
            internal float Walk; // a usual walking step's strength
            internal readonly Dictionary<string, Clip> Clips = new Dictionary<string, Clip>();
            // by the clip itself once seen: its name is a new string every time it's asked
            internal readonly Dictionary<AnimationClip, Clip> Seen = new Dictionary<AnimationClip, Clip>();

            internal Clip Of(AnimationClip clip)
            {
                if (!Seen.TryGetValue(clip, out Clip c))
                {
                    Clips.TryGetValue(clip.name, out c);
                    Seen.Add(clip, c);
                }
                return c;
            }
        }

        // seconds into each step sound where its thud begins, by the clip's name
        internal static readonly Dictionary<string, float> Onsets = new Dictionary<string, float>();

        internal static Dictionary<string, Rig> Read(Stream stream)
        {
            var rigs = new Dictionary<string, Rig>();
            using (var r = new BinaryReader(stream))
            {
                for (int i = r.ReadInt32(); i > 0; i--)
                {
                    string name = r.ReadString();
                    var rig = new Rig { Feet = r.ReadByte(), Walk = r.ReadSingle() };
                    for (int j = r.ReadInt32(); j > 0; j--)
                    {
                        string clip = r.ReadString();
                        var c = new Clip { Loop = r.ReadBoolean(), Reversible = r.ReadBoolean(), Samples = r.ReadUInt16() };
                        c.Heights = new short[c.Samples * rig.Feet];
                        for (int k = 0; k < c.Heights.Length; k++) c.Heights[k] = r.ReadInt16();
                        c.Floor = Floors(c.Heights, rig.Feet, c.Samples);
                        c.Touches = new Touch[r.ReadUInt16()];
                        for (int k = 0; k < c.Touches.Length; k++)
                            c.Touches[k] = new Touch
                            {
                                At = r.ReadSingle(),
                                Foot = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                                Index = r.ReadByte()
                            };
                        rig.Clips[clip] = c;
                    }
                    for (int j = r.ReadInt32(); j > 0; j--)
                    {
                        Clip a = rig.Clips[r.ReadString()], b = rig.Clips[r.ReadString()];
                        var m = new Mix { Samples = r.ReadUInt16() };
                        m.Heights = new short[7 * m.Samples * rig.Feet];
                        for (int k = 0; k < m.Heights.Length; k++) m.Heights[k] = r.ReadInt16();
                        m.Floor = Floors(m.Heights, 7 * rig.Feet, m.Samples);
                        rig.Mixes[(a, b)] = m;
                    }
                    rigs.Add(name, rig);
                }
                for (int i = r.ReadInt32(); i > 0; i--)
                    Onsets[r.ReadString()] = r.ReadUInt16() * 0.001f;
            }
            return rigs;
        }

        private static float[] Floors(short[] heights, int rows, int samples)
        {
            var floors = new float[rows];
            for (int f = 0; f < rows; f++)
            {
                int low = heights[f * samples];
                for (int i = 1; i < samples; i++) low = Math.Min(low, heights[f * samples + i]);
                floors[f] = low * 0.001f;
            }
            return floors;
        }

        private static readonly int s_forward = Animator.StringToHash("forward_speed");
        private static readonly List<AnimatorClipInfo> s_clips = new List<AnimatorClipInfo>(8);
        private static float[] s_heights = new float[8], s_floors = new float[8];
        // the clips playing: which, how much, how far through
        private static readonly (Clip clip, float weight, float at)[] s_parts = new (Clip, float, float)[8];
        private static int s_count;

        private readonly Rig m_rig;
        private readonly Footfall[] m_feet;
        private float m_time, m_phase = float.NaN;
        // the strongest animation now, for where a foot off screen is
        private Clip m_main;
        private float m_mainAt, m_mainShare;

        internal StepClock(Rig rig)
        {
            m_rig = rig;
            m_feet = new Footfall[rig.Feet];
            if (s_heights.Length < rig.Feet)
            {
                s_heights = new float[rig.Feet];
                s_floors = new float[rig.Feet];
            }
        }

        internal void Reset()
        {
            for (int i = 0; i < m_feet.Length; i++) m_feet[i].Reset();
            m_phase = float.NaN;
        }

        // `bent`: how far foot IK has moved each sole from the animation's ground, or null.
        // False if the table doesn't know what's playing. `down` gets the foot and how fast it came
        // down, in metres a second.
        internal bool Tick<T>(Animator animator, float now, T who, Action<T, int, float> down, float[] bent = null)
        {
            AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);
            // a pose that hasn't moved on (between a player's physics ticks, a hit's freeze frame)
            // says nothing about a foot
            if (state.normalizedTime == m_phase || animator.speed < 0.01f) return true;
            m_phase = state.normalizedTime;

            float change = animator.IsInTransition(0) ? Mathf.Clamp01(animator.GetAnimatorTransitionInfo(0).normalizedTime) : 0f;
            bool backing = false, asked = false;
            float known = 0f;
            Array.Clear(s_heights, 0, m_rig.Feet);
            Array.Clear(s_floors, 0, m_rig.Feet);
            s_count = 0;
            m_main = null;
            m_mainShare = 0f;

            animator.GetCurrentAnimatorClipInfo(0, s_clips);
            Add(animator, state.normalizedTime, 1f - change, ref known, ref backing, ref asked);
            if (change > 0f)
            {
                float next = animator.GetNextAnimatorStateInfo(0).normalizedTime;
                animator.GetNextAnimatorClipInfo(0, s_clips);
                Add(animator, next, change, ref known, ref backing, ref asked);
            }
            if (known < 0.5f) { Reset(); return false; }
            if (!Mixed(known))
                for (int i = 0; i < s_count; i++) Blend(s_parts[i].clip, s_parts[i].weight, s_parts[i].at);

            float dt = now - m_time;
            m_time = now;
            if (dt <= 0f) return true;
            for (int i = 0; i < m_feet.Length; i++)
                if (m_feet[i].Landed(s_heights[i] / known + (bent != null ? bent[i] : 0f), dt, s_floors[i] / known))
                    down(who, i, m_feet[i].Strength);
            return true;
        }

        private void Add(Animator animator, float time, float share, ref float known, ref bool backing, ref bool asked)
        {
            for (int i = 0; i < s_clips.Count; i++)
            {
                float weight = s_clips[i].weight * share;
                Clip c = weight > 0f ? m_rig.Of(s_clips[i].clip) : null;
                if (c == null) continue;
                float at = c.Loop ? time - Mathf.Floor(time) : Mathf.Clamp01(time);
                if (c.Reversible)
                {
                    if (!asked)
                    {
                        asked = true;
                        backing = animator.GetFloat(s_forward) < 0f;
                    }
                    if (backing) at = 1f - at;
                }
                if (s_count < s_parts.Length) s_parts[s_count++] = (c, weight, at);
                known += weight;
                if (weight > m_mainShare)
                {
                    m_mainShare = weight;
                    m_main = c;
                    m_mainAt = at;
                }
            }
        }

        private void Blend(Clip c, float weight, float at)
        {
            float x = at * c.Samples;
            int a = (int)x;
            float t = x - a;
            int b = a + 1;
            if (c.Loop) { a %= c.Samples; b %= c.Samples; }
            else { a = Math.Min(a, c.Samples - 1); b = Math.Min(b, c.Samples - 1); }
            for (int f = 0, row = 0; f < m_rig.Feet; f++, row += c.Samples)
            {
                int low = c.Heights[row + a];
                s_heights[f] += weight * 0.001f * (low + (c.Heights[row + b] - low) * t);
                s_floors[f] += weight * c.Floor[f];
            }
        }

        // Two looping clips whose mix was measured: between the clips themselves and the measured
        // eighths, by the second clip's share.
        private bool Mixed(float known)
        {
            // variants of one gait (a run leaning left and right) count as the heavier of them
            for (int i = 0; i < s_count; i++)
                for (int j = s_count - 1; j > i; j--)
                    if (s_parts[i].clip.Loop && s_parts[i].clip.Samples == s_parts[j].clip.Samples && s_count > 2)
                    {
                        var kept = s_parts[j].weight > s_parts[i].weight ? s_parts[j] : s_parts[i];
                        kept.weight = s_parts[i].weight + s_parts[j].weight;
                        s_parts[i] = kept;
                        s_parts[j] = s_parts[--s_count];
                    }
            if (s_count != 2 || !s_parts[0].clip.Loop || !s_parts[1].clip.Loop) return false;
            var one = s_parts[0];
            var two = s_parts[1];
            if (!m_rig.Mixes.TryGetValue((one.clip, two.clip), out Mix m))
            {
                (one, two) = (two, one);
                if (!m_rig.Mixes.TryGetValue((one.clip, two.clip), out m)) return false;
            }
            float step = two.weight / known * 8f;
            int low = Math.Min(7, (int)step);
            float share = step - low;
            Knot(m, one.clip, two.clip, low, (1f - share) * known, one.at);
            Knot(m, one.clip, two.clip, low + 1, share * known, one.at);
            return true;
        }

        private void Knot(Mix m, Clip first, Clip second, int knot, float weight, float at)
        {
            if (knot == 0) Blend(first, weight, at);
            else if (knot == 8) Blend(second, weight, at);
            else
            {
                float x = at * m.Samples;
                int a = (int)x % m.Samples, b = (a + 1) % m.Samples;
                float t = x - (int)x;
                for (int f = 0; f < m_rig.Feet; f++)
                {
                    int row = ((knot - 1) * m_rig.Feet + f) * m.Samples;
                    int low = m.Heights[row + a];
                    s_heights[f] += weight * 0.001f * (low + (m.Heights[row + b] - low) * t);
                    s_floors[f] += weight * m.Floor[(knot - 1) * m_rig.Feet + f];
                }
            }
        }

        // Where the strongest animation puts that foot down, nearest in its cycle to now.
        internal bool Where(int foot, out Vector3 at)
        {
            at = default;
            float best = 2f;
            if (m_main != null)
                foreach (Touch t in m_main.Touches)
                {
                    if (t.Index != foot) continue;
                    float d = Mathf.Abs(t.At - m_mainAt);
                    d = Mathf.Min(d, 1f - d);
                    if (d < best) { best = d; at = t.Foot; }
                }
            return best < 2f;
        }
    }
}
