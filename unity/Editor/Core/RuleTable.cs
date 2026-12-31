using System;
using System.Collections.Generic;
using System.Linq;

namespace F2U
{
    readonly struct RowKey : IEquatable<RowKey>
    {
        readonly (string, string, string, string) fields;

        internal RowKey(List<object> row) => fields =
            (row[0] as string ?? "", row[1] as string ?? "", row[2] as string ?? "", row[3] as string ?? "");

        public static bool TryFrom(List<object> row, out RowKey key)
        {
            key = row?.Count == 4 ? new RowKey(row) : default;
            return row?.Count == 4;
        }

        public bool Equals(RowKey other) => fields.Equals(other.fields);
        public override bool Equals(object obj) => obj is RowKey other && Equals(other);
        public override int GetHashCode() => fields.GetHashCode();
    }

    sealed class RuleTable
    {
        public static bool Valid(List<object> row) =>
            row?.Count == 4 && row.All(x => x is string) && ((string)row[2]).Length != 0;

        public static bool Whole(List<object> row) => row[1] as string == "" && row[3] as string == "";

        internal static bool SameSlot(List<object> row, List<object> next, Func<string, bool> isObject)
        {
            if (!Equals(row[0], next[0]) || !Equals(row[3], next[3])) return false;
            var a = (string)row[2];
            var b = (string)next[2];
            if (((string)row[1]).StartsWith("=", StringComparison.Ordinal) &&
                ((string)next[1]).StartsWith("=", StringComparison.Ordinal)) return a == b;
            if (!Equals(row[1], next[1])) return false;
            bool Physical(string t) => t.StartsWith("GlobalObjectId_", StringComparison.Ordinal);
            bool Component(string t) => t.StartsWith("type:", StringComparison.Ordinal) && t != "type:1";
            bool Node(string t) => t is "pass" or "none" || isObject(t);
            if (!Whole(row)) return a == b || !Physical(a) || !Physical(b);
            return Component(a) || Component(b) ? a == b : Node(a) == Node(b);
        }

        public static void Edit(List<List<object>> rows, List<List<object>> add, List<List<object>> remove,
            bool exact, Func<string, bool> isObject)
        {
            if (remove.Count == 0 && add.Count == 1 && !exact)
            {
                var one = add[0];
                rows.RemoveAll(row => SameSlot(row, one, isObject));
                rows.Add(one);
                return;
            }
            var deleted = remove.Select(row => new RowKey(row)).ToHashSet();
            if (exact) deleted.UnionWith(add.Select(row => new RowKey(row)));
            var replacements = exact ? null : add.ToLookup(row => (row[0], row[3]));
            rows.RemoveAll(row => deleted.Count > 0 && deleted.Contains(new RowKey(row)) ||
                !exact && replacements[(row[0], row[3])].Any(next => SameSlot(row, next, isObject)));
            rows.AddRange(add);
        }

        readonly List<List<object>> rows;
        readonly HashSet<RowKey> excluded = new HashSet<RowKey>();

        public RuleTable(List<List<object>> rows, IEnumerable<List<object>> removals)
        {
            this.rows = rows;
            foreach (var row in removals)
                if (RowKey.TryFrom(row, out var key) && row.All(v => v is string)) excluded.Add(key);
        }

        bool Removed(List<object> row) => RowKey.TryFrom(row, out var key) && excluded.Contains(key);

        public IEnumerable<List<object>> Effective => rows.Where(row => !Removed(row));
    }
}
