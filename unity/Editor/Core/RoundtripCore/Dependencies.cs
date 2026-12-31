#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoundtripCore
{
    public sealed class DependencyNode
    {
        public string Id { get; }
        public bool IsInstance { get; }
        public string? Component { get; }
        public string? ComponentId { get; }
        public bool Internal { get; }
        public bool Excluded { get; }
        public bool Bound { get; }
        public bool Inline { get; }
        public bool IsSlotContainer { get; }
        public IReadOnlyList<string> Children { get; }

        public DependencyNode(
            string id, bool isInstance, string? component, string? componentId,
            bool isInternal, bool excluded, bool bound, bool inline, bool isSlotContainer,
            IReadOnlyList<string> children)
        {
            Id = id; IsInstance = isInstance; Component = component; ComponentId = componentId;
            Internal = isInternal; Excluded = excluded; Bound = bound; Inline = inline;
            IsSlotContainer = isSlotContainer; Children = children;
        }
    }

    public sealed class DependencyInput
    {
        public IReadOnlyList<DependencyNode> Nodes { get; }
        public IReadOnlyList<string> RootIds { get; }
        public IReadOnlyDictionary<string, string> Masters { get; }
        public IReadOnlyCollection<string> MasterDefIds { get; }
        public IReadOnlyCollection<string> GeneratedComponents { get; }
        public IReadOnlyCollection<string> ExpandedKeys { get; }
        public IReadOnlyCollection<string> BoundKeys { get; }
        public IReadOnlyList<string> ExplicitComponents { get; }
        public bool AllowInternalRoots { get; }

        public DependencyInput(
            IReadOnlyList<DependencyNode> nodes, IReadOnlyList<string> rootIds,
            IReadOnlyDictionary<string, string> masters, IReadOnlyCollection<string> masterDefIds,
            IReadOnlyCollection<string> generatedComponents, IReadOnlyCollection<string> expandedKeys,
            IReadOnlyCollection<string> boundKeys, IReadOnlyList<string>? explicitComponents = null,
            bool allowInternalRoots = false)
        {
            Nodes = nodes; RootIds = rootIds; Masters = masters; MasterDefIds = masterDefIds;
            GeneratedComponents = generatedComponents; ExpandedKeys = expandedKeys; BoundKeys = boundKeys;
            ExplicitComponents = explicitComponents ?? Array.Empty<string>(); AllowInternalRoots = allowInternalRoots;
        }
    }

    public sealed class DependencyResult
    {
        public IReadOnlyList<string> Ordered { get; }
        public IReadOnlyList<string> Warnings { get; }
        public DependencyResult(IReadOnlyList<string> ordered, IReadOnlyList<string> warnings)
        { Ordered = ordered; Warnings = warnings; }
    }

    public static class Dependencies
    {
        public static DependencyResult OrderComponents(DependencyInput input)
        {
            var r = new OrderResolver(input);
            foreach (var ck in input.ExplicitComponents)
                if (!string.IsNullOrEmpty(ck)) r.RequireComponent(ck, isExplicit: true);
            foreach (var rid in input.RootIds)
            {
                if (!r.ById.TryGetValue(rid, out var node)) continue;
                if (!input.AllowInternalRoots && node.Internal) throw new InvalidOperationException($"node {node.Id} is internal to its document");
                r.Visit(node);
            }
            return new DependencyResult(r.Ordered, r.Warnings.ToList());
        }

        sealed class OrderResolver
        {
            readonly DependencyInput input;
            internal readonly Dictionary<string, DependencyNode> ById;
            readonly HashSet<string> generated, expanded, boundKeys, defIds;
            readonly HashSet<string> done = new HashSet<string>(StringComparer.Ordinal);
            readonly List<string> visiting = new List<string>();
            readonly HashSet<string> cyclic = new HashSet<string>(StringComparer.Ordinal);
            readonly Dictionary<string, DependencyNode> seen = new Dictionary<string, DependencyNode>(StringComparer.Ordinal);
            internal readonly List<string> Ordered = new List<string>();
            internal readonly HashSet<string> Warnings = new HashSet<string>(StringComparer.Ordinal);

            internal OrderResolver(DependencyInput input)
            {
                this.input = input;
                ById = new Dictionary<string, DependencyNode>(input.Nodes.Count, StringComparer.Ordinal);
                foreach (var n in input.Nodes) ById[n.Id] = n;
                generated = input.GeneratedComponents is HashSet<string> gs ? gs : new HashSet<string>(input.GeneratedComponents, StringComparer.Ordinal);
                expanded = input.ExpandedKeys is HashSet<string> es ? es : new HashSet<string>(input.ExpandedKeys, StringComparer.Ordinal);
                boundKeys = input.BoundKeys is HashSet<string> bs ? bs : new HashSet<string>(input.BoundKeys, StringComparer.Ordinal);
                defIds = input.MasterDefIds is HashSet<string> ds ? ds : new HashSet<string>(input.MasterDefIds, StringComparer.Ordinal);
            }

            void VisitSlots(DependencyNode e)
            {
                foreach (var cid in e.Children)
                {
                    if (!ById.TryGetValue(cid, out var c)) continue;
                    if (e.IsSlotContainer) Visit(c);
                    else VisitSlots(c);
                }
            }

            internal void RequireComponent(string key, bool isExplicit = false)
            {
                if (done.Contains(key) || expanded.Contains(key) || generated.Contains(key) || boundKeys.Contains(key)) return;
                var loop = visiting.IndexOf(key);
                if (loop >= 0)
                {
                    for (var i = loop; i < visiting.Count; i++) cyclic.Add(visiting[i]);
                    Warnings.Add("Recursive component dependency: " + string.Join(" -> ", visiting.Skip(loop).Append(key)));
                    return;
                }
                if (!input.Masters.TryGetValue(key, out var mid) || !ById.TryGetValue(mid, out var m))
                {
                    if (isExplicit) throw new InvalidOperationException("Missing component definition: " + key);
                    Warnings.Add("Missing component definition: " + key);
                    return;
                }
                if (m.Bound || m.Inline || m.Excluded) return;
                visiting.Add(key);
                foreach (var cid in m.Children)
                    if (ById.TryGetValue(cid, out var c)) Visit(c);
                visiting.RemoveAt(visiting.Count - 1);
                done.Add(key);
                if (!cyclic.Contains(key)) Ordered.Add(key);
            }

            internal void Visit(DependencyNode e)
            {
                if (seen.TryGetValue(e.Id, out var prior) && prior != e) throw new InvalidOperationException($"Ambiguous source member: {e.Id}");
                seen[e.Id] = e;
                if (e.Excluded) return;
                if (e.Bound && (e.Component == null || !generated.Contains(e.Component)))
                {
                    if (e.IsInstance) VisitSlots(e);
                    return;
                }
                if (e.IsInstance && !e.Inline)
                {
                    if (!string.IsNullOrEmpty(e.Component) && !e.Component!.StartsWith("~", StringComparison.Ordinal))
                        RequireComponent(e.Component);
                    else if (!string.IsNullOrEmpty(e.ComponentId) && !defIds.Contains(e.ComponentId!))
                        throw new InvalidOperationException($"Missing component definition: {e.ComponentId} at {e.Id}");
                }
                foreach (var cid in e.Children)
                    if (ById.TryGetValue(cid, out var c)) Visit(c);
            }
        }

        public static IReadOnlyList<string> OrderMasters(
            IEnumerable<string> keys, IReadOnlyDictionary<string, string> masters,
            IReadOnlyDictionary<string, DependencyNode> nodes)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var ordered = new List<string>();
            void Visit(string key)
            {
                if (!seen.Add(key) || !masters.TryGetValue(key, out var mid) || !nodes.TryGetValue(mid, out var master)) return;
                void Nested(DependencyNode e)
                {
                    if (e.IsInstance && e.Component != null) Visit(e.Component);
                    foreach (var cid in e.Children)
                        if (nodes.TryGetValue(cid, out var c)) Nested(c);
                }
                Nested(master);
                ordered.Add(key);
            }
            foreach (var k in keys) Visit(k);
            return ordered;
        }
    }
}
