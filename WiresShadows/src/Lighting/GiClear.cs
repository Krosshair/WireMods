using System.Collections.Generic;
using HarmonyLib;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Global illumination on see-through models: crystal, water, waterfalls, force fields. Unity draws
    // them after the light buffer is done, lit by Valheim's one ambient colour, so they stayed that
    // bright in a dark room. Each is handed GI's light where it is in place of that colour, read off
    // the probes when that light can have changed: one appears or moves, GI finishes working something in,
    // or Valheim takes its sky reflection anew.
    internal static class GiClear
    {
        private static readonly HashSet<Renderer> s_clear = new HashSet<Renderer>();
        private static readonly Dictionary<Renderer, LightProbeUsage> s_was = new Dictionary<Renderer, LightProbeUsage>();
        private static readonly Dictionary<Shader, bool> s_lit = new Dictionary<Shader, bool>();
        private static readonly List<Renderer> s_asked = new List<Renderer>();
        private static readonly List<Vector4> s_at = new List<Vector4>();
        private static readonly List<Material> s_materials = new List<Material>();
        private static MaterialPropertyBlock s_block;
        private static readonly GiPoints s_points = new GiPoints();
        private static bool s_on, s_due = true, s_working;
        // the ones that walk or fly, and where each was last lit
        private static readonly List<Renderer> s_moving = new List<Renderer>();
        private static readonly List<Vector3> s_litAt = new List<Vector3>();
        private const float Spacing = 1f; // metres between GI's closest probes
        private static readonly List<Renderer> s_gone = new List<Renderer>();

        internal static void Due() => s_due = true;

        // Whether to ask now. (What moves is followed as it moves: a probe's spacing is where its light changes.)
        internal static bool Wanted(bool giIdle)
        {
            if (giIdle && s_working) s_due = true;
            s_working = !giIdle;
            for (int i = s_moving.Count - 1; i >= 0; i--)
            {
                Renderer r = s_moving[i];
                if (!r) { s_moving.RemoveAt(i); s_litAt.RemoveAt(i); continue; }
                Vector3 at = r.transform.position;
                if ((at - s_litAt[i]).sqrMagnitude < Spacing * Spacing) continue;
                s_litAt[i] = at;
                s_due = true;
            }
            return s_due && s_points.Free;
        }

        // What is only spawned to be seen (shards, bursts, a frost shield) is known to nothing else.
        [HarmonyPatch(typeof(EffectList), nameof(EffectList.Create))]
        private static class EffectsAppear
        {
            private static void Postfix(GameObject[] __result)
            {
                if (!s_on || __result == null) return;
                foreach (GameObject go in __result)
                    if (go) TakeMoving(go);
            }
        }

        private static readonly int ShAr = UnityEngine.Shader.PropertyToID("unity_SHAr"), ShAg = UnityEngine.Shader.PropertyToID("unity_SHAg"),
            ShAb = UnityEngine.Shader.PropertyToID("unity_SHAb"), ShBr = UnityEngine.Shader.PropertyToID("unity_SHBr"),
            ShBg = UnityEngine.Shader.PropertyToID("unity_SHBg"), ShBb = UnityEngine.Shader.PropertyToID("unity_SHBb"),
            ShC = UnityEngine.Shader.PropertyToID("unity_SHC");

        // Those that are see-through all over: a solid part of one is lit by the light buffer, which
        // takes the ambient light off again as Valheim set it.
        internal static void Take(List<MeshRenderer> renderers)
        {
            foreach (MeshRenderer r in renderers) Take(r);
            s_materials.Clear();
        }

        // What walks, flies or bursts: ghosts, spectres, shards of crystal.
        internal static void TakeMoving(GameObject go)
        {
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                if (Take(r)) { s_moving.Add(r); s_litAt.Add(r.transform.position); }
            s_materials.Clear();
        }

        private static bool Take(Renderer r)
        {
            r.GetSharedMaterials(s_materials);
            bool clear = s_materials.Count > 0;
            foreach (Material m in s_materials)
                if (!m || !m.shader || m.renderQueue <= 2500 || !Lit(m.shader)) { clear = false; break; }
            if (!clear || !s_clear.Add(r)) return false;
            s_due = true;
            return true;
        }

        private static bool Lit(Shader shader)
        {
            if (!s_lit.TryGetValue(shader, out bool lit))
            {
                string name = shader.name;
                // (particle and smoke shaders are GiParticles': ours in their place read GI themselves, and
                // this would count it twice; the sheet of daylight at a dungeon's way out stays Valheim's)
                s_lit[shader] = lit = !name.StartsWith("Unlit/") && !name.StartsWith("Legacy Shaders/") && !name.StartsWith("Particles/Standard Unlit") &&
                    !name.StartsWith("Wire/") && !name.StartsWith("Particles/Standard Surface") && !name.StartsWith("Lux Lit Particles") && name != "Custom/LitParticles";
            }
            return lit;
        }

        internal static void Ask(Vector3 camera)
        {
            s_on = true;
            if (s_clear.Count == 0 || !s_points.Free) return;
            s_due = false;
            s_asked.Clear();
            s_at.Clear();
            s_clear.RemoveWhere(r => !r);
            // (effects come and go by the hundred: what was noted of the gone is dropped)
            foreach (Renderer r in s_was.Keys)
                if (!r) s_gone.Add(r);
            foreach (Renderer r in s_gone) s_was.Remove(r);
            s_gone.Clear();
            foreach (Renderer r in s_clear)
                if (r.enabled && r.gameObject.activeInHierarchy) { s_asked.Add(r); s_at.Add(r.bounds.center); }
            s_points.Ask(s_at, camera, Answer);
        }

        private static void Answer(NativeArray<Vector4> light)
        {
            if (!s_on) return;
            for (int i = 0; i < s_asked.Count && i < light.Length; i++)
                if (s_asked[i]) Give(s_asked[i], light[i]);
        }

        // (each time: Valheim writes these blocks anew when it tints a piece)
        internal static void Give(Renderer r, Vector4 light)
        {
            if (!s_was.ContainsKey(r)) { s_was[r] = r.lightProbeUsage; r.lightProbeUsage = LightProbeUsage.CustomProvided; }
            if (s_block == null) s_block = new MaterialPropertyBlock();
            r.GetPropertyBlock(s_block);
            s_block.SetVector(ShAr, new Vector4(0f, 0f, 0f, light.x));
            s_block.SetVector(ShAg, new Vector4(0f, 0f, 0f, light.y));
            s_block.SetVector(ShAb, new Vector4(0f, 0f, 0f, light.z));
            s_block.SetVector(ShBr, Vector4.zero);
            s_block.SetVector(ShBg, Vector4.zero);
            s_block.SetVector(ShBb, Vector4.zero);
            s_block.SetVector(ShC, Vector4.zero);
            r.SetPropertyBlock(s_block);
        }

        // Valheim's ambient light again
        internal static void GiveBack()
        {
            s_on = false;
            s_due = true;
            if (s_was.Count == 0) return;
            foreach (KeyValuePair<Renderer, LightProbeUsage> kv in s_was)
                if (kv.Key) kv.Key.lightProbeUsage = kv.Value;
            s_was.Clear();
        }

        internal static void Release()
        {
            GiveBack();
            s_clear.Clear();
            s_moving.Clear();
            s_litAt.Clear();
            s_asked.Clear();
            s_points.Release();
        }
    }
}
