// unity command script run --file AgentScripts/Tests/MmdTests.cs --entry MMD.Tests.MmdTests.All
using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using MMD.Runtime.Assets;
using MMD.Editor.Readers;
using MMD.Editor.Importers;
using Object = UnityEngine.Object;

namespace MMD.Tests
{
    public static class MmdTests
    {
        static void Check(bool ok, string detail)
        {
            if (!ok)
                throw new InvalidDataException(detail);
        }

        static byte[] Model()
        {
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            void B(int x) => w.Write((byte)x);
            void Floats(int count)
            {
                for (int i = 1; i <= count; i++)
                    w.Write(i + 0.25f);
            }
            void Names()
            {
                w.Write(3);
                w.Write(Encoding.UTF8.GetBytes("猫"));
                w.Write(0);
            }
            w.Write(Encoding.ASCII.GetBytes("PMX "));
            w.Write(2.1f);
            w.Write(new byte[] { 9, 1, 4, 2, 1, 1, 1, 1, 1, 77 });
            Names();
            Names();
            w.Write(5);
            for (int i = 0; i < 5; i++)
            {
                Floats(24);
                B(i);
                B(0);
                if (i == 1 || i == 3)
                {
                    B(255);
                    w.Write(0.25f);
                }
                if (i == 2 || i == 4)
                {
                    B(0);
                    B(0);
                    B(0);
                    Floats(4);
                }
                if (i == 3)
                    Floats(9);
                w.Write(1f);
            }
            w.Write(0);
            w.Write(0);
            w.Write(1);
            Names();
            Floats(11);
            B(255);
            Floats(5);
            B(255);
            B(255);
            B(3);
            B(1);
            B(9);
            w.Write(0);
            w.Write(0);
            w.Write(1);
            Names();
            Floats(3);
            B(255);
            w.Write(-4);
            w.Write((ushort)0x3fbf);
            B(0);
            B(0);
            w.Write(-0.75f);
            Floats(9);
            w.Write(431);
            B(0);
            w.Write(12);
            w.Write(0.5f);
            w.Write(2);
            B(0);
            B(0);
            B(0);
            B(1);
            Floats(6);
            w.Write(11);
            for (int i = 0; i < 11; i++)
            {
                Names();
                B(2);
                B(i);
                w.Write(1);
                switch (i)
                {
                    case 0:
                    case 9:
                        B(1);
                        Floats(1);
                        break;
                    case 1:
                        w.Write((ushort)40000);
                        Floats(3);
                        break;
                    case 2:
                        B(0);
                        Floats(7);
                        break;
                    case 8:
                        B(255);
                        B(1);
                        Floats(28);
                        break;
                    case 10:
                        B(0);
                        B(1);
                        Floats(6);
                        break;
                    default:
                        w.Write((ushort)3);
                        Floats(4);
                        break;
                }
            }
            w.Write(1);
            Names();
            B(1);
            w.Write(2);
            B(0);
            B(0);
            B(1);
            B(9);
            w.Write(1);
            Names();
            B(255);
            B(1);
            w.Write((ushort)65534);
            B(2);
            Floats(14);
            B(2);
            w.Write(6);
            for (int i = 0; i < 6; i++)
            {
                Names();
                B(i);
                B(0);
                B(255);
                Floats(24);
            }
            w.Write(1);
            Names();
            B(1);
            B(0);
            B(1);
            w.Write((ushort)123);
            B(7);
            w.Write(2);
            w.Write(3);
            Floats(2);
            w.Write(4);
            Floats(18);
            for (int i = 1; i <= 4; i++)
                w.Write(i);
            Floats(3);
            w.Write(1);
            B(0);
            w.Write((ushort)3);
            B(1);
            w.Write(1);
            w.Write((ushort)4);
            B(99);
            return stream.ToArray();
        }

        static byte[] Motion(bool old)
        {
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            void Fixed(string text, int size)
            {
                var field = new byte[size];
                Encoding.GetEncoding(932).GetBytes(text).CopyTo(field, 0);
                w.Write(field);
            }
            void Key()
            {
                w.Write(1);
                w.Write(uint.MaxValue);
            }
            void Floats(int n)
            {
                for (int i = 0; i < n; i++)
                    w.Write(i + 0.5f);
            }
            void Curve(int n)
            {
                for (int i = 0; i < n; i++)
                    w.Write((byte)i);
            }
            Fixed("Vocaloid Motion Data " + (old ? "file" : "0002"), 30);
            Fixed("骨", old ? 10 : 20);
            w.Write(1);
            Fixed("全ての親", 15);
            w.Write(3);
            Floats(7);
            Curve(64);
            w.Write(1);
            Fixed("あ", 15);
            w.Write(10);
            Floats(1);
            if (old)
                return stream.ToArray();
            Key();
            Floats(7);
            Curve(24);
            w.Write(45);
            w.Write((byte)1);
            Key();
            Floats(6);
            Key();
            w.Write((byte)2);
            Floats(1);
            Key();
            w.Write((byte)0);
            w.Write(1);
            Fixed("左足ＩＫ", 20);
            w.Write((byte)1);
            w.Write(0x12345678);
            return stream.ToArray();
        }

        // Two skewed triangles sharing an edge, plus a mirrored island. Reference tangents
        // from Unity 6000.6 ModelImporter (FBX, CalculateMikk), in the original PMX order.
        static void TangentImport()
        {
            using var bytes = new MemoryStream();
            using var w = new BinaryWriter(bytes);
            w.Write(Encoding.ASCII.GetBytes("PMX "));
            w.Write(2.0f);
            w.Write(new byte[] { 8, 1, 0, 1, 1, 1, 1, 1, 1 });
            w.Write(new byte[16]); // Empty titles and comments.
            w.Write(7);
            void Vertex(float x, float y, float u, float v)
            {
                w.Write(x); w.Write(y); w.Write(0f);
                w.Write(0f); w.Write(0f); w.Write(1f);
                w.Write(u); w.Write(1 - v);
                w.Write((ushort)0); // BDEF1, bone 0.
                w.Write(1f);
            }
            Vertex(0, 0, 0, 0);
            Vertex(-1, 0, .75f, .25f);
            Vertex(-1, 2, 1, 1);
            Vertex(0, 1, 0, 1);
            Vertex(-2, 0, 1, 0);
            Vertex(-3, 0, 0, 0);
            Vertex(-3, 1, 0, 1);
            w.Write(9);
            w.Write(new byte[] { 0, 2, 1, 0, 3, 2, 4, 6, 5 });
            w.Write(0); // Textures.
            w.Write(1); // One material with no textures.
            w.Write(new byte[8 + 44 + 1 + 20]);
            w.Write(new byte[] { 255, 255, 0, 1, 0 });
            w.Write(0); w.Write(9);
            w.Write(1); // One root bone.
            w.Write(4); w.Write(Encoding.UTF8.GetBytes("root"));
            w.Write(new byte[4 + 12]);
            w.Write((byte)255);
            w.Write(new byte[4 + 2 + 12]);
            w.Write(new byte[16]); // No morphs, display frames, bodies or joints.

            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/MmdTangentTest.pmx");
            File.WriteAllBytes(path, bytes.ToArray());
            try
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                Check(mesh && mesh.vertexCount == 7, "PMX tangent fixture");
                var expected = new[] {
                    new Vector4(-.974724f, -.223410f, 0, -1), new Vector4(-.832050f, -.554700f, 0, -1),
                    new Vector4(-.998832f, -.048327f, 0, -1), new Vector4(-.707107f, .707107f, 0, -1),
                    new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1)
                };
                var actual = mesh.tangents;
                Check(actual.Length == expected.Length, "missing tangent channel");
                for (int i = 0; i < actual.Length; i++)
                    Check(Vector4.Distance(actual[i], expected[i]) < 1e-5f, $"FBX tangent {i}: {actual[i]}");
                var importer = (PmxImporter)AssetImporter.GetAtPath(path);
                importer.tangents = PmxImporter.TangentMode.None;
                EditorUtility.SetDirty(importer);
                importer.SaveAndReimport();
                mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                Check(mesh && mesh.vertexCount == 7 && mesh.tangents.Length == 0, "Tangents None");
                importer = (PmxImporter)AssetImporter.GetAtPath(path);
                importer.tangents = PmxImporter.TangentMode.Calculate;
                EditorUtility.SetDirty(importer);
                importer.SaveAndReimport();
                Check(AssetDatabase.LoadAssetAtPath<Mesh>(path).tangents.SequenceEqual(actual), "restored tangent channel");
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        public static string All()
        {
            var p = MmdReader.Parse<PmxAsset>(Model());
            try
            {
                Check(p.unknownTail.SequenceEqual(new byte[] { 99 }) && p.extraGlobals.Single() == 77 &&
                    p.warnings.Length == 3 && p.warnings.Any(x => x.Contains("40000")) && p.title.local == "猫", string.Join(" / ", p.warnings));
                Check(p.vertices[3].r1.z == 9.25f && p.vertices[4].weights.w == 4.25f &&
                    p.vertices[1].weights.y == 0.75f && p.extraUV[19].w == 24.25f, "deformation");
                Check(p.materials[0].toon == 9 && p.materials[0].texture == -1, "shared toon");
                var b = p.bones[0];
                Check(b.links[1].upper.z == 6.25f && b.axisZ.z == 9.25f && b.externalKey == 431 &&
                    b.inheritWeight == -0.75f && b.parent == -1, "bone");
                var m = p.morphs;
                Check(m[1].offsets[0].index == 40000 && m[8].offsets[0].index == -1 &&
                    m[8].offsets[0].toonTint.w == 28.25f && m[9].offsets[0].weight == 1.25f &&
                    m[10].offsets[0].torque.z == 6.25f && m[2].offsets[0].rotation.w == 7.25f, "morph");
                for (int i = 3; i <= 7; i++)
                    Check(m[i].offsets[0].uv.w == 4.25f, "UV");
                Check(p.displays[0].elements[1].index == 9 && p.rigidBodies[0].mask == 65534 &&
                    p.joints[5].angularSpring.z == 24.25f, "physics");
                var s = p.softBodies.Single();
                Check(s.pins.Single() == 4 && s.anchors.Single().nearMode == 1 && s.ssSplitCl == 18.25f &&
                    s.cIt == 4 && s.vst == 3.25f && s.ahr == 12.25f, "soft body");
            }
            finally { Object.DestroyImmediate(p); }
            foreach (bool old in new[] { true, false })
            {
                var v = MmdReader.Parse<VmdAsset>(Motion(old));
                try
                {
                    Check(v.sections == (old ? 2 : 6) && v.model == "骨" && v.bones[0].bone == "全ての親" &&
                        v.bones[0].interpolation[63] == 63 && v.bones[0].x.x1 == 0 && v.bones[0].y.y1 == 20 &&
                        v.bones[0].z.x2 == 40 && v.bones[0].r.y2 == 60 && v.morphs[0].weight == 0.5f, string.Join("/", v.warnings));
                    if (old)
                    {
                        Check(v.warnings.Length == 0, "legacy");
                        continue;
                    }
                    Check(v.cameras[0].frame == uint.MaxValue && v.cameras[0].interpolation[23] == 23 &&
                        v.cameras[0].viewAngle == 45 && v.lights[0].direction.z == 5.5f &&
                        v.shadows[0].mode == 2 && v.visibility[0].ik[0].bone == "左足ＩＫ" &&
                        v.unknownTail.Length == 4 && v.warnings.Length == 1, "motion");
                }
                finally { Object.DestroyImmediate(v); }
            }
            var broken = MmdReader.Parse<PmxAsset>(Model().Take(120).ToArray());
            Check(broken.warnings.Any(x => x.Contains("Incomplete")), "truncated");
            Object.DestroyImmediate(broken);
            TangentImport();
            return "PMX 2.0 FBX tangent parity, PMX 2.1, VMD 1/2, extensions and truncation passed";
        }
    }
}
