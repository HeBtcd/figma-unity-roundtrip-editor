#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoundtripCore
{
    public sealed class WriteClaims
    {
        readonly Dictionary<string, HashSet<string>> paths = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        public void Reserve(string target, string path)
        {
            if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(path)) return;
            if (!paths.TryGetValue(target, out var set)) paths[target] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(path);
        }

        public static bool Overlaps(string a, string b) =>
            string.Equals(a, b, StringComparison.Ordinal) || a.StartsWith(b + ".", StringComparison.Ordinal) || b.StartsWith(a + ".", StringComparison.Ordinal);

        public bool TryClaim(string target, string path)
        {
            if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(path)) return false;
            if (paths.TryGetValue(target, out var set) && set.Any(p => Overlaps(p, path))) return false;
            Reserve(target, path);
            return true;
        }
    }

    public readonly struct OverrideRecord : IEquatable<OverrideRecord>
    {
        public string Source { get; }
        public string Target { get; }
        public string Property { get; }
        public OverrideRecord(string source, string target, string property) { Source = source ?? ""; Target = target; Property = property; }
        public bool Equals(OverrideRecord o) => Source == o.Source && Target == o.Target && Property == o.Property;
        public override bool Equals(object? obj) => obj is OverrideRecord o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Source, Target, Property);
    }

    public sealed class BaselineCheckpoint
    {
        public string Component { get; }
        public CoreValue Right { get; }
        public BaselineCheckpoint(string component, CoreValue right) { Component = component; Right = right; }
    }

    public sealed class BaselineDecision
    {
        public bool Accepted { get; }
        public string Reason { get; }
        public BaselineDecision(bool accepted, string reason) { Accepted = accepted; Reason = reason; }
    }

    public sealed class ManagedBaseline
    {
        readonly Dictionary<string, BaselineCheckpoint> history = new Dictionary<string, BaselineCheckpoint>(StringComparer.Ordinal);
        readonly Dictionary<(string Target, string Path), HashSet<string>> owners = new Dictionary<(string, string), HashSet<string>>();
        public IReadOnlyDictionary<string, BaselineCheckpoint> History => history;

        public BaselineDecision ReconcileBaseline(string target, string path, IEnumerable<string> sources, string component,
            CoreValue current, CoreValue desired, bool satisfied, bool clear = false, bool protectedOverride = false)
        {
            var slot = (target, path);
            owners.TryGetValue(slot, out var previous);
            if (previous == null && protectedOverride)
                return new BaselineDecision(satisfied, satisfied ? "protected-satisfied" : "protected-override");
            if (!satisfied && previous != null && previous.Any(k => !CanonicalJson.Same(history[k].Right, current)))
                return new BaselineDecision(false, "concurrent-modification");
            if (previous != null) foreach (var k in previous) history.Remove(k);
            if (clear) { owners.Remove(slot); return new BaselineDecision(true, "cleared"); }
            var cp = new BaselineCheckpoint(component, desired);
            var keys = new HashSet<string>(sources, StringComparer.Ordinal);
            owners[slot] = keys;
            foreach (var k in keys) history[k] = cp;
            return new BaselineDecision(true, satisfied ? "satisfied" : "updated");
        }

        public static IReadOnlyList<OverrideRecord> CanonicalOverrides(IEnumerable<OverrideRecord> rows) =>
            rows.Where(r => !string.IsNullOrEmpty(r.Target) && !string.IsNullOrEmpty(r.Property))
                .Distinct().OrderBy(r => r.Source, StringComparer.Ordinal)
                .ThenBy(r => r.Target, StringComparer.Ordinal).ThenBy(r => r.Property, StringComparer.Ordinal).ToList();

        public static IReadOnlyList<OverrideRecord>? UpdateOverrides(IEnumerable<OverrideRecord> existing,
            IEnumerable<OverrideRecord> add, IEnumerable<OverrideRecord> remove, ISet<string> invalidTargets)
        {
            var additions = add.Where(r => !string.IsNullOrEmpty(r.Target) && !string.IsNullOrEmpty(r.Property)).ToList();
            var retired = new HashSet<(string, string)>(remove.Concat(additions).Select(r => (r.Target, r.Property)));
            var before = CanonicalOverrides(existing);
            var next = CanonicalOverrides(before.Where(r => !invalidTargets.Contains(r.Target) && !retired.Contains((r.Target, r.Property))).Concat(additions));
            return before.Count == next.Count && before.SequenceEqual(next) ? null : next;
        }
    }
}
