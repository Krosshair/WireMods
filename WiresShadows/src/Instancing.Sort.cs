using System;
using UnityEngine;

namespace WiresShadows
{
    // Trees and plants are drawn roughly nearest first, so the graphics card skips the leaves hidden behind
    // the ones in front. A batch draws its members in list order, so this only reorders that list.
    // Measured on an Enngard forest: the G-buffer pass saves 0.24 ms, as much as with an exact sort, at a
    // third of the processor time (0.8 ms for the whole forest). An order up to 8 m old does as well
    // (16 m: a bit less). Moving only the nearby ones to the front loses half or more. Not worth it for
    // the rest: buildings gain 0.05 ms and rely on a fixed order so overlapping pieces don't flicker.
    internal static partial class Instancing
    {
        private const float ResortDistance = 8f;
        private static Vector3 s_sortedFrom;
        private static bool s_sortedOnce;
        private static int s_sortNext = -1; // the next batch of a pass under way
        private static byte[] s_sortKeys = new byte[256];
        private static Inst[] s_sortMembers = new Inst[256], s_sorted = new Inst[256];
        private static readonly int[] s_sortCount = new int[256]; // members in each distance step

        // The squared distance's exponent and top two mantissa bits: each step about 10% farther than the
        // last, from 1 m (anything closer shares the first).
        private static int DistanceStep(float squared)
        {
            int step = (int)(FloatBits(squared) >> 21) - (127 << 2);
            return step < 0 ? 0 : step > 255 ? 255 : step;
        }

        // One batch a frame, and only once the camera has moved.
        private static void SortFrame(Vector3 eye)
        {
            if (s_sortNext < 0)
            {
                if (s_sortedOnce && (eye - s_sortedFrom).sqrMagnitude < ResortDistance * ResortDistance) return;
                s_sortedOnce = true; s_sortedFrom = eye; s_sortNext = 0;
            }
            while (s_sortNext < s_batchList.Count)
            {
                Batch b = s_batchList[s_sortNext++];
                if (b != null && NearestFirst(b, eye)) return;
            }
            s_sortNext = -1;
        }

        // false: not one that gets sorted
        private static bool NearestFirst(Batch b, Vector3 eye)
        {
            int n = b.Members.Count;
            if (n < 2 || b.Key.FaceOnly || b.G == null || !b.G.Screen || b.G.Rp.material == null || b.G.Rp.material.shader != VegShader) return false;
            if (s_sortKeys.Length < n)
            {
                int size = Mathf.NextPowerOfTwo(n);
                s_sortKeys = new byte[size];
                s_sortMembers = new Inst[size];
                s_sorted = new Inst[size];
            }
            Array.Clear(s_sortCount, 0, 256);
            for (int i = 0; i < n; i++)
            {
                Inst m = b.Members[i];
                int step = DistanceStep((m.Box.center - eye).sqrMagnitude);
                s_sortMembers[i] = m;
                s_sortKeys[i] = (byte)step;
                s_sortCount[step]++;
            }
            for (int step = 0, at = 0; step < 256; step++) { int c = s_sortCount[step]; s_sortCount[step] = at; at += c; }
            for (int i = 0; i < n; i++) s_sorted[s_sortCount[s_sortKeys[i]]++] = s_sortMembers[i];
            int first = -1, last = -1;
            for (int i = 0; i < n; i++)
            {
                Inst m = s_sorted[i];
                if (b.Members[i] == m) continue;
                b.Members[i] = m;
                m.Index = i;
                if (first < 0) first = i;
                last = i;
            }
            Array.Clear(s_sortMembers, 0, n);
            Array.Clear(s_sorted, 0, n);
            if (first >= 0) { Dirty(b, first); Dirty(b, last); } // Send uploads the range
            return true;
        }

        private static void SortReset()
        {
            s_sortedOnce = false;
            s_sortNext = -1;
            Array.Clear(s_sortMembers, 0, s_sortMembers.Length);
            Array.Clear(s_sorted, 0, s_sorted.Length);
        }
    }
}
