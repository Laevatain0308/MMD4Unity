// unity command script run --file AgentScripts/Tests/MmdNameTests.cs --entry MMD.Tests.MmdNameTests.All
using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using MMD.Runtime.Assets;
using MMD.Runtime.Animation;
using MMD.Editor.Readers;
using MMD.Runtime.Naming;
using MMD.Editor.Naming;
using Object = UnityEngine.Object;

namespace MMD.Tests
{
    public static class MmdNameTests
    {
        static void Check(bool ok, string detail)
        {
            if (!ok)
                throw new InvalidDataException(detail);
        }
        static byte[] J(string s)
        {
            Check(MmdNameCodec.Cp932.TryEncode(s, out var b), "encoding " + s);
            return b;
        }

        static byte[] Motion(byte[][] bones, byte[][] morphs, byte[][] ik, bool old = false)
        {
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            void Field(byte[] b, int width)
            {
                w.Write(b, 0, Math.Min(width, b.Length));
                if (b.Length < width)
                    w.Write(new byte[width - b.Length]);
            }
            Field(J("Vocaloid Motion Data " + (old ? "file" : "0002")), 30);
            Field(J("Test"), old ? 10 : 20);
            w.Write(bones.Length);
            foreach (var name in bones)
            {
                Field(name, 15);
                w.Write(new byte[96]);
            }
            w.Write(morphs.Length);
            foreach (var name in morphs)
            {
                Field(name, 15);
                w.Write(0);
                w.Write(1f);
            }
            w.Write(0);
            w.Write(0);
            w.Write(0);
            w.Write(2);
            for (int k = 0; k < 2; k++)
            {
                w.Write(k);
                w.Write((byte)1);
                w.Write(k + ik.Length);
                if (k != 0)
                {
                    Field(J("NoIK"), 20);
                    w.Write((byte)1);
                }
                foreach (var name in ik)
                {
                    Field(name, 20);
                    w.Write((byte)0);
                }
            }
            return stream.ToArray();
        }

        static PmxAsset.Bone Bone(string local, string english = "", bool ik = false) => new PmxAsset.Bone
        {
            names = new PmxAsset.Names { local = local, english = english },
            flags = (ushort)(ik ? 32 : 0)
        };
        static PmxAsset.Morph Morph(string local) => new PmxAsset.Morph { names = new PmxAsset.Names { local = local } };

        static void Ambiguity()
        {
            var p = ScriptableObject.CreateInstance<PmxAsset>();
            var v = MmdReader.Parse<VmdAsset>(Motion(new[] { J("左足IK"), J("左足ＩＫ") }, new[] { J("A1"), J("Ａ１") }, Array.Empty<byte[]>()));
            try
            {
                p.bones = new[] { Bone("左足IK", "", true), Bone("左足ＩＫ", "", true) };
                p.morphs = new[] { Morph("A1"), Morph("Ａ１") };
                MmdNames.Model(p);
                var lookup = new MmdTrackLookup(p);
                Check(v.boneTracks.Select(t => lookup.Bone(t.name)).SequenceEqual(new[] { 0, 1 }) &&
                    v.morphTracks.Select(t => lookup.Morph(t.name)).SequenceEqual(new[] { 0, 1 }), "separate exact tracks");
                Check(lookup.IK("左足ＩＫ", out var exact) == 1 && exact.Count == 0, "exact wins");
                Check(lookup.Bone("左足IＫ", out var bones) == -1 && bones.SequenceEqual(new[] { 0, 1 }) &&
                    lookup.IK("左足ＩK", out var ik) == -1 && ik.Count == 2 &&
                    lookup.Morph("Ａ1", out var morphs) == -1 && morphs.Count == 2, "ambiguous fallback");
                Check(p.nameDiagnostics.Count(n => n.Contains("ambiguous NFKC")) == 3, "PMX diagnostics");
                Check(lookup.Morph("a1", out var missing) == -1 && missing.Count == 0, "case-sensitive miss");
            }
            finally { Object.DestroyImmediate(v); Object.DestroyImmediate(p); }
        }

        static void MorphSpelling()
        {
            var p = ScriptableObject.CreateInstance<PmxAsset>();
            try
            {
                p.bones = new[] { Bone("じと目", "", true) };
                p.morphs = new[]{Morph("ウィンク２右"),Morph("じと目"),Morph("怒り左"),Morph("はぅR"),
                    Morph("にこり"),Morph("COLOR"),Morph("困る左"),Morph("困るL")};
                MmdNames.Model(p);
                var lookup = new MmdTrackLookup(p);
                Check(lookup.Morph("ウインク2右") == 0 && lookup.Morph("ｳｲﾝｸ２Ｒ") == 0 &&
                    lookup.Morph("ジト目") == 1 && lookup.Morph("怒りL") == 2 && lookup.Morph("はう右") == 3, "kana and side");
                Check(lookup.Morph("にっこり") == -1 && lookup.Morph("怒り2L") == -1 &&
                    lookup.Morph("COLO右") == -1 && lookup.Morph("怒りl") == -1, "preserve letters and digits");
                Check(lookup.Morph("困る左") == 6 && lookup.Morph("困るＬ") == 7, "exact and NFKC before spelling");
                Check(lookup.Morph("困ルL", out var ids) == -1 && ids.SequenceEqual(new[] { 6, 7 }) &&
                    p.nameDiagnostics.Any(n => n.Contains("ambiguous spelling")), "spelling ambiguity");
                Check(lookup.Bone("ジト目") == -1 && lookup.IK("ジト目") == -1, "morph only");
            }
            finally { Object.DestroyImmediate(p); }
        }

        public static string All()
        {
            Ambiguity();
            MorphSpelling();
            var p = ScriptableObject.CreateInstance<PmxAsset>();
            const string stem = "123456789012345";
            p.bones = new[]{Bone("头发A😀","Hair"),Bone("한글"),Bone("左親指２"),Bone(stem+"A","",true),
                Bone(stem+"B","",true),Bone("上半身２"),Bone("上半身"),Bone("左足IK","",true)};
            p.morphs = new[] { Morph("Earphone switch A"), Morph("Earphone switch B"), Morph("ウィンク２右"), Morph("😀") }
                .Concat(Enumerable.Repeat(Morph("あいうえおかきX"), 11)).ToArray();
            p.morphs[0].type = 8;
            p.morphs[1].type = 1;
            var raw = Motion(new[]{new byte[]{65,0,253},J("A"),new byte[]{0x81},new byte[]{0x82},
                new byte[]{0,66,63},J("右つま先ＩＫ調整")}, new[] { J("ｳｨﾝｸ２右") }, new[] { J(stem + "A"), J(stem + "B") }, true);
            BitConverter.GetBytes(10).CopyTo(raw, 44 + 15);
            var original = raw.ToArray();
            var v = MmdReader.Parse<VmdAsset>(raw);
            var full = MmdReader.Parse<VmdAsset>(raw, VmdEncoding.CP932, true);
            try
            {
                MmdNames.Model(p);
                Check(p.bones[0].names.english == "Hair" && p.bones[0].names.local == "头发A😀" &&
                    p.boneNames.SequenceEqual(new[] { "頭髪A", "bone", "左親指２", stem, "123456789012342", "上半身２", "上半身", "左足IK" }), "repair " + string.Join(",", p.boneNames));
                Check(p.morphNames[0] == "Earphone switc2" && p.morphNames[1] == "Earphone switch" &&
                    p.morphNames[3] == "morph" && p.morphNames.Last() == "あいうえおか11", "order/suffix " + string.Join(",", p.morphNames));
                Check(p.morphNames.Distinct().Count() == p.morphs.Length && p.morphNames.All(n => J(n).Length <= 15), "unique");
                var lookup = new MmdTrackLookup(p);
                Check(p.morphNames[2] == "ウィンク２右" && v.morphTracks.Single().name == "ｳｨﾝｸ２右" &&
                    lookup.Morph(v.morphTracks.Single().name) == 2, "NFKC comparison only");
                Check(lookup.Bone("上半身2") == 5 && lookup.IK("左足ＩＫ") == 7 && lookup.Bone("左親指2") == 2, "unique NFKC");
                Check(v.boneTracks.Length == 5 && v.boneTracks[0].indices.SequenceEqual(new[] { 1, 0 }) &&
                    v.boneTracks.Skip(1).All(t => t.name == "") && v.BoneField(0)[2] == 253, "sparse keys and invalid bytes");
                Check(v.ikTracks.Take(2).All(t => t.name == "") && v.IkField(1, 2)[15] == 66, "IK 15 collision");
                Check(lookup.IK(full.ikTracks[1].name) == 4 && full.ikTracks[1].switchIndices.SequenceEqual(new[] { 1, 2 }), "IK 20");
                Check(raw.SequenceEqual(original), "raw data changed");
            }
            finally { Object.DestroyImmediate(v); Object.DestroyImmediate(full); Object.DestroyImmediate(p); }
            foreach (var sample in new[]{(936,"你",new byte[]{0xc4,0xe3}),(949,"한글",new byte[]{0xc7,0xd1,0xb1,0xdb}),
                (950,"測試",new byte[]{0xb4,0xfa,0xb8,0xd5}),(65001,"你",Encoding.UTF8.GetBytes("你"))})
            {
                var motion = MmdReader.Parse<VmdAsset>(Motion(new[] { sample.Item3 }, Array.Empty<byte[]>(), Array.Empty<byte[]>()), (VmdEncoding)sample.Item1);
                try
                {
                    Check(motion.boneTracks.Single().name == sample.Item2, "codepage " + sample.Item1);
                }
                finally { Object.DestroyImmediate(motion); }
            }
            return "Exact precedence, NFKC ambiguity, morph spelling, OpenCC, suffixes, morph order, sparse keys, invalid fields, IK 15/20, encodings passed";
        }
    }
}
