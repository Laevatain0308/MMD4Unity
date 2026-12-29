using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    // One immutable input set per imported model/mesh. The output streams are per instance.
    sealed class MmdSkinData
    {
        static readonly Dictionary<(PmxAsset, Mesh), MmdSkinData> cache = new();
        public readonly Mesh mesh;
        public readonly PmxAsset model;
        public readonly Matrix4x4[] bind;
        public readonly BoneWeight[] weights;
        public readonly Vector3[] positions, normals;
        public readonly NativeArray<Vector4> tangents;
        public bool HasTangents => tangents.Length != 0;
        public readonly Vector2[] uv;
        public readonly Vector4[][] extra;
        public readonly float[] edgeScaleOffset;
        public readonly int[][] triangles;
        public readonly byte[] modes;
        public GraphicsBuffer rest, special, deltas, restUV, restTangents;
        int users;

        public static MmdSkinData Acquire(PmxAsset p, Mesh m)
        {
            if (!cache.TryGetValue((p, m), out var data) || data.modes != p.deform)
                cache[(p, m)] = data = new MmdSkinData(p, m);
            data.users++;
            return data;
        }

        MmdSkinData(PmxAsset p, Mesh m)
        {
            model = p;
            mesh = m;
            modes = p.deform;
            positions = m.vertices;
            normals = m.normals;
            uv = m.uv;
            bind = m.bindposes;
            weights = m.boneWeights;
            if (weights.Length != m.vertexCount || normals.Length != m.vertexCount || uv.Length != m.vertexCount)
                throw new ArgumentException("PMX mesh requires weights, normals and UVs");
            extra = new Vector4[p.extraUVCount][];
            var channel = new List<Vector4>();
            for (int i = 0; i < extra.Length; i++)
            {
                m.GetUVs(i + 1, channel);
                extra[i] = channel.ToArray();
                if (extra[i].Length != m.vertexCount)
                    throw new ArgumentException("Missing additional PMX UV channel");
            }
            edgeScaleOffset = new float[m.vertexCount];
            var edgeChannel = new List<Vector2>();
            m.GetUVs(6, edgeChannel);
            if (edgeChannel.Count == m.vertexCount)
                for (int i = 0; i < m.vertexCount; i++)
                    edgeScaleOffset[i] = edgeChannel[i].x;
            triangles = new int[m.subMeshCount][];
            for (int i = 0; i < triangles.Length; i++)
                triangles[i] = m.GetTriangles(i);
            // Unity's legacy BoneWeight property does not require source order.
            // Use highest influences first for quality reduction and DQ hemisphere choice.
            for (int i = 0; i < weights.Length; i++)
                weights[i] = Sort(weights[i]);

            // The same immutable input feeds every instance, both CPU jobs and GPU upload.
            if (m.HasVertexAttribute(VertexAttribute.Tangent))
            {
                using var source = Mesh.AcquireReadOnlyMeshData(m);
                tangents = new NativeArray<Vector4>(m.vertexCount, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                source[0].GetTangents(tangents);
            }
        }

        static BoneWeight Sort(BoneWeight w)
        {
            if (w.weight0 >= w.weight1 && w.weight1 >= w.weight2 && w.weight2 >= w.weight3)
                return w;
            var a = (w.weight0, w.boneIndex0);
            var b = (w.weight1, w.boneIndex1);
            var c = (w.weight2, w.boneIndex2);
            var d = (w.weight3, w.boneIndex3);
            if (a.Item1 < b.Item1)
                (a, b) = (b, a);
            if (c.Item1 < d.Item1)
                (c, d) = (d, c);
            if (a.Item1 < c.Item1)
                (a, c) = (c, a);
            if (b.Item1 < d.Item1)
                (b, d) = (d, b);
            if (b.Item1 < c.Item1)
                (b, c) = (c, b);
            return new BoneWeight
            {
                weight0 = a.Item1,
                boneIndex0 = a.Item2,
                weight1 = b.Item1,
                boneIndex1 = b.Item2,
                weight2 = c.Item1,
                boneIndex2 = c.Item2,
                weight3 = d.Item1,
                boneIndex3 = d.Item2
            };
        }

        public void SetTopology(Mesh target)
        {
            target.subMeshCount = triangles.Length;
            for (int i = 0; i < triangles.Length; i++)
                target.SetTriangles(triangles[i], i, false);
            target.bounds = mesh.bounds;
        }

        struct Vertex
        {
            public Vector3 p; public int start;
            public Vector3 n; public int end;
            public int a, b, c, d;
            public Vector4 weights;
        }
        struct Special
        {
            public Vector4 c, a, b;
        }
        struct Delta
        {
            public Vector4 value; public int morph, channel, pad0, pad1;
        }
        static GraphicsBuffer Upload<T>(T[] values, int stride) where T : struct
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, values.Length), stride);
            if (values.Length > 0)
                buffer.SetData(values);
            return buffer;
        }

        public void CreateGpuInputs()
        {
            if (rest != null)
                return;
            int count = positions.Length;
            var vertices = new Vertex[count];
            var sdefs = new Special[model.sdef.Length];
            int stride = 2 + 4 * extra.Length;
            var channels = new float[count * stride];
            for (int i = 0; i < count; i++)
            {
                var w = weights[i];
                vertices[i] = new Vertex
                {
                    p = positions[i],
                    n = normals[i],
                    a = w.boneIndex0 | (modes[i] << 28),
                    b = w.boneIndex1,
                    c = w.boneIndex2,
                    d = w.boneIndex3,
                    weights = new Vector4(w.weight0, w.weight1, w.weight2, w.weight3)
                };
                channels[i * stride] = uv[i].x;
                channels[i * stride + 1] = uv[i].y;
                for (int j = 0; j < extra.Length; j++)
                    for (int k = 0; k < 4; k++)
                        channels[i * stride + 2 + j * 4 + k] = extra[j][i][k];
            }
            for (int i = 0; i < sdefs.Length; i++)
            {
                var s = model.sdef[i];
                sdefs[i] = new Special { c = s.c, a = s.r0, b = s.r1 };
                ref var v = ref vertices[s.vertex];
                v.a = s.a | (3 << 28);
                v.b = s.b;
                v.c = i;
                v.weights.x = s.weight;
            }
            // Compress morphs by affected vertex, preserving PMX accumulation order.
            Delta[] entries = null;
            void Add(int id, int morph, int channel, Vector4 value)
            {
                if ((uint)id >= count)
                    return;
                ref var v = ref vertices[id];
                if (entries == null)
                    v.end++;
                else
                    entries[v.end++] = new Delta { value = value, morph = morph, channel = channel };
            }
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < model.morphs.Length; i++)
                {
                    ref var m = ref model.morphs[i];
                    if (m.type == 1)
                        foreach (var d in m.deltas)
                            Add(d.index, i, 0, d.translation);
                    if (m.type >= 3 && m.type <= 7)
                        foreach (var d in m.offsets)
                        {
                            var value = d.uv;
                            if (m.type == 3)
                                value.y = -value.y;
                            Add(d.index, i, m.type - 2, value);
                        }
                }
                if (pass != 0)
                    break;
                int offset = 0;
                foreach (ref var v in vertices.AsSpan())
                {
                    int size = v.end;
                    v.start = v.end = offset;
                    offset += size;
                }
                entries = new Delta[offset];
            }
            rest = Upload(vertices, 64);
            if (HasTangents)
            {
                restTangents = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 16);
                restTangents.SetData(tangents);
            }
            special = Upload(sdefs, 48);
            deltas = Upload(entries, 32);
            restUV = Upload(channels, 4);
        }

        public void Release()
        {
            if (--users != 0)
                return;
            if (cache.TryGetValue((model, mesh), out var entry) && entry == this)
                cache.Remove((model, mesh));
            if (tangents.IsCreated)
                tangents.Dispose();
            rest?.Dispose();
            restTangents?.Dispose();
            special?.Dispose();
            deltas?.Dispose();
            restUV?.Dispose();
        }
    }
}
