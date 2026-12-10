using System.Collections.Generic;
using UnityEngine;

namespace ValheimWirePatches
{
    // Most of Valheim is drawn a little above or below the flat surface things are placed on: bumps on
    // the ground, stones standing proud, planks sitting lower. A rug is moved to the top of what's
    // actually drawn under it.
    internal sealed class RugBumps : MonoBehaviour
    {
        // The furthest the two are apart: the ground's bumps (the terrain material's _Displacement).
        // Floor pieces are all within it.
        private const float Reach = 0.05f;
        // how far Valheim's piece shader ripples a surface up, for each unit of _RippleDistance
        private const float Ripple = 0.4f;

        private static int s_layers;
        private static readonly RaycastHit[] s_hits = new RaycastHit[16];
        private static readonly List<MeshRenderer> s_renderers = new List<MeshRenderer>();
        // Wire's Shadows draws pieces from where it last saw them, so it's told when a rug moves
        private static readonly System.Action<Component> s_moved = FindShadows();

        private Transform[] _parts;
        private Vector3[] _flat;
        private Vector3 _at;

        private void Awake()
        {
            // it's added to the prefab, which isn't in the world
            if (!gameObject.scene.IsValid()) return;

            var parts = new List<Transform>();
            foreach (MeshRenderer r in GetComponentsInChildren<MeshRenderer>(true))
            {
                Material m = r.sharedMaterial;
                if (r.transform != transform && m != null && m.shader != null &&
                    (m.shader.name == "Custom/Rug" || m.shader.name == "Custom/Creature"))
                    parts.Add(r.transform);
            }
            _parts = parts.ToArray();
            _flat = new Vector3[_parts.Length];
            for (int i = 0; i < _parts.Length; i++) _flat[i] = _parts[i].localPosition;
        }

        private void LateUpdate()
        {
            // The build preview has no ZDO and is moved around: it settles whenever it moves.
            ZNetView view = GetComponent<ZNetView>();
            if (view == null || view.GetZDO() == null)
            {
                if (transform.position != _at) Settle();
                return;
            }
            // A placed rug settles once, when the floor around it has loaded.
            if (ZNetScene.instance == null || !ZNetScene.instance.IsAreaReady(transform.position)) return;
            Settle();
            s_moved?.Invoke(this);
            enabled = false;
        }

        private void Settle()
        {
            _at = transform.position;
            Vector3 up = transform.TransformDirection(Vector3.up) * (Plugin.RugsOnFloor.Value ? Offset(_at) : 0f);
            for (int i = 0; i < _parts.Length; i++)
                if (_parts[i] != null)
                    _parts[i].localPosition = _flat[i] + _parts[i].parent.InverseTransformVector(up);
        }

        // how far above (or below) the placing point the surface under it is drawn
        private static float Offset(Vector3 at)
        {
            if (s_layers == 0) s_layers = LayerMask.GetMask("Default", "static_solid", "terrain", "piece", "piece_nonsolid");
            int count = Physics.RaycastNonAlloc(at + Vector3.up * Reach, Vector3.down, s_hits, Reach * 2f, s_layers, QueryTriggerInteraction.Ignore);

            float best = float.MinValue;
            for (int i = 0; i < count; i++)
            {
                Collider hit = s_hits[i].collider;
                if (hit.GetComponentInParent<RugBumps>() != null) continue;
                float surface = s_hits[i].point.y;
                float drawn;
                if (hit.GetComponent<Heightmap>() != null)
                    drawn = Shader.IsKeywordEnabled("TESSELATION_ON") ? surface + Reach : surface;
                else
                {
                    Piece piece = hit.GetComponentInParent<Piece>();
                    if (piece == null) continue;
                    drawn = Top(piece);
                    // not a flat top (stairs, furniture)
                    if (Mathf.Abs(drawn - surface) > Reach) continue;
                }
                best = Mathf.Max(best, drawn);
            }
            return best == float.MinValue ? 0f : Mathf.Clamp(best - at.y, -Reach, Reach);
        }

        // the highest a piece is drawn
        private static float Top(Piece piece)
        {
            float top = float.MinValue;
            piece.GetComponentsInChildren(s_renderers);
            foreach (MeshRenderer r in s_renderers)
            {
                if (!r.enabled) continue;
                Material m = r.sharedMaterial;
                float ripple = m != null && m.HasProperty("_RippleDistance") ? m.GetFloat("_RippleDistance") * Ripple : 0f;
                top = Mathf.Max(top, r.bounds.max.y + ripple);
            }
            s_renderers.Clear();
            return top;
        }

        private static System.Action<Component> FindShadows()
        {
            var changed = HarmonyLib.AccessTools.TypeByName("WiresShadows.Instancing")?
                .GetMethod("Changed", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            return changed == null ? null :
                (System.Action<Component>)System.Delegate.CreateDelegate(typeof(System.Action<Component>), changed);
        }
    }
}
