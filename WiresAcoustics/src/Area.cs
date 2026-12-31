using System.Collections.Generic;
using UnityEngine;

namespace WiresAcoustics
{
    // Every sound comes from something with a shape: a hearth, a door, a troll, a cart. Its shape is
    // taken from that thing's colliders (the object the sound is attached to, or the one the game
    // made it for), roughly, as a box: a sound with no such object (an effect left at a point) is a
    // point. From the shape:
    //  - the thing making the sound never hides it (rays to it skip its own colliders);
    //  - its sounds are made where they happen on it (Spots: a chest's lid, a fire's flame, the
    //    middle of a door), and a fire's own sounds are moved to its flame (Voice);
    //  - it sounds as wide as it looks from where you are (Directions: the HRTF's direction is scaled
    //    down by the angle it covers): a hearth across the hall is a point, up close it's in front
    //    of you.
    // Objects bigger than 8 m across (a whole location or dungeon) aren't a sound's shape: those
    // sounds are points.
    internal static class Area
    {
        private struct Shape { internal Vector3 Center, Half; internal bool Valid; }
        private static readonly Dictionary<int, Shape> Shapes = new Dictionary<int, Shape>();
        // Equipped weapon models often have no physics colliders. Cache their
        // *visible* mesh bounds separately from collider-based world shapes.
        private static readonly Dictionary<int, Shape> WeaponShapes = new Dictionary<int, Shape>();
        private const float Biggest = 4f; // half-size

        // Index only the live filters with a shape root. Intrusive links
        // avoid allocating a list for each creature/piece/sound lifetime.
        // No cached parent hierarchy: a reparented object is tested live.
        private static readonly Dictionary<Transform, AcousticFilter> Owners =
            new Dictionary<Transform, AcousticFilter>();
        private static readonly List<Transform> Children = new List<Transform>(32);

        internal static void Track(AcousticFilter f)
        {
            Transform root = f.ShapeRoot;
            if (ReferenceEquals(root, null)) return;
            Owners.TryGetValue(root, out AcousticFilter head);
            f.AreaPrev = null;
            f.AreaNext = head;
            if (!ReferenceEquals(head, null)) head.AreaPrev = f;
            Owners[root] = f;
        }

        internal static void Untrack(AcousticFilter f)
        {
            Transform root = f.ShapeRoot;
            if (ReferenceEquals(root, null)) return;
            AcousticFilter prev = f.AreaPrev, next = f.AreaNext;
            if (!ReferenceEquals(prev, null)) prev.AreaNext = next;
            else if (Owners.TryGetValue(root, out AcousticFilter head) && ReferenceEquals(head, f))
            {
                if (ReferenceEquals(next, null)) Owners.Remove(root);
                else Owners[root] = next;
            }
            if (!ReferenceEquals(next, null)) next.AreaPrev = prev;
            f.AreaPrev = f.AreaNext = null;
        }

        private static void ForgetShape(Transform root)
        {
            int id = root.GetInstanceID();
            Shapes.Remove(id);
            WeaponShapes.Remove(id);
        }

        private static void Mark(AcousticFilter head)
        {
            for (AcousticFilter f = head; !ReferenceEquals(f, null); f = f.AreaNext)
                if (f != null) f.AreaKnown = false;
        }

        private static void Descendant(Transform root)
        {
            if (Owners.TryGetValue(root, out AcousticFilter head))
            {
                Mark(head);
                ForgetShape(root);
            }
        }

        // Rebuild a shape only when the underlying geometry changes.
        // The old predicate was equality OR either direction of IsChildOf.
        // Ancestors are already visited for the shape caches; look up their
        // members there. For descendants, walk a small changed hierarchy or
        // fall back to checking distinct live roots, never every sound.
        internal static void Invalidate(Transform owner)
        {
            if (owner == null) return;
            for (Transform t = owner; t != null; t = t.parent)
            {
                ForgetShape(t);
                if (Owners.TryGetValue(t, out AcousticFilter head)) Mark(head);
            }
            if (Owners.Count == 0 || owner.childCount == 0) return;

            // Limit native child traversal on a large hierarchy; the fallback
            // repeats only idempotent flag/cache invalidation.
            int budget = Owners.Count / 2;
            if (budget >= 8)
            {
                Children.Clear();
                Children.Add(owner);
                int seen = 0;
                for (int i = 0; i < Children.Count; i++)
                {
                    Transform t = Children[i];
                    int count = t.childCount;
                    if (count > budget - seen) break;
                    for (int j = 0; j < count; j++)
                    {
                        Transform child = t.GetChild(j);
                        if (child == null) continue;
                        Descendant(child);
                        Children.Add(child);
                    }
                    seen += count;
                    if (i + 1 == Children.Count)
                    {
                        Children.Clear();
                        return;
                    }
                }
                Children.Clear();
            }
            foreach (var pair in Owners)
            {
                Transform root = pair.Key;
                if (root != null && root.IsChildOf(owner))
                {
                    Mark(pair.Value);
                    ForgetShape(root);
                }
            }
        }

        internal static void InvalidateAll()
        {
            Shapes.Clear();
            WeaponShapes.Clear();
            foreach (AcousticFilter f in AcousticFilter.Live)
                if (f != null) f.AreaKnown = false;
        }

        // Resolve a source from its nearest meaningful ancestor. A global
        // sound.root can be a whole scene, ship or other aggregate while the
        // emitter belongs to one smaller networked/physical object in it.
        // Explicit event ownership (ShapeRoot) still takes precedence.
        private static Transform NearestOwner(Transform sound)
        {
            if (sound == null || sound.parent == null) return null;
            for (Transform t = sound.parent; t != null; t = t.parent)
                if (t.GetComponent<ZNetView>() != null ||
                    t.GetComponent<Character>() != null ||
                    t.GetComponent<Piece>() != null ||
                    t.GetComponent<Container>() != null ||
                    t.GetComponent<Fireplace>() != null ||
                    t.GetComponent<Destructible>() != null ||
                    t.GetComponent<Rigidbody>() != null)
                    return t;
            return sound.root;
        }

        // A held start is still the same playback. Reuse its preparation only
        // while the same cached shape and scale remain, and no dynamic
        // placement (fire, machine, attached non-character sound) is needed.
        internal static bool ReusePrepared(AcousticFilter f, Transform sound)
        {
            if (!f.AreaKnown || f.FireLoop) return false;
            Transform owner = f.ShapeRoot;
            if (ReferenceEquals(owner, null))
                return sound.parent == null && f.ShapeHalf.Equals(Vector3.zero);
            if (owner == null || !f.AreaMeasuredScale.Equals(owner.lossyScale)) return false;
            var cache = f.WeaponSource ? WeaponShapes : Shapes;
            if (!cache.TryGetValue(owner.GetInstanceID(), out Shape shape) || !shape.Valid ||
                !shape.Center.Equals(f.ShapeCenter) || !shape.Half.Equals(f.ShapeHalf)) return false;
            return f.WeaponSource || sound.parent == null || !sound.IsChildOf(owner) ||
                   owner.GetComponent<Character>() != null;
        }

        // Once per sound: what it belongs to and that thing's box (cached per object).
        internal static void Measure(AcousticFilter f, Transform sound)
        {
            // Re-apply after a mod toggle (ReleaseAll resets SourceLevel),
            // without rescanning geometry or reading collider bounds.
            if (f.AreaKnown)
            {
                if (f.FireLoop) f.SourceLevel = FireLevelFromRange(f.AuthoredMaxDistance);
                return;
            }
            f.AreaKnown = true;
            Transform owner = f.ShapeRoot != null ? f.ShapeRoot : NearestOwner(sound);
            bool fire = owner != null && owner.GetComponent<Fireplace>() != null &&
                        sound.IsChildOf(owner) && f.Source != null && f.Source.loop;
            if (f.FireLoop && !fire) f.SourceLevel = 1f;
            f.FireLoop = fire;
            if (fire) f.SourceLevel = FireLevelFromRange(f.AuthoredMaxDistance);

            // A reused sound can change owner, or its original owner can lose
            // its colliders. Never let an earlier measured box silently leak
            // into the new playback's occlusion and HRTF calculations.
            f.ShapeCenter = Vector3.zero;
            f.ShapeHalf = Vector3.zero;
            f.AreaRadius = 0f;
            if (owner == null) return;
            Shape s;
            if (!Cached(owner, out s, f.WeaponSource))
                return;
            // A weapon sweep has already been positioned at the visible
            // weapon's midpoint; generic prefab recentering must not move it.
            if (!f.WeaponSource) Voice(sound, owner);
            // The cached half-size is in the owner's LOCAL coordinates.
            // Derive acoustic dimensions in metres using actual world scale.
            Vector3 scale = owner.lossyScale;
            f.AreaMeasuredScale = scale;
            Vector3 size = new Vector3(s.Half.x * Mathf.Abs(scale.x),
                s.Half.y * Mathf.Abs(scale.y), s.Half.z * Mathf.Abs(scale.z));
            // Shape affects the apparent source width and origin, never its
            // acoustic power. Power comes from Valheim's authored sound range.
            f.ShapeRoot = owner;
            f.ShapeCenter = s.Center;
            f.ShapeHalf = s.Half;
            f.AreaRadius = f.WeaponSource
                ? Mathf.Max(size.x, Mathf.Max(size.y, size.z))
                : Mathf.Max(size.x, size.z);
        }

        // A piece's own sounds sit wherever the prefab put them. A fire's (a sconce, a hearth, a
        // brazier) often at its base: moved to the fire itself (its light). Any other piece's sound
        // left at the piece's pivot (not placed by the prefab at all): moved to the middle of the
        // piece. On this instance, once. Characters' own sounds are placed elsewhere (Spots).
        private static void Voice(Transform sound, Transform owner)
        {
            if (sound.parent == null || !sound.IsChildOf(owner) || owner.GetComponent<Character>() != null) return;
            if (owner.GetComponent<Fireplace>() == null)
            {
                if ((sound.position - owner.position).sqrMagnitude >= 1e-4f) return;
                // A furnace's fire loop (smelter, charcoal kiln, blast furnace: "sfx_fire_loop" at the
                // pivot in their prefabs) burns in its firebox, where the prefab has its fire's light.
                if (sound.name.IndexOf("fire", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Light fire = NearestLight(owner, sound.position, true);
                    if (fire != null) { sound.position = fire.transform.position; return; }
                }
                // A machine's working sound (the eitr refinery's) comes from the parts its work
                // animation turns: its rig's joints, the rig's root left out.
                if (owner.GetComponent<Smelter>() != null) { if (MovingParts(owner, out Vector3 parts)) { sound.position = parts; return; } }
                // A hum kept with a glow in the prefab (the Galdr table's, beside its floating orb's
                // light): from that glow.
                else
                    foreach (Transform t in sound.parent)
                        if (t.gameObject.activeInHierarchy && t.GetComponent<Light>() is Light glow && glow.enabled)
                        { sound.position = t.position; return; }
                if (CenterOf(owner, out Vector3 mid)) sound.position = mid;
                return;
            }
            Light best = NearestLight(owner, sound.position, false);
            if (best != null) sound.position = best.transform.position;
        }

        // The middle of the joints of a piece's shown animated model (world). Its joints turn in
        // place, so the point holds while it works.
        private static bool MovingParts(Transform owner, out Vector3 at)
        {
            at = default;
            int n = 0;
            foreach (SkinnedMeshRenderer skin in owner.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                if (skin == null || !skin.enabled || skin.bones == null) continue;
                foreach (Transform b in skin.bones)
                    if (b != null && b != skin.rootBone) { at += b.position; n++; }
            }
            if (n == 0) return false;
            at /= n;
            return true;
        }

        // The top of a chest's box (world), where its lid opens: where its open and close sounds come
        // from (Follow). False without a usable shape.
        internal static bool TopOf(Transform owner, out Vector3 top)
        {
            top = default;
            if (!Cached(owner, out Shape s)) return false;
            top = owner.TransformPoint(s.Center + Vector3.up * s.Half.y);
            return true;
        }

        // The middle of a piece's box (world).
        internal static bool CenterOf(Transform owner, out Vector3 at)
        {
            at = default;
            if (!Cached(owner, out Shape s)) return false;
            at = owner.TransformPoint(s.Center);
            return true;
        }

        // A fire's flame: its nearest lit light to the middle of the piece, else the middle.
        internal static bool FlameOf(Transform owner, out Vector3 at)
        {
            bool have = CenterOf(owner, out at);
            Vector3 mid = have ? at : owner.position;
            Light light = NearestLight(owner, mid, false);
            if (light != null) { at = light.transform.position; have = true; }
            return have;
        }

        private static Light NearestLight(Transform owner, Vector3 at, bool includeInactive)
        {
            Light best = null;
            float bestD = float.MaxValue;
            foreach (Light l in owner.GetComponentsInChildren<Light>(includeInactive))
            {
                if (!includeInactive && (l == null || !l.enabled)) continue;
                float d = (l.transform.position - at).sqrMagnitude;
                if (d < bestD) { bestD = d; best = l; }
            }
            return best;
        }

        private static bool Cached(Transform owner, out Shape s, bool weapon = false)
        {
            s = default;
            if (owner == null) return false;
            var cache = weapon ? WeaponShapes : Shapes;
            int id = owner.GetInstanceID();
            if (!cache.TryGetValue(id, out s))
            {
                if (cache.Count > (weapon ? 4096 : 8192)) cache.Clear();
                s = weapon ? WeaponOf(owner) : Of(owner);
                cache[id] = s;
            }
            return s.Valid;
        }

        // A moving swing comes from the visible blade/head, not the palm.
        // Weapon models commonly lack physics colliders. Derive the rotated
        // box from actual mesh bounds, cache it per held visual instance,
        // and reuse it for all swings from this equipped item.
        internal static bool WeaponCenterOf(Transform weapon, out Vector3 center)
        {
            center = default;
            if (!Cached(weapon, out Shape shape, true)) return false;
            center = weapon.TransformPoint(shape.Center);
            return true;
        }



        private static Shape WeaponOf(Transform weapon)
        {
            Bounds local = default;
            bool have = false;
            foreach (MeshFilter mesh in weapon.GetComponentsInChildren<MeshFilter>(false))
            {
                if (mesh == null || mesh.sharedMesh == null) continue;
                MeshRenderer visible = mesh.GetComponent<MeshRenderer>();
                if (visible == null || !visible.enabled) continue;
                AddCorners(weapon, mesh.transform, mesh.sharedMesh.bounds,
                    ref local, ref have);
            }
            foreach (SkinnedMeshRenderer skin in weapon.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                if (skin == null || !skin.enabled || skin.sharedMesh == null) continue;
                AddCorners(weapon, skin.transform, skin.localBounds,
                    ref local, ref have);
            }
            if (!have) return Of(weapon); // a collider-only weapon model
            return ShapeFromBounds(weapon, local);
        }

        private static Shape Of(Transform owner)
        {
            Bounds local = default;
            bool have = false;
            // A fire is heard from its flames, not from the stone or iron that holds them: the space its
            // particles come out of (every fuel level's, so it's the same whatever the fire has left).
            if (owner.GetComponent<Fireplace>() != null)
            {
                foreach (ParticleSystem p in owner.GetComponentsInChildren<ParticleSystem>(true))
                    AddEmitter(owner, p, ref local, ref have);
                if (have) return ShapeFromBounds(owner, local);
            }
            // Characters are represented by the body capsule, not the
            // weapons and carried equipment included in their hierarchy.
            if (owner.GetComponent<Character>() != null &&
                owner.GetComponent<CapsuleCollider>() is CapsuleCollider body &&
                body.enabled && !body.isTrigger)
                AddCollider(owner, body, ref local, ref have);
            else
                foreach (Collider c in owner.GetComponentsInChildren<Collider>())
                {
                    if (c == null || c.isTrigger || !c.enabled) continue;
                    AddCollider(owner, c, ref local, ref have);
                }
            return have ? ShapeFromBounds(owner, local) : default;
        }

        private static Shape ShapeFromBounds(Transform owner, Bounds local)
        {
            Vector3 half = local.extents;
            Vector3 scale = owner.lossyScale;
            if (half.x * Mathf.Abs(scale.x) > Biggest ||
                half.y * Mathf.Abs(scale.y) > Biggest ||
                half.z * Mathf.Abs(scale.z) > Biggest) return default;
            return new Shape { Center = local.center, Half = half, Valid = true };
        }

        // Include actual oriented collider bounds in the owner's local
        // coordinates. A prefab rotated in the world must not turn its
        // surface box into a larger world-aligned box or mix coordinate
        // spaces when deriving sound origins.
        private static void AddCollider(Transform owner, Collider c,
            ref Bounds combined, ref bool have)
        {
            Bounds box;
            Transform ct = c.transform;
            if (c is BoxCollider bc)
                box = new Bounds(bc.center, bc.size);
            else if (c is SphereCollider sc)
                box = new Bounds(sc.center, Vector3.one * (2f * sc.radius));
            else if (c is CapsuleCollider cc)
            {
                float r = cc.radius;
                Vector3 h = Vector3.one * (r * 2f);
                h[cc.direction] = Mathf.Max(cc.height, r * 2f);
                box = new Bounds(cc.center, h);
            }
            else if (c is MeshCollider mc && mc.sharedMesh != null)
                box = mc.sharedMesh.bounds;
            else
            {
                // Unknown collider: its world AABB is conservative.
                // Still transform all corners into the SAME local space.
                Bounds world = c.bounds;
                AddCorners(owner, null, world, ref combined, ref have);
                return;
            }
            AddCorners(owner, ct, box, ref combined, ref have);
        }

        private static void AddEmitter(Transform owner, ParticleSystem particles,
            ref Bounds combined, ref bool have)
        {
            ParticleSystem.ShapeModule shape = particles.shape;
            Matrix4x4 at = particles.transform.localToWorldMatrix;
            Vector3 size = Vector3.zero; // no shape: they all start at one point
            if (shape.enabled)
            {
                at *= Matrix4x4.TRS(shape.position, Quaternion.Euler(shape.rotation), shape.scale);
                if (shape.shapeType == ParticleSystemShapeType.Box) size = Vector3.one;
                else if (shape.shapeType == ParticleSystemShapeType.Mesh)
                    size = shape.mesh != null ? shape.mesh.bounds.size : Vector3.zero;
                else size = Vector3.one * (2f * shape.radius);
            }
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = Vector3.Scale(size, new Vector3((i & 1) - .5f, (i >> 1 & 1) - .5f, (i >> 2) - .5f));
                Vector3 p = owner.InverseTransformPoint(at.MultiplyPoint3x4(corner));
                if (have) combined.Encapsulate(p);
                else { combined = new Bounds(p, Vector3.zero); have = true; }
            }
        }

        private static void AddCorners(Transform owner, Transform collider,
            Bounds bounds, ref Bounds combined, ref bool have)
        {
            Vector3 c = bounds.center, h = bounds.extents;
            for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                    for (int z = -1; z <= 1; z += 2)
                    {
                        Vector3 p = c + new Vector3(h.x * x, h.y * y, h.z * z);
                        Vector3 world = collider != null ? collider.TransformPoint(p) : p;
                        p = owner.InverseTransformPoint(world);
                        if (have) combined.Encapsulate(p);
                        else { combined = new Bounds(p, Vector3.zero); have = true; }
                    }
        }

        // The game's authored AudioSource.maxDistance is a design range, not
        // an absolute SPL measurement. Relative source amplitude is scaled
        // linearly with that range (inverse-distance law); at the same
        // listener distance, a 3 m fire is 20log10(3/10) = -10.46 dB
        // relative to a 10 m full-size reference. No collider-size guessing,
        // no arbitrary additional -18 dB clamp, no per-clip voice selection.
        // >=10 m stays at the game's own level, not artificially boosted.
        // Invalid ranges preserve authored volume, rather than mute a source.
        private const float ReferenceFireRange = 10f;
        private static float FireLevelFromRange(float authoredRange) =>
            authoredRange > 0f && !float.IsNaN(authoredRange) ?
                Mathf.Min(1f, authoredRange / ReferenceFireRange) : 1f;

        // Share of all around (0 a point, 1 surrounding you) a shape this wide covers from here.
        internal static float WidthAt(float radius, float dist) =>
            radius <= 0f ? 0f : Mathf.Clamp01(2f * Mathf.Atan2(radius, Mathf.Max(.1f, dist)) / Mathf.PI);
    }
}
