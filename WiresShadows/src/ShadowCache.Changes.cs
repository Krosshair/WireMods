using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // ---- Particles ----

        // An effect's particles cast moving shadows (a broken piece's dust and chips, a tree's): drawn
        // as flat sprites cut out by their texture (WireShadowDistance's WIRESHEET passes), while they
        // have any particles. Vanilla gives them none.
        private struct ParticleCaster { internal ParticleSystemRenderer R; internal ParticleSystem Ps; internal Material Sheet; }
        private static readonly List<ParticleCaster> Particles = new List<ParticleCaster>(64);
        private static readonly Dictionary<Material, Material> Sheets = new Dictionary<Material, Material>();
        private static readonly int SheetCutId = Shader.PropertyToID("_WireSheetCut");
        private static int s_sheetPass = -2;

        // The sprite's texture, cut hard at the material's own cutoff (sawdust chips); a solid one (a
        // stone's rock bits) whole. See-through particles (dust clouds) cast none: their shadow was
        // barely visible and redrawing it every frame cost the most. Null when there's nothing to
        // cast, or the shader bundle has no sprite pass yet.
        private static Material SheetMaterial(Material orig)
        {
            if (CasterShader == null) return null;
            bool cutout = orig.HasProperty("_Cutoff");
            if (!cutout && orig.GetTag("RenderType", false, "") != "Opaque") return null;
            if (s_sheetPass == -2)
            {
                if (Instance == null)
                {
                    var probe = new Material(CasterShader);
                    s_sheetPass = probe.FindPass("WIRESHEETBATCH");
                    Object.Destroy(probe);
                }
                else
                {
                    if (Instance._casterMaterial == null)
                        Instance._casterMaterial = new Material(CasterShader) { hideFlags = HideFlags.HideAndDontSave };
                    s_sheetPass = Instance._casterMaterial.FindPass("WIRESHEETBATCH");
                }
            }
            if (s_sheetPass < 0) return null;
            if (Sheets.TryGetValue(orig, out Material m) && m != null) return m;
            Texture tex = orig.HasProperty("_MainTex") ? orig.mainTexture : null;
            if (tex == null) return null;
            m = new Material(CasterShader) { hideFlags = HideFlags.HideAndDontSave, mainTexture = tex,
                mainTextureScale = orig.mainTextureScale, mainTextureOffset = orig.mainTextureOffset };
            m.SetFloat(SheetCutId, cutout ? orig.GetFloat("_Cutoff") : 0f);
            Sheets[orig] = m;
            return m;
        }

        private void AddParticleGroups(Vector3 cam, float far2)
        {
            for (int i = Particles.Count - 1; i >= 0; i--)
            {
                ParticleCaster p = Particles[i];
                if (p.R == null || p.Ps == null) { Particles[i] = Particles[Particles.Count - 1]; Particles.RemoveAt(Particles.Count - 1); continue; }
                if (!p.R.enabled || !p.R.gameObject.activeInHierarchy || p.Ps.particleCount == 0) continue;
                Bounds b = p.R.bounds;
                if ((b.center - cam).sqrMagnitude > far2) continue;
                float radius = b.extents.magnitude;
                if (!LitByAny(b.center, radius)) continue;
                int start = Casters.Count;
                Casters.Add(new Caster { R = p.R, B = b, Radius = radius, Subs = 1, Sheet = p.Sheet });
                NewGroup(b.center, radius, Time.frameCount, false, true, KindDrop, null, start);
            }
        }

        internal static void PieceGone(Piece piece)
        {
            if (Ghosts.Remove(piece)) return;

            // Valheim's feast is a Piece with ItemDrop/Feast. Both Piece.OnDestroy
            // and the ItemDrop lifecycle report its removal; collapse them into
            // one event BEFORE a cached cube can draw its still-live renderer.
            ItemDrop food = piece.GetComponent<ItemDrop>();
            bool placedFood = piece.GetComponent<Feast>() != null ||
                (food != null && food.IsPiece());
            // Broken or removed (ZNetScene.Destroy clears the ZDO before destroying it), not
            // unloaded with its zone (that leaves the ZDO): its shadow goes first, before any
            // other redraw, the same way a removed food's does.
            ZNetView nview = piece.GetComponent<ZNetView>();
            bool unloading = StreamingRemoval.IsUnloading(piece);
            bool removed = !unloading && nview != null && nview.GetZDO() == null;
            bool previousFood = s_removing;
            s_removing = (!unloading && (placedFood || removed)) || previousFood;
            try
            {
                if (placedFood && food != null) DropRemoved(food);
                UnregisterPiece(piece);
                ItemStand stand = piece.GetComponentInChildren<ItemStand>(true);
                if (stand != null) UnregisterStand(stand);
                Notify(ChangeKind.Broken, null, piece.transform.position, piece);
            }
            finally
            {
                s_removing = previousFood;
                if ((unloading || placedFood || removed) && Instance != null)
                    Instance.WakeAt(Time.frameCount + 2);
            }
        }

        // A building piece appeared or went away: lights whose range reaches it re-render.
        internal static void PieceChanged(Vector3 position, Object who) => PieceChanged(position, SettleSeconds, who);

        // Renderer bounds, rather than only the pivot, catch long beams and
        // iron bars intersecting a light's range. Reused list; only on change.
        private static readonly List<Renderer> ChangedPieceRenderers = new List<Renderer>(16);

        internal static void PieceChanged(Vector3 position, float settle, Object who) { PieceChangedCore(position, settle, who); }

        // Parts of a standing thing switched for others (Swapped): the lights that reach any of its
        // models, switched on or not, redraw the faces it's on, and only it is sorted into their lists
        // again (Resort).
        private static readonly List<Renderer> SwappedRenderers = new List<Renderer>(32);
        private static readonly HashSet<Renderer> SwappedParts = new HashSet<Renderer>();
        private static readonly List<MeshFilter> SwappedFilters = new List<MeshFilter>(16);
        private static readonly List<MeshFilter> s_wearFilters = new List<MeshFilter>(8);
        private static readonly List<Renderer> s_wearRenderers = new List<Renderer>(8);
        private static readonly List<Material> s_wearMaterials = new List<Material>(4);
        private static readonly List<Collider> s_wearColliders = new List<Collider>(8);

        private static void IncludeWearBounds(ref Bounds? bounds, Bounds part)
        {
            if (bounds.HasValue)
            {
                Bounds union = bounds.Value;
                union.Encapsulate(part);
                bounds = union;
            }
            else bounds = part;
        }

        // The placed-item form can have a permanently inactive equipment model
        // far below its actual mesh. Snapshot visible geometry on both sides of
        // the wear change, not every authored mesh in the prefab. Restrict this
        // to the single aliased stage and the existing stationary item registry.
        internal static bool TryWearItemBounds(WearNTear wear, out Bounds? bounds)
        {
            bounds = null;
            if (Instance == null || wear == null || wear.m_new == null ||
                wear.m_new != wear.m_worn || wear.m_new != wear.m_broken ||
                wear.transform.parent != null || !wear.gameObject.activeInHierarchy ||
                !wear.TryGetComponent(out ItemDrop item) || !item.IsPiece() ||
                !Drops.TryGetValue(item, out DropCaster d) || !d.Placed || d.Loose || d.Mounted ||
                !d.CanCacheGeometry || !wear.m_new.transform.IsChildOf(wear.transform)) return false;
            try
            {
                wear.GetComponentsInChildren(false, s_wearRenderers);
                foreach (Renderer renderer in s_wearRenderers)
                {
                    if (renderer == null || !renderer.gameObject.activeInHierarchy ||
                        renderer is ParticleSystemRenderer || renderer is TrailRenderer ||
                        renderer is LineRenderer) continue;
                    if (!(renderer is MeshRenderer) || renderer.isPartOfStaticBatch ||
                        renderer.HasPropertyBlock() || !DropVisuals.Contains(renderer) ||
                        !renderer.TryGetComponent(out MeshFilter mf) || mf.sharedMesh == null) return false;
                    renderer.GetSharedMaterials(s_wearMaterials);
                    foreach (Material mat in s_wearMaterials)
                        if (mat != null && (Tessellated(mat) || (mat.HasProperty(RippleDistanceId) && mat.GetFloat(RippleDistanceId) != 0f))) return false;
                }
                wear.GetComponentsInChildren(false, s_wearFilters);
                foreach (MeshFilter filter in s_wearFilters)
                {
                    if (filter == null || !filter.gameObject.activeInHierarchy || filter.sharedMesh == null) continue;
                    if (!TryBoundMesh(filter.transform.localToWorldMatrix, default,
                        filter.sharedMesh.bounds, 0f, out Bounds world)) return false;
                    IncludeWearBounds(ref bounds, world);
                }
                wear.GetComponentsInChildren(false, s_wearColliders);
                foreach (Collider collider in s_wearColliders)
                {
                    if (collider == null || !collider.gameObject.activeInHierarchy) continue;
                    Bounds local;
                    if (collider is BoxCollider bc) local = new Bounds(bc.center, bc.size);
                    else if (collider is MeshCollider mc && mc.sharedMesh != null) local = mc.sharedMesh.bounds;
                    else continue; // Only these classes generate cached near-plane proxy geometry.
                    if (!TryBoundMesh(collider.transform.localToWorldMatrix, default, local, 0f, out Bounds world))
                        return false;
                    IncludeWearBounds(ref bounds, world);
                }
                return true;
            }
            finally
            {
                s_wearRenderers.Clear(); s_wearMaterials.Clear(); s_wearFilters.Clear(); s_wearColliders.Clear();
            }
        }

        internal static Bounds? UnionWearBounds(Bounds? before, Bounds? after)
        {
            if (after.HasValue) IncludeWearBounds(ref before, after.Value);
            return before;
        }

        // The frame a look last changed: its batched model only switches just before that frame is
        // drawn, so no face is redrawn until the next one, or it kept the old shadow.
        private static int s_swapFrame = -1;

        internal static void PartsSwapped(Component who, Bounds? knownBounds = null)
        {
            if (s_sharedGeometry) ClearRootGeometry();
            if (Instance == null || who == null) return;
            s_swapFrame = Time.frameCount;
            Bounds all;
            if (knownBounds.HasValue) all = knownBounds.Value;
            else
            {
                who.GetComponentsInChildren(true, SwappedFilters);
                all = default;
                bool any = false;
                foreach (MeshFilter filter in SwappedFilters)
                {
                    if (filter == null || filter.sharedMesh == null) continue;
                    // worked out from the mesh: a switched-off renderer has no bounds to ask for
                    Bounds local = filter.sharedMesh.bounds;
                    Matrix4x4 m = filter.transform.localToWorldMatrix;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 corner = m.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents,
                            new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)));
                        if (!any) { all = new Bounds(corner, Vector3.zero); any = true; }
                        else all.Encapsulate(corner);
                    }
                }
                SwappedFilters.Clear();
                if (!any) return;
            }
            Transform root = who.transform.root;
            bool item = root.GetComponent<ItemDrop>() != null;
            root.GetComponentsInChildren(true, SwappedRenderers);
            SwappedParts.Clear();
            foreach (Renderer r in SwappedRenderers)
                // items on stands and placed food under another object stay as they are
                if (item || !StandVisuals.Contains(r) && !DropVisuals.Contains(r))
                    SwappedParts.Add(r);
            SwappedRenderers.Clear();
            try { Notify(ChangeKind.Swapped, root, who.transform.position, who, all); }
            finally { SwappedParts.Clear(); }
        }

        // A chest's lid flipping: as quick as something you placed, and only the part of each face
        // round the chest is redrawn. Chests on ships and carts keep the ordinary way.
        internal static void LidFlipped(Container chest)
        {
            Transform root = chest.transform.root;
            if (root.GetComponent<Piece>() == null || root.GetComponent<Rigidbody>() != null)
            {
                PieceChanged(chest.transform.position, 0f, chest);
                return;
            }
            s_interaction++;
            try { PartsSwapped(chest); }
            finally { s_interaction--; }
        }

        // The changed object taken out of one light's lists and put back as it is now, the rest kept.
        // False: the lists have to be searched again (the light's own object, which is sorted apart;
        // food not yet taken in as placed).
        private static void RemoveSwapped(Tracked t) => RemoveParts(t, SwappedParts);

        private static void RemoveParts(Tracked t, HashSet<Renderer> parts)
        {
            CompactParts(t.Explicit,t.ExplicitSub,parts);
            CompactParts(t.Direct,t.DirectSub,parts);
            CompactSheets(t.Sheets,parts);
        }
        private static void CompactSheets(List<Renderer> renderers,HashSet<Renderer> parts)
        {
            int n=renderers.Count,write=0;
            while(write<n&&!parts.Contains(renderers[write]))write++;
            if(write==n)return;
            for(int read=write+1;read<n;read++)
            {
                Renderer r=renderers[read];
                if(!parts.Contains(r))renderers[write++]=r;
            }
            renderers.RemoveRange(write,n-write);
        }

        private static void CompactParts(List<Renderer> renderers,List<int> subs,HashSet<Renderer> parts)
        {
            int n=renderers.Count,write=0;
            while(write<n&&!parts.Contains(renderers[write]))write++;
            if(write==n)return;
            for(int read=write+1;read<n;read++)
            {
                Renderer r=renderers[read];
                if(parts.Contains(r))continue;
                renderers[write]=r;subs[write]=subs[read];write++;
            }
            renderers.RemoveRange(write,n-write);
            subs.RemoveRange(write,n-write);
        }

        // A light whose casters are still being gathered over frames (ShadowCache.Jobs) gets the change
        // in what it's gathering, as the finished lists replace the ones Resort and placing patched.
        // A piece placed: sorted in with the rest unless it's there. A look changed: the old parts
        // out of the lists so far, the object sorted again unless it's still waiting its turn.
        private struct SwapPatch
        {
            internal ItemDrop Item;
            internal DropCaster Drop;
            private bool _resolved, _sorted;
            private PlacedPatchParts _parts;

            internal void AddPlaced(Tracked t)
            {
                if (_parts == null) _parts = s_placedPatchFree.Count != 0 ? s_placedPatchFree.Pop() : new PlacedPatchParts();
                _parts.Add(t, Drop.Renderers);
            }

            internal void Release()
            {
                if (_parts == null) return;
                _parts.Reset();
                if (s_placedPatchFree.Count < 8) s_placedPatchFree.Push(_parts);
                _parts = null;
            }

            internal void Resolve(Transform root)
            {
                if (_resolved) return;
                _resolved = true;
                Item = root.GetComponent<ItemDrop>();
                if (Item != null) Drops.TryGetValue(Item, out Drop);
            }

            internal void Sort(Transform root)
            {
                if (_sorted) return;
                _sorted = true;
                Instancing.SortAgain(root);
            }
        }

        private static void PatchPrep(Prep pr, ref SwapPatch patch)
        {
            if (s_change == ChangeKind.Placed)
            {
                if (!pr.Roots.Contains(s_changeRoot)) pr.Roots.Add(s_changeRoot);
                return;
            }
            // a machine's moving parts, now drawn by the moving maps: out of what's sorted so far
            if (s_change == ChangeKind.Machine) { RemoveParts(pr.P, MachineHidden); return; }
            if (s_change != ChangeKind.Swapped) return;
            RemoveSwapped(pr.P);
            patch.Resolve(s_changeRoot);
            ItemDrop item = patch.Item;
            if (item != null)
            {
                // placed food goes in by its own renderers; a loose item never enters a static map
                if (patch.Drop != null && patch.Drop.Placed)
                    patch.AddPlaced(pr.P);
                return;
            }
            int at = pr.Roots.IndexOf(s_changeRoot);
            if (at < 0 || at < pr.Next) pr.Roots.Add(s_changeRoot);
        }

        // What a light's lists need for this change, short of searching again; false: they need it.
        private static bool PatchLists(Tracked t, bool proxyChanged, ref SwapPatch patch)
        {
            if (!t.ListsReady) return false;
            switch (s_change)
            {
                case ChangeKind.Placed:
                    if (!t.AddedRoots.Contains(s_changeRoot)) t.AddedRoots.Add(s_changeRoot);
                    t.ProxiesStale |= proxyChanged; return true;
                case ChangeKind.Broken: t.ProxiesStale |= proxyChanged; return true;
                // a machine's moving parts (a spinning wheel, a refinery): the piece itself came in as
                // placed, and its sorting hides them (SortRoot); nothing to search
                case ChangeKind.Machine: return true;
                // ground and scenery: what's gone or moved is skipped when drawn
                case ChangeKind.Area: t.ProxiesStale |= proxyChanged; return true;
                case ChangeKind.Swapped: t.ProxiesStale |= proxyChanged; return Resort(t, s_changeRoot, ref patch);
            }
            return false;
        }

        private static bool Resort(Tracked t, Transform root, ref SwapPatch patch)
        {
            if (root == t.Light.transform.root) return false;
            patch.Resolve(root);
            DropCaster drop = patch.Drop;
            if (patch.Item != null && (drop == null || !drop.Placed)) return false;
            RemoveSwapped(t);
            patch.Sort(root); // one registry invalidation per synchronous notification
            if (drop != null)
            {
                // placed food (a feast) goes in by its own renderers, those switched on now
                patch.AddPlaced(t);
            }
            else if (!t.AddedRoots.Contains(root))
                t.AddedRoots.Add(root); // sorted in before its next face is drawn (RedrawFace)
            return true;
        }

        private static void PieceChangedCore(Vector3 position, float settle, Object who)
        {
            ShadowCache cache = Instance;
            if (cache == null) return;
            Bounds affected = default;
            bool hasBounds = false;
            if (s_change == ChangeKind.Swapped || s_change == ChangeKind.Area) { affected = s_changeBounds; hasBounds = true; }
            else if (who is Component piece)
            {
                ChangedPieceRenderers.Clear();
                piece.GetComponentsInChildren(true, ChangedPieceRenderers);
                bool hasAnyRenderer = false;
                foreach (Renderer renderer in ChangedPieceRenderers)
                {
                    if (renderer == null) continue;
                    hasAnyRenderer = true;
                    // Particle effects aren't a solid shadow caster; their
                    // enormous animated bounds can invalidate every light.
                    if (!CastsHere(renderer))
                        continue;
                    if (!hasBounds) { affected = renderer.bounds; hasBounds = true; }
                    else affected.Encapsulate(renderer.bounds);
                }
                ChangedPieceRenderers.Clear();
                // OnDestroy can run after Unity disables the last Renderer.
                // A destroyed piece still invalidates nearby faces by pivot.
                if (!hasBounds && !hasAnyRenderer && s_change != ChangeKind.Broken) return;
            }
            Bounds damage = default;
            bool boundedChange = false;
            // ground and scenery have no object to ask: the box itself is what changed
            if (s_change == ChangeKind.Area) { damage = affected; boundedChange = true; }
            else if (s_change == ChangeKind.Broken)
                boundedChange = TakeBoundedChange(who, out damage);
            else if (s_change == ChangeKind.Swapped || Interacting && s_change == ChangeKind.Placed)
                boundedChange = TakeBoundedChange(who, out damage);
            if (boundedChange)
            {
                // A look change keeps the faces it chose (narrowed for some wear); only the rectangle
                // takes in the whole piece.
                if (s_change == ChangeKind.Swapped) damage.Encapsulate(affected);
                else if (hasBounds) affected.Encapsulate(damage); else { affected = damage; hasBounds = true; }
                if (s_change != ChangeKind.Swapped) damage = affected;
            }
            // The kept maps and active slots use the same affected extent.
            Vector3 changeCenter = hasBounds ? affected.center : position;
            float extent = hasBounds ? affected.extents.magnitude : 0f;
            float changeRadius = hasBounds ? extent + 0.05f : 1f;
            NoteChange(changeCenter, extent + 4f);
            Trace.Note("box " + affected.size + ", bounded=" + boundedChange);
            // yours, or ground and scenery whoever changed it: shown without waiting
            bool now = Interacting || s_change == ChangeKind.Area;
            bool dirtied = false;
            SwapPatch patch = default;
            try
            {
                foreach (Tracked t in cache._slots)
                {
                    if (t == null || t.Light == null) continue;
                    // a changed look matters only to a light that reaches it: its map holds nothing further
                    float reach = Range(t) + (s_change == ChangeKind.Swapped || s_change == ChangeKind.Area ? 0f : 4f);
                    float reach2 = reach * reach;
                    Vector3 nearest = hasBounds ? affected.ClosestPoint(t.Center) : position;
                    // A pending gather can have a different center from the published map.
                    // New objects must invalidate a lookahead search before it is consumed.
                    if (s_preps.TryGetValue(t, out Prep gathering))
                    {
                        Vector3 p = hasBounds ? affected.ClosestPoint(gathering.Center) : position;
                        if ((gathering.Center - p).sqrMagnitude < reach2) PatchPrep(gathering, ref patch);
                    }
                    else if (s_change == ChangeKind.Placed &&
                             s_searches.TryGetValue(t, out Search searching))
                    {
                        Vector3 p = hasBounds ? affected.ClosestPoint(searching.Center) : position;
                        if ((searching.Center - p).sqrMagnitude < reach2) CancelSearch(t);
                    }
                    if ((t.Center - nearest).sqrMagnitude >= reach2) { Trace.Note("  light " + t.Light.name + "#" + t.Light.GetInstanceID() + " out of range"); continue; }
                    Trace.Note("  light " + t.Light.name + "#" + t.Light.GetInstanceID() + " in range " + Range(t).ToString("0.0") + ", ready=" + t.Ready + ", dirty=" + t.Dirty);
                    // For a completed map, a local piece change only affects the
                    // cube directions subtended by that piece. Reuse the already
                    // face redraw queue rather than refreshing
                    // all SIX faces of every nearby light. This matters for a
                    // refinery surrounded by sconces/iron bars: otherwise its
                    // shadows can appear or disappear seconds after the edit.
                    // Never interrupt a full map already being rendered: leave
                    // its next complete refresh queued instead.
                    if (hasBounds && cache.Unseen(t, affected))
                    {
                        Trace.Note("    behind walls, skipped");
                        if (!PatchLists(t, false, ref patch)) t.ListsReady = false; // for later redraws
                        continue;
                    }
                    if (now ? PatchVisible(cache, t) : t.Ready && t.Face < 0 && !t.Dirty)
                    {
                        int changedFaces = FacesFor(changeCenter - t.Center, changeRadius);
                        if (changedFaces != 0)
                        {
                            // Use the same dirty-rectangle projection as moving maps,
                            // but only for changes with a known old/new extent.
                            float near = NearPlane(t);
                            bool proxyChanged = near > 0.06f && (!boundedChange || damage.SqrDistance(t.CacheCenter) <= near * near);
                            if (s_change == ChangeKind.Placed && Interacting && boundedChange && who is Piece placed &&
                                CanAdd(t, proxyChanged, changedFaces))
                            {
                                PatchLists(t, proxyChanged, ref patch); // for its next full redraw
                                Trace.Note("    piece added on top, faces mask " + changedFaces);
                                s_additions.Add(new Addition { T = t, Piece = placed, Faces = changedFaces });
                                continue;
                            }

                            if (boundedChange && t.ListsReady && !t.Dirty && !proxyChanged && !t.ProxiesStale)
                                QueueBoundedFaces(t, changedFaces, damage);
                            else QueueFullFaces(t, changedFaces);
                            Trace.Note("    faces mask " + changedFaces + " marked, rectangle=" + (boundedChange && t.ListsReady && !t.Dirty && !proxyChanged && !t.ProxiesStale) + ", listsReady=" + t.ListsReady + ", proxyChanged=" + proxyChanged);
                            // A piece placed or broken: its lists are patched, not searched again.
                            if (!PatchLists(t, proxyChanged, ref patch)) t.ListsReady = false;
                            if (now) Interacted(t, changeCenter, changeRadius); // placed or broken by you
                            dirtied = true;
                        }
                    }
                    else
                    {
                        // World streaming may generate many Piece.Awake calls.
                        // Neither abort the current six-face map nor repeatedly
                        // extend the initial map's debounce deadline.
                        if (!t.Dirty)
                        {
                            t.Dirty = true;
                            t.DirtyAt = Time.time + settle;
                        }
                        if (now) Interacted(t, changeCenter, changeRadius);
                        Trace.Note("    whole map marked for a redraw");
                        t.SizeOnly = false; // something round it changed: searched again
                        dirtied = true;
                    }
                }
            }
            finally { patch.Release(); }
            if (dirtied && now)
            {
                // ground and scenery: this frame, also the one you place with the hoe
                if (s_change == ChangeKind.Area) s_redrawNow = true;
                else RequestRedrawNow();
            }
            if (dirtied)
            {
                if (StreamingRemoval.IsUnloading(who as Component)) cache.WakeAt(Time.frameCount + 2);
                else if (now) cache.WakeRenders();
                else cache.WakeAt(Time.frameCount + 1);
            }
        }

    }
}
