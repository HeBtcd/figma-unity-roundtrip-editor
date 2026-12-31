using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RoundtripCore;

namespace F2U
{
    static class Json
    {
        const int MaxDepth = 128;

        public static object Parse(string text) => Parse(text, null);

        internal static object Parse(string text, Func<string, bool> skipKey)
        {
            if (text == null) throw new FormatException("json: null input");
            var i = 0;
            var value = Value(text, ref i, text.Length, 0, false, skipKey);
            SkipWsBounded(text, ref i, text.Length);
            if (i != text.Length) throw new FormatException("json: trailing characters at " + i);
            return value;
        }

        internal static object ParseSlice(string text, int start, int end)
        {
            if (text == null || start < 0 || end > text.Length || start >= end)
                throw new FormatException("json: invalid slice");
            var i = start;
            var value = Value(text, ref i, end, 0, false, null);
            SkipWsBounded(text, ref i, end);
            if (i != end) throw new FormatException("json: trailing characters at " + i);
            return value;
        }

        internal static string RewriteStrings(string text, Func<object, IEnumerable<object>> select, Func<string, string> replacement)
        {
            var i = 0;
            var root = Value(text, ref i, text.Length, 0, true, null);
            var cursor = 0;
            var output = new StringBuilder();
            foreach (var (start, end, value) in select(root).OfType<(int start, int end, string value)>().OrderBy(p => p.start))
            {
                var next = replacement(value);
                if (next == null || next == value) continue;
                output.Append(text, cursor, start - cursor);
                CanonicalJson.WriteEscapedString(next, output);
                cursor = end;
            }
            return cursor == 0 ? text : output.Append(text, cursor, text.Length - cursor).ToString();
        }

        public static string Write(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value);
            return sb.ToString();
        }

        internal static string WithMember(string text, string key, object replacement) =>
            WithEncodedMember(text, key, replacement == null ? null : Write(replacement));

        static (int start, int value, int end, int next, int previous) FindMember(string text, string key)
        {
            var i = text.IndexOf('{') + 1;
            var previous = i;
            CanonicalJson.SkipWs(text, ref i);
            while (i < text.Length && text[i] == '"')
            {
                var start = i;
                if (!CanonicalJson.TryReadString(text, ref i, out var name)) break;
                CanonicalJson.SkipWs(text, ref i);
                if (i >= text.Length || text[i++] != ':') break;
                CanonicalJson.SkipWs(text, ref i);
                var value = i;
                if (!CanonicalJson.TrySkipValue(text, ref i)) break;
                var end = i;
                CanonicalJson.SkipWs(text, ref i);
                var comma = i < text.Length && text[i] == ',';
                if (comma) { i++; CanonicalJson.SkipWs(text, ref i); }
                if (name == key) return (start, value, end, comma ? i : -1, previous);
                previous = end;
            }
            return (-1, -1, -1, -1, previous);
        }

        internal static object Member(string text, string key)
        {
            if (string.IsNullOrEmpty(text) || !text.TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;
            var slot = FindMember(text, key);
            return slot.start < 0 ? null : ParseSlice(text, slot.value, slot.end);
        }

        internal static string WithEncodedMember(string text, string key, string replacement)
        {
            var (start, value, end, next, previous) = FindMember(text, key);
            if (start >= 0)
            {
                if (replacement != null) return text.Substring(0, value) + replacement + text.Substring(end);
                return next >= 0 ? text.Remove(start, next - start) : text.Remove(previous, end - previous);
            }
            if (replacement == null) return text;
            var prefix = text[previous - 1] == '{' ? "" : ",";
            return text.Insert(previous, prefix + "\n  " + Write(key) + ": " + replacement);
        }

        public static Dictionary<string, object> Obj(this object v) => v as Dictionary<string, object>;
        public static List<object> Arr(this object v) => v as List<object> ?? new List<object>();
        public static string Str(this object v) => v as string;
        public static double Num(this object v) => v is double d ? d : 0;
        public static int Int(this object v) => (int)Math.Round(v.Num());
        public static bool Flag(this object v) => v is bool b && b;
        public static object At(this object v, string key) =>
            v is Dictionary<string, object> d && d.TryGetValue(key, out var x) ? x : null;

        static void SkipWsBounded(string s, ref int i, int end)
        {
            while (i < end && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        }

        static string ReadString(string s, ref int i, int end)
        {
            if (i >= end || !CanonicalJson.TryReadString(s, ref i, out var value) || i > end)
                throw new FormatException("json: invalid string at " + i);
            return value;
        }

        static object Value(string s, ref int i, int end, int depth, bool locate, Func<string, bool> skipKey)
        {
            if (depth > MaxDepth) throw new FormatException("json: nesting too deep");
            SkipWsBounded(s, ref i, end);
            if (i >= end) throw new FormatException("json: unexpected end");
            var c = s[i];
            if (c == '{') return Object(s, ref i, end, depth + 1, locate, skipKey);
            if (c == '[') return Array(s, ref i, end, depth + 1, locate, skipKey);
            if (c == '"')
            {
                var start = i;
                var str = ReadString(s, ref i, end);
                return locate ? (start, i, str) : str;
            }
            if (i + 4 <= end && CanonicalJson.TryLiteral(s, ref i, "true")) return true;
            if (i + 5 <= end && CanonicalJson.TryLiteral(s, ref i, "false")) return false;
            if (i + 4 <= end && CanonicalJson.TryLiteral(s, ref i, "null")) return null;
            if (CanonicalJson.TryReadNumber(s, ref i, out var d) && i <= end) return d;
            throw new FormatException("json: invalid value at " + i);
        }

        static List<object> Array(string s, ref int i, int end, int depth, bool locate, Func<string, bool> skipKey)
        {
            var list = new List<object>();
            i++;
            SkipWsBounded(s, ref i, end);
            if (i >= end) throw new FormatException("json: unterminated array");
            if (s[i] == ']') { i++; return list; }
            while (true)
            {
                list.Add(Value(s, ref i, end, depth, locate, skipKey));
                SkipWsBounded(s, ref i, end);
                if (i >= end) throw new FormatException("json: unterminated array");
                if (s[i] == ']') { i++; return list; }
                if (s[i] != ',') throw new FormatException("json: expected ',' or ']' at " + i);
                i++;
            }
        }

        static Dictionary<string, object> Object(string s, ref int i, int end, int depth, bool locate, Func<string, bool> skipKey)
        {
            var map = new Dictionary<string, object>();
            i++;
            SkipWsBounded(s, ref i, end);
            if (i >= end) throw new FormatException("json: unterminated object");
            if (s[i] == '}') { i++; return map; }
            while (true)
            {
                SkipWsBounded(s, ref i, end);
                if (i >= end || s[i] != '"') throw new FormatException("json: expected string key at " + i);
                var key = ReadString(s, ref i, end);
                SkipWsBounded(s, ref i, end);
                if (i >= end || s[i] != ':') throw new FormatException("json: expected ':' at " + i);
                i++;
                if (skipKey != null && skipKey(key))
                {
                    if (!CanonicalJson.TrySkipValue(s, ref i) || i > end)
                        throw new FormatException("json: invalid skipped value for " + key);
                }
                else map[key] = Value(s, ref i, end, depth, locate, skipKey);
                SkipWsBounded(s, ref i, end);
                if (i >= end) throw new FormatException("json: unterminated object");
                if (s[i] == '}') { i++; return map; }
                if (s[i] != ',') throw new FormatException("json: expected ',' or '}' at " + i);
                i++;
            }
        }

        static void Write(StringBuilder sb, object v)
        {
            switch (v)
            {
                case null: sb.Append("null"); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case string s: CanonicalJson.WriteEscapedString(s, sb); break;
                case int n: sb.Append(n.ToString(CultureInfo.InvariantCulture)); break;
                case double d:
                    if (double.IsNaN(d) || double.IsInfinity(d))
                        throw new ArgumentException("json: cannot write non-finite double");
                    sb.Append(CanonicalJson.StringifyNumber(d));
                    break;
                case IDictionary<string, object> map:
                    sb.Append('{');
                    var keys = new string[map.Count];
                    map.Keys.CopyTo(keys, 0);
                    if (keys.Length > 1) System.Array.Sort(keys, StringComparer.Ordinal);
                    for (var k = 0; k < keys.Length; k++)
                    {
                        if (k > 0) sb.Append(',');
                        CanonicalJson.WriteEscapedString(keys[k], sb);
                        sb.Append(':');
                        Write(sb, map[keys[k]]);
                    }
                    sb.Append('}');
                    break;
                case System.Collections.IEnumerable list:
                    sb.Append('[');
                    var head = true;
                    foreach (var x in list)
                    {
                        if (!head) sb.Append(',');
                        head = false;
                        Write(sb, x);
                    }
                    sb.Append(']');
                    break;
                default: throw new ArgumentException("json: cannot write " + v.GetType().Name);
            }
        }

        internal static CoreValue ToCore(object value)
        {
            switch (value)
            {
                case null: return CoreValue.Null;
                case CoreValue cv: return cv;
                case bool b: return b ? CoreValue.True : CoreValue.False;
                case string s: return CoreValue.FromString(s);
                case double d: return CoreValue.FromNumber(d == 0.0 ? 0.0 : d);
                case float f: return CoreValue.FromNumber(f == 0f ? 0.0 : f);
                case int n: return CoreValue.FromNumber(n);
                case long l: return CoreValue.FromNumber(l);
                case IDictionary<string, object> dict:
                {
                    var outMap = new Dictionary<string, CoreValue>(dict.Count, StringComparer.Ordinal);
                    foreach (var kv in dict) outMap[kv.Key] = ToCore(kv.Value);
                    return CoreValue.FromObject(outMap);
                }
                case System.Collections.IEnumerable seq:
                {
                    var list = new List<CoreValue>();
                    foreach (var item in seq) list.Add(ToCore(item));
                    return CoreValue.FromArray(list);
                }
                default: throw new ArgumentException("core: unsupported value " + value.GetType().Name);
            }
        }

        internal static object FromCore(CoreValue value)
        {
            if (value == null || value.Kind == CoreValueKind.Null) return null;
            switch (value.Kind)
            {
                case CoreValueKind.Bool: return value.BoolValue;
                case CoreValueKind.Number: return value.NumberValue;
                case CoreValueKind.String: return value.StringValue;
                case CoreValueKind.Array:
                {
                    var list = new List<object>(value.ArrayValue.Count);
                    foreach (var item in value.ArrayValue) list.Add(FromCore(item));
                    return list;
                }
                case CoreValueKind.Object:
                {
                    var map = new Dictionary<string, object>(value.ObjectValue.Count, StringComparer.Ordinal);
                    foreach (var kv in value.ObjectValue) map[kv.Key] = FromCore(kv.Value);
                    return map;
                }
                default: return null;
            }
        }

        internal static bool SameValue(object a, object b) =>
            Equals(a, b) || CanonicalJson.Same(ToCore(a), ToCore(b));
    }
}
