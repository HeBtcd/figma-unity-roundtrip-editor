#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RoundtripCore
{
    public enum CoreValueKind { Null, Bool, Number, String, Array, Object }

    public sealed class CoreValue
    {
        public static readonly CoreValue Null = new CoreValue(CoreValueKind.Null);
        public static readonly CoreValue True = new CoreValue(CoreValueKind.Bool, true);
        public static readonly CoreValue False = new CoreValue(CoreValueKind.Bool, false);
        static readonly IReadOnlyDictionary<string, CoreValue> EmptyObj = new SortedDictionary<string, CoreValue>(StringComparer.Ordinal);

        public CoreValueKind Kind { get; }
        public bool BoolValue { get; }
        public double NumberValue { get; }
        public string? StringValue { get; }
        public IReadOnlyList<CoreValue> ArrayValue { get; }
        public IReadOnlyDictionary<string, CoreValue> ObjectValue { get; }

        CoreValue(CoreValueKind kind, bool b = false, double n = 0, string? s = null, IReadOnlyList<CoreValue>? a = null, IReadOnlyDictionary<string, CoreValue>? o = null)
        {
            Kind = kind; BoolValue = b; NumberValue = n; StringValue = s;
            ArrayValue = a ?? Array.Empty<CoreValue>();
            ObjectValue = o ?? EmptyObj;
        }

        public static CoreValue FromBool(bool v) => v ? True : False;
        public static CoreValue FromNumber(double v) =>
            double.IsNaN(v) || double.IsInfinity(v) ? throw new ArgumentException("JSON numbers must be finite.", nameof(v))
            : new CoreValue(CoreValueKind.Number, n: v == 0.0 ? 0.0 : v);
        public static CoreValue FromString(string v) => new CoreValue(CoreValueKind.String, s: v ?? throw new ArgumentNullException(nameof(v)));
        public static CoreValue FromArray(IEnumerable<CoreValue> items) => new CoreValue(CoreValueKind.Array, a: new List<CoreValue>(items));
        public static CoreValue FromObject(IEnumerable<KeyValuePair<string, CoreValue>> fields)
        {
            var sorted = new SortedDictionary<string, CoreValue>(StringComparer.Ordinal);
            foreach (var kv in fields) sorted[kv.Key] = kv.Value;
            return new CoreValue(CoreValueKind.Object, o: sorted);
        }
        public CoreValue? Get(string key) => Kind == CoreValueKind.Object && ObjectValue.TryGetValue(key, out var v) ? v : null;
        public override string ToString() => CanonicalJson.Stringify(this);
    }

    public static class CanonicalJson
    {
        public static string Stringify(CoreValue value) { var sb = new StringBuilder(); Write(value, sb); return sb.ToString(); }
        public static string StringifyString(string value) { var sb = new StringBuilder(); WriteString(value, sb); return sb.ToString(); }
        public static string StringifyNumber(double value) => (value == 0.0 ? 0.0 : value).ToString("R", CultureInfo.InvariantCulture);

        public static bool Same(CoreValue? a, CoreValue? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Kind != b.Kind) return a == null && b == null;
            switch (a.Kind)
            {
                case CoreValueKind.Null: return true;
                case CoreValueKind.Bool: return a.BoolValue == b.BoolValue;
                case CoreValueKind.Number: return a.NumberValue == b.NumberValue;
                case CoreValueKind.String: return string.Equals(a.StringValue, b.StringValue, StringComparison.Ordinal);
                case CoreValueKind.Array:
                    if (a.ArrayValue.Count != b.ArrayValue.Count) return false;
                    for (var i = 0; i < a.ArrayValue.Count; i++) if (!Same(a.ArrayValue[i], b.ArrayValue[i])) return false;
                    return true;
                case CoreValueKind.Object:
                    if (a.ObjectValue.Count != b.ObjectValue.Count) return false;
                    foreach (var kv in a.ObjectValue)
                        if (!b.ObjectValue.TryGetValue(kv.Key, out var ov) || !Same(kv.Value, ov)) return false;
                    return true;
                default: return false;
            }
        }

        public static bool TryParse(string text, out CoreValue value)
        {
            value = CoreValue.Null;
            if (text == null) return false;
            var i = 0;
            if (text.Length > 0 && text[0] == '\uFEFF') i = 1;
            if (!TryParseValue(text, ref i, out value, 0)) return false;
            SkipWs(text, ref i);
            return i == text.Length;
        }

        public static bool TryParseScalar(string field, out CoreValue value)
        {
            value = CoreValue.Null;
            if (string.IsNullOrEmpty(field) || field[0] != '=') return false;
            var i = 1;
            if (!TryParseValue(field, ref i, out value, 0) || value.Kind == CoreValueKind.Array || value.Kind == CoreValueKind.Object)
                return false;
            SkipWs(field, ref i);
            return i == field.Length;
        }

        public static List<T> ByCanon<T>(IEnumerable<T> items, Func<T, string> keyOf)
        {
            var list = new List<T>(items);
            if (list.Count < 2) return list;
            var keyed = new List<(T Value, string Key, int Index)>(list.Count);
            for (var i = 0; i < list.Count; i++) keyed.Add((list[i], keyOf(list[i]), i));
            keyed.Sort((a, b) => { var c = string.CompareOrdinal(a.Key, b.Key); return c != 0 ? c : a.Index.CompareTo(b.Index); });
            var outList = new List<T>(keyed.Count);
            foreach (var e in keyed) outList.Add(e.Value);
            return outList;
        }

        static void Write(CoreValue v, StringBuilder sb)
        {
            switch (v.Kind)
            {
                case CoreValueKind.Null: sb.Append("null"); break;
                case CoreValueKind.Bool: sb.Append(v.BoolValue ? "true" : "false"); break;
                case CoreValueKind.Number: sb.Append(StringifyNumber(v.NumberValue)); break;
                case CoreValueKind.String: WriteString(v.StringValue ?? "", sb); break;
                case CoreValueKind.Array:
                    sb.Append('[');
                    for (var i = 0; i < v.ArrayValue.Count; i++) { if (i > 0) sb.Append(','); Write(v.ArrayValue[i], sb); }
                    sb.Append(']');
                    break;
                case CoreValueKind.Object:
                    sb.Append('{');
                    var first = true;
                    foreach (var kv in v.ObjectValue)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteString(kv.Key, sb); sb.Append(':'); Write(kv.Value, sb);
                    }
                    sb.Append('}');
                    break;
            }
        }

        public static void WriteEscapedString(string value, StringBuilder sb)
        {
            sb.Append('"');
            foreach (var ch in value)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
        }

        static void WriteString(string value, StringBuilder sb) => WriteEscapedString(value, sb);

        public static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        }

        public static bool TryLiteral(string s, ref int i, string lit)
        {
            if (i + lit.Length > s.Length || string.CompareOrdinal(s, i, lit, 0, lit.Length) != 0) return false;
            i += lit.Length;
            return true;
        }

        public static bool TrySkipValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return false;
            var c = s[i];
            if (c == '"')
            {
                i++;
                while (i < s.Length)
                {
                    var ch = s[i++];
                    if (ch == '\\') { if (i >= s.Length) return false; i++; continue; }
                    if (ch == '"') return true;
                }
                return false;
            }
            if (c == '{' || c == '[')
            {
                var depth = 0;
                var quoted = false;
                while (i < s.Length)
                {
                    var ch = s[i++];
                    if (quoted)
                    {
                        if (ch == '\\') { if (i >= s.Length) return false; i++; }
                        else if (ch == '"') quoted = false;
                    }
                    else
                    {
                        if (ch == '"') quoted = true;
                        else if (ch == '{' || ch == '[') depth++;
                        else if ((ch == '}' || ch == ']') && --depth == 0) return true;
                    }
                }
                return false;
            }
            if (TryLiteral(s, ref i, "null") || TryLiteral(s, ref i, "true") || TryLiteral(s, ref i, "false"))
                return true;
            return TryReadNumber(s, ref i, out _);
        }

        static bool TryParseValue(string s, ref int i, out CoreValue value, int depth)
        {
            value = CoreValue.Null;
            if (depth > 256) return false;
            SkipWs(s, ref i);
            if (i >= s.Length) return false;
            var ch = s[i];
            if (ch == '"') return TryParseString(s, ref i, out value);
            if (ch == '{') return TryParseObject(s, ref i, out value, depth + 1);
            if (ch == '[') return TryParseArray(s, ref i, out value, depth + 1);
            if (TryLiteral(s, ref i, "null")) { value = CoreValue.Null; return true; }
            if (TryLiteral(s, ref i, "true")) { value = CoreValue.True; return true; }
            if (TryLiteral(s, ref i, "false")) { value = CoreValue.False; return true; }
            return TryParseNumber(s, ref i, out value);
        }

        static bool TryParseArray(string s, ref int i, out CoreValue value, int depth)
        {
            value = CoreValue.Null;
            i++;
            var items = new List<CoreValue>();
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; value = CoreValue.FromArray(items); return true; }
            for (;;)
            {
                if (!TryParseValue(s, ref i, out var item, depth)) return false;
                items.Add(item);
                SkipWs(s, ref i);
                if (i >= s.Length) return false;
                if (s[i] == ']') { i++; value = CoreValue.FromArray(items); return true; }
                if (s[i++] != ',') return false;
            }
        }

        static bool TryParseObject(string s, ref int i, out CoreValue value, int depth)
        {
            value = CoreValue.Null;
            i++;
            var map = new SortedDictionary<string, CoreValue>(StringComparer.Ordinal);
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; value = CoreValue.FromObject(map); return true; }
            for (;;)
            {
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"' || !TryParseString(s, ref i, out var key)) return false;
                SkipWs(s, ref i);
                if (i >= s.Length || s[i++] != ':') return false;
                if (!TryParseValue(s, ref i, out var val, depth)) return false;
                map[key.StringValue!] = val;
                SkipWs(s, ref i);
                if (i >= s.Length) return false;
                if (s[i] == '}') { i++; value = CoreValue.FromObject(map); return true; }
                if (s[i++] != ',') return false;
            }
        }

        static bool TryParseString(string s, ref int i, out CoreValue value)
        {
            if (TryReadString(s, ref i, out var str)) { value = CoreValue.FromString(str); return true; }
            value = CoreValue.Null;
            return false;
        }

        public static bool TryReadString(string s, ref int i, out string value)
        {
            value = "";
            if (i >= s.Length || s[i++] != '"') return false;
            var start = i;
            StringBuilder? sb = null;
            while (i < s.Length)
            {
                var ch = s[i++];
                if (ch == '"')
                {
                    if (sb == null) { value = s.Substring(start, i - start - 1); return true; }
                    sb.Append(s, start, i - start - 1);
                    value = sb.ToString();
                    return true;
                }
                if (ch < 0x20) return false;
                if (ch != '\\') continue;
                sb ??= new StringBuilder();
                sb.Append(s, start, i - start - 1);
                if (i >= s.Length) return false;
                var esc = s[i++];
                switch (esc)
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
                        if (i + 4 > s.Length || !int.TryParse(s.Substring(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                            return false;
                        sb.Append((char)code);
                        i += 4;
                        break;
                    default: return false;
                }
                start = i;
            }
            return false;
        }

        static bool TryParseNumber(string s, ref int i, out CoreValue value)
        {
            if (TryReadNumber(s, ref i, out var d)) { value = CoreValue.FromNumber(d); return true; }
            value = CoreValue.Null;
            return false;
        }

        public static bool TryReadNumber(string s, ref int i, out double value)
        {
            value = 0;
            var start = i;
            if (i < s.Length && s[i] == '-') i++;
            if (i >= s.Length || !char.IsDigit(s[i])) return false;
            if (s[i] == '0') i++; else while (i < s.Length && char.IsDigit(s[i])) i++;
            if (i < s.Length && s[i] == '.') { i++; if (i >= s.Length || !char.IsDigit(s[i])) return false; while (i < s.Length && char.IsDigit(s[i])) i++; }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E')) { i++; if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++; if (i >= s.Length || !char.IsDigit(s[i])) return false; while (i < s.Length && char.IsDigit(s[i])) i++; }
            if (!double.TryParse(s.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || double.IsNaN(d) || double.IsInfinity(d))
                return false;
            value = d == 0.0 ? 0.0 : d;
            return true;
        }
    }
}
