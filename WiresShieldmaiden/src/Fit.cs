using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShieldmaiden
{
    // Builds the new female body from the game's own mesh, and reshapes skinned armour to sit on it.
    // body.bin holds only the changes: where each point moves, the extra points, the body triangles and where
    // each point sits on the textures.
    internal static class Fit
    {
        static int vanillaCount;
        static int[] corners, tris;    // for each added point, the three of the game's it sits between
        static float[] share;          // and how much of each
        static Vector3[] delta;
        static Vector2[] paint;

        static Mesh female;
        public static Mesh GameBody { get; private set; }    // the one the new body was made from
        static Vector3[] basePos;            // vanilla shape, extra points included
        static Matrix4x4[] bodyBinds;
        static float spread;

        static readonly Dictionary<Mesh, Mesh> fitted = new Dictionary<Mesh, Mesh>();
        static readonly Dictionary<Mesh, Mesh> originals = new Dictionary<Mesh, Mesh>();

        public static void Load(Stream stream)
        {
            var r = new BinaryReader(stream);
            vanillaCount = r.ReadInt32();
            int count = r.ReadInt32(), triCount = r.ReadInt32();
            corners = new int[(count - vanillaCount) * 3];
            for (int i = 0; i < corners.Length; i++) corners[i] = r.ReadUInt16();
            share = new float[corners.Length];
            for (int i = 0; i < share.Length; i++) share[i] = r.ReadSingle();
            delta = new Vector3[count];
            for (int i = 0; i < count; i++) delta[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            tris = new int[triCount * 3];
            for (int i = 0; i < tris.Length; i++) tris[i] = r.ReadUInt16();
            paint = new Vector2[count];
            for (int i = 0; i < count; i++) paint[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
        }

        public static bool IsFemale(Mesh mesh) => female != null && mesh == female;

        // null if this isn't the female body we know, so a changed game or another body mod is left alone
        public static Mesh Body(Mesh vanilla)
        {
            if (female != null) return vanilla == female || vanilla.vertexCount == vanillaCount ? female : null;
            if (!vanilla.isReadable || vanilla.vertexCount != vanillaCount || vanilla.subMeshCount != 2 || vanilla.GetIndexCount(0) != 1622 * 3)
                return null;

            int count = delta.Length;
            var pos = new Vector3[count];
            var normals = new Vector3[count];
            var tangents = new Vector4[count];
            var weights = new BoneWeight[count];
            var vp = vanilla.vertices;
            var vn = vanilla.normals;
            var vt = vanilla.tangents;
            var vw = vanilla.boneWeights;
            Array.Copy(vp, pos, vanillaCount);
            Array.Copy(vn, normals, vanillaCount);
            Array.Copy(vt, tangents, vanillaCount);
            Array.Copy(vw, weights, vanillaCount);
            for (int i = vanillaCount; i < count; i++)
            {
                int k = (i - vanillaCount) * 3, a = corners[k], b = corners[k + 1], c = corners[k + 2];
                float x = share[k], y = share[k + 1], z = share[k + 2];
                pos[i] = pos[a] * x + pos[b] * y + pos[c] * z;
                weights[i] = Blend(weights[a], x, weights[b], y, weights[c], z);
            }

            var moved = new Vector3[count];
            // A point that stays put stays exactly put: rounding dust is enough to swing the normals on the lips' tiny
            // triangles, which then look mispainted.
            for (int i = 0; i < count; i++) moved[i] = delta[i].sqrMagnitude > 1e-12f ? pos[i] + delta[i] : pos[i];   // 0.1 mm

            // An added point starts with the game's authored normal in between its corners'. Then every point
            // turns its normal by however much the surface around it turned, so the new shape is lit as it is.
            for (int i = vanillaCount; i < count; i++)
            {
                int k = (i - vanillaCount) * 3, a = corners[k], b = corners[k + 1], c = corners[k + 2];
                float x = share[k], y = share[k + 1], z = share[k + 2];
                normals[i] = (normals[a] * x + normals[b] * y + normals[c] * z).normalized;
                var t = ((Vector3)tangents[a] * x + (Vector3)tangents[b] * y + (Vector3)tangents[c] * z).normalized;
                tangents[i] = new Vector4(t.x, t.y, t.z, tangents[a].w);
            }
            var before = SmoothNormals(pos, tris);
            var after = SmoothNormals(moved, tris);
            var used = new bool[count];
            foreach (var i in tris) used[i] = true;    // the brows aren't in the body's triangles
            for (int i = 0; i < count; i++)
            {
                if (!used[i]) continue;
                var turn = Quaternion.FromToRotation(before[i], after[i]);
                normals[i] = turn * normals[i];
                Vector3 t = turn * (Vector3)tangents[i];
                tangents[i] = new Vector4(t.x, t.y, t.z, tangents[i].w);
            }

            var mesh = new Mesh { name = vanilla.name };
            mesh.vertices = moved;
            mesh.normals = normals;
            mesh.tangents = tangents;
            mesh.uv = paint;
            mesh.boneWeights = weights;
            mesh.bindposes = vanilla.bindposes;
            mesh.subMeshCount = 2;
            mesh.SetTriangles(tris, 0);
            mesh.SetTriangles(vanilla.GetTriangles(1), 1);
            mesh.RecalculateBounds();

            GameBody = vanilla;
            basePos = pos;
            bodyBinds = vanilla.bindposes;
            var edges = new float[tris.Length];
            for (int k = 0; k < tris.Length; k++) edges[k] = (pos[tris[k]] - pos[tris[k / 3 * 3 + (k + 1) % 3]]).sqrMagnitude * 10000f;
            Array.Sort(edges);
            spread = edges[edges.Length / 2];
            return female = mesh;
        }

        static BoneWeight Blend(BoneWeight a, float x, BoneWeight b, float y, BoneWeight c, float z)
        {
            var sum = new Dictionary<int, float>();
            void Add(int bone, float w) { sum.TryGetValue(bone, out var had); sum[bone] = had + w; }
            foreach (var (v, part) in new[] { (a, x), (b, y), (c, z) })
            {
                Add(v.boneIndex0, v.weight0 * part); Add(v.boneIndex1, v.weight1 * part);
                Add(v.boneIndex2, v.weight2 * part); Add(v.boneIndex3, v.weight3 * part);
            }
            var top = new List<KeyValuePair<int, float>>(sum);
            top.Sort((x, y) => y.Value.CompareTo(x.Value));
            while (top.Count < 4) top.Add(new KeyValuePair<int, float>(0, 0f));
            float total = top[0].Value + top[1].Value + top[2].Value + top[3].Value;
            return new BoneWeight
            {
                boneIndex0 = top[0].Key, weight0 = top[0].Value / total,
                boneIndex1 = top[1].Key, weight1 = top[1].Value / total,
                boneIndex2 = top[2].Key, weight2 = top[2].Value / total,
                boneIndex3 = top[3].Key, weight3 = top[3].Value / total,
            };
        }

        // first point at the same place, for each point (UV seams split the mesh)
        static int[] Weld(Vector3[] pos)
        {
            var first = new Dictionary<Vector3Int, int>();
            var weld = new int[pos.Length];
            for (int i = 0; i < pos.Length; i++)
            {
                var key = Vector3Int.RoundToInt(pos[i] * 1000000f);
                if (!first.TryGetValue(key, out weld[i])) first[key] = weld[i] = i;
            }
            return weld;
        }

        static Vector3[] SmoothNormals(Vector3[] pos, int[] tris)
        {
            var weld = Weld(pos);
            var sum = new Vector3[pos.Length];
            for (int k = 0; k < tris.Length; k += 3)
            {
                Vector3 a = pos[tris[k]], b = pos[tris[k + 1]], c = pos[tris[k + 2]];
                var n = Vector3.Cross((b - a) * 100f, (c - a) * 100f).normalized;
                // weighted by corner angle, as the game's own normals are
                sum[weld[tris[k]]] += n * Vector3.Angle(b - a, c - a);
                sum[weld[tris[k + 1]]] += n * Vector3.Angle(c - b, a - b);
                sum[weld[tris[k + 2]]] += n * Vector3.Angle(a - c, b - c);
            }
            var result = new Vector3[pos.Length];
            for (int i = 0; i < pos.Length; i++)
                result[i] = sum[weld[i]].sqrMagnitude > 0f ? sum[weld[i]] / sum[weld[i]].magnitude : Vector3.up;
            return result;
        }

        // How far the body moved around p: nearer body points count far more, and layers of armour a
        // little apart get nearly the same answer, so they don't slide through each other.
        static Vector3 Shift(Vector3 p)
        {
            var sum = Vector3.zero;
            float total = 0f;
            for (int i = 0; i < basePos.Length; i++)
            {
                float d = (basePos[i] - p).sqrMagnitude * 10000f + spread;   // square metres
                float w = 1f / (d * d * d);
                sum += delta[i] * w;
                total += w;
            }
            return sum / total;
        }

        public static Mesh Original(Mesh mesh) => mesh != null && originals.TryGetValue(mesh, out var o) ? o : mesh;

        // Armour is mostly not readable on the CPU, so its buffers are copied back from the graphics card,
        // once per mesh. Only positions change; skinning, UVs and triangles are copied byte for byte.
        public static Mesh Armour(Mesh mesh)
        {
            if (mesh == null || originals.ContainsKey(mesh)) return mesh;
            if (fitted.TryGetValue(mesh, out var done) && done != null) return done;
            var result = Reshape(mesh) ?? mesh;
            fitted[mesh] = result;
            if (result != mesh) originals[result] = mesh;
            return result;
        }

        static Mesh Reshape(Mesh mesh)
        {
            if (!mesh.HasVertexAttribute(VertexAttribute.Position) || !mesh.HasVertexAttribute(VertexAttribute.BlendIndices)
                || mesh.GetVertexAttributeFormat(VertexAttribute.Position) != VertexAttributeFormat.Float32)
                return null;
            var binds = mesh.bindposes;
            if (binds.Length == 0 || binds.Length > bodyBinds.Length) return null;

            int count = mesh.vertexCount;
            var streams = new byte[mesh.vertexBufferCount][];
            for (int s = 0; s < streams.Length; s++)
            {
                streams[s] = new byte[mesh.GetVertexBufferStride(s) * count];
                using (var buffer = mesh.GetVertexBuffer(s)) buffer.GetData(streams[s]);
            }

            int ps = mesh.GetVertexAttributeStream(VertexAttribute.Position), po = mesh.GetVertexAttributeOffset(VertexAttribute.Position);
            int bs = mesh.GetVertexAttributeStream(VertexAttribute.BlendIndices), bo = mesh.GetVertexAttributeOffset(VertexAttribute.BlendIndices);
            var format = mesh.GetVertexAttributeFormat(VertexAttribute.BlendIndices);
            int pStride = mesh.GetVertexBufferStride(ps), bStride = mesh.GetVertexBufferStride(bs);

            // armour vertex space -> body vertex space, through the bone each point mostly follows
            var toBody = new Matrix4x4[binds.Length];
            var fromBody = new Matrix4x4[binds.Length];
            for (int b = 0; b < binds.Length; b++)
            {
                toBody[b] = bodyBinds[b].inverse * binds[b];
                fromBody[b] = toBody[b].inverse;
            }

            var data = streams[ps];
            var points = new Vector3[count];     // in body space
            var bones = new int[count];
            var places = new Dictionary<Vector3, int>();
            var unique = new List<Vector3>();
            for (int i = 0; i < count; i++)
            {
                int at = i * pStride + po;
                var v = new Vector3(BitConverter.ToSingle(data, at), BitConverter.ToSingle(data, at + 4), BitConverter.ToSingle(data, at + 8));
                int ba = i * bStride + bo;
                int bone = format == VertexAttributeFormat.UInt8 ? streams[bs][ba]
                    : format == VertexAttributeFormat.UInt16 ? BitConverter.ToUInt16(streams[bs], ba)
                    : BitConverter.ToInt32(streams[bs], ba);
                if (bone < 0 || bone >= binds.Length) return null;
                bones[i] = bone;
                points[i] = toBody[bone].MultiplyPoint3x4(v);
                if (!places.ContainsKey(points[i])) { places[points[i]] = unique.Count; unique.Add(points[i]); }
            }
            // plain arithmetic on every core, so fitting everything at load stays short
            var shifts = new Vector3[unique.Count];
            Parallel.For(0, unique.Count, k => shifts[k] = Shift(unique[k]));

            bool changed = false;
            var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max = -min;
            for (int i = 0; i < count; i++)
            {
                int at = i * pStride + po;
                var v = new Vector3(BitConverter.ToSingle(data, at), BitConverter.ToSingle(data, at + 4), BitConverter.ToSingle(data, at + 8));
                var shift = shifts[places[points[i]]];
                if (shift.sqrMagnitude > 1e-12f)   // 0.1 mm
                {
                    changed = true;
                    v += fromBody[bones[i]].MultiplyVector(shift);
                    Buffer.BlockCopy(BitConverter.GetBytes(v.x), 0, data, at, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(v.y), 0, data, at + 4, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(v.z), 0, data, at + 8, 4);
                }
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
            if (!changed) return null;   // hair, gloves, anything away from what moved

            var copy = new Mesh { name = mesh.name };
            copy.SetVertexBufferParams(count, mesh.GetVertexAttributes());
            for (int s = 0; s < streams.Length; s++) copy.SetVertexBufferData(streams[s], 0, 0, streams[s].Length, s);

            byte[] indices;
            using (var buffer = mesh.GetIndexBuffer())
            {
                indices = new byte[buffer.count * buffer.stride];
                buffer.GetData(indices);
            }
            int size = mesh.indexFormat == IndexFormat.UInt16 ? 2 : 4;
            copy.SetIndexBufferParams(indices.Length / size, mesh.indexFormat);
            copy.SetIndexBufferData(indices, 0, 0, indices.Length);
            copy.subMeshCount = mesh.subMeshCount;
            for (int s = 0; s < mesh.subMeshCount; s++) copy.SetSubMesh(s, mesh.GetSubMesh(s), MeshUpdateFlags.DontRecalculateBounds);
            copy.bindposes = binds;
            var bounds = mesh.bounds;
            bounds.Encapsulate(min);
            bounds.Encapsulate(max);
            copy.bounds = bounds;
            return copy;
        }
    }
}
