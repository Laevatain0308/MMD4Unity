using System;
using System.Collections.Generic;
using System.Text;

namespace MMD.Runtime.Naming
{
    // Unity Mono's I18N.CJK can return '?' or '・' even with ExceptionFallback.
    // Reject non-round-tripping mappings rather than binding unrelated Unicode names.
    public sealed class MmdNameCodec
    {
        static readonly string Map = Encoding.Unicode.GetString(Convert.FromBase64String(Cp932Table.Data));
        static readonly Dictionary<char, ushort> Reverse = BuildReverse();
        public static readonly MmdNameCodec Cp932 = new MmdNameCodec(932);
        readonly Encoding other;

        public MmdNameCodec(int codePage)
        {
            if (codePage == 932)
                return;
            if (codePage != 65001 && codePage != 936 && codePage != 949 && codePage != 950)
                throw new ArgumentOutOfRangeException(nameof(codePage));
            other = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }

        static Dictionary<char, ushort> BuildReverse()
        {
            var reverse = new Dictionary<char, ushort>(9500);
            for (int i = 0; i < Map.Length; i++)
            {
                if (Map[i] == '\ufffd')
                    continue;
                int row = (i - 256) / 189;
                int lead = row < 31 ? 129 + row : 224 + row - 31;
                int code = i < 256 ? i : (lead << 8) | (64 + (i - 256) % 189);
                reverse.TryAdd(Map[i], (ushort)code);
            }
            return reverse;
        }

        public bool TryEncode(string text, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(text) || text.IndexOf('\0') >= 0)
                return false;
            if (other != null)
            {
                try
                {
                    var encoded = other.GetBytes(text);
                    if (other.GetString(encoded) != text)
                        return false;
                    bytes = encoded;
                    return true;
                }
                catch (ArgumentException) { return false; }
            }
            int count = 0;
            foreach (char c in text)
            {
                if (!Reverse.TryGetValue(c, out ushort code))
                    return false;
                count += code < 256 ? 1 : 2;
            }
            bytes = new byte[count];
            int pos = 0;
            foreach (char c in text)
            {
                ushort code = Reverse[c];
                if (code >= 256)
                    bytes[pos++] = (byte)(code >> 8);
                bytes[pos++] = (byte)code;
            }
            return true;
        }

        // The returned string is for display only. A replacement never becomes a lookup key.
        public string Decode(ReadOnlySpan<byte> data, out bool valid)
        {
            valid = true;
            if (other != null)
            {
                try
                {
                    string decoded = other.GetString(data);
                    valid = data.SequenceEqual(other.GetBytes(decoded));
                    return decoded;
                }
                catch (ArgumentException) { valid = false; return "\ufffd"; }
            }
            Span<char> chars = stackalloc char[30];
            if (data.Length > chars.Length)
                throw new ArgumentOutOfRangeException(nameof(data));
            int size = 0;
            for (int i = 0; i < data.Length; i++)
            {
                byte lead = data[i];
                char c = Map[lead];
                if (c == '\ufffd' && i + 1 < data.Length)
                {
                    int row = lead < 160 ? lead - 129 : lead - 224 + 31;
                    int trail = data[i + 1] - 64;
                    if ((uint)trail < 189)
                    {
                        c = Map[256 + row * 189 + trail];
                        if (c != '\ufffd')
                            i++;
                    }
                }
                if (c == '\ufffd')
                    valid = false;
                chars[size++] = c;
            }
            return new string(chars.Slice(0, size));
        }
    }
}
