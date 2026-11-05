using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Zr.Keyboard
{
    /// Just enough JSON for the language pack and the keyboard's own files: objects become
    /// Dictionary<string, object>, arrays List<object>, numbers double. Its own, because the engine runs without
    /// Unity in its tests (JsonUtility can't read arrays of pairs or free-form objects anyway).
    public static class KeyboardJson
    {
        public static object Parse(string text)
        {
            int i = 0;
            object v = Value(text, ref i);
            Space(text, ref i);
            if (i != text.Length)
                throw new FormatException($"JSON: trailing text at {i}");
            return v;
        }

        /// `[["word", count], ...]`, the lexicon's shape, read straight into pairs: the generic parse boxes 30k
        /// lists and numbers, which is most of curating's time (the 300 ms budget). Throws on any other shape.
        public static List<(string Word, double Count)> Pairs(string s)
        {
            var result = new List<(string, double)>(32768);
            int i = 0;
            Space(s, ref i);
            Expect(s, ref i, '[');
            Space(s, ref i);
            if (Peek(s, i) == ']')
                return result;
            while (true)
            {
                Space(s, ref i);
                Expect(s, ref i, '[');
                Space(s, ref i);
                string word = Str(s, ref i);
                Space(s, ref i);
                Expect(s, ref i, ',');
                Space(s, ref i);
                int start = i;
                while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0)
                    i++;
                if (start == i)
                    throw new FormatException($"JSON: expected a number at {i}");
                double count = double.Parse(s.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
                Space(s, ref i);
                Expect(s, ref i, ']');
                result.Add((word, count));
                Space(s, ref i);
                if (Peek(s, i) == ',') { i++; continue; }
                Expect(s, ref i, ']');
                Space(s, ref i);
                if (i != s.Length)
                    throw new FormatException($"JSON: trailing text at {i}");
                return result;
            }
        }

        static object Value(string s, ref int i)
        {
            Space(s, ref i);
            if (i >= s.Length)
                throw new FormatException("JSON: unexpected end");
            switch (s[i])
            {
                case '{':
                {
                    var o = new Dictionary<string, object>();
                    i++;
                    Space(s, ref i);
                    if (Peek(s, i) == '}') { i++; return o; }
                    while (true)
                    {
                        Space(s, ref i);
                        string key = Str(s, ref i);
                        Space(s, ref i);
                        Expect(s, ref i, ':');
                        o[key] = Value(s, ref i);
                        Space(s, ref i);
                        if (Peek(s, i) == ',') { i++; continue; }
                        Expect(s, ref i, '}');
                        return o;
                    }
                }
                case '[':
                {
                    var a = new List<object>();
                    i++;
                    Space(s, ref i);
                    if (Peek(s, i) == ']') { i++; return a; }
                    while (true)
                    {
                        a.Add(Value(s, ref i));
                        Space(s, ref i);
                        if (Peek(s, i) == ',') { i++; continue; }
                        Expect(s, ref i, ']');
                        return a;
                    }
                }
                case '"':
                    return Str(s, ref i);
                case 't': Word(s, ref i, "true"); return true;
                case 'f': Word(s, ref i, "false"); return false;
                case 'n': Word(s, ref i, "null"); return null;
                default:
                {
                    int start = i;
                    while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0)
                        i++;
                    if (start == i)
                        throw new FormatException($"JSON: unexpected '{s[i]}' at {i}");
                    return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
                }
            }
        }

        static string Str(string s, ref int i)
        {
            Expect(s, ref i, '"');
            // Most strings have no escapes: one substring rather than a builder.
            int end = i;
            while (end < s.Length && s[end] != '"' && s[end] != '\\')
                end++;
            if (end < s.Length && s[end] == '"')
            {
                string plain = s.Substring(i, end - i);
                i = end + 1;
                return plain;
            }
            var b = new StringBuilder();
            while (true)
            {
                if (i >= s.Length)
                    throw new FormatException("JSON: unterminated string");
                char c = s[i++];
                if (c == '"')
                    return b.ToString();
                if (c != '\\')
                {
                    b.Append(c);
                    continue;
                }
                char e = s[i++];
                switch (e)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber));
                        i += 4;
                        break;
                    default: b.Append(e); break; // \" \\ \/
                }
            }
        }

        static void Word(string s, ref int i, string w)
        {
            if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0)
                throw new FormatException($"JSON: bad literal at {i}");
            i += w.Length;
        }

        static void Expect(string s, ref int i, char c)
        {
            if (Peek(s, i) != c)
                throw new FormatException($"JSON: expected '{c}' at {i}");
            i++;
        }

        static char Peek(string s, int i) => i < s.Length ? s[i] : '\0';

        static void Space(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
                i++;
        }

        public static string Quote(string v)
        {
            var b = new StringBuilder("\"");
            foreach (char c in v)
            {
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            return b.Append('"').ToString();
        }
    }
}
