using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ValheimWirePatches
{
    // Opening the build menu and switching in it spend most of their time on work that isn't needed.
    internal static class BuildMenu
    {
        // Valheim switches the whole menu off to close it, and switching its hundreds of buttons back
        // on is most of what opening it costs. It stays switched on instead, on a canvas of its own
        // that isn't drawn, with everything in it that runs each frame stopped.
        private static GameObject s_menu;
        private static Canvas s_canvas;
        private static GraphicRaycaster s_raycaster;
        private static bool s_hidden;
        private static readonly List<MonoBehaviour> Stopped = new List<MonoBehaviour>();
        private static readonly Dictionary<Type, bool> Ticking = new Dictionary<Type, bool>();

        private static readonly AccessTools.FieldRef<BuildUi, BuildUiPieceButton> HoveredPiece =
            AccessTools.FieldRefAccess<BuildUi, BuildUiPieceButton>("m_currentHoveredPieceButton");
        private static readonly AccessTools.FieldRef<BuildUi, BuildUiTagButton> HoveredTag =
            AccessTools.FieldRefAccess<BuildUi, BuildUiTagButton>("m_currentHoveredTagButton");

        // What "is the menu switched on" means to Valheim: open
        private static bool IsOpen(GameObject go) => go.activeSelf && !(s_hidden && go == s_menu);

        // Stands in for the SetActive that opens and closes the menu
        private static void SetOpen(GameObject go, bool open)
        {
            if (go != s_menu || !Plugin.BuildMenuLag.Value) go.SetActive(open);
            else if (open) Show();
            else Hide();
        }

        private static void Hide()
        {
            if (s_hidden || !s_menu.activeSelf) return;
            s_hidden = true;

            // Nothing in it may stay selected, or Enter and the controller's A would still press it
            EventSystem events = EventSystem.current;
            if (events != null && !events.alreadySelecting)
            {
                GameObject selected = events.currentSelectedGameObject;
                if (selected != null && selected.transform.IsChildOf(s_menu.transform)) events.SetSelectedGameObject(null);
            }
            BuildUi menu = s_menu.GetComponent<BuildUi>();
            HoveredPiece(menu) = null;
            HoveredTag(menu) = null;

            foreach (MonoBehaviour part in s_menu.GetComponentsInChildren<MonoBehaviour>())
            {
                // Input hints update when switched on: stopped too, so that they do on the next opening
                if (part == null || !part.enabled || part is BuildUi || !(part is UIInputHint || Ticks(part.GetType()))) continue;
                part.enabled = false;
                Stopped.Add(part);
            }
            s_canvas.enabled = false;
            s_raycaster.enabled = false;
        }

        private static void Wake()
        {
            foreach (MonoBehaviour part in Stopped)
                if (part != null) part.enabled = true;
            Stopped.Clear();
        }

        private static void Show()
        {
            if (!s_menu.activeSelf) s_menu.SetActive(true);
            if (!s_hidden) return;
            s_hidden = false;
            Wake();
            s_canvas.enabled = true;
            s_raycaster.enabled = true;

            // Other mods' parts on the menu itself act when it's switched on, an opening animation say.
            // They're told it has been.
            foreach (MonoBehaviour part in s_menu.GetComponents<MonoBehaviour>())
            {
                if (!part.enabled || part is BuildUi || part is TabHandler || part is BaseRaycaster) continue;
                part.enabled = false;
                part.enabled = true;
            }
        }

        private static bool Ticks(Type type)
        {
            if (Ticking.TryGetValue(type, out bool ticks)) return ticks;
            const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type t = type; t != null && t != typeof(MonoBehaviour) && !ticks; t = t.BaseType)
                ticks = t.GetMethod("Update", Own) != null || t.GetMethod("LateUpdate", Own) != null || t.GetMethod("FixedUpdate", Own) != null;
            Ticking[type] = ticks;
            return ticks;
        }

        internal static void SettingChanged()
        {
            if (Plugin.BuildMenuLag.Value || !s_hidden || s_menu == null) return;
            Show();
            s_menu.SetActive(false);
        }

        [HarmonyPatch(typeof(BuildUi), "Awake")]
        private static class OwnCanvas
        {
            private static void Postfix(BuildUi __instance)
            {
                s_menu = null;
                s_hidden = false;
                Stopped.Clear();
                if (!Plugin.BuildMenuLag.Value) return;

                GameObject go = __instance.gameObject;
                Transform above = go.transform.parent;
                Canvas parent = above != null ? above.GetComponentInParent<Canvas>() : null;
                if (parent == null) return;
                s_canvas = go.GetComponent<Canvas>();
                if (s_canvas == null) s_canvas = go.AddComponent<Canvas>();
                s_canvas.additionalShaderChannels = parent.additionalShaderChannels;
                s_raycaster = go.GetComponent<GraphicRaycaster>();
                if (s_raycaster == null) s_raycaster = go.AddComponent<GraphicRaycaster>();
                GraphicRaycaster outer = parent.GetComponent<GraphicRaycaster>();
                if (outer != null)
                {
                    s_raycaster.ignoreReversedGraphics = outer.ignoreReversedGraphics;
                    s_raycaster.blockingObjects = outer.blockingObjects;
                }
                s_menu = go;
            }
        }

        // Close and OpenBuildMenu hide and show instead of switching off and on
        [HarmonyPatch]
        private static class Opening
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(BuildUi), nameof(BuildUi.Close));
                yield return AccessTools.Method(typeof(BuildUi), nameof(BuildUi.OpenBuildMenu));
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
                => Swap(code, AccessTools.Method(typeof(GameObject), nameof(GameObject.SetActive)), nameof(SetOpen));
        }

        // Everything that asks whether the menu is switched on gets "no" while it's hidden
        [HarmonyPatch]
        private static class Asking
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Hud), nameof(Hud.TogglePieceSelection));
                yield return AccessTools.Method(typeof(Hud), nameof(Hud.IsPieceSelectionVisible));
                yield return AccessTools.Method(typeof(Hud), nameof(Hud.InBuildUi));
                yield return AccessTools.Method(typeof(Hud), "UpdateBuild");
                yield return AccessTools.PropertyGetter(typeof(BuildUi), nameof(BuildUi.SearchFieldFocused));
                yield return AccessTools.Method(typeof(BuildUi), "OnFavoriteTagsChanged");
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
                => Swap(code, AccessTools.PropertyGetter(typeof(GameObject), nameof(GameObject.activeSelf)), nameof(IsOpen));
        }

        private static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> code, MethodInfo from, string to)
        {
            MethodInfo instead = AccessTools.Method(typeof(BuildMenu), to);
            foreach (CodeInstruction line in code)
            {
                if (line.Calls(from))
                {
                    line.opcode = OpCodes.Call;
                    line.operand = instead;
                }
                yield return line;
            }
        }

        // OpenBuildMenu fills the menu in and sets its parts, so they're running again before it does
        [HarmonyPatch(typeof(BuildUi), nameof(BuildUi.OpenBuildMenu))]
        private static class Waking
        {
            private static void Prefix() => Wake();
        }

        [HarmonyPatch(typeof(BuildUi), "OnLayoutChanged")]
        private static class LayoutChanged
        {
            private static bool Prefix() => !s_hidden;
        }

        // Hidden buttons are still switched on, so arrow keys and the controller could step from
        // another menu onto them
        private static bool s_stepping;

        [HarmonyPatch(typeof(Selectable), nameof(Selectable.FindSelectable))]
        private static class Stepping
        {
            private static void Prefix() => s_stepping = true;
            private static void Finalizer() => s_stepping = false;
        }

        [HarmonyPatch(typeof(Selectable), nameof(Selectable.IsInteractable))]
        private static class Unreachable
        {
            private static void Postfix(Selectable __instance, ref bool __result)
            {
                if (s_stepping && s_hidden && __result && s_menu != null && __instance.transform.IsChildOf(s_menu.transform))
                    __result = false;
            }
        }

        // Buttons are taken back in the reverse of the order they were put away, so on every opening
        // each one changes to another piece and gets drawn again. Turning the list around keeps theirs.
        [HarmonyPatch(typeof(BuildUi), "UpdatePieceButtons")]
        private static class PieceOrder
        {
            private static void Prefix(List<BuildUiPieceButton> ___m_pieceButtons)
            {
                if (Plugin.BuildMenuLag.Value) ___m_pieceButtons.Reverse();
            }
        }

        [HarmonyPatch(typeof(BuildUi), "ReturnAllTagButtonsToPool")]
        private static class TagOrder
        {
            private static void Prefix(List<BuildUiTagButton> ___m_tagButtons)
            {
                if (Plugin.BuildMenuLag.Value) ___m_tagButtons.Reverse();
            }
        }

        // The words a button is searched by (piece and material names) are translated again every time.
        // Valheim's translation cache only holds 100 texts, so most of them miss it.
        [HarmonyPatch(typeof(BuildUiPieceButton), nameof(BuildUiPieceButton.RefreshSearchTerm))]
        private static class SearchTerms
        {
            private static readonly Dictionary<string, string> Terms = new Dictionary<string, string>();

            internal static void Forget() => Terms.Clear();

            private static bool Prefix(BuildUiPieceButton __instance)
            {
                if (!Plugin.BuildMenuLag.Value) return true;
                List<string> terms = __instance.LocalizedSearchTerms;
                terms.Clear();
                terms.Add(Term(__instance.Piece.m_name));
                foreach (Piece.Requirement requirement in __instance.Piece.m_resources)
                    terms.Add(Term(requirement.m_resItem.m_itemData.m_shared.m_name));
                return false;
            }

            private static string Term(string name)
            {
                if (!Terms.TryGetValue(name, out string term))
                    Terms[name] = term = Localization.instance.Localize(name).ToLowerInvariant().Replace(" ", "");
                return term;
            }
        }

        internal static void LanguageChanged() => SearchTerms.Forget();

        // Linking the buttons up for controller navigation forces the whole layout to be rebuilt on the
        // spot. With mouse and keyboard it waits until a controller is used.
        private static bool s_unlinked;

        [HarmonyPatch(typeof(BuildUi), "ConfigureButtonNavigation")]
        private static class Navigation
        {
            private static bool Prefix()
            {
                s_unlinked = Plugin.BuildMenuLag.Value && !ZInput.IsGamepadActive();
                return !s_unlinked;
            }
        }

        // Valheim doesn't run the menu's Update while it's switched off
        [HarmonyPatch(typeof(BuildUi), "Update")]
        private static class Running
        {
            private static readonly Action<BuildUi> Link =
                AccessTools.MethodDelegate<Action<BuildUi>>(AccessTools.Method(typeof(BuildUi), "ConfigureButtonNavigation"));

            private static bool Prefix() => !s_hidden;

            private static void Postfix(BuildUi __instance)
            {
                if (!s_hidden && s_unlinked && ZInput.IsGamepadActive()) Link(__instance);
            }
        }
    }
}
