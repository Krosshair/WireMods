using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // ---- Slots ----

        // Reassign can evict and retake dozens of lights in one teleport.
        // Slot changes happen together: uploading all entries after EVERY
        // individual Release is quadratic in the number of changed slots.
        private bool _batchingReassign;

        private void Reassign() { ReassignCore(); }
        // The benchmark runs this ranking at each phase, so a phase doesn't wait for the next one.
        internal static void ReassignNow() { if (Instance != null) Instance.Reassign(); }
        private void ReassignCore()
        {
            bool off = Plugin.Shadows.Value == Plugin.ShadowMode.Off;
            if (!Plugin.CachedShadows || !Plugin.UseShader.Value || CasterShader == null || off || !EnsureResources())
            {
                SetActive(false);
                if (!Plugin.BenchKeepMaps) ReleaseAll();
                if (!Plugin.BenchKeepMaps) FreeMapMemory();
                // Shadows Off: no point-light shadows at all, the game's own included. Anything else
                // that stops the mod (Enabled off, the benchmark's vanilla run): the game's own.
                bool none = off && Plugin.CachedShadows && Plugin.UseShader.Value;
                foreach (Tracked t in Lights)
                    if (none) Suppress(t); else Unsuppress(t);
                return;
            }
            SetActive(true);
            Camera main = Utils.GetMainCamera();
            Player player = Player.m_localPlayer;
            if (main == null)
                return;
            _batchingReassign = true;
            try
            {
            Vector3 at = player != null ? player.transform.position : main.transform.position;
            Vector3 eye = main.transform.position;
            _lastForward = main.transform.forward;
            _lastReassignEye = main.transform.position;
            float maxDist = Plugin.Distance;
            float ultraDist = Mathf.Max(maxDist, Plugin.UltraDistance);
            GeometryUtility.CalculateFrustumPlanes(main, ReassignFrustum);
            // Behind the loading screen, before you spawn: the game is loading the area round where
            // you'll be (Game.FindSpawnPoint sets it as ZNet's reference position and waits there),
            // so the maps are built for that spot, every direction counting as in view.
            if (player == null && PreSpawnAt(out Vector3 spawn))
            {
                at = spawn;
                eye = spawn + Vector3.up * 1.6f;
                GeometryUtility.CalculateFrustumPlanes(Matrix4x4.Ortho(-1e5f, 1e5f, -1e5f, 1e5f, -1e5f, 1e5f), ReassignFrustum);
            }

            // LightLod can be destroyed during teleport/streaming before the
            // next reassignment. Evict dead slots before touching their state.
            bool evictedDestroyed = false;
            for (int sl = 0; sl < _slots.Length; sl++)
            {
                Tracked stale = _slots[sl];
                if (stale != null && stale.Light == null)
                {
                    Release(stale);
                    evictedDestroyed = true;
                }
            }
            if (Lights.RemoveAll(t => t.Light == null) > 0 || evictedDestroyed)
                Forget();

            // A light may Awake/Register before Valheim finishes parenting its
            // visual under a player, armor stand, or item stand. Registration
            // correctly excludes these, but a light registered too early
            // would otherwise retain a static slot and redraw 6 moving faces
            // continuously next to the player or mannequin.
            // Reuse the already-existing 1-second/turn Reassign, not a new
            // per-frame scan. All checks below are one-way classifications.
            for (int i = Lights.Count - 1; i >= 0; i--)
            {
                Tracked t = Lights[i];
                Light light = t.Light;
                if (light == null) continue;
                // A fixed light (a sconce, a hearth, a lamp) settled in long ago can't become carried
                // or put on a stand: only items and lights just registered are looked at again (each
                // look is several parent searches, for every light, every second and on every turn).
                if (!t.Item && Time.time - t.RegisteredAt > SettleChecks) continue;
                if (light.GetComponentInParent<Character>() != null)
                {
                    Release(t); DropKept(t);
                    Unsuppress(t);
                    ByLight.Remove(light);
                    Lights.RemoveAt(i);
                    // Same existing behavior as a carried light registered
                    // after parenting. Only real torches get native shadows.
                    MovingLight(light, true, "carried");
                    continue;
                }
                // A loose item's glow is tiny (spare slots only, no moving maps); one on a stand
                // is a light of its own, ranked like any other (a trophy's flame lights the wall).
                bool tinyNow = LooseItemGlow(light);
                if (t.Tiny != tinyNow) t.Tiny = tinyNow;
                // registered before it was put on its stand: it doesn't roll any more
                if (t.Body != null && (light.GetComponentInParent<ItemStand>() != null || light.GetComponentInParent<ArmorStand>() != null))
                {
                    t.Body = null;
                    if (t.Rolling) { t.Rolling = false; MovingLight(light, false, "settled"); }
                }
            }

            foreach (Tracked t in Lights)
            {
                if (_active && !t.Suppressed) Suppress(t);
                t.Reach = Reach(t, at);
                t.Priority = Priority(t, eye);
                t.WantTier = _tiered ? Mathf.Min(WantTier(t, main) + _squeeze, TierCount - 1) : 0;
            }
            Lights.Sort(ByPriority);

            // Slotted lights stay until they're well out of range, so walking
            // around doesn't keep re-rendering lights at the edge.
            // Recycle physical moving cubes that have become completely empty.
            // Reassign runs once/sec or on real camera turns, NOT every frame.
            for (int sl = 0; sl < _slots.Length; sl++)
            {
                if (!_framePending && _dynPhysical[sl] >= 0 &&
                    _dynFacesLast[sl] == 0 && _dynActive[sl] <= 0f)
                    FreeDynSlot(sl);
                if (_slots[sl] != null && (_slots[sl].Reach > (sl >= UltraStart ? ultraDist : maxDist) + KeepMargin ||
                                           !Allowed(_slots[sl])))
                    Release(_slots[sl]);
            }
            // The existing coroutine budgets new shadow-map faces; avoid
            // synchronous 6-face builds here that bypass its frame budget.
            // A near-tier upgrade renders in an extra slot while the existing
            // distant map stays visible. Up to three promotions at once (MaxPromotions)
            // to keep the normal one-face-per-frame render budget responsive.
            int promotions = 0;
            for (int s = 0; s < _near; s++)
                if (_slots[s] != null && _slots[s].PromotionFrom != null)
                    promotions++;
            int total = _slots.Length;
            int ultraStart = UltraStart;
            foreach (Tracked t in Lights)
            {
                if (t.PromotionTo != null)
                {
                    Tracked pending = t.PromotionTo;
                    if (t.Slot < _near || t.Tiny || t.Reach > maxDist)
                        Release(pending);
                    else
                    {
                        // Keep eviction priority accurate without restarting
                        // a six-face render already in progress.
                        pending.Priority = t.Priority;
                        pending.Reach = t.Reach;
                    }
                    continue;
                }
                if (!Allowed(t))
                {
                    t.NearEligibleSince = -1f;
                    continue; // Shadows on Performance: a light the game gives no shadow
                }
                if (t.Reach > maxDist)
                {
                    t.NearEligibleSince = -1f;
                    // Past the distant tier's reach: an ultra-distant slot, if one is free
                    // or held by something further away. Never moves anyone out of a nearer tier.
                    if (t.Slot < 0 && t.Reach <= ultraDist && _ultra > 0)
                    {
                        int us = FindSlot(ultraStart, total, t.Priority, true);
                        if (us >= 0) Take(t, us);
                    }
                    continue;
                }
                // Full-size maps go to the best-ranked lights for as many as there are full-size
                // slots (Lights is sorted, best first), the rest get low-res ones. A light used to
                // need a priority under a fixed cutoff, reached only once you were close and
                // looking at it, so its upgrade showed while free full-size slots sat empty.
                bool wantNear = !t.Tiny;
                int slot;
                if (t.Slot >= 0)
                {
                    // Moved up into view on a distant map: switch to a full-size
                    // one (one per pass; the rest keep their distant map till then).
                    if (promotions >= MaxPromotions || t.Slot < _near || !wantNear)
                    {
                        t.NearEligibleSince = -1f;
                        continue;
                    }
                    // Already visible with a valid cached map: require a
                    // stable near-tier demand before spending six captures.
                    // Unready maps and loading-screen preloads are unaffected.
                    if (t.Ready && KeepReadyVisibleSlot(t) && !Loading() &&
                        Time.time >= _fillUntil)
                    {
                        if (t.NearEligibleSince < 0f)
                        {
                            t.NearEligibleSince = Time.time;
                        }
                        if (Time.time - t.NearEligibleSince < NearPromotionStableSeconds)
                            continue;
                    }
                    slot = FindSlot(0, _near, t.Priority, true);
                    if (slot < 0)
                        continue;
                    if (KeepReadyVisibleSlot(t))
                    {
                        t.NearEligibleSince = -1f;
                        BeginNearPromotion(t, slot);
                        promotions++;
                        continue;
                    }
                    // Offscreen/unready maps can use the existing direct move.
                    t.NearEligibleSince = -1f;
                    Release(t);
                    promotions++;
                }
                else if (t.Tiny)
                    slot = Mathf.Max(FindSlot(_near, total, t.Priority, false), FindSlot(0, _near, t.Priority, false));
                else if (wantNear)
                {
                    slot = FindSlot(0, _near, t.Priority, true);
                    if (slot < 0) slot = FindSlot(_near, total, t.Priority, true);
                }
                else
                {
                    slot = FindSlot(_near, total, t.Priority, true);
                    if (slot < 0) slot = FindSlot(0, _near, t.Priority, false);
                }
                if (slot < 0 && t.Slot < 0 && _ultra > 0)
                    slot = FindSlot(ultraStart, total, t.Priority, true); // distant tier full
                if (slot < 0)
                    continue;
                // A light promoted or switched between slot tiers previously
                // re-rendered synchronously during loading; now all such changes
                // use the same bounded background rendering queue.
                bool moving = t.ReleasedFrame == Time.frameCount;
                Take(t, slot);
                if (moving && (slot >= _near || promotions < MaxPromotions))
                {
                    if (slot < _near) promotions++;
                    // The existing renderer prioritizes this fresh map.
                    // A portal exit must not force a synchronous six-face
                    // render outside the shared loading-frame budget.
                    continue;
                }
                // Do not bypass the RenderDirty frame budget on teleport.
                // It renders urgent nearby maps first while Loading() is true
                // and fades unfinished maps in once the world becomes visible.
            }
            // Sized maps: preserve cached quality and reduce churn when moving
            // across tier boundaries. The existing map remains usable, so a
            // downgrade is not urgent. Upgrades still begin immediately.
            if (_tiered)
            {
                foreach (Tracked t in _slots)
                {
                    if (t == null || t.Light == null || t.Slot < 0 || _mapTier[t.Slot] < 0f)
                        continue;
                    int mapped = (int)_mapTier[t.Slot];
                    // Only ever bigger. Stepping away used to re-render a map smaller after a few
                    // seconds and walking back re-rendered it bigger again: two whole maps for the
                    // same shadows, over and over while walking round a base. A smaller map only
                    // saves video memory, and when that runs short ShrinkOversized still makes room.
                    bool upgrade = t.WantTier < mapped;

                    // A size-only redraw was queued but the player moved back
                    // before it started: cancel it. No geometry change has
                    // happened (any real change clears SizeOnly).
                    if (t.Dirty && t.SizeOnly && t.Face < 0 && !upgrade &&
                        t.DoorFaces == 0 && !t.Interact)
                    {
                        t.Dirty = false;
                        t.SizeOnly = false;
                    }

                    if (!upgrade || !t.Ready || t.Dirty || t.Face >= 0 ||
                        t.PromotionTo != null || t.PromotionFrom != null)
                        continue;
                    t.Dirty = true;
                    t.DirtyAt = Time.time;
                    t.SizeOnly = true;
                }
                Relax();
                CompactPools();
                SizePoolsForWaiting();
            }
            }
            finally
            {
                _batchingReassign = false;
                UpdateGlobals(); // One upload for the whole reassignment.
            }
            PrimeNextSearch(null);
            WakeAt(Time.frameCount + 1); // the renders start next frame (Update): started here, StartCoroutine ran the first face inside the ranking (up to 10 ms on top of it, measured)
        }

        private const float OffscreenWeight = 3f;
        private const float ScreenWeight = 4f;

        // A free slot in [from, to), else (if allowed) one whose light
        // matters clearly less, released. -1 if none.
        // Prevent the one-second slot reshuffle from blanking a currently
        // visible, fully rendered shadow cube. Without this, Reassign's
        // Release -> Take path sets Ready=false/Fade=0 immediately, while
        // rebuilding takes multiple frames. That causes the reported
        // sudden leakage followed by a one-second shadow fade-in.
        // Existing on-screen maps stay mapped until the light is gone,
        // actually out of shadow distance, or no longer in the view.
        // Intentional tradeoff: an already-ready far-tier light can retain
        // lower-resolution shadows until it leaves view, instead of making
        // a destructive near-tier promotion while you watch.
        private static bool KeepReadyVisibleSlot(Tracked t)
        {
            if (t == null || !t.Ready || t.Light == null ||
                !t.Light.isActiveAndEnabled ||
                t.Reach > Plugin.Distance + KeepMargin)
                return false;
            float range = Range(t);
            if (range <= 0f) return false;
            return GeometryUtility.TestPlanesAABB(ReassignFrustum,
                new Bounds(t.Light.transform.position,
                    Vector3.one * (range * 2f)));
        }
        // Preserve a visible 256px shadow while preparing its 1024px successor.
        // The candidate is deliberately NOT in Lights/ByLight, and it does not
        // touch Unity shadow suppression, animators, or flame movement.
        // The existing RenderDirty coroutine renders the candidate as usual.
        private void BeginNearPromotion(Tracked original, int nearSlot)
        {
            if (original.PromotionTo != null || _slots[nearSlot] != null)
                return;
            Tracked candidate = new Tracked
            {
                Light = original.Light,
                Lod = original.Lod,
                Slot = nearSlot,
                Reach = original.Reach,
                Priority = original.Priority,
                Tiny = original.Tiny,
                Item = original.Item,
                Stand = original.Stand,
                LitAt = original.LitAt,
                Body = original.Body,
                OriginalShadows = original.OriginalShadows,
                OriginalShadowLod = original.OriginalShadowLod,
                OriginalShadowStrength = original.OriginalShadowStrength,
                OriginalShadowNearPlane = original.OriginalShadowNearPlane,
                Sconce = original.Sconce,
                FakeFlame = original.FakeFlame,
                WantTier = original.WantTier,
                Center = RestingPosition(original.Light),
                PromotionFrom = original,
                Dirty = true,
                DirtyAt = Time.time
            };
            original.PromotionTo = candidate;
            _slots[nearSlot] = candidate;
            if (Time.time - original.LastNearPromotionAt < 15f)
            original.LastNearPromotionAt = Time.time;
            WakeRenders();
        }

        // Called only after all six near faces have been rendered and converted.
        // Reassign the slot INDEX of the original Tracked object: event hooks,
        // per-light animations, and registration all keep their original owner.
        private void CompleteNearPromotion(Tracked candidate)
        {
            Tracked original = candidate.PromotionFrom;
            int nearSlot = candidate.Slot;
            if (original == null || original.Light == null || original.PromotionTo != candidate ||
                original.Slot < _near || original.Slot >= _slots.Length ||
                nearSlot < 0 || nearSlot >= _near ||
                _slots[nearSlot] != candidate || _slots[original.Slot] != original)
            {
                Release(candidate);
                return;
            }

            int farSlot = original.Slot;
            bool refresh = original.Dirty || original.Face >= 0 || original.DoorFaces != 0 ||
                           candidate.Dirty || candidate.DoorFaces != 0;
            AbortStage(original);
            _slots[farSlot] = null;
            _dynActive[farSlot] = 0f;
            _dynFacesLast[farSlot] = 0;
            _nativeMovingActive[farSlot] = 0f;
            _pickupInvalidFaces[farSlot] = 0;
            FreeDynSlot(farSlot);
            FreeSlotMap(farSlot); // sized maps: the candidate's map is already on the near slot

            // The candidate's native comparison map contains the completed
            // high-res data. Preserve it by transferring ownership, not clearing.
            _slots[nearSlot] = original;
            original.Slot = nearSlot;
            original.Center = candidate.CacheCenter;
            original.CacheCenter = candidate.CacheCenter;
            original.RootPos = candidate.RootPos;
            original.RootRot = candidate.RootRot;
            original.NativeCacheRange = candidate.NativeCacheRange;
            original.Ready = true;
            original.Face = -1;
            original.Staged = false;
            ClearDirtyFaces(original);
            original.DoorPrepared = false;
            original.Dirty = refresh;
            original.DirtyAt = Time.time;
            // Keep the previous fade strength; do not reveal an unshadowed frame.
            original.PromotionTo = null;
            candidate.PromotionFrom = null;
            candidate.Slot = -1;
            UploadDynActive();
            UploadNativeMovingActive();
            UpdateGlobals();
        }
        private int FindSlot(int from, int to, float priority, bool evict)
        {
            int worst = -1;
            float worstPriority = priority + (from == 0 && to == _near ? NearSwapMargin : SwapMargin);
            for (int sl = from; sl < to; sl++)
            {
                if (_slots[sl] == null)
                    return sl;
                // A near-slot placeholder already rendering a promoted map
                // must finish (or be released by its owner), not be evicted
                // by another light before its expensive faces are complete.
                // Protect active face renders for the same reason.
                if (evict && _slots[sl].PromotionFrom == null && _slots[sl].Face < 0 &&
                    !KeepReadyVisibleSlot(_slots[sl]) && _slots[sl].Priority > worstPriority)
                { worst = sl; worstPriority = _slots[sl].Priority; }
            }
            if (worst >= 0)
                Release(_slots[worst]);
            return worst;
        }
        private const float TinyRank = 1000f;
        private const float ItemSettle = 0.3f;
        private const float TurnDot = 0.9f; // about 25 degrees
        private static readonly Plane[] ReassignFrustum = new Plane[6];
        private Vector3 _lastForward;
        private float _nextTurnReassign;
        // Walking up to a light also re-ranks the slots (not only turning or the 1 s pass), so a
        // light you're now close to gets its full-size map without waiting.
        private Vector3 _lastReassignEye;
        private const float MovedReassign = 2f;
        private const int MaxPromotions = 3;
        // A ready far map remains visible while walking. Don't replace it
        // with a costly new six-face near map for a transient viewpoint.
        private const float NearPromotionStableSeconds = 1.25f;

        // Whether the light is near enough to get shadows at all. LightLod
        // switches lights off and shrinks their range with distance; the
        // light still counts, at its full range.
        private static float Reach(Tracked t, Vector3 at)
        {
            if (t.Light == null || !t.Light.gameObject.activeInHierarchy)
                return float.MaxValue;
            return Vector3.Distance(t.Light.transform.position, at) - Range(t) * 0.5f;
        }

        // Which lights get the slots first: how far the camera is from the
        // edge of the light's reach. Off screen counts as three times as
        // far, so a hearth right behind you still beats a torch across the
        // room, but a light in view beats one behind you at the same distance.
        // Item glows rank behind every other light: they only take a slot
        // nobody else needs.
        private static float Priority(Tracked t, Vector3 eye)
        {
            if (t.Light == null || !t.Light.gameObject.activeInHierarchy)
                return float.MaxValue;
            if (Time.time - t.LitAt < 2f && !t.Tiny)
                return -1000f;
            Vector3 lp = t.Light.transform.position;
            float range = Range(t);
            float cameraDist = Vector3.Distance(lp, eye);
            // Previously every light whose range contained the camera scored
            // exactly zero. This made near-slot ranking effectively arbitrary
            // indoors and delayed distant->near map promotions.
            // Prefer a light whose illumination AND its cast shadows can
            // affect the visible room, even when the emitter itself is
            // farther from the camera. This only improves initial tier
            // ranking; completed shadows and non-destructive promotions
            // retain their existing no-pop behavior.
            float influenceGap = Mathf.Max(0f, cameraDist - range);
            float p = 0.42f * influenceGap + 0.28f * cameraDist;
            if (!GeometryUtility.TestPlanesAABB(ReassignFrustum, new Bounds(lp, Vector3.one * (range * 2f))))
                p = p * OffscreenWeight + 2f;
            else
            {
                // In view: how much of the screen its light (and so its shadows) covers.
                // Inside its reach that's all of it; further out, its reach's size against
                // the distance (about its share of the view). A big one on screen wins a
                // full-size map over a smaller one at the same distance, and a faint light
                // (low intensity) counts for less than a bright one of the same size.
                float screen = cameraDist <= range ? 1f : Mathf.Clamp01(range / cameraDist);
                float bright = Mathf.Clamp01(SteadyIntensity(t) / 1.5f);
                p -= ScreenWeight * screen * (0.5f + 0.5f * bright);
            }
            return t.Tiny ? p + TinyRank : p;
        }

        // A light's brightness without its flicker (LightFlicker's base), for ranking: the flicker
        // changes it every frame, which moved lights up and down the ranking while nothing moved and
        // swapped them in and out of their slots, each time with a whole new map.
        private static readonly AccessTools.FieldRef<LightFlicker, float> FlickerBaseIntensity =
            AccessTools.FieldRefAccess<LightFlicker, float>("m_baseIntensity");

        private static float SteadyIntensity(Tracked t)
        {
            if (t.Flicker == null && !t.FlickerLooked)
            {
                t.FlickerLooked = true;
                t.Flicker = t.Light.GetComponent<LightFlicker>();
            }
            return t.Flicker != null && t.Flicker.enabled ? FlickerBaseIntensity(t.Flicker) : t.Light.intensity;
        }

        // While the cache runs, no point light uses Unity's own per-frame
        // shadows: slotted lights read the cache, the rest have none (as
        // vanilla lights past their shadow distance).
        // A passing effect that has shadows in vanilla (the Dverger staff's fire) keeps the game's own,
        // as a carried torch does. Not with Shadows off: nothing has any then.
        private static bool KeepsOwnShadows(Tracked t) => t.Temporary &&
            (t.OriginalShadowLod || t.OriginalShadows != LightShadows.None) && Plugin.Shadows.Value != Plugin.ShadowMode.Off;

        private static void Suppress(Tracked t)
        {
            if (t.Suppressed || t.Light == null || KeepsOwnShadows(t))
                return;
            t.Suppressed = true;
            if (t.Lod != null) ShadowLod(t.Lod) = false;
            t.Light.shadows = LightShadows.None;
        }

        private static void Unsuppress(Tracked t)
        {
            if (!t.Suppressed || t.Light == null)
                return;
            t.Suppressed = false;
            if (t.Lod != null) ShadowLod(t.Lod) = t.OriginalShadowLod;
            t.Light.shadows = t.OriginalShadowLod ? LightShadows.None : t.OriginalShadows;
            if (t.OriginalShadowLod) t.Light.shadowStrength = 0f; // LightLod fades it back in
        }

        private void SetActive(bool active)
        {
            if (_active == active)
                return;
            _active = active;
            Lights.RemoveAll(l => l.Light == null);
            foreach (Tracked t in Lights)
            {
                if (active) Suppress(t);
                else
                {
                    Unsuppress(t);
                }
            }
        }

        private void Take(Tracked t, int slot)
        {
            t.Slot = slot;
            _slots[slot] = t;
            Suppress(t);
            // Fires animated by an Animator stop moving when off screen
            // (animation culling), and their shadows with them: keep them going.
            t.Animators.Clear();
            t.AnimatorModes.Clear();
            Piece piece = t.Light.GetComponentInParent<Piece>();
            Transform host = piece != null ? piece.transform : t.Light.transform.parent != null ? t.Light.transform.parent : t.Light.transform;
            foreach (Animator a in host.GetComponentsInChildren<Animator>(true))
            {
                if (a.cullingMode == AnimatorCullingMode.AlwaysAnimate)
                    continue;
                t.Animators.Add(a);
                t.AnimatorModes.Add(a.cullingMode);
                a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
            ClearDirtyFaces(t);
            t.DoorPrepared = false;
            t.NearEligibleSince = -1f;

            t.Interact = false;
            t.Face = -1;
            if (ReuseKept(t, slot))
            {
                t.Instant = false;
                // its map is already prepared: fade in immediately, without a new capture
                t.Dirty = false;
                t.Ready = true;
                t.Fade = ScreenOpaque() || !t.Light.enabled ? 1f : 0f;
                // ReassignCore batches all slot uploads at its end. A dense
                // base can reuse dozens of kept maps during one pass; doing
                // a full upload for each reuse defeats that batching.
                if (!_batchingReassign) UpdateGlobals();
                return;
            }
            t.Center = RestingPosition(t.Light);
            t.Dirty = true;
            t.DirtyAt = Time.time;
            t.Ready = false;
        }

        private void Release(Tracked t)
        {
            if (t == null) return;
            if (t.PromotionTo != null)
            {
                Tracked pending = t.PromotionTo;
                t.PromotionTo = null;
                pending.PromotionFrom = null;
                Release(pending);
            }
            if (t.PromotionFrom != null)
            {
                if (t.PromotionFrom.PromotionTo == t)
                    t.PromotionFrom.PromotionTo = null;
                t.PromotionFrom = null;
            }
            if (t.Slot < 0) return;
            CancelSearch(t);
            CancelPrep(t);
            if (t.Slot < _slots.Length && _slots[t.Slot] == t)
                _slots[t.Slot] = null;
            if (t.Slot >= 0 && t.Slot < MaxSlots)
            {
                _dynActive[t.Slot] = 0;
                _dynFacesLast[t.Slot] = 0;
                _nativeMovingActive[t.Slot] = 0f;
                FreeDynSlot(t.Slot);
                if (!KeepMap(t)) FreeSlotMap(t.Slot);
            }
            if (t.Ready) t.ReleasedFrame = Time.frameCount;
            AbortStage(t);
            t.Slot = -1;
            t.Face = -1;
            ClearDirtyFaces(t);
            t.DoorPrepared = false;
            t.Ready = false;
            t.Fade = 0f;
            t.Interact = false;

            t.Instant = false;
            if (t.Light != null)
            {
                for (int i = 0; i < t.Animators.Count; i++)
                    if (t.Animators[i] != null) t.Animators[i].cullingMode = t.AnimatorModes[i];
                t.Animators.Clear();
                t.AnimatorModes.Clear();
                if (!_active)
                    Unsuppress(t);
            }
            if (_batchingReassign)
                return;
            if (TeleportStreaming())
            {
                // Destroying many lights while leaving a zone used to upload
                // the entire shadow-slot array once for EACH destroyed light.
                // Reassign batches the new zone once on the existing frame.
                _reassignSoon = true;
                return;
            }
            UpdateGlobals();
        }

        // The mod off (Enabled, Shadows Off): the map pools and moving maps go back to the card.
        // They are made again when it comes on. Without this they stayed until the game closed.
        private void FreeMapMemory()
        {
            if (!_tiered && (_dynMaps == null || !_dynMaps.IsCreated())) return;
            ReleaseTiers();
            _tiered = false;
            _fitKey = int.MinValue;
            if (_dynMaps != null) _dynMaps.Release();
            if (_farDynMaps != null) _farDynMaps.Release();
        }

        private void ReleaseAll()
        {
            System.Array.Clear(_pickupInvalidFaces, 0, _pickupInvalidFaces.Length);
            System.Array.Clear(_nativeMovingActive, 0, MaxSlots);
            UploadNativeMovingActive();
            foreach (Tracked t in _slots)
                Release(t);
            DropAllKept(); // everything starts over: no map from before
            System.Array.Clear(_nativeActive, 0, MaxSlots);
            Shader.SetGlobalFloatArray(NativeActiveId, _nativeActive);
            // Direct shader reset bypasses UploadArrayIfChanged: force next sync.
            Shader.SetGlobalFloat(CountId, 0);
        }
        // Only upload actual source positions when they change.
        // Vanilla LightFlicker intensity is untouched; no fake shadow motion.
        private readonly Vector4[] _lightNow = new Vector4[MaxSlots];
        private static readonly int LightNowId = Shader.PropertyToID("_WireLightNow");
        private void UploadLightPositions()
        {
            bool changed = false;
            for (int s = 0; s < _slots.Length; s++)
            {
                Tracked t = _slots[s];
                Vector4 now = new Vector4(1e9f, 1e9f, 1e9f, 0f);
                if (t != null && t.Ready && t.Light != null)
                {
                    Vector3 at = t.Light.transform.position;
                    now = new Vector4(at.x, at.y, at.z, t.FakeFlame ? 1f : 0f);
                }
                Vector4 prev = _lightNow[s];
                if (prev.x == now.x && prev.y == now.y &&
                    prev.z == now.z && prev.w == now.w)
                    continue;
                _lightNow[s] = now;
                changed = true;
            }
            if (changed)
                Shader.SetGlobalVectorArray(LightNowId, _lightNow);
        }

        private void UpdateGlobals()
        {
            if (_batchingReassign) return;
            for (int s = 0; s < _slots.Length; s++)
            {
                Tracked t = _slots[s];
                // Not rendered yet: an unmatchable position, so the shader skips it.
                Vector3 published = t != null ? t.CacheCenter : Vector3.zero;
                _slotData[s] = t != null && t.Ready && t.Light != null
                    ? new Vector4(published.x, published.y, published.z, t.Fade)
                    : new Vector4(1e9f, 1e9f, 1e9f, 0f);
            }
            Shader.SetGlobalVectorArray(LightsId, _slotData);
            Shader.SetGlobalFloat(CountId, _slots.Length);
            Shader.SetGlobalFloat(NearCountId, _near);
            UploadTierMaps(); // where each slot's map is
        }
    }
}
