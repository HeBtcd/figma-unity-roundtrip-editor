#nullable enable
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RoundtripCore
{
    public sealed class RuleTarget
    {
        public bool IsNone { get; }
        public bool IsPass { get; }
        public string? Family { get; }
        public string? Address { get; }
        public string? Fault { get; }

        RuleTarget(bool isNone, bool isPass, string? family = null, string? address = null, string? fault = null)
        { IsNone = isNone; IsPass = isPass; Family = family; Address = address; Fault = fault; }

        public static RuleTarget None() => new RuleTarget(true, false);
        public static RuleTarget Pass() => new RuleTarget(false, true);
        public static RuleTarget Of(string family, string address) => new RuleTarget(false, false, family, address);
        public static RuleTarget Invalid(string fault) => new RuleTarget(false, false, fault: fault);
    }

    public sealed class RuleRow
    {
        public string Key { get; }
        public string Field { get; }
        public string Property { get; }
        public int Table { get; }
        public RuleTarget Target { get; }
        public string[] Raw { get; }

        public RuleRow(string key, string field, string property, int table, RuleTarget target, string[] raw)
        { Key = key; Field = field; Property = property; Table = table; Target = target; Raw = raw; }
    }

    public sealed class RuleFault
    {
        public string Kind { get; }
        public int Table { get; }
        public string?[] Row { get; }
        public string Reason { get; }

        public RuleFault(string kind, int table, string?[] row, string reason)
        { Kind = kind; Table = table; Row = row; Reason = reason; }
    }

    public sealed class RuleValidationResult
    {
        public IReadOnlyList<RuleRow> Rows { get; }
        public IReadOnlyList<RuleFault> Faults { get; }
        public RuleValidationResult(IReadOnlyList<RuleRow> rows, IReadOnlyList<RuleFault> faults) { Rows = rows; Faults = faults; }
    }

    public sealed class PatchRulesResult
    {
        public bool Ok { get; }
        public IReadOnlyList<string?[]> Rows { get; }
        public IReadOnlyList<string?[]> Removed { get; }
        public IReadOnlyList<string?[]> Added { get; }
        public IReadOnlyList<RuleFault> Faults { get; }

        public PatchRulesResult(bool ok, IReadOnlyList<string?[]> rows, IReadOnlyList<string?[]> removed, IReadOnlyList<string?[]> added, IReadOnlyList<RuleFault> faults)
        { Ok = ok; Rows = rows; Removed = removed; Added = added; Faults = faults; }
    }

    public static class Rules
    {
        public const string None = "none";
        public const string Pass = "pass";
        static readonly Regex FamilyPattern = new Regex("^([a-z][a-z0-9-]*):(.*)$", RegexOptions.Singleline | RegexOptions.Compiled);

        public static RuleTarget ParseTarget(string? text, IReadOnlyDictionary<string, Func<string, bool>> families, string fallback)
        {
            if (text == null || text.Length == 0) return RuleTarget.Invalid("empty target");
            if (text == None) return RuleTarget.None();
            if (text == Pass) return RuleTarget.Pass();
            var m = FamilyPattern.Match(text);
            var family = m.Success ? m.Groups[1].Value : fallback;
            var address = m.Success ? m.Groups[2].Value : text;
            if (!families.TryGetValue(family, out var check)) return RuleTarget.Invalid($"no backend for family '{family}'");
            return check(address) ? RuleTarget.Of(family, address) : RuleTarget.Invalid($"not a {family} address");
        }

        public static RuleValidationResult ValidateRules(IReadOnlyList<IReadOnlyList<string?[]>> tables, IReadOnlyDictionary<string, Func<string, bool>> families, string fallback)
        {
            var rows = new List<RuleRow>();
            var faults = new List<RuleFault>();
            for (var t = 0; t < tables.Count; t++)
            {
                foreach (var raw in tables[t])
                {
                    if (raw == null || raw.Length != 4 || raw[0] == null || raw[1] == null || raw[2] == null || raw[3] == null)
                    { faults.Add(new RuleFault("bad-row", t, raw ?? Array.Empty<string?>(), "a row is four strings [key, field, target, property]")); continue; }
                    string key = raw[0]!, field = raw[1]!, text = raw[2]!, prop = raw[3]!;
                    if (key.Length == 0) { faults.Add(new RuleFault("bad-row", t, raw, "empty key")); continue; }
                    if (field.StartsWith("=", StringComparison.Ordinal) && !CanonicalJson.TryParseScalar(field, out _)) { faults.Add(new RuleFault("bad-row", t, raw, $"invalid constant '{field}'")); continue; }
                    if (field.Length != 0 && prop.Length == 0) { faults.Add(new RuleFault("bad-row", t, raw, "a field row needs a property")); continue; }
                    var target = ParseTarget(text, families, fallback);
                    if (target.Fault != null) { faults.Add(new RuleFault("bad-row", t, raw, target.Fault)); continue; }
                    if ((target.IsNone || target.IsPass) && (field.Length != 0 || prop.Length != 0))
                    { faults.Add(new RuleFault("bad-row", t, raw, $"'{(target.IsNone ? None : Pass)}' only applies to a whole row")); continue; }
                    rows.Add(new RuleRow(key, field, prop, t, target, new[] { key, field, text, prop }));
                }
            }
            return new RuleValidationResult(rows, faults);
        }

        static string RowKey(string?[] row)
        {
            var items = new List<CoreValue>(row?.Length ?? 0);
            if (row != null) foreach (var c in row) items.Add(c == null ? CoreValue.Null : CoreValue.FromString(c));
            return CanonicalJson.Stringify(CoreValue.FromArray(items));
        }

        public static PatchRulesResult PatchRules(IReadOnlyList<string?[]> rows, IReadOnlyList<string?[]> remove, IReadOnlyList<string?[]> add, IReadOnlyDictionary<string, Func<string, bool>> families, string fallback)
        {
            var omitted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in remove) omitted.Add(RowKey(r));
            var kept = new List<string?[]>();
            var removed = new List<string?[]>();
            foreach (var r in rows) (omitted.Contains(RowKey(r)) ? removed : kept).Add(r);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in kept) seen.Add(RowKey(r));
            var added = new List<string?[]>();
            foreach (var r in add) if (seen.Add(RowKey(r))) { kept.Add(r); added.Add(r); }
            var check = ValidateRules(new IReadOnlyList<string?[]>[] { kept, remove }, families, fallback);
            return check.Faults.Count > 0
                ? new PatchRulesResult(false, rows, Array.Empty<string?[]>(), Array.Empty<string?[]>(), check.Faults)
                : new PatchRulesResult(true, kept, removed, added, check.Faults);
        }
    }
}
