#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoundtripCore
{
    public sealed class PlacementName
    {
        public string Token { get; }
        public string Key { get; }
        public string Rel { get; }
        public PlacementName(string token, string key, string rel) { Token = token; Key = key; Rel = rel; }
    }

    public sealed class PlacementNode
    {
        public string Id { get; }
        public string? ParentId { get; }
        public string Type { get; }
        public string? Component { get; }
        public string? Role { get; }
        public string? PropRefKey { get; }
        public bool HasChildrenKey { get; }
        public bool AllowEmptyChildrenKey { get; }
        public bool IsSlotContainer { get; }
        public bool IsProjectTemplate { get; }
        public IReadOnlyList<PlacementName> Names { get; }
        public IReadOnlyList<string> Children { get; }

        public PlacementNode(
            string id, string? parentId, string type, string? component, string? role, string? propRefKey,
            bool hasChildrenKey, bool allowEmptyChildrenKey, bool isSlotContainer, bool isProjectTemplate,
            IReadOnlyList<PlacementName> names, IReadOnlyList<string> children)
        {
            Id = id; ParentId = parentId; Type = type; Component = component; Role = role; PropRefKey = propRefKey;
            HasChildrenKey = hasChildrenKey; AllowEmptyChildrenKey = allowEmptyChildrenKey;
            IsSlotContainer = isSlotContainer; IsProjectTemplate = isProjectTemplate;
            Names = names; Children = children;
        }
    }

    public sealed class PlacementInput
    {
        public IReadOnlyList<PlacementNode> Nodes { get; }
        public IReadOnlyList<string> RootIds { get; }
        public IReadOnlyDictionary<string, string> Definitions { get; }
        public IReadOnlyCollection<string> GeneratedComponents { get; }
        public IReadOnlyDictionary<string, IReadOnlyCollection<string>>? LegacySlots { get; }

        public PlacementInput(
            IReadOnlyList<PlacementNode> nodes, IReadOnlyList<string> rootIds,
            IReadOnlyDictionary<string, string> definitions, IReadOnlyCollection<string> generatedComponents,
            IReadOnlyDictionary<string, IReadOnlyCollection<string>>? legacySlots = null)
        {
            Nodes = nodes; RootIds = rootIds; Definitions = definitions;
            GeneratedComponents = generatedComponents; LegacySlots = legacySlots;
        }
    }

    public sealed class PlacementRemoval
    {
        public string Binding { get; }
        public string? ReplacementId { get; }
        public IReadOnlyList<(string OldKey, string NewKey)> Members { get; }
        public PlacementRemoval(string binding, string? replacementId, IReadOnlyList<(string OldKey, string NewKey)>? members = null)
        {
            Binding = binding; ReplacementId = replacementId;
            Members = members ?? Array.Empty<(string, string)>();
        }
    }

    public sealed class PlacementHost
    {
        public string Key { get; }
        public bool Complete { get; internal set; } = true;
        public List<string> Additions { get; } = new List<string>();
        public List<PlacementRemoval> Removals { get; } = new List<PlacementRemoval>();
        public PlacementHost(string key) => Key = key;
    }

    public sealed class PlacementResult
    {
        public HashSet<string> Expanded { get; } = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> Mounts { get; } = new HashSet<string>(StringComparer.Ordinal);
        public Dictionary<string, string> InheritedBy { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, PlacementHost> Hosts { get; } = new Dictionary<string, PlacementHost>(StringComparer.Ordinal);
        public Dictionary<string, HashSet<string>> DetachedTokens { get; } = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    }

    public static class Placement
    {
        static string? BindingOf(PlacementNode n, string token) =>
            n.Names.FirstOrDefault(x => x.Token == token)?.Key;

        static string? RelOf(PlacementNode n, string token) =>
            n.Names.FirstOrDefault(x => x.Token == token)?.Rel;

        static HashSet<string> RetainedMembers(
            List<(string Id, PlacementNode Node)> live, List<(string Id, PlacementNode Node)> defaults)
        {
            var order = new Dictionary<string, int>(defaults.Count, StringComparer.Ordinal);
            var defMap = new Dictionary<string, PlacementNode>(defaults.Count, StringComparer.Ordinal);
            for (var i = 0; i < defaults.Count; i++) { order[defaults[i].Id] = i; defMap[defaults[i].Id] = defaults[i].Node; }
            var tails = new List<string>();
            var prev = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (id, child) in live)
            {
                if (!defMap.TryGetValue(id, out var orig) || child.Type != orig.Type || child.Component != orig.Component) continue;
                var lo = 0; var hi = tails.Count;
                var pos = order[id];
                while (lo < hi)
                {
                    var mid = (lo + hi) >> 1;
                    if (order[tails[mid]] < pos) lo = mid + 1; else hi = mid;
                }
                prev[id] = lo > 0 ? tails[lo - 1] : null;
                if (lo == tails.Count) tails.Add(id); else tails[lo] = id;
            }
            var retained = new HashSet<string>(StringComparer.Ordinal);
            for (var cur = tails.Count > 0 ? tails[tails.Count - 1] : null; cur != null; cur = prev.TryGetValue(cur, out var p) ? p : null)
                retained.Add(cur);
            return retained;
        }

        static List<(string OldKey, string NewKey)> ReplacementMembers(
            Dictionary<string, PlacementNode> byId,
            PlacementNode original, PlacementNode replacement, string hostKey, PlacementNode? definition)
        {
            List<PlacementNode> Descendants(PlacementNode root)
            {
                var all = new List<PlacementNode>();
                void Walk(PlacementNode n)
                {
                    all.Add(n);
                    foreach (var cid in n.Children)
                        if (byId.TryGetValue(cid, out var c)) Walk(c);
                }
                foreach (var cid in root.Children)
                    if (byId.TryGetValue(cid, out var c)) Walk(c);
                return all;
            }
            var compact = !original.HasChildrenKey && definition != null;
            var before = Descendants(compact ? definition! : original);
            var after = Descendants(replacement);
            if (before.Count == 0 || after.Count == 0) return new List<(string, string)>();

            static Dictionary<string, PlacementNode?> Index(List<PlacementNode> entries, Func<PlacementNode, string?> identify)
            {
                var unique = new Dictionary<string, PlacementNode?>(StringComparer.Ordinal);
                foreach (var e in entries)
                {
                    var k = identify(e);
                    if (string.IsNullOrEmpty(k)) continue;
                    unique[k!] = unique.ContainsKey(k!) ? null : e;
                }
                return unique;
            }
            var origComp = original.Component ?? "";
            var repComp = replacement.Component ?? "";
            var defaults = definition != null && !compact ? Index(Descendants(definition), e => RelOf(e, origComp)) : null;
            string? RoleOf(PlacementNode e) =>
                e.Role ?? (defaults != null && RelOf(e, origComp) is string rk && defaults.TryGetValue(rk, out var d) && d != null ? d.Role : null);
            string? PropRefsOf(PlacementNode e) =>
                e.PropRefKey ?? (defaults != null && RelOf(e, origComp) is string rk && defaults.TryGetValue(rk, out var d) && d != null ? d.PropRefKey : null);

            var pairs = new Dictionary<PlacementNode, PlacementNode?>();
            var reverse = new Dictionary<PlacementNode, PlacementNode?>();
            static void Propose(Dictionary<PlacementNode, PlacementNode?> map, PlacementNode a, PlacementNode b) =>
                map[a] = map.TryGetValue(a, out var prev) && prev != b ? null : b;
            void Join(Func<PlacementNode, string?> left, Func<PlacementNode, string?> right)
            {
                var targets = Index(after, right);
                foreach (var kv in Index(before, left))
                {
                    if (kv.Value == null || !targets.TryGetValue(kv.Key, out var t) || t == null) continue;
                    Propose(pairs, kv.Value, t);
                    Propose(reverse, t, kv.Value);
                }
            }
            Join(e => RelOf(e, origComp), e => RelOf(e, repComp));
            Join(RoleOf, e => e.Role);
            Join(PropRefsOf, e => e.PropRefKey);

            var result = new List<(string, string)>();
            foreach (var kv in pairs)
            {
                if (kv.Value == null || !reverse.TryGetValue(kv.Value, out var rev) || rev != kv.Key) continue;
                var lr = RoleOf(kv.Key); var rr = kv.Value.Role;
                var lp = PropRefsOf(kv.Key); var rp = kv.Value.PropRefKey;
                if ((!string.IsNullOrEmpty(lr) && !string.IsNullOrEmpty(rr) && lr != rr) ||
                    (!string.IsNullOrEmpty(lp) && !string.IsNullOrEmpty(rp) && lp != rp)) continue;
                var oldKey = compact ? BindingOf(original, hostKey) + ";" + RelOf(kv.Key, origComp) : BindingOf(kv.Key, hostKey);
                var newKey = BindingOf(kv.Value, repComp);
                if (!string.IsNullOrEmpty(oldKey) && !string.IsNullOrEmpty(newKey)) result.Add((oldKey!, newKey!));
            }
            return result;
        }

        sealed class PlacementResolver
        {
            readonly PlacementInput input;
            readonly HashSet<string> generated;
            readonly Dictionary<string, PlacementNode> byId;
            internal readonly PlacementResult Info = new PlacementResult();

            internal PlacementResolver(PlacementInput input)
            {
                this.input = input;
                generated = input.GeneratedComponents is HashSet<string> hs
                    ? hs : new HashSet<string>(input.GeneratedComponents, StringComparer.Ordinal);
                byId = new Dictionary<string, PlacementNode>(input.Nodes.Count, StringComparer.Ordinal);
                foreach (var n in input.Nodes) byId[n.Id] = n;
            }

            PlacementNode? DefOf(string? token) =>
                token != null && input.Definitions.TryGetValue(token, out var did) && byId.TryGetValue(did, out var d) ? d : null;

            void Sealed(PlacementNode e)
            {
                foreach (var cid in e.Children)
                {
                    if (!byId.TryGetValue(cid, out var child)) continue;
                    if (e.IsSlotContainer) Visit(child);
                    else
                    {
                        if (child.Type == "INSTANCE" && child.Component != null && generated.Contains(child.Component))
                            Info.Expanded.Add(child.Id);
                        Sealed(child);
                    }
                }
            }

            internal void Run()
            {
                foreach (var rid in input.RootIds)
                    if (byId.TryGetValue(rid, out var root)) Visit(root);
                if (Info.Hosts.Count == 0 || Info.Mounts.Count == 0) return;
                void MarkDetached(PlacementNode cur, string token)
                {
                    if (!Info.DetachedTokens.TryGetValue(cur.Id, out var set))
                        Info.DetachedTokens[cur.Id] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(token);
                    foreach (var cid in cur.Children)
                        if (byId.TryGetValue(cid, out var c)) MarkDetached(c, token);
                }
                foreach (var mid in Info.Mounts)
                {
                    if (!byId.TryGetValue(mid, out var mount)) continue;
                    for (var pid = mount.ParentId; pid != null && byId.TryGetValue(pid, out var p); pid = p.ParentId)
                        if (Info.Hosts.TryGetValue(pid, out var h)) { MarkDetached(mount, h.Key); break; }
                }
            }

            void Visit(PlacementNode e)
            {
                if (e.IsProjectTemplate) { Sealed(e); return; }
                var key = e.Component;
                var def = e.Type == "INSTANCE" && key != null && generated.Contains(key) ? DefOf(key) : null;
                if (def == null)
                {
                    foreach (var cid in e.Children)
                        if (byId.TryGetValue(cid, out var c)) Visit(c);
                    return;
                }
                var host = new PlacementHost(key!);
                Info.Hosts[e.Id] = host;
                var legacy = input.LegacySlots != null && input.LegacySlots.TryGetValue(key!, out var ls)
                    ? new HashSet<string>(ls, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
                Compare(e, key!, host, legacy, e, def);
            }

            void Compare(PlacementNode hostNode, string key, PlacementHost host, HashSet<string> legacy, PlacementNode node, PlacementNode orig)
            {
                if ((!node.HasChildrenKey && !node.AllowEmptyChildrenKey) || (!orig.HasChildrenKey && !orig.AllowEmptyChildrenKey))
                {
                    if (node.Children.Count > 0 || orig.Children.Count > 0 || node.Id == hostNode.Id) host.Complete = false;
                    return;
                }
                var liveList = new List<(string Id, PlacementNode Node)>(node.Children.Count);
                var liveSet = new HashSet<string>(StringComparer.Ordinal);
                var liveMap = new Dictionary<string, PlacementNode>(StringComparer.Ordinal);
                foreach (var cid in node.Children)
                {
                    if (!byId.TryGetValue(cid, out var c)) continue;
                    var id = RelOf(c, key);
                    if (id == null || !liveSet.Add(id)) throw new InvalidOperationException($"Ambiguous instance member under {node.Id}");
                    liveList.Add((id, c)); liveMap[id] = c;
                }
                var defList = new List<(string Id, PlacementNode Node)>(orig.Children.Count);
                var defMap = new Dictionary<string, PlacementNode>(StringComparer.Ordinal);
                var origId = RelOf(orig, key);
                if (origId == null || !legacy.Contains("*" + origId))
                    foreach (var cid in orig.Children)
                    {
                        if (!byId.TryGetValue(cid, out var c)) continue;
                        var id = RelOf(c, key);
                        if (id == null || defMap.ContainsKey(id)) throw new InvalidOperationException($"Ambiguous default member {key}/{id}");
                        if (!legacy.Contains(id)) { defList.Add((id, c)); defMap[id] = c; }
                    }
                var retained = RetainedMembers(liveList, defList);
                foreach (var (id, origChild) in defList)
                {
                    if (retained.Contains(id)) continue;
                    liveMap.TryGetValue(id, out var rep);
                    var master = origChild.Type == "INSTANCE" && rep?.Type == "INSTANCE" && rep.Component != null &&
                        generated.Contains(rep.Component) ? DefOf(rep.Component) : null;
                    var members = master != null ? ReplacementMembers(byId, origChild, master, key, DefOf(origChild.Component)) : null;
                    host.Removals.Add(new PlacementRemoval($"{key}/{id}", rep?.Id, members));
                }
                foreach (var (id, child) in liveList)
                {
                    if (!retained.Contains(id)) { Info.Mounts.Add(child.Id); host.Additions.Add(child.Id); Visit(child); }
                    else
                    {
                        Info.InheritedBy[child.Id] = hostNode.Id;
                        if (child.IsProjectTemplate) Sealed(child);
                        else Compare(hostNode, key, host, legacy, child, defMap[id]);
                    }
                }
            }
        }

        public static PlacementResult ResolvePlacement(PlacementInput input)
        {
            if (input.GeneratedComponents.Count == 0) return new PlacementResult();
            var resolver = new PlacementResolver(input);
            resolver.Run();
            return resolver.Info;
        }
    }
}
