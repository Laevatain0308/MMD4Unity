using System;
using UnityEngine;
using Unity.Collections;
using UnityEngine.Rendering;

namespace MMD.Runtime.Animation
{
    sealed class MmdGpuSkin : IDisposable
    {
        struct Bone
        {
            public Vector4 x, y, z, q, dual;
        }
        readonly MmdSkinData data;
        readonly ComputeShader shader;
        readonly int skin, uv;
        readonly Bone[] bones;
        readonly GraphicsBuffer palette, weights, pnt, tex, velocity;
        public readonly Mesh result;
        bool initialized, hadUv;

        public MmdGpuSkin(MmdSkinData data, ComputeShader shader)
        {
            this.data = data;
            this.shader = shader;
            skin = shader.FindKernel(data.HasTangents ? "Skin" : "SkinNoTangents");
            uv = shader.FindKernel("MorphUV");
            data.CreateGpuInputs();
            bones = new Bone[data.bind.Length];
            palette = new GraphicsBuffer(GraphicsBuffer.Target.Structured, bones.Length, 80);
            weights = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, data.model.morphs.Length), 4);
            result = new Mesh { name = "MMD GPU skin", hideFlags = HideFlags.HideAndDontSave, indexFormat = data.mesh.indexFormat };
            result.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            int uvStart = data.HasTangents ? 3 : 2;
            int stride = data.HasTangents ? 40 : 24;
            var layout = new VertexAttributeDescriptor[uvStart + 3 + data.extra.Length];
            layout[0] = new VertexAttributeDescriptor(VertexAttribute.Position);
            layout[1] = new VertexAttributeDescriptor(VertexAttribute.Normal);
            if (data.HasTangents)
                layout[2] = new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4);
            layout[uvStart] = new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 1);
            for (int i = 0; i < data.extra.Length; i++)
                layout[uvStart + 1 + i] = new VertexAttributeDescriptor(VertexAttribute.TexCoord1 + i, VertexAttributeFormat.Float32, 4, 1);
            layout[^2] = new VertexAttributeDescriptor(VertexAttribute.TexCoord5, VertexAttributeFormat.Float32, 3, 2);
            layout[^1] = new VertexAttributeDescriptor(VertexAttribute.TexCoord6, VertexAttributeFormat.Float32, 1, 3);
            result.SetVertexBufferParams(data.positions.Length, layout);
            // SetTopology can inspect CPU bounds before the first dispatch.
            // SetVertexBufferParams leaves stream memory uninitialized.
            using (var seed = new NativeArray<byte>(data.positions.Length * stride, Allocator.TempJob))
                result.SetVertexBufferData(seed, 0, 0, seed.Length, 0, MeshUpdateFlags.DontRecalculateBounds);
            result.SetVertexBufferData(data.edgeScaleOffset, 0, 0, data.edgeScaleOffset.Length, 3, MeshUpdateFlags.DontRecalculateBounds);
            data.SetTopology(result);
            result.UploadMeshData(false);
            if (result.GetVertexBufferStride(0) != stride ||
                (data.HasTangents && result.GetVertexAttributeOffset(VertexAttribute.Tangent) != 24) ||
                result.GetVertexBufferStride(1) != 8 + 16 * data.extra.Length ||
                result.GetVertexBufferStride(2) != 12 || result.GetVertexBufferStride(3) != 4)
                throw new InvalidOperationException("Unsupported GPU stream layout");
            pnt = result.GetVertexBuffer(0);
            tex = result.GetVertexBuffer(1);
            velocity = result.GetVertexBuffer(2);
        }

        public void Dispatch(MmdSkin.Rigid[] transforms, float[] morphs, int quality, bool history, bool hasMorph, bool uvDirty)
        {
            for (int i = 0; i < bones.Length; i++)
            {
                ref var b = ref transforms[i];
                var q = b.rotation;
                bones[i] = new Bone
                {
                    x = b.matrix.GetRow(0),
                    y = b.matrix.GetRow(1),
                    z = b.matrix.GetRow(2),
                    q = new Vector4(q.x, q.y, q.z, q.w),
                    dual = b.dual
                };
            }
            palette.SetData(bones);
            if (morphs.Length > 0)
                weights.SetData(morphs);
            shader.SetInt("Count", data.positions.Length);
            shader.SetInt("Channels", data.extra.Length);
            shader.SetInt("Quality", quality);
            shader.SetInt("History", initialized && history ? 1 : 0);
            shader.SetInt("HasMorph", hasMorph ? 1 : 0);
            shader.SetBuffer(skin, "Rest", data.rest);
            if (data.HasTangents)
                shader.SetBuffer(skin, "RestTangents", data.restTangents);
            shader.SetBuffer(skin, "Specials", data.special);
            shader.SetBuffer(skin, "Deltas", data.deltas);
            shader.SetBuffer(skin, "Weights", weights);
            shader.SetBuffer(skin, "Bones", palette);
            shader.SetBuffer(skin, "Positions", pnt);
            shader.SetBuffer(skin, "Velocity", velocity);
            int groups = (data.positions.Length + 127) / 128;
            shader.Dispatch(skin, groups, 1, 1);
            if (!initialized || uvDirty || hadUv)
            {
                shader.SetBuffer(uv, "Rest", data.rest);
                shader.SetBuffer(uv, "Deltas", data.deltas);
                shader.SetBuffer(uv, "Weights", weights);
                shader.SetBuffer(uv, "RestUV", data.restUV);
                shader.SetBuffer(uv, "UVs", tex);
                shader.Dispatch(uv, groups, 1, 1);
            }
            hadUv = uvDirty;
            initialized = true;
        }

        public void Dispose()
        {
            palette.Dispose();
            weights.Dispose();
            pnt.Dispose();
            tex.Dispose();
            velocity.Dispose();
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(result);
            else
                UnityEngine.Object.DestroyImmediate(result);
        }
    }
}
