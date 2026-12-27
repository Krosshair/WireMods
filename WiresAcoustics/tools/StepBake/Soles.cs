using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// How high each foot's lowest point is: the mesh itself, as posed now, in the animator's space.
public class Soles
{
    private readonly Transform m_body;
    private readonly Transform[] m_feet;
    private readonly float[] m_rest;
    private readonly List<(SkinnedMeshRenderer r, int[][] verts)> m_parts = new List<(SkinnedMeshRenderer, int[][])>();
    private readonly Mesh m_mesh = new Mesh();

    public Soles(GameObject go, Animator anim, Transform[] feet)
    {
        m_body = anim.transform;
        m_feet = feet;
        foreach (var r in go.GetComponentsInChildren<SkinnedMeshRenderer>(false))
        {
            if (r.sharedMesh == null) continue;
            var weights = r.sharedMesh.boneWeights;
            var bones = r.bones;
            var verts = feet.Select(foot => foot == null ? new int[0] : Enumerable.Range(0, weights.Length)
                .Where(i => weights[i].boneIndex0 < bones.Length && bones[weights[i].boneIndex0] != null && bones[weights[i].boneIndex0].IsChildOf(foot))
                .ToArray()).ToArray();
            if (verts.Any(v => v.Length > 0)) m_parts.Add((r, verts));
        }
        // a foot without a mesh of its own goes by its bone, from where that stands at rest
        m_rest = feet.Select(f => f == null ? 0f : m_body.InverseTransformPoint(f.position).y).ToArray();
    }

    public float[] Now()
    {
        var low = Enumerable.Repeat(float.MaxValue, m_feet.Length).ToArray();
        foreach (var (r, verts) in m_parts)
        {
            r.BakeMesh(m_mesh, true);
            var v = m_mesh.vertices;
            var to = m_body.worldToLocalMatrix * r.transform.localToWorldMatrix;
            for (int f = 0; f < verts.Length; f++)
                foreach (int i in verts[f])
                    low[f] = Mathf.Min(low[f], to.MultiplyPoint3x4(v[i]).y);
        }
        for (int f = 0; f < low.Length; f++)
            if (low[f] == float.MaxValue)
                low[f] = m_feet[f] == null ? 0f : m_body.InverseTransformPoint(m_feet[f].position).y - m_rest[f];
        return low;
    }
}
