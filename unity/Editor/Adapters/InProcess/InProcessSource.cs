using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using RoundtripCore;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace F2U.InProcess
{
    static class InProcessSource
    {
        internal const string SelfField = "@self";
        internal static double LastParseMs;

        static readonly Dictionary<string, DesignDocument> DocCache =
            new Dictionary<string, DesignDocument>(StringComparer.OrdinalIgnoreCase);

        static readonly HashSet<string> ConstraintParents = new HashSet<string>(StringComparer.Ordinal)
            { "FRAME", "COMPONENT", "COMPONENT_SET", "INSTANCE", "SYMBOL", "SLOT" };

        static readonly HashSet<string> LayoutFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "transform.m02", "transform.m12", "size.x", "size.y",
            "constraints", "horizontalConstraint", "verticalConstraint",
            "anchorMin", "anchorMax", "pivot", "layoutPositioning",
        };

        static readonly HashSet<string> LayoutProps = new HashSet<string>(StringComparer.Ordinal)
        {
            "m_AnchoredPosition", "m_AnchoredPosition.x", "m_AnchoredPosition.y",
            "m_SizeDelta", "m_SizeDelta.x", "m_SizeDelta.y",
            "m_AnchorMin", "m_AnchorMin.x", "m_AnchorMin.y",
            "m_AnchorMax", "m_AnchorMax.x", "m_AnchorMax.y",
            "m_Pivot", "m_Pivot.x", "m_Pivot.y",
        };

        static readonly HashSet<string> DefaultLayoutSlots = new HashSet<string>(StringComparer.Ordinal)
        {
            "transform.m02|m_AnchoredPosition.x", "transform.m12|m_AnchoredPosition.y",
            "size.x|m_SizeDelta.x", "size.y|m_SizeDelta.y",
        };

        static readonly (string Attr, string Field)[] DefaultLayoutProperties =
        {
            ("m_AnchorMin.x", "layout.anchorMin.x"), ("m_AnchorMin.y", "layout.anchorMin.y"),
            ("m_AnchorMax.x", "layout.anchorMax.x"), ("m_AnchorMax.y", "layout.anchorMax.y"),
            ("m_Pivot.x", "layout.pivot.x"), ("m_Pivot.y", "layout.pivot.y"),
            ("m_SizeDelta.x", "layout.sizeDelta.x"), ("m_SizeDelta.y", "layout.sizeDelta.y"),
            ("m_AnchoredPosition.x", "layout.anchoredPosition.x"), ("m_AnchoredPosition.y", "layout.anchoredPosition.y"),
        };

        internal static readonly Dictionary<string, string> DefaultLayoutFieldByAttr =
            DefaultLayoutProperties.ToDictionary(p => p.Attr, p => p.Field, StringComparer.Ordinal);

        internal static void ClearCaches()
        {
            lock (DocCache) DocCache.Clear();
        }

        internal static void Invalidate(IEnumerable<string> paths)
        {
            if (paths == null) return;
            lock (DocCache)
            {
                foreach (var p in paths)
                {
                    if (string.IsNullOrEmpty(p)) continue;
                    var norm = p.Replace('\\', '/');
                    DocCache.Remove(norm);
                    try { DocCache.Remove(Path.GetFullPath(norm).Replace('\\', '/')); } catch { }
                }
            }
        }

        internal static DesignDocument LoadDoc(string path, string workDir, bool refresh)
        {
            var abs = Path.GetFullPath(path).Replace('\\', '/');
            var info = new FileInfo(abs);
            lock (DocCache)
            {
                if (DocCache.TryGetValue(abs, out var cached) &&
                    info.Exists && cached.StampTicks == info.LastWriteTimeUtc.Ticks && cached.FileSize == info.Length)
                    return cached;
            }
            var sw = Stopwatch.StartNew();
            var doc = DesignDocument.Load(abs, workDir);
            LastParseMs = sw.Elapsed.TotalMilliseconds;
            lock (DocCache) DocCache[abs] = doc;
            return doc;
        }

        internal static DesignEntry DefOf(DesignDocument doc, string token) => doc.FindMaster(token);

        internal static List<DesignEntry> ComponentSubtree(DesignDocument doc, string componentRoot)
        {
            var root = doc.FindMaster(componentRoot, preferInternal: true)
                ?? throw new InvalidOperationException("Missing component definition: " + componentRoot);
            var list = new List<DesignEntry>();
            void Walk(DesignEntry e) { list.Add(e); foreach (var c in e.Children) Walk(c); }
            Walk(root);
            return list;
        }

        internal static Dictionary<string, DesignEntry> IndexMasters(
            DesignDocument doc, bool preferInternal, ICollection<string> filter = null, HashSet<string> defIds = null)
        {
            var masters = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
            foreach (var e in doc.All)
            {
                if (!DesignDocument.IsMasterType(e.Type)) continue;
                defIds?.Add(e.Id);
                if (e.Component == null || (filter != null && !filter.Contains(e.Component))) continue;
                if (!masters.TryGetValue(e.Component, out var prev) ||
                    (preferInternal ? (e.Internal && !prev.Internal) : (!e.Internal && prev.Internal)))
                    masters[e.Component] = e;
            }
            return masters;
        }

        static bool IsProjectTemplate(DesignEntry e, RuleCtx rCtx) =>
            e.Names.Any(n => n.At == "component" && n.Key == n.Token && !rCtx.GeneratedComponents.Contains(n.Key) &&
                rCtx.ByKey.TryGetValue(n.Key, out var rows) && rows.Any(r => InProcessSession.WholeRow(r) && r.Target.Family == "unity"));

        static string PropRefKey(IReadOnlyDictionary<string, string> refs) =>
            refs == null || refs.Count == 0 ? null :
            Json.Write(refs.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (object)new List<object> { kv.Key, kv.Value }).ToList());

        internal static PlacementInput ToPlacementInput(DesignDocument doc, RuleCtx rCtx, PlanInput input, List<DesignEntry> entries)
        {
            var masters = IndexMasters(doc, preferInternal: false);
            var defs = masters.ToDictionary(kv => kv.Key, kv => kv.Value.Id, StringComparer.Ordinal);
            var nodes = new List<PlacementNode>(doc.All.Count);
            foreach (var e in doc.All)
            {
                var names = e.Names.Select(n => (n, rel: DesignDocument.RelOf(n)))
                    .Where(x => x.n.Token != null && x.rel != null)
                    .Select(x => new PlacementName(x.n.Token, x.n.Key, x.rel)).ToList();
                var children = e.Children.Count == 0 ? (IReadOnlyList<string>)Array.Empty<string>() : e.Children.Select(c => c.Id).ToList();
                nodes.Add(new PlacementNode(
                    e.Id, e.Parent?.Id, e.Type, e.Component, e.Role, PropRefKey(doc.ReadCompPropRefs(e)),
                    e.HasChildrenKey, e.Type == "SLOT", doc.ReadSlotContentId(e) != null, IsProjectTemplate(e, rCtx),
                    names, children));
            }
            var roots = entries.Where(e => e.Parent == null).Select(e => e.Id).ToList();
            var legacy = input.PrefabSlots.Count == 0 ? null :
                input.PrefabSlots.ToDictionary(kv => kv.Key, kv => (IReadOnlyCollection<string>)kv.Value, StringComparer.Ordinal);
            return new PlacementInput(nodes, roots, defs, rCtx.GeneratedComponents, legacy);
        }

        static bool IsWholeBound(RuleRow r, int recordTable) =>
            InProcessSession.WholeRow(r) && r.Table != recordTable && r.Target.Family == "unity";

        internal static (DependencyInput Input, Dictionary<string, DesignEntry> Masters) ToDependencyInput(
            DesignDocument doc, RuleCtx rCtx, IEnumerable<DesignEntry> roots,
            IEnumerable<string> explicitComponents, HashSet<string> expanded, bool privateDefinitions)
        {
            var defIds = new HashSet<string>(StringComparer.Ordinal);
            var masters = IndexMasters(doc, preferInternal: true, defIds: defIds);
            var masterIds = masters.ToDictionary(kv => kv.Key, kv => kv.Value.Id, StringComparer.Ordinal);
            var generated = rCtx.GeneratedComponents;
            var boundKeys = new HashSet<string>(
                rCtx.ByKey.Where(kv => kv.Value.Any(r => IsWholeBound(r, rCtx.RecordTable))).Select(kv => kv.Key),
                StringComparer.Ordinal);
            var nodes = new List<DependencyNode>(doc.All.Count);
            foreach (var e in doc.All)
            {
                var rows = e.Names
                    .Where(n => n.At != "type" && !(n.Key != n.Token && n.Token != null && generated.Contains(n.Token)))
                    .SelectMany(n => rCtx.ByKey.TryGetValue(n.Key, out var rs) ? rs : Enumerable.Empty<RuleRow>())
                    .Where(InProcessSession.WholeRow).ToList();
                var children = e.Children.Count == 0 ? (IReadOnlyList<string>)Array.Empty<string>() : e.Children.Select(c => c.Id).ToList();
                nodes.Add(new DependencyNode(
                    e.Id, e.Type == "INSTANCE", e.Component, e.ComponentId, e.Internal,
                    rows.Any(r => r.Target.IsNone),
                    rows.Any(r => r.Table != rCtx.RecordTable && r.Target.Family == "unity"),
                    e.Names.Any(n => expanded.Contains(n.Key)) || rows.Any(r => r.Target.IsPass),
                    doc.ReadSlotContentId(e) != null, children));
            }
            var depInput = new DependencyInput(
                nodes, roots.Select(r => r.Id).ToList(), masterIds, defIds, generated, expanded, boundKeys,
                explicitComponents?.Where(k => !string.IsNullOrEmpty(k)).ToList(), privateDefinitions);
            return (depInput, masters);
        }

        internal static Dictionary<string, DependencyNode> ToMasterNodes(DesignDocument doc, IEnumerable<DesignEntry> roots)
        {
            var nodes = new Dictionary<string, DependencyNode>(StringComparer.Ordinal);
            void Walk(DesignEntry e)
            {
                if (nodes.ContainsKey(e.Id)) return;
                var children = e.Children.Count == 0 ? (IReadOnlyList<string>)Array.Empty<string>() : e.Children.Select(c => c.Id).ToList();
                nodes[e.Id] = new DependencyNode(e.Id, e.Type == "INSTANCE", e.Component, e.ComponentId, e.Internal, false, false, false, false, children);
                foreach (var c in e.Children) Walk(c);
            }
            foreach (var r in roots) Walk(r);
            return nodes;
        }

        internal static bool IsPlacedMaster(DesignEntry e) =>
            !e.Internal && DesignDocument.IsMasterType(e.Type) &&
            e.Parent != null && e.Parent.Type != "CANVAS" && e.Parent.Type != "COMPONENT_SET";

        internal static DesignEntry EnclosingPlacedMaster(DesignEntry e)
        {
            for (var x = e; x != null; x = x.Parent) if (IsPlacedMaster(x)) return x;
            return null;
        }

        static bool IsBuiltinLayoutRow(RuleRow row, string nodeType) =>
            row.Key == nodeType && row.Target.Family == "type" && InProcessSession.TargetText(row) == "type:224" &&
            DefaultLayoutSlots.Contains(row.Field + "|" + row.Property);

        static bool AllowsLayout(DesignEntry e, RuleCtx rCtx, bool complete)
        {
            foreach (var name in e.Names)
            {
                if (!rCtx.ByKey.TryGetValue(name.Key, out var rows)) continue;
                foreach (var r in rows)
                {
                    if (r.Table == rCtx.RecordTable || InProcessSession.WholeRow(r)) continue;
                    if ((LayoutFields.Contains(r.Field) || LayoutProps.Contains(r.Property)) && !IsBuiltinLayoutRow(r, e.Type))
                        return false;
                    if (!complete && !(r.Key == e.Type && r.Target.Family == "type")) return false;
                }
            }
            return true;
        }

        static bool InheritedLayoutFact(DesignDocument doc, DesignEntry e, DesignEntry baseEntry)
        {
            if (baseEntry == null) return false;
            foreach (var path in LayoutFields)
            {
                if (!DesignDocument.TryReadField(doc, e, path, out _, out var syn)) continue;
                var origin = DesignDocument.OriginOf(doc, e, baseEntry, null, path, syn);
                if (origin == "inherited" || origin == "synthetic") return true;
            }
            return false;
        }

        static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        static bool Channel(double v) => Finite(v) && v >= 0d && v <= 1d;

        static bool TryAsPoint(object raw, out double x, out double y)
        {
            x = y = 0d;
            if (raw is List<object> arr && arr.Count == 2 && arr[0] is double ax && arr[1] is double ay && Finite(ax) && Finite(ay))
            { x = ax; y = ay; return true; }
            if (raw is Map m && m.TryGetValue("x", out var ox) && m.TryGetValue("y", out var oy) && ox is double mx && oy is double my && Finite(mx) && Finite(my))
            { x = mx; y = my; return true; }
            return false;
        }

        static bool TryConstraintAxis(string mode, double offset, double extent, double span, bool vertical, out double lo, out double hi)
        {
            lo = hi = 0d;
            switch (mode)
            {
                case "MIN": lo = hi = vertical ? 1d : 0d; return true;
                case "MAX": lo = hi = vertical ? 0d : 1d; return true;
                case "CENTER": lo = hi = 0.5d; return true;
                case "STRETCH": lo = 0d; hi = 1d; return true;
                case "SCALE":
                    if (span <= 0d) return false;
                    var a = offset / span; var b = (offset + extent) / span;
                    lo = vertical ? 1d - b : a; hi = vertical ? 1d - a : b;
                    return true;
                default: return false;
            }
        }

        static bool TryPairedConstraintLayout(DesignDocument doc, DesignEntry child, DesignEntry parent, out double[] values)
        {
            values = null;
            if (child == null || parent == null || !parent.HasSize || !child.HasSize) return false;
            if (!doc.ReadTransform(child, out _, out _, out var m02, out _, out _, out var m12) || !Finite(m02) || !Finite(m12))
                return false;
            var parentLayout = doc.TryGetPropSlice(parent, "layoutMode", out var pls) ? doc.ParseSlice(pls) as string : null;
            var childPos = doc.TryGetPropSlice(child, "layoutPositioning", out var cps) ? doc.ParseSlice(cps) as string : null;
            if (!string.IsNullOrEmpty(parentLayout) && parentLayout != "NONE" && childPos != "ABSOLUTE") return false;
            if (doc.TryGetPropSlice(child, "anchorKnown", out var aks) && doc.ParseSlice(aks) is false) return false;

            double loX, loY, hiX, hiY;
            var hasMin = doc.TryGetPropSlice(child, "anchorMin", out var amins);
            var hasMax = doc.TryGetPropSlice(child, "anchorMax", out var amaxs);
            if (hasMin || hasMax)
            {
                if (!hasMin || !hasMax || !TryAsPoint(doc.ParseSlice(amins), out loX, out loY) || !TryAsPoint(doc.ParseSlice(amaxs), out hiX, out hiY))
                    return false;
            }
            else
            {
                if (!ConstraintParents.Contains(parent.Type)) return false;
                if (doc.TryGetPropSlice(child, "constraintsKnown", out var cks) && doc.ParseSlice(cks) is false) return false;
                var constraints = doc.TryGetPropSlice(child, "constraints", out var cs) ? doc.ParseSlice(cs) as Map : null;
                var hMode = DesignDocument.StrAt(constraints, "horizontal")
                    ?? (doc.TryGetPropSlice(child, "horizontalConstraint", out var hcs) ? doc.ParseSlice(hcs) as string : null);
                var vMode = DesignDocument.StrAt(constraints, "vertical")
                    ?? (doc.TryGetPropSlice(child, "verticalConstraint", out var vcs) ? doc.ParseSlice(vcs) as string : null);
                if (!TryConstraintAxis(hMode, m02, child.SizeX, parent.SizeX, false, out loX, out hiX) ||
                    !TryConstraintAxis(vMode, m12, child.SizeY, parent.SizeY, true, out loY, out hiY))
                    return false;
            }
            if (!Channel(loX) || !Channel(loY) || !Channel(hiX) || !Channel(hiY) || loX > hiX || loY > hiY) return false;

            double pivX = 0d, pivY = 1d;
            if (doc.TryGetPropSlice(child, "pivot", out var pvs) && doc.ParseSlice(pvs) is object pv &&
                (!TryAsPoint(pv, out pivX, out pivY) || !Channel(pivX) || !Channel(pivY)))
                return false;
            var w = parent.SizeX; var h = parent.SizeY;
            var dx = child.SizeX - (hiX - loX) * w; var dy = child.SizeY - (hiY - loY) * h;
            var apx = m02 - loX * w + pivX * dx; var apy = (1d - hiY) * h - m12 - (1d - pivY) * dy;
            var q = new[] { loX, loY, hiX, hiY, pivX, pivY, Round4(dx), Round4(dy), Round4(apx), Round4(apy) };
            for (var i = 0; i < q.Length; i++) { if (!Finite(q[i])) return false; if (q[i] == 0d) q[i] = 0d; }
            values = q;
            return true;
        }

        static double Round4(double d) => Math.Round(d * 10000d) / 10000d;
        static (string, string, string) SlotKey(SlotTarget t) => (t.Node, t.Seed, t.Part);

        internal static IReadOnlyList<SlotCandidate> DefaultLayouts(
            DesignDocument doc, PlanState state, TopologyResult topo, RuleCtx rCtx,
            Dictionary<(string Source, string Field), string[]> syntheticDecls,
            out List<SlotPut> layoutPuts, out List<CoreValue> layoutFaults)
        {
            layoutPuts = new List<SlotPut>();
            layoutFaults = new List<CoreValue>();
            var pairs = topo.Pairs.ToDictionary(p => p.ArrayValue[0].StringValue, p => p.ArrayValue[1].StringValue, StringComparer.Ordinal);
            var absorbed = new HashSet<string>(topo.Absorbed, StringComparer.Ordinal);
            var claimed = new HashSet<(string Target, string Prop)>(state.TargetGraph.Claims);
            bool Locked(string id) => DefaultLayoutProperties.Any(p => claimed.Contains((id, p.Attr)));

            var bySource = new Dictionary<string, List<SlotCandidate>>(StringComparer.Ordinal);
            foreach (var c in topo.Candidates)
            {
                if (!LayoutProps.Contains(c.Attr) || c.Origins.Count == 0) continue;
                var src = c.Origins[0].Source;
                if (!bySource.TryGetValue(src, out var list)) bySource[src] = list = new List<SlotCandidate>();
                list.Add(c);
            }

            var proposals = new List<SlotCandidate>();
            var allowed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kv in pairs)
            {
                var sid = kv.Key; var nodeId = kv.Value;
                if (!state.EntryById.TryGetValue(sid, out var e) || e.Parent == null || absorbed.Contains(sid)) continue;
                state.BaseEntryById.TryGetValue(sid, out var baseEntry);
                if (InheritedLayoutFact(doc, e, baseEntry)) continue;
                if (!pairs.TryGetValue(e.Parent.Names[0].Key, out var parentNodeId)) continue;
                if (!state.TargetGraph.Nodes.TryGetValue(nodeId, out var node) || node.Parent != parentNodeId) continue;
                if (node.Parts == null || !node.Parts.TryGetValue("type:224", out var rectGid) || string.IsNullOrEmpty(rectGid)) continue;
                if (Locked(rectGid) || Locked(nodeId)) continue;

                var target = SlotTarget.ForNode(rectGid);
                var tKey = SlotKey(target);
                var slots = new HashSet<string>(StringComparer.Ordinal);
                if (bySource.TryGetValue(sid, out var sc))
                    foreach (var c in sc)
                        if (!c.Intent.IsUnset && SlotKey(c.Target) == tKey) slots.Add(c.Origins[0].Field + "|" + c.Attr);
                var complete = DefaultLayoutSlots.IsSubsetOf(slots);
                if ((!complete && !string.IsNullOrEmpty(node.From)) || !AllowsLayout(e, rCtx, complete)) continue;
                if (!TryPairedConstraintLayout(doc, e, e.Parent, out var rectVals)) continue;
                allowed.Add(sid);
                proposals.Add(new SlotCandidate(
                    target, "layout", new SlotRank(0, 0),
                    SlotIntent.Set(CoreValue.FromArray(rectVals.Select(CoreValue.FromNumber))),
                    new[] { new SlotOrigin(sid, "layout") }));
            }
            if (proposals.Count == 0) return topo.Candidates;

            var veto = new HashSet<(string, string, string)>();
            foreach (var kv in bySource)
                foreach (var c in kv.Value)
                    if (!allowed.Contains(kv.Key) || c.Intent.IsUnset || !DefaultLayoutSlots.Contains(c.Origins[0].Field + "|" + c.Attr))
                        veto.Add(SlotKey(c.Target));

            var active = proposals.Where(p => !veto.Contains(SlotKey(p.Target))).ToList();
            if (active.Count == 0) return topo.Candidates;
            var replaced = new HashSet<(string, string, string)>(active.Select(p => SlotKey(p.Target)));
            var filtered = topo.Candidates.Where(c => !LayoutProps.Contains(c.Attr) || !replaced.Contains(SlotKey(c.Target))).ToList();
            var arb = Slots.ArbitrateSlots(active);
            layoutFaults.AddRange(arb.Faults);
            foreach (var put in arb.Puts)
            {
                var arr = put.Value.ArrayValue;
                for (var i = 0; i < DefaultLayoutProperties.Length; i++)
                {
                    var (attr, field) = DefaultLayoutProperties[i];
                    var origins = put.By.Select(o => new SlotOrigin(o.Source, field)).ToList();
                    foreach (var o in origins) syntheticDecls[(o.Source, field)] = new[] { o.Source, field, "type:224", attr };
                    layoutPuts.Add(new SlotPut(put.Target, attr, arr[i], origins));
                }
            }
            return filtered;
        }

        internal static object EvaluateValue(DesignEntry entry, string field, Dictionary<string, string> refPairs, PlanState state)
        {
            if (field == SelfField)
                return state.Pairs.TryGetValue(entry.Names[0].Key, out var pr) ? new Map { ["$ref"] = pr.Unity } : null;
            if (field.StartsWith("=", StringComparison.Ordinal))
                return CanonicalJson.TryParseScalar(field, out var cv) ? Json.FromCore(cv) : null;
            if (!DesignDocument.TryReadField(state.Doc, entry, field, out var raw)) return null;
            switch (DesignDocument.KindOf(field))
            {
                case "ref.component":
                    return entry.Component != null && refPairs.TryGetValue("asset:" + entry.Component, out var cg) ? RefObj(cg) : null;
                case "font.name":
                    if (raw is Map fm && LookupAssetRef(entry, $"font:{DesignDocument.StrAt(fm, "family") ?? ""}/{DesignDocument.StrAt(fm, "style") ?? ""}", refPairs) is string fg)
                        return RefObj(fg);
                    return null;
                case "paints":
                    if (raw is List<object> ps)
                        return new Map
                        {
                            ["layers"] = ps.Select(p =>
                            {
                                var pm = p as Map;
                                var hash = DesignDocument.PaintImageHash(p);
                                if (DesignDocument.StrAt(pm, "type") != "IMAGE" || hash == null) return p;
                                var copy = new Map(pm, StringComparer.Ordinal);
                                copy["sprite"] = LookupAssetRef(entry, "image:" + hash, refPairs) is string imgRef ? RefObj(imgRef) : null;
                                return copy;
                            }).ToList()
                        };
                    return new Map { ["layers"] = new List<object>() };
                case "rotation":
                    state.Doc.ReadTransform(entry, out var m00, out var m01, out _, out var m10, out var m11, out _);
                    return new Map { ["m00"] = m00, ["m01"] = m01, ["m10"] = m10, ["m11"] = m11 };
                case "string": return raw?.ToString() ?? "";
                case "text.figma": return new Map { ["characters"] = raw?.ToString() ?? "", ["runs"] = BuildRuns(state.Doc, entry) };
                default: return raw;
            }
        }

        static List<object> BuildRuns(DesignDocument doc, DesignEntry entry)
        {
            var td = doc.TryGetPropSlice(entry, "textData", out var sl) ? doc.ParseSlice(sl) as Map : null;
            var ids = td != null && td.TryGetValue("characterStyleIDs", out var idsObj) ? idsObj as List<object> : null;
            var table = DesignDocument.ObjAt(td, "styleOverrideTable");
            if (ids == null || ids.Count == 0 || table == null) return new List<object>();
            var runs = new List<object>();
            for (var i = 0; i < ids.Count; i++)
            {
                var idKey = ids[i]?.ToString() ?? "0";
                if (runs.Count > 0 && ((Map)runs[runs.Count - 1])["id"].ToString() == idKey)
                    ((Map)runs[runs.Count - 1])["end"] = (double)(i + 1);
                else
                {
                    table.TryGetValue(idKey, out var styleObj);
                    runs.Add(new Map { ["start"] = (double)i, ["end"] = (double)(i + 1), ["id"] = ids[i], ["style"] = styleObj });
                }
            }
            return runs;
        }

        static string LookupAssetRef(DesignEntry entry, string key, Dictionary<string, string> refPairs) =>
            refPairs.TryGetValue($"ref:{entry.Address}/{key}", out var lr) ? lr : refPairs.TryGetValue(key, out var gr) ? gr : null;

        static Map RefObj(string gid) =>
            UnityTargetGraph.TryParseGid(gid, out var type, out var guid, out var objId, out var prefabId) && type != 2
                ? new Map { ["$ref"] = Gids.FileId(objId, prefabId).ToString(), ["guid"] = guid, ["type"] = "1" } : null;

        internal static object Quantize(object v)
        {
            switch (v)
            {
                case double d when Finite(d): var q = Round4(d); return q == 0d ? 0d : q;
                case List<object> list: return list.Select(Quantize).ToList();
                case Map map:
                    var outMap = new Map(map.Count, StringComparer.Ordinal);
                    foreach (var kv in map) outMap[kv.Key] = Quantize(kv.Value);
                    return outMap;
                default: return v;
            }
        }

        internal static IEnumerable<DesignEntry> ReverseZ(IEnumerable<DesignEntry> entries)
        {
            var visible = new HashSet<DesignEntry>(entries);
            var ordered = new List<DesignEntry>();
            void Visit(DesignEntry n)
            {
                ordered.Add(n);
                for (var i = n.Children.Count - 1; i >= 0; i--)
                    if (visible.Contains(n.Children[i])) Visit(n.Children[i]);
            }
            foreach (var n in entries.Reverse())
                if (n.Parent == null || !visible.Contains(n.Parent)) Visit(n);
            return ordered;
        }

        internal static List<DesignLinkNode> CollectDesignLinks(DesignDocument doc, IReadOnlyDictionary<string, string> pairMap)
        {
            var hasAny = false;
            var entries = doc.All.Where(e => !e.Internal).ToList();
            var nodes = new List<DesignLinkNode>(entries.Count);
            foreach (var e in entries)
            {
                var sid = e.Names[0].Key;
                var links = doc.ReadUiLinks(e);
                if (links != null && links.Count > 0) hasAny = true;
                pairMap.TryGetValue(sid, out var unity);
                nodes.Add(new DesignLinkNode { id = sid, parent = e.Parent?.Names[0].Key, role = e.Role, unity = unity, uiLinks = links });
            }
            return hasAny ? nodes : new List<DesignLinkNode>();
        }
    }
}
