using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // ---- Moving casters ----

        private static readonly List<int> DynCandidates = new List<int>();
        private static readonly int[] DynFaces = new int[MaxSlots];
        private static readonly int[] DynDraw = new int[MaxSlots];
        private static readonly int[] DynFaceHash = new int[MaxSlots * 6];
        private static readonly int[] DynFaceLp = new int[MaxSlots * 6];
        private readonly int[] _faceLp = new int[MaxSlots * 6];
        private static readonly int[] FaceHashNow = new int[6];
        // The same per face over only what isn't redrawn every frame: unchanged, a face only needs
        // the part where the moving things are (and were) redrawn.
        private static readonly int[] StableHashNow = new int[6];
        private static readonly int[] DynFaceStable = new int[MaxSlots * 6];
        private readonly int[] _faceStable = new int[MaxSlots * 6];
        private static readonly int[] DynPartial = new int[MaxSlots];
        // Faces with a character in them: redrawn whole. A character's skinned parts (a cape's
        // cloth, simulated after the model is posed) go outside the bounds Unity keeps for them, and
        // a face redrawn only over its casters' bounds left their swing outside uncleared: the cape
        // smeared across the map. The GPU redraws the whole face; nothing more on the CPU.
        private static readonly int[] DynCharFaces = new int[MaxSlots];
        private readonly RectInt[] _dynVolRect = new RectInt[MaxSlots * 6]; // where the moving things were drawn last
        private readonly int[] _faceHash = new int[MaxSlots * 6]; // per moving face, as of its last draw
        private static readonly Vector3[] DynOrigin = new Vector3[MaxSlots];

        private void LateUpdate()
        {
            long t0 = Timing.Start(), b0 = _benchSampling ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            SearchRead(); // last frame's worker-thread search (ShadowCache.Jobs)
            if (s_newLights.Count > 0) LightsTogether();
            if (s_strongestThisFrame) { s_strongestThisFrame = false; FinishStrongest(); }
            LateUpdateWork();
            SearchSchedule();
            Timing.Stop(Timing.Part.Late, t0);
            if (b0 != 0L) _benchCpuTicks += System.Diagnostics.Stopwatch.GetTimestamp() - b0;
        }

        private void LateUpdateWork()
        {
            // Turning the camera brings other lights on screen: re-rank the
            // slots now instead of at the next 1 s Reassign.
            Camera view = Utils.GetMainCamera();
            bool reassignedForTurn = false;
            if (_active && view != null && Time.time >= _nextTurnReassign && Vector3.Dot(view.transform.forward, _lastForward) < TurnDot && !Loading())
            {
                _nextTurnReassign = Time.time + 0.25f;
                Reassign();
                reassignedForTurn = true;
            }
            else if (_active && view != null && Time.time >= _nextTurnReassign && !Loading() &&
                     (view.transform.position - _lastReassignEye).sqrMagnitude > MovedReassign * MovedReassign)
            {
                _nextTurnReassign = Time.time + 0.25f;
                Reassign();
                reassignedForTurn = true;
            }
            // Also catches the end of a teleport the frame it happens.
            bool loading = Loading();
            if (_reassignSoon)
            {
                _reassignSoon = false;
                if (!reassignedForTurn && _active && (loading || TeleportStreaming()))
                    Reassign();
            }
            SeenRead(); // machines behind walls (Machines.cs)
            if (_finishNow) { _finishNow = false; FinishAllNow(); _finishWhileScreen = true; } // arrived from a teleport
            else if (_finishWhileScreen) FinishWhileScreen();
            if (Swings.Count > 0)
                UpdateSwings();
            if (Placements.Count > 0)
                UpdatePlacements();
            UpdateStandHandoffs(); // Dropped items no longer need a static-map handoff.
            if (!_active || !Plugin.UseShader.Value || !Plugin.CachedShadows ||
                _dynMaps == null || _movScratch == null ||
                _slots.Length == 0)
                return;
            List<Character> characters = Character.GetAllCharacters();
            // Reuse the main camera already acquired earlier in this callback.
            Camera main = view;
            if (main == null)
                return;

            // A slotted light that has moved away from where its map was made
            // (a light on a ship, a carried light) re-renders.
            foreach (Tracked t in _slots)
            {
                if (t == null || t.Light == null)
                    continue;
                // A dropped item still rolling: no shadows while it moves (as
                // in vanilla), one render once it has lain still a moment.
                if (t.Body != null && !t.Body.IsSleeping())
                {
                    if (!t.Rolling)
                    {
                        t.Rolling = true;
                        MovingLight(t.Light, true, "rolling");
                    }
                    if (t.Ready || !t.Dirty)
                    {
                        AbortStage(t);
                        t.Ready = false;
                        t.Face = -1;
                        t.Dirty = true;
                        UpdateGlobals();
                        WakeRenders();
                    }
                    t.DirtyAt = Time.time + ItemSettle;
                    continue;
                }
                if (t.Rolling)
                {
                    // Settled: back to the cached map (re-rendered once now).
                    t.Rolling = false;
                    MovingLight(t.Light, false, "settled");
                }
                if (!t.Ready || t.Dirty)
                    continue;
                // A built piece's light never moves by itself: only lights on something with a
                // body are looked at each frame.
                if (!Movable(t))
                    continue;
                // The object the light belongs to moved (a ship, a carried
                // light). Animation inside it (a flame) doesn't count.
                Transform root = t.Light.transform.root;
                if ((root.position - t.RootPos).sqrMagnitude > MovedDistance * MovedDistance ||
                    Quaternion.Angle(root.rotation, t.RootRot) > 2f)
                {
                    // Equipment glow is parented to its character after Awake,
                    // so Register can't see it. Hand it back to vanilla.
                    if (t.Light.GetComponentInParent<Character>() != null)
                    {
                        Release(t); DropKept(t);
                        Unsuppress(t);
                        ByLight.Remove(t.Light);
                        Lights.Remove(t);
                        MovingLight(t.Light, true, "carried");
                        continue;
                    }
                    t.Dirty = true;
                    t.DirtyAt = Time.time;
                    WakeRenders();
                }
            }

            if (Time.frameCount % 60 == 0)
            {
                Items.RemoveAll(it => it == null);
                ReviewResting();
                CleanupDroppedItems();
                ReviewFarItems(main.transform.position);
            }
            Vector3 cameraPosition = main.transform.position;
            // what moving shadows are judged by: you (your character), not where the camera points
            Vector3 focus = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : cameraPosition;
            GeometryUtility.CalculateFrustumPlanes(main, Frustum);
            float farMovingCut = FarMovingCutoff(cameraPosition);
            CollectGatherLights(cameraPosition, farMovingCut);
            long benchGatherAt = _benchSampling ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            // No eligible shadowed light can see moving geometry: there is
            // nothing to gather or spatially bucket. Keep normal item discovery
            // when any ItemDrop exists, since it also owns DropVisuals exclusion
            // for subsequent STATIC cubemap recaches.
            if (GatherLights.Count == 0 && Items.Count == 0)
            {
                Casters.Clear();
                _groupCount = 0;
            }
            else
            {
                GatherCasters(cameraPosition, characters);
                if (_groupCount > 64) BuildMovingGroupGrid(cameraPosition);
            }
            if (_benchSampling)
            {
                _benchGatherTicks += System.Diagnostics.Stopwatch.GetTimestamp() - benchGatherAt;
                _benchGroups += _groupCount;
            }
            long benchHashAt = _benchSampling ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            DynCandidates.Clear();
            // Count newly requested physical cubes as candidates are already
            // gathered. On streaming into a dense base, reserve capacity
            // ONCE instead of 4->8->16->32 allocations/copies this frame.
            int newNearCubes = 0, newFarCubes = 0;
            bool releasedAnyMovingMaps = false;
            // Nothing moving in any light's reach: nothing to check light by light this frame; a
            // moving shadow still up from before is taken down (out of view too: it would show
            // the old one when turned to).
            bool idle = _groupCount == 0;
            if (idle) releasedAnyMovingMaps = TakeDownMoving();
            for (int sl = 0; !idle && sl < _slots.Length; sl++)
            {
                DynFaces[sl] = 0;
                Tracked t = _slots[sl];
                if (t == null || !t.Ready || t.Light == null || !t.Light.isActiveAndEnabled)
                    continue;
                // Following the flame: drawn from where it is this frame (the
                // shader reads it from there too). Otherwise its resting spot.
                Vector3 lp = !t.FakeFlame ? t.Light.transform.position : t.Center;
                float range = Range(t);
                // Nothing this light reaches is on screen: its moving shadows
                // can wait. A changed hash redraws them once it's back in view.
                if (!GeometryUtility.TestPlanesAABB(Frustum, new Bounds(lp, Vector3.one * (range * 2f))))
                {
                    for (int f = 0; f < 6; f++) _faceHash[sl * 6 + f] = 0;
                    continue;
                }
                int faces = 0;
                // The closest caster's CAMERA distance sets update cadence,
                // regardless of where its light source is located.
                float closestCasterDistanceSq = float.PositiveInfinity;
                float nearestMoving = float.PositiveInfinity; // the nearest thing moving every frame, as a share of the range
                int charFaces = 0;
                for (int f = 0; f < 6; f++) { FaceHashNow[f] = 17; StableHashNow[f] = 17; }
                if (_benchSampling) System.Array.Clear(FaceKindsNow, 0, 6);
                List<int> groupsForLight = _groupsBySlot[sl];
                if (groupsForLight == null)
                    _groupsBySlot[sl] = groupsForLight = new List<int>(16);
                else
                    groupsForLight.Clear();
                // Most lights do not overlap most moving casters. A small,
                // pre-bucketed broadphase gives only potential groups. Groups
                // remain in their original order for identical face hashes.
                // Tiny lights retain their vanilla empty moving caster set.
                // Ultra-distant lights: cached shadows only, no moving maps (pools stay small).
                // Distant lights: only the nearest few get moving shadows (pool ceiling).
                bool noMoving = t.Tiny || sl >= UltraStart ||
                    sl >= _near && (t.Center - cameraPosition).sqrMagnitude > farMovingCut;
                List<int> possibleGroups = !noMoving && _groupCount > 64
                    ? MovingGroupCandidates(lp, range) : null;
                int possibleCount = noMoving ? 0 : possibleGroups == null
                    ? _groupCount : possibleGroups.Count;
                for (int n = 0; n < possibleCount; n++)
                {
                    int g = possibleGroups == null ? n : possibleGroups[n];
                    Group grp = Groups[g];
                    if (!Within(grp, lp, range) || t.Stand != null && ReferenceEquals(grp.Owner, t.Stand))
                        continue;
                    if (grp.Kind == KindMachine && MachineHiddenFrom(grp.Owner, t))
                        continue; // behind its walls from this light (Machines.cs)
                    // Every moving thing in a light's reach is drawn into it, whatever the camera sees:
                    // the on-screen and line-of-sight culls made shadows come and go with where you
                    // looked and how your character stood. What's saved instead goes by distance from
                    // you (how often a light's moving map is redrawn, below), not by view.
                    // Use each renderer's already-gathered world bounds for
                    // exact conservative face COVERAGE instead of hashing the
                    // whole group bounding sphere into unrelated cubemap faces.
                    // DrawMovingDirect uses this same Caster.Faces test. This
                    // cannot exclude a genuine caster: each AABB fits inside
                    // the sphere defined by its extents magnitude.
                    int gf = 0;
                    for (int k = grp.Start, end = grp.Start + grp.Count; k < end; k++)
                    {
                        gf |= Casters[k].Faces(lp);
                        if (gf == 63) break; // all cube faces proven covered
                    }
                    if (_benchSampling)
                    {
                        int oldMask = FacesFor(grp.Center - lp, grp.Radius);
                        int removed = oldMask & ~gf, added = gf & ~oldMask;
                        while (removed != 0) { removed &= removed - 1; _benchCoarseExtraFaceLinks++; }
                        while (added != 0) { added &= added - 1; _benchPreciseAddedFaceLinks++; }
                    }
                    if (gf == 0) continue;
                    groupsForLight.Add(g);
                    if (grp.Volatile) nearestMoving = Mathf.Min(nearestMoving, (grp.Center - lp).magnitude / Mathf.Max(.01f, range));
                    float cameraDistanceSq = (grp.Center - focus).sqrMagnitude;
                    if (cameraDistanceSq < closestCasterDistanceSq)
                        closestCasterDistanceSq = cameraDistanceSq;
                    faces |= gf;
                    if (grp.Character) charFaces |= gf;
                    // Per face: you moving doesn't redraw a face that only
                    // has items lying still.
                    for (int f = 0; f < 6; f++)
                        if ((gf & (1 << f)) != 0)
                        {
                            FaceHashNow[f] = FaceHashNow[f] * 31 + grp.Hash;
                            if (!grp.Volatile) StableHashNow[f] = StableHashNow[f] * 31 + grp.Hash;
                            if (_benchSampling) FaceKindsNow[f] |= grp.Kind;
                        }
                }
                if (faces == 0)
                {
                    // An empty moving map contributes exactly 1.0 to
                    // lighting. Disable it instead of clearing and
                    // converting up to six full-size faces on the GPU.
                    // The next nonempty use starts as a fresh cube and
                    // fully initializes faces (including empty sides).
                    if (_dynFacesLast[sl] != 0 || _dynActive[sl] > 0.5f)
                    {
                        _dynFacesLast[sl] = 0;
                        _dynActive[sl] = 0f;
                        _nativeMovingActive[sl] = 0f;
                        if (!_framePending) FreeDynSlot(sl);
                        releasedAnyMovingMaps = true;
                    }
                    _pickupInvalidFaces[sl] = 0;
                    continue;
                }
                int lpHash = !t.FakeFlame ? Quantize(lp, 500f) : 0;
                int draw = 0, partial = 0;
                for (int f = 0; f < 6; f++)
                {
                    int i = sl * 6 + f;
                    int h = FaceHashNow[f];
                    DynFaceHash[i] = h;
                    DynFaceLp[i] = lpHash;
                    DynFaceStable[i] = StableHashNow[f];
                    if ((faces & (1 << f)) == 0)
                        continue;
                    // Only the flame moved and everything in this face is
                    // still: its shadows barely shift, so every fourth frame.
                    bool still = (_dynFacesLast[sl] & (1 << f)) != 0 && h == _faceHash[i];
                    if (!still || ((_pickupInvalidFaces[sl] & (1 << f)) != 0) ||
                        (lpHash != _faceLp[i] && (Time.frameCount + i) % 4 == 0))
                    {
                        draw |= 1 << f;
                        // only the moving things changed: redraw just their part of the face
                        if ((_dynFacesLast[sl] & (1 << f)) != 0 && StableHashNow[f] == _faceStable[i] &&
                            (_pickupInvalidFaces[sl] & (1 << f)) == 0 && lpHash == _faceLp[i])
                            partial |= 1 << f;
                        if (_benchSampling)
                        {
                            DynFaceKinds[i] = FaceKindsNow[f];
                            DynFaceReasons[i] =
                                (((_dynFacesLast[sl] & (1 << f)) == 0) ? 1 : 0) |
                                (h != _faceHash[i] ? 2 : 0) |
                                (lpHash != _faceLp[i] ? 4 : 0) |
                                (((_pickupInvalidFaces[sl] & (1 << f)) != 0) ? 8 : 0);
                        }
                    }
                }
                // Nothing in range moved since this light's moving map was drawn: keep it.
                if (faces == _dynFacesLast[sl] && draw == 0)
                    continue;
                // Camera-relative LOD for UPDATE FREQUENCY only: near
                // moving shadows always respond this frame, while ones
                // far from view use progressively less GPU work. The map's
                // spatial resolution is never reduced for a distant light.
                int updateEvery = closestCasterDistanceSq < 64f ? 1 :
                    closestCasterDistanceSq < 256f ? 2 :
                    closestCasterDistanceSq < 576f ? 3 :
                    closestCasterDistanceSq < 1024f ? 4 : 5;
                if (nearestMoving < float.PositiveInfinity)
                    updateEvery = Mathf.Max(updateEvery, FaintEvery(nearestMoving));
                // Stand attachment/removal must be instant even if the
                // stand is beyond the camera's normal detail distance.
                if (faces == _dynFacesLast[sl] &&
                    (draw & _pickupInvalidFaces[sl]) == 0 &&
                    Time.frameCount > Mathf.Max(_standChangedFrame, _dropChangedFrame) + 1 &&
                    (Time.frameCount + sl) % updateEvery != 0)
                    continue;
                DynDraw[sl] = draw;
                DynPartial[sl] = partial & ~charFaces;
                DynCharFaces[sl] = charFaces;
                DynFaces[sl] = faces;
                DynOrigin[sl] = lp;
                DynCandidates.Add(sl);
                if (_dynPhysical[sl] < 0 && faces != 0)
                {
                    if (sl < _near) newNearCubes++;
                    else newFarCubes++;
                }
            }

            if (_benchSampling)
            {
                _benchHashTicks += System.Diagnostics.Stopwatch.GetTimestamp() - benchHashAt;
                _benchSamples++;
                _benchCandidates += DynCandidates.Count;
                foreach (int candidate in DynCandidates)
                {
                    int facesDrawn = DynDraw[candidate];
                    while (facesDrawn != 0)
                    {
                        int bit = facesDrawn & -facesDrawn;
                        int f = 0;
                        while ((1 << f) != bit) f++;
                        int index = candidate * 6 + f;
                        int kind = DynFaceKinds[index], reason = DynFaceReasons[index];
                        if ((kind & KindCharacter) != 0) _benchCharacterFaces++;
                        if ((kind & KindSwing) != 0) _benchSwingFaces++;
                        if ((kind & KindMachine) != 0) _benchMachineFaces++;
                        if ((kind & KindDrop) != 0) _benchDropFaces++;
                        if ((kind & KindGhost) != 0) _benchGhostFaces++;
                        if ((kind & KindStand) != 0) _benchStandFaces++;
                        if ((reason & 1) != 0) _benchNewFaces++;
                        if ((reason & 2) != 0) _benchChangedHashFaces++;
                        if ((reason & 4) != 0) _benchMovingLightFaces++;
                        if ((reason & 8) != 0) _benchPickupFaces++;
                        facesDrawn &= facesDrawn - 1;
                        _benchFaces++;
                    }
                }
            }
            // No changed casters: skip building and submitting an empty
            // command buffer. Static map contents remain untouched.
            if (DynCandidates.Count == 0)
            {
                if (releasedAnyMovingMaps)
                {
                    UploadDynActive();
                    UploadNativeMovingActive();
                }
                return;
            }
            // GPU pool growth can involve gigabytes of texture copies with
            // full-size faces. Batch newly needed
            // physical cubes per tier to avoid repeated growth/copies in
            // the SAME frame after teleporting into a densely lit area.
            // Allocate/retain a physical cube only for a light with active
            // moving casters; completed faces are never downsampled.
            _movingDenied.Clear();
            for (int k = DynCandidates.Count - 1; k >= 0; k--)
            {
                int logical = DynCandidates[k];
                if (DynFaces[logical] != 0 && !EnsureDynSlot(logical))
                    _movingDenied.Add(logical);
            }
            // The pool is at its cap: nearer lights first, each may take a further light's map.
            bool evicted = false;
            if (_movingDenied.Count > 0)
            {
                Vector3 cam = cameraPosition;
                s_sortCam = cam;
                s_sortSlots = _slots;
                _movingDenied.Sort(NearerFirst);
                foreach (int sl in _movingDenied)
                    if (EvictFurther(sl, cam)) { evicted = true; EnsureDynSlot(sl); }
                // whoever ends up without a cube (denied, or evicted this frame) isn't drawn
                for (int k = DynCandidates.Count - 1; k >= 0; k--)
                    if (DynFaces[DynCandidates[k]] != 0 && _dynPhysical[DynCandidates[k]] < 0)
                        DynCandidates.RemoveAt(k);
            }
            if (DynCandidates.Count == 0)
            {
                if (evicted) { UploadDynActive(); UploadNativeMovingActive(); }
                return;
            }
            // Recorded now, run when the main camera starts its frame: by then
            // the game has skinned this frame's poses, so shadows use the pose
            // you see, not last frame's.
            if (_frameCb == null)
                _frameCb = new CommandBuffer { name = "WireMovingShadows" };
            _frameCb.Clear();
            s_entryCount = 0; _slotUsed = 0;
            for (int k = 0; k < DynCandidates.Count; k++)
            {
                int sl = DynCandidates[k];
                Tracked t = _slots[sl];
                int faces = DynFaces[sl];
                DynTarget(sl, out RenderTexture dynMaps, out int pl);
                // Drawn into the scratch cube and converted into the depth array right
                // after, in the same command buffer, before the next light draws there.
                RenderTexture drawMaps = _movScratch;
                const int drawBase = 0;
                int draw = DynDraw[sl];
                bool nativeMoving = EnsureNativeMovingTier(sl < _near);
                if (nativeMoving && _dynFacesLast[sl] == 0)
                    InitNativeMovingSlot(t, pl);
                for (int f = 0; f < 6; f++)
                    if ((draw & (1 << f)) != 0)
                    {
                        _faceHash[sl * 6 + f] = DynFaceHash[sl * 6 + f];
                        _faceLp[sl * 6 + f] = DynFaceLp[sl * 6 + f];
                        _faceStable[sl * 6 + f] = DynFaceStable[sl * 6 + f];
                    }
                // Faces drawn last frame but not now are cleared; when a slot
                // starts using its moving map, all its other faces are too.
                int toClear = (faces != 0 && _dynFacesLast[sl] == 0 ? 63 : _dynFacesLast[sl]) & ~faces;
                // The batch: each face this light touches gets its own scratch slot; drawn together
                // with the other lights' (FlushBatch) once the slots run out or the frame's lights are done.
                if (Batching)
                {
                    int need = 0;
                    for (int f = 0; f < 6; f++) if (((draw | toClear) & (1 << f)) != 0) need++;
                    if (_slotUsed + need > _movScratch.volumeDepth) FlushBatch();
                    for (int f = 0; f < 6; f++) _faceSlot[sl * 6 + f] = ((draw | toClear) & (1 << f)) != 0 ? _slotUsed++ : f;
                }
                if (draw != 0)
                    DrawMovingDirect(t, draw, DynOrigin[sl], sl * 6, _dynFacesLast[sl] == 0, _dynFacesLast[sl] == 0 ? 0 : DynPartial[sl]);
                for (int f = 0; f < 6; f++)
                    if ((toClear & (1 << f)) != 0)
                    {
                        // RGHalf requires BOTH front and back channels to equal
                        // the empty-distance sentinel, not (60000, 0).
                        if (_combine == null)
                            _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };
                        _frameCb.SetRenderTarget(new RenderTargetIdentifier(drawMaps, 0, CubemapFace.Unknown, FaceSlice(sl * 6, f)));
                        _frameCb.DrawProcedural(Matrix4x4.identity, _combine, 2, MeshTopology.Triangles, 3);
                        _dynRect[sl * 6 + f] = default;
                    }
                if (nativeMoving)
                {
                    int dirtyFaces = draw | toClear;
                    for (int f = 0; f < 6; f++)
                        if ((dirtyFaces & (1 << f)) != 0)
                        {
                            // Cleared faces and camera-drawn faces update the
                            // entire cubemap side. Only direct draws have a
                            // provably complete changed-pixel rectangle.
                            bool drawn = (draw & (1 << f)) != 0 && (toClear & (1 << f)) == 0;
                            RectInt touched = drawn
                                ? _nativeMovingTouched[sl * 6 + f] : default;
                            // A drawn face with nothing drawn on it this time has no
                            // new pixels in the scratch cube (what's there is another light's).
                            if (drawn && (touched.width <= 0 || touched.height <= 0))
                                continue;
                            // batched: after the batch's draws (FlushBatch)
                            if (Batching) s_jobs.Add(new Job { T = t, Slice = FaceSlice(sl * 6, f), Cube = pl, Face = f, Touched = touched });
                            else QueueNativeMovingFace(t, drawMaps, drawBase + f, pl, f, touched);
                        }
                }
                _nativeMovingActive[sl] = nativeMoving && !_nativeMovingFailed && faces != 0 ? 1f : 0f;
                _nativeMovingInvRanges[sl] = 1f / Mathf.Max(1f, Range(t));
                _dynFacesLast[sl] = faces;
                _dynActive[sl] = faces != 0 ? 1f : 0f;
                // The cached moving map now contains the result of this pickup.
                _pickupInvalidFaces[sl] = 0;
            }
            if (Batching) { FlushBatch(); UploadEntries(); }
            _framePending = true;
            UploadDynActive();
            UploadNativeMovingActive();
            UploadNativeMovingRanges();
        }

        // New shadows fade in over a second, like vanilla's LightLod does.
        private void Update()
        {
            if (s_strongestPending && Time.frameCount >= s_removedFrame + 2) { s_strongestPending = false; FinishStrongest(); } // a removal, a frame later than it could be
            if (_wakeAtFrame != 0 && Time.frameCount >= _wakeAtFrame) { _wakeAtFrame = 0; WakeRenders(); }
            bool changed = false;
            foreach (Tracked t in _slots)
            {
                if (t == null || !t.Ready || t.Fade >= 1f)
                    continue;
                t.Fade = Mathf.Min(1f, t.Fade + Time.deltaTime);
                changed = true;
            }
            if (changed)
                UpdateGlobals();
        }

        // Moving casters drawn straight into the map, no camera: only their
        // own renderers, so nothing else in range is culled or considered.
        private static readonly Vector3[] FaceForward =
        {
            Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back
        };
        private static readonly Vector3[] FaceUp =
        {
            Vector3.down, Vector3.down, Vector3.forward, Vector3.back, Vector3.down, Vector3.down
        };
        // Only six cubemap orientations exist. Avoid allocating quaternions
        // and inverting TRS matrices during every moving shadow redraw.
        private static readonly Matrix4x4[] FaceViewBasis = BuildFaceViews();
        private static Matrix4x4[] BuildFaceViews()
        {
            Matrix4x4[] views = new Matrix4x4[6];
            for (int f = 0; f < 6; f++)
                views[f] = Matrix4x4.TRS(Vector3.zero,
                    Quaternion.LookRotation(FaceForward[f], FaceUp[f]),
                    new Vector3(1f, 1f, -1f)).inverse;
            return views;
        }
        private CommandBuffer _frameCb;
        private bool _framePending;
        // One-shot benchmark diagnostic. Does not change regular rendering,
        // caster discovery, cached/static shadow passes or shader sampling.
        // Only skips executing the already-recorded moving GPU buffer during
        // the named diagnostic test window. No new per-frame work.
        private bool _benchmarkSkipMovingGpu;
        internal static void BenchmarkSkipMovingGpu(bool skip)
        {
            ShadowCache c = Instance;
            if (c == null || c._benchmarkSkipMovingGpu == skip) return;
            c._benchmarkSkipMovingGpu = skip;
            if (!skip)
                c.InvalidateMovingFaces(); // refresh all stale faces on return
        }

        private void OnEnable() => Camera.onPreCull += RunFrame;
        private void OnDisable() => Camera.onPreCull -= RunFrame;

        private void RunFrame(Camera cam)
        {
            long t0 = Timing.Start(), b0 = _benchSampling ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            RunFrameCore(cam);
            Timing.Stop(Timing.Part.Frame, t0);
            if (b0 != 0L) _benchCpuTicks += System.Diagnostics.Stopwatch.GetTimestamp() - b0;
        }
        private void RunFrameCore(Camera cam)
        {
            // Any camera using the deferred shader (including a modded
            // secondary camera) must never read stale cube indices. Flushing
            // before the main-camera check costs nothing when unchanged.
            UploadDynPhysical();
            if (Plugin.UseShader.Value) PrepareReceiverProjection(cam);
            if (cam != Utils.GetMainCamera())
                return;
            // Right before rendering, after anything (other mods too) has
            // moved the lights this frame.
            UploadLightPositions();
            long tt = Timing.Start(); TiledFrame(cam); LitFrame(cam); Occlusion.Frame(cam); Timing.Stop(Timing.Part.Tiled, tt); // every known point light in one pass (ShadowCache.Tiled; weather particles: ShadowCache.Particles)
            if (!_framePending)
                return;
            _framePending = false;
            // Diagnostic only: the rest of WLO and the shader still run.
            // No shadow-map draw/copy/convert commands reach the GPU.
            if (!_benchmarkSkipMovingGpu)
            {
                Graphics.ExecuteCommandBuffer(_frameCb);
            }
        }
        private Material _distMaterial;


        private static readonly Dictionary<Character, Renderer[]> CharacterRenderers = new Dictionary<Character, Renderer[]>();

        // Native VisEquipment.UpdateLodgroup runs ONLY when an equipped item
        // actually changes (VisEquipment.UpdateEquipmentVisuals' changed flag).
        // Previously this renderer array stayed stale for the character's
        // entire lifetime after its first sword/armor/hair attachment.
        internal static void EquipmentVisualChanged(VisEquipment visual)
        {
            if (visual == null) return;
            Character c = visual.GetComponentInParent<Character>();
            if (c != null)
            {
                CharacterRenderers.Remove(c);
                ItemCutsOf.Clear(); // its parts may have other materials now
                return; // characters belong to the moving map, never static
            }
            // Armor stands and other non-character equipment displays are
            // static pieces. A changed visual invalidates nearby static faces
            // once, at the native equipment-change event, not every frame.
            Piece p = visual.GetComponentInParent<Piece>();
            if (p != null) PieceChanged(p.transform.position, 0f, p);
        }

        // Partial faces: only what moves changed. The part of the face where the moving things are now
        // and were last frame is cleared, and everything that overlaps it is drawn again (still things
        // included, so nothing is cut). The rest of the face keeps what it had. A whole face otherwise.
        private bool DrawMovingDirect(Tracked t, int faces, Vector3 lp, int rectBase, bool firstUse, int partialFaces)
        {
            if (_distMaterial == null)
                _distMaterial = new Material(DistanceShader) { hideFlags = HideFlags.HideAndDontSave };
            if (_combine == null)
                _combine = new Material(CombineShader) { hideFlags = HideFlags.HideAndDontSave };
            RenderTexture maps = _movScratch;
            // One min-blended pass per moving cubemap face.

            LightCasters.Clear();
            LightCasterFaces.Clear();
            // Membership and distance checks were already performed during
            // hash construction above (same frame, same light and radius).
            // Reusing that list avoids _groupCount repeated tests per light,
            // including the worst dense-base / post-teleport scenes.
            List<int> groupsForLight = _groupsBySlot[t.Slot];
            for (int n = 0; n < groupsForLight.Count; n++)
            {
                Group grp = Groups[groupsForLight[n]];
                for (int k = grp.Start; k < grp.Start + grp.Count; k++)
                {
                    // Skip casters with no overlap with the faces actually
                    // requested for this light. This preserves every draw
                    // and avoids carrying irrelevant geometry into 6 passes.
                    int mask = Casters[k].Faces(lp) & faces;
                    if (mask == 0) continue;
                    LightCasters.Add(k);
                    LightCasterFaces.Add(grp.Volatile ? mask | VolatileBit : mask);
                }
            }

            float near = NearPlane(t);
            // Cube faces are stored turned 180 degrees from a camera image
            // (RenderToCubemap does this itself). The distance shader draws
            // both sides, so the flipped winding doesn't matter.
            Matrix4x4 proj = GL.GetGPUProjectionMatrix(Matrix4x4.Scale(new Vector3(-1f, -1f, 1f)) * Matrix4x4.Perspective(90f, 1f, near, Mathf.Max(1f, Range(t))), true);
            _frameCb.SetGlobalVector(CenterId, lp);
            Matrix4x4 cpuProj = Matrix4x4.Scale(new Vector3(-1f, -1f, 1f)) * Matrix4x4.Perspective(90f, 1f, near, Mathf.Max(1f, Range(t)));
            int size = maps.width;
            Matrix4x4 lightTranslation = Matrix4x4.Translate(-lp);
            for (int f = 0; f < 6; f++)
            {
                if ((faces & (1 << f)) == 0)
                    continue;
                Matrix4x4 view = FaceViewBasis[f] * lightTranslation;
                // Only the casters in this face, and only the part of the face
                // they cover (plus what they covered last time, to erase it).
                FaceRenderers.Clear();
                FaceRects.Clear();
                RectInt rect = default, vol = default;
                Matrix4x4 vp = cpuProj * view;
                // These projection axes are the same for every caster on this face.
                Vector4 projectionX = vp.GetColumn(0);
                Vector4 projectionY = vp.GetColumn(1);
                Vector4 projectionZ = vp.GetColumn(2);
                // A face with a character in it is redrawn whole: each caster's outline on it would
                // only skip the few that land on no pixels, which the graphics card clips anyway.
                bool wholeFace = (DynCharFaces[rectBase / 6] & (1 << f)) != 0;
                for (int ci = 0; ci < LightCasters.Count; ci++)
                {
                    if ((LightCasterFaces[ci] & (1 << f)) == 0)
                        continue;
                    int k = LightCasters[ci];
                    if (wholeFace) { FaceRenderers.Add(k); continue; }
                    Caster c = Casters[k];
                    // FacesFor is an intentionally conservative sphere test.
                    // AABB projection may prove a renderer covers NO pixels
                    // on this face: skip its otherwise wasted GPU draw.
                    RectInt casterRect = ScreenRect(vp, projectionX, projectionY, projectionZ, c.B, size);
                    if (casterRect.width <= 0 || casterRect.height <= 0)
                        continue;
                    FaceRenderers.Add(k);
                    FaceRects.Add(casterRect);
                    rect = Union(rect, casterRect);
                    if ((LightCasterFaces[ci] & VolatileBit) != 0) vol = Union(vol, casterRect);
                }
                bool partial = !firstUse && (partialFaces & (1 << f)) != 0;
                // the moving part counts as the whole face too: a later partial redraw clears all of it
                if (wholeFace) { partial = false; rect = vol = new RectInt(0, 0, size, size); }
                RectInt lastVol = _dynVolRect[rectBase + f];
                _dynVolRect[rectBase + f] = vol;
                if (partial)
                {
                    // the moving things' part, now and last frame; the face's whole extent grows by it
                    RectInt dirty = Union(vol, lastVol);
                    _dynRect[rectBase + f] = Union(_dynRect[rectBase + f], vol);
                    if (dirty.width <= 0)
                    {
                        _nativeMovingTouched[rectBase + f] = default;
                        continue;
                    }
                    dirty = Union(dirty, new RectInt(dirty.x, size - dirty.yMax, dirty.width, dirty.height));
                    int keep = 0;
                    for (int n = 0; n < FaceRenderers.Count; n++)
                        if (FaceRects[n].Overlaps(dirty)) // dirty already holds its mirror
                            FaceRenderers[keep++] = FaceRenderers[n];
                    FaceRenderers.RemoveRange(keep, FaceRenderers.Count - keep);
                    rect = dirty;
                }
                else
                {
                    RectInt last = firstUse ? new RectInt(0, 0, size, size) : _dynRect[rectBase + f];
                    _dynRect[rectBase + f] = rect;
                    rect = Union(rect, last);
                }
                // Until a face is successfully scissored, conversion must
                // conservatively use the full face.
                _nativeMovingTouched[rectBase + f] = default;
                if (rect.width <= 0)
                    continue;
                // Unity may flip render textures vertically; covering the
                // mirrored rect too keeps it right either way.
                rect = Union(rect, new RectInt(rect.x, size - rect.yMax, rect.width, rect.height));
                _nativeMovingTouched[rectBase + f] = rect;
                var sc = new Rect(rect.x, rect.y, rect.width, rect.height);
                // Direct nearest-depth map, no RGHalf intermediate and
                // no midpoint-combine pass. Existing face caching unchanged.
                _frameCb.SetRenderTarget(new RenderTargetIdentifier(maps, 0, CubemapFace.Unknown, FaceSlice(rectBase, f)));
                _frameCb.EnableScissorRect(sc);
                _frameCb.DrawProcedural(Matrix4x4.identity, _combine, 2, MeshTopology.Triangles, 3);
                if (_benchSampling) { if (partial) _benchPartialFaces++; else _benchFullFaces++; }
                if (Batching)
                {
                    // recorded, drawn with every other light's in FlushBatch
                    _frameCb.DisableScissorRect();
                    Matrix4x4 faceVp = GL.GetGPUProjectionMatrix(proj, true) * view;
                    var center = new Vector4(lp.x, lp.y, lp.z, FaceSlice(rectBase, f));
                    foreach (int k in FaceRenderers)
                    {
                        Caster c = Casters[k];
                        if (c.Sheet != null) { SheetFace(c, maps, FaceSlice(rectBase, f), view, proj); continue; }
                        if (c.Rippled != (1 << c.Subs) - 1)
                            AddEntry(k, faceVp, center, new Vector4(CountIndex(k, t), t.Slot, 0f, 0f));
                    }
                    QueueRippledFace(FaceSlice(rectBase, f), f, lp, near, Mathf.Max(1f, Range(t)), rect);
                    continue;
                }
                _frameCb.SetViewProjectionMatrices(view, proj);
                if (_benchSampling) _benchDraws += FaceRenderers.Count;
                int counted = CountBegin(t);
                foreach (int k in FaceRenderers)
                {
                    Caster c = Casters[k];
                    if (c.Sheet != null) { _frameCb.DrawRenderer(c.R, c.Sheet, 0, s_sheetPass); continue; }
                    if (counted >= 0) counted = CountFor(k, t, counted);
                    for (int sub = 0; sub < c.Subs; sub++)
                        if ((c.Rippled & (1 << sub)) == 0)
                            _frameCb.DrawRenderer(c.R, c.Item ? ItemDraw(c.R, sub, _distMaterial) : _distMaterial, sub, 0);
                }
                CountEnd(counted);
                _frameCb.DisableScissorRect();
                QueueRippledFace(FaceSlice(rectBase, f), f, lp, near, Mathf.Max(1f, Range(t)), rect);
                DrawRippledMoving();
            }
            return true;
        }

    }
}
