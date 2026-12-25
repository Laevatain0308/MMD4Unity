using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MMD.Editor.Naming
{
    // Editor only. OpenCC s2t (phrases before single characters), then t2jp.
    internal sealed class NameConversion
    {
        const string Dir = "OpenCC/";
        static readonly string[] RelativeFiles = { Dir + "STPhrases.txt", Dir + "STCharacters.txt", Dir + "JPVariants.txt" };
        internal static IEnumerable<string> Files
        {
            get
            {
                foreach (string relative in RelativeFiles)
                {
                    string assetPath = MmdPluginPaths.AssetPath(relative);
                    if (!string.IsNullOrEmpty(assetPath))
                        yield return assetPath;
                }
            }
        }
        readonly Dictionary<string, string> phrases = new Dictionary<string, string>();
        readonly Dictionary<string, string> simplified = new Dictionary<string, string>();
        readonly Dictionary<string, string> japanese = new Dictionary<string, string>();
        readonly int longest;

        public NameConversion()
        {
            var maps = new[] { phrases, simplified, japanese };
            for (int i = 0; i < maps.Length; i++)
                foreach (string line in File.ReadLines(MmdPluginPaths.FullPath(RelativeFiles[i])))
                {
                    var pair = line.Split('\t');
                    if (pair.Length != 2)
                        continue;
                    maps[i][pair[0]] = pair[1].Split(' ')[0];
                    if (i == 0)
                        longest = Math.Max(longest, pair[0].Length);
                }
        }

        static string Characters(string text, Dictionary<string, string> map)
        {
            var output = new StringBuilder();
            for (int i = 0; i < text.Length;)
            {
                int size = char.IsSurrogatePair(text, i) ? 2 : 1;
                string key = text.Substring(i, size);
                output.Append(map.TryGetValue(key, out var value) ? value : key);
                i += size;
            }
            return output.ToString();
        }

        // Match longest phrases first, leftmost on ties. Never convert a matched
        // phrase a second time in the same group.
        public string Convert(string text)
        {
            var spans = new SortedDictionary<int, string>();
            var used = new bool[text.Length];
            for (int n = Math.Min(longest, text.Length); n >= 2; n--)
                for (int i = 0; i + n <= text.Length; i++)
                {
                    if (used[i] || used[i + n - 1] || !phrases.TryGetValue(text.Substring(i, n), out var value))
                        continue;
                    spans.Add(i, value);
                    for (int j = i; j < i + n; j++)
                        used[j] = true;
                }
            var output = new StringBuilder();
            for (int i = 0; i < text.Length;)
            {
                if (spans.TryGetValue(i, out var phrase))
                    output.Append(phrase);
                if (used[i])
                {
                    i++;
                    continue;
                }
                int start = i++;
                while (i < text.Length && !used[i])
                    i++;
                output.Append(Characters(text.Substring(start, i - start), simplified));
            }
            return Characters(output.ToString(), japanese);
        }
    }
}
