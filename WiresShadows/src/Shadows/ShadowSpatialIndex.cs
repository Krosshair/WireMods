using System;
using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // One conservative broadphase for persistent and moving shadow geometry.
    // Entries are indexed once by centre; the query grows by the maximum
    // radius. Large/nonfinite entries remain in the conservative overflow.
    // Callers retain the exact range/face tests and their original draw order.
    internal sealed class ShadowSpatialIndex<T>
    {
        private const double CellSize = 24.0;
        private readonly Dictionary<long, List<T>> cells = new Dictionary<long, List<T>>();
        private readonly Stack<List<T>> free = new Stack<List<T>>();
        private readonly List<T> overflow = new List<T>();
        private float maxRadius;

        private static bool Coordinate(double value, out int cell)
        {
            double at = Math.Floor(value / CellSize);
            if (double.IsNaN(at) || at < int.MinValue + 1.0 || at > int.MaxValue - 1.0)
            { cell = 0; return false; }
            cell = (int)at; return true;
        }

        private static long Key(int x, int z) => unchecked(((long)x << 32) | (uint)z);

        private static bool Location(Vector3 center, float radius, out long key)
        {
            key = 0;
            if (!(radius >= 0f && radius <= CellSize) ||
                !Coordinate(center.x, out int x) || !Coordinate(center.z, out int z)) return false;
            key = Key(x, z);
            return true;
        }

        internal void Add(T value, Vector3 center, float radius)
        {
            if (!Location(center, radius, out long key)) { overflow.Add(value); return; }
            maxRadius = Mathf.Max(maxRadius, radius);
            if (!cells.TryGetValue(key, out List<T> list))
            {
                list = free.Count != 0 ? free.Pop() : new List<T>(8);
                cells.Add(key, list);
            }
            list.Add(value);
        }

        internal void Remove(T value, Vector3 center, float radius)
        {
            if (!Location(center, radius, out long key)) { overflow.Remove(value); return; }
            if (!cells.TryGetValue(key, out List<T> list)) return;
            list.Remove(value);
            if (list.Count == 0) { cells.Remove(key); free.Push(list); }
            // A stale larger maxRadius only broadens the query, never loses a caster.
            if (cells.Count == 0) maxRadius = 0f;
        }

        internal void Clear(bool release = false)
        {
            foreach (List<T> list in cells.Values)
            {
                list.Clear();
                if (!release) free.Push(list);
            }
            cells.Clear(); overflow.Clear(); maxRadius = 0f;
            if (release) free.Clear();
        }

        internal void Query(Vector3 center, float range, List<T> result)
        {
            result.Clear();
            if (cells.Count != 0)
            {
                // A one-cell guard is conservative at floating-point and grid
                // boundaries, including the old GPU sphere/AABB predicates.
                double r = Math.Max(0.0, range) + maxRadius + CellSize;
                if (!Coordinate(center.x - r, out int x0) || !Coordinate(center.x + r, out int x1) ||
                    !Coordinate(center.z - r, out int z0) || !Coordinate(center.z + r, out int z1))
                {
                    foreach (List<T> list in cells.Values) result.AddRange(list);
                }
                else
                {
                    long width = (long)x1 - x0 + 1, height = (long)z1 - z0 + 1;
                    // Same index query either way: visit the occupied keys or
                    // the rectangular key range, whichever has fewer entries.
                    // This also bounds queries on huge modded lights.
                    if (width > cells.Count / Math.Max(1L, height))
                    {
                        foreach (var kv in cells)
                        {
                            int x = (int)(kv.Key >> 32), z = unchecked((int)kv.Key);
                            if (x >= x0 && x <= x1 && z >= z0 && z <= z1) result.AddRange(kv.Value);
                        }
                    }
                    else
                    {
                        for (int z = z0; z <= z1; z++)
                            for (int x = x0; x <= x1; x++)
                                if (cells.TryGetValue(Key(x, z), out List<T> list)) result.AddRange(list);
                    }
                }
            }
            result.AddRange(overflow);
        }
    }
}
