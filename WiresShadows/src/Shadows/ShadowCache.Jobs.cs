using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace WiresShadows
{
    // Physics and sorting off the main thread's frame. A light's surroundings for a full map (the
    // colliders in its reach, FindCasters): searched a frame ahead on the workers when the map is
    // due, then sorted a little each frame; the render starts once both are done. A redraw for
    // something you did still searches at once: it's shown that frame.
    internal sealed partial class ShadowCache
    {
        // ---- A light's surroundings, a frame ahead ----
        private const int SearchHits = 4096; // colliders per light per search; more: searched at once instead
        private sealed class Search
        {
            internal Vector3 Center; internal float Range;
            internal int Count = -1; // -1: on its way; -2: too many (the old way)
            internal Collider[] Found;
        }
        private static readonly Dictionary<Tracked, Search> s_searches = new Dictionary<Tracked, Search>();
        private static readonly List<Tracked> s_searchAsks = new List<Tracked>(8);
        private static Tracked[] s_searchFlight = new Tracked[8];
        private static Search[] s_searchFlightStates = new Search[8];
        private static int s_searchFlightCount;
        private static NativeArray<OverlapSphereCommand> s_searchCmds;
        private static NativeArray<ColliderHit> s_searchHits;
        private static JobHandle s_searchJob;
        private static bool s_searchPending;

        // A full map is due: its search ready (same place and reach)? If not, asked for now and the
        // render waits a frame.
        private static bool SearchReady(Tracked t)
        {
            // Coroutines can run before LateUpdate has collected the completed job.
            if (s_searchPending && s_searchJob.IsCompleted) SearchRead();
            Vector3 c = RestingPosition(t.Light);
            float r = Range(t);
            if (s_searches.TryGetValue(t, out Search s) && s.Count != -1 &&
                (s.Center - c).sqrMagnitude < 1e-6f && Mathf.Abs(s.Range - r) < 1e-3f) return true;
            if (s == null) s_searches[t] = s = new Search();
            // An outstanding batch is no longer in the asks list. Don't
            // queue it again each frame while its worker job is running.
            // If the light moved, leave the in-flight search's original
            // center intact; after completion SearchReady requests the new
            // position instead of mislabelling old hits as current.
            if (s.Count == -1)
            {
                if (s_searchAsks.Contains(t)) return false;
                if (s_searchPending)
                    for (int i = 0; i < s_searchFlightCount; i++)
                        if (ReferenceEquals(s_searchFlight[i], t) &&
                            ReferenceEquals(s_searchFlightStates[i], s)) return false;
            }
            s.Center = c; s.Range = r; s.Count = -1;
            if (!s_searchAsks.Contains(t)) s_searchAsks.Add(t);
            return false;
        }

        private static readonly List<Collider[]> s_searchBuffers = new List<Collider[]>(8);
        private static Collider[] RentSearchBuffer(int count)
        {
            int size = Mathf.NextPowerOfTwo(Mathf.Max(64, count));
            for (int i = s_searchBuffers.Count - 1; i >= 0; i--)
            {
                Collider[] buffer = s_searchBuffers[i];
                if (buffer.Length != size) continue;
                s_searchBuffers.RemoveAt(i);
                return buffer;
            }
            return new Collider[size];
        }
        private static void ReturnSearchBuffer(Collider[] buffer)
        {
            if (buffer == null) return;
            System.Array.Clear(buffer, 0, buffer.Length);
            if (s_searchBuffers.Count < 8) s_searchBuffers.Add(buffer);
        }

        private static void CancelSearch(Tracked t)
        {
            if (s_searches.TryGetValue(t, out Search search))
            {
                ReturnSearchBuffer(search.Found);
                search.Found = null;
                s_searches.Remove(t);
            }
            s_searchAsks.Remove(t);
        }

        // FindCasters: the colliders the workers found, once; -1 if there's none to use.
        private static int TakeSearch(Tracked t, Vector3 center, float range, out Collider[] found)
        {
            found = null;
            if (s_searchPending && s_searchJob.IsCompleted) SearchRead();
            if (!s_searches.TryGetValue(t, out Search s)) return -1;
            if (s.Count < 0 || (s.Center - center).sqrMagnitude > 1e-6f ||
                Mathf.Abs(s.Range - range) > 1e-3f) { CancelSearch(t); return -1; }
            found = s.Found;
            s.Found = null; // transferred to Begin, which returns it after extracting roots
            CancelSearch(t);
            return s.Count;
        }

        // A completed worker batch is decoded synchronously on the main
        // thread. Overlapping queries can contain the same collider ID
        // thousands of times. Keep all duplicates and their order, but
        // resolve each ID to its Unity object only once inside this read.
        // Never retain an object lookup across frames, jobs or shutdown.
        private static readonly Dictionary<int, Collider> s_resolvedHits = new Dictionary<int, Collider>();
        private static void DecodeSearchHits(int at, int n, Collider[] found, bool share)
        {
            if (!share)
            {
                for (int k = 0; k < n; k++) found[k] = s_searchHits[at + k].collider;
                return;
            }
            for (int k = 0; k < n; k++)
            {
                ColliderHit hit = s_searchHits[at + k];
                int id = hit.instanceID;
                if (!s_resolvedHits.TryGetValue(id, out Collider collider))
                    s_resolvedHits.Add(id, collider = hit.collider);
                found[k] = collider;
            }
        }
        private static void SearchRead()
        {
            if (!s_searchPending) return;
            // Let the physics workers finish on their own. Completing an
            // unfinished overlap here blocks the main thread exactly when a
            // dense area is loading and needs responsiveness the most.
            // The next LateUpdate consumes it once ready; SearchSchedule
            // correctly keeps further batches queued meanwhile.
            if (!s_searchJob.IsCompleted)
            {
                return;
            }
            s_searchJob.Complete();
            s_searchPending = false;
            // Only enable the shared lookup table for a likely overlapping
            // batch. This is a performance hint, never a geometry filter.
            Search first = null;
            bool share = false;
            for (int i = 0; i < s_searchFlightCount; i++)
            {
                Tracked t = s_searchFlight[i];
                if (t == null || !s_searches.TryGetValue(t, out Search search) ||
                    !ReferenceEquals(search, s_searchFlightStates[i])) continue;
                if (first == null) { first = search; continue; }
                float reach = Mathf.Min(first.Range, search.Range);
                if (reach > 0f && (first.Center - search.Center).sqrMagnitude <= reach * reach)
                { share = true; break; }
            }
            try
            {
                for (int i = 0; i < s_searchFlightCount; i++)
                {
                    Tracked t = s_searchFlight[i];
                    Search completed = s_searchFlightStates[i];
                    s_searchFlight[i] = null;
                    s_searchFlightStates[i] = null;
                    if (t == null || !s_searches.TryGetValue(t, out Search s) ||
                        !ReferenceEquals(completed, s)) continue;
                    int n = 0, at = i * SearchHits;
                    while (n < SearchHits && s_searchHits[at + n].instanceID != 0) n++;
                    if (n >= SearchHits) { s.Count = -2; continue; } // more than fits: the old way
                    if (s.Found == null || s.Found.Length < n)
                    {
                        ReturnSearchBuffer(s.Found);
                        s.Found = RentSearchBuffer(n);
                    }
                    DecodeSearchHits(at, n, s.Found, share);
                    s.Count = n;
                }
            }
            finally { s_resolvedHits.Clear(); }
            s_searchFlightCount = 0;
        }

        private static void SearchSchedule()
        {
            int n = s_searchAsks.Count;
            if (n == 0 || s_searchPending) return;
            if (!s_searchCmds.IsCreated || s_searchCmds.Length < n)
            {
                if (s_searchCmds.IsCreated) { s_searchCmds.Dispose(); s_searchHits.Dispose(); }
                int cap = Mathf.NextPowerOfTwo(Mathf.Max(8, n));
                s_searchCmds = new NativeArray<OverlapSphereCommand>(cap, Allocator.Persistent);
                s_searchHits = new NativeArray<ColliderHit>(cap * SearchHits, Allocator.Persistent);
            }
            if (s_searchFlight.Length < n)
            {
                int cap = Mathf.NextPowerOfTwo(n);
                System.Array.Resize(ref s_searchFlight, cap);
                System.Array.Resize(ref s_searchFlightStates, cap);
            }
            var q = new QueryParameters(~0, false, QueryTriggerInteraction.Collide, false);
            for (int i = 0; i < n; i++)
            {
                Tracked t = s_searchAsks[i];
                Search s = s_searches[t];
                s_searchCmds[i] = new OverlapSphereCommand(s.Center, s.Range, q);
                s_searchFlight[i] = t;
                s_searchFlightStates[i] = s;
                  // Unity writes the first empty sentinel; only the valid prefix is consumed.
            }
            s_searchFlightCount = n;
            s_searchAsks.Clear();
            s_searchJob = OverlapSphereCommand.ScheduleBatch(s_searchCmds.GetSubArray(0, n), s_searchHits.GetSubArray(0, n * SearchHits), 1, SearchHits);
            JobHandle.ScheduleBatchedJobs();
            s_searchPending = true;
        }

        // ---- A full map's casters sorted over frames ----
        // After the search, each object in reach is sorted into the light's lists: a few to a few
        // hundred objects, each a look through its renderers. For a full map that's done a little
        // each frame into a copy (its old map and lists stay in use meanwhile), at most PrepBudget a
        // frame for all lights together, and the render starts once it's done.
        internal static readonly long PrepBudget = System.Diagnostics.Stopwatch.Frequency / 2000; // 0.5 ms a frame, picked
        private static readonly Dictionary<Tracked, Prep> s_preps = new Dictionary<Tracked, Prep>();
        private static int s_prepFrame = -1;
        private static long s_prepUntil;

        private static bool PrepMatches(Prep pr, Tracked t) =>
            (pr.Center - RestingPosition(t.Light)).sqrMagnitude < 1e-6f &&
            Mathf.Abs(pr.Range - Range(t)) < 1e-3f;

        // Only search when starting a new gather. Begin consumes the result,
        // so asking again on the next sorting frame launches a redundant job.
        // Keep the finished gather until a render cube is available.
        private static bool Prepared(Tracked t)
        {
            if (s_prepFrame != Time.frameCount) { s_prepFrame = Time.frameCount; s_prepUntil = System.Diagnostics.Stopwatch.GetTimestamp() + PrepBudget; }
            if (System.Diagnostics.Stopwatch.GetTimestamp() > s_prepUntil) return false;
            if (!s_preps.TryGetValue(t, out Prep pr) || !PrepMatches(pr, t))
            {
                CancelPrep(t);
                if (!SearchReady(t)) return false;
                pr=RentPrep(t,true);
                try { Begin(t,pr); }
                catch { ReturnPrep(pr); throw; }
                s_preps[t] = pr;
            }
            bool ready = Step(pr, s_prepUntil);
            return ready;
        }

        // A loading-screen capture may already have part of its gather done.
        private static bool PreparedNow(Tracked t)
        {
            if (!s_preps.TryGetValue(t, out Prep pr)) return false;
            if (!PrepMatches(pr, t)) { CancelPrep(t); return false; }
            return Step(pr, long.MaxValue);
        }

        private static void CommitPrepared(Tracked t)
        {
            Prep pr = s_preps[t];
            s_preps.Remove(t);
            try { End(pr,t); } finally { ReturnPrep(pr); }
        }

        // Prepare one upcoming missing map while the current cube renders.
        // The worker query and sorting use the existing shared prep budget.
        // No extra face capture, no synchronous physics wait.
        private void PrimeNextSearch(Tracked current)
        {
            Tracked next = null;
            float now = Time.time;
            foreach (Tracked t in _slots)
            {
                if (t == null || t == current || t.Light == null || t.Ready ||
                    !t.Dirty || t.Face >= 0 || now < t.DirtyAt || now < t.WaitUntil) continue;
                if (s_preps.TryGetValue(t, out Prep pr) && PrepMatches(pr, t) &&
                    pr.Next >= pr.Roots.Count) continue;
                if (next == null || t.Priority < next.Priority) next = t;
            }
            if (next == null || !ReadyToRender(next)) return;
            if (s_searchPending && !s_searches.ContainsKey(next)) return;
            if (current == null) { SearchReady(next); return; }
            Prepared(next);
        }
        private static void CancelPrep(Tracked t)
        {
            if(!s_preps.TryGetValue(t,out Prep pr))return;
            s_preps.Remove(t);ReturnPrep(pr);
        }
        private static void ClearPreps()
        {
            foreach(Prep pr in s_preps.Values)ReturnPrep(pr);
            s_preps.Clear();
        }
        // Batching switched off: the lights' lists left batched pieces to their batches, so each light
        // gathers its casters again before its next face.
        internal static void BatchesGone()
        {
            foreach (Tracked t in Lights) t.ListsReady = t.KeptLists = false;
            ClearPreps();
        }

        private static void JobsShutdown()
        {
            if (s_searchPending) { s_searchJob.Complete(); s_searchPending = false; }
            if (s_searchCmds.IsCreated) { s_searchCmds.Dispose(); s_searchHits.Dispose(); }
            s_searches.Clear(); s_searchAsks.Clear(); s_searchBuffers.Clear(); ClearPreps(); s_prepFree.Clear();
            System.Array.Clear(s_searchFlight, 0, s_searchFlight.Length);
            System.Array.Clear(s_searchFlightStates, 0, s_searchFlightStates.Length);
            s_searchFlightCount = 0;
        }
    }
}
