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
            ref var a = ref palette[s.a];
            ref var b = ref palette[s.b];
            float w = s.weight;
            var mean = s.r0 * w + s.r1 * (1 - w);
            var q = Quaternion.Slerp(b.rotation, a.rotation, w);
            p = q * (p - s.c) + a.Stretch(p - s.c) * w + b.Stretch(p - s.c) * (1 - w) + a.Point(s.c + .5f * (s.r0 - mean)) * w + b.Point(s.c + .5f * (s.r1 - mean)) * (1 - w);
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

        static void Qdef(in BoneWeight w, NativeArray<Rigid> palette, ref Vector3 p, ref Vector3 n)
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
            Vector3 stretch = default, normal = default;
            Accumulate(palette[w.boneIndex0], w.weight0, p, n, ref stretch, ref normal);
            Accumulate(palette[w.boneIndex1], w.weight1, p, n, ref stretch, ref normal);
            Accumulate(palette[w.boneIndex2], w.weight2, p, n, ref stretch, ref normal);
            Accumulate(palette[w.boneIndex3], w.weight3, p, n, ref stretch, ref normal);
            p = q * p + 2 * new Vector3(t.x, t.y, t.z) + stretch;
            n = (q * n + normal).normalized;
        }

        static void Accumulate(in Rigid b, float w, Vector3 p, Vector3 n, ref Vector3 dp, ref Vector3 dn)
        {
            dp += w * b.Stretch(p);
            dn += w * b.Stretch(n);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct SkinJob : IJobParallelFor
        {
            public int quality;
            [ReadOnly] public NativeArray<byte> modes;
            [ReadOnly] public NativeArray<BoneWeight> weights;
            [ReadOnly] public NativeArray<Rigid> palette;
            public NativeArray<Vector3> points, normals;

            public void Execute(int i)
            {
                byte mode = modes[i];
                if (mode == 3)
                    return; // sparse SDEF pass below
                var p = points[i];
                var n = normals[i];
                var w = weights[i];
                if (mode == 4)
                {
                    Qdef(w, palette, ref p, ref n);
                    points[i] = p;
                    normals[i] = n;
                    return;
                }
                var a = palette[w.boneIndex0];
                if (mode == 0 || quality == 1)
                {
                    points[i] = a.Point(p);
                    normals[i] = a.Direction(n).normalized;
                    return;
                }
                var b = palette[w.boneIndex1];
                var pos = a.Point(p) * w.weight0 + b.Point(p) * w.weight1;
                var dir = a.Direction(n) * w.weight0 + b.Direction(n) * w.weight1;
                if (mode == 2 && quality >= 4)
                {
                    var c = palette[w.boneIndex2];
                    var d = palette[w.boneIndex3];
                    pos += c.Point(p) * w.weight2 + d.Point(p) * w.weight3;
                    dir += c.Direction(n) * w.weight2 + d.Direction(n) * w.weight3;
                }
                if (mode == 2 && quality == 2)
                    pos /= w.weight0 + w.weight1;
                points[i] = pos;
                normals[i] = dir.normalized;
            }
        }

        SkinJob job;
        readonly PmxAsset.Sdef[] special;
        public NativeArray<Vector3> Points => job.points;
        public NativeArray<Vector3> Normals => job.normals;

        public MmdSkin(PmxAsset model, BoneWeight[] weights, int boneCount)
        {
            special = model.sdef;
            job.modes = new NativeArray<byte>(model.deform, Allocator.Persistent);
            job.weights = new NativeArray<BoneWeight>(weights, Allocator.Persistent);
            job.palette = new NativeArray<Rigid>(boneCount, Allocator.Persistent);
            job.points = new NativeArray<Vector3>(weights.Length, Allocator.Persistent);
            job.normals = new NativeArray<Vector3>(weights.Length, Allocator.Persistent);
        }

        public void Apply(Rigid[] palette, Vector3[] points, Vector3[] normals, int quality = 4)
        {
            job.quality = quality;
            job.palette.CopyFrom(palette);
            job.points.CopyFrom(points);
            job.normals.CopyFrom(normals);
            job.Schedule(points.Length, 256).Complete();
            foreach (var s in special)
            {
                var p = points[s.vertex];
                var n = normals[s.vertex];
                Sdef(s, palette, ref p, ref n);
                job.points[s.vertex] = p;
                job.normals[s.vertex] = n;
            }
        }

        public void Dispose()
        {
            job.modes.Dispose();
            job.weights.Dispose();
            job.palette.Dispose();
            job.points.Dispose();
            job.normals.Dispose();
        }
    }
}
