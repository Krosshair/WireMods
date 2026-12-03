using HarmonyLib;
using UnityEngine;

namespace WiresAcoustics
{
    // Sounds an animation plays (AnimationEffect.Effect: a crossbow's or grappling hook's reload, many
    // creature attack and movement sounds) are spawned at the event's joint and left in the world, so
    // they stayed where the reload started while you walked on. Same method as the game's, except that
    // when the animated thing can move (a character, a ship, a cart), the sound parts are attached to
    // that joint. A sound object that carries particles too is left unattached (its particles would be
    // dragged along).
    [HarmonyPatch(typeof(AnimationEffect), nameof(AnimationEffect.Effect))]
    internal static class Animated
    {
        private static bool Prefix(AnimationEffect __instance, AnimationEvent e)
        {
            if (!Plugin.Enabled.Value || __instance == null || e == null) return true;
            GameObject prefab = e.objectReferenceParameter as GameObject;
            if (prefab == null) return false;
            Transform joint = null;
            string name = e.stringParameter;
            if (!string.IsNullOrEmpty(name)) joint = Find(__instance.transform, name);
            if (joint == null) joint = __instance.m_effectRoot ? __instance.m_effectRoot : __instance.transform;
            GameObject go = Object.Instantiate(prefab, joint.position, joint.rotation);
            if (!Follow.Moves(__instance.transform)) return false;
            // no joint named: Valheim makes the sound at the creature's feet; a voice (a roar, a bite,
            // a breath, by the sound's own name) comes from its head
            Transform head = null;
            if (string.IsNullOrEmpty(name) && Plugin.Placement.Value)
            {
                Character ch = __instance.GetComponentInParent<Character>();
                head = ch != null ? ch.m_eye : null;
            }
            foreach (ZSFX z in go.GetComponentsInChildren<ZSFX>(true))
                if (z.GetComponentInChildren<ParticleSystem>(true) == null) // its particles anywhere under it stay where they were made
                {
                    if (head != null && Spots.IsVoice(z))
                    {
                        z.transform.position = head.position;
                        AudioSource voice = z.GetComponent<AudioSource>();
                        if (voice != null)
                        {
                            AcousticFilter f = AcousticFilter.For(voice);
                            f.LocalizedEvent = true;
                            f.AreaKnown = false;
                        }
                        if (Follow.Networked(z.gameObject)) Follow.Track(z.transform, head);
                        else z.transform.SetParent(head, true);
                        continue;
                    }
                    // no joint named: a weapon's sound goes to the weapon. Followed, not attached: a
                    // crossbow's model is swapped for its loaded one as the reload ends.
                    if (string.IsNullOrEmpty(name) && Spots.WeaponSound(__instance.transform, z, out Transform weapon, out Vector3 at))
                    {
                        z.transform.position = at;
                        AudioSource audio = z.GetComponent<AudioSource>();
                        if (audio != null)
                        {
                            AcousticFilter f = AcousticFilter.For(audio);
                            f.LocalizedEvent = true;
                            f.WeaponSource = false;
                            f.AreaKnown = false;
                        }
                        Follow.Track(z.transform, weapon);
                        continue;
                    }
                    if (Follow.Networked(z.gameObject)) Follow.Track(z.transform, joint); // never attach a networked object
                    else z.transform.SetParent(joint, true);
                }
            return false;
        }

        // Valheim searches the whole rig by name for every sound event (Utils.FindChild). The way down
        // to a joint (child indices) is kept per rig and joint name; checked by name when used.
        private static readonly System.Collections.Generic.Dictionary<string, int[]> Paths =
            new System.Collections.Generic.Dictionary<string, int[]>();
        private static readonly System.Collections.Generic.List<int> Way = new System.Collections.Generic.List<int>(16);

        private static Transform Find(Transform rig, string joint)
        {
            string key = rig.name + "/" + joint;
            if (Paths.TryGetValue(key, out int[] path))
            {
                Transform t = rig;
                foreach (int i in path)
                {
                    if (i >= t.childCount) { t = null; break; }
                    t = t.GetChild(i);
                }
                if (t != null && t.name == joint) return t;
            }
            Transform found = Utils.FindChild(rig, joint);
            if (found == null) return null;
            Way.Clear();
            for (Transform t = found; t != rig && t != null; t = t.parent) Way.Add(t.GetSiblingIndex());
            Way.Reverse();
            if (Paths.Count > 4096) Paths.Clear();
            Paths[key] = Way.ToArray();
            return found;
        }
    }
}
