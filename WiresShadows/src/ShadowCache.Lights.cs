using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // ---- Lights ----

        internal static void Register(LightLod lod) => Register(lod != null ? lod.GetComponent<Light>() : null, lod);

        // Lights LightLod doesn't manage (fairy lights, cauldrons, the
        // artisan table, some items) come in through what holds them.
        internal static void RegisterPiece(Component piece)
        {
            piece.GetComponentsInChildren(true, PieceLights);
            foreach (Light l in PieceLights)
                if (l.GetComponent<LightLod>() == null)
                    Register(l, null);
        }

        internal static void UnregisterPiece(Piece piece)
        {
            piece.GetComponentsInChildren(true, PieceLights);
            foreach (Light l in PieceLights)
                if (l.GetComponent<LightLod>() == null)
                    Unregister(l);
        }

        private const float SettleChecks = 5f; // seconds after registering that a fixed light is still classified again (Reassign)
        private static readonly System.Comparison<Tracked> ByPriority = (a, b) => a.Priority.CompareTo(b.Priority);
        private static readonly List<Light> PieceLights = new List<Light>();
        private static readonly List<Light> GoneLights = new List<Light>();

        // Drop dictionary entries of lights destroyed without an OnDestroy we hook (items).
        private static void Forget()
        {
            GoneLights.Clear();
            foreach (var kv in ByLight)
                if (kv.Key == null) GoneLights.Add(kv.Key);
            foreach (Light l in GoneLights)
                ByLight.Remove(l);
        }

        // Only the EQUIPPED Wisplight orb is excluded. Wisp Torches and
        // other constructed pieces deliberately retain all their shadows.
        // The orb can contain "Wisp" or "Demister" in its object hierarchy;
        // never rely on the shared Demister component alone (torches use it).
        private static bool IsWispLight(Light light)
        {
            if (light == null || light.GetComponentInParent<Piece>() != null)
                return false;
            for (Transform parent = light.transform; parent != null; parent = parent.parent)
            {
                string n = parent.name;
                if (n.IndexOf("wisplight", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("wisp", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("demister", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }
        private static void DisableWispShadows(Light light, LightLod lod)
        {
            if (lod != null) ShadowLod(lod) = false; // Stop vanilla's LightLod from re-enabling them.
            light.shadows = LightShadows.None;
        }

        // The equipped Wisplight orb is not necessarily registered as a
        // LightLod. Its Demister component can be on a child,
        // with the visible light on an ancestor. Cover it on spawn.
        internal static void WispDemisterAwake(Demister demister)
        {
            if (demister == null) return;
            for (Transform p = demister.transform; p != null; p = p.parent)
            {
                Light light = p.GetComponent<Light>();
                if (light != null && IsWispLight(light))
                {
                    DisableWispShadows(light, light.GetComponent<LightLod>());
                    return;
                }
            }
        }

        private static void Register(Light light, LightLod lod)
        {
            // Placement ghosts are made with network init switched off.
            if (light == null || light.type != LightType.Point || ZNetView.m_forceDisableInit || ByLight.ContainsKey(light))
                return;
            if (IsWispLight(light))
            {
                // No WLO slots, cached maps, moving maps or native Unity shadows.
                // Keep the actual light fully enabled for illumination.
                DisableWispShadows(light, lod);
                return;
            }
            // Lights carried by a character or on a ship or cart would need a
            // new map every step: they stay as in vanilla. Item glows (dropped,
            // on stands) only take spare slots.
            if (light.GetComponentInParent<Character>() != null)
            {
                MovingLight(light, true, "carried");
                return;
            }
            bool tiny = LooseItemGlow(light);
            // Lights riding a cart or ship move with it: the game's own per-frame
            // shadows, like a torch in a player's hand.
            if (light.GetComponentInParent<Ship>() != null || light.GetComponentInParent<Vagon>() != null)
            {
                MovingLight(light, true, "vehicle");
                return;
            }
            Rigidbody body = light.GetComponentInParent<Rigidbody>();
            bool mounted = light.GetComponentInParent<ItemStand>() != null || light.GetComponentInParent<ArmorStand>() != null;
            if (!tiny && !mounted && body != null && !body.isKinematic)
                return;
            LightFlicker fire = light.GetComponent<LightFlicker>();
            var t = new Tracked
            {
                Light = light, Lod = lod, Tiny = tiny,
                Item = mounted || light.GetComponentInParent<ItemDrop>() != null,
                Stand = light.GetComponentInParent<ItemStand>(),
                Body = body != null && !body.isKinematic && !mounted ? body : null,
                OriginalShadows = light.shadows,
                OriginalShadowLod = lod != null && ShadowLod(lod),
                OriginalShadowStrength = light.shadowStrength,
                OriginalShadowNearPlane = light.shadowNearPlane,
                Sconce = IsSconce(light),
                FakeFlame = fire != null,
                Temporary = IsTemporary(light),
                RegisteredAt = Time.time
            };
            Lights.Add(t);
            ByLight[light] = t;
            _reassignSoon = true;
            // No LightLod to tell us it switched on: watch it ourselves.
            if (lod == null && light.GetComponent<LightWatch>() == null)
                light.gameObject.AddComponent<LightWatch>().Light = light;
            // Shadows Off keeps the game's own off too, from the light's first frame.
            if (Instance != null && (Instance._active ||
                (Plugin.Shadows.Value == Plugin.ShadowMode.Off && Plugin.UseShader.Value && Plugin.CachedShadows)))
                Suppress(t);
        }

        // A passing effect's light: an attack's fire on the ground (Fader's, 1 to 20 s), a spell, a
        // death or summoning effect. The game doesn't keep these (a ZNetView that isn't persistent, or
        // none and a TimedDestruction). They stay known, so they light everything as before, but never
        // take a shadow slot: each drew a whole map on the spot for something gone in seconds, and many
        // at once can push the base's lights out of theirs. Never part of a built piece
        // (the Frost Foundry has a part of its own that isn't kept).
        private static bool IsTemporary(Light light)
        {
            if (light.GetComponentInParent<Piece>() != null) return false;
            ZNetView nv = light.GetComponentInParent<ZNetView>();
            return nv != null ? !nv.m_persistent : light.GetComponentInParent<TimedDestruction>() != null;
        }

        // The glow of an item lying loose (dropped). Items mounted on an item stand or armour stand
        // stay where they are: their lights get shadows like any placed light.
        private static bool LooseItemGlow(Light light)
        {
            ItemDrop it = light.GetComponentInParent<ItemDrop>();
            return it != null && !it.IsPiece() && // placed (a mead on a table) stays put: a light of its own
                light.GetComponentInParent<ItemStand>() == null &&
                light.GetComponentInParent<ArmorStand>() == null;
        }

        internal static void Unregister(LightLod lod) => Unregister(lod != null ? lod.GetComponent<Light>() : null);

        private static void Unregister(Light light)
        {
            if (ReferenceEquals(light, null) || !ByLight.TryGetValue(light, out Tracked t))
                return;
            if (Instance != null)
                { Instance.Release(t); Instance.DropKept(t); }
            ByLight.Remove(light);
            Lights.Remove(t);
        }

        // A light switched on (a fire lit, LightLod waking it): queue a shared slot pass
        // rather than building its map inside OnEnable.
        internal static void LightEnabled(Light light)
        {
            if (Instance == null || !Instance._active || light == null)
                return;
            // Lights appearing as the destination streams in must never
            // individually trigger a full Reassign + six synchronous face
            // renders. Queue one shared reassignment on the existing frame.
            if (Loading() || TeleportStreaming())
            {
                _reassignSoon = true;
                return;
            }
            if (!ByLight.TryGetValue(light, out Tracked t))
            {
                return;
            }
            if (t.Temporary)
                return;
            ShadowCache c = Instance;
            if (t.Slot < 0)
            {
                Player player = Player.m_localPlayer;
                if (player == null || Reach(t, player.transform.position) > Plugin.Distance)
                    return;
                // Just lit (a refilled hearth): first in line for a slot for a
                // moment, then ranked as usual.
                t.LitAt = Time.time;
                _activationReassign = true;
                t.Instant = true;
                return;
            }
            // Its map is there from the first lit frame. LightLod grows the
            // light's range over a second, at the same rate as it fades its
            // shadows in: these start where the range is. A light switched off
            // and on again keeps its full range (LightLod's loop stops while
            // it's off), so it snaps on, shadows included.
            bool snapFromLoading = ScreenOpaque();
            if (!t.Ready || t.Dirty || t.Face >= 0)
            {
                if (!t.Ready) t.Instant = true;
                c.WakeAt(Time.frameCount + 1);
                if (!t.Ready) return;
            }
            t.Fade = snapFromLoading ? 1f : LitFade(t);
            c.UpdateGlobals();
        }

        // How far a light has faded in: its range grown so far.
        private static float LitFade(Tracked t)
        {
            float baseRange = t.Lod != null && t.Lod.m_lightLod ? LodBaseRange(t.Lod) : 0f;
            return baseRange <= 0f ? 1f : Mathf.Clamp01(t.Light.range / baseRange);
        }

        private static readonly AccessTools.FieldRef<LightLod, float> LodBaseRange =
            AccessTools.FieldRefAccess<LightLod, float>("m_baseRange");

        // Lights that move every frame (a torch in a hand, a rolling glowing
        // item, the building preview's light): Unity's per-frame shadows,
        // read by the light shader the mod's way (WireUnityCube). A near plane keeps the light's
        // own item or bracket out of them. Carried: only torches, a weapon's
        // aura shouldn't shade the weapon.
        internal static void MovingLight(Light light, bool on, string why)
        {
            if (light == null || light.type != LightType.Point)
                return;
            // A carried/rolling/preview wisp may reach this path without
            // LightLod. Never let the moving-light handler add shadows.
            if (IsWispLight(light))
            {
                DisableWispShadows(light, light.GetComponent<LightLod>());
                return;
            }
            if (on && why == "carried" && !IsTorch(light))
                return;
            light.shadows = on ? LightShadows.Soft : LightShadows.None;
            if (on)
            {
                // Past the light's own item (a whole axe for a rolling one).
                float own = 0.3f;
                if (why == "rolling")
                {
                    Transform root = light.transform.root;
                    foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
                        if (!(r is ParticleSystemRenderer))
                            own = Mathf.Max(own, Vector3.Distance(light.transform.position, r.bounds.center) + r.bounds.extents.magnitude);
                }
                light.shadowNearPlane = Mathf.Max(light.shadowNearPlane, own);
                light.shadowStrength = 1f;
                // The light shader reads Unity's map with the mod's own bias (WireUnityCube).
                // Unity's normal bias would shrink the casters in that map on top of it, and the
                // cached maps have none, so leave it out for the two to match.
                light.shadowNormalBias = 0f;
            }
        }

        private static bool IsTorch(Light light)
        {
            for (Transform p = light.transform; p != null; p = p.parent)
                if (p.name.IndexOf("torch", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        // Doors and shutters: while one swings, it's left out of the cached
        // maps and drawn into the moving maps every frame, so its shadow
        // turns with it. Once it has stopped, the cached maps take it back.
        private sealed class Swing
        {
            internal Door Door;
            internal Animator Animator;
            internal Renderer[] Renderers;
            internal Vector3 Center;
            internal float Radius;
            internal float Until;
            internal bool Ending;
        }

        private static readonly List<Swing> Swings = new List<Swing>();

        // A piece you just placed casts a moving shadow at once, while its lights' cached maps
        // take it in at their usual pace; once none of them has anything left to redraw round it,
        // it drops out of the moving maps (it's in the cached ones by then).
        private sealed class Placement
        {
            internal Transform Root;
            internal Renderer[] Renderers;
            internal Vector3 Center;
            internal float Radius;
            internal int Hash, Frame;
            internal float Until;
        }
        private static readonly List<Placement> Placements = new List<Placement>();
        // A cap, in case a light never gets to it. It was 10 s: placing and breaking a lot kept up
        // to 10 s of placements drawn into every moving map at once, so each frame got slower the
        // more you built. Picked: long enough for the lights in view to catch up (a face every
        // third frame for the lesser ones).
        private const float PlacementSeconds = 3f;
        private static readonly Plane[] PlacementView = new Plane[6];
        // Something you did (placing, putting on or taking off a stand), not the world streaming in.
        private static int s_interaction;
        // Something removed (broken, taken, eaten): still drawable this frame, so its lights wait one.
        private static bool s_removing;
        private static bool Interacting => s_interaction > 0 || s_removing;

        private static int s_playerPlacementFrame = -1;
        private static bool PlacedThisFrame => s_playerPlacementFrame == Time.frameCount;

        [HarmonyPatch(typeof(Player), nameof(Player.PlacePiece))]
        private static class PlacedByPlayer
        {
            private static void Prefix()
            {
                s_playerPlacementFrame = Time.frameCount;
                s_interaction++;
            }
            private static System.Exception Finalizer(System.Exception __exception)
            {
                if (s_interaction > 0) s_interaction--;
                return __exception;
            }
        }
        [HarmonyPatch(typeof(ItemStand), nameof(ItemStand.Interact))]
        private static class StandTaken
        {
            private static void Prefix() => s_interaction++;
            private static System.Exception Finalizer(System.Exception __exception)
            {
                if (s_interaction > 0) s_interaction--;
                return __exception;
            }
        }
        [HarmonyPatch(typeof(ItemStand), nameof(ItemStand.UseItem))]
        private static class StandGiven
        {
            private static void Prefix() => s_interaction++;
            private static System.Exception Finalizer(System.Exception __exception)
            {
                if (s_interaction > 0) s_interaction--;
                return __exception;
            }
        }

        internal static void RemovedByPlayer(ItemDrop item)
        {
            bool previous = s_removing;
            s_removing = true;
            try { DropRemoved(item); }
            finally { s_removing = previous; }
        }

        // A light an interaction changed: its redraw goes first only if the change's shadow from it
        // can show on screen (what changed, and behind it away from the light out to its reach;
        // the same test as the moving shadows). A face costs about 2.8 ms, more than the 2 ms a
        // frame, so every light that only reached the change in view was a frame of waiting.
        private static int s_viewFrame = -1;
        private static readonly Plane[] InteractView = new Plane[6];
        private static void Interacted(Tracked t, Vector3 center, float radius)
        {
            if (s_viewFrame != Time.frameCount)
            {
                Camera viewer = Utils.GetMainCamera();
                if (viewer == null) return;
                GeometryUtility.CalculateFrustumPlanes(viewer, InteractView);
                s_viewFrame = Time.frameCount;
            }
            // only a map on screen: one still being built shows nothing yet (it goes in the normal
            // queue), and a whole build first would hold up the patches you can see, 6 frames each
            if (t.Ready && ShadowOnScreen(InteractView, center, radius, RestingPosition(t.Light), Range(t)))
            {
                t.Interact = true;
                s_lastChange = center;
            }
        }

        // For an interaction: can this light's map on screen just have the changed faces redrawn?
        // Yes whenever it has one. A resize or other whole redraw in progress (Reassign marks lights
        // for that as you walk and turn, which is exactly while building) is dropped and redone
        // later, searching its surroundings again so it has the change too.
        private static bool PatchVisible(ShadowCache c, Tracked t)
        {
            if (!t.Ready)
            {
                // A map still being built (a fresh one, or a bigger one for a light you've walked up
                // to, while the old one shows): the faces it already drew have the old state. Left
                // to finish, it would replace the patched map and bring the old shadow back (0.5 to
                // 1 s, until the redraw queued after it). Start it again, with the change in it.
                if (t.Face >= 0) { c.AbortStage(t); t.Face = -1; }
                t.Dirty = true;
                t.DirtyAt = Time.time;
                t.SizeOnly = false;
                return false;
            }
            if (t.Face >= 0) { c.AbortStage(t); t.Face = -1; }
            if (t.Dirty) t.SizeOnly = false;
            return true;
        }

        // Something you did: every light you see redraws what changed, all at once, before the
        // frame is drawn. Spread over frames it swept round one side at a time and read as lag. Faces
        // with nothing in view wait in the queue.
        private static Vector3 s_lastChange;
        private static bool s_redrawNow; // redrawn once, right before this frame is drawn
        // Could this face's redraw change a shadow in view? What can change: behind the rectangle,
        // as seen from the light, or else anything the face looks at. Erring towards yes.
        private static readonly Vector3[] s_reach = new Vector3[16];
        private static bool FaceSeen(Tracked t, int face)
        {
            Vector3 c = t.CacheCenter;
            float range = Range(t);
            int count = 0;
            if ((t.BoundedFaces & (1 << face)) != 0)
            {
                Bounds b = t.FaceDamage[face];
                // round the light, or nearly: it could shade anywhere
                if (Vector3.Distance(b.center, c) < 1.155f * b.extents.magnitude) return true;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
                    s_reach[count++] = corner;
                    // twice the range: covers the curve of the light's reach between corners
                    s_reach[count++] = c + (corner - c).normalized * (2f * range);
                }
            }
            else
            {
                Matrix4x4 toWorld = FaceViewBasis[face].inverse;
                s_reach[count++] = c;
                for (int i = 0; i < 4; i++)
                    s_reach[count++] = c + toWorld.MultiplyVector(new Vector3((i & 1) * 2 - 1, (i & 2) - 1, -1f) * range);
            }
            foreach (Plane plane in InteractView)
            {
                int outside = 0;
                while (outside < count && plane.GetDistanceToPoint(s_reach[outside]) < 0f) outside++;
                if (outside == count) return false;
            }
            return true;
        }

        private void RedrawNow()
        {
            if (!_active) return;
            Camera viewer = Utils.GetMainCamera();
            if (viewer == null) return;
            GeometryUtility.CalculateFrustumPlanes(viewer, InteractView);
            s_viewFrame = Time.frameCount;
            Trace.Begin(1);
            // each light's faces together, its objects gone through once (OnePass, Walk)
            s_keepWalk = true;
            s_nearReusable = false;
            try
            {
                foreach (Tracked t in _slots)
                {
                    if (t == null || t.Light == null || !t.Interact || t.DirtyFaces == 0 || !t.Ready || !PatchVisible(this, t)) continue;
                    int mask = t.DirtyFaces;
                    for (int face = 0; face < 6; face++)
                        if ((mask & (1 << face)) != 0 && FaceSeen(t, face)) RedrawFace(t, 1 << face);
                    if (t.DirtyFaces != 0) Trace.Note("  light #" + t.Light.GetInstanceID() + " faces left for later (not in view), mask " + t.DirtyFaces);
                    if (t.DirtyFaces == 0) t.Interact = false;
                }
            }
            finally
            {
                s_keepWalk = s_nearReusable = false;
                s_directWalk.Forget(); s_explicitWalk.Forget();
            }
            Trace.End(1, "REDRAW NOW, all lights");
            UpdateGlobals();
        }
        private static void RequestRedrawNow()
        {
            if (Instance == null) return;
            // Something changed or broken: built this frame. Something you just placed has its moving
            // shadow already (PlacedNow), so its stored ones are built over the next frames.
            if (!PlacedThisFrame) s_redrawNow = true;
        }

        // A piece you place with lights (a Dvergr lantern has three): the game switches each on at
        // its own next once-a-second check, so they came on one after another, in steps. Their checks
        // are started again together the next frame, so they all come on at once, each fading in
        // over its second as the game does.
        private static readonly List<Piece> s_newLights = new List<Piece>(4);
        private static void LightsTogether()
        {
            foreach (Piece p in s_newLights)
            {
                if (p == null) continue;
                foreach (LightLod lod in p.GetComponentsInChildren<LightLod>())
                {
                    if (lod == null || !lod.isActiveAndEnabled) continue;
                    lod.StopCoroutine("UpdateLoop");
                    lod.StartCoroutine("UpdateLoop");
                }
            }
            s_newLights.Clear();
        }

        private static void PlacedNow(Piece piece)
        {
            if (piece.GetComponentInChildren<LightLod>() != null) s_newLights.Add(piece);
            Renderer[] rs = System.Array.FindAll(piece.GetComponentsInChildren<Renderer>(),
                r => r.shadowCastingMode != ShadowCastingMode.Off && !SeeThrough(r) && !(r is ParticleSystemRenderer));
            if (rs.Length == 0) return;
            Bounds b = rs[0].bounds;
            foreach (Renderer r in rs) b.Encapsulate(r.bounds);
            Placements.Add(new Placement
            {
                Root = piece.transform, Renderers = rs, Center = b.center, Radius = b.extents.magnitude + 0.1f,
                Hash = piece.GetInstanceID(), Frame = Time.frameCount, Until = Time.time + PlacementSeconds
            });
        }

        private void UpdatePlacements()
        {
            Camera view = Utils.GetMainCamera();
            if (view != null) GeometryUtility.CalculateFrustumPlanes(view, PlacementView);
            for (int i = Placements.Count - 1; i >= 0; i--)
            {
                Placement p = Placements[i];
                bool done = p.Root == null || Time.time > p.Until;
                if (!done && Time.frameCount > p.Frame + 1)
                {
                    done = true;
                    foreach (Tracked t in _slots)
                    {
                        if (t == null || t.Light == null) continue;
                        float reach = Range(t) + p.Radius;
                        // only lights in view: one off screen draws its faces once you look its
                        // way, and waiting for it held the placement in the moving maps for the
                        // whole cap
                        if ((t.Center - p.Center).sqrMagnitude <= reach * reach &&
                            (t.Dirty || t.Face >= 0 || t.DirtyFaces != 0) &&
                            (view == null || GeometryUtility.TestPlanesAABB(PlacementView, new Bounds(t.Light.transform.position, Vector3.one * (Range(t) * 2f)))))
                        {
                            done = false;
                            break;
                        }
                    }
                }
                if (done) Placements.RemoveAt(i);
            }
        }
        private static readonly HashSet<Renderer> SwingHidden = new HashSet<Renderer>();
        private const float SwingSeconds = 0.4f;

        internal static void DoorMoved(Door door)
        {
            ShadowCache c = Instance;
            if (c == null || !c._active)
                return;
            Swing w = Swings.Find(x => x.Door == door);
            if (w == null)
            {
                Renderer[] rs = System.Array.FindAll(door.GetComponentsInChildren<Renderer>(),
                    r => r.shadowCastingMode != ShadowCastingMode.Off && !SeeThrough(r));
                if (rs.Length == 0)
                    return;
                Bounds b = rs[0].bounds;
                foreach (Renderer r in rs) b.Encapsulate(r.bounds);
                w = new Swing { Door = door, Animator = door.GetComponentInChildren<Animator>(), Renderers = rs, Center = b.center, Radius = b.extents.magnitude + 0.5f };
                Swings.Add(w);
            }
            w.Until = Time.time + SwingSeconds;
            w.Ending = false;
            NoteChange(w.Center, w.Radius);
            foreach (Renderer r in w.Renderers) SwingHidden.Add(r);
            // Queue only affected faces on nearby lights. A bounded render
            // budget prevents synchronous GPU stalls when a gate is opened.
            for (int sl = 0; sl < c._slots.Length; sl++)
            {
                Tracked t = c._slots[sl];
                if (t == null || t.Light == null || !Reaches(t, w))
                    continue;
                if (!PatchVisible(c, t))
                {
                    // A full map is already queued/in progress; make sure
                    // that pass accounts for the now-moving door.
                    ClearDirtyFaces(t);
                    t.ListsReady = false;
                    t.Dirty = true;
                    t.DirtyAt = Time.time;
                    Interacted(t, w.Center, w.Radius);
                    continue;
                }
                // Don't render GPU shadow maps from Door.SetState. Queue
                // affected faces and process them across subsequent frames.
                int faces = FacesFor(w.Center - RestingPosition(t.Light), w.Radius);
                QueueFullFaces(t, faces);
                t.ListsReady = false;
                Interacted(t, w.Center, w.Radius); // a door opened or closed: an interaction
            }
            RequestRedrawNow();
            c.WakeRenders();
        }

        // Items lying around: in the moving maps (they get picked up, kicked
        // and roll), redrawn only when one has moved. A glowing item doesn't
        // shade its own glow.
        private const float ItemRadius = 0.8f;
        private sealed class DropCaster
        {
            internal ItemDrop Item;
            internal Rigidbody Body;
            internal Renderer[] Renderers;
            internal Vector3 CurrentPosition;
            internal Quaternion CurrentRotation;
            internal float LastMotion;
            internal bool Stable; // pose is stationary; moving-map face stays cached
            // Fixed MeshRenderer geometry: bounds and submeshes read once on
            // settle, not via native Renderer.bounds on every later frame.
            internal bool CanCacheGeometry;
            internal Caster[] CachedGeometry;
            internal Vector3 GeometryPosition, GeometryScale;
            internal Quaternion GeometryRotation;
            internal int GeometryHash, GeometryVisibility;
            internal bool Mounted;
            // Placed by a player (food and meads on a table: the game makes it a piece, no physics):
            // in the cached maps like a stand's item, not the moving maps.
            internal bool Placed;
            internal bool Loose; // a dropped item that came to rest: cached like placed food till it moves
            internal Vector3 PlacedCenter;
            internal float PlacedRadius;
        }
        private static readonly Dictionary<ItemDrop, DropCaster> Drops = new Dictionary<ItemDrop, DropCaster>();
        private static readonly HashSet<Renderer> DropVisuals = new HashSet<Renderer>();
        private static readonly List<DropCaster> PlacedDrops = new List<DropCaster>();

        // A renderer whose bounds count for what a piece or a placed item covers: it casts a shadow
        // (not a particle effect, not set to cast none) and it's part of the object as shown (not
        // switched off itself, nor a part switched off below the object's root: those report bounds
        // at the world's origin). The root itself may be on its way out (removed), so it's not asked.
        private static bool CastsHere(Renderer r)
        {
            if (r == null || !r.enabled || r is ParticleSystemRenderer || r.shadowCastingMode == ShadowCastingMode.Off) return false;
            for (Transform p = r.transform; p != null && p.parent != null; p = p.parent)
                if (!p.gameObject.activeSelf) return false;
            return true;
        }

        private static void PlaceDrop(DropCaster d)
        {
            d.Placed = true;
            Bounds b = default;
            bool first = true;
            foreach (Renderer r in d.Renderers)
            {
                if (r == null) continue;
                // Keep placed food in DropVisuals: its texture alpha can be gloss, not transparency.
                // Only what casts a shadow, as for a piece (PieceChangedCore). Food prefabs carry
                // switched-off parts (the bread's spare "pie" model) and steam that casts nothing; a
                // switched-off renderer's bounds sit at the world's origin, which stretched the
                // food's area across the map: its removal queued every face of every light and the
                // light you saw it by waited its turn (the half to one second it hung on).
                if (!CastsHere(r)) continue;
                if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds);
            }
            d.PlacedCenter = first ? d.CurrentPosition : b.center;
            d.PlacedRadius = first ? ItemRadius : b.extents.magnitude + .1f;
            PlacedDrops.Add(d);
            _dropChangedFrame = Time.frameCount;
            MarkDropFaces(d.CurrentPosition);           // out of the moving maps now
            IntoCachedMaps(d);
        }

        // A placed item into the cached maps. It's a piece too, so its Piece.Awake already queued
        // the faces it covers with the cheap patch (only what was placed is sorted in, the rest
        // of each light's list kept); a light whose list is still good gets just this item's
        // renderers added to it, as a full search would add them (FindCasters, PlacedDrops).
        // Searching every light's whole reach again for one feast was the lag on placing it.
        private static void IntoCachedMaps(DropCaster d)
        {
            ShadowCache c = Instance;
            if (c == null || !c._active) return;
            NoteChange(d.PlacedCenter, d.PlacedRadius);
            foreach (Tracked t in c._slots)
            {
                if (t == null || t.Light == null) continue;
                float reach = Range(t) + d.PlacedRadius;
                if ((t.Center - d.PlacedCenter).sqrMagnitude > reach * reach) continue;
                if (Interacting ? !PatchVisible(c, t) : t.Face >= 0 || !t.Ready || t.Dirty)
                {
                    // a full map on its way, or due: as before
                    if (t.Face >= 0) { c.AbortStage(t); t.Face = -1; }
                    t.Dirty = true;
                    t.DirtyAt = Time.time;
                    t.ListsReady = false;
                    if (Interacting) Interacted(t, d.PlacedCenter, d.PlacedRadius);
                    continue;
                }
                QueueFullFaces(t, FacesFor(d.PlacedCenter - t.Center, d.PlacedRadius));
                if (t.ListsReady && d.Item != t.Light.GetComponentInParent<ItemDrop>())
                    foreach (Renderer r in d.Renderers) AddStaticItemRenderer(t, r);
                if (Interacting) Interacted(t, d.PlacedCenter, d.PlacedRadius);
            }
            if (Interacting) RequestRedrawNow();
            c.WakeRenders();
        }

        // Its moving shadow kept while the lights in view put it into their cached maps (as a
        // placed piece's: UpdatePlacements), so it never goes missing in between.
        private static void BridgeDrop(DropCaster d)
        {
            if (d.Item == null) return;
            Renderer[] rs = System.Array.FindAll(d.Renderers, r => r != null && CastsHere(r));
            if (rs.Length == 0) return;
            Placements.Add(new Placement
            {
                Root = d.Item.transform, Renderers = rs, Center = d.PlacedCenter, Radius = d.PlacedRadius,
                Hash = d.Item.GetInstanceID(), Frame = Time.frameCount, Until = Time.time + PlacementSeconds
            });
        }
        private static void UnplaceDrop(DropCaster d)
        {
            if (!d.Placed) return;
            PlacedDrops.Remove(d);
            OutOfCachedMaps(d);
            d.Placed = false;
        }

        // A placed item gone (picked up, eaten): out of the cached maps the way it went in
        // (IntoCachedMaps). A light whose list is still good drops just this item's renderers from
        // it; searching every light's whole reach again for one plate of food was the lag.
        private static void OutOfCachedMaps(DropCaster d)
        {
            ShadowCache c = Instance;
            if (c == null || !c._active) return;
            NoteChange(d.PlacedCenter, d.PlacedRadius);
            foreach (Tracked t in c._slots)
            {
                if (t == null || t.Light == null) continue;
                float reach = Range(t) + d.PlacedRadius;
                if ((t.Center - d.PlacedCenter).sqrMagnitude > reach * reach) continue;
                if (Interacting ? !PatchVisible(c, t) : t.Face >= 0 || !t.Ready || t.Dirty)
                {
                    // a full map on its way, or due: as before
                    if (t.Face >= 0) { c.AbortStage(t); t.Face = -1; }
                    t.Dirty = true;
                    t.DirtyAt = Time.time;
                    t.ListsReady = false;
                    if (Interacting) Interacted(t, d.PlacedCenter, d.PlacedRadius);
                    continue;
                }
                int affectedFaces = FacesFor(d.PlacedCenter - t.Center, d.PlacedRadius);
                QueueFullFaces(t, affectedFaces);
                if (affectedFaces != 0 && Interacting) Interacted(t, d.PlacedCenter, d.PlacedRadius);
                if (!t.ListsReady || d.Renderers == null) continue;
                for (int i = t.Explicit.Count - 1; i >= 0; i--)
                    if (System.Array.IndexOf(d.Renderers, t.Explicit[i]) >= 0)
                    {
                        t.Explicit.RemoveAt(i);
                        t.ExplicitSub.RemoveAt(i);
                    }
            }
            // Still drawable this frame: its lights start on the next one.
            if (Interacting) RequestRedrawNow();
            c.WakeAt(Time.frameCount + 2); // a removal: a frame later than it could be (WakeRenders)
        }
        private static readonly List<ItemDrop> LostDrops = new List<ItemDrop>();
        // A pickup changes a cached moving face NOW, not at its normal distant LOD cadence.
        private static int _dropChangedFrame = -100;
        // One-shot per-light face invalidation for item creation and removal,
        // including identical poses and changes deferred while a light is out of view.
        private readonly int[] _pickupInvalidFaces = new int[MaxSlots];
        private static void MarkDropFaces(Vector3 pos)
        {
            ShadowCache c = Instance;
            if (c == null || !c._active) return;
            for (int sl = 0; sl < c._slots.Length; sl++)
            {
                Tracked t = c._slots[sl];
                if (t == null || t.Light == null || !t.Ready) continue;
                Vector3 origin = !t.FakeFlame ? t.Light.transform.position : t.Center;
                float reach = Range(t) + ItemRadius;
                if ((origin - pos).sqrMagnitude <= reach * reach)
                    c._pickupInvalidFaces[sl] |= FacesFor(pos - origin, ItemRadius);
            }
        }

        internal static readonly List<ItemDrop> Items = new List<ItemDrop>();
        // Items on a stand or placed (food on a table): part of the cached maps, they never move,
        // so they leave the every-frame list. Looked at once a second (ReviewResting) in case one
        // is knocked off or moved; then it's back on the list.
        internal static readonly List<ItemDrop> Resting = new List<ItemDrop>();

        // Rigidbody state is inspected once per nearby item per frame, not
        // once for every light. Meshes and renderers are discovered only once.
        // Food placed on a table is turned into a piece right where it's made (ItemDrop.MakePiece,
        // inside Player.PlacePiece, or as it loads in): from here its shadow is a piece's, like
        // a wall's, in the same frame and with the same priority, not a frame later.
        internal static void FoodMadePiece(ItemDrop item)
        {
            // (not IsPiece(): MakePiece only queues its rigidbody's removal, so that's still false here)
            if (ZNetView.m_forceDisableInit || item == null) return; // a building preview
            ShadowCache c = Instance;
            if (c == null || !c._active) return;
            // Seen by the shadow camera like a wall: vanilla puts its collider on the piece layer
            // here; its meshes go there too (only mesh objects without a collider, so the game's
            // interaction and physics are as they were), so it's drawn into, and taken out of,
            // the cached maps exactly as a wall is.
            if (s_pieceLayer < 0) s_pieceLayer = LayerMask.NameToLayer("piece");
            if (s_pieceLayer >= 0)
                foreach (Renderer r in item.GetComponentsInChildren<Renderer>(true))
                    if (!(r is ParticleSystemRenderer) && r.GetComponent<Collider>() == null &&
                        (StaticLayerMask & (1 << r.gameObject.layer)) == 0)
                        r.gameObject.layer = s_pieceLayer;
            FarItems.Remove(item);
            if (!Items.Contains(item)) Items.Add(item);
            DropCaster d = GetDrop(item, item.transform.position);
            if (!d.Mounted && !d.Placed) PlaceDrop(d);
        }
        private static int s_pieceLayer = -1;

        private static DropCaster GetDrop(ItemDrop it, Vector3 pos)
        {
            if (Drops.TryGetValue(it, out DropCaster d)) return d;
            d = new DropCaster
            {
                Item = it, Body = it.GetComponent<Rigidbody>(),
                Mounted = it.GetComponentInParent<ItemStand>() != null,
                CurrentPosition = pos,
                CurrentRotation = it.transform.rotation,
                LastMotion = Time.time
            };
            d.Renderers = System.Array.FindAll(it.GetComponentsInChildren<Renderer>(true),
                r => !(r is ParticleSystemRenderer || r is TrailRenderer ||
                    r is LineRenderer) && !SeeThrough(r));
            // Animated/skinned geometry can move without the ItemDrop transform;
            // only fixed, non-animated meshes qualify for persistent bounds.
            d.CanCacheGeometry = it.GetComponentInChildren<Animator>(true) == null &&
                it.GetComponentInChildren<Animation>(true) == null;
            foreach (Renderer renderer in d.Renderers)
                if (!(renderer is MeshRenderer)) d.CanCacheGeometry = false;
            if (!d.Mounted)
                foreach (Renderer r in d.Renderers) DropVisuals.Add(r);
            Drops[it] = d;
            _dropChangedFrame = Time.frameCount;
            if (!d.Mounted) MarkDropFaces(pos);
            return d;
        }

        // Removal invalidates affected persistent moving-map faces; never
        // wait on a scheduled static-cubemap rebuild for a picked-up item.
        // Resting items knocked off, moved or no longer placed go back on the every-frame list.
        private static void ReviewResting()
        {
            for (int i = Resting.Count - 1; i >= 0; i--)
            {
                ItemDrop it = Resting[i];
                bool back;
                DropCaster d = null;
                if (it == null) back = false;
                else if (!Drops.TryGetValue(it, out d)) back = true;
                else back = !(d.Mounted || d.Placed) || (it.transform.position - d.CurrentPosition).sqrMagnitude > 0.0004f ||
                    (d.Loose && d.Body != null && !d.Body.IsSleeping());
                // a dropped item at rest moved again (kicked, hit): out of the cached maps, moving again
                if (back && d != null && d.Loose)
                {
                    UnplaceDrop(d);
                    d.Loose = false; d.Stable = false; d.LastMotion = Time.time;
                    foreach (Renderer r in d.Renderers) if (r != null) DropVisuals.Add(r);
                    _dropChangedFrame = Time.frameCount;
                }
                if (it == null || back)
                {
                    if (back) Items.Add(it);
                    Resting[i] = Resting[Resting.Count - 1];
                    Resting.RemoveAt(Resting.Count - 1);
                }
            }
        }

        internal static void DropRemoved(ItemDrop item)
        {
            Instancing.RigidRemoveItem(item);
            Resting.Remove(item);
            if (System.Object.ReferenceEquals(item, null) || !Drops.TryGetValue(item, out DropCaster d))
            {
                Items.Remove(item);
                FarItems.Remove(item);
                return;
            }
            _dropChangedFrame = Time.frameCount;
            MarkDropFaces(d.CurrentPosition);
            // A settled loose drop is in the static map. Its disappearance
            // gets the same visible-face priority as picking up placed food,
            // regardless of which network or Unity lifecycle callback removed it.
            bool previous = s_removing;
            s_removing |= d.Loose && !StreamingRemoval.IsUnloading(item);
            try
            {
                if (d.Loose)
                    for (int i = Placements.Count - 1; i >= 0; i--)
                        if (Placements[i].Root == null ||
                            item != null && Placements[i].Root == item.transform)
                            Placements.RemoveAt(i);
                UnplaceDrop(d);
            }
            finally { s_removing = previous; }
            if (d.Renderers != null)
                foreach (Renderer r in d.Renderers) DropVisuals.Remove(r);
            Drops.Remove(item);
            Items.Remove(item);
            FarItems.Remove(item);
        }

        private static void CleanupDroppedItems()
        {
            LostDrops.Clear();
            foreach (var pair in Drops)
                if (pair.Key == null || !pair.Key.isActiveAndEnabled)
                    LostDrops.Add(pair.Key);
            foreach (ItemDrop it in LostDrops) DropRemoved(it);
            LostDrops.Clear();
        }


        private static bool Swinging(Animator a)
        {
            if (a == null || !a.isActiveAndEnabled)
                return false;
            return a.IsInTransition(0) || a.GetCurrentAnimatorStateInfo(0).normalizedTime < 1f;
        }

        private static bool Reaches(Tracked t, Swing w)
        {
            float reach = Range(t) + w.Radius;
            return (t.Center - w.Center).sqrMagnitude < reach * reach;
        }

        private void UpdateSwings()
        {
            for (int i = Swings.Count - 1; i >= 0; i--)
            {
                Swing w = Swings[i];
                if (w.Door == null)
                {
                    foreach (Renderer r in w.Renderers) SwingHidden.Remove(r);
                    Swings.RemoveAt(i);
                    continue;
                }
                if (!w.Ending)
                {
                    // Lasts as long as the door's own animation (a big gate
                    // swings longer than a shutter); the timer is the minimum.
                    if (Time.time < w.Until || Swinging(w.Animator))
                        continue;
                    // Stopped: restore it to the static cache. Include the bounds
                    // of BOTH the moving and settled poses, so a rotating long
                    // gate cannot miss a light or cube face near its far edge.
                    w.Ending = true;
                    bool hasSettledBounds = false;
                    Bounds settledBounds = default;
                    foreach (Renderer r in w.Renderers)
                    {
                        if (r == null) continue;
                        if (!hasSettledBounds) { settledBounds = r.bounds; hasSettledBounds = true; }
                        else settledBounds.Encapsulate(r.bounds);
                    }
                    if (hasSettledBounds)
                    {
                        // Minimum enclosing sphere of the old swing sphere
                        // and the settled pose's bounding sphere. Encapsulating
                        // the old sphere in an AABB would inflate its radius
                        // by sqrt(3), unnecessarily redrawing extra faces.
                        Vector3 toFinal = settledBounds.center - w.Center;
                        float separation = toFinal.magnitude;
                        float finalRadius = settledBounds.extents.magnitude;
                        if (separation + finalRadius > w.Radius)
                        {
                            if (separation + w.Radius <= finalRadius)
                            {
                                w.Center = settledBounds.center;
                                w.Radius = finalRadius;
                            }
                            else if (separation > 0.0001f)
                            {
                                float combined = 0.5f * (separation + w.Radius + finalRadius);
                                w.Center += toFinal * ((combined - w.Radius) / separation);
                                w.Radius = combined;
                            }
                        }
                    }
                    NoteChange(w.Center, w.Radius);
                    foreach (Renderer r in w.Renderers) SwingHidden.Remove(r);
                    for (int sl = 0; sl < _slots.Length; sl++)
                    {
                        Tracked t = _slots[sl];
                        if (t == null || t.Light == null || !Reaches(t, w))
                            continue;
                        // A usable, complete map only needs the cube directions
                        // touched by the door. Recollect casters once when those
                        // faces render, now that the door is no longer hidden.
                        // Do not cancel unrelated pending partial updates.
                        if (t.Ready && t.Face < 0 && !t.Dirty)
                        {
                            int faces = FacesFor(w.Center - t.Center, w.Radius);
                            QueueFullFaces(t, faces);
                            t.ListsReady = false;
                        }
                        else
                        {
                            // Incomplete or already-dirty maps need a complete
                            // refresh: their unseen faces may contain the old pose.
                            ClearDirtyFaces(t);
                            t.ListsReady = false;
                            t.Dirty = true;
                            t.SizeOnly = false;
                            t.DirtyAt = Time.time;
                        }
                    }
                    WakeRenders();
                    continue;
                }
                // Keep drawing it as moving until those maps have it again,
                // so there's no frame without its shadow.
                bool waiting = false;
                for (int sl = 0; sl < _slots.Length && !waiting; sl++)
                {
                    Tracked t = _slots[sl];
                    waiting = t != null && t.Light != null &&
                        (t.Dirty || t.Face >= 0 || t.DirtyFaces != 0) && Reaches(t, w);
                }
                if (!waiting)
                    Swings.RemoveAt(i);
            }
        }

        // Mounted items are permanent static-cache casters. For a brief
        // face-queued handoff after SetVisualItem, the moving map bridges
        // their new silhouette until the affected static faces are ready.
        private sealed class StandCaster
        {
            internal ItemStand Stand;
            internal Renderer[] Renderers;
            internal Caster[] Geometry;
            internal Vector3 Center;
            internal float Radius;
            internal int Version;
            internal bool Handoff;
            internal int ChangedFrame;
        }
        private static readonly List<StandCaster> Stands = new List<StandCaster>();
        // Event-driven: empty when all stand shadows are cached.
        private static readonly List<StandCaster> PendingStands = new List<StandCaster>();
        private static readonly HashSet<Renderer> StandVisuals = new HashSet<Renderer>();
        private static int _standChangedFrame = -100;

        internal static void RefreshStand(ItemStand stand)
        {
            if (stand == null) return;
            StandCaster entry = Stands.Find(s => s.Stand == stand);
            if (entry == null)
            {
                entry = new StandCaster { Stand = stand, Version = stand.GetInstanceID() };
                Stands.Add(entry);
            }
            Vector3 oldCenter = entry.Center;
            float oldRadius = entry.Radius;
            bool hadVisual = entry.Geometry != null && entry.Geometry.Length > 0;
            if (entry.Renderers != null)
                foreach (Renderer r in entry.Renderers)
                {
                    Instancing.RigidRemoveRenderer(r);
                    StandVisuals.Remove(r);
                }
            GameObject visual = ItemStandVisual.CurrentItem(stand);
            if (visual == null)
            {
                entry.Renderers = new Renderer[0];
                entry.Geometry = new Caster[0];
                entry.Center = stand.transform.position;
                entry.Radius = 0.5f;
            }
            else
            {
                entry.Renderers = System.Array.FindAll(
                    visual.GetComponentsInChildren<Renderer>(true),
                    r => r != null && !(r is ParticleSystemRenderer ||
                        r is TrailRenderer || r is LineRenderer) && !SeeThrough(r));
                Bounds b = default;
                bool first = true;
                var cached = new List<Caster>(entry.Renderers.Length);
                foreach (Renderer r in entry.Renderers)
                {
                    StandVisuals.Add(r);
                    if (r is MeshRenderer mr) Instancing.RigidRegisterRenderer(mr);
                    if (first) { b = r.bounds; first = false; }
                    else b.Encapsulate(r.bounds);
                    int subs = ReadSubCount(r, true);
                    Bounds rb = r.bounds;
                    cached.Add(new Caster { R = r, B = rb, Radius = rb.extents.magnitude, Subs = subs, Item = true });
                }
                entry.Geometry = cached.ToArray();
                entry.Center = first ? stand.transform.position : b.center;
                entry.Radius = first ? 0.5f : b.extents.magnitude + 0.5f;
            }
            entry.Version++;
            entry.ChangedFrame = _standChangedFrame = Time.frameCount;
            // Rebuild affected cached cube faces through the same bounded
            // face queue used for gates. Moving shadows bridge the handoff.
            if (hadVisual) QueueStaticItemChange(oldCenter, oldRadius);
            if (entry.Geometry.Length > 0)
            {
                if (!hadVisual || !oldCenter.Equals(entry.Center) || !oldRadius.Equals(entry.Radius))
                    QueueStaticItemChange(entry.Center, entry.Radius);
                entry.Handoff = true;
            }
            else entry.Handoff = false;
            if (entry.Handoff)
            {
                if (!PendingStands.Contains(entry)) PendingStands.Add(entry);
            }
            else PendingStands.Remove(entry);
        }

        internal static void RegisterRigidStands()
        {
            foreach (StandCaster entry in Stands)
                if (entry.Stand != null && entry.Renderers != null)
                    foreach (Renderer r in entry.Renderers)
                        if (r is MeshRenderer mr) Instancing.RigidRegisterRenderer(mr);
        }

        private static void UnregisterStand(ItemStand stand)
        {
            for (int i = Stands.Count - 1; i >= 0; i--)
            {
                StandCaster s = Stands[i];
                if (s.Stand != stand) continue;
                if (s.Renderers != null)
                    foreach (Renderer r in s.Renderers)
                    {
                        Instancing.RigidRemoveRenderer(r);
                        StandVisuals.Remove(r);
                    }
                QueueStaticItemChange(s.Center, s.Radius);
                PendingStands.Remove(s);
                Stands.RemoveAt(i);
                _standChangedFrame = Time.frameCount;
            }
        }

        // Queue only cubemap faces touched by a changed item, like a gate.
        // Never render GPU faces on the mount/drop event itself.
        private static void QueueStaticItemChange(Vector3 center, float radius)
        {
            ShadowCache c = Instance;
            if (c == null || !c._active) return;
            NoteChange(center, radius);
            foreach (Tracked t in c._slots)
            {
                if (t == null || t.Light == null) continue;
                float reach = Range(t) + radius;
                if ((t.Center - center).sqrMagnitude > reach * reach) continue;
                int faces = FacesFor(center - t.Center, radius);
                if (Interacting && PatchVisible(c, t))
                    { QueueFullFaces(t, faces); }
                else if (t.Face >= 0)
                {
                    c.AbortStage(t);
                    t.Face = -1;
                    t.Dirty = true; // redo full map if the earlier pass is incomplete
                }
                else if (t.Ready && !t.Dirty)
                    { QueueFullFaces(t, faces); }
                else t.Dirty = true;
                if (t.Dirty) t.DirtyAt = Time.time;
                t.ListsReady = false;
                if (Interacting) Interacted(t, center, radius); // put on or taken off by you
            }
            if (Interacting) RequestRedrawNow();
            c.WakeRenders();
        }

        private void UpdateStandHandoffs()
        {
            for (int i = PendingStands.Count - 1; i >= 0; i--)
            {
                StandCaster s = PendingStands[i];
                if (!s.Handoff) { PendingStands.RemoveAt(i); continue; }
                if (Time.frameCount <= s.ChangedFrame) continue;
                bool waiting = false;
                foreach (Tracked t in _slots)
                {
                    if (t == null || t.Light == null) continue;
                    float reach = Range(t) + s.Radius;
                    if ((t.Center - s.Center).sqrMagnitude <= reach * reach &&
                        (t.Dirty || t.Face >= 0 || t.DirtyFaces != 0))
                    {
                        waiting = true;
                        break;
                    }
                }
                if (!waiting)
                {
                    s.Handoff = false;
                    PendingStands.RemoveAt(i);
                }
            }
        }

        // Building previews are pieces too (made with network init off): they
        // never change anyone's shadows.
        private static readonly HashSet<Piece> Ghosts = new HashSet<Piece>();

        internal static void PieceAwake(Piece piece)
        {
            if (ZNetView.m_forceDisableInit)
            {
                Ghosts.Add(piece);
                return;
            }
            RegisterPiece(piece);

            ItemStand stand = piece.GetComponentInChildren<ItemStand>(true);
            if (stand != null) RefreshStand(stand);
            Notify(ChangeKind.Placed, piece.transform.root, piece.transform.position, piece);
            if (s_interaction > 0) PlacedNow(piece);
        }

        // The kind of change PieceChanged is handling, and what changed. A light's lists are patched for
        // it where they can be (PatchLists, PatchPrep), else searched again.
        private enum ChangeKind { Other, Placed, Broken, Machine, Swapped, Area }
        private static ChangeKind s_change;
        private static Transform s_changeRoot; // the piece placed, or the object whose parts swapped
        private static Bounds s_changeBounds; // swapped: all of its models, switched on or not

        private static void Notify(ChangeKind kind, Transform root, Vector3 position, Object who, Bounds bounds = default)
        {
            WearVisualCycle.Interrupt();
            if (s_sharedGeometry) ClearRootGeometry();
            ChangeKind previous = s_change;
            Transform previousRoot = s_changeRoot;
            Bounds previousBounds = s_changeBounds;
            s_change = kind; s_changeRoot = root; s_changeBounds = bounds;
            Trace.Arm("CHANGE " + kind + " " + (root != null ? root.name : "-") + " at " + position);
            Trace.Begin(0);
            try
            {
                PieceChanged(position, who);
                Trace.End(0, "change handed to all lights");
            }
            finally
            {
                s_change = previous; s_changeRoot = previousRoot; s_changeBounds = previousBounds;
            }
        }

        // What the game's effects are drawn with while they last (EffectList.Create: the sawdust and
        // chips of a broken piece, sparks, dust, debris). The cube camera draws every renderer on the
        // layers it looks at (a particle's "no shadows" flag is for Unity's own shadows, not for a
        // camera), so a light re-rendering just after a piece broke froze the flying chips into its
        // stored map as dots: chips for wood (vfx_SawDust), rocks for stone (vfx_RockDestroyed, mesh
        // particles). Persistent networked objects an effect list spawns are real things, not effects.
        private static readonly List<Renderer> Effects = new List<Renderer>(128);
        private static readonly List<Renderer> EffectScratch = new List<Renderer>(16);

        internal static void EffectsCreated(GameObject[] made)
        {
            if (made == null) return;
            if (Effects.Count > 512) Effects.RemoveAll(r => r == null);
            foreach (GameObject go in made)
            {
                if (go == null) continue;
                // the game's effects are networked too (a ZNetView that isn't kept, gone after a few
                // seconds: vfx_SawDust, vfx_RockDestroyed); a kept one is a real object
                ZNetView nv = go.GetComponent<ZNetView>();
                if (nv != null && nv.m_persistent) continue;
                go.GetComponentsInChildren(true, EffectScratch);
                Effects.AddRange(EffectScratch);
                foreach (Renderer r in EffectScratch)
                    if (r is ParticleSystemRenderer pr)
                    {
                        ParticleSystem ps = pr.GetComponent<ParticleSystem>();
                        Material m = pr.sharedMaterial;
                        // a moving shadow only where Valheim gives one: building and breaking dust and chips
                        // cast none there, and theirs lagged every light in reach for as long as they flew
                        if (ps == null || m == null || pr.shadowCastingMode == ShadowCastingMode.Off) continue;
                        if (SheetMaterial(m) is Material sheet)
                        {
                            if (Particles.Count > 512) Particles.RemoveAll(p => p.R == null);
                            Particles.Add(new ParticleCaster { R = pr, Ps = ps, Sheet = sheet });
                        }
                    }
            }
            EffectScratch.Clear();
        }

    }
}
