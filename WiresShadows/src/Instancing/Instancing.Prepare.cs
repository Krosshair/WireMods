using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // The models of everything Valheim can place or grow, into the shared ones while the world still
    // loads. Otherwise each is read back the first time something with it appears, and that thing waits
    // for it. About 2,000 models, 30 MB (measured on Valheim's prefabs): they stay until the world is left.
    internal static partial class Instancing
    {
        private static ZNetScene s_preparedFor;

        // Which of its materials have no holes (Solid), before any batch is made of them.
        private static void SolidOf(ZNetScene scene)
        {
            Solid.Forget();
            var models = new List<MeshRenderer>();
            var materials = new List<Material>();
            foreach (GameObject prefab in scene.m_prefabs)
            {
                if (prefab == null) continue;
                prefab.GetComponentsInChildren(true, models);
                foreach (MeshRenderer r in models)
                {
                    r.GetSharedMaterials(materials);
                    foreach (Material m in materials) Solid.Ask(m);
                }
            }
            Solid.Answer(CullCompute);
        }

        private static void Prepare()
        {
            ZNetScene scene = s_preparedFor = ZNetScene.instance;
            if (scene == null) return;
            SolidOf(scene);
            // Only into video memory that's free. The shared models grow by doubling, so twice their size.
            long room = VideoMemory.Query(out long budget, out long usage) ? (budget - usage) / 2 : long.MaxValue;
            var models = new List<MeshRenderer>();
            var materials = new List<Material>();
            foreach (GameObject prefab in scene.m_prefabs)
            {
                if (prefab == null || prefab.TryGetComponent<Character>(out _)) continue;
                prefab.GetComponentsInChildren(true, models);
                foreach (MeshRenderer r in models)
                {
                    Mesh mesh = r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                    if (mesh == null || s_spots.ContainsKey(mesh) || mesh.vertexBufferCount != 1) continue;
                    r.GetSharedMaterials(materials);
                    if (materials.Count == 0 || materials.Count > mesh.subMeshCount || materials.Exists(m => BatchShader(m) == null)) continue;
                    long bytes = (long)mesh.vertexCount * mesh.GetVertexBufferStride(0);
                    for (int k = 0; k < mesh.subMeshCount; k++)
                        bytes += (long)mesh.GetIndexCount(k) * (mesh.indexFormat == UnityEngine.Rendering.IndexFormat.UInt16 ? 2 : 4);
                    if (bytes > room) return;
                    room -= bytes;
                    SpotOf(mesh);
                }
            }
        }
    }
}
