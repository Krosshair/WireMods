using HarmonyLib;
using UnityEngine;

namespace WiresShieldmaiden
{
    // The male's animations hold the shoulders up. On female characters, while an arm hangs, its collarbone
    // relaxes downward, neither shrugged nor drawn back, and the shoulder joint sits lower. The arm itself keeps
    // the animation's direction. With both hands on a weapon the other hand is put back where it was on the haft,
    // which her shoulders moved it off. A few rotations for each newly animated pose; nothing off screen or
    // between physics steps.
    internal class Arms : MonoBehaviour
    {
        const float Down = 8f;   // degrees the collarbones hang below their rest

        static readonly AccessTools.FieldRef<VisEquipment, int>
            inRight = AccessTools.FieldRefAccess<VisEquipment, int>("m_currentRightItemHash"),
            inLeft = AccessTools.FieldRefAccess<VisEquipment, int>("m_currentLeftItemHash");

        VisEquipment worn;
        Transform spine, neck;
        readonly Transform[] collar = new Transform[2], upper = new Transform[2], lower = new Transform[2], hand = new Transform[2];
        readonly Quaternion[] wrote = new Quaternion[4];
        int rightItem = -1, leftItem = -1;
        bool gripping;
        int free;   // with both hands on a weapon, the arm that isn't the one holding it

        internal bool Setup(VisEquipment vis, Animator animator)
        {
            worn = vis;
            spine = animator.GetBoneTransform(HumanBodyBones.Spine);
            neck = animator.GetBoneTransform(HumanBodyBones.Neck);
            for (int i = 0; i < 2; i++)
            {
                collar[i] = animator.GetBoneTransform(i == 0 ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder);
                upper[i] = animator.GetBoneTransform(i == 0 ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
                lower[i] = animator.GetBoneTransform(i == 0 ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
                hand[i] = animator.GetBoneTransform(i == 0 ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                if (!collar[i] || !upper[i] || !lower[i] || !hand[i]) return false;
            }
            return spine && neck;
        }

        void LateUpdate()
        {
            if (!worn.m_bodyModel.isVisible) return;

            int inHand = inRight(worn), inOff = inLeft(worn);
            if (inHand != rightItem || inOff != leftItem)
            {
                rightItem = inHand;
                leftItem = inOff;
                gripping = TwoHanded(rightItem) || TwoHanded(leftItem);
                free = TwoHanded(leftItem) ? 1 : 0;   // bows sit in the left hand
            }

            // still as we left it: the animation has not written a new pose
            if (upper[0].localRotation.Equals(wrote[0]) && upper[1].localRotation.Equals(wrote[1])
                && lower[0].localRotation.Equals(wrote[2]) && lower[1].localRotation.Equals(wrote[3])
                && upper[0].localPosition.Equals(Stance.Joint[0]) && upper[1].localPosition.Equals(Stance.Joint[1])) return;
            var right = (upper[1].position - upper[0].position).normalized;
            var up = Vector3.ProjectOnPlane(neck.position - spine.position, right).normalized;
            Settle(collar, upper, lower, hand, right, up, gripping ? free : -1);
            wrote[0] = upper[0].localRotation;
            wrote[1] = upper[1].localRotation;
            wrote[2] = lower[0].localRotation;
            wrote[3] = lower[1].localRotation;
        }

        // back on his body: his joints
        void OnDisable()
        {
            for (int i = 0; i < 2; i++)
                if (upper[i]) upper[i].localPosition = Stance.His[i];
        }

        static bool TwoHanded(int item)
        {
            var prefab = item != 0 && ObjectDB.instance ? ObjectDB.instance.GetItemPrefab(item) : null;
            var drop = prefab ? prefab.GetComponent<ItemDrop>() : null;
            if (!drop) return false;
            var type = drop.m_itemData.m_shared.m_itemType;
            return type == ItemDrop.ItemData.ItemType.TwoHandedWeapon || type == ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft
                || type == ItemDrop.ItemData.ItemType.Bow;
        }

        // how far an arm hangs: fades out as the elbow rises to shoulder height
        static float Hanging(Transform upper, Transform lower, Vector3 up) =>
            Mathf.Clamp01(-Vector3.Dot((lower.position - upper.position).normalized, up));

        // Both arms, left then right. right and up are the upper body's own, so this holds while bent or rolling.
        // free: with both hands on a weapon, the arm that isn't the one holding it; -1 otherwise.
        internal static void Settle(Transform[] collar, Transform[] upper, Transform[] lower, Transform[] hand,
            Vector3 right, Vector3 up, int free)
        {
            var forward = Vector3.Cross(right, up);
            Vector3 left = default, other = default;   // from each of her shoulder joints to where his would be
            for (int i = 0; i < 2; i++)
            {
                float side = i == 0 ? -1f : 1f;
                upper[i].localPosition = Stance.Joint[i];
                var his = (upper[i].position - collar[i].position - collar[i].TransformVector(Stance.Sunk[i])) / Stance.Collar;
                float hanging = Hanging(upper[i], lower[i], up);

                // the shoulder drops its shrug and settles; the arm keeps pointing where it did
                var kept = upper[i].rotation;
                collar[i].localRotation = Quaternion.Slerp(collar[i].localRotation, Stance.Rest[i], hanging);
                collar[i].rotation = Quaternion.AngleAxis(-side * Down * hanging, forward) * collar[i].rotation;
                upper[i].rotation = kept;
                if (i == 0) left = collar[i].position + his - upper[i].position;
                else other = collar[i].position + his - upper[i].position;
            }
            if (free >= 0) Reach(upper[free], lower[free], hand[free], free == 0 ? left - other : other - left);
        }

        // the hands moved on each other by as much as the joints differ from his: the free arm reaches that much
        // further, bending the elbow to the new length and then turning from the shoulder
        static void Reach(Transform upper, Transform lower, Transform hand, Vector3 apart)
        {
            Vector3 shoulder = upper.position, elbow = lower.position;
            var target = hand.position + apart;
            var facing = hand.rotation;

            float over = (elbow - shoulder).magnitude, under = (hand.position - elbow).magnitude;
            float reach = Mathf.Clamp((target - shoulder).magnitude, Mathf.Abs(over - under) + .001f, over + under - .001f);
            float bent = Mathf.Acos(Mathf.Clamp((over * over + under * under - reach * reach) / (2f * over * under), -1f, 1f)) * Mathf.Rad2Deg;
            var a = shoulder - elbow;
            var b = hand.position - elbow;
            lower.rotation = Quaternion.AngleAxis(bent - Vector3.Angle(a, b), Vector3.Cross(a, b).normalized) * lower.rotation;
            upper.rotation = Quaternion.FromToRotation(hand.position - shoulder, target - shoulder) * upper.rotation;
            hand.rotation = facing;
        }
    }
}
