#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoundtripCore
{
    public sealed class SlotRank : IComparable<SlotRank>, IEquatable<SlotRank>
    {
        public int First { get; }
        public int Second { get; }
        public SlotRank(int first, int second) { First = first; Second = second; }
        public int CompareTo(SlotRank? other) => other == null ? 1 : First != other.First ? First.CompareTo(other.First) : Second.CompareTo(other.Second);
        public bool Equals(SlotRank? other) => other != null && First == other.First && Second == other.Second;
        public override bool Equals(object? obj) => Equals(obj as SlotRank);
        public override int GetHashCode() => HashCode.Combine(First, Second);
        public static bool operator <(SlotRank a, SlotRank b) => a.CompareTo(b) < 0;
        public static bool operator >(SlotRank a, SlotRank b) => a.CompareTo(b) > 0;
    }

    public sealed class SlotTarget
    {
        public string? Node { get; }
        public string? Seed { get; }
        public string? Part { get; }
        SlotTarget(string? node, string? seed, string? part) { Node = node; Seed = seed; Part = part; }
        public static SlotTarget ForNode(string node) => new SlotTarget(node, null, null);
        public static SlotTarget ForSeed(string seed, string? part = null) => new SlotTarget(null, seed, part);
        public CoreValue ToValue()
        {
            var d = new Dictionary<string, CoreValue>(StringComparer.Ordinal);
            if (Node != null) d["node"] = CoreValue.FromString(Node);
            if (Seed != null) d["seed"] = CoreValue.FromString(Seed);
            if (Part != null) d["part"] = CoreValue.FromString(Part);
            return CoreValue.FromObject(d);
        }
    }

    public sealed class SlotIntent
    {
        public static readonly SlotIntent Unset = new SlotIntent(true, null);
        public bool IsUnset { get; }
        public CoreValue? SetValue { get; }
        SlotIntent(bool isUnset, CoreValue? setValue) { IsUnset = isUnset; SetValue = setValue; }
        public static SlotIntent Set(CoreValue value) => new SlotIntent(false, value);
        public bool SameAs(SlotIntent other) => IsUnset == other.IsUnset && (IsUnset || CanonicalJson.Same(SetValue, other.SetValue));
    }

    public sealed class SlotOrigin : IEquatable<SlotOrigin>
    {
        public string Source { get; }
        public string Field { get; }
        public SlotOrigin(string source, string field) { Source = source; Field = field; }
        public CoreValue ToValue() => CoreValue.FromArray(new[] { CoreValue.FromString(Source), CoreValue.FromString(Field) });
        public bool Equals(SlotOrigin? other) => other != null && Source == other.Source && Field == other.Field;
        public override bool Equals(object? obj) => Equals(obj as SlotOrigin);
        public override int GetHashCode() => HashCode.Combine(Source, Field);
    }

    public sealed class SlotCandidate
    {
        public SlotTarget Target { get; }
        public string Attr { get; }
        public SlotRank Rank { get; }
        public SlotIntent Intent { get; }
        public IReadOnlyList<SlotOrigin> Origins { get; }
        public bool FromInherited { get; }

        public SlotCandidate(SlotTarget target, string attr, SlotRank rank, SlotIntent intent, IReadOnlyList<SlotOrigin> origins, bool fromInherited = false)
        { Target = target; Attr = attr; Rank = rank; Intent = intent; Origins = origins; FromInherited = fromInherited; }
    }

    public sealed class SlotPut
    {
        public SlotTarget Target { get; }
        public string Attr { get; }
        public CoreValue Value { get; }
        public IReadOnlyList<SlotOrigin> By { get; }
        public SlotPut(SlotTarget target, string attr, CoreValue value, IReadOnlyList<SlotOrigin> by)
        { Target = target; Attr = attr; Value = value; By = by; }
        public CoreValue ToValue() => Slots.Obj(("attr", CoreValue.FromString(Attr)), ("by", Slots.OriginsValue(By)), ("target", Target.ToValue()), ("v", Value));
    }

    public sealed class SlotClear
    {
        public SlotTarget Target { get; }
        public string Attr { get; }
        public IReadOnlyList<SlotOrigin> By { get; }
        public SlotClear(SlotTarget target, string attr, IReadOnlyList<SlotOrigin> by)
        { Target = target; Attr = attr; By = by; }
        public CoreValue ToValue() => Slots.Obj(("attr", CoreValue.FromString(Attr)), ("by", Slots.OriginsValue(By)), ("target", Target.ToValue()));
    }

    public sealed class SlotArbitrationResult
    {
        public IReadOnlyList<SlotPut> Puts { get; }
        public IReadOnlyList<SlotClear> Clears { get; }
        public IReadOnlyList<CoreValue> Suppressed { get; }
        public IReadOnlyList<CoreValue> Faults { get; }
        public SlotArbitrationResult(IReadOnlyList<SlotPut> puts, IReadOnlyList<SlotClear> clears, IReadOnlyList<CoreValue> suppressed, IReadOnlyList<CoreValue> faults)
        { Puts = puts; Clears = clears; Suppressed = suppressed; Faults = faults; }
    }

    public sealed class ReconcileResult
    {
        static readonly IReadOnlyDictionary<string, string> EmptyMap = new Dictionary<string, string>(StringComparer.Ordinal);
        public IReadOnlyList<CoreValue> Pairs { get; }
        public IReadOnlyList<CoreValue> Creates { get; }
        public IReadOnlyList<CoreValue> Replaces { get; }
        public IReadOnlyList<SlotPut> Puts { get; }
        public IReadOnlyList<SlotClear> Clears { get; }
        public IReadOnlyList<string> Absorbed { get; }
        public IReadOnlyList<CoreValue> Suppressed { get; }
        public IReadOnlyList<CoreValue> Faults { get; }
        public IReadOnlyList<string> Needs { get; }
        public IReadOnlyDictionary<string, string> Excluded { get; }
        public IReadOnlyDictionary<string, string> Passed { get; }

        public ReconcileResult(IReadOnlyList<CoreValue> pairs, IReadOnlyList<CoreValue> creates, IReadOnlyList<CoreValue> replaces,
            IReadOnlyList<SlotPut> puts, IReadOnlyList<SlotClear> clears, IReadOnlyList<string> absorbed,
            IReadOnlyList<CoreValue> suppressed, IReadOnlyList<CoreValue> faults, IReadOnlyList<string> needs,
            IReadOnlyDictionary<string, string>? excluded = null, IReadOnlyDictionary<string, string>? passed = null)
        {
            Pairs = pairs; Creates = creates; Replaces = replaces; Puts = puts; Clears = clears; Absorbed = absorbed;
            Suppressed = suppressed; Faults = faults; Needs = needs;
            Excluded = excluded ?? EmptyMap; Passed = passed ?? EmptyMap;
        }
    }

    public static class Slots
    {
        internal static CoreValue Obj(params (string Key, CoreValue Value)[] fields)
        {
            var d = new Dictionary<string, CoreValue>(fields.Length, StringComparer.Ordinal);
            foreach (var (k, v) in fields) d[k] = v;
            return CoreValue.FromObject(d);
        }
        internal static CoreValue OriginsValue(IReadOnlyList<SlotOrigin> origins) => CoreValue.FromArray(origins.Select(o => o.ToValue()));
        internal static CoreValue RankValue(SlotRank rank) => CoreValue.FromArray(new[] { CoreValue.FromNumber(rank.First), CoreValue.FromNumber(rank.Second) });

        public static SlotArbitrationResult ArbitrateSlots(IReadOnlyList<SlotCandidate> candidates, Func<SlotCandidate, SlotIntent>? evaluate = null)
        {
            var buckets = new Dictionary<string, List<SlotCandidate>>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var c in candidates)
            {
                var key = CanonicalJson.Stringify(CoreValue.FromArray(new[] { c.Target.ToValue(), CoreValue.FromString(c.Attr) }));
                if (!buckets.TryGetValue(key, out var list)) { buckets[key] = list = new List<SlotCandidate>(); order.Add(key); }
                list.Add(c);
            }

            var puts = new List<SlotPut>();
            var clears = new List<SlotClear>();
            var suppressed = new List<CoreValue>();
            var faults = new List<CoreValue>();

            foreach (var key in order)
            {
                var cands = buckets[key];
                var target = cands[0].Target;
                var attr = cands[0].Attr;
                var active = cands.Where(c => !c.FromInherited).ToList();
                var pool = active.Count > 0 ? active : cands;
                var best = pool.Aggregate(pool[0].Rank, (b, c) => c.Rank < b ? c.Rank : b);
                var top = pool.Where(c => c.Rank.Equals(best)).ToList();
                IReadOnlyList<SlotOrigin> topBy = top.Count == 1 && top[0].Origins.Count == 1
                    ? top[0].Origins
                    : CanonicalJson.ByCanon(top.SelectMany(t => t.Origins), o => CanonicalJson.Stringify(o.ToValue()));

                foreach (var l in cands)
                {
                    var inherited = l.FromInherited && active.Count > 0;
                    if (!inherited && l.Rank.Equals(best)) continue;
                    foreach (var o in l.Origins)
                        suppressed.Add(inherited
                            ? Obj(("attr", CoreValue.FromString(o.Field)), ("kind", CoreValue.FromString("inherited")), ("rank", RankValue(l.Rank)), ("source", CoreValue.FromString(o.Source)), ("target", target.ToValue()), ("tattr", CoreValue.FromString(attr)))
                            : Obj(("attr", CoreValue.FromString(o.Field)), ("by", OriginsValue(topBy)), ("kind", CoreValue.FromString("shadowed")), ("rank", RankValue(l.Rank)), ("source", CoreValue.FromString(o.Source)), ("target", target.ToValue()), ("tattr", CoreValue.FromString(attr)), ("winnerRank", RankValue(best))));
                }

                var intent = top[0].Intent;
                if (top.Count > 1)
                {
                    var first = evaluate != null ? evaluate(top[0]) : top[0].Intent;
                    if (top.Skip(1).Any(t => !(evaluate != null ? evaluate(t) : t.Intent).SameAs(first)))
                    {
                        faults.Add(Obj(("kind", CoreValue.FromString("conflict")), ("slot", Obj(("attr", CoreValue.FromString(attr)), ("target", target.ToValue())))));
                        continue;
                    }
                    intent = first;
                }
                if (intent.IsUnset) clears.Add(new SlotClear(target, attr, topBy));
                else puts.Add(new SlotPut(target, attr, intent.SetValue ?? CoreValue.Null, topBy));
            }

            return new SlotArbitrationResult(
                CanonicalJson.ByCanon(puts, p => CanonicalJson.Stringify(p.ToValue())),
                CanonicalJson.ByCanon(clears, c => CanonicalJson.Stringify(c.ToValue())),
                CanonicalJson.ByCanon(suppressed, CanonicalJson.Stringify),
                CanonicalJson.ByCanon(faults, CanonicalJson.Stringify));
        }

        public static ReconcileResult Reconcile(TopologyInput source, TopologyTargetInput target, IReadOnlyList<IReadOnlyList<string[]>> rules,
            TopologyOwnership ownership, TopologyPolicy? policy = null, Func<SlotCandidate, SlotIntent>? evaluate = null)
        {
            var topo = Topology.ResolveTopology(source, target, rules, ownership, policy);
            var arb = ArbitrateSlots(topo.Candidates, evaluate);
            return new ReconcileResult(topo.Pairs, topo.Creates, topo.Replaces, arb.Puts, arb.Clears, topo.Absorbed,
                CanonicalJson.ByCanon(topo.Suppressed.Concat(arb.Suppressed), CanonicalJson.Stringify),
                CanonicalJson.ByCanon(topo.Faults.Concat(arb.Faults), CanonicalJson.Stringify),
                topo.Needs, topo.Excluded, topo.Passed);
        }
    }
}
