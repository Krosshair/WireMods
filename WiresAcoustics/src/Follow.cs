using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresAcoustics
{
    // Sounds that move with whatever made them. The game spawns many effect sounds at a point and
    // leaves them there (a creature's idle grunts and alert roar, hits, jumps, deaths): a troll's
    // roar stays where it started while the troll walks on. Here a sound spawned for a creature (the
    // effect's parent, or the creature whose idle/alert sound it is) keeps its place relative to it
    // until it ends or its owner is gone. The same for a character's own item sounds (equipping,
    // using, picking up, dropping: Equip says whose they are), and for a death: the wail follows the
    // falling body (the ragdoll the game spawns with it). Sounds the game already attaches or follows
    // are left as they are. Only sounds known to be the owner's follow it: a sound made by something
    // else near you (a gate you open, a tree you chop) stays where it was made. (Picking the nearest
    // player within 2.5 m glued those to you, turning with your character.)
    internal static class Follow
    {
        private struct Item { internal Transform Sound, Owner; internal Vector3 Offset; internal bool Ragdoll; }
        private static readonly HashSet<Transform> TrackedSounds = new HashSet<Transform>();
        private static readonly List<Item> Items = new List<Item>(32);
        private static readonly List<AcousticFilter> Filters = new List<AcousticFilter>(4); // reused: effects are made many times a second
        internal static Transform Owner; // set around the game's idle, alert and equip sounds (no parent passed)
        private static Container s_playingChest; // only inside that chest's open/close EffectList

        private static readonly AccessTools.FieldRef<Ragdoll, Rigidbody[]> RagdollBodies =
            AccessTools.FieldRefAccess<Ragdoll, Rigidbody[]>("m_bodies");

        private static Transform BodyOf(Ragdoll ragdoll)
        {
            // Awake has already found the active rigidbodies in hierarchy order.
            Rigidbody[] bodies = RagdollBodies(ragdoll);
            if (bodies != null && bodies.Length > 0 && bodies[0] != null &&
                bodies[0].gameObject.activeInHierarchy &&
                bodies[0].transform.IsChildOf(ragdoll.transform))
                return bodies[0].transform;
            // Another mod may have altered the ragdoll after Awake.
            Rigidbody rb = ragdoll.GetComponentInChildren<Rigidbody>();
            return rb != null ? rb.transform : ragdoll.transform;
        }

        [HarmonyPatch(typeof(EffectList), nameof(EffectList.Create))]
        private static class Created
        {
            // Before Valheim instantiates and plays terrain sound effects,
            // place raised-ground impacts on the new exposed surface.
            private static void Prefix(EffectList __instance, ref Vector3 basePos,
                out Container __state)
            {
                __state = s_playingChest;
                s_playingChest = null;
                if (!Plugin.Enabled.Value) return;
                TerrainAudio.Place(__instance, ref basePos);
                Container chest = Owner != null ? Owner.GetComponent<Container>() : null;
                if (chest == null || !(ReferenceEquals(__instance, chest.m_openEffects) ||
                                       ReferenceEquals(__instance, chest.m_closeEffects))) return;
                s_playingChest = chest;
                // The sound's FIRST occlusion check must use the real lid,
                // not the pivot later corrected by EffectList.Create.Postfix.
                if (Area.TopOf(chest.transform, out Vector3 lid)) basePos = lid;
            }

            private static void Finalizer(Container __state)
            {
                s_playingChest = __state;
            }

            private static void MarkRoots(GameObject[] effects, bool point)
            {
                bool yours = Interaction.Acting;
                foreach (GameObject go in effects)
                    if (go != null && go.GetComponent<ZSFX>() != null && EmitterPool.SourceFor(go) is AudioSource made)
                    {
                        AcousticFilter m = AcousticFilter.For(made);
                        m.MadeByYou = yours && Interaction.Near(go.transform.position);
                        if (m.MadeByYou) m.Touch = Interaction.Last;
                        if (point && made.spatialBlend >= .5f && !made.loop)
                        {
                            m.LocalizedEvent = true;
                            m.AreaKnown = false;
                        }
                    }
            }

            private static void Postfix(EffectList __instance, GameObject[] __result, Vector3 basePos, Transform baseParent)
            {
                if (!Plugin.Enabled.Value || __result == null || __result.Length == 0) return;
                // A visual-only effect has nothing to place or follow. Keep the tree
                // handover below even if its effect has no audio.
                bool hasSound = false;
                bool death = baseParent != null &&
                    baseParent.TryGetComponent(out Character dying) &&
                    ReferenceEquals(__instance, dying.m_deathEffects);
                if (death && !Plugin.Placement.Value)
                {
                    MarkRoots(__result, false);
                    if (PlayerSounds.IsCue(__instance)) PlayerSounds.MarkCue(__result);
                    return;
                }
                // Death effects contain a whole ragdoll and usually a separate
                // sound object. Remember which results actually contain audio,
                // rather than traversing the silent rig again for its filters.
                bool recordSoundRoots = death && __result.Length <= 64;
                ulong soundRoots = 0, silentRoots = 0;
                for (int i = 0; i < __result.Length; i++)
                {
                    GameObject go = __result[i];
                    if (go == null || go.GetComponentInChildren<AudioSource>(true) == null)
                    {
                        if (i < 64) silentRoots |= 1UL << i;
                        continue;
                    }
                    hasSound = true;
                    if (!recordSoundRoots) break;
                    soundRoots |= 1UL << i;
                }
                bool falling = baseParent != null &&
                    baseParent.GetComponent<TreeBase>() is TreeBase tree &&
                    ReferenceEquals(__instance, tree.m_destroyedEffect);
                if (falling)
                {
                    s_falling.Clear();
                    foreach (GameObject go in __result)
                        if (go != null && go.transform.parent == null && go.GetComponent<ZSFX>() != null) s_falling.Add(go.transform);
                    s_fallFrame = Time.frameCount;
                }
                if (!hasSound) return;
                // Known impact positions are not a request to find a nearby owner.
                bool point = baseParent == null && Plugin.Placement.Value &&
                    PointEffects.Contains(__instance);
                // made during something you did (Interaction): heard clearly within reach
                MarkRoots(__result, point);
                if (PlayerSounds.IsCue(__instance)) { PlayerSounds.MarkCue(__result); return; }
                Transform given = baseParent != null ? baseParent : point ? null : Owner;
                if (!point) Spots.Place(__instance, __result, basePos, baseParent, ref given, death);
                // a death: the game spawns the body (a ragdoll) with the death sounds; the wail
                // comes from the falling body, not from where the creature stood
                Transform body = null;
                if (Plugin.Placement.Value)
                    foreach (GameObject go in __result)
                        if (go != null && go.TryGetComponent(out Ragdoll ragdoll))
                        {
                            body = BodyOf(ragdoll);
                            break;
                        }
                // An authored event already positioned away from its
                // owner's pivot (a hit, tool, muzzle, moving part) remains
                // point-localized. A centrally authored, nonlocalized sound
                // may instead emit from the owner's cached collider extent.
                // An offset one-shot supplies additional evidence of a local
                // event; continuous sources still require explicit event
                // attribution to override their known physical extent.
                if (given != null)
                    for (int i = 0; i < __result.Length; i++)
                    {
                        GameObject go = __result[i];
                        if (go != null && (i >= 64 || (silentRoots & (1UL << i)) == 0) &&
                            (!recordSoundRoots || (soundRoots & (1UL << i)) != 0))
                        {
                            ZSFX effect = go.GetComponent<ZSFX>();
                            AudioSource audio = effect != null ?
                                EmitterPool.SourceFor(go) : null;
                            if (audio != null && !audio.loop &&
                                (go.transform.position - given.position).sqrMagnitude > .01f &&
                                !(go.GetComponent<AcousticFilter>()?.WeaponSource ?? false))
                                AcousticFilter.For(audio).LocalizedEvent = true;
                            go.GetComponentsInChildren(true, Filters);
                            foreach (AcousticFilter a in Filters)
                            {
                                // Weapon sweeps have a more precise shown
                                // weapon owner than the general character.
                                if (!a.WeaponSource) a.ShapeRoot = given;
                                a.AreaKnown = false;
                            }
                        }
                    }
                // a chest opens and closes at its lid, not at its base
                if (given != null && baseParent == null && given.GetComponent<Container>() != null && Area.TopOf(given, out Vector3 lid))
                    foreach (GameObject go in __result)
                        if (go != null && go.transform.parent == null && go.GetComponent<ZSFX>() != null)
                        {
                            go.transform.position = lid;
                            AudioSource audio = EmitterPool.SourceFor(go);
                            if (audio != null)
                            {
                                AcousticFilter a = AcousticFilter.For(audio);
                                a.ShapeRoot = given;
                                a.AreaKnown = false;
                                a.LocalizedEvent = false;
                            }
                        }
                foreach (GameObject go in __result)
                {
                    if (go == null || go.transform.parent != null || go.GetComponent<ZSFX>() == null) continue;
                    // a player's own unplaced sound is placed at the player and follows them
                    PlayerSounds.Place(go.GetComponent<ZSFX>(), EmitterPool.SourceFor(go));
                    Transform owner = body != null ? body : given != null ? given : go.GetComponent<AcousticFilter>()?.Player;
                    if (owner == null || !Moves(owner)) continue;
                    if (go.GetComponent<UnityEngine.Animations.ParentConstraint>() != null) continue; // the game's own follow
                    if (!TrackedSounds.Add(go.transform)) continue; // already following its bone (Spots)
                    Items.Add(new Item { Sound = go.transform, Owner = owner, Offset = owner.InverseTransformPoint(go.transform.position), Ragdoll = body != null });
                }
            }
        }

        // These callers supply measured contact/impact points, rather than an
        // object's pivot as a stand-in for a sound position. Scope the actual
        // EffectLists, not every effect made during a collision or attack:
        // those can also trigger a creature's death, a weapon swing, etc.
        private static class PointEffects
        {
            private struct Scope
            {
                internal EffectList A, B, C, D;
            }

            private static Scope s_scope;
            internal static bool Contains(EffectList list) =>
                list != null && (ReferenceEquals(list, s_scope.A) ||
                    ReferenceEquals(list, s_scope.B) || ReferenceEquals(list, s_scope.C) ||
                    ReferenceEquals(list, s_scope.D));

            private static Scope Enter(EffectList a, EffectList b = null,
                EffectList c = null, EffectList d = null)
            {
                Scope previous = s_scope;
                s_scope = new Scope { A = a, B = b, C = c, D = d };
                return previous;
            }

            [HarmonyPatch(typeof(Floating), "UpdateImpactEffect")]
            private static class Splash
            {
                private static void Prefix(Floating __instance, out Scope __state) =>
                    __state = Enter(__instance.m_impactEffects);
                private static void Finalizer(Scope __state) => s_scope = __state;
            }

            [HarmonyPatch(typeof(ImpactEffect), nameof(ImpactEffect.OnCollisionEnter))]
            private static class Collision
            {
                private static void Prefix(ImpactEffect __instance, out Scope __state) =>
                    __state = Enter(__instance.m_hitEffect, __instance.m_destroyEffect);
                private static void Finalizer(Scope __state) => s_scope = __state;
            }

            [HarmonyPatch(typeof(Projectile), nameof(Projectile.OnHit))]
            private static class ProjectileHit
            {
                private static void Prefix(Projectile __instance, out Scope __state) =>
                    __state = Enter(__instance.m_hitEffects, __instance.m_hitWaterEffects);
                private static void Finalizer(Scope __state) => s_scope = __state;
            }

            [HarmonyPatch(typeof(Projectile), "SpawnOnHit")]
            private static class ProjectileSpawn
            {
                private static void Prefix(Projectile __instance, out Scope __state) =>
                    __state = Enter(__instance.m_spawnOnHitEffects);
                private static void Finalizer(Scope __state) => s_scope = __state;
            }

            [HarmonyPatch]
            private static class AttackHit
            {
                private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
                {
                    yield return AccessTools.Method(typeof(Attack), "DoMeleeAttack");
                    yield return AccessTools.Method(typeof(Attack), "DoAreaAttack");
                }

                private static void Prefix(Attack __instance, out Scope __state)
                {
                    var weapon = __instance.GetWeapon()?.m_shared;
                    __state = Enter(__instance.m_hitEffect, __instance.m_hitTerrainEffect,
                        weapon?.m_hitEffect, weapon?.m_hitTerrainEffect);
                }
                private static void Finalizer(Scope __state) => s_scope = __state;
            }
        }

        private static readonly List<Transform> s_falling = new List<Transform>(4);
        private static int s_fallFrame = -1;

        // The log of a tree just cut down: the tree's fall sound (its creaking and rushing, made at the
        // stump) comes from the falling trunk instead, and follows it down. The log is a networked
        // object, so the sound follows it by position (Track), never attached to it.
        [HarmonyPatch(typeof(TreeLog), "Awake")]
        private static class Felled
        {
            private static void Postfix(TreeLog __instance)
            {
                if (s_falling.Count == 0) return;
                if (s_fallFrame == Time.frameCount && Plugin.Enabled.Value && __instance != null)
                {
                    Transform log = __instance.transform;
                    foreach (Transform t in s_falling)
                    {
                        if (t == null) continue;
                        t.position = log.position;
                        Track(t, log);
                        foreach (AcousticFilter a in t.GetComponentsInChildren<AcousticFilter>(true)) { a.ShapeRoot = log; a.AreaKnown = false; }
                    }
                }
                s_falling.Clear();
            }
        }

        [HarmonyPatch(typeof(BaseAI), "DoIdleSound")]
        private static class Idle
        {
            private static void Prefix(BaseAI __instance) { Owner = __instance.transform; }
            private static void Finalizer() { Owner = null; }
        }

        [HarmonyPatch(typeof(BaseAI), "SetAlerted")]
        private static class Alerted
        {
            private static void Prefix(BaseAI __instance) { Owner = __instance.transform; }
            private static void Finalizer() { Owner = null; }
        }

        // A chest's open and close sounds are made at the chest with no owner given, so they had no
        // shape and came from the point at its middle. Around that call the chest is what they're
        // made for: they get its shape (Area) and are heard from its open side. It doesn't move, so
        // nothing follows anything.
        // Give chest open/close sounds a real emitting shell before their
        // FIRST playback and initial occlusion check, not after they play.
        [HarmonyPatch(typeof(ZSFX), nameof(ZSFX.Play))]
        private static class ChestPlayback
        {
            private static void Prefix(ZSFX __instance)
            {
                if (s_playingChest == null || __instance == null) return;
                AudioSource audio = EmitterPool.SourceFor(__instance);
                if (audio == null || audio.spatialBlend < .5f) return;
                AcousticFilter f = AcousticFilter.For(audio);
                f.ShapeRoot = s_playingChest.transform;
                f.AreaKnown = false;
                f.LocalizedEvent = false;
            }
        }

        [HarmonyPatch(typeof(Container), nameof(Container.SetInUse))]
        private static class Chest
        {
            private static void Prefix(Container __instance, out bool __state)
            {
                __state = Plugin.Enabled.Value && Owner == null && __instance != null;
                if (__state) Owner = __instance.transform;
            }
            private static void Finalizer(bool __state) { if (__state) Owner = null; }
        }

        // Only owners that move (creatures, players, ships, carts): a hit on a tree or a wall stays put
        // without a per-frame follow. Cached per owner.
        private static readonly Dictionary<int, bool> Moving = new Dictionary<int, bool>();
        internal static bool Moves(Transform owner)
        {
            int id = owner.GetInstanceID();
            if (Moving.TryGetValue(id, out bool m)) return m;
            if (Moving.Count > 4096) Moving.Clear();
            Rigidbody body = owner.GetComponentInParent<Rigidbody>();
            // creatures and players, ships and carts
            m = owner.GetComponentInParent<Character>() != null || (body != null && !body.isKinematic);
            Moving[id] = m;
            return m;
        }

        // Every frame, from the game's audio update.
        internal static void Step()
        {
            bool expired = false;
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                Item it = Items[i];
                if (it.Sound == null || it.Owner == null || !it.Owner.gameObject.activeInHierarchy ||
                    (it.Ragdoll && !Plugin.Placement.Value))
                {
                    TrackedSounds.Remove(it.Sound);
                    Items[i] = default;
                    expired = true;
                    continue;
                }
                Vector3 position = it.Owner.TransformPoint(it.Offset);
                if (!it.Sound.position.Equals(position)) it.Sound.position = position;
            }
            if (expired) Items.RemoveAll(it => ReferenceEquals(it.Sound, null));
        }

        // A sound that can't be attached (it's networked, see Networked): it follows its bone from
        // here instead, every frame, and the creature-level follow above leaves it alone.
        internal static void Track(Transform sound, Transform bone)
        {
            if (sound == null || bone == null) return;
            if (!TrackedSounds.Add(sound)) return;
            Items.Add(new Item { Sound = sound, Owner = bone, Offset = bone.InverseTransformPoint(sound.position) });
        }

        // Whether this object or anything under it is a networked object (ZNetView). The game tracks
        // those itself and destroys them on its own; attached under a creature, one would be destroyed
        // with the creature while the game still had it on its list, and its clean-up then fails every
        // frame (an endless loading screen). Some sound effects are networked.
        internal static bool Networked(GameObject go) => go != null && go.GetComponentInChildren<ZNetView>(true) != null;

        internal static void Clear() { Items.Clear(); TrackedSounds.Clear(); }
        internal static int Count => Items.Count;

    }
}
