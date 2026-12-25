using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MMD.Runtime.Assets;
using MMD.Runtime.Animation;
using MMD.Runtime.Naming;

namespace MMD.Editor.Naming
{
    public enum VmdEncoding
    {
        CP932 = 932, UTF8 = 65001, GBK = 936, Korean = 949, Big5 = 950
    }

    public static class MmdNames
    {
        public static void Model(PmxAsset p)
        {
            var notes = new List<string>();
            var converter = new Lazy<NameConversion>();
            string[] Build(string[] names, IEnumerable<int> order, bool morph)
            {
                string label = morph ? "morph" : "bone";
                var output = new string[names.Length];
                var used = new HashSet<string>(StringComparer.Ordinal);
                var repeated = new HashSet<string>(names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key));
                var codec = MmdNameCodec.Cp932;
                foreach (int index in order)
                {
                    string name = names[index];
                    bool duplicate = used.Contains(name) || (!morph && repeated.Contains(name));
                    bool encodable = codec.TryEncode(name, out var bytes);
                    string reason = "";
                    if (duplicate || !encodable || bytes.Length > 15)
                    {
                        reason = duplicate ? "duplicate" : !encodable ? "encoding or empty" : "over 15 bytes";
                        var prefix = new StringBuilder();
                        int length = 0;
                        foreach (char c in converter.Value.Convert(name))
                        {
                            if (!codec.TryEncode(c.ToString(), out var encoded))
                                continue;
                            if (length + encoded.Length > 15)
                                break;
                            prefix.Append(c);
                            length += encoded.Length;
                        }
                        if (prefix.Length == 0)
                            prefix.Append(label);
                        name = prefix.ToString();
                        for (int number = 2; used.Contains(name); number++)
                        {
                            string suffix = number.ToString(CultureInfo.InvariantCulture);
                            while (codec.TryEncode(prefix.ToString(), out var b) && b.Length + suffix.Length > 15)
                                prefix.Length--;
                            name = prefix.ToString() + suffix;
                            reason = "name collision";
                        }
                    }
                    used.Add(name);
                    output[index] = name;
                    if (name != names[index] || duplicate)
                        notes.Add($"{label} #{index} {names[index]} → {name} ({reason})");
                }
                return output;
            }
            p.boneNames = Build(p.bones.Select(b => b.names.local).ToArray(), Enumerable.Range(0, p.bones.Length), false);
            // mmd_tools Fix Morph Issues iterates collections, not global PMX order.
            int Rank(int i) => p.morphs[i].type switch
            {
                1 => 0,
                0 => 1,
                2 => 2,
                8 => 3,
                >= 3 and <= 7 => 4,
                _ => 5
            };
            p.morphNames = Build(p.morphs.Select(m => m.names.local).ToArray(),
                Enumerable.Range(0, p.morphs.Length).OrderBy(Rank), true);
            notes.AddRange(new MmdTrackLookup(p).Diagnostics());
            p.nameDiagnostics = notes.ToArray();
        }

        public static void Motion(VmdAsset v, MmdNameCodec codec, bool fullIk)
        {
            var notes = new List<string>();
            var bones = new Tracks("bone", codec, notes);
            var morphs = new Tracks("morph", codec, notes);
            var ik = new Tracks("IK", codec, notes);
            for (int i = 0; i < v.bones.Length; i++)
                bones.Add(v.BoneField(i), i, v.bones[i].frame);
            for (int i = 0; i < v.morphs.Length; i++)
                morphs.Add(v.MorphField(i), i, v.morphs[i].frame);
            for (int i = 0; i < v.visibility.Length; i++)
                for (int j = 0; j < v.visibility[i].ik.Length; j++)
                    ik.Add(v.IkField(i, j), i, v.visibility[i].frame, j, fullIk ? 20 : 15);
            v.boneTracks = bones.Finish();
            v.morphTracks = morphs.Finish();
            v.ikTracks = ik.Finish();
            v.nameDiagnostics = notes.ToArray();
        }

        sealed class Tracks
        {
            readonly string label;
            readonly MmdNameCodec codec;
            readonly List<string> notes;
            readonly Dictionary<(ulong, ulong, uint, int), int> ids = new Dictionary<(ulong, ulong, uint, int), int>();
            readonly List<VmdAsset.Track> tracks = new List<VmdAsset.Track>();
            readonly List<List<(uint frame, int index, int sub)>> keys = new List<List<(uint, int, int)>>();

            public Tracks(string label, MmdNameCodec codec, List<string> notes)
            {
                this.label = label;
                this.codec = codec;
                this.notes = notes;
            }

            public void Add(ReadOnlySpan<byte> field, int index, uint frame, int sub = -1, int width = 15)
            {
                // Group by original significant bytes, including the IK suffix. Ignore padding.
                int end = field.Slice(1).IndexOf((byte)0);
                var raw = end < 0 ? field : field.Slice(0, end + 1);
                ulong a = 0, b = 0;
                uint c = 0;
                int i = 0;
                for (; i < raw.Length && i < 8; i++)
                    a = (a << 8) | raw[i];
                for (; i < raw.Length && i < 16; i++)
                    b = (b << 8) | raw[i];
                for (; i < raw.Length; i++)
                    c = (c << 8) | raw[i];
                var id = (a, b, c, raw.Length);
                if (!ids.TryGetValue(id, out int slot))
                {
                    slot = tracks.Count;
                    ids.Add(id, slot);
                    string hex = BitConverter.ToString(raw.ToArray()).Replace("-", "");
                    string name = codec.Decode(raw.Slice(0, Math.Min(raw.Length, width)), out bool valid);
                    if (raw.Length > width)
                        notes.Add($"{label} {hex}: comparing first {width} bytes");
                    if (!valid || raw[0] == 0)
                    {
                        notes.Add($"{label} {hex}: invalid name, unresolved");
                        name = "";
                    }
                    tracks.Add(new VmdAsset.Track { name = name, sourceHex = hex });
                    keys.Add(new List<(uint, int, int)>());
                }
                keys[slot].Add((frame, index, sub));
            }

            public VmdAsset.Track[] Finish()
            {
                for (int i = 0; i < tracks.Count; i++)
                {
                    var ordered = keys[i].OrderBy(k => k.frame).ToArray();
                    tracks[i].indices = ordered.Select(k => k.index).ToArray();
                    tracks[i].switchIndices = label == "IK" ? ordered.Select(k => k.sub).ToArray() : Array.Empty<int>();
                }
                foreach (var group in tracks.Where(t => t.name.Length > 0).GroupBy(t => t.name).Where(g => g.Count() > 1))
                {
                    notes.Add($"{label} {group.Key}: multiple source tracks, unresolved: " + string.Join(", ", group.Select(t => t.sourceHex)));
                    foreach (var t in group)
                        t.name = "";
                }
                return tracks.ToArray();
            }
        }
    }
}
