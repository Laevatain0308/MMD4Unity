using UnityEngine;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    // All inputs are in character space. The palette already includes inverse bind.
    public sealed class MmdSkin : System.IDisposable
    {
        // GPU stream 0 follows the source mesh's tangent attribute (40 or 24 bytes).
        public struct GpuVertexNoTangents
        {
            public Vector3 position, normal;
        }

        public struct GpuVertex
        {
            public Vector3 position, normal;
            public Vector4 tangent;
        }

        public struct Rigid
        {
            public Matrix4x4 matrix;
            public Quaternion rotation;
            public Vector3 offset;
            public Vector4 dual;
            public Rigid(Quaternion q, Vector3 t) : this(Matrix4x4.TRS(t, q, Vector3.one), q, t) { }
            public Rigid(Matrix4x4 m) : this(m, m.rotation, m.GetColumn(3)) { }
            Rigid(Matrix4x4 m, Quaternion q, Vector3 t)
            {
                matrix = m;
                rotation = q;
                offset = t;
                var d = new Quaternion(t.x, t.y, t.z, 0) * q;
                dual = new Vector4(d.x, d.y, d.z, d.w) * .5f;
            }
            public Vector3 Point(Vector3 p) => matrix.MultiplyPoint3x4(p);
            public Vector3 Direction(Vector3 p) => matrix.MultiplyVector(p);
            public Vector3 Stretch(Vector3 p) => Direction(p) - rotation * p;
        }

        public static void Sdef(in PmxAsset.Sdef s, Rigid[] palette, ref Vector3 p, ref Vector3 n)
        {
            Vector3 unused = default;
            Sdef(s, palette, ref p, ref n, ref unused, false);
        }

        static void Sdef(in PmxAsset.Sdef s, Rigid[] palette, ref Vector3 p, ref Vector3 n, ref Vector3 tangent, bool hasTangents)
        {
            ref var a = ref palette[s.a];
            ref var b = ref palette[s.b];
            float w = s.weight;
            var mean = s.r0 * w + s.r1 * (1 - w);
            var q = Quaternion.Slerp(b.rotation, a.rotation, w);
            p = q * (p - s.c) + a.Stretch(p - s.c) * w + b.Stretch(p - s.c) * (1 - w) + a.Point(s.c + .5f * (s.r0 - mean)) * w + b.Point(s.c + .5f * (s.r1 - mean)) * (1 - w);
            if (hasTangents)
                tangent = q * tangent + a.Stretch(tangent) * w + b.Stretch(tangent) * (1 - w);
            n = (q * n + a.Stretch(n) * w + b.Stretch(n) * (1 - w)).normalized;
        }

        static void Add(in Rigid bone, float weight, Quaternion reference, ref Vector4 real, ref Vector4 dual)
        {
            if (weight == 0)
                return;
            var q = bone.rotation;
            if (Quaternion.Dot(reference, q) < 0)
                weight = -weight;
            real += new Vector4(q.x, q.y, q.z, q.w) * weight;
            dual += bone.dual * weight;
        }

        static void Qdef(in BoneWeight w, NativeArray<Rigid> palette, ref Vector3 p, ref Vector3 n, ref Vector3 tangent, bool hasTangents)
        {
            Vector4 real = default, dual = default;
            var first = palette[w.weight0 > 0 ? w.boneIndex0 : w.weight1 > 0 ? w.boneIndex1 : w.weight2 > 0 ? w.boneIndex2 : w.boneIndex3].rotation;
            Add(palette[w.boneIndex0], w.weight0, first, ref real, ref dual);
            Add(palette[w.boneIndex1], w.weight1, first, ref real, ref dual);
            Add(palette[w.boneIndex2], w.weight2, first, ref real, ref dual);
            Add(palette[w.boneIndex3], w.weight3, first, ref real, ref dual);
            float scale = 1 / real.magnitude;
            real *= scale;
            dual *= scale;
            var q = new Quaternion(real.x, real.y, real.z, real.w);
            var t = new Quaternion(dual.x, dual.y, dual.z, dual.w) * new Quaternion(-q.x, -q.y, -q.z, q.w);
            Vector3 stretch = default, normal = default, tangentStretch = default;
            Accumulate(palette[w.boneIndex0], w.weight0, p, n, tangent, ref stretch, ref normal, ref tangentStretch, hasTangents);
            Accumulate(palette[w.boneIndex1], w.weight1, p, n, tangent, ref stretch, ref normal, ref tangentStretch, hasTangents);
            Accumulate(palette[w.boneIndex2], w.weight2, p, n, tangent, ref stretch, ref normal, ref tangentStretch, hasTangents);
            Accumulate(palette[w.boneIndex3], w.weight3, p, n, tangent, ref stretch, ref normal, ref tangentStretch, hasTangents);
            p = q * p + 2 * new Vector3(t.x, t.y, t.z) + stretch;
            n = (q * n + normal).normalized;
            if (hasTangents)
                tangent = q * tangent + tangentStretch;
        }

        static void Accumulate(in Rigid b, float w, Vector3 p, Vector3 n, Vector3 t, ref Vector3 dp, ref Vector3 dn, ref Vector3 dt, bool hasTangents)
        {
            dp += w * b.Stretch(p);
            dn += w * b.Stretch(n);
            if (hasTangents)
                dt += w * b.Stretch(t);
        }

        static Vector4 FinishTangent(Vector3 tangent, Vector3 normal, float handedness)
        {
            // Blending and nonuniform scale can skew the tangent frame.
            tangent = (tangent - normal * Vector3.Dot(normal, tangent)).normalized;
            return new Vector4(tangent.x, tangent.y, tangent.z, handedness);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct SkinJob : IJobParallelFor
        {
            public int quality;
            [ReadOnly] public NativeArray<byte> modes;
            [ReadOnly] public NativeArray<BoneWeight> weights;
            [ReadOnly] public NativeArray<Rigid> palette;
            public NativeArray<Vector3> points, normals;
            [ReadOnly] public NativeArray<Vector4> restTangents;
            public NativeArray<Vector4> tangents;
            public bool hasTangents;

            public void Execute(int i)
            {
                byte mode = modes[i];
                if (mode == 3)
                    return; // sparse SDEF pass below
                var p = points[i];
                var n = normals[i];
                var w = weights[i];
                var source = hasTangents ? restTangents[i] : default;
                Vector3 t = source;
                if (mode == 4)
                {
                    Qdef(w, palette, ref p, ref n, ref t, hasTangents);
                    points[i] = p;
                    normals[i] = n;
                    if (hasTangents)
                        tangents[i] = FinishTangent(t, n, source.w);
                    return;
                }
                var a = palette[w.boneIndex0];
                if (mode == 0 || quality == 1)
                {
                    points[i] = a.Point(p);
                    normals[i] = a.Direction(n).normalized;
                    if (hasTangents)
                        tangents[i] = FinishTangent(a.Direction(t), normals[i], source.w);
                    return;
                }
                var b = palette[w.boneIndex1];
                var pos = a.Point(p) * w.weight0 + b.Point(p) * w.weight1;
                var dir = a.Direction(n) * w.weight0 + b.Direction(n) * w.weight1;
                var tan = hasTangents ? a.Direction(t) * w.weight0 + b.Direction(t) * w.weight1 : default;
                if (mode == 2 && quality >= 4)
                {
                    var c = palette[w.boneIndex2];
                    var d = palette[w.boneIndex3];
                    pos += c.Point(p) * w.weight2 + d.Point(p) * w.weight3;
                    dir += c.Direction(n) * w.weight2 + d.Direction(n) * w.weight3;
                    if (hasTangents)
                        tan += c.Direction(t) * w.weight2 + d.Direction(t) * w.weight3;
                }
                if (mode == 2 && quality == 2)
                    pos /= w.weight0 + w.weight1;
                points[i] = pos;
                normals[i] = dir.normalized;
                if (hasTangents)
                    tangents[i] = FinishTangent(tan, normals[i], source.w);
            }
        }

        SkinJob job;
        NativeArray<Vector4> managedInput;
        readonly PmxAsset.Sdef[] special;
        public NativeArray<Vector3> Points => job.points;
        public NativeArray<Vector3> Normals => job.normals;
        public NativeArray<Vector4> Tangents => job.hasTangents ? job.tangents : default;

        public MmdSkin(PmxAsset model, BoneWeight[] weights, int boneCount)
        {
            special = model.sdef;
            job.modes = new NativeArray<byte>(model.deform, Allocator.Persistent);
            job.weights = new NativeArray<BoneWeight>(weights, Allocator.Persistent);
            job.palette = new NativeArray<Rigid>(boneCount, Allocator.Persistent);
            job.points = new NativeArray<Vector3>(weights.Length, Allocator.Persistent);
            job.normals = new NativeArray<Vector3>(weights.Length, Allocator.Persistent);
            job.tangents = new NativeArray<Vector4>(0, Allocator.Persistent);
        }

        public void Apply(Rigid[] palette, Vector3[] points, Vector3[] normals, int quality = 4)
        {
            Apply(palette, points, normals, null, quality);
        }

        public void Apply(Rigid[] palette, Vector3[] points, Vector3[] normals, Vector4[] tangents, int quality = 4)
        {
            if (tangents == null)
            {
                Apply(palette, points, normals, default(NativeArray<Vector4>), quality);
                return;
            }
            if (managedInput.Length == 0)
            {
                if (managedInput.IsCreated)
                    managedInput.Dispose();
                managedInput = new NativeArray<Vector4>(job.points.Length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            }
            managedInput.CopyFrom(tangents);
            Apply(palette, points, normals, managedInput, quality);
        }

        internal void Apply(Rigid[] palette, Vector3[] points, Vector3[] normals, NativeArray<Vector4> tangents, int quality)
        {
            job.quality = quality;
            job.hasTangents = tangents.Length != 0;
            if (job.hasTangents && job.tangents.Length == 0)
            {
                job.tangents.Dispose();
                job.tangents = new NativeArray<Vector4>(job.points.Length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            }
            // Jobs require valid containers even when the no-tangent branch skips both arrays.
            if (!job.hasTangents && !managedInput.IsCreated)
                managedInput = new NativeArray<Vector4>(0, Allocator.Persistent);
            job.restTangents = job.hasTangents ? tangents : managedInput;
            job.palette.CopyFrom(palette);
            job.points.CopyFrom(points);
            job.normals.CopyFrom(normals);
            job.Schedule(points.Length, 256).Complete();
            foreach (var s in special)
            {
                var p = points[s.vertex];
                var n = normals[s.vertex];
                var source = job.hasTangents ? tangents[s.vertex] : default;
                Vector3 t = source;
                Sdef(s, palette, ref p, ref n, ref t, job.hasTangents);
                if (job.hasTangents)
                    job.tangents[s.vertex] = FinishTangent(t, n, source.w);
                job.points[s.vertex] = p;
                job.normals[s.vertex] = n;
            }
        }

        public void Dispose()
        {
            if (managedInput.IsCreated)
                managedInput.Dispose();
            job.modes.Dispose();
            job.weights.Dispose();
            job.palette.Dispose();
            job.points.Dispose();
            job.normals.Dispose();
            job.tangents.Dispose();
        }
    }
}
