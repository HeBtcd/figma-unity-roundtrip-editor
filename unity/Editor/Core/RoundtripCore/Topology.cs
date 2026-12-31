#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoundtripCore
{
    public sealed class SourceName
    {
        public string Key { get; }
        public string Reach { get; }
        public string? Role { get; }
        public SourceName(string key, string reach, string? role = null) { Key = key; Reach = reach; Role = role; }
    }

    public sealed class SourceFact
    {
        public static readonly SourceFact Unset = new SourceFact(true, null);
        public bool IsUnset { get; }
        public CoreValue? SetValue { get; }
        public bool Inherited { get; }
        public bool FrameRelative { get; }
        SourceFact(bool u, CoreValue? v, bool ih = false, bool fr = false) { IsUnset = u; SetValue = v; Inherited = ih; FrameRelative = fr; }
        public static SourceFact Set(CoreValue value, bool inherited = false, bool frameRelative = false) => new SourceFact(false, value, inherited, frameRelative);
    }

    public sealed class SourceNodeInput
    {
        static readonly IReadOnlyDictionary<string, SourceFact> EmptyFacts = new Dictionary<string, SourceFact>(StringComparer.Ordinal);
        public string Id { get; }
        public string? Parent { get; }
        public double Order { get; }
        public string? From { get; }
        public string? Proto { get; }
        public IReadOnlyList<SourceName> Names { get; }
        public IReadOnlyDictionary<string, SourceFact> Facts { get; }
        public bool Anchor { get; }
        public bool Inserted { get; }
        public SourceNodeInput(string id, string? parent = null, double order = 0, string? from = null, string? proto = null,
            IReadOnlyList<SourceName>? names = null, IReadOnlyDictionary<string, SourceFact>? facts = null, bool anchor = false, bool inserted = false)
        { Id = id; Parent = parent; Order = order; From = from; Proto = proto; Names = names ?? Array.Empty<SourceName>(); Facts = facts ?? EmptyFacts; Anchor = anchor; Inserted = inserted; }
    }

    public sealed class TopologyInput
    {
        public IReadOnlyList<SourceNodeInput> Nodes { get; }
        public TopologyInput(IReadOnlyList<SourceNodeInput> nodes) => Nodes = nodes;
    }

    public sealed class TargetNodeInput
    {
        static readonly IReadOnlyDictionary<string, string> EmptyParts = new Dictionary<string, string>(StringComparer.Ordinal);
        public string Id { get; }
        public string? Parent { get; }
        public double Order { get; }
        public string? From { get; }
        public bool PartsKnown { get; }
        public IReadOnlyDictionary<string, string> Parts { get; }
        public bool? Instantiable { get; }
        public TargetNodeInput(string id, string? parent = null, double order = 0, string? from = null,
            IReadOnlyDictionary<string, string>? parts = null, bool partsKnown = true, bool? instantiable = null)
        { Id = id; Parent = parent; Order = order; From = from; Parts = parts ?? EmptyParts; PartsKnown = partsKnown; Instantiable = instantiable; }
    }

    public sealed class TopologyTargetInput
    {
        public IReadOnlyList<TargetNodeInput> Nodes { get; }
        public IReadOnlyList<string> InheritedParts { get; }
        public bool Complete { get; }
        public TopologyTargetInput(IReadOnlyList<TargetNodeInput> nodes, IReadOnlyList<string>? inheritedParts = null, bool complete = true)
        { Nodes = nodes; InheritedParts = inheritedParts ?? Array.Empty<string>(); Complete = complete; }
    }

    public sealed class TopologyOwnership
    {
        public IReadOnlyList<(string Source, string Target)> Records { get; }
        public IReadOnlyList<(string Target, string Path)> Claims { get; }
        public IReadOnlyList<(string Source, string Target, string Attr)> Written { get; }
        public IReadOnlyList<string> Detached { get; }
        public TopologyOwnership(IReadOnlyList<(string Source, string Target)>? records = null, IReadOnlyList<(string Target, string Path)>? claims = null,
            IReadOnlyList<(string Source, string Target, string Attr)>? written = null, IReadOnlyList<string>? detached = null)
        { Records = records ?? Array.Empty<(string, string)>(); Claims = claims ?? Array.Empty<(string, string)>(); Written = written ?? Array.Empty<(string, string, string)>(); Detached = detached ?? Array.Empty<string>(); }
    }

    public sealed class TopologyPolicy { public bool Insertions { get; set; } public bool Execution { get; set; } public bool TargetsOnly { get; set; } }

    public sealed class TopologyResult
    {
        static readonly IReadOnlyDictionary<string, string> EmptyMap = new Dictionary<string, string>(StringComparer.Ordinal);
        public IReadOnlyList<CoreValue> Pairs { get; }
        public IReadOnlyList<CoreValue> Creates { get; }
        public IReadOnlyList<CoreValue> Replaces { get; }
        public IReadOnlyList<string> Absorbed { get; }
        public IReadOnlyList<SlotCandidate> Candidates { get; }
        public IReadOnlyList<CoreValue> Suppressed { get; }
        public IReadOnlyList<CoreValue> Faults { get; }
        public IReadOnlyList<string> Needs { get; }
        public IReadOnlyDictionary<string, string> Excluded { get; }
        public IReadOnlyDictionary<string, string> Passed { get; }
        public TopologyResult(IReadOnlyList<CoreValue> pairs, IReadOnlyList<CoreValue> creates, IReadOnlyList<CoreValue> replaces,
            IReadOnlyList<string> absorbed, IReadOnlyList<SlotCandidate> candidates, IReadOnlyList<CoreValue> suppressed,
            IReadOnlyList<CoreValue> faults, IReadOnlyList<string> needs,
            IReadOnlyDictionary<string, string>? excluded = null, IReadOnlyDictionary<string, string>? passed = null)
        {
            Pairs = pairs; Creates = creates; Replaces = replaces; Absorbed = absorbed; Candidates = candidates;
            Suppressed = suppressed; Faults = faults; Needs = needs;
            Excluded = excluded ?? EmptyMap; Passed = passed ?? EmptyMap;
        }
    }

    public static class Topology
    {
        class GraphNode
        {
            public readonly string Id;
            public readonly string? Parent;
            public readonly double Order;
            public readonly string? RawFrom;
            public readonly string? RawProto;
            public string? From;
            public string? Proto;
            public readonly List<string> Kids = new List<string>();
            protected GraphNode(string id, string? parent, double order, string? from, string? proto)
            { Id = id; Parent = parent; Order = order; RawFrom = from; RawProto = proto; }
        }

        sealed class SNode : GraphNode
        {
            public readonly SourceNodeInput Raw;
            public readonly List<SourceName> Names = new List<SourceName>();
            public SNode(SourceNodeInput r) : base(r.Id, r.Parent, r.Order, r.From, r.Proto) => Raw = r;
        }

        sealed class TNode : GraphNode
        {
            public readonly TargetNodeInput Raw;
            public bool PartsKnown => Raw.PartsKnown;
            public TNode(TargetNodeInput r) : base(r.Id, r.Parent, r.Order, r.From, null) => Raw = r;
        }

        sealed class RuleEntry
        {
            public readonly int Table;
            public readonly string Attr, Target, TAttr;
            public readonly bool IsConst;
            public readonly CoreValue? ConstVal;
            public RuleEntry(int t, string a, string tg, string ta, bool c = false, CoreValue? cv = null)
            { Table = t; Attr = a; Target = tg; TAttr = ta; IsConst = c; ConstVal = cv; }
        }

        readonly struct WrittenKey : IEquatable<WrittenKey>
        {
            public readonly string Source, Target, Attr;
            public WrittenKey(string s, string t, string a) { Source = s; Target = t; Attr = a; }
            public bool Equals(WrittenKey o) => string.Equals(Source, o.Source, StringComparison.Ordinal) &&
                string.Equals(Target, o.Target, StringComparison.Ordinal) && string.Equals(Attr, o.Attr, StringComparison.Ordinal);
            public override bool Equals(object? obj) => obj is WrittenKey k && Equals(k);
            public override int GetHashCode()
            {
                unchecked
                {
                    var h = Source != null ? StringComparer.Ordinal.GetHashCode(Source) : 0;
                    h = (h * 397) ^ (Target != null ? StringComparer.Ordinal.GetHashCode(Target) : 0);
                    return (h * 397) ^ (Attr != null ? StringComparer.Ordinal.GetHashCode(Attr) : 0);
                }
            }
        }

        static readonly List<string> EmptyIds = new List<string>(0);
        static readonly List<RuleMatch> EmptyMatches = new List<RuleMatch>(0);

        sealed class PairState { public string? Paired, Via; public bool Held, Excluded, Passed, Free, Absorbed; }
        sealed class RuleMatch
        {
            public readonly string Key, Reach; public readonly string? Role; public readonly RuleEntry Row; public readonly SlotRank Rank;
            public RuleMatch(string k, RuleEntry r, SlotRank rk, string rc, string? ro) { Key = k; Row = r; Rank = rk; Reach = rc; Role = ro; }
        }

        static CoreValue S(string s) => CoreValue.FromString(s);
        static CoreValue StrArr(IEnumerable<string> xs) => CoreValue.FromArray(xs.Select(S));
        static CoreValue Fault(string kind, params (string Key, CoreValue Value)[] fields)
        {
            var d = new Dictionary<string, CoreValue>(fields.Length + 1, StringComparer.Ordinal) { ["kind"] = S(kind) };
            foreach (var (k, v) in fields) d[k] = v;
            return CoreValue.FromObject(d);
        }

        static Dictionary<string, T> BuildForest<T>(IEnumerable<T> raw, string side, List<CoreValue> faults) where T : GraphNode
        {
            var all = new Dictionary<string, T?>(StringComparer.Ordinal);
            var ids = new List<string>();
            foreach (var n in raw)
            {
                if (string.IsNullOrEmpty(n.Id)) { faults.Add(Fault("malformed", ("side", S(side)))); continue; }
                if (all.TryGetValue(n.Id, out var prior)) { if (prior != null) faults.Add(Fault("duplicate", ("side", S(side)), ("node", S(n.Id)))); all[n.Id] = null; }
                else { all[n.Id] = n; ids.Add(n.Id); }
            }
            var stack = new Stack<string>();
            var nodes = new Dictionary<string, T>(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                var n = all[id]; if (n == null) continue;
                if (n.Parent == null) stack.Push(id);
                else if (all.TryGetValue(n.Parent, out var p) && p != null) p.Kids.Add(id);
                else faults.Add(Fault("dangling", ("side", S(side)), ("node", S(id))));
            }
            while (stack.Count > 0)
            {
                var n = all[stack.Pop()]!;
                nodes[n.Id] = n;
                foreach (var k in n.Kids) stack.Push(k);
                n.Kids.Sort((a, b) => all[a]!.Order.CompareTo(all[b]!.Order));
            }
            foreach (var id in ids)
            {
                var n = all[id];
                if (n != null && !nodes.ContainsKey(id) && n.Parent != null && all.TryGetValue(n.Parent, out var p) && p != null)
                    faults.Add(Fault("unreachable", ("side", S(side)), ("node", S(id))));
            }
            return nodes;
        }

        static List<string> DerivationOrder<T>(Dictionary<string, T> nodes, string side, List<CoreValue> faults, bool siblingsToo) where T : GraphNode
        {
            foreach (var n in nodes.Values)
            {
                n.From = n.RawFrom != null && nodes.ContainsKey(n.RawFrom) ? n.RawFrom : null;
                if (n.RawFrom != null && n.From == null) faults.Add(Fault("dangling-derivation", ("side", S(side)), ("node", S(n.Id))));
                n.Proto = side == "source" && n.RawProto != null && nodes.ContainsKey(n.RawProto) ? n.RawProto : null;
                if (side == "source" && n.RawProto != null && n.Proto == null) faults.Add(Fault("dangling-derivation", ("side", S(side)), ("node", S(n.Id))));
            }
            var ids = new List<string>(nodes.Keys);
            List<string> Order(Dictionary<string, HashSet<string>>? families)
            {
                var ready = new Stack<int>();
                var result = new List<string>(ids.Count);
                var uses = new Dictionary<string, List<(HashSet<string> Deps, Dictionary<string, int> Members, bool Shared)>>(StringComparer.Ordinal);
                var shared = new Dictionary<HashSet<string>, (HashSet<string> Deps, Dictionary<string, int> Members, bool Shared)>();
                for (var idx = 0; idx < ids.Count; idx++)
                {
                    var n = nodes[ids[idx]];
                    HashSet<string>? fam = null;
                    if (families != null) families.TryGetValue(n.Id, out fam);
                    if (fam == null || !shared.TryGetValue(fam, out var wait))
                    {
                        var deps = fam != null ? new HashSet<string>(fam, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
                        if (fam == null)
                        {
                            if (siblingsToo && n.Parent != null) deps.Add(n.Parent);
                            if (n.From != null) deps.Add(n.From);
                            if (n.Proto != null) deps.Add(n.Proto);
                        }
                        if (deps.Count == 0) { ready.Push(idx); continue; }
                        wait = (deps, new Dictionary<string, int>(StringComparer.Ordinal), fam != null);
                        if (fam != null) shared[fam] = wait;
                        foreach (var d in deps) { if (!uses.TryGetValue(d, out var l)) uses[d] = l = new List<(HashSet<string>, Dictionary<string, int>, bool)>(); l.Add(wait); }
                    }
                    wait.Members[n.Id] = idx;
                }
                var released = new List<int>();
                while (ready.Count > 0)
                {
                    var id = ids[ready.Pop()];
                    result.Add(id);
                    if (!uses.TryGetValue(id, out var dependents)) continue;
                    released.Clear();
                    for (var di = 0; di < dependents.Count; di++)
                    {
                        var w = dependents[di];
                        w.Deps.Remove(id);
                        if (w.Deps.Count == 0) { released.AddRange(w.Members.Values); w.Members.Clear(); }
                        else if (w.Shared && w.Deps.Count == 1)
                        {
                            var last = w.Deps.First();
                            if (w.Members.TryGetValue(last, out var li)) { released.Add(li); w.Members.Remove(last); }
                        }
                    }
                    if (released.Count > 1) released.Sort();
                    for (var ri = 0; ri < released.Count; ri++) ready.Push(released[ri]);
                }
                return result;
            }
            var core = Order(null);
            if (core.Count != nodes.Count)
            {
                var done = new HashSet<string>(core, StringComparer.Ordinal);
                foreach (var n in nodes.Values)
                    if (!done.Contains(n.Id) && (n.From != null || n.Proto != null))
                    { n.From = n.Proto = null; faults.Add(Fault("cyclic-derivation", ("side", S(side)), ("node", S(n.Id)))); }
                core = Order(null);
            }
            if (!siblingsToo) return core;
            var fams = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var mem = new List<string>();
            foreach (var p in nodes.Values)
            {
                if (p.Kids.Count < 2) continue;
                mem.Clear();
                for (var ki = 0; ki < p.Kids.Count; ki++)
                {
                    var k = p.Kids[ki];
                    if (nodes[k].From != null || nodes[k].Proto != null) mem.Add(k);
                }
                if (mem.Count < 2) continue;
                var deps = new HashSet<string>(StringComparer.Ordinal) { p.Id };
                for (var mi = 0; mi < mem.Count; mi++)
                {
                    var m = nodes[mem[mi]];
                    if (m.From is string fr) deps.Add(fr);
                    if (m.Proto is string pr) deps.Add(pr);
                }
                for (var mi = 0; mi < mem.Count; mi++) fams[mem[mi]] = deps;
            }
            if (fams.Count == 0) return core;
            var res = Order(fams);
            if (res.Count == nodes.Count) return res;
            var ok = new HashSet<string>(res, StringComparer.Ordinal);
            foreach (var k in fams.Keys.ToList()) if (!ok.Contains(k)) fams.Remove(k);
            return Order(fams);
        }

        public static TopologyResult ResolveTopology(TopologyInput sourceInput, TopologyTargetInput targetInput,
            IReadOnlyList<IReadOnlyList<string[]>> rawRules, TopologyOwnership ownership, TopologyPolicy? policy = null)
        {
            policy ??= new TopologyPolicy();
            var faults = new List<CoreValue>();
            var suppressed = new List<CoreValue>();
            var needs = new HashSet<string>(StringComparer.Ordinal);

            var sNodes = BuildForest(sourceInput.Nodes.Select(n => new SNode(n)), "source", faults);
            foreach (var n in sNodes.Values)
            {
                foreach (var nm in n.Raw.Names)
                    if (!string.IsNullOrEmpty(nm.Key) && (nm.Reach == "spec" || nm.Reach == "gen" || (nm.Reach == "comp" && (nm.Role == null || nm.Role == "member" || nm.Role == "root"))))
                        n.Names.Add(nm);
                if (n.Names.Count != n.Raw.Names.Count) faults.Add(Fault("malformed", ("side", S("source")), ("node", S(n.Id))));
            }
            var sOrder = DerivationOrder(sNodes, "source", faults, true);
            var preorder = new List<string>(sNodes.Count);
            void VisitPre(string id) { preorder.Add(id); foreach (var k in sNodes[id].Kids) VisitPre(k); }
            foreach (var n in sNodes.Values) if (n.Parent == null) VisitPre(n.Id);

            var tNodes = BuildForest(targetInput.Nodes.Select(n => new TNode(n)), "target", faults);
            DerivationOrder(tNodes, "target", faults, false);

            var partOwner = new Dictionary<string, string>(StringComparer.Ordinal);
            var inheritedIndex = new Dictionary<string, List<TNode>>(StringComparer.Ordinal);
            foreach (var k in targetInput.InheritedParts) if (!inheritedIndex.ContainsKey(k)) inheritedIndex[k] = new List<TNode>();
            void IndexTarget(TNode n)
            {
                foreach (var kv in n.Raw.Parts) { partOwner[kv.Value] = n.Id; if (inheritedIndex.TryGetValue(kv.Key, out var l)) l.Add(n); }
                foreach (var k in n.Kids) IndexTarget(tNodes[k]);
            }
            foreach (var n in tNodes.Values) if (n.Parent == null) IndexTarget(n);

            string? QueryPart(string id, string key)
            {
                if (tNodes.TryGetValue(id, out var node) && node.Raw.Parts.TryGetValue(key, out var direct)) return direct;
                if (inheritedIndex.TryGetValue(key, out var list))
                    foreach (var child in list)
                        for (var p = child.Parent; p != null && tNodes.TryGetValue(p, out var pn) && pn.PartsKnown; p = pn.Parent)
                            if (p == id) return child.Raw.Parts[key];
                return null;
            }

            Dictionary<string, List<RuleEntry>> pairsRule = NewMap(), excludesRule = NewMap(), passesRule = NewMap(),
                writesRule = NewMap(), partsRule = NewMap(), placesRule = NewMap();
            static Dictionary<string, List<RuleEntry>> NewMap() => new Dictionary<string, List<RuleEntry>>(StringComparer.Ordinal);
            static void AddRule(Dictionary<string, List<RuleEntry>> m, string k, RuleEntry e) { if (!m.TryGetValue(k, out var l)) m[k] = l = new List<RuleEntry>(); l.Add(e); }
            for (var t = 0; t < rawRules.Count; t++)
                foreach (var row in rawRules[t])
                {
                    var ok = row != null && row.Length == 4 && row[0] != null && row[1] != null && row[2] != null && row[3] != null && row[0].Length > 0;
                    if (ok && row![1].Length == 0 && row[3].Length == 0 && row[2] == Rules.None) AddRule(excludesRule, row[0], new RuleEntry(t, "", row[2], ""));
                    else if (ok && row![1].Length == 0 && row[3].Length == 0 && row[2] == Rules.Pass) AddRule(passesRule, row[0], new RuleEntry(t, "", row[2], ""));
                    else if (ok && row![1].Length == 0 && row[3].Length == 0 && row[2].Length > 1 && row[2][0] == '=') AddRule(pairsRule, row[0], new RuleEntry(t, "", row[2].Substring(1), ""));
                    else if (ok && row![1].Length == 0 && row[3].Length == 0 && row[2].StartsWith("./", StringComparison.Ordinal) && row[2].Length > 2) AddRule(partsRule, row[0], new RuleEntry(t, "", row[2], ""));
                    else if (ok && row![1].Length == 0 && row[3].Length == 0 && row[2].Length > 1 && row[2][0] == '^') AddRule(placesRule, row[0], new RuleEntry(t, "", row[2].Substring(1), ""));
                    else if (ok && row![1].Length != 0 && row[3].Length != 0 && (row[2] == "." || (row[2].StartsWith("./", StringComparison.Ordinal) && row[2].Length > 2) || (row[2].Length > 1 && row[2][0] == '=')))
                    {
                        if (row[1].StartsWith("=", StringComparison.Ordinal))
                        {
                            if (!CanonicalJson.TryParseScalar(row[1], out var cv)) faults.Add(Fault("bad-row", ("row", CoreValue.FromArray(row.Select(x => x == null ? CoreValue.Null : S(x))))));
                            else AddRule(writesRule, row[0], new RuleEntry(t, row[1], row[2], row[3], true, cv));
                        }
                        else AddRule(writesRule, row[0], new RuleEntry(t, row[1], row[2], row[3]));
                    }
                    else faults.Add(Fault("bad-row", ("row", CoreValue.FromArray((row ?? Array.Empty<string>()).Select(x => x == null ? CoreValue.Null : S(x))))));
                }

            bool Exists(string t) => tNodes.ContainsKey(t) || partOwner.ContainsKey(t);
            void Missing(string t, CoreValue fault) { if (targetInput.Complete) faults.Add(fault); else needs.Add(t); }

            var records = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var (src, tgt) in ownership.Records)
            {
                if (!sNodes.ContainsKey(src)) { faults.Add(Fault("orphan", ("source", S(src)), ("target", S(tgt)))); continue; }
                if (!records.TryGetValue(src, out var set)) records[src] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(tgt);
            }
            var claims = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (tgt, path) in ownership.Claims) { if (!claims.TryGetValue(tgt, out var l)) claims[tgt] = l = new List<string>(); l.Add(path); }
            bool Claimed(string tgt, string path) => claims.TryGetValue(tgt, out var l) && l.Any(p => WriteClaims.Overlaps(p, path));
            var written = new HashSet<WrittenKey>();
            for (var wi = 0; wi < ownership.Written.Count; wi++)
            {
                var w = ownership.Written[wi];
                written.Add(new WrittenKey(w.Source, w.Target, w.Attr));
            }

            var stepsMemo = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            Dictionary<string, int> StepsOf(string t)
            {
                if (stepsMemo.TryGetValue(t, out var cached)) return cached;
                var map = new Dictionary<string, int>(StringComparer.Ordinal);
                var d = 0;
                for (var x = t; x != null && !map.ContainsKey(x); x = tNodes.TryGetValue(x, out var tn) ? tn.From : null) map[x] = d++;
                return stepsMemo[t] = map;
            }
            var instCache = new Dictionary<string, Dictionary<string, (int Depth, List<string> Ids)>>(StringComparer.Ordinal);
            var copyCache = new Dictionary<string, Dictionary<string, (int Depth, List<string> Ids)>>(StringComparer.Ordinal);
            List<string> Nearest(string root, string master, HashSet<string>? blocked)
            {
                var cache = blocked != null ? instCache : copyCache;
                if (!cache.TryGetValue(root, out var index))
                {
                    index = new Dictionary<string, (int, List<string>)>(StringComparer.Ordinal);
                    var stack = new Stack<string>(tNodes[root].Kids);
                    while (stack.Count > 0)
                    {
                        var id = stack.Pop();
                        if (blocked != null && blocked.Contains(id)) continue;
                        foreach (var k in tNodes[id].Kids) stack.Push(k);
                        foreach (var kv in StepsOf(id))
                        {
                            if (blocked != null && kv.Value == 0) continue;
                            if (!index.TryGetValue(kv.Key, out var best) || kv.Value < best.Depth) index[kv.Key] = (kv.Value, new List<string> { id });
                            else if (kv.Value == best.Depth) best.Ids.Add(id);
                        }
                    }
                    cache[root] = index;
                }
                if (!index.TryGetValue(master, out var hit)) return EmptyIds;
                if (hit.Ids.Count > 1) hit.Ids.Sort(StringComparer.Ordinal);
                return hit.Ids;
            }
            bool Within(string target, string root) { for (var t = target; t != null && tNodes.TryGetValue(t, out var tn); t = tn.Parent) if (t == root) return true; return false; }
            bool IsMember(string t) => tNodes.TryGetValue(t, out var n) && n.From != null && n.Parent != null && tNodes.TryGetValue(n.Parent, out var p) && p.From != null && tNodes.TryGetValue(n.From, out var fn) && fn.Parent != null && Within(fn.Parent, p.From);

            var matchScratch = new List<RuleMatch>(8);
            void FillMatches(SNode s, Dictionary<string, List<RuleEntry>> map, List<RuleMatch> dst, bool direct = false)
            {
                dst.Clear();
                if (map.Count == 0) return;
                for (var i = 0; i < s.Names.Count; i++)
                {
                    var nm = s.Names[i];
                    if (!map.TryGetValue(nm.Key, out var rows)) continue;
                    for (var ri = 0; ri < rows.Count; ri++)
                    {
                        var row = rows[ri];
                        if (!direct || row.Target.StartsWith("=", StringComparison.Ordinal))
                            dst.Add(new RuleMatch(nm.Key, row, new SlotRank(i, row.Table), nm.Reach, nm.Role));
                    }
                }
            }
            List<RuleMatch> Matches(SNode s, Dictionary<string, List<RuleEntry>> map, bool direct = false)
            {
                if (map.Count == 0) return EmptyMatches;
                var res = new List<RuleMatch>();
                FillMatches(s, map, res, direct);
                return res;
            }
            List<string> BestTargets(List<RuleMatch> live)
            {
                if (live.Count == 0) return EmptyIds;
                if (live.Count == 1) return new List<string>(1) { live[0].Row.Target };
                var best = live[0].Rank;
                for (var i = 1; i < live.Count; i++) if (live[i].Rank < best) best = live[i].Rank;
                var res = new List<string>();
                for (var i = 0; i < live.Count; i++)
                {
                    if (!live[i].Rank.Equals(best)) continue;
                    var t = live[i].Row.Target;
                    if (!res.Contains(t)) res.Add(t);
                }
                if (res.Count > 1) res.Sort(StringComparer.Ordinal);
                return res;
            }
            void SuppressGen(string id, List<RuleMatch> ms, bool allowComp = false)
            {
                if (ms.Count == 0) return;
                for (var i = 0; i < ms.Count; i++)
                {
                    var m = ms[i];
                    if (m.Reach != "spec" && !(allowComp && m.Reach == "comp"))
                        suppressed.Add(Fault("gen-spec-only", ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("target", SlotTarget.ForNode(m.Row.Target).ToValue())));
                }
            }

            var state = new Dictionary<string, PairState>(StringComparer.Ordinal);
            var absorbed = new HashSet<string>(StringComparer.Ordinal);
            var passed = new Dictionary<string, string>(StringComparer.Ordinal);
            var excluded = new Dictionary<string, string>(StringComparer.Ordinal);
            var flattened = new Dictionary<string, string?>(StringComparer.Ordinal);
            var slots = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            string? EffectiveParentOf(string id) => flattened.TryGetValue(id, out var f) ? f : sNodes.TryGetValue(id, out var n) ? n.Parent : null;
            List<string> EffectiveKids(string id) => passed.Count > 0 ? (slots.TryGetValue(id, out var l) ? l : EmptyIds) : sNodes[id].Kids;

            if (excludesRule.Count > 0 || passesRule.Count > 0)
                foreach (var id in preorder)
                {
                    var s = sNodes[id];
                    var none = Matches(s, excludesRule); SuppressGen(id, none);
                    var exKey = none.FirstOrDefault(m => m.Reach == "spec")?.Key ?? (s.Parent != null && excluded.TryGetValue(s.Parent, out var pe) ? pe : null);
                    if (exKey != null) excluded[id] = exKey;
                    if (passesRule.Count == 0) continue;
                    var pass = Matches(s, passesRule);
                    if (exKey == null) SuppressGen(id, pass, true);
                    var through = pass.FirstOrDefault(m => m.Reach != "gen");
                    if (through != null && exKey == null) passed[id] = through.Key;
                    if (s.Parent != null && passed.ContainsKey(s.Parent)) flattened[id] = EffectiveParentOf(s.Parent);
                    var par = EffectiveParentOf(id);
                    if (par == null || passed.ContainsKey(id)) continue;
                    if (!slots.TryGetValue(par, out var kl)) slots[par] = kl = new List<string>();
                    kl.Add(id);
                }

            var memberTargets = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            PairState? Choose(string id, Dictionary<string, List<RuleEntry>> rows)
            {
                var all = Matches(sNodes[id], rows);
                if (all.Count == 0) return null;
                SuppressGen(id, all);
                if (ReferenceEquals(rows, pairsRule) && sNodes[id].Parent != null)
                {
                    var mems = all.Where(m => m.Reach == "comp" && m.Role != "root" && tNodes.ContainsKey(m.Row.Target)).ToList();
                    if (mems.Count > 0) memberTargets[id] = BestTargets(mems);
                }
                var live = new List<RuleMatch>(); var dead = false;
                foreach (var m in all) if (m.Reach == "spec")
                {
                    if (tNodes.ContainsKey(m.Row.Target)) live.Add(m);
                    else { Missing(m.Row.Target, Fault("dead-target", ("source", S(id)), ("target", S(m.Row.Target)))); dead = true; }
                }
                var targets = BestTargets(live);
                if (targets.Count > 1) { faults.Add(Fault("conflict", ("source", S(id)), ("targets", StrArr(targets)))); return new PairState { Held = true }; }
                if (targets.Count == 1) return new PairState { Paired = targets[0], Via = "rule" };
                return dead && (ReferenceEquals(rows, placesRule) || !targetInput.Complete) ? new PairState { Held = true } : null;
            }

            foreach (var id in sNodes.Keys)
            {
                if (excluded.ContainsKey(id)) { state[id] = new PairState { Excluded = true }; continue; }
                if (passed.ContainsKey(id)) { state[id] = new PairState { Passed = true }; continue; }
                var direct = Choose(id, pairsRule);
                if (direct != null) { state[id] = direct; continue; }
                if (!records.TryGetValue(id, out var recs)) continue;
                var liveRecs = recs.Where(tNodes.ContainsKey).OrderBy(x => x, StringComparer.Ordinal).ToList();
                foreach (var t in recs) if (!tNodes.ContainsKey(t)) Missing(t, Fault("orphan", ("source", S(id)), ("target", S(t))));
                if (liveRecs.Count > 1) { faults.Add(Fault("conflict", ("source", S(id)), ("targets", StrArr(liveRecs)))); state[id] = new PairState { Held = true }; }
                else if (liveRecs.Count == 1) state[id] = new PairState { Paired = liveRecs[0], Via = "record" };
                else if (recs.Count > 0 && !targetInput.Complete) state[id] = new PairState { Held = true };
            }
            foreach (var id in ownership.Detached) if (sNodes.ContainsKey(id) && !state.ContainsKey(id)) state[id] = new PairState { Held = true };

            var placeOf = new Dictionary<string, string>(StringComparer.Ordinal);
            if (placesRule.Count > 0)
                foreach (var id in sNodes.Keys)
                {
                    if (excluded.ContainsKey(id) || passed.ContainsKey(id) || (state.TryGetValue(id, out var st) && st.Paired != null)) continue;
                    var pl = Choose(id, placesRule);
                    if (pl?.Paired != null) placeOf[id] = pl.Paired; else if (pl != null) state[id] = pl;
                }
            foreach (var kv in memberTargets)
                if (kv.Value.Count > 1 && !state.ContainsKey(kv.Key) && !placeOf.ContainsKey(kv.Key))
                { faults.Add(Fault("conflict", ("source", S(kv.Key)), ("targets", StrArr(kv.Value)))); state[kv.Key] = new PairState { Held = true }; }

            static string? InheritedMaster(string? id, bool proto, Dictionary<string, PairState> stMap, Dictionary<string, SNode> snMap)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                while (id != null && seen.Add(id))
                {
                    if (stMap.TryGetValue(id, out var st) && st.Paired != null) return st.Paired;
                    if (!snMap.TryGetValue(id, out var next)) break;
                    id = proto ? (next.Proto ?? next.From) : next.From;
                }
                return null;
            }
            string? ComponentOf(SNode s) => memberTargets.TryGetValue(s.Id, out var ts) && ts.Count == 1 && !placeOf.ContainsKey(s.Id) ? ts[0] : null;
            string? SlotMasterIn(SNode s, bool useComp) => (useComp ? ComponentOf(s) : null) ?? InheritedMaster(s.From, false, state, sNodes);
            string? ProtoMasterIn(SNode s)
            {
                if (s.Proto != null) return InheritedMaster(s.Proto, true, state, sNodes);
                var local = s.Raw.Anchor && s.From != null && state.TryGetValue(s.Id, out var st) && st.Via == "rule" ? st.Paired : ComponentOf(s);
                return local != null && tNodes.TryGetValue(local, out var tn) && tn.Raw.Instantiable == true ? local : InheritedMaster(s.From, false, state, sNodes);
            }
            string? TemplateIn(SNode s)
            {
                var tgt = ProtoMasterIn(s);
                if (tgt != null) foreach (var step in StepsOf(tgt).Keys) if (tNodes.TryGetValue(step, out var tn) && tn.Raw.Instantiable != false) return tgt;
                return null;
            }

            var eligible = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in sNodes.Keys) if (!state.ContainsKey(id)) eligible.Add(id);
            var taken = new HashSet<string>(StringComparer.Ordinal);
            foreach (var st in state.Values) if (st.Paired != null) taken.Add(st.Paired);
            var twins = new Dictionary<string, Dictionary<string, List<SNode>>>(StringComparer.Ordinal);
            bool UniqueSlot(SNode s, string master, Func<string, bool> isElig)
            {
                var par = EffectiveParentOf(s.Id);
                if (placeOf.ContainsKey(s.Id) || par == null) return true;
                if (!twins.TryGetValue(par, out var groups))
                {
                    var children = EffectiveKids(par);
                    if (children.Count <= 1) return true;
                    groups = new Dictionary<string, List<SNode>>(StringComparer.Ordinal);
                    var allResolved = true;
                    for (var ci = 0; ci < children.Count; ci++)
                    {
                        var ch = sNodes[children[ci]];
                        var m = SlotMasterIn(ch, true);
                        if (m != null) { if (!groups.TryGetValue(m, out var gl)) groups[m] = gl = new List<SNode>(); gl.Add(ch); }
                        if (allResolved && ch.From != null && !(state.TryGetValue(ch.From, out var fst) && fst.Paired != null))
                            allResolved = false;
                    }
                    if (allResolved) twins[par] = groups;
                }
                return !groups.TryGetValue(master, out var g) || g.All(ch => ch == s || !isElig(ch.Id));
            }

            var settled = new HashSet<string>(state.Keys, StringComparer.Ordinal);
            var shared = new Dictionary<string, string>(StringComparer.Ordinal);
            for (;;)
            {
                twins.Clear();
                foreach (var k in state.Keys.Where(k => !settled.Contains(k)).ToList()) state.Remove(k);
                var passFaults = new List<CoreValue>();
                foreach (var id in sOrder)
                {
                    if (state.ContainsKey(id)) continue;
                    var s = sNodes[id];
                    if (shared.TryGetValue(id, out var stT)) { passFaults.Add(Fault("ambiguous", ("source", S(id)), ("targets", StrArr(new[] { stT })))); state[id] = new PairState { Held = true }; continue; }
                    var ep = EffectiveParentOf(id);
                    var par = ep != null && state.TryGetValue(ep, out var pst) ? pst.Paired : null;
                    placeOf.TryGetValue(id, out var place);
                    if (place != null && par != null && !Within(place, par)) { passFaults.Add(Fault("conflict", ("source", S(id)), ("targets", StrArr(new[] { par, place }.OrderBy(x => x, StringComparer.Ordinal))))); state[id] = new PairState { Held = true }; continue; }
                    var scope = place ?? par;
                    var master = SlotMasterIn(s, scope != null && place == null);
                    if (master != null && scope != null)
                    {
                        var cands = Nearest(scope, master, taken);
                        if (cands.Count == 1 && UniqueSlot(s, master, eligible.Contains)) { state[id] = new PairState { Paired = cands[0], Via = "derived" }; continue; }
                        if (cands.Count > 0) { passFaults.Add(Fault("ambiguous", ("source", S(id)), ("targets", StrArr(cands)))); state[id] = new PairState { Held = true }; continue; }
                    }
                    state[id] = new PairState { Free = true };
                }
                var byTarget = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var kv in state) if (kv.Value.Via == "derived" && kv.Value.Paired != null)
                    { if (!byTarget.TryGetValue(kv.Value.Paired, out var l)) byTarget[kv.Value.Paired] = l = new List<string>(); l.Add(kv.Key); }
                bool SepDefs(List<string> ids)
                {
                    var ps = ids.Select(EffectiveParentOf).ToList();
                    return new HashSet<string?>(ps, StringComparer.Ordinal).Count == ids.Count
                        && ids.All(id => sNodes[id].Raw.Anchor && !placeOf.ContainsKey(id))
                        && ps.All(p => p != null && sNodes[p].Raw.Anchor && state.TryGetValue(p, out var pst) && pst.Paired != null)
                        && new HashSet<string>(ps.Select(p => state[p!].Paired!), StringComparer.Ordinal).Count == 1;
                }
                var clash = byTarget.Where(kv => kv.Value.Count > 1 && !SepDefs(kv.Value)).ToList();
                if (clash.Count == 0) { faults.AddRange(passFaults); break; }
                foreach (var kv in clash) foreach (var id in kv.Value) shared[id] = kv.Key;
            }

            foreach (var kv in records) foreach (var t in kv.Value) if (tNodes.ContainsKey(t) && state[kv.Key].Paired != t) faults.Add(Fault("stale", ("source", S(kv.Key)), ("target", S(t))));
            var roots = new HashSet<string>(records.SelectMany(kv => kv.Value.Where(t => state[kv.Key].Paired == t)), StringComparer.Ordinal);
            var ownMemo = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool OwnsNode(string t) => ownMemo.TryGetValue(t, out var c) ? c : ownMemo[t] = tNodes.TryGetValue(t, out var n) && (roots.Contains(t) || (n.Parent != null && IsMember(t) && OwnsNode(n.Parent)));
            bool Owns(string t) => OwnsNode(t) || (partOwner.TryGetValue(t, out var o) && OwnsNode(o));

            var pairedCount = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var st in state.Values) if (st.Paired != null) pairedCount[st.Paired] = pairedCount.TryGetValue(st.Paired, out var c) ? c + 1 : 1;
            var replaces = new List<(string Seed, SlotTarget Target, string? From, string To)>();
            var replaced = new Dictionary<string, (string Image, string Target)>(StringComparer.Ordinal);
            void ResetDerived(string sid) { var st = new Stack<string>(sNodes[sid].Kids); while (st.Count > 0) { var k = st.Pop(); if (state[k].Via == "derived") state[k] = new PairState { Free = true }; foreach (var ck in sNodes[k].Kids) st.Push(ck); } }
            foreach (var id in sOrder)
            {
                var s = sNodes[id]; var t = state[id].Paired; if (t == null) continue;
                var pm = ProtoMasterIn(s);
                if (pm != null && !StepsOf(t).ContainsKey(pm))
                {
                    var isSwap = s.Proto != null || (tNodes[t].From != null && tNodes[pm].Parent == null);
                    if (isSwap && Owns(t) && pairedCount[t] == 1) { replaces.Add((id, SlotTarget.ForNode(t), tNodes[t].From, pm)); replaced[id] = (pm, t); ResetDerived(id); }
                    else { faults.Add(Fault("mismatch", ("master", S(pm)), ("source", S(id)), ("target", S(t)))); if (isSwap && !Owns(t)) suppressed.Add(Fault("non-owned-swap", ("source", S(id)), ("target", SlotTarget.ForNode(t).ToValue()))); }
                }
                else if (s.Proto != null && pm == null)
                {
                    var sm = SlotMasterIn(s, false);
                    if (sm != null && !StepsOf(t).ContainsKey(sm)) faults.Add(Fault("mismatch", ("master", S(sm)), ("source", S(id)), ("target", S(t))));
                }
            }

            var insertionPath = new HashSet<string>(StringComparer.Ordinal);
            if (policy.Insertions)
                for (var i = preorder.Count - 1; i >= 0; i--)
                {
                    var id = preorder[i]; if (excluded.ContainsKey(id) || passed.ContainsKey(id)) continue;
                    if (!sNodes[id].Raw.Inserted && !insertionPath.Contains(id)) continue;
                    insertionPath.Add(id); if (EffectiveParentOf(id) is string ep) insertionPath.Add(ep);
                }

            var managed = new HashSet<string>(StringComparer.Ordinal);
            var inSealed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in preorder)
            {
                if (excluded.ContainsKey(id) || passed.ContainsKey(id)) continue;
                var s = sNodes[id]; var st = state[id]; var ep = EffectiveParentOf(id);
                var pSealed = ep != null && inSealed.Contains(ep) && !placeOf.ContainsKey(id) && !(policy.Insertions && s.Raw.Inserted);
                if (!placeOf.ContainsKey(id) && ((ep != null && managed.Contains(ep)) || (st.Paired != null && claims.TryGetValue(st.Paired, out var cl) && cl.Contains("children")))) managed.Add(id);
                if (pSealed || (st.Paired != null && st.Paired == ProtoMasterIn(s)) || (!st.Held && TemplateIn(s) != null)) inSealed.Add(id);
            }

            var created = new Dictionary<string, (string? Image, bool Implied, SlotTarget Parent)>(StringComparer.Ordinal);
            var creates = new List<CoreValue>();
            SlotTarget? RefOf(string id) => state.TryGetValue(id, out var st) && st.Paired != null ? SlotTarget.ForNode(st.Paired) : created.ContainsKey(id) ? SlotTarget.ForSeed(id) : null;
            var last = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            SlotTarget? Append(string id, string? parentNode)
            {
                var sp = EffectiveParentOf(id); if (sp == null) return null;
                var pk = parentNode == null ? "\0seed" : "n:" + parentNode;
                if (!last.TryGetValue(sp, out var tails)) last[sp] = tails = new Dictionary<string, string>(StringComparer.Ordinal);
                tails.TryGetValue(pk, out var prev); tails[pk] = id;
                return prev != null ? RefOf(prev) : null;
            }
            bool Available(string part, string? image) => !inheritedIndex.ContainsKey(part) || (image != null && QueryPart(image, part) != null);
            CoreValue PartsOf(SNode s, string? image) => StrArr(Matches(s, writesRule).Concat(Matches(s, partsRule)).Select(m => m.Row.Target).Where(t => t.StartsWith("./", StringComparison.Ordinal)).Select(t => t.Substring(2)).Distinct(StringComparer.Ordinal).Where(p => Available(p, image)).OrderBy(x => x, StringComparer.Ordinal));
            bool IsExposed(string? id) => id != null && state.TryGetValue(id, out var st) && st.Paired != null && st.Via != "record";

            foreach (var id in preorder)
            {
                var s = sNodes[id]; var st = state[id];
                if (st.Paired != null) Append(id, tNodes[st.Paired].Parent == null ? "\0root" : tNodes[st.Paired].Parent);
                if (!st.Free) continue;
                placeOf.TryGetValue(id, out var place);
                var ep = EffectiveParentOf(id);
                var own = ep != null ? RefOf(ep) : null;
                if (place != null)
                {
                    var sw = replaces.FirstOrDefault(r => r.Target.Node != null && r.Target.Node != place && Within(place, r.Target.Node));
                    if (sw.Target != null) { faults.Add(Fault("conflict", ("source", S(id)), ("targets", StrArr(new[] { sw.Target.Node!, place }.OrderBy(x => x, StringComparer.Ordinal))))); continue; }
                }
                if (managed.Contains(id)) { absorbed.Add(id); state[id] = new PairState { Absorbed = true }; continue; }
                if (s.Raw.Anchor && ep == null && place == null) continue;
                if (ep == null && place == null) { faults.Add(Fault("unplaced", ("source", S(id)))); continue; }
                var parent = place != null ? SlotTarget.ForNode(place) : own;
                if (parent == null) { if (ep != null && absorbed.Contains(ep)) { if (IsExposed(s.From)) faults.Add(Fault("underived", ("source", S(id)))); absorbed.Add(id); state[id] = new PairState { Absorbed = true }; } continue; }
                var slotM = SlotMasterIn(s, true);
                var protoM = place != null || (ep != null && inSealed.Contains(ep)) ? ProtoMasterIn(s) : TemplateIn(s);
                var image = place != null ? null : (ep != null && created.TryGetValue(ep, out var cr) ? cr.Image : (ep != null && replaced.TryGetValue(ep, out var rp) ? rp.Image : null));
                var inCopy = slotM != null && image != null ? Nearest(image, slotM, null) : new List<string>();
                if (inCopy.Count == 1 && slotM != null && UniqueSlot(s, slotM, k => state[k].Free))
                {
                    var eff = inCopy[0];
                    if (s.Proto != null && protoM != null && !StepsOf(inCopy[0]).ContainsKey(protoM)) { replaces.Add((id, SlotTarget.ForSeed(id), inCopy[0], protoM)); eff = protoM; }
                    Append(id, parent.Node); created[id] = (eff, true, parent);
                    creates.Add(Slots.Obj(("after", CoreValue.Null), ("from", S(inCopy[0])), ("implied", CoreValue.True), ("parent", parent.ToValue()), ("parts", PartsOf(s, eff)), ("seed", S(id))));
                    continue;
                }
                var sealedP = ep != null && inSealed.Contains(ep) && !insertionPath.Contains(id);
                if (sealedP && place == null && s.From != null && !IsExposed(s.From)) { absorbed.Add(id); state[id] = new PairState { Absorbed = true }; continue; }
                if (sealedP && (IsExposed(s.From) || protoM != null)) faults.Add(Fault("underived", ("source", S(id))));
                var after = Append(id, parent.Node); created[id] = (protoM, false, parent);
                creates.Add(Slots.Obj(("after", after == null ? CoreValue.Null : after.ToValue()), ("from", protoM == null ? CoreValue.Null : S(protoM)), ("implied", CoreValue.False), ("parent", parent.ToValue()), ("parts", PartsOf(s, protoM)), ("seed", S(id))));
            }

            bool IsTemplateProtected(SNode s, SlotTarget target, SourceFact fact, string reach)
            {
                if (reach != "gen" || (!fact.Inherited && !fact.FrameRelative)) return false;
                var master = ProtoMasterIn(s) ?? SlotMasterIn(s, true); if (master == null) return false;
                if (target.Node == null) { var cp = created[target.Seed!]; return fact.Inherited && cp.Implied && cp.Image != null && StepsOf(cp.Image).ContainsKey(master); }
                var owner = partOwner.TryGetValue(target.Node, out var po) ? po : target.Node;
                if (!IsMember(owner) || (!(replaced.TryGetValue(s.Id, out var rep) && rep.Target == owner) && !StepsOf(owner).ContainsKey(master))) return false;
                if (fact.Inherited) return true;
                var parent = tNodes[owner].Parent;
                for (var p = EffectiveParentOf(s.Id); parent != null && p != null; p = EffectiveParentOf(p))
                    if (state[p].Paired is string anc) return parent != anc && Within(parent, anc);
                return false;
            }

            CoreValue TranslateVal(CoreValue v, List<string> bad)
            {
                if (v.Kind == CoreValueKind.Array) return CoreValue.FromArray(v.ArrayValue.Select(x => TranslateVal(x, bad)));
                if (v.Kind != CoreValueKind.Object) return v;
                if (v.ObjectValue.Count == 1 && v.ObjectValue.TryGetValue("$ref", out var rv) && rv.Kind == CoreValueKind.String)
                {
                    var bound = RefOf(rv.StringValue!);
                    if (bound == null) { bad.Add(rv.StringValue!); return v; }
                    return Slots.Obj(("$ref", bound.ToValue()));
                }
                return CoreValue.FromObject(v.ObjectValue.Select(kv => new KeyValuePair<string, CoreValue>(kv.Key, TranslateVal(kv.Value, bad))));
            }

            bool IsShadowedArchetype(SNode s, string part)
            {
                var partTarget = "./" + part;
                var hasDefault = false;
                foreach (var nm in s.Names)
                {
                    if (nm.Reach != "gen" || !partsRule.TryGetValue(nm.Key, out var rows) || rows.Count == 0) continue;
                    var best = rows.Min(r => r.Table);
                    if (rows.Any(r => r.Table == best && r.Target == partTarget)) { hasDefault = true; break; }
                }
                if (!hasDefault) return false;
                foreach (var nm in s.Names)
                {
                    if (nm.Reach == "gen") continue;
                    var pMatches = partsRule.TryGetValue(nm.Key, out var pr) ? pr : null;
                    var oMatches = nm.Reach == "comp" && nm.Role == "root" && pairsRule.TryGetValue(nm.Key, out var orows)
                        ? orows.Where(r => tNodes.TryGetValue(r.Target, out var tn) && tn.Raw.Instantiable == true).ToList()
                        : null;
                    var hasP = pMatches != null && pMatches.Count > 0;
                    var hasO = oMatches != null && oMatches.Count > 0;
                    if (!hasP && !hasO) continue;
                    var best = Math.Min(hasP ? pMatches!.Min(r => r.Table) : int.MaxValue, hasO ? oMatches!.Min(r => r.Table) : int.MaxValue);
                    if (hasO && oMatches!.Any(r => r.Table == best))
                        return !Matches(s, writesRule).Any(wm => wm.Reach != "gen" && wm.Row.Target == partTarget);
                    return !pMatches!.Any(r => r.Table == best && r.Target == partTarget);
                }
                return false;
            }

            var candidates = new List<SlotCandidate>();
            foreach (var id in preorder)
            {
                var s = sNodes[id]; if (excluded.ContainsKey(id)) continue;
                var isAbs = absorbed.Contains(id); var self = RefOf(id);
                var direct = policy.TargetsOnly ? self?.Node == null : policy.Execution && self == null;
                FillMatches(s, writesRule, matchScratch, direct);
                for (var mi = 0; mi < matchScratch.Count; mi++)
                {
                    var m = matchScratch[mi];
                    var row = m.Row;
                    var fact = row.IsConst ? (s.Raw.Anchor ? null : SourceFact.Set(row.ConstVal!)) : (s.Raw.Facts.TryGetValue(row.Attr, out var rf) ? rf : null);
                    if (fact == null) continue;
                    if (isAbs && !row.Target.StartsWith("=", StringComparison.Ordinal)) { suppressed.Add(Fault("sealed", ("attr", S(row.Attr)), ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("tattr", S(row.TAttr)))); continue; }
                    if (self == null && !row.Target.StartsWith("=", StringComparison.Ordinal)) { suppressed.Add(Fault("unpaired", ("attr", S(row.Attr)), ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("tattr", S(row.TAttr)))); continue; }
                    SlotTarget target;
                    if (row.Target == ".") target = self!;
                    else if (row.Target.StartsWith("./", StringComparison.Ordinal))
                    {
                        var part = row.Target.Substring(2);
                        if (self!.Seed != null) { if (!Available(part, created[self.Seed].Image)) { suppressed.Add(Fault("unowned", ("attr", S(row.Attr)), ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("tattr", S(row.TAttr)))); continue; } target = SlotTarget.ForSeed(self.Seed, part); }
                        else if (QueryPart(self.Node!, part) is string qp) target = SlotTarget.ForNode(qp);
                        else
                        {
                            var nt = SlotTarget.ForNode(self.Node!);
                            if (m.Reach != "spec" && !Owns(self.Node!)) { suppressed.Add(Fault("unowned", ("attr", S(row.Attr)), ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("target", nt.ToValue()), ("tattr", S(row.TAttr)))); continue; }
                            if (!fact.IsUnset && IsTemplateProtected(s, nt, fact, m.Reach)) { suppressed.Add(Fault("inherited", ("attr", S(row.Attr)), ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("target", nt.ToValue()), ("tattr", S(row.TAttr)))); continue; }
                            if (tNodes[self.Node!].PartsKnown && IsShadowedArchetype(s, part))
                            { suppressed.Add(Fault("shadowed-archetype", ("attr", S(row.Attr)), ("part", S(part)), ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("target", nt.ToValue()), ("tattr", S(row.TAttr)))); continue; }
                            var f = Fault("missing-part", ("part", S(part)), ("source", S(id)), ("target", S(self.Node!)));
                            if (!tNodes[self.Node!].PartsKnown) Missing(self.Node!, f); else faults.Add(f);
                            continue;
                        }
                    }
                    else { var t = row.Target.Substring(1); if (!Exists(t)) { Missing(t, Fault("dead-target", ("source", S(id)), ("target", S(t)))); continue; } target = SlotTarget.ForNode(t); }
                    if (target.Node != null && Claimed(target.Node, row.TAttr)) { suppressed.Add(Fault("claimed", ("attr", S(row.Attr)), ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("target", target.ToValue()), ("tattr", S(row.TAttr)))); continue; }
                    if (target.Node != null && m.Reach != "spec" && !Owns(target.Node)) { suppressed.Add(Fault("unowned", ("attr", S(row.Attr)), ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("target", target.ToValue()), ("tattr", S(row.TAttr)))); continue; }
                    SlotIntent intent; var fromInh = false;
                    if (fact.IsUnset) intent = SlotIntent.Unset;
                    else if (IsTemplateProtected(s, target, fact, m.Reach))
                    {
                        if (target.Node == null || !written.Contains(new WrittenKey(id, target.Node, row.TAttr)))
                        { suppressed.Add(Fault("inherited", ("attr", S(row.Attr)), ("rank", Slots.RankValue(m.Rank)), ("source", S(id)), ("target", target.ToValue()), ("tattr", S(row.TAttr)))); continue; }
                        intent = SlotIntent.Unset; fromInh = true;
                    }
                    else
                    {
                        var bad = new List<string>(); var tr = TranslateVal(fact.SetValue!, bad);
                        if (bad.Count > 0) { faults.Add(Fault("unpaired-ref", ("attr", S(row.Attr)), ("refs", StrArr(bad.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))), ("source", S(id)))); continue; }
                        intent = SlotIntent.Set(tr);
                    }
                    candidates.Add(new SlotCandidate(target, row.TAttr, m.Rank, intent, new[] { new SlotOrigin(id, row.Attr) }, fromInh));
                }
            }

            return new TopologyResult(
                CanonicalJson.ByCanon(state.Where(kv => kv.Value.Paired != null).Select(kv => StrArr(new[] { kv.Key, kv.Value.Paired!, kv.Value.Via! })), CanonicalJson.Stringify),
                CanonicalJson.ByCanon(creates, CanonicalJson.Stringify),
                CanonicalJson.ByCanon(replaces.Select(r => Slots.Obj(("from", r.From == null ? CoreValue.Null : S(r.From)), ("seed", S(r.Seed)), ("target", r.Target.ToValue()), ("to", S(r.To)))), CanonicalJson.Stringify),
                absorbed.OrderBy(x => x, StringComparer.Ordinal).ToList(),
                candidates, suppressed, faults, needs.OrderBy(x => x, StringComparer.Ordinal).ToList(), excluded, passed);
        }
    }
}
