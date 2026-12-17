using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // ---- Rendering ----

        private int _wakeAtFrame; // the frame the renders start from, 0: none
        private void WakeAt(int frame) => _wakeAtFrame = _wakeAtFrame == 0 ? frame : Mathf.Min(_wakeAtFrame, frame);

        private void WakeRenders()
        {
            if (!_active) return;
            // Unity calls Piece.OnDestroy before finishing object destruction.
            // Rendering right here captures the food that is being destroyed;
            // redraw next frame after Unity removed its renderers instead.
            // (a frame later than that: the frame after a break already has the game taking the piece apart)
            if (s_removing) { WakeAt(Time.frameCount + 2); return; }
            if (PlacedThisFrame) { WakeAt(Time.frameCount + 1); return; }
            if (!_rendering)
                StartCoroutine(RenderDirty());
        }

        // Waiting maps, most important first, a face per frame. Behind a loading screen near ones go
        // whole and the rest several faces a frame.
        private System.Collections.IEnumerator RenderDirty()
        {
            // Share only inside one synchronous coroutine step. No state
            // survives a yield, and ordinary one-face frames use the old path.
            var core = RenderDirtyCore();
            try
            {
                while (true)
                {
                    bool outer = s_sharedGeometry;
                    bool more;
                    try { more = core.MoveNext(); }
                    finally
                    {
                        bool hadScope = s_sharedGeometry;
                        s_sharedGeometry = outer;
                        if (hadScope && !outer) ClearRootGeometry();
                    }
                    if (!more) break;
                    yield return core.Current;
                }
            }
            finally
            {
                (core as System.IDisposable)?.Dispose();
                _rendering = false;
            }
        }

        private System.Collections.IEnumerator RenderDirtyCore()
        {
            _rendering = true;
            int burst = 0;
            while (_active)
            {
                // one face a frame outside loading, and not in a frame that already had one or is about
                // to (the immediate redraw for a change runs in LateUpdate, after this)
                bool bulk = BulkCaptureAllowed();
                if (bulk) s_sharedGeometry = true;
                if (!bulk && (FaceDrawnThisFrame || s_redrawNow || PlacedThisFrame || s_swapFrame == Time.frameCount)) { burst = 0; yield return null; continue; }
                Tracked job = null;
                // Right after a world load or teleport: lights without a map yet that
                // are in view go first (checked live, the 1 s priorities may be stale),
                // then the rest. Re-renders of lights that already have a map wait.
                bool filling = Time.time < _fillUntil;
                Camera fillCam = filling ? Utils.GetMainCamera() : null;
                if (fillCam != null)
                    GeometryUtility.CalculateFrustumPlanes(fillCam, FillFrustum);
                // the view, for faces waiting on lights off screen (below)
                Camera viewCam = fillCam ?? Utils.GetMainCamera();
                if (fillCam == null && viewCam != null)
                    GeometryUtility.CalculateFrustumPlanes(viewCam, FillFrustum);
                // Interactions first: a light something you did changed, that you can see, the
                // brightest where it happened first.
                float jobLight = -1f;
                foreach (Tracked candidate in _slots)
                {
                    if (candidate == null || candidate.Light == null || !candidate.Interact) continue;
                    // done: its map on screen has the change (a resize may still be due, as any other)
                    if (!candidate.Ready || candidate.DirtyFaces == 0)
                    {
                        candidate.Interact = false;
                        continue;
                    }
                    float range = Mathf.Max(.01f, Range(candidate));
                    float here = candidate.Light.intensity *
                        Mathf.Max(0f, 1f - Vector3.Distance(RestingPosition(candidate.Light), s_lastChange) / range);
                    if (here > jobLight) { jobLight = here; job = candidate; }
                }
                bool jobInView = false;
                float jobRank = float.MaxValue;
                if (job == null)
                foreach (Tracked t in _slots)
                {
                    if (t == null || t.Light == null)
                        continue;
                    if (t.Face >= 0) { job = t; jobInView = fillCam != null && !t.Ready && InView(t); break; }
                    // A face waiting on a light off screen: drawn when it comes into view. A piece placed or
                    // broken told 38-88 lights in a big base (measured, Timing), most of them nowhere in view:
                    // a shadow that can't be seen changes nothing on screen yet. The ranking (each second
                    // and on turning) starts the renders again, so it's drawn once it's in view.
                    if (t.DirtyFaces != 0 && t.Ready && !t.Dirty && viewCam != null && !InView(t)) continue;
                    if (!((t.DirtyFaces != 0 && t.Ready && !t.Dirty) ||
                          (t.Dirty && (Time.time >= t.DirtyAt || Loading()) && Time.time >= t.WaitUntil)))
                        continue;
                    // A missing visible map is more urgent than improving an already
                    // visible map. Keep in-flight cubemaps and interaction priority intact.
                    bool inView = !t.Ready && viewCam != null && InView(t);
                    float rank = (inView ? 0f : filling && t.Ready ? 2e6f : 1e6f) + t.Priority;
                    if (rank < jobRank) { job = t; jobRank = rank; jobInView = inView; }
                }
                if (job == null)
                {
                    burst = 0;
                    bool waiting = false;
                    foreach (Tracked t in _slots)
                        if (t != null && t.Dirty) waiting = true;
                    if (!waiting)
                        break;
                    yield return null;
                    continue;
                }
                // Anything you did that RedrawNow couldn't draw then: first in line.
                if (job.Interact)
                {
                    // the faces it covers, on the map you see, even if a resize is due
                    if (PatchVisible(this, job)) RedrawFace(job);
                    if (!job.Ready || job.DirtyFaces == 0) job.Interact = false;
                    burst = 0;
                    yield return null;
                    continue;
                }
                // Anything else round a light that only some faces need (a far change, the world
                // streaming in): one face a frame.
                if (job.DirtyFaces != 0 && job.Ready && !job.Dirty && job.Face < 0)
                {
                    RedrawFace(job);
                    burst = 0;
                    yield return null;
                    continue;
                }
                // A new map close to the camera, for a light just lit or behind
                // a loading screen: whole this frame (nothing to show until it
                // exists). Re-renders go face by face into the spare cube and
                // swap in when done; other new maps face by face.
                Camera cam = Utils.GetMainCamera();
                if ((job.Instant || BulkCaptureAllowed()) && job.Face < 0 && !job.Ready && cam != null &&
                    Vector3.Distance(job.Light.transform.position, cam.transform.position) < Range(job) + UrgentMargin)
                {
                    RenderNow(job);
                    burst += 5;
                }
                else
                {
                    RenderFace(job);
                    PrimeNextSearch(job);
                }
                // Behind a loading screen nobody sees the frame time: render
                // a lot per frame, so none pop in afterwards. Still capped, so
                // one frame never holds the whole cache's work.
                if (BulkCaptureAllowed() && ++burst < LoadingFacesPerFrame)
                    continue;
                // While filling in after a load/teleport, missing maps in view get a few
                // faces per frame (bounded, so no single long frame).
                if (filling && jobInView && ++burst < FillFacesPerFrame)
                    continue;
                // The old map remains visible during a promotion. Use the usual face budget.
                burst = 0;
                yield return null;
            }
            _rendering = false;
        }

        // Reuse the same caster collection for all faces waiting on it.
        // The normal static renderer still owns its six-face map refreshes.
        private void RedrawFace(Tracked t, int preferred = 0)
        {
            if (!_active) return;
            // All six faces must share the same projection origin.
            // A moved light needs a full map, not a patch of the old one.
            if (!RestingPosition(t.Light).Equals(t.CacheCenter))
            {
                ClearDirtyFaces(t);
                t.ListsReady = false;
                t.SizeOnly = false;
                t.Dirty = true;
                t.DirtyAt = Time.time;
                return;
            }
            t.Center = t.CacheCenter;
            Trace.Begin(2);
            Trace.Note("  light #" + t.Light.GetInstanceID() + " prepare: listsReady=" + t.ListsReady + " added=" + t.AddedRoots.Count + " proxiesStale=" + t.ProxiesStale);
            if (!t.ListsReady)
            {
                t.RootPos = t.Light.transform.root.position;
                t.RootRot = t.Light.transform.root.rotation;
                t.BoundedFaces = 0;
                FindCasters(t);
            }
            else if (t.AddedRoots.Count > 0 || t.ProxiesStale)
            {
                // only what was placed since, not the whole reach again
                foreach (Transform root in t.AddedRoots)
                    if (root != null && root != t.Light.transform.root) SortRoot(t, root);
                t.AddedRoots.Clear();
                if (t.ProxiesStale)
                {
                    t.ProxiesStale = false;
                    t.BoundedFaces = 0;
                    FindProxies(t);
                }
            }
            Trace.End(2, "    casters ready");
            int face = 0;
            int candidates = preferred & t.DirtyFaces;
            if (candidates == 0) candidates = t.DirtyFaces;
            if (candidates == 0) return;
            while ((candidates & (1 << face)) == 0) face++;
            t.Face = face;
            bool success = DrawFace(t);
            t.Face = -1;
            // the map changed: its coarse copy (Reach) is asked for again
            if (success) { t.DirtyFaces &= ~(1 << face); t.BoundedFaces &= ~(1 << face); t.MapStamp++; }
        }

        // A map needed this frame (the loading screen, arriving): searched at once, not a frame ahead.
        private static bool _renderingNow;
        private void RenderNow(Tracked t)
        {
            if (!_active) return;
            t.Dirty = true;
            s_nearReusable = false;
            _renderingNow = true;
            try
            {
                do
                {
                    int oldFace = t.Face;
                    RenderFace(t);
                    if (oldFace == t.Face) break;
                } while (t.Face >= 0 && t.Light != null);
            }
            finally { s_nearReusable = false; _renderingNow = false; }
        }

        private static float _arrivalStreamUntil = -10f;
        // Fill-in window after world load / teleport: missing maps in view first.
        private static float _fillUntil = -10f;
        private const float FillSeconds = 8f;
        // After arriving: maps that have to be built go at the usual one face a frame, spread out
        // each fading in as it finishes (FinishMap). It was three a frame,
        // a couple of seconds of lag on getting home.
        private const int FillFacesPerFrame = 1;
        private static readonly Plane[] FillFrustum = new Plane[6];

        private static bool InView(Tracked t) =>
            GeometryUtility.TestPlanesAABB(FillFrustum, new Bounds(t.Light.transform.position, Vector3.one * (Range(t) * 2f)));

        // Event paths only: a few seconds for destination LightLod.OnEnable
        // callbacks and object destruction to join a shared reassignment.
        // This does NOT enable loading-only expensive GPU bursts.
        private static bool TeleportStreaming()
        {
            Player player = Player.m_localPlayer;
            return (player != null && player.IsTeleporting()) ||
                   Time.time < _arrivalStreamUntil;
        }

        private static bool ScreenOpaque()
        {
            Hud hud = Hud.instance;
            return hud != null && hud.m_loadingScreen != null &&
                hud.m_loadingScreen.gameObject.activeSelf && hud.m_loadingScreen.alpha >= 1f;
        }

        private static bool BulkCaptureAllowed() => ScreenOpaque() &&
            (Loading() || _finishWhileScreen || _finishNow);

        private static bool Loading()
        {
            Player p = Player.m_localPlayer;
            if (p == null)
                return true;
            if (p.IsTeleporting())
            {
                // (moving pools used to be shrunk here and grown back on arrival: they stay full size now)
                _teleporting = true;
                return true;
            }
            // Once Valheim reports teleportation ended, visible gameplay
            // has resumed. Stop loading-only multi-face shadow bursts here.
            // Unfinished maps use the normal frame budget and fade-in.
            if (_teleporting)
            {
                _teleporting = false;
                _spawnedAt = -10f;
                _arrivalStreamUntil = Time.time + 2.5f;
                _fillUntil = Time.time + FillSeconds;
                _reassignSoon = true;
                _finishNow = true;
                return false;
            }
            return Time.time - _spawnedAt < 1.5f; // Initial spawn only.
        }

        // The frame you spawn or arrive, the game's loading screen is still fully up (it starts
        // fading from the next one, Hud.UpdateBlackScreen). Every map round you that isn't done
        // yet is finished in that one frame, whatever it costs: none fade in afterwards, and no
        // timer, so a mod that makes loading longer or shorter changes nothing.
        private static bool _finishNow;
        private void FinishAllNow()
        {
            if (Player.m_localPlayer == null || !_active || !ScreenOpaque()) return;
            // every map with a slot, near or far: what's left now would otherwise build over
            // the next seconds of play
            bool any = false;
            // All these captures run synchronously, with no simulation step between lights.
            // Share their root geometry; retain the per-light batch ownership and proxy tests.
            bool outer = s_sharedGeometry;
            s_sharedGeometry = true;
            try
            {
                foreach (Tracked t in _slots)
                {
                    if (t == null || t.Light == null || (t.Ready && !t.Dirty && t.Face < 0)) continue;

                    RenderNow(t);
                    any = true;
                }
            }
            finally
            {
                s_sharedGeometry = outer;
                if (!outer) ClearRootGeometry();
            }
            if (any) UpdateGlobals();
        }

        // While the loading screen is still fully opaque (before Hud starts to fade it out
        // after arriving, Hud.UpdateBlackScreen), lights the game is still streaming in get their
        // slots and maps that same frame too, rather than over the next seconds of play.
        private static bool _finishWhileScreen;
        private void FinishWhileScreen()
        {
            Hud hud = Hud.instance;
            if (hud == null || hud.m_loadingScreen == null || !hud.m_loadingScreen.gameObject.activeSelf ||
                hud.m_loadingScreen.alpha < 1f)
            {
                _finishWhileScreen = false;
                return;
            }
            Reassign();
            FinishAllNow();
        }

        private static bool PreSpawnAt(out Vector3 at)
        {
            at = default;
            if (Game.instance == null || !Game.instance.WaitingForRespawn() || ZNet.instance == null) return false;
            at = ZNet.instance.GetReferencePosition();
            return true;
        }

        private static bool _teleporting;
        // Lights loaded in while loading get slotted on the next frame, not
        // the next 1 s Reassign: by the time you see them they're done.
        private static bool _reassignSoon, _activationReassign;

        // The Shadows setting changed: the lights are sorted again now, not at the next 1 s Reassign.
        internal static void ShadowsSettingChanged() { if (Instance != null) Instance.Reassign(); }

        // Shadows on Performance: only the lights the game itself gives shadows (fires, braziers,
        // hearths, lanterns), as their prefab has them. Sconces, standing torches and the like get none.
        // Passing effects' lights (IsTemporary) get none in any mode.
        private static bool Allowed(Tracked t) => !t.Temporary &&
            (Plugin.Shadows.Value != Plugin.ShadowMode.Limited || t.OriginalShadowLod || t.OriginalShadows != LightShadows.None);

        private static float _spawnedAt = -10f;

        // Spawning (world load, respawn): pick the slots right away, so their
        // maps render behind the loading screen instead of a second later.
        internal static void Spawned()
        {
            _spawnedAt = Time.time;
            _fillUntil = Time.time + FillSeconds;
            if (Instance != null)
            {
                Instance.Reassign();
                Instance.FinishAllNow();
                _finishWhileScreen = true;
            }
        }

        private void RenderFace(Tracked t)
        {
            if (!_active) return;
            if (t.Face < 0)
            {
                // A redraw only to change the map's size (Tiers), with its lists still good (nothing
                // built near it since, ListsReady) and the light where it was: what casts is the same,
                // so its casters aren't searched again (5-6 ms a search, measured, Timing).
                bool sameCasters = t.SizeOnly && t.ListsReady && t.AddedRoots.Count == 0 && !t.ProxiesStale &&
                    (RestingPosition(t.Light) - t.Center).sqrMagnitude < 1e-6f &&
                    t.Light.transform.root.position == t.RootPos && t.Light.transform.root.rotation == t.RootRot;
                // Preserve SizeOnly across ReadyToRender/SearchReady/AllocCube
                // retries: otherwise a deferred resize gets downgraded to a
                // full collider search, even though the caster lists are valid.
                // A full refresh supersedes any faces waiting for a redraw.
                ClearDirtyFaces(t);
                // (its lists stay marked current while the new ones are gathered over frames: a change
                // meanwhile patches the map on screen with them, instead of gathering everything at once)
                // Its surroundings still loading in (after a portal): not yet (AreaWait).
                if (!ReadyToRender(t))
                    return;
                // its surroundings searched on the worker threads, then sorted a little each frame
                // (ShadowCache.Jobs): the render starts once both are done
                bool gathered = false;
                if (!sameCasters)
                {
                    if (_renderingNow) gathered = PreparedNow(t);
                    else
                    {
                        if (!Prepared(t)) { t.DirtyAt = Time.time; return; }
                        gathered = true;
                    }
                }
                // Every render goes into a new cube of its own (Tiers): the old map stays on screen
                // until the new one is done, so none waits for another.
                if (!StartTierRender(t))
                {
                    t.DirtyAt = Time.time + 0.25f; // no room yet: tried again (oversized maps are shrinking)
                    return;
                }
                t.RenderReason=t.PromotionFrom!=null?1:!t.Ready?0:t.SizeOnly?2:3;
                t.SizeOnly = false;
                t.Dirty = false;
                t.Face = 0;
                t.Staged = t.Ready;
                // Still sample the original/resting source. Flame wobble is
                // permanently disabled, and vanilla brightness still flickers.
                t.Center = RestingPosition(t.Light);
                t.RootPos = t.Light.transform.root.position;
                t.RootRot = t.Light.transform.root.rotation;
                if (gathered) CommitPrepared(t);
                else if (!sameCasters) { t.ListsReady = false; FindCasters(t); }
                else { CancelPrep(t); CancelSearch(t); }
            }
            if (!DrawFace(t)) return;
            if (++t.Face >= 6)
                FinishMap(t);
        }

        // Reused per static face capture. A renderer may already be hidden by
        // vanilla or another mod; never make it visible accidentally afterward.

        // Faces drawn this frame (each about 2.8 ms): outside loading, the queue draws at most one a
        // frame, and none in a frame something else already drew one in (the immediate redraw for
        // something you did). Placing could start the queue right inside the game's own update and
        // the immediate redraw ran too: two or more faces in one frame.
        private static int s_faceFrame = -1, s_facesThisFrame;
        private static bool FaceDrawnThisFrame => s_faceFrame == Time.frameCount && s_facesThisFrame > 0;
        private bool DrawFace(Tracked t)
        {
            WearVisualCycle.Interrupt();
            if (!_active) return false;
            if (s_faceFrame != Time.frameCount) { s_faceFrame = Time.frameCount; s_facesThisFrame = 0; }
            s_facesThisFrame++;
            return DrawFaceCore(t);
        }
        private bool DrawFaceCore(Tracked t)
        {
            // sized maps: nothing to draw into (no render cube and none on screen)
            if (_tiered && t.RenderCube < 0 && (t.Slot < 0 || _mapTier[t.Slot] < 0f)) return false;
            Shader.SetGlobalFloat(NearCutId, NearPlane(t));
            Shader.SetGlobalVector(CenterId, t.Center);
            // The scratch face of this map's size (the render's, or the one on screen when one face
            // is redrawn) (OnePass).
            bool rendering = t.RenderCube >= 0;
            int tierNow = rendering ? t.RenderTier : (int)_mapTier[t.Slot];
            try
            {
                // No camera: the light's own casters (FindCasters) drawn straight into the face. A camera
                // render culled the whole scene and set up a camera for every face, six times a map.
                Trace.Begin(3);
                if (_faceCb == null) _faceCb = new CommandBuffer { name = "Wire's Shadows cached face" };
                Instancing.BeginFaceTileSubmission();
                _faceCb.Clear();
                float range = Mathf.Max(1f, Range(t));
                Matrix4x4 proj = GL.GetGPUProjectionMatrix(Matrix4x4.Scale(new Vector3(-1f, -1f, 1f)) * Matrix4x4.Perspective(90f, 1f, .05f, range), true);
                Rect? region = rendering ? null : CachedDamageRegion(t, tierNow, t.Face, range);
                ClearDistanceFace(_faceCb, CacheScratch(tierNow), region);
                BeginCacheDepth(_faceCb,tierNow,proj,range);
                _faceCb.SetViewProjectionMatrices(FaceViewBasis[t.Face], proj);
                s_only = region;
                if (region.HasValue)
                {
                    s_onlySize = TierRes(tierNow);
                    s_onlyVp = Matrix4x4.Scale(new Vector3(-1f, -1f, 1f)) * Matrix4x4.Perspective(90f, 1f, .05f, range) *
                        FaceViewBasis[t.Face] * Matrix4x4.Translate(-t.Center);
                }
                if (region.HasValue) _faceCb.EnableScissorRect(region.Value);
                s_rippled.Clear(); ClearFaceBatches();
                Trace.Begin(4);
                DrawDirect(_faceCb, t, range);
                Trace.End(4, "    loose objects + gathering batches");
                Trace.Begin(4);
                DrawUntaggedOnePass(_faceCb, t);
                FlushShadowDraws(_faceCb);
                Trace.End(4, "    other casters");
                Trace.Begin(4);
                DrawFlatBatches(_faceCb, t, range);
                Trace.End(4, "    batched pieces");
                Trace.Note("    counts: direct=" + t.Direct.Count + " explicit=" + t.Explicit.Count + " sheets=" + t.Sheets.Count + " proxies=" + t.ProxyMeshes.Count + " rippled=" + s_rippled.Count);
                s_only = null;
                ResetCacheDepthPasses();
                if (region.HasValue) _faceCb.DisableScissorRect();
                Trace.Begin(4);
                int publishPass=DrawRippled(_faceCb,t,tierNow,range,region);
                Trace.End(4, "    rippled surfaces");
                TierFaceOnePass(_faceCb,t,t.Face,rendering,region,publishPass);
                Trace.Begin(4);
                Graphics.ExecuteCommandBuffer(_faceCb);
                Trace.End(4, "    send to card");
                Trace.End(3, "  FACE " + t.Face + " of light #" + t.Light.GetInstanceID() + " size " + TierRes(tierNow) + " rect " + (region.HasValue ? (int)region.Value.width + "x" + (int)region.Value.height : "whole"));
                Instancing.CommitFaceTileSubmission();

                return true;
            }
            finally
            {
                ResetCacheDepthPasses();
                Shader.SetGlobalFloat(NearCutId, 0f);
            }
        }
        private CommandBuffer _faceCb;

        private void FinishMap(Tracked t)
        {
            {
                t.Face = -1;
                // the new cube on screen, the old one freed
                PublishTierMap(t);
                t.MapStamp++;
                t.Staged = false;
                // a new map fades in (over a second, Update), also the ones built after a portal or a
                // world load (behind the loading screen they fade there, unseen); a light just lit
                // (Instant) shows at once, in step with its own light fading in
                if (!t.Ready)
                {
                    bool hidden = !t.Light.enabled;
                    t.Fade = hidden || ScreenOpaque() ? 1f : t.Instant ? LitFade(t) : 0f;
                }
                t.Instant = false;

                t.Ready = true;
                if (t.PromotionFrom != null)
                    CompleteNearPromotion(t);
                else
                    UpdateGlobals();
            }
        }

        private static readonly List<Renderer> Renderers = new List<Renderer>();
        private static readonly Plane[] Frustum = new Plane[6];

        private static readonly HashSet<Transform> Roots = new HashSet<Transform>();
        // Saturation previously silently omitted nearby shadow casters in
        // dense builds. Grow only on a static recache that actually overflows.
        private static Collider[] Hits = new Collider[2048];
        private static int OverflowReports;
        private static int CollectStaticHits(Vector3 center, float range)
        {
            int n;
            while (true)
            {
                n = Physics.OverlapSphereNonAlloc(center, range, Hits, ~0, QueryTriggerInteraction.Collide);
                if (n < Hits.Length) return n;
                if (Hits.Length >= 65536)
                {
                    if (OverflowReports++ < 4)
                        Plugin.Log.LogWarning("[static-casters] collider limit 65536 reached; some geometry may be omitted.");
                    return n;
                }
                System.Array.Resize(ref Hits, Hits.Length * 2);
            }
        }

        // Same casters as Unity's own shadows: renderers set not to cast
        // shadows are left out, shadow-only ones drawn. A light that has no
        // shadows in vanilla isn't blocked by its own piece either (a
        // jack-o-turnip's shell, a sconce). Found once per re-render, through
        // colliders in the light's range.
        private static void FindCasters(Tracked t) { FindCastersCore(t); }
        private static void FindCastersCore(Tracked t)
        {
            Prep pr=RentPrep(t,false);
            try
            {
                Begin(t,pr);
                Step(pr,long.MaxValue);
                End(pr,t);
            }
            finally { ReturnPrep(pr); }
        }

        // The gather in three parts, so a full map's can be spread over frames (Prepare): what's
        // known at once (doors, machines, stands, placed food, what's in reach), then each object in
        // reach sorted into the lists, then the light's own part taken out and the near-plane
        // stand-ins. "into" gets the lists: the light itself, or a copy while its map stays in use.
        private sealed class Prep
        {
            internal Tracked P, Scratch;
            internal readonly List<Transform> Roots=new List<Transform>(256);
            internal int Next;
            internal Component Own;
            internal Vector3 Center;
            internal float Range;
        }
        private static readonly Stack<Prep> s_prepFree=new Stack<Prep>();
        private static Prep RentPrep(Tracked t,bool copy)
        {
            Prep pr=s_prepFree.Count>0?s_prepFree.Pop():new Prep();
            if(copy)
            {
                Tracked into=pr.Scratch??(pr.Scratch=new Tracked());
                into.Light=t.Light;into.Lod=t.Lod;into.Item=t.Item;into.Tiny=t.Tiny;into.Stand=t.Stand;
                into.OriginalShadows=t.OriginalShadows;into.OriginalShadowLod=t.OriginalShadowLod;
                into.Center=RestingPosition(t.Light);
                pr.P=into;
            }
            else pr.P=t;
            return pr;
        }
        private static void ReturnPrep(Prep pr)
        {
            if(pr.P==pr.Scratch && pr.Scratch!=null)
            {
                Tracked into=pr.Scratch;
                into.Explicit.Clear();into.ExplicitSub.Clear();into.Direct.Clear();into.DirectSub.Clear();
                into.Sheets.Clear();into.ProxyMeshes.Clear();into.ProxyMatrices.Clear();into.AddedRoots.Clear();
                into.Light=null;into.Lod=null;into.Stand=null;into.NearProxies=0;
            }
            pr.P=null;pr.Own=null;pr.Roots.Clear();pr.Next=0;pr.Center=default;pr.Range=0f;
            s_prepFree.Push(pr);
        }
        private static void Begin(Tracked t, Prep pr)
        {
            WearVisualCycle.Interrupt();
            Tracked keep = t;
            t = pr.P;
            t.Explicit.Clear();
            t.ExplicitSub.Clear();
            t.Direct.Clear();
            t.DirectSub.Clear();
            t.Sheets.Clear();
            Roots.Clear();
            // Mounted visuals are often colliderless or on the "item" layer: drawn on their own
            // (AddStaticItemRenderer) rather than sampled every moving-shadow frame.
            // Dropped objects, including settled ones, never enter static
            // cubemaps. Their persistent moving-map faces cache them instead.
            float range = Range(t);
            ItemStand ownStand = Stands.Count != 0 ? t.Light.GetComponentInParent<ItemStand>() : null;
            foreach (StandCaster stand in Stands)
            {
                if (stand.Stand == null || !stand.Stand.gameObject.activeInHierarchy ||
                    stand.Geometry == null) continue;
                float reach = range + stand.Radius;
                if ((stand.Center - t.Center).sqrMagnitude > reach * reach) continue;
                // an item never shades its own light (a trophy's flame, a weapon's glow)
                if (ownStand == stand.Stand) continue;
                foreach (Renderer r in stand.Renderers)
                    AddStaticItemRenderer(t, r);
            }
            // placed food and meads, the same way
            ItemDrop ownItem = t.Light.GetComponentInParent<ItemDrop>();
            foreach (DropCaster d in PlacedDrops)
            {
                if (d.Item == null || !d.Item.isActiveAndEnabled || d.Item == ownItem) continue;
                float reach = range + d.PlacedRadius;
                if ((d.PlacedCenter - t.Center).sqrMagnitude > reach * reach) continue;
                foreach (Renderer r in d.Renderers)
                    if (r != null) AddStaticItemRenderer(t, r);
            }
            int n = TakeSearch(keep, t.Center, range, out Collider[] found); // worker results, else now
            bool borrowed = n >= 0;
            if (n < 0) { n = CollectStaticHits(t.Center, range); found = Hits; }
            if (s_sharedGeometry)
            {
                for (int i = 0; i < n; i++)
                {
                    Collider c = found[i];
                    if (c == null) continue;
                    if (!s_captureRoots.TryGetValue(c, out Transform root))
                    {
                        root = c.transform.root;
                        s_captureRoots.Add(c, root);
                    }
                    Roots.Add(root);
                }
            }
            else
                for (int i = 0; i < n; i++)
                    if (found[i] != null)
                        Roots.Add(found[i].transform.root);
            if (borrowed) ReturnSearchBuffer(found);
            Roots.Add(t.Light.transform.root);
            AddColliderless(t.Center, range); // what the search can't find (Scenery)
            // A light doesn't shade its own model (an item's glow its item or
            // the stand holding it), except fires meant to.
            Component own = OwnShades(t) ? null : OwnPart(t); // taken out of the lists in End
            pr.Own=own;pr.Center=t.Center;pr.Range=range;
            pr.Roots.AddRange(Roots);

        }

        // Sorts objects in reach into the lists until the time given; true when all are done.
        private static bool Step(Prep pr, long until)
        {
            WearVisualCycle.Interrupt();
            while (pr.Next < pr.Roots.Count)
            {
                Transform root = pr.Roots[pr.Next++];
                if (root != null) SortRoot(pr.P, root);
                if (until != long.MaxValue && System.Diagnostics.Stopwatch.GetTimestamp() > until) return pr.Next >= pr.Roots.Count;
            }
            return true;
        }

        private static void End(Prep pr, Tracked t)
        {
            Tracked into = pr.P;
            Component own = pr.Own;
            // The replacement camera hides own-piece renderers via Hide, but its untagged-material
            // and two-sided-sheet command-buffer passes bypass that. Exclude only the owning piece
            // in those paths too, and ONLY for lights that did not cast shadows in vanilla. All
            // other geometry (nearby walls, door frames, beams) continues to occlude.
            if (own != null)
            {
                Transform ownTransform = own.transform;
                into.Sheets.RemoveAll(r => r != null && r.transform.IsChildOf(ownTransform));
                RemoveOwnPairs(into.Explicit, into.ExplicitSub, ownTransform);
                RemoveOwnPairs(into.Direct, into.DirectSub, ownTransform);
            }
            FindProxies(into);
            if (into != t)
            {
                // spread over frames into a copy: its lists replace the light's now
                SwapList(ref t.Explicit, ref into.Explicit);
                SwapList(ref t.ExplicitSub, ref into.ExplicitSub);
                SwapList(ref t.Direct, ref into.Direct);
                SwapList(ref t.DirectSub, ref into.DirectSub);
                SwapList(ref t.Sheets, ref into.Sheets);
                SwapList(ref t.ProxyMeshes, ref into.ProxyMeshes);
                SwapList(ref t.ProxyMatrices, ref into.ProxyMatrices);
                t.NearProxies = into.NearProxies;
            }
            t.ListsReady = true;
            // what was placed or changed meanwhile is in these lists (PatchPrep)
            t.AddedRoots.Clear();
            t.ProxiesStale = false;
        }

        // Stable in-place compaction: preserve draw order and renderer/submesh pairing.
        private static void RemoveOwnPairs<T>(List<Renderer> renderers, List<T> submeshes, Transform own)
        {
            int write = 0, count = renderers.Count;
            Renderer previous = null;
            bool remove = false;
            for (int read = 0; read < count; read++)
            {
                Renderer r = renderers[read];
                if (!ReferenceEquals(r, previous))
                {
                    previous = r;
                    remove = r != null && r.transform.IsChildOf(own);
                }
                if (remove) continue;
                if (write != read) { renderers[write] = r; submeshes[write] = submeshes[read]; }
                write++;
            }
            if (write == count) return;
            renderers.RemoveRange(write, count - write);
            submeshes.RemoveRange(write, count - write);
        }

        private static void SwapList<T>(ref List<T> a, ref List<T> b)
        {
            List<T> old = a; a = b; b = old;
            b.Clear();
        }

        private static readonly List<Material> s_sortMaterials = new List<Material>(4);
        private struct RootPart
        {
            internal Renderer R;
            internal int Sub;
            internal byte Kind; // 0 sheet, 1 tagged/direct, 2 explicit
        }
        private static bool s_sharedGeometry;
        private static readonly Dictionary<Transform, List<RootPart>> s_rootGeometry = new Dictionary<Transform, List<RootPart>>();
        private static readonly Stack<List<RootPart>> s_rootGeometryFree = new Stack<List<RootPart>>();
        private static readonly List<RootPart> s_rootScratch = new List<RootPart>(16);
        private static readonly Dictionary<Collider, Transform> s_captureRoots =
            new Dictionary<Collider, Transform>();
        private struct CaptureItemRange { internal int Start, Count; }
        private static readonly Dictionary<Renderer, CaptureItemRange> s_captureItems =
            new Dictionary<Renderer, CaptureItemRange>();
        private static readonly List<int> s_captureItemSubs = new List<int>(64);

        private static void ClearRootGeometry()
        {
            foreach (var list in s_rootGeometry.Values)
            {
                list.Clear();
                s_rootGeometryFree.Push(list);
            }
            s_rootGeometry.Clear();
            s_captureRoots.Clear();
            s_captureItems.Clear();
            s_captureItemSubs.Clear();
        }
        // One object's renderers into a light's lists: hidden, shown, drawn both-sided or drawn
        // directly (FindCasters, and a piece placed since on its own).
        private static void SortRoot(Tracked t, Transform root)
        {
            // the building preview you're holding is never part of a stored map
            if (Ghosts.Count > 0 && root.GetComponent<Piece>() is Piece ghost && Ghosts.Contains(ghost)) return;
            // every part in batches, as a light already found: nothing to go through (Instancing.NothingToSort)
            if (Instancing.NothingToSort(root)) return;
            int listed = t.Direct.Count + t.Explicit.Count + t.Sheets.Count;
            List<RootPart> parts;
            if (s_sharedGeometry)
            {
                if (!s_rootGeometry.TryGetValue(root, out parts))
                {
                    parts = s_rootGeometryFree.Count != 0 ? s_rootGeometryFree.Pop() : new List<RootPart>(16);
                    ReadRootGeometry(root, parts);
                    s_rootGeometry.Add(root, parts);
                }
            }
            else
            {
                parts = s_rootScratch;
                parts.Clear();
                ReadRootGeometry(root, parts);
            }
            foreach (RootPart p in parts)
            {
                Renderer r = p.R;
                if (r == null) continue;
                if (p.Kind == 0) t.Sheets.Add(r);
                else if (p.Kind == 1)
                {
                    if (Instancing.FacesByReach && (Instancing.FaceBatch(r, p.Sub, out _) >= 0 || Instancing.TakeStill(r, p.Sub))) continue;
                    t.Direct.Add(r); t.DirectSub.Add(p.Sub);
                }
                else { t.Explicit.Add(r); t.ExplicitSub.Add(p.Sub); }
            }
            if (!s_sharedGeometry) parts.Clear();
            if (t.Direct.Count + t.Explicit.Count + t.Sheets.Count == listed) Instancing.SortedNothing(root);
        }

        private static void ReadRootGeometry(Transform root, List<RootPart> parts)
        {
            ReadRootGeometryCore(root, parts);
        }

        private static void ReadRootGeometryCore(Transform root, List<RootPart> parts)
        {
            // Rugs and carpets lie flat on the floor: their shadow is only
            // jagged edges on the boards beneath. Characters are drawn
            // into the moving map, never baked into this one.
            bool flat = IsRug(root.name) || root.GetComponent<Character>() != null;
            // Even before GatherCasters discovers a newly dropped item,
            // its item root must never sneak into a static shadow map.
            bool looseItem = root.GetComponent<ItemDrop>() != null;
            if (flat || looseItem) { Renderers.Clear(); return; }
            root.GetComponentsInChildren(false, Renderers);
            foreach (Renderer r in Renderers)
            {
                if (r.forceRenderingOff && (!Instancing.Owns(r) || FarLandsLink.Hides(r))) // batched pieces are still drawn here directly, unless FarLands hides them
                    continue;
                // Left out: a machine's moving parts, a swinging door's and felled logs (the moving maps
                // draw them), items (drawn on their own), rugs, see-through ones, ones set not to cast,
                // and lower-detail models (always the full-detail one: the spice rack's herbs and frame).
                if (MachineHidden.Contains(r) || SwingHidden.Contains(r) || LogHidden.Contains(r) ||
                    StandVisuals.Contains(r) || DropVisuals.Contains(r) ||
                    r.shadowCastingMode == ShadowCastingMode.Off || r is ParticleSystemRenderer ||
                    r is TrailRenderer || r is LineRenderer)
                    continue;
                r.GetSharedMaterials(s_sortMaterials);
                if (SeeThrough(r, s_sortMaterials) || Liquid(r, s_sortMaterials) || FarLod(r)) continue;
                // Use this renderer's material snapshot for all classification.
                if (Sheet(r, s_sortMaterials) && (StaticLayerMask & (1 << r.gameObject.layer)) != 0)
                    parts.Add(new RootPart { R = r, Kind = 0 });
                else
                    AddUntagged(parts, r, s_sortMaterials);
            }
        }

        // Direct static item draw handles colliderless mounted weapons and
        // dropped items on Unity's item layer without expanding the camera
        // mask to include moving items or duplicating their casts.
        private static bool StaticItemEligible(Tracked t, Renderer r)
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) return false;
            return OwnShades(t) || r.transform.root != t.Light.transform.root;
        }

        private static void AddStaticItemRenderer(Tracked t, Renderer r)
        {
            WearVisualCycle.Interrupt();
            // Keep the original item eligibility, including materials that
            // do not explicitly request Unity shadow casting.
            if (!StaticItemEligible(t, r)) return;
            if (s_sharedGeometry)
            {
                if (!s_captureItems.TryGetValue(r, out CaptureItemRange range))
                {
                    int start = s_captureItemSubs.Count;
                    r.GetSharedMaterials(Materials);
                    for (int sub = 0; sub < Materials.Count; sub++)
                    {
                        Material m = Materials[sub];
                        if (m != null && CastsShadow(m)) s_captureItemSubs.Add(sub);
                    }
                    range = new CaptureItemRange { Start = start, Count = s_captureItemSubs.Count - start };
                    s_captureItems.Add(r, range);
                }
                for (int i = range.Start; i < range.Start + range.Count; i++)
                { t.Explicit.Add(r); t.ExplicitSub.Add(s_captureItemSubs[i]); }
                return;
            }
            r.GetSharedMaterials(Materials);
            for (int sub = 0; sub < Materials.Count; sub++)
            {
                Material m = Materials[sub];
                if (m == null || !CastsShadow(m)) continue;
                t.Explicit.Add(r);
                t.ExplicitSub.Add(sub);
            }
        }

        // Only retained for a single synchronous change notification.
        // Eligibility and own-root exclusion remain live per target light.
        private sealed class PlacedPatchParts
        {
            private struct Range { internal Renderer R; internal int Start, Count; }
            private Range[] _ranges = new Range[8];
            private readonly List<int> _subs = new List<int>(8);
            private Renderer[] _renderers;

            internal void Add(Tracked t, Renderer[] renderers)
            {
                if (!ReferenceEquals(_renderers, renderers))
                {
                    Reset();
                    _renderers = renderers;
                    if (_ranges.Length < renderers.Length)
                        System.Array.Resize(ref _ranges, Mathf.NextPowerOfTwo(renderers.Length));
                }
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (!StaticItemEligible(t, r)) continue;
                    Range range = _ranges[i];
                    if (range.Start == 0 || !ReferenceEquals(range.R, r))
                    {
                        range.R = r;
                        range.Start = _subs.Count + 1;
                        r.GetSharedMaterials(Materials);
                        for (int sub = 0; sub < Materials.Count; sub++)
                        {
                            Material m = Materials[sub];
                            if (m != null && CastsShadow(m)) _subs.Add(sub);
                        }
                        range.Count = _subs.Count - range.Start + 1;
                        _ranges[i] = range;
                    }
                    int at = range.Start - 1;
                    for (int j = 0; j < range.Count; j++)
                    {
                        t.Explicit.Add(r);
                        t.ExplicitSub.Add(_subs[at + j]);
                    }
                }
            }

            internal void Reset()
            {
                if (_renderers != null) System.Array.Clear(_ranges, 0, _renderers.Length);
                _renderers = null; _subs.Clear();
            }
        }
        private static readonly Stack<PlacedPatchParts> s_placedPatchFree = new Stack<PlacedPatchParts>();

        // The replacement camera only draws shaders tagged Opaque or
        // TransparentCutout (as Unity's shadows only draw shaders with a
        // shadow pass). Submeshes with other shaders (some modded pieces) are
        // drawn directly instead, as solid.
        private static void AddUntagged(List<RootPart> parts, Renderer r, List<Material> mats)
        {
            if ((StaticLayerMask & (1 << r.gameObject.layer)) == 0)
                return;
            for (int i = 0; i < mats.Count; i++)
            {
                Material m = mats[i];
                if (m == null) continue;
                // what a camera with the replacement shader drew (Opaque, TransparentCutout): all of it
                if (Tagged(m))
                {
                    parts.Add(new RootPart { R = r, Sub = i, Kind = 1 });
                }
                else if (CastsShadow(m)) parts.Add(new RootPart { R = r, Sub = i, Kind = 2 });
            }
        }

        private static readonly Dictionary<Material, bool> TagCache = new Dictionary<Material, bool>();

        private static bool Tagged(Material m)
        {
            if (!TagCache.TryGetValue(m, out bool tagged))
            {
                string tag = m.GetTag("RenderType", true, "");
                TagCache[m] = tagged = tag == "Opaque" || tag == "TransparentCutout";
            }
            return tagged;
        }

        internal static int StaticLayerMask;

        // Effects and glass (a portal's swirl, particles) don't cast in
        // Unity's shadows either, even when their shader claims to be opaque.
        internal static bool SeeThrough(Renderer r, List<Material> mats = null)
        {
            if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer)
                return true;
            // As Unity's shadows: only materials with a shadow pass cast,
            // whatever their queue (a banner, hanging herbs). Only when none
            // has one: a window's frame still casts.
            if (mats == null) { r.GetSharedMaterials(Materials); mats = Materials; }
            if (mats.Count == 0)
                return false;
            foreach (Material m in mats)
                if (m == null || CastsShadow(m))
                    return false;
            return true;
        }

        // Tar (Custom/Tar, the tar pits' pools): a black liquid, left out of the maps like water.
        private static bool Liquid(Renderer r, List<Material> mats = null)
        {
            if (mats == null) { r.GetSharedMaterials(Materials); mats = Materials; }
            foreach (Material m in mats)
                if (m != null && m.shader.name == "Custom/Tar")
                    return true;
            return false;
        }

        // A flat mesh (a banner, a hanging bundle of herbs, a painting): drawn
        // two-sided in the game, it has no back of its own, so the midpoint
        // maps would let light through it near anything behind.
        private static readonly Dictionary<Mesh, bool> SheetCache = new Dictionary<Mesh, bool>();

        // Flat ground is no sheet: it casts through its own shadow pass (RippleWay).
        private static bool Sheet(Renderer r, List<Material> mats = null)
        {
            if (mats == null) { r.GetSharedMaterials(Materials); mats = Materials; }
            foreach (Material m in mats)
                if (m != null && Tessellated(m))
                    return false;
            Mesh mesh = r is SkinnedMeshRenderer smr ? smr.sharedMesh : r.GetComponent<MeshFilter>() is MeshFilter mf ? mf.sharedMesh : null;
            if (mesh == null)
                return false;
            if (!SheetCache.TryGetValue(mesh, out bool sheet))
            {
                Vector3 e = mesh.bounds.size;
                SheetCache[mesh] = sheet = Mathf.Min(e.x, Mathf.Min(e.y, e.z)) < 0.03f * Mathf.Max(e.x, Mathf.Max(e.y, e.z));
            }
            return sheet;
        }

        private static readonly Dictionary<Material, bool> CasterCache = new Dictionary<Material, bool>();

        // The shadow pass often comes from a fallback shader, which a
        // material can't be asked about: opaque or cutout ones cast, and
        // see-through ones with a cutoff (a banner, hanging herbs).
        private static bool CastsShadow(Material m)
        {
            if (!CasterCache.TryGetValue(m, out bool casts))
                CasterCache[m] = casts = m.renderQueue <= 2500 || Tagged(m) || m.HasProperty("_Cutoff");
            return casts;
        }

        private static readonly List<Material> Materials = new List<Material>();

        private static bool IsRug(string name) =>
            name.StartsWith("rug_", System.StringComparison.Ordinal) || name.IndexOf("carpet", System.StringComparison.OrdinalIgnoreCase) >= 0;

        private static readonly AccessTools.FieldRef<LightFlicker, Vector3> FlickerBase =
            AccessTools.FieldRefAccess<LightFlicker, Vector3>("m_basePosition");

        // As in vanilla: a light with Unity shadows is shaded by its own piece
        // past its near plane (a hearth's rim). One without (a sconce, a
        // jack-o-turnip, an item's glow) skips its own model.
        // An item's light never: some (Brenna's trophy) reuse the carried torch's flame, whose
        // 1.47 m near plane was made to clear the hand holding it and left a 2 m light nothing to shade.
        // A renderer only in a far LOD level of its LOD group (not in LOD 0). The camera
        // pass gets LOD 0 by the forced bias, but the explicit and two-sided passes draw
        // every renderer they're given, so these are left out there: the spice rack's
        // simplified model (flat cards) was being drawn over its detailed one.
        // Asked for every renderer in a light's reach each time it searches (thousands at a base), and
        // GetLODs makes a new array each call: worked out once per renderer and kept (a piece's LOD
        // setup never changes; ids aren't reused in a session).
        private static readonly List<LODGroup> s_lodGroups = new List<LODGroup>();
        private static readonly Dictionary<int, bool> FarLods = new Dictionary<int, bool>(4096);
        private static bool FarLod(Renderer r)
        {
            int id = r.GetInstanceID();
            if (FarLods.TryGetValue(id, out bool far)) return far;
            if (FarLods.Count >= 1 << 16) FarLods.Clear();
            r.GetComponentsInParent(true, s_lodGroups);
            if (s_lodGroups.Count > 0)
            {
                LOD[] lods = s_lodGroups[0].GetLODs();
                // every renderer of this group at once: the rest of it is asked about next
                for (int i = 0; i < lods.Length; i++)
                    foreach (Renderer l in lods[i].renderers)
                        if (l != null)
                        {
                            int lid = l.GetInstanceID();
                            if (i == 0) FarLods[lid] = false; // in LOD 0: never far
                            else if (!FarLods.ContainsKey(lid)) FarLods[lid] = lods.Length >= 2;
                        }
            }
            if (!FarLods.TryGetValue(id, out far)) FarLods[id] = far = false;
            return far;
        }

        private static bool OwnShades(Tracked t) =>
            !t.Item && (t.OriginalShadowLod || t.OriginalShadows != LightShadows.None);

        // What a light doesn't shade itself with: its item (and the stand holding it), its piece,
        // or a loose item's whole object.
        private static Component OwnPart(Tracked t)
        {
            if (t.Tiny) return t.Light.transform.root;
            Piece p = t.Light.GetComponentInParent<Piece>();
            if (p != null) return p;
            if (t.Item) return t.Light.transform.root;
            // The same torches placed by the world, not built (the crypt's green ground torches,
            // CastleKit_*): no Piece, but their own saved object. Not a whole dungeon or location
            // the light happens to sit in.
            ZNetView nv = t.Light.GetComponentInParent<ZNetView>();
            if (nv != null && nv.GetComponent<DungeonGenerator>() == null && nv.GetComponent<Location>() == null)
                return nv;
            return null;
        }

        // Preserve vanilla's authored self-shadowing and near plane for any
        // light that already casts shadows in the unmodified game.
        // For lights WLO uniquely gives shadows to, exclude the light's own
        // piece by identity (FindCasters), NOT by removing all objects inside
        // an arbitrary near-plane radius. A tiny positive camera clip is
        // still required for depth projection; it is not a self-shadow margin.
        private static float NearPlane(Tracked t) => OwnShades(t)
            ? Mathf.Max(0.05f, t.OriginalShadowNearPlane) : 0.05f;

        // Inside the near plane, walls and floors block by their colliders:
        // plain boxes, no stones or ledges to cast shadows, and the wall a
        // sconce hangs on still stops its light reaching the room behind.
        // Not the light's own piece, one it sits inside (a hearth) or doors
        // (they swing; the moving maps draw them).
        private static Collider[] ProxyHits = new Collider[64];
        private static int CollectProxyHits(Vector3 center, float near)
        {
            int n;
            while (true)
            {
                n = Physics.OverlapSphereNonAlloc(center, near, ProxyHits,
                    StaticLayerMask, QueryTriggerInteraction.Ignore);
                if (n < ProxyHits.Length) return n;
                if (ProxyHits.Length >= 4096)
                {
                    if (OverflowReports++ < 8)
                        Plugin.Log.LogWarning("[near-proxies] collider limit 4096 reached.");
                    return n;
                }
                System.Array.Resize(ref ProxyHits, ProxyHits.Length * 2);
            }
        }
        private static Mesh _cube;

        private static void AddProxy(Tracked t, Collider c)
        {
            if (_cube == null)
            {
                GameObject g = GameObject.CreatePrimitive(PrimitiveType.Cube);
                _cube = g.GetComponent<MeshFilter>().sharedMesh;
                Object.Destroy(g);
            }
            if (c is BoxCollider box)
            {
                t.ProxyMeshes.Add(_cube);
                t.ProxyMatrices.Add(box.transform.localToWorldMatrix * Matrix4x4.TRS(box.center, Quaternion.identity, box.size));
            }
            else if (c is MeshCollider mc && mc.sharedMesh != null)
            {
                t.ProxyMeshes.Add(mc.sharedMesh);
                t.ProxyMatrices.Add(mc.transform.localToWorldMatrix);
            }
        }

        private static void FindProxies(Tracked t)
        {
            WearVisualCycle.Interrupt();
            t.ProxyMeshes.Clear();
            t.ProxyMatrices.Clear();
            float near = NearPlane(t);
            if (near <= 0.06f) { t.NearProxies = 0; return; }
            int n = CollectProxyHits(t.Center, near);
            if (n == 0) { t.NearProxies = 0; return; }
            Component own = OwnPart(t);
            Transform ownT = own != null ? own.transform : t.Light.transform.root;
            for (int i = 0; i < n; i++)
            {
                Collider c = ProxyHits[i];
                if (c == null || c.transform.IsChildOf(ownT) || c.GetComponentInParent<Door>() != null)
                    continue;
                // ClosestPoint is unsupported by Unity for non-convex MeshColliders
                // and several other collider classes. These can still provide
                // valid near-plane proxy meshes, so skip only the unsupported
                // point test rather than losing their shadows.
                bool validClosestPoint = c is BoxCollider || c is SphereCollider ||
                    c is CapsuleCollider || c is MeshCollider mc && mc.convex;
                if (validClosestPoint && (c.ClosestPoint(t.Center) - t.Center).sqrMagnitude < 1e-6f)
                    continue;
                AddProxy(t, c);
            }
            t.NearProxies = t.ProxyMeshes.Count;
        }

        private static readonly AccessTools.FieldRef<LightLod, float> BaseRange =
            AccessTools.FieldRefAccess<LightLod, float>("m_baseRange");

        private static float Range(Tracked t)
        {
            if (t == null || t.Light == null) return 0f;
            float r = t.Lod != null ? BaseRange(t.Lod) : 0f;
            return r > 0f ? r : t.Light.range;
        }

        private static Vector3 RestingPosition(Light light) =>
            light.transform.parent != null
                ? light.transform.parent.TransformPoint(BasePosition(light))
                : light.transform.position;

        private static Vector3 BasePosition(Light light)
        {
            LightFlicker flicker = light.GetComponent<LightFlicker>();
            return flicker != null ? FlickerBase(flicker) : light.transform.localPosition;
        }
    }
}
