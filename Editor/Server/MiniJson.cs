using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace UnityBlenderMcp.Editor.Server
{
    /// <summary>
    /// Self-contained JSON parser and serializer with zero external package dependencies.
    /// Produces Dictionary&lt;string, object&gt;, List&lt;object&gt;, string, long, double, bool, and null.
    /// </summary>
    public static class MiniJson
    {
        public static object Deserialize(string json)
        {
            if (string.IsNullOrEmpty(json))
                return null;
            using (var parser = new Parser(json))
            {
                return parser.ParseValue();
            }
        }

        public static string Serialize(object obj, bool pretty = false)
        {
            var sb = new StringBuilder(256);
            SerializeValue(obj, sb, pretty, 0);
            return sb.ToString();
        }

        public static string GetString(Dictionary<string, object> dict, string key, string fallback = null)
        {
            if (dict != null && dict.TryGetValue(key, out var val) && val != null)
                return Convert.ToString(val, CultureInfo.InvariantCulture);
            return fallback;
        }

        public static bool GetBool(Dictionary<string, object> dict, string key, bool fallback = false)
        {
            if (dict != null && dict.TryGetValue(key, out var val) && val != null)
            {
                if (val is bool b) return b;
                if (bool.TryParse(val.ToString(), out var parsed)) return parsed;
            }
            return fallback;
        }

        public static int GetInt(Dictionary<string, object> dict, string key, int fallback = 0)
        {
            if (dict != null && dict.TryGetValue(key, out var val) && val != null)
            {
                try { return Convert.ToInt32(val, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            return fallback;
        }

        public static float GetFloat(Dictionary<string, object> dict, string key, float fallback = 0f)
        {
            if (dict != null && dict.TryGetValue(key, out var val) && val != null)
            {
                try { return Convert.ToSingle(val, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            return fallback;
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            if (dict != null && dict.TryGetValue(key, out var val))
                return val as Dictionary<string, object>;
            return null;
        }

        public static List<object> GetList(Dictionary<string, object> dict, string key)
        {
            if (dict != null && dict.TryGetValue(key, out var val))
                return val as List<object>;
            return null;
        }

        public static float[] GetFloatArray(Dictionary<string, object> dict, string key, float[] fallback = null)
        {
            var list = GetList(dict, key);
            if (list == null || list.Count == 0)
                return fallback;
            var arr = new float[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                try { arr[i] = Convert.ToSingle(list[i], CultureInfo.InvariantCulture); }
                catch { arr[i] = 0f; }
            }
            return arr;
        }

        public static List<string> GetStringList(Dictionary<string, object> dict, string key)
        {
            var list = GetList(dict, key);
            if (list == null) return null;
            var result = new List<string>(list.Count);
            foreach (var item in list)
            {
                if (item != null)
                    result.Add(Convert.ToString(item, CultureInfo.InvariantCulture));
            }
            return result;
        }

        private sealed class Parser : IDisposable
        {
            private StringReader _reader;

            public Parser(string json)
            {
                _reader = new StringReader(json);
            }

            public void Dispose()
            {
                _reader?.Dispose();
                _reader = null;
            }

            private void EatWhitespace()
            {
                while (true)
                {
                    int next = _reader.Peek();
                    if (next == -1) return;
                    char c = (char)next;
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
                        _reader.Read();
                    else
                        return;
                }
            }

            private char PeekChar()
            {
                int next = _reader.Peek();
                return next == -1 ? '\0' : (char)next;
            }

            private char NextChar()
            {
                int next = _reader.Read();
                return next == -1 ? '\0' : (char)next;
            }

            private string NextWord()
            {
                var sb = new StringBuilder();
                while (true)
                {
                    char c = PeekChar();
                    if (c == '\0' || " \t\n\r{}[],:\"".IndexOf(c) != -1)
                        break;
                    sb.Append(NextChar());
                }
                return sb.ToString();
            }

            public object ParseValue()
            {
                EatWhitespace();
                char c = PeekChar();
                switch (c)
                {
                    case '{': return ParseObject();
                    case '[': return ParseArray();
                    case '"': return ParseString();
                    case '\0': return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                            return ParseNumber();
                        string word = NextWord();
                        if (word == "true") return true;
                        if (word == "false") return false;
                        if (word == "null") return null;
                        throw new FormatException($"Unexpected token '{word}' in JSON.");
                }
            }

            private Dictionary<string, object> ParseObject()
            {
                var table = new Dictionary<string, object>(StringComparer.Ordinal);
                NextChar(); // consume '{'
                while (true)
                {
                    EatWhitespace();
                    char c = PeekChar();
                    if (c == '\0')
                        throw new FormatException("Unterminated JSON object.");
                    if (c == '}')
                    {
                        NextChar();
                        return table;
                    }
                    if (c == ',')
                    {
                        NextChar();
                        continue;
                    }
                    string key = ParseString();
                    EatWhitespace();
                    if (NextChar() != ':')
                        throw new FormatException($"Expected ':' after key '{key}'.");
                    table[key] = ParseValue();
                }
            }

            private List<object> ParseArray()
            {
                var array = new List<object>();
                NextChar(); // consume '['
                while (true)
                {
                    EatWhitespace();
                    char c = PeekChar();
                    if (c == '\0')
                        throw new FormatException("Unterminated JSON array.");
                    if (c == ']')
                    {
                        NextChar();
                        return array;
                    }
                    if (c == ',')
                    {
                        NextChar();
                        continue;
                    }
                    array.Add(ParseValue());
                }
            }

            private string ParseString()
            {
                var sb = new StringBuilder();
                if (NextChar() != '"')
                    throw new FormatException("Expected '\"' at start of JSON string.");
                while (true)
                {
                    int next = _reader.Read();
                    if (next == -1)
                        throw new FormatException("Unterminated JSON string.");
                    char c = (char)next;
                    if (c == '"')
                        return sb.ToString();
                    if (c == '\\')
                    {
                        int esc = _reader.Read();
                        if (esc == -1)
                            throw new FormatException("Unterminated escape sequence.");
                        switch ((char)esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                var hex = new char[4];
                                for (int i = 0; i < 4; i++)
                                    hex[i] = NextChar();
                                sb.Append((char)Convert.ToInt32(new string(hex), 16));
                                break;
                            default:
                                sb.Append((char)esc);
                                break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
            }

            private object ParseNumber()
            {
                string number = NextWord();
                if (number.IndexOf('.') == -1 && number.IndexOf('e') == -1 && number.IndexOf('E') == -1)
                {
                    if (long.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLong))
                        return parsedLong;
                }
                if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble))
                    return parsedDouble;
                throw new FormatException($"Invalid JSON number: {number}");
            }
        }

        private static void SerializeValue(object value, StringBuilder sb, bool pretty, int indent)
        {
            if (value == null)
            {
                sb.Append("null");
            }
            else if (value is string s)
            {
                SerializeString(s, sb);
            }
            else if (value is bool b)
            {
                sb.Append(b ? "true" : "false");
            }
            else if (value is IDictionary dict)
            {
                SerializeObject(dict, sb, pretty, indent);
            }
            else if (value is IList list)
            {
                SerializeArray(list, sb, pretty, indent);
            }
            else if (value is float f)
            {
                if (float.IsNaN(f) || float.IsInfinity(f)) sb.Append("0");
                else sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
            }
            else if (value is double d)
            {
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("0");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
            }
            else if (value is int || value is long || value is short || value is byte ||
                     value is uint || value is ulong || value is decimal)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
            else
            {
                SerializeString(value.ToString(), sb);
            }
        }

        private static void SerializeObject(IDictionary dict, StringBuilder sb, bool pretty, int indent)
        {
            sb.Append('{');
            bool first = true;
            foreach (DictionaryEntry entry in dict)
            {
                if (!first) sb.Append(',');
                if (pretty)
                {
                    sb.Append('\n');
                    sb.Append(' ', (indent + 1) * 2);
                }
                SerializeString(entry.Key.ToString(), sb);
                sb.Append(pretty ? ": " : ":");
                SerializeValue(entry.Value, sb, pretty, indent + 1);
                first = false;
            }
            if (pretty && !first)
            {
                sb.Append('\n');
                sb.Append(' ', indent * 2);
            }
            sb.Append('}');
        }

        private static void SerializeArray(IList list, StringBuilder sb, bool pretty, int indent)
        {
            sb.Append('[');
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(',');
                if (pretty)
                {
                    sb.Append('\n');
                    sb.Append(' ', (indent + 1) * 2);
                }
                SerializeValue(list[i], sb, pretty, indent + 1);
            }
            if (pretty && list.Count > 0)
            {
                sb.Append('\n');
                sb.Append(' ', indent * 2);
            }
            sb.Append(']');
        }

        private static void SerializeString(string str, StringBuilder sb)
        {
            sb.Append('"');
            foreach (char c in str)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32)
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
