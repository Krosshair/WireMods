using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace WiresShadows
{
    internal static partial class Instancing
    {
        private static readonly AccessTools.FieldRef<MineRock5, MeshRenderer> OreRenderer =
            AccessTools.FieldRefAccess<MineRock5, MeshRenderer>("m_meshRenderer");
        private static readonly AccessTools.FieldRef<MineRock5, MeshFilter> OreFilter =
            AccessTools.FieldRefAccess<MineRock5, MeshFilter>("m_meshFilter");

        private static MeshRenderer OreCombinedRenderer(MineRock5 ore) => OreRenderer(ore);

        private static void ReleaseMutableWorld(Component root)
        {
            if (!s_active || root == null) return;
            if (root.GetComponent<ZNetView>() is ZNetView view &&
                s_still.TryGetValue(view, out Owned old))
            {
                Release(old);
                s_still.Remove(view);
            }
        }

        // Ore visibility is changed in two engine entry points. Snapshot
        // only actual renderer activation; no polling and no changes to
        // gameplay, health or the original visibility logic.
        private struct OreVisual
        {
            internal MeshRenderer R;
            internal bool Active, Enabled;
        }

        private sealed class OreVisualSnapshot
        {
            internal readonly List<OreVisual> Before = new List<OreVisual>(32);
            internal readonly List<MeshRenderer> Renderers = new List<MeshRenderer>(32);
        }

        private static readonly Stack<OreVisualSnapshot> s_oreSnapshots = new Stack<OreVisualSnapshot>();

        [HarmonyPatch(typeof(MineRock), "UpdateVisability")]
        private static class OreVisibility
        {
            private static void Prefix(MineRock __instance, out OreVisualSnapshot __state)
            {
                __state = null;
                if (!s_active || __instance == null) return;
                var state = s_oreSnapshots.Count != 0 ? s_oreSnapshots.Pop() : new OreVisualSnapshot();
                __instance.GetComponentsInChildren(true, state.Renderers);
                foreach (MeshRenderer r in state.Renderers)
                    if (r != null) state.Before.Add(new OreVisual { R = r, Active = r.gameObject.activeInHierarchy, Enabled = r.enabled });
                state.Renderers.Clear();
                __state = state;
            }
            private static void Postfix(MineRock __instance, OreVisualSnapshot __state)
            {
                if (__state == null) return;
                bool changed = false;
                foreach (OreVisual before in __state.Before)
                    if (before.R == null || before.Active != before.R.gameObject.activeInHierarchy ||
                        before.Enabled != before.R.enabled) { changed = true; break; }
                __state.Before.Clear();
                s_oreSnapshots.Push(__state);
                if (changed) { ReleaseMutableWorld(__instance); Changed(__instance); ShadowCache.PartsSwapped(__instance); Sky.Changed(__instance); }
            }
        }

        [HarmonyPatch(typeof(MineRock), "RPC_Hide")]
        private static class OreHide
        {
            private static void Postfix(MineRock __instance)
            {
                Sky.Changed(__instance);
                if (!s_active) return;
                ReleaseMutableWorld(__instance);
                Changed(__instance);
            }
        }

        [HarmonyPatch(typeof(MineRock5), "UpdateMesh")]
        private static class OreRebuild
        {
            private static void Prefix(MineRock5 __instance)
            {
                if (!s_active) return;
                ReleaseMutableWorld(__instance);
                MeshFilter f = OreFilter(__instance);
                if (f != null) ForgetMesh(f.sharedMesh);
            }

            private static void Postfix(MineRock5 __instance)
            {
                Sky.Remade(__instance);
                if (s_active) Changed(__instance);
            }
        }

        // Forget the generated Mesh key on object teardown. The canonical
        // byte-identical geometry may still serve other live deposits.
        private static void ForgetGeneratedOre(ZNetView nv)
        {
            if (nv == null || !nv.TryGetComponent<MineRock5>(out var ore)) return;
            MeshFilter f = OreFilter(ore);
            if (f != null) ForgetMesh(f.sharedMesh);
        }
    }
}
