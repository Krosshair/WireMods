using System.Collections.Generic;
using UnityEngine;

namespace WiresShieldmaiden
{
    // The game's skeleton and animations are the male's. Female characters get a copy of his avatar with her
    // shoulder joints closer together, her head lower on the neck and the legs a little further in (body,
    // hair and armour follow the bones), in every animation. Built once. Arms.cs relaxes and lowers the
    // shoulders and settles the arms.
    internal static class Stance
    {
        const float Legs = 4f;   // degrees toward the body
        const float Turn = 10f;   // degrees the knees and toes turn in
        internal const float Collar = .82f;   // her collarbone's length beside his: the shoulders 12% closer
        internal const float Neck = .5f;   // her head's height above the neck joint beside his: about 3 cm lower
        // metres her shoulder joints sit below his: exactly as far as the mesh's shoulder line came down, so
        // the arm leaves the shoulder as level as it does on the game's own body
        internal const float Sink = .034f;
        // Left and right, in each collarbone's own space: that drop, where her upper arm then sits, and his.
        // Set on the bones by Arms, not in the avatar: Unity would turn the whole arm to make up for it.
        internal static readonly Vector3[] Sunk = new Vector3[2], Joint = new Vector3[2], His = new Vector3[2];

        internal static readonly Quaternion[] Rest = new Quaternion[2];   // the collarbones as the skeleton rests

        internal static Avatar Male { get; private set; }
        static Avatar female;

        internal static Avatar Female(Animator animator)
        {
            if (female) return female;
            var male = animator.avatar;
            var description = male.humanDescription;
            var skeleton = description.skeleton;

            var rest = new Dictionary<string, SkeletonBone>();
            foreach (var bone in skeleton) rest[bone.name] = bone;

            // a bare copy of the skeleton: worn things bring bones of the same names, which would confuse it
            var root = Copy(animator.transform, null, rest);
            // In the game the animator's object has another name than the skeleton's first entry, which the other
            // bones name as their parent. The copy takes the skeleton's, or no avatar is built.
            root.name = skeleton[0].name;

            foreach (var t in root.GetComponentsInChildren<Transform>())
            {
                if (t.name == "LeftShoulder" || t.name == "RightShoulder")
                {
                    Rest[t.name == "LeftShoulder" ? 0 : 1] = t.localRotation;
                    continue;
                }
                if (t.name == "LeftArm" || t.name == "RightArm")
                {
                    int arm = System.Array.FindIndex(skeleton, b => b.name == t.name);
                    var sunk = t.parent.InverseTransformVector(Vector3.down * Sink);
                    int at = t.name == "LeftArm" ? 0 : 1;
                    Sunk[at] = sunk;
                    His[at] = t.localPosition;
                    Joint[at] = t.localPosition * Collar + sunk;
                    if (arm >= 0) skeleton[arm].position = t.localPosition * Collar;
                    continue;
                }
                if (t.name == "Head")
                {
                    int head = System.Array.FindIndex(skeleton, b => b.name == t.name);
                    var rise = t.position - t.parent.position;
                    rise.y *= Neck;
                    if (head >= 0) skeleton[head].position = t.parent.InverseTransformVector(rise);
                    continue;
                }
                // the thighs come in and turn in, and the feet roll back so the soles stay flat
                float side = t.name.StartsWith("Left") ? 1f : -1f;
                Quaternion swing;
                if (t.name == "LeftUpLeg" || t.name == "RightUpLeg")
                    swing = Quaternion.AngleAxis(side * Turn, Vector3.up) * Quaternion.AngleAxis(side * Legs, Vector3.forward);
                else if (t.name == "LeftFoot" || t.name == "RightFoot")
                    swing = Quaternion.AngleAxis(-side * Legs, Vector3.forward);
                else continue;
                int i = System.Array.FindIndex(skeleton, b => b.name == t.name);
                if (i < 0) continue;

                // in the avatar's own space
                var parent = Quaternion.identity;
                for (var p = t.parent; p && p != root; p = p.parent) parent = p.localRotation * parent;
                skeleton[i].rotation = Quaternion.Inverse(parent) * swing * parent * t.localRotation;
            }

            description.skeleton = skeleton;
            var built = AvatarBuilder.BuildHumanAvatar(root.gameObject, description);
            Object.DestroyImmediate(root.gameObject);
            if (!built.isValid) return null;
            built.name = male.name + " (female)";
            Male = male;
            return female = built;
        }

        static Transform Copy(Transform from, Transform parent, Dictionary<string, SkeletonBone> rest)
        {
            var copy = new GameObject(from.name).transform;
            copy.SetParent(parent, false);
            if (rest.TryGetValue(from.name, out var bone))
            {
                copy.localPosition = bone.position;
                copy.localRotation = bone.rotation;
                copy.localScale = bone.scale;
            }
            foreach (Transform child in from)
                if (rest.ContainsKey(child.name)) Copy(child, copy, rest);
            return copy;
        }
    }
}
