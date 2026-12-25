using System;
using UnityEngine;
using MMD.Runtime.Assets;
using MMD.Runtime.Animation;
using Object = UnityEngine.Object;

namespace MMD.Tests
{
    public static class MmdAnimationTests
    {
        static void Check(bool ok, string detail)
        {
            if (!ok)
                throw new Exception(detail);
        }

        static void Near(Vector3 actual, Vector3 expected, string detail)
            => Check((actual - expected).magnitude < .0001f, $"{detail} {actual} != {expected}");

        static void Sparse(VmdAsset v)
        {
            var bytes = new byte[64];
            bytes[2] = 255;
            bytes[3] = 255;
            for (int i = 0; i < 4; i++)
            {
                bytes[16 * i] = 0;
                bytes[16 * i + 4] = (byte)(i == 1 ? 127 : 0);
                bytes[16 * i + 8] = 127;
                bytes[16 * i + 12] = (byte)(i == 0 || i == 3 ? 0 : 127);
            }
            var end = new VmdAsset.BoneKey
            {
                frame = 1000010,
                translation = Vector3.one * 8,
                rotation = new Vector4(0, 0, 1, 0),
                x = new(bytes, 0),
                y = new(bytes, 16),
                z = new(bytes, 32),
                r = new(bytes, 48)
            };
            var start = new VmdAsset.BoneKey { frame = 10, rotation = new Vector4(0, 0, 0, 1) };
            var duplicate = end;
            duplicate.translation = Vector3.one * 100;
            v.bones = new[] { duplicate, start, end };
            var track = new VmdAsset.Track { indices = new[] { 1, 0, 2 } };
            MmdSampler.Bone(v, track, 500010, out var p, out var q);
            Near(p, new Vector3(1, 7, 4), "independent curves");
            Check(Mathf.Abs(Quaternion.Angle(q, Quaternion.identity) - 22.5f) < .01f, "Slerp");
            MmdSampler.Bone(v, track, -.5, out p, out _);
            Near(p, Vector3.zero, "before");
            MmdSampler.Bone(v, track, 1000010, out p, out _);
            Near(p, end.translation, "duplicate");
            MmdSampler.Bone(v, track, double.MaxValue, out p, out _);
            Near(p, end.translation, "after");
            v.morphs = new[]{
                new VmdAsset.MorphKey {frame=10,weight=1},new VmdAsset.MorphKey {frame=9},
                new VmdAsset.MorphKey {frame=10,weight=.5f}
            };
            Check(MmdSampler.Morph(v, track, 9.5) == .25f, "fractional frame");
            v.visibility = new[] { new VmdAsset.VisibilityKey { frame = 10, ik = new[] { new VmdAsset.Switch() } } };
            var ik = new VmdAsset.Track { indices = new[] { 0 }, switchIndices = new[] { 0 } };
            Check(MmdSampler.IK(v, ik, 9.99) && !MmdSampler.IK(v, ik, 10), "IK step");
        }

        static void Skin(PmxAsset model)
        {
            var a = new MmdSkin.Rigid(Quaternion.identity, Vector3.zero);
            var b = new MmdSkin.Rigid(Quaternion.AngleAxis(90, Vector3.forward), new Vector3(2, 0, 0));
            var palette = new[] { a, b, a, b };
            var two = new BoneWeight { weight0 = .5f, weight1 = .5f, boneIndex1 = 1 };
            var four = new BoneWeight { weight0 = .25f, weight1 = .25f, weight2 = .25f, weight3 = .25f, boneIndex1 = 1, boneIndex2 = 2, boneIndex3 = 3 };
            var weights = new[] { new BoneWeight { weight0 = 1, boneIndex0 = 1 }, two, four, two, four };
            model.deform = new byte[] { 0, 1, 2, 3, 4 };
            model.sdef = new[] { new PmxAsset.Sdef { vertex = 3, a = 0, b = 1, weight = .5f, c = Vector3.right, r0 = Vector3.right, r1 = Vector3.left } };
            var points = new Vector3[5];
            var normals = new Vector3[5];
            Array.Fill(points, Vector3.right * 2);
            Array.Fill(normals, Vector3.right);
            using var skin = new MmdSkin(model, weights, palette.Length);
            skin.Apply(palette, points, normals);
            skin.Points.CopyTo(points);
            skin.Normals.CopyTo(normals);
            Near(points[0], new Vector3(2, 2, 0), "BDEF1");
            Near(points[1], new Vector3(2, 1, 0), "BDEF2");
            Near(points[2], points[1], "BDEF4");
            var diag = new Vector3(1, 1, 0).normalized;
            Near(points[3], new Vector3(1.75f, .25f, 0) + diag, "SDEF C/R");
            Near(normals[3], diag, "SDEF normal");
            // Identity and 90 degrees around (1,1) blend into 45 degrees around the same pivot.
            Near(points[4], new Vector3(1 + Mathf.Sqrt(2), 1, 0), "QDEF pivot");
            Near(normals[4], diag, "QDEF normal");
            palette[1] = new MmdSkin.Rigid(new Quaternion(0, 0, -b.rotation.z, -b.rotation.w), b.offset);
            var expected = points[4];
            points[4] = Vector3.right * 2;
            skin.Apply(palette, points, normals);
            Near(skin.Points[4], expected, "QDEF hemisphere");
        }

        public static string All()
        {
            var v = ScriptableObject.CreateInstance<VmdAsset>();
            var p = ScriptableObject.CreateInstance<PmxAsset>();
            try
            {
                Sparse(v);
                Skin(p);
            }
            finally { Object.DestroyImmediate(v); Object.DestroyImmediate(p); }
            return "Sparse sampling, duplicate keys, IK and five skinning modes passed";
        }
    }
}
