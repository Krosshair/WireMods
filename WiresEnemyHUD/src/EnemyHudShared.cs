using System;
using System.Collections.Generic;

namespace EnemyHudRework
{
    // What only the machine running a creature knows (its bubble, its
    // status effects) is kept in the creature's network data, which is also
    // what shares it with other players. With Sync info off it goes into a
    // copy on this machine instead, read back the same way, so your own
    // view keeps working and nothing is shared.
    public sealed partial class EnemyHudReworkPlugin
    {
        private struct LocalKey : IEquatable<LocalKey>
        {
            public ZDOID Id; public int Key;
            public bool Equals(LocalKey o) { return Id == o.Id && Key == o.Key; }
            public override bool Equals(object o) { return o is LocalKey k && Equals(k); }
            public override int GetHashCode() { return Id.GetHashCode() * 397 ^ Key; }
        }

        private static uint _localRevision;

        private static bool SyncOn => Instance == null || Instance._syncStaggerForMultiplayer.Value;
        private static bool LocalOnly(ZDO zdo) { return !SyncOn && zdo.IsOwner(); }
        private static LocalKey KeyOf(ZDO zdo, int key) { return new LocalKey { Id = zdo.m_uid, Key = key }; }

        // The copy on this machine, one per value type.
        private static class LocalCopy<T> where T : struct, IEquatable<T>
        {
            private static readonly Dictionary<LocalKey, T> Values = new Dictionary<LocalKey, T>();

            internal static T Get(ZDO zdo, int key, T fallback)
            {
                T v;
                return Values.TryGetValue(KeyOf(zdo, key), out v) ? v : fallback;
            }

            internal static void Set(ZDO zdo, int key, T value)
            {
                LocalKey k = KeyOf(zdo, key);
                T old;
                bool known = Values.TryGetValue(k, out old);
                if (known && old.Equals(value)) return;
                if (value.Equals(default(T))) Values.Remove(k);
                else
                {
                    if (!known && Values.Count >= PruneAt) Prune();
                    Values[k] = value;
                }
                _localRevision++;
            }

            // Entries for creatures that no longer exist (killed, unloaded)
            // are dropped once a copy grows this big, so it can't keep growing.
            private const int PruneAt = 256;

            private static void Prune()
            {
                if (ZDOMan.instance == null) return;
                var gone = new List<LocalKey>();
                foreach (LocalKey k in Values.Keys)
                    if (ZDOMan.instance.GetZDO(k.Id) == null)
                        gone.Add(k);
                foreach (LocalKey k in gone)
                    Values.Remove(k);
            }
        }

        // Change counter for readers: the network data's own, plus ours.
        private static uint SharedRevision(ZDO zdo) { return zdo.DataRevision + _localRevision * 2654435761u; }

        private static float GetShared(ZDO zdo, int key, float fallback = 0f)
        {
            return LocalOnly(zdo) ? LocalCopy<float>.Get(zdo, key, fallback) : zdo.GetFloat(key, fallback);
        }

        private static long GetShared(ZDO zdo, int key, long fallback)
        {
            return LocalOnly(zdo) ? LocalCopy<long>.Get(zdo, key, fallback) : zdo.GetLong(key, fallback);
        }

        private static int GetSharedInt(ZDO zdo, int key)
        {
            return LocalOnly(zdo) ? LocalCopy<int>.Get(zdo, key, 0) : zdo.GetInt(key);
        }

        private static void SetShared(ZDO zdo, int key, float value)
        {
            if (LocalOnly(zdo)) LocalCopy<float>.Set(zdo, key, value);
            else if (zdo.GetFloat(key) != value) zdo.Set(key, value);
        }

        private static void SetShared(ZDO zdo, int key, long value)
        {
            if (LocalOnly(zdo)) LocalCopy<long>.Set(zdo, key, value);
            else if (zdo.GetLong(key) != value) zdo.Set(key, value);
        }

        private static void SetSharedInt(ZDO zdo, int key, int value)
        {
            if (LocalOnly(zdo)) LocalCopy<int>.Set(zdo, key, value);
            else if (zdo.GetInt(key) != value) zdo.Set(key, value);
        }
    }
}
