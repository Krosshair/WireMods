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
            if (DistanceShader == null) return null;
            bool cutout = orig.HasProperty("_Cutoff");
            if (!cutout && orig.GetTag("RenderType", false, "") != "Opaque") return null;
            if (s_sheetPass == -2)
            {
                var probe = new Material(DistanceShader);
                s_sheetPass = probe.FindPass("WIRESHEET");
                Object.Destroy(probe);
            }
            if (s_sheetPass < 0) return null;
            if (Sheets.TryGetValue(orig, out Material m) && m != null) return m;
            Texture tex = orig.HasProperty("_MainTex") ? orig.mainTexture : null;
            if (tex == null) return null;
            m = new Material(DistanceShader) { hideFlags = HideFlags.HideAndDontSave, mainTexture = tex,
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
                if (_groupCount == Groups.Count) Groups.Add(new Group());
                Group g = Groups[_groupCount++];
                g.Center = b.center;
                g.Radius = radius;
                g.Hash = Time.frameCount; // moving every frame they last
                g.Character = false;
                g.Volatile = true;
                g.Kind = KindDrop;
                g.Owner = null;
                g.Start = start;
                g.Count = 1;
            }
        }

        internal static void PieceGone(Piece piece)
        {
            if (Ghosts.Remove(piece)) return;
            Timing.Count(Timing.Part.PieceUnloaded);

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
            bool removed = nview != null && nview.GetZDO() == null;
            bool previousFood = s_removing;
            s_removing = placedFood || removed || previousFood;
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
                if ((placedFood || removed) && Instance != null)
                    Instance.WakeAt(Time.frameCount + 2);
            }
        }

        // A building piece appeared or went away: lights whose range reaches it re-render.
        internal static void PieceChanged(Vector3 position, Object who) => PieceChanged(position, SettleSeconds, who);

        // Renderer bounds, rather than only the pivot, catch long beams and
        // iron bars intersecting a light's range. Reused list; only on change.
        private static readonly List<Renderer> ChangedPieceRenderers = new List<Renderer>(16);

        internal static void PieceChanged(Vector3 position, float settle, Object who) { long t0 = Timing.Start(); PieceChangedCore(position, settle, who); Timing.Stop(Timing.Part.Changed, t0); }

        // Parts of a standing thing switched for others (Swapped): the lights that reach any of its
        // models, switched on or not, redraw the faces it's on, and only it is sorted into their lists
        // again (Resort).
        private static readonly List<Renderer> SwappedRenderers = new List<Renderer>(32);
        private static readonly HashSet<Renderer> SwappedParts = new HashSet<Renderer>();
        private static readonly List<MeshFilter> SwappedFilters = new List<MeshFilter>(16);
        internal static void PartsSwapped(Component who)
        {
            if (Instance == null || who == null) return;
            who.GetComponentsInChildren(true, SwappedFilters);
            Bounds all = default;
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

        // The changed object taken out of one light's lists and put back as it is now, the rest kept.
        // False: the lists have to be searched again (the light's own object, which is sorted apart;
        // food not yet taken in as placed).
        private static void RemoveSwapped(Tracked t) => RemoveParts(t, SwappedParts);

        private static void RemoveParts(Tracked t, HashSet<Renderer> parts)
        {
            for (int i = t.Explicit.Count - 1; i >= 0; --i)
                if (parts.Contains(t.Explicit[i])) { t.Explicit.RemoveAt(i); t.ExplicitSub.RemoveAt(i); }
            for (int i = t.Direct.Count - 1; i >= 0; --i)
                if (parts.Contains(t.Direct[i])) { t.Direct.RemoveAt(i); t.DirectSub.RemoveAt(i); }
            t.Sheets.RemoveAll(r => parts.Contains(r));
        }

        // A light whose casters are still being gathered over frames (ShadowCache.Jobs) gets the change
        // in what it's gathering, as the finished lists replace the ones Resort and placing patched.
        // A piece placed: sorted in with the rest unless it's there. A look changed: the old parts
        // out of the lists so far, the object sorted again unless it's still waiting its turn.
        private static void PatchPrep(Prep pr)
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
            ItemDrop item = s_changeRoot.GetComponent<ItemDrop>();
            if (item != null)
            {
                // placed food goes in by its own renderers; a loose item never enters a static map
                if (Drops.TryGetValue(item, out DropCaster drop) && drop.Placed)
                    foreach (Renderer r in drop.Renderers)
                        if (r != null) AddStaticItemRenderer(pr.P, r);
                return;
            }
            int at = pr.Roots.IndexOf(s_changeRoot);
            if (at < 0 || at < pr.Next) pr.Roots.Add(s_changeRoot);
        }

        // What a light's lists need for this change, short of searching again; false: they need it.
        private static bool PatchLists(Tracked t)
        {
            if (!t.DoorPrepared) return false;
            switch (s_change)
            {
                case ChangeKind.Placed: t.AddedRoots.Add(s_changeRoot); return true;
                case ChangeKind.Broken: t.ProxiesStale = true; return true;
                // a machine's moving parts (a spinning wheel, a refinery): the piece itself came in as
                // placed, and its sorting hides them (SortRoot); nothing to search
                case ChangeKind.Machine: return true;
                case ChangeKind.Swapped: return Resort(t, s_changeRoot);
            }
            return false;
        }

        private static bool Resort(Tracked t, Transform root)
        {
            if (root == t.Light.transform.root) return false;
            ItemDrop item = root.GetComponent<ItemDrop>();
            DropCaster drop = null;
            if (item != null && !(Drops.TryGetValue(item, out drop) && drop.Placed)) return false;
            RemoveSwapped(t);
            if (drop != null)
            {
                // placed food (a feast) goes in by its own renderers, those switched on now
                foreach (Renderer r in drop.Renderers)
                    if (r != null) AddStaticItemRenderer(t, r);
            }
            else if (!t.AddedRoots.Contains(root))
                t.AddedRoots.Add(root); // sorted in before its next face is drawn (RenderDoorFace)
            return true;
        }

        private static void PieceChangedCore(Vector3 position, float settle, Object who)
        {
            ShadowCache cache = Instance;
            if (cache == null) return;
            Bounds affected = default;
            bool hasBounds = false;
            if (s_change == ChangeKind.Swapped) { affected = s_changeBounds; hasBounds = true; }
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
            // the slots below use their range + 4 m round a piece: the same for kept maps
            NoteChange(hasBounds ? affected.center : position, (hasBounds ? affected.extents.magnitude : 0f) + 4f);
            bool dirtied = false;
            foreach (Tracked t in cache._slots)
            {
                if (t == null || t.Light == null) continue;
                // a changed look matters only to a light that reaches it: its map holds nothing further
                float reach = Range(t) + (s_change == ChangeKind.Swapped ? 0f : 4f);
                Vector3 nearest = hasBounds ? affected.ClosestPoint(t.Center) : position;
                if ((t.Center - nearest).sqrMagnitude >= reach * reach) continue;
                // casters being gathered for it (or searched a frame ahead) get the change too
                if (s_preps.TryGetValue(t, out Prep gathering)) PatchPrep(gathering);
                else if (s_change == ChangeKind.Placed) s_searches.Remove(t); // a search made before it can't hold it
                // For a completed map, a local piece change only affects the
                // cube directions subtended by that piece. Reuse the already
                // supported door/shutter face queue rather than refreshing
                // all SIX faces of every nearby light. This matters for a
                // refinery surrounded by sconces/iron bars: otherwise its
                // shadows can appear or disappear seconds after the edit.
                // Never interrupt a full map already being rendered: leave
                // its next complete refresh queued instead.
                if (Interacting ? PatchVisible(cache, t) : t.Ready && t.Face < 0 && !t.Dirty)
                {
                    Vector3 changeCenter = hasBounds ? affected.center : position;
                    float changeRadius = hasBounds ? affected.extents.magnitude + 0.05f : 1f;
                    int changedFaces = FacesFor(changeCenter - t.Center, changeRadius);
                    if (changedFaces != 0)
                    {
                        int newlyQueuedFaces = changedFaces & ~t.DoorFaces;
                        // Count newly added face bits, not repeated notifications for the same pending face.
                        if (newlyQueuedFaces != 0) Timing.Count(Timing.Part.DoorFacesQueued);
                        t.DoorFaces |= changedFaces; Timing.Count(Timing.Part.ByPiece);
                        // A piece placed or broken: its lists are patched, not searched again.
                        if (!PatchLists(t)) t.DoorPrepared = false;
                        if (Interacting) Interacted(t, changeCenter, changeRadius); // placed or broken by you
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
                    if (Interacting) Interacted(t, hasBounds ? affected.center : position, hasBounds ? affected.extents.magnitude + 0.05f : 1f);
                    t.SizeOnly = false; // something round it changed: searched again
                    dirtied = true;
                }
            }
            if (dirtied && Interacting) StrongestNow();
            if (dirtied) cache.WakeRenders();
        }

    }
}
