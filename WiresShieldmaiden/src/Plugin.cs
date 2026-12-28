using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace WiresShieldmaiden
{
    // The body, the armour and the stance are set up when a character appears, and the armour is all fitted
    // while the game is loading. Only the arms (Arms.cs) do anything afterwards.
    [BepInPlugin("wire.valheim.shieldmaiden", "Wire's Shieldmaiden", "1.0.1")]
    public class Plugin : BaseUnityPlugin
    {
        static ConfigEntry<bool> on;
        static ObjectDB fittedFor;
        static bool? femaleHack;   // the game's own, as it came
        static readonly MethodInfo holding = AccessTools.Method(typeof(Humanoid), "SetupAnimationState");

        void Awake()
        {
            on = Config.Bind("General", "Enabled", true,
                "The reshaped female body, its armor fit and its posture. Changes apply at once, also while playing.");
            on.SettingChanged += (_, __) => Toggle();
            using (var data = Assembly.GetExecutingAssembly().GetManifestResourceStream("body.bin")) Fit.Load(data);
            Harmony.CreateAndPatchAll(typeof(Plugin));
        }

        // every player (and the character select preview) gets the new body as its female model
        [HarmonyPostfix, HarmonyPatch(typeof(VisEquipment), "Awake")]
        static void UseBody(VisEquipment __instance)
        {
            var models = __instance.m_models;
            if (!on.Value || models == null || models.Length < 2 || !models[1].m_mesh) return;
            var body = Fit.Body(models[1].m_mesh);
            if (!body) return;
            models[1].m_mesh = body;

            // once for each item list (main menu, then the world), so putting something on costs nothing later
            var items = ObjectDB.instance;
            if (!items || items == fittedFor || items.m_items.Count == 0) return;
            fittedFor = items;
            foreach (var item in items.m_items)
            {
                var skin = item ? item.transform.Find("attach_skin") : null;
                if (!skin) continue;
                foreach (var renderer in skin.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    Fit.Armour(renderer.sharedMesh);
            }
        }

        // switched while playing: every character around changes over, with what they wear
        static void Toggle()
        {
            foreach (var vis in FindObjectsByType<VisEquipment>(FindObjectsSortMode.None))
            {
                var models = vis.m_models;
                if (models == null || models.Length < 2 || !models[1].m_mesh) continue;
                var was = models[1].m_mesh;
                if (on.Value) UseBody(vis);
                else if (Fit.IsFemale(was)) models[1].m_mesh = Fit.GameBody;
                if (vis.m_bodyModel && vis.m_bodyModel.sharedMesh == was) vis.m_bodyModel.sharedMesh = models[1].m_mesh;
                Switched(vis, vis.GetModelIndex());
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(VisEquipment), "Start")]
        static void Spawned(VisEquipment __instance, ZNetView ___m_nview, int ___m_modelIndex)
        {
            var zdo = ___m_nview ? ___m_nview.GetZDO() : null;
            Pose(__instance, zdo != null ? zdo.GetInt(ZDOVars.s_modelIndex) : ___m_modelIndex);
        }

        // character creation can switch body, also while something is worn
        [HarmonyPostfix, HarmonyPatch(typeof(VisEquipment), "SetModel")]
        static void Switched(VisEquipment __instance, int ___m_modelIndex)
        {
            Pose(__instance, ___m_modelIndex);
            var body = __instance.m_bodyModel;
            if (!body || __instance.m_models.Length < 2) return;
            bool female = ___m_modelIndex == 1 && Fit.IsFemale(__instance.m_models[1].m_mesh);
            foreach (var renderer in body.transform.parent.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (renderer != body && renderer.rootBone == body.rootBone)
                    renderer.sharedMesh = female ? Fit.Armour(renderer.sharedMesh) : Fit.Original(renderer.sharedMesh);
        }

        static void Pose(VisEquipment vis, int model)
        {
            if (!vis.m_isPlayer || vis.m_isArmorStand || vis.m_models.Length < 2) return;
            var animator = vis.GetComponentInChildren<Animator>();
            if (!animator || !animator.avatar) return;
            bool female = model == 1 && Fit.IsFemale(vis.m_models[1].m_mesh);

            // the game pulls a female's collarbones about 3.5 cm in on each side every frame. Her skeleton has her
            // shoulders where they belong, so that stays off for her.
            var events = animator.GetComponent<CharacterAnimEvent>();
            if (events)
            {
                femaleHack = femaleHack ?? events.m_femaleHack;
                events.m_femaleHack = !female && femaleHack.Value;
                if (female)   // back where the skeleton has them
                {
                    Place(events.m_leftShoulder, -events.m_maleOffset);
                    Place(events.m_rightShoulder, events.m_maleOffset);
                }
            }

            var avatar = female ? Stance.Female(animator) : Stance.Male;
            if (avatar && animator.avatar != avatar)
            {
                animator.avatar = avatar;
                // a changed avatar starts from empty hands, so say again what they hold
                var humanoid = vis.GetComponent<Humanoid>();
                if (humanoid) holding.Invoke(humanoid, null);
            }

            var arms = vis.GetComponent<Arms>();
            if (female && !arms)
            {
                arms = vis.gameObject.AddComponent<Arms>();
                if (!arms.Setup(vis, animator)) Destroy(arms);
            }
            else if (arms) arms.enabled = female;
        }

        static void Place(Transform shoulder, float x)
        {
            var at = shoulder.localPosition;
            at.x = x;
            shoulder.localPosition = at;
        }

        // skinned armour passes through here after it gets the body's bones and before its cloth is built
        [HarmonyPrefix, HarmonyPatch(typeof(VisEquipment), "SetupCloth")]
        static void FitArmour(VisEquipment __instance, GameObject item)
        {
            if (!__instance.m_bodyModel || !Fit.IsFemale(__instance.m_bodyModel.sharedMesh)) return;
            foreach (var renderer in item.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                renderer.sharedMesh = Fit.Armour(renderer.sharedMesh);
        }
    }
}
