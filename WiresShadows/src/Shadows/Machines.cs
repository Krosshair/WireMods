using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Actually moving parts of stationary pieces (refinery animator,
    // windmill blades, spinning wheels, turrets): kept out of static maps and drawn
    // into the moving maps instead. While still, their moving faces stay cached
    // (unchanged hash); only while they move do those faces redraw.
    internal sealed partial class ShadowCache
    {
        private sealed class Machine
        {
            internal Component Owner;
            internal Smelter Smelter;
            internal Windmill Windmill;
            internal Transform Turret; // ballista body: moving whenever it turns
            internal Quaternion LastTurn;
            internal Renderer[] Renderers;
            internal Vector3 Center;
            internal float Radius;
            internal bool Active;
            internal float Until; // keeps redrawing while animators ease back to idle
            internal int StillHash;
            // The vanilla active/idle animation event marks when geometry
            // becomes stationary. Cache its bounds only AFTER settling.
            internal Caster[] RestGeometry;
            internal int RestVisibility;
            internal Transform Spin;     // a windmill's propeller: how far it has turned
            internal Animator Anim;      // else the animation's loops
            internal Quaternion LastSpin;
            internal float LastLoop = -1f;
            internal float Turns;        // whole turns (or animation loops) since it was registered
        }

        private static readonly List<Machine> Machines = new List<Machine>();
        // Vanilla Smelter.SetAnimation is called for every machine state
        // refresh, including furnaces with NO moving geometry. O(1) lookup
        // avoids an allocated List.Find closure and an O(N) search each time.
        private static readonly Dictionary<Smelter, Machine> MachineBySmelter = new Dictionary<Smelter, Machine>();
        private static readonly HashSet<Renderer> MachineHidden = new HashSet<Renderer>();
        private const float MachineSettle = 2.5f;

        private static readonly AccessTools.FieldRef<Windmill, Transform> Propeller =
            AccessTools.FieldRefAccess<Windmill, Transform>("m_propeller");
        private static readonly AccessTools.FieldRef<Windmill, Transform> Bom =
            AccessTools.FieldRefAccess<Windmill, Transform>("m_bom");
        private static readonly System.Reflection.FieldInfo GrindstoneField =
            AccessTools.Field(typeof(Windmill), "m_grindstone");

        internal static void RegisterMachine(Smelter smelter)
        {
            if (smelter == null || ZNetView.m_forceDisableInit || MachineBySmelter.ContainsKey(smelter))
                return;
            // Smelter is a processing component, NOT a motion classification.
            // Furnaces/kilns have fixed geometry. Refinery grinders, spinning
            // wheels and windmill propellers have genuine moving geometry.
            // All point-light positions remain independent and stationary.
            bool animatedMachine =
                smelter.name.IndexOf("eitrrefinery", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                smelter.name.IndexOf("spinningwheel", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if (!animatedMachine && smelter.m_windmill == null && smelter.GetComponent<Windmill>() == null)
                return;
            // Register the animator subtree as a whole. The existing active
            // state decides when its moving shadow faces must redraw; idle
            // machines keep the previously cached result. No motion detection.
            var roots = new List<Transform>();
            if (smelter.m_animators != null)
                foreach (Animator a in smelter.m_animators)
                    if (a != null) roots.Add(a.transform);
            // Valheim's Smelter can hold a linked Windmill field even when the
            // rotor's component isn't found on this exact GameObject.
            Windmill wm = smelter.m_windmill != null ? smelter.m_windmill : smelter.GetComponent<Windmill>();
            if (wm != null)
            {
                if (Propeller(wm) != null) roots.Add(Propeller(wm));
                if (Bom(wm) != null) roots.Add(Bom(wm));
                if (GrindstoneField?.GetValue(wm) is Transform g && g != null) roots.Add(g);
            }
            Machine added = AddMachine(smelter, roots, smelter, wm, null);
            if (added != null)
            {
                added.Spin = wm != null ? Propeller(wm) : null;
                if (added.Spin != null) added.LastSpin = added.Spin.rotation;
                else if (smelter.m_animators != null) foreach (Animator a in smelter.m_animators) if (a != null) { added.Anim = a; break; }
            }
        }

        internal static void RegisterTurret(Turret turret)
        {
            if (turret == null || ZNetView.m_forceDisableInit || Machines.Exists(m => m.Owner == turret))
                return;
            var roots = new List<Transform>();
            foreach (GameObject go in new[] { turret.m_turretBody, turret.m_turretNeck, turret.m_turretBodyArmed, turret.m_turretBodyUnarmed })
                if (go != null) roots.Add(go.transform);
            AddMachine(turret, roots, null, null, turret.m_turretBody != null ? turret.m_turretBody.transform : null);
        }

        private static Machine AddMachine(Component owner, List<Transform> roots, Smelter smelter, Windmill wm, Transform turret)
        {
            var rs = new List<Renderer>();
            foreach (Transform root in roots)
                foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
                    if (!(r is ParticleSystemRenderer) && r.shadowCastingMode != ShadowCastingMode.Off &&
                        !SeeThrough(r) && !rs.Contains(r))
                        rs.Add(r);
            if (rs.Count == 0)
                return null;
            Bounds b = rs[0].bounds;
            foreach (Renderer r in rs) b.Encapsulate(r.bounds);
            var m = new Machine
            {
                Owner = owner, Smelter = smelter, Windmill = wm, Turret = turret,
                LastTurn = turret != null ? turret.rotation : Quaternion.identity,
                Renderers = rs.ToArray(),
                Center = b.center, Radius = b.extents.magnitude + 0.5f,
                StillHash = Quantize(b.center, 100f) * 13 + 7
            };
            Machines.Add(m);
            MachineByOwner[owner] = m;
            if (smelter != null) MachineBySmelter[smelter] = m;
            foreach (Renderer r in m.Renderers)
            {
                MachineHidden.Add(r);
                if (r is MeshRenderer mr) Instancing.RigidRegisterRenderer(mr);
            }
            // Its cached maps were made with the parts in; take them out (redrawn, not searched again).
            Notify(ChangeKind.Machine, null, m.Center, owner);
            return m;
        }

        internal static void RegisterRigidMachines()
        {
            foreach (Machine m in Machines)
                if (m.Owner != null)
                    foreach (Renderer r in m.Renderers)
                        if (r is MeshRenderer mr) Instancing.RigidRegisterRenderer(mr);
        }
        private static void CacheRestMachineGeometry(Machine m)
        {
            // SetAnimation(active=false) has already completed its settle
            // interval. Stationary bounds and mesh counts are now reusable
            // until the machine activates, wind spins, or a visual toggles.
            Caster[] geometry = new Caster[m.Renderers.Length];
            for (int i = 0; i < geometry.Length; i++)
            {
                Renderer renderer = m.Renderers[i];
                if (renderer == null) { m.RestGeometry = null; return; }
                int subs = CachedSubCount(renderer, true);
                Bounds b = renderer.bounds;
                geometry[i] = new Caster { R = renderer, B = b,
                    Radius = b.extents.magnitude, Subs = subs };
            }
            m.RestVisibility = DropGeometryVisibility(m.Renderers);
            m.RestGeometry = geometry;
        }

        internal static void MachineAnimation(Smelter smelter, bool active)
        {
            if (smelter == null || !MachineBySmelter.TryGetValue(smelter, out Machine m))
                return;
            if (m.Active && !active) m.Until = Time.time + MachineSettle;
            if (active && !m.Active) m.RestGeometry = null;
            m.Active = active;
        }

        private void AddMachineGroups(Vector3 cam, float far)
        {
            for (int i = Machines.Count - 1; i >= 0; i--)
            {
                Machine m = Machines[i];
                if (m.Owner == null)
                {
                    if (!object.ReferenceEquals(m.Smelter, null)) MachineBySmelter.Remove(m.Smelter);
                    foreach (Renderer r in m.Renderers) MachineHidden.Remove(r);
                    MachineByOwner.Remove(m.Owner);
                    HiddenPairs.Forget(m);
                    Machines.RemoveAt(i);
                    continue;
                }
                if ((m.Center - cam).sqrMagnitude > (far + m.Radius) * (far + m.Radius))
                    continue;
                if (m.Turret != null && Quaternion.Angle(m.Turret.rotation, m.LastTurn) > 0.05f)
                {
                    m.LastTurn = m.Turret.rotation;
                    m.Until = Time.time + 0.3f;
                }
                bool moving = m.Active || Time.time < m.Until ||
                    // Windmill.Update rotates even at very low nonzero wind.
                    (m.Windmill != null && m.Windmill.GetPowerOutput() > 0f);
                if (moving)
                {
                    // The native Windmill.Update also rotates its propeller
                    // when the processor itself is idle. Never cache a
                    // wind-powered or active moving silhouette.
                    m.RestGeometry = null;
                    if (m.Spin != null)
                    {
                        m.Turns += Quaternion.Angle(m.Spin.rotation, m.LastSpin) / 360f;
                        m.LastSpin = m.Spin.rotation;
                    }
                    else if (m.Anim != null)
                    {
                        float loop = m.Anim.GetCurrentAnimatorStateInfo(0).normalizedTime;
                        if (m.LastLoop >= 0f) m.Turns += Mathf.Max(0f, loop - m.LastLoop);
                        m.LastLoop = loop;
                    }
                    int before = _groupCount;
                    AddGroup(m.Center, m.Radius, Time.frameCount, false, m.Renderers, false, KindMachine);
                    TagMachine(m, before);
                    continue;
                }
                int visibility = DropGeometryVisibility(m.Renderers);
                if (m.RestGeometry == null || m.RestVisibility != visibility)
                    CacheRestMachineGeometry(m);
                int was = _groupCount;
                if (m.RestGeometry != null)
                    AddCachedCasterGroup(m.Center, m.Radius,
                        m.StillHash ^ m.RestVisibility, m.RestGeometry, KindMachine);
                else
                    AddGroup(m.Center, m.Radius, m.StillHash ^ visibility,
                        false, m.Renderers, false, KindMachine);
                TagMachine(m, was);
            }
        }

        // ---- Machines behind walls ----
        // While a light draws a machine's turning parts into its moving map, the GPU marks it if any
        // of their pixels is lit by that light past its own walls (WireShadowFrontBack, WireCount).
        // Unmarked from one draw to another a whole turn later: whatever the parts would shade is in a
        // wall's shadow already, so that light stops drawing them. Asked again when that light's cached
        // map is redrawn. Turns in which the light never drew them say nothing.
        private sealed class Pair { internal Machine M; internal int Index; internal int Stamp; internal float Start, Drawn, Asked; internal bool Drew; internal byte State; } // 0 counting, 1 hidden, 2 seen
        private const int MaxPairs = 1024;

        // The pairs, each with its place in the GPU's counts. One lasts as long as its machine and the
        // map it was counted on (also while that map is kept, KeptMaps).
        private static class HiddenPairs
        {
            private static readonly Dictionary<Machine, Dictionary<Tracked, Pair>> All = new Dictionary<Machine, Dictionary<Tracked, Pair>>();
            private static readonly Stack<int> Free = new Stack<int>();
            private static int s_next;

            internal static Pair Find(Machine m, Tracked t) =>
                All.TryGetValue(m, out var byLight) && byLight.TryGetValue(t, out Pair p) ? p : null;

            // null: every place is taken
            internal static Pair Take(Machine m, Tracked t)
            {
                if (Find(m, t) is Pair have) return have;
                if (Free.Count == 0 && s_next >= MaxPairs) return null;
                if (!All.TryGetValue(m, out var byLight)) All[m] = byLight = new Dictionary<Tracked, Pair>();
                return byLight[t] = new Pair { M = m, Index = Free.Count > 0 ? Free.Pop() : s_next++, Stamp = int.MinValue };
            }

            internal static void Forget(Machine m)
            {
                if (!All.TryGetValue(m, out var byLight)) return;
                foreach (Pair p in byLight.Values) GiveBack(p);
                All.Remove(m);
            }

            internal static void Forget(Tracked t)
            {
                foreach (var byLight in All.Values)
                    if (byLight.TryGetValue(t, out Pair p)) { GiveBack(p); byLight.Remove(t); }
            }

            private static void GiveBack(Pair p)
            {
                p.State = 2; // no longer counting (SeenBack takes it off its list)
                Free.Push(p.Index);
            }

            internal static void Clear() { All.Clear(); Free.Clear(); s_next = 0; }
        }
        private static readonly Dictionary<Component, Machine> MachineByOwner = new Dictionary<Component, Machine>();
        private static readonly List<Pair> s_counting = new List<Pair>();
        private static readonly List<Group> s_machineGroups = new List<Group>();
        private static ComputeBuffer s_seenBuf;
        private static bool s_seenPending;
        private static readonly uint[] s_zero = new uint[1];

        // the casters of the group just added belong to this machine
        private static void TagMachine(Machine m, int groupBefore)
        {
            if (_groupCount <= groupBefore) return;
            Group g = Groups[_groupCount - 1];
            g.Owner = m.Owner;
            g.Machine = m;
            s_machineGroups.Add(g);
        }

        private static bool MachineHiddenFrom(Object owner, Tracked t)
        {
            if (!(owner is Component c) || !MachineByOwner.TryGetValue(c, out Machine m) || (m.Spin == null && m.Anim == null))
                return false;
            Pair p = HiddenPairs.Take(m, t);
            if (p == null) return false;
            if (p.Stamp != t.MapStamp)
            {
                // a new cached map (built, broken, a door): counted afresh
                p.Stamp = t.MapStamp; p.Start = p.Drawn = p.Asked = m.Turns; p.Drew = false; p.State = 0;
                EnsureSeenBuffer();
                s_seenBuf.SetData(s_zero, 0, p.Index, 1);
                if (!s_counting.Contains(p)) s_counting.Add(p);
            }
            return p.State == 1;
        }

        // The shader's count index for caster k drawn for light t: 0 when not counting.
        private static int CountIndex(Machine m, Tracked t)
        {
            Pair p = m != null ? HiddenPairs.Find(m, t) : null;
            if (p == null || p.State != 0) return 0;
            // asked for as this light's draw of the machine is recorded
            if (!p.Drew) { p.Drew = true; p.Start = m.Turns; }
            p.Drawn = m.Turns;
            return p.Index + 1;
        }

        private static void EnsureSeenBuffer()
        {
            if (s_seenBuf == null) s_seenBuf = new ComputeBuffer(MaxPairs, 4);
        }

        // Once a frame (LateUpdate): what last frame's draws marked, read back without waiting.
        private static void SeenRead()
        {
            if (s_counting.Count == 0 || s_seenPending || s_seenBuf == null) return;
            // the draws recorded up to last frame are what this read holds
            foreach (Pair p in s_counting) p.Asked = p.Drew ? p.Drawn : p.Start;
            s_seenPending = true;
            UnityEngine.Rendering.AsyncGPUReadback.Request(s_seenBuf, SeenBack);
        }

        private static void SeenBack(UnityEngine.Rendering.AsyncGPUReadbackRequest req)
        {
            s_seenPending = false;
            if (req.hasError) return;
            var seen = req.GetData<uint>();
            for (int i = s_counting.Count - 1; i >= 0; i--)
            {
                Pair p = s_counting[i];
                if (p.State != 0) { s_counting.RemoveAt(i); continue; }
                if (seen[p.Index] != 0) p.State = 2;
                else if (p.Asked - p.Start >= 1f) p.State = 1;
                if (p.State != 0) s_counting.RemoveAt(i);
            }
        }

        private static void SeenRelease()
        {
            s_seenBuf?.Release(); s_seenBuf = null;
            s_seenPending = false;
            s_counting.Clear(); HiddenPairs.Clear();
            foreach (Group group in s_machineGroups) group.Machine = null;
            s_machineGroups.Clear();
        }
    }

    [HarmonyPatch(typeof(Smelter), "Awake")]
    internal static class MachineAwake
    {
        private static void Postfix(Smelter __instance) => ShadowCache.RegisterMachine(__instance);
    }

    [HarmonyPatch(typeof(Turret), "Awake")]
    internal static class TurretAwake
    {
        private static void Postfix(Turret __instance) => ShadowCache.RegisterTurret(__instance);
    }

    // Chests and the like snap between an open and a closed model: re-cache
    // the nearby lights right away when that flips.
    [HarmonyPatch(typeof(Container), "UpdateUseVisual")]
    internal static class ContainerVisual
    {
        private static void Prefix(Container __instance, out bool __state) =>
            __state = __instance.m_open != null && __instance.m_open.activeSelf;
        private static void Postfix(Container __instance, bool __state)
        {
            if (__instance.m_open != null && __instance.m_open.activeSelf != __state)
            {
                Instancing.LidChanged(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(Smelter), "SetAnimation")]
    internal static class MachineAnim
    {
        private static void Postfix(Smelter __instance, bool active) => ShadowCache.MachineAnimation(__instance, active);
    }
}



