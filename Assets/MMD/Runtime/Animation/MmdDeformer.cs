using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace MMD.Runtime.Animation
{
    // CPU fallback and explicit snapshots. Never read GPU output back for BakeMesh.
    sealed class MmdDeformer : IDisposable
    {
        readonly MmdSkinData data;
        readonly MmdSkin skin;
        readonly Vector3[] points;
        readonly Vector2[] uv;
        readonly Vector4[][] extra;
        Mesh result, lastDestination;
        int version = -1;
        bool uvChanged, rebuildUV;
        Bounds cachedBounds;
        readonly VertexAttributeDescriptor[] layout;
        const MeshUpdateFlags WriteFlags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;

        public MmdDeformer(MmdSkinData data)
        {
            this.data = data;
            skin = new MmdSkin(data.model, data.weights, data.bind.Length);
            points = new Vector3[data.positions.Length];
            uv = new Vector2[points.Length];
            extra = new Vector4[data.extra.Length][];
            layout = new VertexAttributeDescriptor[3 + extra.Length];
            layout[0] = new VertexAttributeDescriptor(VertexAttribute.Position);
            layout[1] = new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 1);
            layout[2] = new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 2);
            for (int i = 0; i < extra.Length; i++)
            {
                extra[i] = new Vector4[points.Length];
                layout[3 + i] = new VertexAttributeDescriptor(VertexAttribute.TexCoord1 + i, VertexAttributeFormat.Float32, 4, 2);
            }
        }

        public Mesh Snapshot => result;
        public Mesh Evaluate(Mesh destination, MmdSkin.Rigid[] palette, float[] morphs, int quality, int revision, bool rest = false)
        {
            if (!destination)
            {
                if (!result)
                    result = new Mesh { name = "MMD CPU skin", hideFlags = HideFlags.HideAndDontSave };
                destination = result;
            }
            // A native BakeMesh can repack a reused destination between calls.
            bool rebuild = lastDestination != destination || destination.vertexCount != points.Length ||
                destination.subMeshCount != data.triangles.Length || destination.vertexBufferCount != 3 ||
                destination.GetVertexBufferStride(0) != 12 || destination.GetVertexBufferStride(1) != 12 ||
                destination.GetVertexBufferStride(2) != 8 + 16 * extra.Length ||
                destination.GetVertexAttributeStream(VertexAttribute.Position) != 0 ||
                destination.GetVertexAttributeStream(VertexAttribute.Normal) != 1;
            if (rebuild)
            {
                destination.Clear(false);
                destination.indexFormat = data.mesh.indexFormat;
                destination.SetVertexBufferParams(points.Length, layout);
            }
            bool changedPose = revision != version;
            if (changedPose)
            {
                data.positions.CopyTo(points, 0);
                data.uv.CopyTo(uv, 0);
                for (int i = 0; i < extra.Length; i++)
                    data.extra[i].CopyTo(extra[i], 0);
                bool changed = false;
                for (int i = 0; i < morphs.Length; i++)
                {
                    float w = morphs[i];
                    if (w == 0)
                        continue;
                    ref var m = ref data.model.morphs[i];
                    if (m.type == 1)
                    {
                        foreach (var d in m.deltas)
                            if ((uint)d.index < points.Length)
                                points[d.index] += w * d.translation;
                    }
                    else if (m.type == 3)
                    {
                        changed = true;
                        foreach (var o in m.offsets)
                            if ((uint)o.index < uv.Length)
                                uv[o.index] += w * new Vector2(o.uv.x, -o.uv.y);
                    }
                    else if (m.type >= 4 && m.type <= 7 && m.type - 4 < extra.Length)
                    {
                        changed = true;
                        var channel = extra[m.type - 4];
                        foreach (var o in m.offsets)
                            if ((uint)o.index < channel.Length)
                                channel[o.index] += w * o.uv;
                    }
                }
                if (!rest)
                    skin.Apply(palette, points, data.normals, quality);
                version = revision;
                if (changed || uvChanged)
                    rebuildUV = true;
                uvChanged = changed;
            }
            if (rest)
            {
                destination.SetVertexBufferData(data.positions, 0, 0, points.Length, 0, WriteFlags);
                destination.SetVertexBufferData(data.normals, 0, 0, points.Length, 1, WriteFlags);
            }
            else
            {
                destination.SetVertexBufferData(skin.Points, 0, 0, points.Length, 0, WriteFlags);
                destination.SetVertexBufferData(skin.Normals, 0, 0, points.Length, 1, WriteFlags);
            }
            if (rebuild || rebuildUV)
            {
                destination.uv = uv;
                for (int i = 0; i < extra.Length; i++)
                    destination.SetUVs(i + 1, extra[i]);
                rebuildUV = false;
            }
            if (rebuild)
                data.SetTopology(destination);
            if (changedPose)
            {
                destination.RecalculateBounds();
                cachedBounds = destination.bounds;
            }
            else
                destination.bounds = cachedBounds;
            lastDestination = destination;
            return destination;
        }

        public void Dispose()
        {
            skin.Dispose();
            if (!result)
                return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(result);
            else
                UnityEngine.Object.DestroyImmediate(result);
        }
    }
}
