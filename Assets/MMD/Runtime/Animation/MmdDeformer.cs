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
        readonly float[] channels;
        readonly int channelStride, uvStream;
        Mesh result, lastDestination;
        int version = -1;
        readonly int[] activeUvMorphs;
        int activeUvCount;
        bool wasRest;
        Bounds cachedBounds;
        readonly VertexAttributeDescriptor[] layout;
        const MeshUpdateFlags WriteFlags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;

        public MmdDeformer(MmdSkinData data)
        {
            this.data = data;
            skin = new MmdSkin(data.model, data.weights, data.bind.Length);
            points = new Vector3[data.positions.Length];
            // Give each changing attribute its own contiguous stream. Pack edge scale with
            // the rarely changed UVs so both layouts fit Unity's four-stream limit.
            uvStream = data.HasTangents ? 3 : 2;
            channelStride = 3 + 4 * data.extra.Length;
            channels = new float[points.Length * channelStride];
            layout = new VertexAttributeDescriptor[uvStream + 2 + data.extra.Length];
            layout[0] = new VertexAttributeDescriptor(VertexAttribute.Position);
            layout[1] = new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 1);
            if (data.HasTangents)
                layout[2] = new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4, 2);
            layout[uvStream] = new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, uvStream);
            for (int i = 0; i < data.extra.Length; i++)
                layout[uvStream + 1 + i] = new VertexAttributeDescriptor(VertexAttribute.TexCoord1 + i, VertexAttributeFormat.Float32, 4, uvStream);
            layout[^1] = new VertexAttributeDescriptor(VertexAttribute.TexCoord6, VertexAttributeFormat.Float32, 1, uvStream);
            activeUvMorphs = new int[data.model.morphs.Length];
            for (int i = 0; i < points.Length; i++)
                ResetChannels(i);
        }

        void ResetChannels(int i)
        {
            int offset = i * channelStride;
            channels[offset++] = data.uv[i].x;
            channels[offset++] = data.uv[i].y;
            foreach (var extra in data.extra)
            {
                var v = extra[i];
                channels[offset++] = v.x;
                channels[offset++] = v.y;
                channels[offset++] = v.z;
                channels[offset++] = v.w;
            }
            channels[offset] = data.edgeScaleOffset[i];
        }

        public Mesh Snapshot => result;
        public Mesh Evaluate(Mesh destination, MmdSkin.Rigid[] palette, float[] morphs, int quality, int revision, bool rest = false)
        {
            bool internalSnapshot = !destination;
            if (internalSnapshot)
            {
                if (!result)
                    result = new Mesh { name = "MMD CPU skin", hideFlags = HideFlags.HideAndDontSave };
                destination = result;
            }
            bool changedPose = revision != version || rest != wasRest;
            // External BakeMesh targets can be overwritten or repacked between calls.
            bool rebuild = lastDestination != destination || destination.vertexCount != points.Length ||
                destination.subMeshCount != data.triangles.Length || destination.vertexBufferCount != uvStream + 1 ||
                destination.GetVertexBufferStride(0) != 12 || destination.GetVertexBufferStride(1) != 12 ||
                destination.GetVertexBufferStride(uvStream) != channelStride * sizeof(float) ||
                destination.GetVertexAttributeStream(VertexAttribute.Position) != 0 ||
                destination.GetVertexAttributeStream(VertexAttribute.Normal) != 1 ||
                destination.HasVertexAttribute(VertexAttribute.Tangent) != data.HasTangents ||
                (data.HasTangents && (destination.GetVertexAttributeStream(VertexAttribute.Tangent) != 2 ||
                    destination.GetVertexBufferStride(2) != 16));
            if (internalSnapshot && !changedPose && !rebuild)
                return result;
            if (rebuild)
            {
                destination.Clear(false);
                destination.indexFormat = data.mesh.indexFormat;
                destination.SetVertexBufferParams(points.Length, layout);
            }
            bool writeUV = rebuild || !internalSnapshot;
            if (changedPose)
            {
                // Restore only the UVs touched by the previous pose before applying
                // this pose. Overlapping morphs must all reset before any accumulation.
                writeUV |= activeUvCount != 0;
                for (int i = 0; i < activeUvCount; i++)
                {
                    ref var m = ref data.model.morphs[activeUvMorphs[i]];
                    foreach (var o in m.offsets)
                        if ((uint)o.index < points.Length)
                            ResetChannels(o.index);
                }
                activeUvCount = 0;
                bool moved = false;
                for (int i = 0; i < morphs.Length; i++)
                {
                    float w = morphs[i];
                    if (w == 0)
                        continue;
                    ref var m = ref data.model.morphs[i];
                    if (m.type == 1)
                    {
                        if (!moved)
                            data.positions.CopyTo(points, 0);
                        moved = true;
                        foreach (var d in m.deltas)
                            if ((uint)d.index < points.Length)
                                points[d.index] += w * d.translation;
                    }
                    else if (m.type >= 3 && m.type <= 7 && m.type - 3 <= data.extra.Length)
                    {
                        activeUvMorphs[activeUvCount++] = i;
                        foreach (var o in m.offsets)
                        {
                            if ((uint)o.index >= points.Length)
                                continue;
                            int offset = o.index * channelStride;
                            if (m.type == 3)
                            {
                                channels[offset] += w * o.uv.x;
                                channels[offset + 1] -= w * o.uv.y;
                            }
                            else
                            {
                                offset += 2 + (m.type - 4) * 4;
                                for (int k = 0; k < 4; k++)
                                    channels[offset + k] += w * o.uv[k];
                            }
                        }
                    }
                }
                if (!rest)
                    skin.Apply(palette, moved ? points : data.positions, data.normals, data.tangents, quality);
                version = revision;
                wasRest = rest;
                writeUV |= activeUvCount != 0;
            }
            if (rest)
            {
                destination.SetVertexBufferData(data.positions, 0, 0, points.Length, 0, WriteFlags);
                destination.SetVertexBufferData(data.normals, 0, 0, points.Length, 1, WriteFlags);
                if (data.HasTangents)
                    destination.SetVertexBufferData(data.tangents, 0, 0, points.Length, 2, WriteFlags);
            }
            else
            {
                destination.SetVertexBufferData(skin.Points, 0, 0, points.Length, 0, WriteFlags);
                destination.SetVertexBufferData(skin.Normals, 0, 0, points.Length, 1, WriteFlags);
                if (data.HasTangents)
                    destination.SetVertexBufferData(skin.Tangents, 0, 0, points.Length, 2, WriteFlags);
            }
            if (writeUV)
                destination.SetVertexBufferData(channels, 0, 0, channels.Length, uvStream, WriteFlags);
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
