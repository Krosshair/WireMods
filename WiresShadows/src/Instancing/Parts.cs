using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // An object's models and LOD groups, inactive ones too. The bounced light (Sky.cs) and the
    // batches both take over what appears in the same frame: whichever comes first walks the object
    // and leaves the list for the other. Nothing of an object is kept past the frame.
    // Which LOD each model is in is worked out once per type and kept: Unity hands the LODs out as
    // new arrays every time, and an object has all its worn and broken looks in it as well.
    internal static class Parts
    {
        // One type's models, in the order Unity lists them, and where each is in the LODs.
        internal sealed class Recipe
        {
            internal int[] Meshes; // their ids: holding the models themselves would keep them loaded
            internal (int group, int mask)[][] In; // null: in no LOD
            internal int[] Lods, Simplest;         // per group: how many, and the farthest that is still a model
            internal LODFadeMode[] Fade;
            internal bool[] CrossFades;
            internal bool?[] Far;                  // for the cached shadows, each filled when they first ask (OnePass.cs)
            internal bool Rug, Wall;
            internal object[] Joined;              // the batches each model last went into (Instancing.Join)
            internal object[] Sizes;               // per group: its LOD distances (Instancing.LodType) at this scale
            internal Vector3[] Scales;
        }

        private static readonly Dictionary<GameObject, (MeshRenderer[] models, LODGroup[] groups)> Left =
            new Dictionary<GameObject, (MeshRenderer[], LODGroup[])>();
        private static int s_frame;

        internal static void Of(GameObject go, List<MeshRenderer> models, List<LODGroup> groups)
        {
            if (Time.frameCount != s_frame)
            {
                Left.Clear();
                s_frame = Time.frameCount;
            }
            if (Left.TryGetValue(go, out var had))
            {
                Left.Remove(go);
                models.Clear();
                groups.Clear();
                foreach (MeshRenderer r in had.models) if (r != null) models.Add(r);
                foreach (LODGroup g in had.groups) if (g != null) groups.Add(g);
                return;
            }
            go.GetComponentsInChildren(true, models);
            go.GetComponentsInChildren(true, groups);
            // only worth keeping when there is a second reader
            if (Sky.Running && Instancing.Active) Left[go] = (models.ToArray(), groups.ToArray());
        }

        // whole: every model of the object, or only those of a machine's still housing
        private static readonly Dictionary<(int type, bool whole), Recipe> Known = new Dictionary<(int, bool), Recipe>();

        internal static void Forget() => Known.Clear();

        // type 0: nothing to go by (the main menu's scenery), read as it is
        internal static Recipe LodsOf(int type, bool whole, List<MeshRenderer> models, List<LODGroup> groups)
        {
            if (type == 0) return Read(models, groups);
            if (Known.TryGetValue((type, whole), out Recipe known) && Fits(known, models, groups)) return known;
            Recipe now = Read(models, groups);
            Known[(type, whole)] = now;
            return now;
        }

        // The copies in ruins and dungeons, or another mod, can differ from the one it was read from.
        private static bool Fits(Recipe known, List<MeshRenderer> models, List<LODGroup> groups)
        {
            if (known.Meshes.Length != models.Count || known.Lods.Length != groups.Count) return false;
            for (int g = 0; g < groups.Count; g++)
                if (groups[g].lodCount != known.Lods[g] || groups[g].fadeMode != known.Fade[g] ||
                    groups[g].animateCrossFading != known.CrossFades[g]) return false;
            return true;
        }

        // the same model in the same place of the list (one can be swapped while playing)
        internal static bool Same(Recipe recipe, int at, Mesh mesh) => recipe.Meshes[at] == Id(mesh);
        private static int Id(Mesh mesh) => mesh != null ? mesh.GetInstanceID() : 0;

        // a big ore vein makes its own model and changes its LODs as it's mined: always read as it is
        internal static int TypeOf(ZNetView view) =>
            view == null || view.GetZDO() == null || view.TryGetComponent<MineRock5>(out _) ? 0 : view.GetZDO().GetPrefab();

        private static readonly Dictionary<Renderer, int> s_at = new Dictionary<Renderer, int>();

        internal static Recipe Read(List<MeshRenderer> models, List<LODGroup> groups)
        {
            var recipe = new Recipe
            {
                Meshes = new int[models.Count], In = new (int, int)[models.Count][],
                Lods = new int[groups.Count], Simplest = new int[groups.Count],
                Fade = new LODFadeMode[groups.Count], CrossFades = new bool[groups.Count],
            };
            s_at.Clear();
            for (int i = 0; i < models.Count; i++)
            {
                s_at[models[i]] = i;
                recipe.Meshes[i] = Id(models[i].TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null);
            }
            for (int g = 0; g < groups.Count; g++)
            {
                LOD[] lods = groups[g].GetLODs();
                recipe.Lods[g] = lods.Length;
                recipe.Fade[g] = groups[g].fadeMode;
                recipe.CrossFades[g] = groups[g].animateCrossFading;
                int simplest = lods.Length - 1;
                while (simplest > 0 && !Model(lods[simplest])) simplest--;
                recipe.Simplest[g] = simplest;
                for (int k = 0; k < lods.Length && k < 32; k++)
                    foreach (Renderer r in lods[k].renderers)
                    {
                        if (r == null || !s_at.TryGetValue(r, out int at)) continue;
                        (int group, int mask)[] had = recipe.In[at];
                        if (had == null) recipe.In[at] = new[] { (g, 1 << k) };
                        else if (had[had.Length - 1].group == g) had[had.Length - 1].mask |= 1 << k;
                        else
                        {
                            System.Array.Resize(ref had, had.Length + 1);
                            had[had.Length - 1] = (g, 1 << k);
                            recipe.In[at] = had;
                        }
                    }
            }
            s_at.Clear();
            return recipe;
        }

        // not a flat picture of the thing, as trees have for their farthest level
        private static bool Model(LOD lod)
        {
            foreach (Renderer r in lod.renderers)
            {
                if (!r || !r.TryGetComponent(out MeshFilter filter) || !filter.sharedMesh) continue;
                Material m = r.sharedMaterial;
                if (m && m.shader && Reflections.Util.NameOf(m.shader).Contains("Billboard")) continue;
                long indices = 0;
                for (int s = 0; s < filter.sharedMesh.subMeshCount; s++) indices += filter.sharedMesh.GetIndexCount(s);
                if (indices > 36) return true; // more than 12 triangles
            }
            return false;
        }
    }
}
