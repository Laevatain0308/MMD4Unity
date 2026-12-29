using System;
using System.Collections.Generic;
using System.Text;
using MMD.Runtime.Assets;
using MMD.Runtime.Naming;

namespace MMD.Runtime.Animation
{
    // Build once per model. NFKC is a secondary lookup key, never a stored name.
    public sealed class MmdTrackLookup
    {
        sealed class Keys
        {
            readonly Dictionary<string, int> ids = new Dictionary<string, int>(StringComparer.Ordinal);
            readonly Dictionary<string, List<int>> conflicts = new Dictionary<string, List<int>>(StringComparer.Ordinal);

            public void Add(string key, int id)
            {
                if (ids.TryAdd(key, id) || ids[key] == id)
                    return;
                if (!conflicts.TryGetValue(key, out var matches))
                {
                    matches = new List<int> { ids[key] };
                    conflicts.Add(key, matches);
                    ids[key] = -1;
                }
                if (!matches.Contains(id))
                    matches.Add(id);
            }

            // An ambiguous hit stops lookup at this level.
            public bool TryFind(string key, out int id, out IReadOnlyList<int> ambiguous)
            {
                ambiguous = Array.Empty<int>();
                if (!ids.TryGetValue(key, out id))
                    return false;
                if (id < 0)
                    ambiguous = conflicts[key];
                return true;
            }

            public IEnumerable<string> Diagnostics(string channel, string level)
            {
                foreach (var pair in conflicts)
                    yield return $"{channel}: ambiguous {level} key '{pair.Key}' (PMX indices {string.Join(", ", pair.Value)}).";
            }
        }

        static string MorphKey(string normalized)
        {
            const string small = "ぁぃぅぇぉっゃゅょゎゕゖ", large = "あいうえおつやゆよわかけ";
            var chars = normalized.ToCharArray();
            bool japanese = false;
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (c >= 'ァ' && c <= 'ヶ')
                    c = (char)(c - ('ァ' - 'ぁ'));
                if ((c >= 'ぁ' && c <= 'ゖ') || (c >= '一' && c <= '鿿'))
                    japanese = true;
                int k = small.IndexOf(c);
                chars[i] = k < 0 ? c : large[k];
            }
            // Leave Latin words and internal letters alone.
            if (japanese)
            {
                if (chars[^1] == 'L')
                    chars[^1] = '左';
                else if (chars[^1] == 'R')
                    chars[^1] = '右';
            }
            return new string(chars);
        }

        sealed class Index
        {
            readonly Keys exact = new Keys(), normalized = new Keys();
            readonly Keys spelling;

            public Index(bool morph = false)
            {
                if (morph)
                    spelling = new Keys();
            }

            public void Add(string name, int id)
            {
                exact.Add(name, id);
                string key = name.Normalize(NormalizationForm.FormKC);
                normalized.Add(key, id);
                spelling?.Add(MorphKey(key), id);
            }

            public int Find(string name, out IReadOnlyList<int> ambiguous)
            {
                ambiguous = Array.Empty<int>();
                if (string.IsNullOrEmpty(name))
                    return -1;
                if (exact.TryFind(name, out int id, out ambiguous))
                    return id;
                string key = name.Normalize(NormalizationForm.FormKC);
                if (normalized.TryFind(key, out id, out ambiguous))
                    return id;
                if (spelling != null && spelling.TryFind(MorphKey(key), out id, out ambiguous))
                    return id;
                return -1;
            }

            public IEnumerable<string> Diagnostics(string channel)
            {
                foreach (var note in normalized.Diagnostics(channel, "NFKC"))
                    yield return note;
                if (spelling != null)
                    foreach (var note in spelling.Diagnostics(channel, "spelling"))
                        yield return note;
            }
        }

        readonly Index bones = new Index(), morphs = new Index(morph: true), ik = new Index();

        public MmdTrackLookup(PmxAsset p)
        {
            for (int i = 0; i < p.boneNames.Length; i++)
            {
                bones.Add(p.boneNames[i], i);
                if ((p.bones[i].flags & 32) == 0)
                    continue;
                ik.Add(p.boneNames[i], i);
                // A VMD using the entire IK field can address a longer original name.
                string original = p.bones[i].names.local;
                if (MmdNameCodec.Cp932.TryEncode(original, out var bytes) && bytes.Length > 15 && bytes.Length <= 20)
                    ik.Add(original, i);
            }
            for (int i = 0; i < p.morphNames.Length; i++)
                morphs.Add(p.morphNames[i], i);
        }

        public IEnumerable<string> Diagnostics()
        {
            foreach (var note in bones.Diagnostics("bone"))
                yield return note;
            foreach (var note in morphs.Diagnostics("morph"))
                yield return note;
            foreach (var note in ik.Diagnostics("IK"))
                yield return note;
        }

        public int Bone(string name) => bones.Find(name, out _);
        public int Morph(string name) => morphs.Find(name, out _);
        public int IK(string name) => ik.Find(name, out _);
        public int Bone(string name, out IReadOnlyList<int> ambiguous) => bones.Find(name, out ambiguous);
        public int Morph(string name, out IReadOnlyList<int> ambiguous) => morphs.Find(name, out ambiguous);
        public int IK(string name, out IReadOnlyList<int> ambiguous) => ik.Find(name, out ambiguous);
    }
}
