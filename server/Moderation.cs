using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OptiRelay
{
    internal static class Moderation
    {
        private static HashSet<string> words;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static void Load(string path)
        {
            var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadLines(path, Utf8))
            {
                string key = Fold(line);
                if (key.Length > 0) next.Add(key);
            }
            if (next.Count == 0) throw new InvalidDataException("词库为空");
            words = next;
        }

        private static string Fold(string value)
        {
            var result = new StringBuilder();
            foreach (char c in value.Normalize(NormalizationForm.FormKC))
            {
                if (char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ||
                    (c >= '!' && c <= '/') || (c >= ':' && c <= '@') || (c >= '{' && c <= '}')) continue;
                result.Append(c);
            }
            return result.ToString();
        }

        internal static string Check(string name)
        {
            if (words == null) return "ERR UNAVAILABLE";
            if (name.Length == 0) return "OK";
            if (name.Length > 12 || name != name.Trim() || name.Contains('|')) return "ERR INVALID";
            foreach (char c in name)
                if (char.IsControl(c) || c == '\u2028' || c == '\u2029') return "ERR INVALID";
            string key = Fold(name);
            if (key.Length == 0) return "ERR INVALID";
            for (int i = 0; i < key.Length; i++)
                for (int j = i + 1; j <= key.Length; j++)
                    if (words.Contains(key.Substring(i, j-i))) return "ERR SENSITIVE";
            return "OK";
        }

        internal static string DecodeAndCheck(string data, out string name)
        {
            name = "";
            if (data.Length > 128) return "ERR INVALID";
            try
            {
                name = Utf8.GetString(Convert.FromBase64String(data));
                if (name.Length == 0 && data.Length != 0) return "ERR INVALID";
                return Check(name);
            }
            catch (FormatException) { return "ERR INVALID"; }
            catch (ArgumentException) { return "ERR INVALID"; }
        }
    }
}
