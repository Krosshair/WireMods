using System.Collections.Generic;
using UnityEngine;

namespace WiresAcoustics
{
    // The part of a held weapon its own sounds come from (casting, reloading, shooting; a swing's
    // whoosh is Spots.SwingPoint):
    //  - a staff: its glow, the light Valheim puts in the magic head (not the upgrade glow light,
    //    "UpgraderGlow"), else its flame effect ("flames", the Staff of Protection);
    //  - a crossbow or the grappling hook: the middle of its arms, which bend as the string is
    //    drawn and released. Valheim's meshes can't be read while the game runs, so the point is
    //    measured from each model's mesh file (WiresAcoustics/tools/armmid.js): each arm cut halfway
    //    to its tip, the arm's own crossings there averaged, both arms put on the stock's centre line;
    //  - anything else: the middle of the weapon's model.
    internal static class WeaponParts
    {
        // vertex count, arm half-span in mm (the mesh bounds' x extent) -> arms' middle, in mesh space
        private static readonly Dictionary<long, Vector3> Arms = new Dictionary<long, Vector3>
        {
            { Key(734, 636), new Vector3(0f, 1.4545f, -.0147f) },   // Arbalest, unloaded
            { Key(746, 576), new Vector3(0f, 1.4314f, -.0111f) },   // Arbalest, loaded
            { Key(4131, 700), new Vector3(.0013f, 1.4547f, -.0147f) }, // Nordic crossbows, unloaded
            { Key(4131, 630), new Vector3(0f, 1.3573f, -.0115f) },  // Nordic crossbows, loaded
            { Key(1445, 708), new Vector3(0f, 1.4133f, -.0162f) },  // Ripper, unloaded
            { Key(1449, 627), new Vector3(0f, 1.4476f, -.0049f) },  // Ripper, loaded
            { Key(1684, 708), new Vector3(0f, 1.4133f, -.0162f) },  // Bloodripper, unloaded
            { Key(1688, 587), new Vector3(0f, 1.4150f, -.0065f) },  // Bloodripper, loaded
            { Key(653, 652), new Vector3(0f, 1.3949f, -.0077f) },   // Stormripper, unloaded
            { Key(655, 605), new Vector3(0f, 1.3905f, -.0069f) },   // Stormripper, loaded
            { Key(983, 709), new Vector3(-.0006f, 1.4221f, -.0252f) }, // Rootripper, unloaded
            { Key(1004, 641), new Vector3(0f, 1.4225f, -.0165f) },  // Rootripper, loaded
            { Key(961, 636), new Vector3(.0022f, .0758f, .9387f) }, // grappling hook, unloaded
            { Key(977, 636), new Vector3(.0022f, .0758f, .9387f) }, // grappling hook, loaded
        };

        private static long Key(int vertices, int halfSpanMm) => ((long)vertices << 20) | (uint)halfSpanMm;

        // A staff's glow, in the weapon model's own space; cached per shown model (null: none)
        private static readonly Dictionary<int, Vector3?> Glows = new Dictionary<int, Vector3?>();
        private static readonly List<MeshFilter> Meshes = new List<MeshFilter>(8);

        internal static bool Of(ItemDrop.ItemData item, Transform weapon, out Vector3 at)
        {
            at = default;
            if (weapon == null) return false;
            if (ArmsOf(weapon, out at)) return true;
            Skills.SkillType skill = item != null ? item.m_shared.m_skillType : Skills.SkillType.None;
            if ((skill == Skills.SkillType.ElementalMagic || skill == Skills.SkillType.BloodMagic) && GlowOf(weapon, out at))
                return true;
            return Area.WeaponCenterOf(weapon, out at);
        }

        // The shown model (loaded or unloaded: Valheim swaps them) whose mesh is a measured crossbow.
        private static bool ArmsOf(Transform weapon, out Vector3 at)
        {
            at = default;
            weapon.GetComponentsInChildren(false, Meshes);
            foreach (MeshFilter mf in Meshes)
            {
                Mesh m = mf.sharedMesh;
                if (m == null) continue;
                Renderer r = mf.GetComponent<Renderer>();
                if (r == null || !r.enabled) continue;
                int half = Mathf.RoundToInt(m.bounds.extents.x * 1000f);
                if (!Arms.TryGetValue(Key(m.vertexCount, half), out Vector3 local)) continue;
                at = mf.transform.TransformPoint(local);
                return true;
            }
            return false;
        }

        private static bool GlowOf(Transform weapon, out Vector3 at)
        {
            at = default;
            int id = weapon.GetInstanceID();
            if (!Glows.TryGetValue(id, out Vector3? local))
            {
                if (Glows.Count > 4096) Glows.Clear();
                Transform found = null;
                foreach (Light l in weapon.GetComponentsInChildren<Light>(true))
                    if (!Under(l.transform, weapon, "UpgraderGlow")) { found = l.transform; break; }
                if (found == null)
                    foreach (ParticleSystem p in weapon.GetComponentsInChildren<ParticleSystem>(true))
                        if (p.name == "flames") { found = p.transform; break; }
                local = found != null ? weapon.InverseTransformPoint(found.position) : (Vector3?)null;
                Glows[id] = local;
            }
            if (local == null) return false;
            at = weapon.TransformPoint(local.Value);
            return true;
        }

        private static bool Under(Transform t, Transform top, string name)
        {
            for (; t != null && t != top; t = t.parent) if (t.name == name) return true;
            return false;
        }
    }
}
