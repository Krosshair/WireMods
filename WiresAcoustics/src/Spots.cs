using HarmonyLib;
using UnityEngine;

namespace WiresAcoustics
{
    // Where a sound is made. The game often creates a sound at whatever position it has at hand: a
    // character's root (its feet) for weapon swings (3,387 of ~3,400 attacks have no origin joint),
    // holstering, picking up, dropping and eating; a piece's pivot (a door's base, a smelter's or
    // fermenter's base) for its own sounds. Those are moved, before anything else uses their position,
    // to where the thing actually happens:
    //  - weapon swing, trigger and trail sounds: the weapon hand, attached to it (they follow the swing);
    //  - a creature's idle and alert calls: its head (m_eye). An attack's sounds each by what they are
    //    (the game's names for them): voices, bites and spits at the head, swings, swipes and claws at
    //    the weapon or right hand (no hand: the head), stomps, slams and impacts left at the feet;
    //  - holstering: the back slot the item goes to (armour: the chest); dropping: the right hand;
    //    eating and drinking: the head; picking up: where the item was;
    //  - a piece's own sounds: a door's hinge, a chest's lid, a fire's flame, otherwise the middle of the piece; a
    //    crafting station's crafting sounds (played at the player): the station.
    // Sounds the game already places (footsteps at the foot, hits at the hit point, equipping at the
    // hand, projectiles at their spawn point) are left alone.
    internal static class Spots
    {
        // Set around the game's item calls (Equip), for sounds made at that character's root.
        internal static Transform Owner, Bone;
        internal static Vector3 Point;
        internal static bool HasPoint;

        private static readonly AccessTools.FieldRef<Humanoid, Attack> CurrentAttack =
            AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<VisEquipment, GameObject> RightShown =
            AccessTools.FieldRefAccess<VisEquipment, GameObject>("m_rightItemInstance");
        private static readonly AccessTools.FieldRef<VisEquipment, GameObject> LeftShown =
            AccessTools.FieldRefAccess<VisEquipment, GameObject>("m_leftItemInstance");
        private static readonly System.Collections.Generic.List<Transform> Parts = new System.Collections.Generic.List<Transform>(32);
        private static readonly Collider[] Near = new Collider[16];
        // Identity attribution in dense bases can encounter many colliders
        // at one pivot. Use a separate, reusable larger buffer rather than
        // silently accepting the first 16 arbitrary PhysX hit results.
        private static readonly Collider[] RootNear = new Collider[64];
        private static int s_mask;
        private static int Mask => s_mask != 0 ? s_mask
            : (s_mask = LayerMask.GetMask("piece", "piece_nonsolid", "Default", "Default_small", "static_solid", "vehicle"));

        internal static ItemDrop.ItemData Item; // the item being equipped (Equip), for the sounds made at the root
        internal static Humanoid Shooter;       // set around a ranged attack's shot (Shots)

        internal static void Clear() { Owner = Bone = null; HasPoint = false; Item = null; }

        private static Transform BoneOf(Character ch, HumanBodyBones bone)
        {
            Animator a = ch != null ? ch.GetComponentInChildren<Animator>() : null;
            return a != null && a.isHuman ? a.GetBoneTransform(bone) : null;
        }

        // Valheim plays a tamed animal's petting, calming, taming and love sounds, and its eating, at
        // its feet (the creature's pivot).
        private static bool AnimalSound(Character ch, EffectList list)
        {
            if (ch.m_eye == null || ch is global::Player) return false;
            Tameable tame = ch.GetComponent<Tameable>();
            if (tame != null && (list == tame.m_petEffect || list == tame.m_sootheEffect || list == tame.m_tamedEffect)) return true;
            Procreation love = ch.GetComponent<Procreation>();
            if (love != null && list == love.m_loveEffects) return true;
            return ch is Humanoid h && list == h.m_consumeItemEffects;
        }

        // Every sound part of an effect to the head. An effect with hearts keeps its sound in a child
        // ("SFX"): that follows the head by position, the hearts stay where Valheim put them.
        private static void ToHead(GameObject[] made, Transform root, Transform head)
        {
            foreach (GameObject go in made)
            {
                if (go == null) continue;
                foreach (ZSFX z in go.GetComponentsInChildren<ZSFX>(true))
                {
                    if (z.gameObject == go) { MoveOne(go, root, head.position, head); continue; }
                    if (z.GetComponentInChildren<ParticleSystem>(true) != null) continue;
                    Pin(z.transform, head.position, head, false);
                }
            }
        }

        // Where the item being equipped goes, for Valheim's general equip sound (and the legs' own,
        // which Valheim plays at the feet): where Valheim plays that item's own equip sound (the hand
        // it went to, the helmet, chest height), legs armour halfway between hips and feet.
        private static bool ItemSpot(Humanoid h, ItemDrop.ItemData item, out Transform bone, out Vector3 at)
        {
            bone = null; at = default;
            VisEquipment vis = h.GetComponent<VisEquipment>();
            if (vis == null) return false;
            switch (item.m_shared.m_itemType)
            {
                case ItemDrop.ItemData.ItemType.Helmet:
                    bone = vis.m_helmet; break;
                case ItemDrop.ItemData.ItemType.Chest:
                case ItemDrop.ItemData.ItemType.Shoulder:
                case ItemDrop.ItemData.ItemType.Utility:
                case ItemDrop.ItemData.ItemType.Trinket:
                    at = h.transform.position + Vector3.up; return true;
                case ItemDrop.ItemData.ItemType.Legs:
                    Transform hips = BoneOf(h, HumanBodyBones.Hips), l = BoneOf(h, HumanBodyBones.LeftFoot), r = BoneOf(h, HumanBodyBones.RightFoot);
                    if (hips == null || l == null || r == null) return false;
                    at = (hips.position + (l.position + r.position) * .5f) * .5f;
                    return true;
                default:
                    bone = item == h.RightItem ? vis.m_rightHand : item == h.LeftItem ? vis.m_leftHand : null; break;
            }
            if (bone == null) return false;
            at = bone.position;
            return true;
        }

        // Who is shooting, around the call that plays a ranged attack's shot and its bursts.
        [HarmonyPatch]
        private static class Shots
        {
            private static readonly AccessTools.FieldRef<Attack, Humanoid> Character =
                AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");

            private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Attack), "ProjectileAttackTriggered");
                yield return AccessTools.Method(typeof(Attack), "FireProjectileBurst");
            }

            private static void Prefix(Attack __instance, out Humanoid __state)
            {
                __state = Shooter;
                Shooter = Plugin.Enabled.Value ? Character(__instance) : null;
            }

            private static void Finalizer(Humanoid __state) => Shooter = __state;
        }

        // A ship's sail sound plays only while the sail is up. Valheim's raft, karve and longship have
        // it in the middle of the unfurled sail (within 0.6 m); the Ashlands longship has it at the
        // deck, 9 m below its sail. Every ship's goes to the middle of its unfurled sail, once.
        [HarmonyPatch(typeof(ShipEffects), "Awake")]
        private static class SailSound
        {
            private static void Postfix(ShipEffects __instance)
            {
                Ship ship = __instance.GetComponentInParent<Ship>();
                if (ship != null && ship.m_floatCollider != null)
                    __instance.gameObject.AddComponent<Hull>().Init(__instance, ship);
                if (!Plugin.Enabled.Value || !Plugin.Placement.Value || __instance.m_sailSound == null) return;
                Transform bottom = ship != null ? ship.m_sailUnfurledPosition : null;
                Transform top = ship != null && ship.m_sailBottomTransform != null ? ship.m_sailBottomTransform.parent : null;
                if (bottom == null || top == null) return;
                __instance.m_sailSound.transform.position = (top.position + bottom.position) * 0.5f;
            }
        }

        // Boat sounds come from where the ship's own particles show them. The water against the hull
        // is heard like the shore (Ocean): all round the ring of water at once, from where it mostly
        // lies, as far off as all of it sounds together, and wide when it's around you (on deck).
        // Valheim has it as one point mid-ship. The Ashlands creaking and sizzling, 6.8 m up in the
        // prefab, are heard the same way from the flames. The wake's go to its bow and stern spray.
        internal sealed class Hull : MonoBehaviour
        {
            private Transform m_frame;       // what floats the ship: the points below are in its space
            private AudioSource[] m_sources; // the water loops first
            private AcousticFilter[] m_filters;
            private Vector3[] m_authored;
            private Vector3[] m_ring, m_flames;
            private int m_water;
            private float m_height;
            private bool m_moved;

            internal void Init(ShipEffects effects, Ship ship)
            {
                m_frame = ship.m_floatCollider.transform;
                var sources = new System.Collections.Generic.List<AudioSource>();
                ParticleSystem surface = effects.m_shadow != null ? effects.m_shadow.GetComponentInChildren<ParticleSystem>(true) : null;
                if (surface != null)
                {
                    m_ring = Ring(surface, m_frame);
                    if (effects.m_inWaterSoundRoot != null)
                        sources.AddRange(effects.m_inWaterSoundRoot.GetComponentsInChildren<AudioSource>(true));
                }
                m_water = sources.Count;
                if (m_water > 0) m_height = m_frame.InverseTransformPoint(sources[0].transform.position).y;
                if (ship.m_ashdamageEffects != null)
                {
                    var flames = new System.Collections.Generic.List<Vector3>();
                    foreach (ParticleSystem p in ship.m_ashdamageEffects.GetComponentsInChildren<ParticleSystem>(true))
                        if (p.shape.shapeType == ParticleSystemShapeType.Cone)
                            flames.Add(m_frame.InverseTransformPoint(p.transform.position));
                    m_flames = flames.ToArray();
                    if (flames.Count > 0) sources.AddRange(ship.m_ashdamageEffects.GetComponentsInChildren<AudioSource>(true));
                }
                m_sources = sources.ToArray();
                m_filters = new AcousticFilter[m_sources.Length];
                m_authored = new Vector3[m_sources.Length];
                for (int i = 0; i < m_sources.Length; i++) m_authored[i] = m_sources[i].transform.localPosition;

                // "front" and "aft" to the spray of the same name, at their own height
                if (!Plugin.Enabled.Value || !Plugin.Placement.Value || effects.m_wakeSoundRoot == null || effects.m_speedWakeRoot == null) return;
                foreach (AudioSource wake in effects.m_wakeSoundRoot.GetComponentsInChildren<AudioSource>(true))
                {
                    Transform spray = effects.m_speedWakeRoot.transform.Find(wake.name + "_particles");
                    if (spray != null) wake.transform.position = new Vector3(spray.position.x, wake.transform.position.y, spray.position.z);
                }
            }

            private void LateUpdate()
            {
                if (!Plugin.Enabled.Value || !Plugin.Placement.Value)
                {
                    if (!m_moved) return;
                    for (int i = 0; i < m_sources.Length; i++) m_sources[i].transform.localPosition = m_authored[i];
                    foreach (AcousticFilter f in m_filters) if (f != null) f.Around = 0f;
                    m_moved = false;
                    return;
                }
                Vector3[] from = null; // the water loops come first, so each place is worked out once
                Vector3 at = default;
                float around = 0f;
                for (int i = 0; i < m_sources.Length; i++)
                {
                    AudioSource source = m_sources[i];
                    if (!source.isPlaying) continue;
                    m_moved = true;
                    Vector3[] points = i < m_water ? m_ring : m_flames;
                    if (points != from) at = Heard(m_frame, from = points, m_height, out around);
                    source.transform.position = at;
                    if (m_filters[i] == null) m_filters[i] = AcousticFilter.For(source);
                    m_filters[i].Around = around;
                }
            }
        }

        // The ring a ship's water particles come from, as sixteen points (as the shore's directions).
        private static Vector3[] Ring(ParticleSystem particles, Transform frame)
        {
            ParticleSystem.ShapeModule shape = particles.shape;
            var ring = new Vector3[16];
            for (int i = 0; i < ring.Length; i++)
            {
                float a = i * Mathf.PI * 2f / ring.Length;
                Vector3 p = Vector3.Scale(new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * shape.radius, shape.scale);
                p = shape.position + Quaternion.Euler(shape.rotation) * p;
                ring[i] = frame.InverseTransformPoint(particles.transform.TransformPoint(p));
            }
            return ring;
        }

        // Where a sound spread over these points is heard from. Each counts by 1 / distance squared,
        // as its sound arrives: that gives the way it lies and how far it is (close by a line, from
        // afar a point). The more they pull against each other, the more it's all round you.
        private static Vector3 Heard(Transform frame, Vector3[] points, float height, out float around)
        {
            Vector3 ear = Hearing.At, way = Vector3.zero;
            float weight = 0f, up = 0f;
            foreach (Vector3 local in points)
            {
                Vector3 point = frame.TransformPoint(new Vector3(local.x, height, local.z));
                Vector3 d = point - ear;
                float w = 1f / Mathf.Max(d.sqrMagnitude, 0.01f);
                d.y = 0f;
                way += d.normalized * w;
                up += point.y * w;
                weight += w;
            }
            way /= weight; // as long as it's one-sided: 1 from far off, 0 in the middle
            float far = Mathf.Sqrt(points.Length / weight);
            var at = new Vector3(ear.x, up / weight, ear.z);
            float drop = at.y - ear.y;
            around = 1f - Mathf.Min(1f, way.magnitude);
            return at + way * Mathf.Sqrt(Mathf.Max(0f, far * far - drop * drop));
        }

        // A slam into the water plays at the ship's origin, and its splash is thrown up all round the
        // hull: heard from that whole ring, like the water.
        private static Ship s_slamming;

        [HarmonyPatch(typeof(Ship), "UpdateWaterForce")]
        private static class Slam
        {
            private static void Prefix(Ship __instance) => s_slamming = __instance;
            private static void Finalizer() => s_slamming = null;
        }

        private static void Splash(Transform ship, GameObject[] made)
        {
            ParticleSystem splash = null;
            foreach (GameObject go in made)
                if (go != null && splash == null) splash = go.GetComponentInChildren<ParticleSystem>();
            if (splash == null) return;
            Vector3[] ring = Ring(splash, ship);
            foreach (GameObject go in made)
            {
                if (go == null || go.GetComponentInChildren<ZSFX>() == null) continue;
                go.transform.position = Heard(ship, ring, ship.InverseTransformPoint(go.transform.position).y, out float around);
                AudioSource source = EmitterPool.SourceFor(go);
                if (source != null) AcousticFilter.For(source).Around = around;
            }
        }

        // EffectList.Create postfix (Follow), before the sounds are followed or measured. May set the owner.
        internal static void Place(EffectList list, GameObject[] made, Vector3 basePos, Transform baseParent, ref Transform given, bool death = false)
        {
            if (!Plugin.Placement.Value) return;
            if (s_slamming != null && list == s_slamming.m_waterImpactEffect) { Splash(s_slamming.transform, made); return; }
            Character ch = baseParent != null ? baseParent.GetComponent<Character>() : null;
            // Character effects already identify their owner, not a station.
            if (!death && ch == null && baseParent != null && StationPart(list, made, basePos, baseParent, ref given)) return;
            Transform root = baseParent != null ? baseParent : given;
            // made at a character's pivot with no owner given (pets, animals jumping, a player's tool):
            // that character is its owner, so it follows it
            if (root == null && (root = CharacterAt(basePos)) != null) given = root;
            if (root != null && (basePos - root.position).sqrMagnitude < 1e-4f)
            {
                if (baseParent == null) ch = root.GetComponent<Character>();
                if (ch == null) return;
                // crafting: the game plays the station's own crafting sounds at the player
                if (ch is global::Player pl && pl.GetCurrentCraftingStation() is CraftingStation st &&
                    (list == st.m_craftItemEffects || list == st.m_craftItemDoneEffects || list == st.m_craftItemDoneFailEffects))
                {
                    given = st.transform;
                    if (Area.CenterOf(st.transform, out Vector3 mid)) Move(made, root, mid, null);
                    return;
                }
                // a tamed animal's sounds (petted, calmed, tamed, in love, eating): its own voice
                if (AnimalSound(ch, list)) { ToHead(made, root, ch.m_eye); return; }
                // a dodge roll is the whole body tumbling: its hips, not its feet
                if (ch is global::Player dodger && list == dodger.m_dodgeEffects &&
                    BoneOf(ch, HumanBodyBones.Hips) is Transform hips)
                {
                    Move(made, root, hips.position, hips);
                    return;
                }
                BaseAI ai = root.GetComponent<BaseAI>();
                MonsterAI mai = ai as MonsterAI;
                bool call = ai != null && (list == ai.m_idleSound || list == ai.m_alertedEffects ||
                    (mai != null && (list == mai.m_wakeupEffects || list == mai.m_sleepEffects)));
                Humanoid h = ch as Humanoid;
                Attack attack = AttackFor(h, list, out ItemDrop.ItemData weapon);
                int itemSide = h != null ? ItemEffect(h, list) : 0;
                VisEquipment vis = h != null && (call || attack != null || itemSide != 0)
                    ? h.GetComponent<VisEquipment>() : null;
                Transform itemHand = vis == null || itemSide == 0 ? null : itemSide > 0 ? vis.m_rightHand : vis.m_leftHand;
                if (call || attack != null || itemHand != null)
                {
                    // one attack often plays a voice and a swing together: each goes where it's made
                    Transform hand = WeaponHand(h, weapon, vis) ?? itemHand;
                    Transform limb = hand ?? KickFoot(h, attack) ?? Claw(h, attack) ?? vis?.m_rightHand;
                    Transform head = ch.m_eye;
                    // The swung weapon has an actual rendered blade/head
                    // extending from the hand. Resolve its mesh bounds once
                    // per attack event, not once per audio frame or ray.
                    Transform weaponVisual = weapon != null && vis != null ? Shown(h, vis, weapon) : null;
                    Vector3 weaponMid = default;
                    bool weaponArea = weaponVisual != null &&
                        Area.WeaponCenterOf(weaponVisual, out weaponMid);
                    foreach (GameObject go in made)
                    {
                        ZSFX z = go != null ? go.GetComponent<ZSFX>() : null;
                        if (z == null) continue;
                        Kind k = call ? Kind.Voice : KindOf(z);
                        if (k == Kind.Limb && weaponVisual != null &&
                            (go.transform.parent == null || go.transform.parent == root) &&
                            SwingPoint(h, vis, weaponVisual, hand, out Vector3 loud))
                        {
                            // the whoosh's loudest part of the striking edge, a point on the weapon
                            MoveOne(go, root, loud, weaponVisual);
                            continue;
                        }
                        if (k == Kind.Limb && weaponArea &&
                            (go.transform.parent == null || go.transform.parent == root))
                        {
                            // A swoosh is produced along the moving weapon,
                            // not at a point in the palm or across the entire
                            // character body. Keep event position on the
                            // weapon and its locally cached visual extent.
                            MoveOne(go, root, weaponMid, weaponVisual);
                            AudioSource source = EmitterPool.SourceFor(go);
                            if (source != null)
                            {
                                AcousticFilter af = AcousticFilter.For(source);
                                af.WeaponSource = true;
                                af.LocalizedEvent = false;
                                af.ShapeRoot = weaponVisual;
                                af.AreaKnown = false;
                            }
                            continue;
                        }
                        // anything else an attack plays (a thrust, a throw, a cast) is the weapon's
                        // own: its part (a staff's glow, a crossbow's arms) or its middle
                        if (k == Kind.Other && weaponVisual != null &&
                            (go.transform.parent == null || go.transform.parent == root) &&
                            WeaponParts.Of(weapon, weaponVisual, out Vector3 weaponPart))
                        {
                            MoveOne(go, root, weaponPart, weaponVisual);
                            continue;
                        }
                        Transform to = k == Kind.Voice ? head
                            : k == Kind.Limb ? (limb ?? head)
                            : k == Kind.Ground ? null
                            : hand ?? (h is global::Player ? limb : head); // anything else: the weapon, a player's fist, a creature's head
                        if (to == null) continue;
                        MoveOne(go, root, to.position, to);
                    }
                    return;
                }
                if (h == null || Owner != root) return;
                if (Item != null && ItemSpot(h, Item, out Transform slot, out Vector3 spot))
                {
                    Move(made, root, spot, slot);
                    return;
                }
                if (Bone != null) { Move(made, root, Bone.position, Bone); }
                else if (HasPoint) { Move(made, root, Point, null); }
                return;
            }
            // a shot (bow, crossbow, staff, grappling hook): Valheim plays it where the projectile
            // starts, a point in front of the shooter that stays behind as they move. It's the
            // weapon's: its part, following it.
            if (root == null && baseParent == null && Shooter != null &&
                AttackFor(Shooter, list, out ItemDrop.ItemData shotWeapon) != null &&
                Shooter.GetComponent<VisEquipment>() is VisEquipment shotVis &&
                Shown(Shooter, shotVis, shotWeapon) is Transform gun &&
                WeaponParts.Of(shotWeapon, gun, out Vector3 muzzle))
            {
                given = Shooter.transform;
                foreach (GameObject go in made)
                {
                    ZSFX z = go != null ? go.GetComponent<ZSFX>() : null;
                    if (z == null || go.transform.parent != null || KindOf(z) == Kind.Voice) continue;
                    MoveOne(go, null, muzzle, gun);
                }
                return;
            }
            if (given != null || baseParent != null) return;
            if (TalkerAt(basePos, out Transform talker, out Vector3 mouth))
            {
                given = talker;
                Move(made, null, mouth, null);
                return;
            }
            Transform piece = PieceAt(basePos);
            if (piece == null) return;
            if (StationPart(list, made, basePos, piece, ref given)) return;
            given = piece;
            Vector3 at;
            if (PartOf(list, piece, out at, out string part))
            {
                Move(made, null, at, null);
                return;
            }
            bool door = piece.GetComponent<Door>() != null;
            bool known = door ? Hinge(piece, out at)
                : piece.GetComponent<Container>() != null ? Area.TopOf(piece, out at)
                : piece.GetComponent<Fireplace>() != null ? Area.FlameOf(piece, out at)
                : Area.CenterOf(piece, out at);
            if (!known) return;
            Move(made, null, at, null);
        }

        // True if this is the start, trigger or trail sound of the character's current attack.
        private static Attack AttackFor(Humanoid h, EffectList list, out ItemDrop.ItemData weapon)
        {
            Attack a = h != null ? CurrentAttack(h) : null;
            weapon = a?.GetWeapon();
            if (weapon == null) return null;
            ItemDrop.ItemData.SharedData s = weapon.m_shared;
            if (list == a.m_startEffect || list == a.m_triggerEffect || list == a.m_trailStartEffect || list == a.m_burstEffect ||
                list == s.m_startEffect || list == s.m_triggerEffect || list == s.m_trailStartEffect) return a;
            weapon = null;
            return null;
        }

        // The hand holding the weapon whose attack sound this is, or null (not an attack sound, or a
        // creature's built-in attack: no weapon in a hand).
        private static Transform WeaponHand(Humanoid h, ItemDrop.ItemData w, VisEquipment vis)
        {
            if (w == null || vis == null || (w != h.RightItem && w != h.LeftItem)) return null;
            // a creature's natural weapon (a bite, claws) has nothing shown in the hand
            bool left = w == h.LeftItem;
            if ((left ? LeftShown(vis) : RightShown(vis)) == null) return null;
            return left ? vis.m_leftHand : vis.m_rightHand;
        }

        // The unarmed kick shares its swing sounds with the punch, so they went to the right hand.
        // Valheim's kick (Kickstep.anim) swings the left leg forward while the right one steps back.
        private static Transform KickFoot(Humanoid h, Attack attack)
        {
            if (h == null || attack == null || attack.m_attackAnimation != "unarmed_kick") return null;
            return BoneOf(h, HumanBodyBones.LeftFoot);
        }

        // A creature's swipe sound is made at its feet. The limb that swings, measured from each
        // attack's animation (the most whoosh, speed to the 6th, up to the hit): a bear's swipes,
        // claws and slam are one front paw, an Ulv's bite lunges with its left hand. Other creatures
        // weren't clear from their animations (driven by IK, or flapping wings) and keep the head.
        private static readonly System.Collections.Generic.Dictionary<string, string> Claws =
            new System.Collections.Generic.Dictionary<string, string>
            {
                { "attack_swipe_l", "Front_Foot.L" }, { "attack_swipe_combo", "Front_Foot.L" },
                { "attack_slam", "Front_Foot.L" }, { "attack_swipe_r", "Front_Foot.R" },
                { "attack_claws", "Front_Foot.R" },
            };

        private static Transform Claw(Humanoid h, Attack attack)
        {
            if (h == null || h is global::Player || attack == null) return null;
            string anim = attack.m_attackAnimation;
            string name = Utils.GetPrefabName(h.gameObject);
            string bone = name == "Ulv" ? (anim == "attack_bite" ? "LeftHand" : null)
                : name.StartsWith("Bjorn") || name == "Unbjorn" ? (Claws.TryGetValue(anim, out string b) ? b : null)
                : null;
            return bone != null ? Utils.FindChild(h.GetVisual() != null ? h.GetVisual().transform : h.transform, bone) : null;
        }

        // Where a swing's whoosh is loudest. Valheim marks each melee weapon's striking part with
        // its swing trail's "base" and "tip" (the blade, an axe's or mace's head). The air peeling
        // off a moving part is louder with the 6th power of its speed (Curle 1955), and its speed
        // grows with the distance from what the swing turns around (the shoulder of the holding
        // arm, else the hand). That weighting along base to tip lands 80 to 90% of the way out.
        // Weapons without a trail (spears) keep the mesh middle.
        private static readonly System.Collections.Generic.Dictionary<int, (Vector3 Base, Vector3 Tip)?> Trails =
            new System.Collections.Generic.Dictionary<int, (Vector3 Base, Vector3 Tip)?>();

        private static bool SwingPoint(Humanoid h, VisEquipment vis, Transform weapon, Transform hand, out Vector3 at)
        {
            at = default;
            int id = weapon.GetInstanceID();
            if (!Trails.TryGetValue(id, out var ends))
            {
                if (Trails.Count > 4096) Trails.Clear();
                Transform b = null, t = null;
                weapon.GetComponentsInChildren(true, Parts);
                foreach (Transform c in Parts)
                {
                    if (b == null && c.name == "base") b = c;
                    else if (t == null && c.name == "tip") t = c;
                }
                Parts.Clear();
                ends = b != null && t != null
                    ? (weapon.InverseTransformPoint(b.position), weapon.InverseTransformPoint(t.position))
                    : ((Vector3, Vector3)?)null;
                Trails[id] = ends;
            }
            if (ends == null) return false;
            Vector3 from = weapon.TransformPoint(ends.Value.Base), to = weapon.TransformPoint(ends.Value.Tip);
            bool left = vis != null && hand == vis.m_leftHand;
            Transform shoulder = BoneOf(h, left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
            Vector3 pivot = shoulder != null ? shoulder.position : hand != null ? hand.position : from;
            Vector3 sum = Vector3.zero;
            float total = 0f;
            for (int i = 0; i < 32; i++)
            {
                Vector3 p = Vector3.Lerp(from, to, (i + .5f) / 32f);
                float d2 = (p - pivot).sqrMagnitude;
                float w = d2 * d2 * d2;
                sum += p * w;
                total += w;
            }
            if (total <= 0f) return false;
            at = sum / total;
            return true;
        }

        // An attacking weapon's visible model, not its grip/hand joint. The
        // real rendered mesh supplies its size; natural claws/unarmed hits
        // have no shown model and retain the anatomical placement instead.
        private static int ItemEffect(Humanoid h, EffectList list)
        {
            ItemDrop.ItemData r = h.RightItem, l = h.LeftItem;
            if (r != null && (list == r.m_shared.m_holdStartEffect || list == r.m_shared.m_buildEffect)) return 1;
            if (l != null && (list == l.m_shared.m_holdStartEffect || list == l.m_shared.m_buildEffect)) return -1;
            return 0;
        }

        private static Transform CharacterAt(Vector3 p)
        {
            foreach (Character c in Character.GetAllCharacters())
                if (c != null && (c.transform.position - p).sqrMagnitude < 1e-4f) return c.transform;
            return null;
        }

        // A sound an animation plays with no joint named (Animated) is made at the character's feet.
        // The crossbow's and grappling hook's reload, the lightning staff's recharge, the fire staff's
        // launch and the Dvergr's crossbow and staff sounds are all like that: while the character
        // holds a weapon, anything but a voice or a ground sound goes to the weapon's middle.
        internal static bool WeaponSound(Transform animated, ZSFX z, out Transform weapon, out Vector3 at)
        {
            weapon = null; at = default;
            if (!Plugin.Placement.Value || animated == null || z == null) return false;
            Humanoid h = animated.GetComponentInParent<Humanoid>();
            if (h == null) return false;
            Kind k = KindOf(z);
            if (k == Kind.Voice || k == Kind.Ground) return false;
            ItemDrop.ItemData w = h.GetCurrentWeapon();
            VisEquipment vis = h.GetComponent<VisEquipment>();
            if (w == null || vis == null) return false;
            weapon = Shown(h, vis, w);
            return weapon != null && WeaponParts.Of(w, weapon, out at);
        }

        // A sound part put at a point on a moving thing: a point event there, following it. Attached
        // when it may be (never a networked object), else followed by position (Follow.Track).
        internal static void Pin(Transform sound, Vector3 at, Transform on, bool attach)
        {
            sound.position = at;
            AudioSource audio = EmitterPool.SourceFor(sound);
            if (audio != null)
            {
                AcousticFilter f = AcousticFilter.For(audio);
                f.LocalizedEvent = true;
                f.WeaponSource = false;
                f.AreaKnown = false;
            }
            if (attach && !Follow.Networked(sound.gameObject)) sound.SetParent(on, true);
            else Follow.Track(sound, on);
        }

        // The model of an item in a hand, as shown, or null.
        private static Transform Shown(Humanoid h, VisEquipment vis, ItemDrop.ItemData item)
        {
            GameObject shown = item == h.RightItem ? RightShown(vis) : item == h.LeftItem ? LeftShown(vis) : null;
            return shown != null ? shown.transform : null;
        }

        private enum Kind { Other, Voice, Limb, Ground }
        private static readonly string[] VoiceWords = { "vocal", "voice", "_vo_", "growl", "roar", "snarl", "scream", "shout", "grunt", "bite", "spit", "attacking", "taunt", "breath" };
        private static readonly string[] LimbWords = { "swing", "whoosh", "whsh", "swipe", "swish", "slash", "claw", "trail", "stab", "chain", "lift", "flurry", "whip" };
        private static readonly string[] GroundWords = { "stomp", "slam", "impact", "land", "jump" };

        // What a sound is, from the game's own names for it (the effect and its first clip).
        // Worked out once per effect name and first clip (both decide it), then read back.
        private static readonly System.Collections.Generic.Dictionary<long, Kind> Kinds =
            new System.Collections.Generic.Dictionary<long, Kind>();

        private static Kind KindOf(ZSFX z)
        {
            AudioClip clip = z.m_audioClips != null && z.m_audioClips.Length > 0 ? z.m_audioClips[0] : null;
            string name = z.name;
            long key = ((long)(clip != null ? clip.GetInstanceID() : 0) << 32) | (uint)name.GetHashCode();
            if (Kinds.TryGetValue(key, out Kind k)) return k;
            string n = name.ToLowerInvariant();
            if (clip != null) n += " " + clip.name.ToLowerInvariant();
            k = Kind.Other;
            foreach (string w in VoiceWords) if (n.Contains(w)) { k = Kind.Voice; break; }
            if (k == Kind.Other) foreach (string w in LimbWords) if (n.Contains(w)) { k = Kind.Limb; break; }
            if (k == Kind.Other) foreach (string w in GroundWords) if (n.Contains(w)) { k = Kind.Ground; break; }
            if (Kinds.Count > 4096) Kinds.Clear();
            Kinds[key] = k;
            return k;
        }

        internal static bool IsVoice(ZSFX z) => z != null && KindOf(z) == Kind.Voice;

        // Sound objects made at the root (unparented, or attached to the root): moved, and attached to bone if given.
        private static void Move(GameObject[] made, Transform root, Vector3 at, Transform bone)
        {
            foreach (GameObject go in made)
                if (go != null && go.GetComponent<ZSFX>() != null) MoveOne(go, root, at, bone);
        }

        private static void MoveOne(GameObject go, Transform root, Vector3 at, Transform bone)
        {
            Transform t = go.transform;
            if (t.parent != null && t.parent != root) return;
            t.position = at;
            // This location came from a concrete action (hand, mouth,
            // hinge, machine switch, impact). Its owner may have a huge
            // collider, but the sound is emitted AT this event, not across
            // that entire surface. Keep the marker independent of loop.
            AudioSource audio = EmitterPool.SourceFor(go);
            if (audio != null)
            {
                AcousticFilter marker = AcousticFilter.For(audio);
                marker.LocalizedEvent = true;
                marker.WeaponSource = false;
                marker.AreaKnown = false;
            }
            if (bone == null) return;
            if (Follow.Networked(go)) Follow.Track(t, bone); // never attach a networked object
            else t.SetParent(bone, true);
            // attached (or following) now, so Follow skips it: an unplaced (2D) player sound is placed here instead
            PlayerSounds.Place(go.GetComponent<ZSFX>(), EmitterPool.SourceFor(go));
        }

        // A door's sounds come from its hinge, half way up: the leaf turns there, so it's in the doorway
        // whether the door is open or shut, and the leaf swinging never ends up between you and its own
        // sound (from the middle of the door's box it could: the box of a door first seen open is out in
        // the room beside the doorway). The hinge is where the game turns the leaf (its "door" part),
        // brought 15 cm into the doorway so the frame beside it doesn't hide it (a judgement value). A
        // door whose moving part turns round the middle (a gate, a grate) keeps its middle.
        private static bool Hinge(Transform piece, out Vector3 at)
        {
            bool mid = Area.CenterOf(piece, out at);
            float y = mid ? at.y : piece.position.y + 1f;
            Transform leaf = null;
            piece.GetComponentsInChildren(true, Parts);
            foreach (Transform t in Parts)
                if (t != piece && t.name == "door") { leaf = t; break; }
            Parts.Clear();
            if (leaf == null) return mid;
            Vector3 flat = leaf.position - piece.position; flat.y = 0f;
            if (flat.sqrMagnitude < .05f * .05f) return mid;
            Vector3 hinge = leaf.position - flat.normalized * Mathf.Min(.15f, flat.magnitude);
            at = new Vector3(hinge.x, y, hinge.z);
            return true;
        }

        // Pieces whose sound happens at one part of them, not their middle: a ward's glowing head, the
        // top of a map table or a feast, a turret's head (where it aims and shoots), a ship's sail
        // being set, an incinerator's lever.
        private static bool PartOf(EffectList list, Transform piece, out Vector3 at, out string part)
        {
            at = default; part = null;
            if (piece.GetComponent<PrivateArea>() != null || piece.GetComponent<MapTable>() != null || piece.GetComponent<Feast>() != null)
            { part = "top"; return Area.TopOf(piece, out at); }
            Turret turret = piece.GetComponent<Turret>();
            if (turret != null && turret.m_eye != null) { part = "head"; at = turret.m_eye.transform.position; return true; }
            Ship ship = piece.GetComponent<Ship>();
            if (ship != null && list == ship.m_changeSailPosEffect && ship.m_sailObject != null &&
                ship.m_sailObject.GetComponentInChildren<Renderer>() is Renderer sail)
            { part = "sail"; at = sail.bounds.center; return true; }
            Incinerator inc = piece.GetComponent<Incinerator>();
            if (inc != null && list == inc.m_leverEffects && inc.m_leverAnim != null)
            { part = "lever"; at = inc.m_leverAnim.transform.position; return true; }
            return false;
        }

        // Traders and other talking figures (Haldor, Hildir, the Bog Witch, Odin) play their voices
        // at their feet: moved to the head (their rig's head bone; none on a rig without one).
        private static bool TalkerAt(Vector3 p, out Transform who, out Vector3 head)
        {
            who = null; head = default;
            int n = Physics.OverlapSphereNonAlloc(p, .5f, RootNear, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < n; i++)
            {
                Collider c = RootNear[i];
                if (c == null) continue;
                Transform root = c.transform.root;
                if ((root.position - p).sqrMagnitude >= 1e-4f) continue;
                if (root.GetComponentInChildren<Trader>() == null && root.GetComponentInChildren<NpcTalk>() == null &&
                    root.GetComponentInChildren<RandomSpeak>() == null && root.GetComponentInChildren<Odin>() == null) continue;
                Animator a = root.GetComponentInChildren<Animator>();
                Transform bone = a != null && a.isHuman ? a.GetBoneTransform(HumanBodyBones.Head) : null;
                if (bone == null) return false;
                who = root; head = bone.position;
                return true;
            }
            return false;
        }

        // Stations play the sound of what you put in or take out at their own pivot (Smelter,
        // Fermenter, CookingStation). Each has the part you used: the intake you added coal or
        // ore through, the tap, the output. The sound goes to that part.
        private static bool StationPart(EffectList list, GameObject[] made, Vector3 basePos, Transform station, ref Transform given)
        {
            Transform piece = station;
            if (piece == null || (basePos - piece.position).sqrMagnitude > 1e-4f) return false;
            Component part = null;
            Smelter sm = piece.GetComponentInChildren<Smelter>();
            if (sm != null)
                part = list == sm.m_oreAddedEffects ? sm.m_addOreSwitch
                    : list == sm.m_fuelAddedEffects ? sm.m_addWoodSwitch
                    : list == sm.m_produceEffects ? (Component)sm.m_outputPoint : null;
            Fermenter fe = part == null ? piece.GetComponentInChildren<Fermenter>() : null;
            if (fe != null)
                part = list == fe.m_addedEffects ? fe.m_addSwitch
                    : list == fe.m_tapEffects ? (Component)fe.m_outputPoint : null;
            CookingStation cs = part == null && fe == null && sm == null ? piece.GetComponentInChildren<CookingStation>() : null;
            if (cs != null && list == cs.m_fuelAddedEffects) part = cs.m_addFuelSwitch;
            if (part == null) return false;
            // a switch is a collider you aim at: its middle; a point is the point
            Collider c = part.GetComponent<Collider>();
            Vector3 at = c != null ? c.bounds.center : part.transform.position;
            given = piece;
            Move(made, piece, at, null);
            return true;
        }

        // A sound spawned at an unowned pivot can only be attributed to
        // a building piece when exactly ONE matching object owns that pivot.
        // Physics.OverlapSphereNonAlloc returns colliders in unspecified
        // order: accepting the first match made sound origins jump between
        // overlapping walls, doors and machines in dense Valheim bases.
        private static Transform PieceAt(Vector3 p)
        {
            int n = Physics.OverlapSphereNonAlloc(p, .5f, RootNear, Mask,
                                                 QueryTriggerInteraction.Ignore);
            // If the result buffer filled, another same-pivot owner may have
            // been omitted. Leave the source at its authored position.
            if (n == RootNear.Length) return null;
            Transform found = null;
            for (int i = 0; i < n; i++)
            {
                Collider c = RootNear[i];
                if (c == null) continue;
                ZNetView nv = c.GetComponentInParent<ZNetView>();
                Transform root = nv != null ? nv.transform : c.transform.root;
                if ((root.position - p).sqrMagnitude >= 1e-4f ||
                    root.GetComponent<Character>() != null) continue;
                // Do not silently attach world ambience, creatures or
                // arbitrary effects to a nearby unrelated networked prop.
                if (root.GetComponent<Piece>() == null &&
                    root.GetComponent<Container>() == null &&
                    root.GetComponent<Fireplace>() == null &&
                    root.GetComponent<Door>() == null &&
                    root.GetComponent<CraftingStation>() == null) continue;
                if (found != null && found != root) return null;
                found = root;
            }
            return found;
        }

        // The back slot an item goes to when put away (VisEquipment.AttachBackItem), or null.
        internal static Transform BackSlot(VisEquipment vis, ItemDrop.ItemData item)
        {
            if (vis == null || item == null) return null;
            ItemDrop.ItemData.SharedData s = item.m_shared;
            switch (s.m_attachOverride != ItemDrop.ItemData.ItemType.None ? s.m_attachOverride : s.m_itemType)
            {
                case ItemDrop.ItemData.ItemType.Torch: return vis.m_backTool;
                case ItemDrop.ItemData.ItemType.Bow: return vis.m_backBow;
                case ItemDrop.ItemData.ItemType.Tool: return vis.m_backTool;
                case ItemDrop.ItemData.ItemType.Attach_Atgeir: return vis.m_backAtgeir;
                case ItemDrop.ItemData.ItemType.OneHandedWeapon: return vis.m_backMelee;
                case ItemDrop.ItemData.ItemType.TwoHandedWeapon:
                case ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft: return vis.m_backTwohandedMelee;
                case ItemDrop.ItemData.ItemType.Shield: return vis.m_backShield;
                default: return null;
            }
        }
    }
}
