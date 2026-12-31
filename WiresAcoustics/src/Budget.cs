using System.Collections.Generic;
using UnityEngine;

namespace WiresAcoustics
{
    // Which playing sounds have their filter's processing on: every one with something to do
    // (muffling, air, distance, direction), switched off when it stops.
    internal static class Budget
    {
        private const float Every = .25f;
        private static readonly List<AcousticFilter> Playing = new List<AcousticFilter>(128);
        private static float s_next;

        // A sound playing (Occlusion, Recheck, Voices, Ocean): processed at once, so a new sound
        // behind a wall starts muffled.
        internal static void Note(AcousticFilter f, float dist)
        {
            f.LastDist = dist;
            f.Dormant = false;
            if (!f.InBudget)
            {
                f.BudgetSlot = Playing.Count;
                Playing.Add(f);
            }
            if (f.Cue) { f.Active = false; return; }
            if (!f.enabled) f.enabled = true; // only after the mod was switched off and on
            f.Active = true;
        }

        // A destroyed voice no longer participates in budget passes. This
        // also releases the managed reference before the next quarter-second scan.
        internal static void Forget(AcousticFilter f)
        {
            int i = f.BudgetSlot;
            if (i < 0 || i >= Playing.Count || !ReferenceEquals(Playing[i], f)) return;
            RemoveAt(i);
            f.BudgetSlot = -1;
        }

        private static void RemoveAt(int i)
        {
            int last = Playing.Count - 1;
            AcousticFilter moved = Playing[last];
            Playing[i] = moved;
            if (!ReferenceEquals(moved, null)) moved.BudgetSlot = i;
            Playing.RemoveAt(last);
        }

        // A few times a second, from Room's tick.
        internal static void Step(float now)
        {
            if (now < s_next) return;
            s_next = now + Every;
            AcousticFilter.RefreshOutputFormat(); // device changes: sample-accurate delays
            NativeAudio.Collect();

            for (int i = Playing.Count - 1; i >= 0; i--)
            {
                AcousticFilter f = Playing[i];
                bool gone = f == null || f.Source == null || !f.Source.isPlaying;
                if (!gone) continue;
                if (!ReferenceEquals(f, null))
                {
                    if (f != null && f.Kind != AcousticFilter.Kinds.Ambient)
                    {
                        f.Active = false;
                        f.Dormant = f.Kind == AcousticFilter.Kinds.Sfx;
                    }
                    Forget(f);
                }
                else RemoveAt(i);
            }

            // processed if there's anything to do (nothing in the way, no HRTF, near: off, free)
            foreach (AcousticFilter f in Playing) f.Active = !f.Cue && f.NeedsWork;
        }

        // How loud it would reach you with nothing in the way (its fall-off, range and own level, not
        // its muffling): what decides which sound's wall check is read first (Batch).
        // The same, once per sound per frame: a queue can hold many pieces of one sound's check, and
        // each answer reads four of the source's settings from Unity.
        internal static float Open(AcousticFilter f, int frame)
        {
            if (f.OpenFrame == frame) return f.OpenValue;
            f.OpenFrame = frame;
            return f.OpenValue = Open(f);
        }

        internal static float Open(AcousticFilter f)
        {
            AudioSource src = f.Source;
            if (src == null) return 0f;
            float d = f.LastDist, fall = 1f;
            if (src.spatialBlend >= .5f)
            {
                AudioRolloffMode mode = src.rolloffMode;
                if (mode == AudioRolloffMode.Logarithmic)
                {
                    float min = src.minDistance;
                    fall = d <= min ? 1f : min / d;
                }
                else if (mode == AudioRolloffMode.Linear)
                {
                    float max = src.maxDistance, min = src.minDistance;
                    fall = Mathf.Clamp01((max - d) / Mathf.Max(.01f, max - min));
                }
                else if (f.Shaped) // AcousticFilter.Shape
                {
                    float max = src.maxDistance, min = src.minDistance;
                    fall = d <= min ? 1f : Mathf.Clamp01(min * (max - d) / (d * Mathf.Max(.01f, max - min)));
                }
            }
            return fall * f.DistanceGain * f.SourceLevel;
        }

        internal static void Clear()
        {
            foreach (AcousticFilter f in Playing) if (!ReferenceEquals(f, null)) { f.BudgetSlot = -1; f.Dormant = false; }
            Playing.Clear();
        }
    }
}
