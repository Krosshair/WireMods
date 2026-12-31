using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // ---- Slots ----

        private bool _reassigning;

        // The benchmark runs this ranking at each phase, so a phase doesn't wait for the next one.
        internal static void ReassignNow() { if (Instance != null) Instance.Reassign(); }
        // A light found to be on a character after all: not ours to cache. Same as a light
        // registered when already carried (only real torches get the game's shadows).
        private void HandToCharacter(Tracked t)
        {
            Release(t); DropKept(t);
            Unsuppress(t);
            ByLight.Remove(t.Light);
            Lights.Remove(t);
            MovingLight(t.Light, true, "carried");
        }

        // Valheim creates a held or sheathed item on its own and attaches it afterwards, so its
        // light was registered as one standing still. Put right here, also with the cache off:
        // Reassign only looks at a light again for its first few seconds.
        internal static void ItemAttached(GameObject item)
        {
            RankAgain(); // a light carried, or set on a stand, is ranked as what it now is
            if (item != null)
                foreach (Light light in item.GetComponentsInChildren<Light>(true)) Sky.Seen(light);
            if (Instance == null || item == null || item.GetComponentInParent<Character>() == null) return;
            foreach (Light light in item.GetComponentsInChildren<Light>(true))
                if (ByLight.TryGetValue(light, out Tracked t))
                    Instance.HandToCharacter(t);
        }

        private void Reassign()
        {
            // Vanilla: the lights are Valheim's, as with the mod off (instancing hands Unity what it draws)
            HandsOffChanged();
            bool off = Plugin.Shadows.Value == Plugin.ShadowMode.Vanilla;
            if (!Plugin.CachedShadows || !Plugin.UseShader.Value || CasterShader == null || off || !EnsureResources())
            {
                SetActive(false);
                if (!Plugin.BenchKeepMaps) ReleaseAll();
                if (!Plugin.BenchKeepMaps) FreeMapMemory();
                foreach (Tracked t in Lights) Unsuppress(t);
                return;
            }
            SetActive(true);
            Camera main = Utils.GetMainCamera();
            Player player = Player.m_localPlayer;
            if (main == null)
                return;
            _reassigning = true;
            try
            {
            Vector3 at = player != null ? player.transform.position : main.transform.position;
            Vector3 eye = main.transform.position;
            _lastForward = main.transform.forward;
            _lastReassignEye = main.transform.position;
            View.Planes(main, ReassignFrustum);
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
                    HandToCharacter(t);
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
                t.WantTier = Mathf.Min(WantTier(t, main) + _squeeze, TierCount - 1);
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
                if (_slots[sl] != null && (_slots[sl].Reach > KeepMargin || !Allowed(_slots[sl])))
                    Release(_slots[sl]);
            }
            // Every other light in range gets a slot, however many there are. Not allowed: Shadows on
            // Limited and a light Valheim gives no shadow.
            foreach (Tracked t in Lights)
            {
                if (t.Slot >= 0 || t.Reach > 0f || !Allowed(t)) continue;
                int slot = FreeSlot();
                if (slot < 0) break;
                Take(t, slot);
            }
            // Sized maps: preserve cached quality and reduce churn when moving
            // across tier boundaries. The existing map remains usable, so a
            // downgrade is not urgent. Upgrades still begin immediately.
            foreach (Tracked t in _slots)
            {
                if (t == null || t.Light == null || t.Slot < 0 || _mapTier[t.Slot] < 0f)
                    continue;
                int mapped = (int)_mapTier[t.Slot];
                // Only ever bigger. Shrinking a map as you step away and growing it as you walk back would be two
                // whole maps for the same shadows, over and over while walking round a base. A smaller map only
                // saves video memory, and when that runs short ShrinkOversized still makes room.
                bool upgrade = t.WantTier < mapped;

                // A size-only redraw was queued but the player moved back
                // before it started: cancel it. No geometry change has
                // happened (any real change clears SizeOnly).
                if (t.Dirty && t.SizeOnly && t.Face < 0 && !upgrade &&
                    t.DirtyFaces == 0 && !t.Interact)
                {
                    t.Dirty = false;
                    t.SizeOnly = false;
                }

                if (!upgrade || !t.Ready || t.Dirty || t.Face >= 0)
                    continue;
                t.Dirty = true;
                t.DirtyAt = Time.time;
                t.SizeOnly = true;
            }
            Relax();
            CompactPools();
            SizePoolsForWaiting();
            }
            finally
            {
                _reassigning = false;
            }
            PrimeNextSearch(null);
            WakeAt(Time.frameCount + 1); // the renders start next frame (Update): StartCoroutine here would run the first face inside the ranking
        }

        private const float OffscreenWeight = 3f;
        private const float ScreenWeight = 4f;

        // A slot's moving shadows gone, their map free for another light.
        private void DropMoving(int sl)
        {
            _dynActive[sl] = 0f;
            _dynFacesLast[sl] = 0;
            _nativeMovingActive[sl] = 0f;
            _pickupInvalidFaces[sl] = 0;
            FreeDynSlot(sl);
        }

        // The first free slot, with room made for more when there's none. -1 only past what the card's
        // cube arrays can hold.
        private int FreeSlot()
        {
            int free = System.Array.IndexOf(_slots, null);
            if (free >= 0 || _slots.Length >= MaxSlots) return free;
            free = _slots.Length;
            System.Array.Resize(ref _slots, Mathf.Min(MaxSlots, Mathf.Max(64, free * 2)));
            return free;
        }
        private const float TinyRank = 1000f;
        private const float ItemSettle = 0.3f;
        private const float TurnDot = 0.9f; // about 25 degrees
        private static readonly Plane[] ReassignFrustum = new Plane[6];
        private Vector3 _lastForward;
        private float _nextTurnReassign;
        // Walking also ranks the lights again (not only turning or the 1 s pass), so the maps still
        // waiting are drawn in the right order.
        private Vector3 _lastReassignEye;
        private const float MovedReassign = 2f;

        // How far past getting a shadow map the light is (0 or less: it gets one). A lamp Valheim switches
        // off with distance (LightLod) has its map made ready ReadyMargin before it switches on; further
        // off it's dark and there's nothing to shade. One that stays on: within LightDistance of its light.
        private static float Reach(Tracked t, Vector3 at)
        {
            if (t.Light == null || !t.Light.gameObject.activeInHierarchy)
                return float.MaxValue;
            float away = Vector3.Distance(t.Light.transform.position, at);
            if (t.Lod != null && t.Lod.m_lightLod) return away - t.Lod.m_lightDistance - ReadyMargin;
            return away - Range(t) * 0.5f - Plugin.LightDistance;
        }

        // Whose map is drawn first: how far the camera is from the
        // edge of the light's reach. Off screen counts as three times as
        // far, so a hearth right behind you still beats a torch across the
        // room, but a light in view beats one behind you at the same distance.
        // Item glows rank behind every other light.
        private static float Priority(Tracked t, Vector3 eye)
        {
            if (t.Light == null || !t.Light.gameObject.activeInHierarchy)
                return float.MaxValue;
            if (Time.time - t.LitAt < 2f && !t.Tiny)
                return -1000f;
            Vector3 lp = t.Light.transform.position;
            float range = Range(t);
            float cameraDist = Vector3.Distance(lp, eye);
            // Prefer a light whose light AND shadows can affect the visible room, even when the
            // flame itself is farther from the camera.
            float influenceGap = Mathf.Max(0f, cameraDist - range);
            float p = 0.42f * influenceGap + 0.28f * cameraDist;
            if (!GeometryUtility.TestPlanesAABB(ReassignFrustum, new Bounds(lp, Vector3.one * (range * 2f))))
                p = p * OffscreenWeight + 2f;
            else
            {
                // In view: how much of the screen its light (and so its shadows) covers.
                // Inside its reach that's all of it; further out, its reach's size against
                // the distance (about its share of the view). A big one on screen goes
                // before a smaller one at the same distance, and a faint light
                // (low intensity) counts for less than a bright one of the same size.
                float screen = cameraDist <= range ? 1f : Mathf.Clamp01(range / cameraDist);
                float bright = Mathf.Clamp01(SteadyIntensity(t) / 1.5f);
                p -= ScreenWeight * screen * (0.5f + 0.5f * bright);
            }
            return t.Tiny ? p + TinyRank : p;
        }

        // A light's brightness without its flicker (LightFlicker's base), for ranking: the flicker
        // changes it every frame, which would move lights up and down the ranking while nothing moves and
        // swap them in and out of their slots, each time with a whole new map.
        internal static readonly AccessTools.FieldRef<LightFlicker, float> FlickerBaseIntensity =
            AccessTools.FieldRefAccess<LightFlicker, float>("m_baseIntensity");

        // a light's flicker, looked up once for a tracked light (the bounced light asks every frame)
        internal static LightFlicker FlickerOf(Light light)
        {
            if (!ByLight.TryGetValue(light, out Tracked t)) return light.GetComponent<LightFlicker>();
            if (t.Flicker == null && !t.FlickerLooked)
            {
                t.FlickerLooked = true;
                t.Flicker = light.GetComponent<LightFlicker>();
            }
            return t.Flicker;
        }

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
        // as a carried torch does.
        private static bool KeepsOwnShadows(Tracked t) => t.Temporary &&
            (t.OriginalShadowLod || t.OriginalShadows != LightShadows.None);

        private static void Suppress(Tracked t)
        {
            if (t.Suppressed || t.Light == null || KeepsOwnShadows(t))
                return;
            t.Suppressed = true;
            NoLodShadows(t.Lod, t.Light);
            t.Light.shadows = LightShadows.None;
        }

        // Stops LightLod giving a lamp Valheim's shadows. One caught fading them in doesn't look at
        // m_shadowLod again until it is done, and would switch them straight back on for good: its
        // check is started afresh.
        private static void NoLodShadows(LightLod lod, Light light)
        {
            if (lod == null) return;
            ShadowLod(lod) = false;
            if (light.shadows == LightShadows.None || !lod.isActiveAndEnabled) return;
            lod.StopCoroutine("UpdateLoop");
            lod.StartCoroutine("UpdateLoop");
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

        // how each animator kept running was before: two lights can share one (an enhanced weapon's second glow)
        private static readonly Dictionary<Animator, AnimatorCullingMode> AnimatorWas = new Dictionary<Animator, AnimatorCullingMode>();

        private void Take(Tracked t, int slot)
        {
            t.Slot = slot;
            _slots[slot] = t;
            Suppress(t);
            // Fires animated by an Animator stop moving when off screen
            // (animation culling), and their shadows with them: keep them going.
            t.Animators.Clear();
            Piece piece = t.Light.GetComponentInParent<Piece>();
            Transform host = piece != null ? piece.transform : t.Light.transform.parent != null ? t.Light.transform.parent : t.Light.transform;
            foreach (Animator a in host.GetComponentsInChildren<Animator>(true))
            {
                if (!AnimatorWas.ContainsKey(a))
                {
                    if (a.cullingMode == AnimatorCullingMode.AlwaysAnimate) continue;
                    AnimatorWas[a] = a.cullingMode;
                }
                t.Animators.Add(a);
                a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
            t.ListsReady = false;

            t.Interact = false;
            t.Face = -1;
            t.WaitSince = -1f;
            if (ReuseKept(t, slot))
            {
                // its map is already prepared: no new capture. A light that just came on has its
                // shadows in full at once; one you walked back to fades them in.
                t.Dirty = false;
                t.Ready = true;
                t.Fade = ScreenOpaque() || !t.Light.enabled || t.Instant ? 1f : 0f;
                t.Instant = false;
                return;
            }
            ClearDirtyFaces(t); // a kept map had its changed sides marked; a new one is drawn whole
            t.Center = RestingPosition(t.Light);
            t.Dirty = true;
            t.DirtyAt = Time.time;
            t.Ready = false;
        }

        private void Release(Tracked t)
        {
            if (t == null) return;
            if (t.Slot < 0) return;
            CancelSearch(t);
            CancelPrep(t);
            if (t.Slot < _slots.Length && _slots[t.Slot] == t)
                _slots[t.Slot] = null;
            if (t.Slot >= 0 && t.Slot < MaxSlots)
            {
                DropMoving(t.Slot);
                if (!KeepMap(t)) { FreeSlotMap(t.Slot); HiddenPairs.Forget(t); }
            }
            AbortStage(t);
            t.Slot = -1;
            t.Face = -1;
            ClearDirtyFaces(t);
            t.ListsReady = false;
            t.Ready = false;
            t.Fade = 0f;
            t.Interact = false;

            t.Instant = false;
            // put back as it was once no light left needs it running
            foreach (Animator a in t.Animators)
            {
                if (System.Array.Exists(_slots, other => other != null && other.Animators.Contains(a))) continue;
                if (a != null && AnimatorWas.TryGetValue(a, out AnimatorCullingMode was)) a.cullingMode = was;
                AnimatorWas.Remove(a);
            }
            t.Animators.Clear();
            if (t.Light != null && !_active)
                Unsuppress(t);
            // Leaving a zone destroys many lights at once: the new zone is sorted in one go, soon.
            if (!_reassigning && TeleportStreaming()) _reassignSoon = true;
        }

        // The mod off (Enabled, Shadows Off): the map pools and moving maps go back to the card.
        // They are made again when it comes on.
        private void FreeMapMemory()
        {
            if (!_tiered) return;
            ReleaseTiers();
            ReleaseNativeMovingResources();
            _tiered = false;
            _fitKey = int.MinValue;
        }

        private void ReleaseAll()
        {
            System.Array.Clear(_pickupInvalidFaces, 0, _pickupInvalidFaces.Length);
            System.Array.Clear(_nativeMovingActive, 0, MaxSlots);
            foreach (Tracked t in _slots)
                Release(t);
            DropAllKept(); // everything starts over: no map from before
            Shader.SetGlobalFloat(CountId, 0); _slotCountSent = -1;
        }
    }
}
