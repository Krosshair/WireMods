using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresAcoustics
{
    // Footsteps when a foot comes down. Valheim plays one when a curve in the animation flips sign:
    // at most five a second, only while moving, at whichever foot is furthest forward. Here each
    // sole's height through each animation is known ahead (StepClock), and Valheim's own step
    // effect for that ground plays on the frame it reaches the ground, thud first, as loud as it
    // came down hard. Where Valheim bends feet to the ground (foot IK), the bent foot is timed. Each player's game
    // does this from the animation it shows, at any distance. Landing keeps Valheim's own effect, as
    // loud as the fall was fast and the one falling heavy. Swimming stays Valheim's, as do creatures
    // and animations the table doesn't know.
    internal sealed class Steps : MonoBehaviour
    {
        private static readonly int s_onGround = Animator.StringToHash("onGround");
        private static readonly int s_flying = Animator.StringToHash("flying");

        private static readonly Func<FootStep, Character, Vector3, FootStep.GroundMaterial> Ground =
            AccessTools.MethodDelegate<Func<FootStep, Character, Vector3, FootStep.GroundMaterial>>(AccessTools.Method(typeof(FootStep), "GetGroundMaterial"));
        private static readonly Func<Character, FootStep.MotionType> Motion =
            AccessTools.MethodDelegate<Func<Character, FootStep.MotionType>>(AccessTools.Method(typeof(FootStep), "GetMotionType"));
        private static readonly Func<FootStep, FootStep.GroundMaterial, FootStep.MotionType, int> Best =
            AccessTools.MethodDelegate<Func<FootStep, FootStep.GroundMaterial, FootStep.MotionType, int>>(AccessTools.Method(typeof(FootStep), "FindBestStepEffect"));
        private static readonly Action<FootStep, FootStep.StepEffect, Vector3> Play =
            AccessTools.MethodDelegate<Action<FootStep, FootStep.StepEffect, Vector3>>(AccessTools.Method(typeof(FootStep), "DoEffect"));
        private static readonly Action<Steps, int, float> Down = (s, foot, strength) => s.Step(foot, strength);

        private static readonly AccessTools.FieldRef<Character, Collider> Standing = AccessTools.FieldRefAccess<Character, Collider>("m_lastGroundCollider");
        private static readonly AccessTools.FieldRef<Character, Vector3> StandingNormal = AccessTools.FieldRefAccess<Character, Vector3>("m_lastGroundNormal");
        private static int s_solid; // what Valheim's foot IK stands on
        // a pooled sound's source isn't on its own object: the sound knows where it is
        private static readonly AccessTools.FieldRef<ZSFX, AudioSource> Source = AccessTools.FieldRefAccess<ZSFX, AudioSource>("m_audioSource");

        private static Dictionary<string, StepClock.Rig> s_rigs;
        private static float s_loudness = 1f; // of the step being made
        private static float s_heft = 1f;     // and of whoever makes it
        private static bool s_making;
        private static readonly List<Steps> s_all = new List<Steps>();
        private static readonly List<ZSFX> s_made = new List<ZSFX>(); // this frame's

        private static readonly Dictionary<CharacterAnimEvent, Steps> s_bending = new Dictionary<CharacterAnimEvent, Steps>();

        private StepClock m_clock;
        private CharacterAnimEvent m_ik;
        // per foot: what IK adds to the animation's sole height over its own ground, and which of
        // the IK's feet that is
        private float[] m_bent, m_goal;
        private int[] m_ikFoot;
        private StepClock.Rig m_rig;
        private FootStep m_step;
        private Character m_character;
        private float m_weight = 1f; // how much louder than your own a step of its is
        private LevelEffects m_level;
        private ZNetView m_view;
        private Animator m_animator;
        private Renderer m_body;
        private bool m_hasGround, m_canFly, m_knows;
        // the step its owner last asked for: they know the gait, others' games don't
        private int m_asked = -1;
        // the fastest it came down since it last left the ground, and whether that was a fall
        private Vector3 m_fall;
        private bool m_airborne, m_fell, m_lands; // m_lands: it has a landing sound at all

        private void Init(FootStep step, StepClock.Rig rig)
        {
            m_rig = rig;
            m_clock = new StepClock(rig);
            m_step = step;
            foreach (FootStep.StepEffect effect in step.m_effects)
                if ((effect.m_motionType & FootStep.MotionType.Land) != 0) m_lands = true;
            m_character = GetComponent<Character>();
            m_view = GetComponent<ZNetView>();
            m_animator = GetComponentInChildren<Animator>();
            m_body = GetComponentInChildren<SkinnedMeshRenderer>();
            // A footfall's energy goes with the weight coming down, so its amplitude with the root of
            // that. Valheim's weights, against yours: a lox is 6 of you, a troll 5, a greyling half.
            m_level = GetComponentInChildren<LevelEffects>();
            GameObject you = Game.instance != null ? Game.instance.m_playerPrefab : null;
            if (you != null && you.TryGetComponent(out Rigidbody yours) && TryGetComponent(out Rigidbody body))
                m_weight = Mathf.Sqrt(body.mass / yours.mass);
            if (m_animator != null)
                foreach (AnimatorControllerParameter p in m_animator.parameters)
                {
                    if (p.nameHash == s_onGround) m_hasGround = true;
                    if (p.nameHash == s_flying) m_canFly = true;
                }

            m_ik = GetComponentInChildren<CharacterAnimEvent>();
            if (m_ik == null || !m_ik.m_footIK) return;
            m_bent = new float[rig.Feet];
            m_goal = new float[rig.Feet];
            m_ikFoot = new int[rig.Feet];
            for (int i = 0; i < rig.Feet; i++)
            {
                m_ikFoot[i] = -1;
                Transform foot = i < step.m_feet.Length ? step.m_feet[i] : null;
                for (int j = 0; foot != null && j < m_ik.m_feets.Length; j++)
                {
                    Transform bone = m_ik.m_feets[j].m_transform;
                    if (bone != null && (bone.IsChildOf(foot) || foot.IsChildOf(bone))) m_ikFoot[i] = j;
                }
            }
            s_bending[m_ik] = this;
        }

        private void OnDestroy()
        {
            if ((object)m_ik != null) s_bending.Remove(m_ik);
        }

        private void OnEnable() => s_all.Add(this);
        private void OnDisable() => s_all.Remove(this);

        // Moder has no "on the ground" of her own, only whether she's flying: her flight moves her
        // hands like walking does
        private bool OnGround => (!m_hasGround || m_animator.GetBool(s_onGround)) && !(m_canFly && m_animator.GetBool(s_flying));

        private void Tick()
        {
            // kept after touching down: the landing is asked for once the body has already stopped
            bool airborne = m_lands && m_character != null && m_view != null && m_view.IsValid() && m_animator != null && !OnGround;
            if (airborne)
            {
                if (!m_airborne) { m_fall = Vector3.zero; m_fell = false; }
                Vector3 velocity = m_character.GetVelocity();
                if (velocity.y < m_fall.y)
                {
                    m_fall = velocity;
                    // Valheim calls it a landing from 0.8 m of fall
                    m_fell = velocity.y * velocity.y > -2f * Physics.gravity.y * 0.8f;
                }
            }
            m_airborne = airborne;
            bool visible = m_body != null && m_body.isVisible;
            // out of view the animator asks no IK, and the last answer goes stale
            if (!visible && m_bent != null) Array.Clear(m_bent, 0, m_bent.Length);
            m_knows = Plugin.Enabled.Value && Plugin.Placement.Value && m_character != null && m_view != null &&
                      m_view.IsValid() && m_animator != null && m_clock.Tick(m_animator, Time.time, this, Down, m_bent);
            if (m_knows && !OnGround) m_clock.Reset();
        }

        // A starred creature is the same animal made bigger: its weight goes with the cube of that,
        // so its steps with the size to the power of one and a half.
        private float Heft()
        {
            int level = m_character.GetLevel();
            if (m_level == null || level <= 1 || m_level.m_levelSetups.Count < level - 1) return m_weight;
            float size = m_level.m_levelSetups[level - 2].m_scale;
            return m_weight * size * Mathf.Sqrt(size);
        }

        private void Step(int index, float strength)
        {
            if (!OnGround) return;
            // on screen the bone itself, bent to the ground where Valheim does that; off screen its
            // bones stand still, so where the animation puts that foot
            Transform foot = index < m_step.m_feet.Length ? m_step.m_feet[index] : null;
            Vector3 at;
            if (foot != null && m_body != null && m_body.isVisible) at = foot.position;
            else if (m_clock.Where(index, out Vector3 local)) at = m_animator.transform.TransformPoint(local);
            else at = transform.position;
            TerrainAudio.Lift(ref at); // a foot sunk into a slope is heard from on top of it

            FootStep.GroundMaterial ground = Under(at);
            int effect;
            if (m_view.IsOwner() || m_asked < 0) effect = Best(m_step, ground, Motion(m_character));
            else
                effect = (m_step.m_effects[m_asked].m_material & ground) != 0 ? m_asked
                    : Best(m_step, ground, m_step.m_effects[m_asked].m_motionType);
            if (effect < 0 || effect >= m_step.m_effects.Count) return;
            FootStep.StepEffect step = m_step.m_effects[effect];
            // Full level from a usual walking step up: Valheim's sounds already differ by gait, and
            // a turn or a landing blends a sprint into far slower steps
            s_loudness = m_rig.Walk > 0f ? Mathf.Min(1f, strength / m_rig.Walk) : 1f;
            s_heft = Heft();
            s_making = true;
            Play(m_step, step, at);
            s_making = false;
        }

        // How loud a landing is against Valheim's own: how fast it met what it landed on, against
        // coming down from its own jump, and its weight. A deck that's dropping away softens it.
        private void Land(Vector3 at)
        {
            Vector3 up = Vector3.up, surface = Vector3.zero;
            if (Solid(at, out RaycastHit hit))
            {
                up = hit.normal;
                if (hit.rigidbody != null) surface = hit.rigidbody.GetPointVelocity(at);
            }
            float impact = Mathf.Max(0f, -Vector3.Dot(m_fall - surface, up));
            // Valheim's own volume where this game never saw the fall
            float speed = m_fall.y < 0f && m_character.m_jumpForce > 0f ? impact / m_character.m_jumpForce : 1f;
            s_loudness = Mathf.Min(1f, speed);
            s_heft = Heft() * Mathf.Max(1f, speed);
            // used up: a swimmer never touches ground between one splash and the next
            m_fall = Vector3.zero;
            m_fell = false;
        }

        // from half a metre over the point, so a sole sunk into a step or a slope still finds it
        private static bool Solid(Vector3 at, out RaycastHit hit)
        {
            if (s_solid == 0)
                s_solid = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "terrain", "vehicle");
            return Physics.Raycast(at + Vector3.up * 0.5f, Vector3.down, out hit, 1.5f, s_solid, QueryTriggerInteraction.Ignore);
        }

        // The ground under this foot, by Valheim's own rule. That reads what's under the middle of
        // the body, so for the moment it's told the body stands on what's under the foot.
        private FootStep.GroundMaterial Under(Vector3 at)
        {
            if (!Solid(at, out RaycastHit hit)) return Ground(m_step, m_character, at);
            ref Collider standing = ref Standing(m_character);
            ref Vector3 normal = ref StandingNormal(m_character);
            Collider was = standing;
            Vector3 wasNormal = normal;
            standing = hit.collider;
            normal = hit.normal;
            FootStep.GroundMaterial under = Ground(m_step, m_character, at);
            standing = was;
            normal = wasNormal;
            return under;
        }

        [HarmonyPatch(typeof(FootStep), "Start")]
        private static class Add
        {
            private static void Postfix(FootStep __instance)
            {
                if (s_rigs == null)
                    using (var stream = PackedResources.Open("steps.bin")) s_rigs = StepClock.Read(stream);
                if (__instance.m_feet.Length > 0 && s_rigs.TryGetValue(Utils.GetPrefabName(__instance.gameObject), out StepClock.Rig rig))
                    __instance.gameObject.AddComponent<Steps>().Init(__instance, rig);
            }
        }

        // Around Valheim's foot IK: where the animation had each foot, and where it was bent to.
        [HarmonyPatch(typeof(CharacterAnimEvent), "UpdateFootIK")]
        private static class Bent
        {
            private static void Prefix(CharacterAnimEvent __instance, Animator ___m_animator)
            {
                if (!s_bending.TryGetValue(__instance, out Steps s)) return;
                for (int i = 0; i < s.m_ikFoot.Length; i++)
                    if (s.m_ikFoot[i] >= 0)
                        s.m_goal[i] = ___m_animator.GetIKPosition(__instance.m_feets[s.m_ikFoot[i]].m_ikHandle).y;
            }

            private static void Postfix(CharacterAnimEvent __instance, Animator ___m_animator)
            {
                if (!s_bending.TryGetValue(__instance, out Steps s)) return;
                float root = __instance.transform.position.y;
                for (int i = 0; i < s.m_ikFoot.Length; i++)
                {
                    s.m_bent[i] = 0f;
                    if (s.m_ikFoot[i] < 0) continue;
                    CharacterAnimEvent.Foot foot = __instance.m_feets[s.m_ikFoot[i]];
                    float to = ___m_animator.GetIKPosition(foot.m_ikHandle).y;
                    float weight = ___m_animator.GetIKPositionWeight(foot.m_ikHandle);
                    if (weight <= 0f || to == s.m_goal[i]) continue; // left as animated
                    // the goal is the ground under the foot plus the foot's own offset
                    float offset = __instance.m_useFeetValues ? foot.m_footOffset : __instance.m_footOffset;
                    s.m_bent[i] = weight * (to - s.m_goal[i]) - (to - offset - root);
                }
            }
        }

        // After the frame's animation, so a foot is judged by the pose about to be drawn.
        [HarmonyPatch(typeof(MonoUpdaters), "LateUpdate")]
        private static class Each
        {
            private static void Postfix()
            {
                for (int i = 0; i < s_all.Count; i++) s_all[i].Tick();
                if (s_made.Count == 0) return;
                // their wall checks too, which otherwise wait for AudioMan's next frame; then the
                // volume, before any of them is heard
                if (Plugin.Enabled.Value) Starts.Schedule();
                foreach (ZSFX sfx in s_made) sfx.CustomUpdate(0f, Time.time);
                s_made.Clear();
            }
        }

        // Started here, so which clip it got is known and it can begin at the thud.
        [HarmonyPatch(typeof(FootStep), "SetEffectCreator")]
        private static class Begin
        {
            private static void Postfix(GameObject go)
            {
                if (!s_making) return;
                foreach (ZSFX sfx in go.GetComponentsInChildren<ZSFX>())
                {
                    if (s_loudness < 1f) sfx.SetVolumeModifier(s_loudness);
                    // past what a source's own volume can give, so it's the filter's gain
                    if (s_heft != 1f)
                    {
                        if (!sfx.TryGetComponent(out AcousticFilter filter)) filter = sfx.gameObject.AddComponent<AcousticFilter>();
                        filter.SourceLevel = s_heft;
                    }
                    sfx.CustomUpdate(0f, Time.time);
                    AudioSource source = Source(sfx);
                    AudioClip clip = source != null ? source.clip : null;
                    if (clip != null && StepClock.Onsets.TryGetValue(clip.name, out float onset))
                        source.timeSamples = Mathf.Min((int)(onset * clip.frequency), clip.samples - 1);
                    s_made.Add(sfx);
                }
            }
        }

        // Valheim keeps 30 step effects and destroys the oldest, sounding or not; with every foot
        // heard, a few animals reach that within a second. Past 30, only silent ones are cleared
        // (dust and snow puffs outlast their sound).
        [HarmonyPatch(typeof(FootStep), "PurgeOldEffects")]
        private static class Cap
        {
            private static bool Prefix(Queue<GameObject> ___s_stepInstances)
            {
                if (!Plugin.Enabled.Value) return true;
                while (___s_stepInstances.Count > 30)
                {
                    GameObject oldest = ___s_stepInstances.Peek();
                    if (oldest != null)
                    {
                        ZSFX sfx = oldest.GetComponentInChildren<ZSFX>();
                        AudioSource source = sfx != null ? Source(sfx) : null;
                        // the ones after it are newer, so they can wait too
                        if (source != null && source.isPlaying) break;
                        EmitterPool.DestroyRoot(oldest);
                    }
                    ___s_stepInstances.Dequeue();
                }
                return false;
            }
        }

        // What Valheim asks for. Its timed steps are dropped for a creature whose animation is known;
        // its landings play as they are, only as loud as they came down.
        [HarmonyPatch(typeof(FootStep), "RPC_Step")]
        private static class Asked
        {
            private const FootStep.MotionType OnFeet = FootStep.MotionType.Walk | FootStep.MotionType.Jog |
                FootStep.MotionType.Run | FootStep.MotionType.Sneak | FootStep.MotionType.Climbing;

            private static bool Prefix(FootStep __instance, int effectIndex, Vector3 point, out bool __state)
            {
                __state = false;
                if (!__instance.TryGetComponent(out Steps steps) || effectIndex < 0 || effectIndex >= __instance.m_effects.Count)
                    return true;
                FootStep.MotionType motion = __instance.m_effects[effectIndex].m_motionType;
                // deep snow has one effect for stepping and landing, told apart by having fallen
                if ((motion & FootStep.MotionType.Land) != 0 && ((motion & OnFeet) == 0 || steps.m_fell))
                {
                    if (!Plugin.Enabled.Value || !Plugin.Placement.Value) return true;
                    steps.Land(point);
                    s_making = __state = true;
                    return true;
                }
                if (!steps.m_knows || !steps.OnGround || (motion & OnFeet) == 0) return true;
                steps.m_asked = effectIndex;
                return false;
            }

            private static void Postfix(bool __state)
            {
                if (__state) s_making = false;
            }
        }

        internal static void RemoveAll()
        {
            foreach (Steps s in UnityEngine.Object.FindObjectsByType<Steps>(FindObjectsSortMode.None)) Destroy(s);
        }
    }
}
