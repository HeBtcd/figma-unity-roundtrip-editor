using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RoundtripCore;
using Map = System.Collections.Generic.Dictionary<string, object>;
using Object = UnityEngine.Object;

namespace F2U.InProcess
{
    sealed class PlanInput
    {
        public List<string> Docs = new List<string>();
        public List<IReadOnlyList<string[]>> Tables = new List<IReadOnlyList<string[]>>();
        public List<string[]> Records = new List<string[]>();
        public HashSet<string> GeneratedComponents = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> Made = new HashSet<string>(StringComparer.Ordinal);
        public List<(string Source, string Target, string Property)> WrittenOverrides = new List<(string, string, string)>();
        public List<string> DetachedNodes = new List<string>();
        public List<string> ExpandedKeys = new List<string>();
        public Dictionary<string, List<string>> PrefabSlots = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        public List<string> AdditiveTypes;
        public string ComponentRoot, RefreshMaster;
        public bool PlanMaster;
        public List<string> ComponentSlots;
        public IReadOnlyList<(string Script, string Field, string[] Paths)> CompanionWrites = Array.Empty<(string, string, string[])>();

        public PlanInput CloneFor(bool stripRecords = false)
        {
            var copy = (PlanInput)MemberwiseClone();
            copy.Tables = new List<IReadOnlyList<string[]>>(Tables);
            copy.Records = stripRecords ? new List<string[]>() : new List<string[]>(Records);
            copy.GeneratedComponents = new HashSet<string>(GeneratedComponents, StringComparer.Ordinal);
            copy.Made = stripRecords ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(Made, StringComparer.Ordinal);
            copy.WrittenOverrides = new List<(string, string, string)>(WrittenOverrides);
            copy.DetachedNodes = new List<string>(DetachedNodes);
            copy.ExpandedKeys = new List<string>(ExpandedKeys);
            return copy;
        }
    }

    sealed class ComponentPlanItem { public string key, setKey; public List<object> fields = new List<object>(); }
    sealed class ComponentPlanResult { public bool ok; public string error; public List<ComponentPlanItem> components = new List<ComponentPlanItem>(); public List<string> warnings = new List<string>(); }

    sealed class StructurePlanResult
    {
        public bool ok; public string error;
        public List<StructurePlan> structures = new List<StructurePlan>();
        public List<MasterPlanEntry> masters = new List<MasterPlanEntry>();
        public List<ComponentPlanItem> components = new List<ComponentPlanItem>();
        public List<DesignLinkNode> designNodes = new List<DesignLinkNode>();
    }

    sealed class SyncPlanResult
    {
        public bool ok; public string error;
        public List<TargetOp> ops = new List<TargetOp>();
        public List<MemberLink> members = new List<MemberLink>();
        public List<DesignLinkNode> designNodes = new List<DesignLinkNode>();
        public Dictionary<string, Map> facts = new Dictionary<string, Map>(StringComparer.Ordinal);
        public List<SuppressedEntry> suppressed = new List<SuppressedEntry>();
        public List<FaultEntry> faults = new List<FaultEntry>();
        public List<WrittenOverride> writtenAdd = new List<WrittenOverride>();
        public List<WrittenOverride> writtenRemove = new List<WrittenOverride>();
        public Dictionary<(string Target, string Prop), List<(string Source, string Field)>> shared =
            new Dictionary<(string, string), List<(string, string)>>();
        public Dictionary<string, Object> resolved = new Dictionary<string, Object>(StringComparer.Ordinal);
    }

    sealed class RuleCtx
    {
        public List<RuleRow> Rows = new List<RuleRow>();
        public Dictionary<string, List<RuleRow>> ByKey = new Dictionary<string, List<RuleRow>>(StringComparer.Ordinal);
        public Dictionary<string, RuleRow> DeclSource = new Dictionary<string, RuleRow>(StringComparer.Ordinal);
        public Dictionary<string, (int Table, HashSet<string> Types, HashSet<string> Omitted)> Defaults =
            new Dictionary<string, (int, HashSet<string>, HashSet<string>)>(StringComparer.Ordinal);
        public List<FaultEntry> Faults = new List<FaultEntry>();
        public HashSet<string> GeneratedComponents = new HashSet<string>(StringComparer.Ordinal);
        public int RecordTable;
    }

    sealed class PlanState
    {
        public DesignDocument Doc;
        public RuleCtx Rules;
        public UnityTargetGraph TargetGraph;
        public PlacementResult Placement;
        public List<SourceNodeInput> SourceNodes = new List<SourceNodeInput>();
        public Dictionary<string, DesignEntry> EntryById = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
        public Dictionary<string, DesignEntry> MasterEntries = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
        public Dictionary<string, SourceNodeInput> NodeById = new Dictionary<string, SourceNodeInput>(StringComparer.Ordinal);
        public Dictionary<string, string> SpecOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        public ReconcileResult Result;
        public Dictionary<string, (string Unity, string Via)> Pairs = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        public List<TargetOp> Ops = new List<TargetOp>();
        public List<TargetOp> Replaces = new List<TargetOp>();
        public List<MemberLink> Members = new List<MemberLink>();
        public Dictionary<string, Map> Facts = new Dictionary<string, Map>(StringComparer.Ordinal);
        public List<SuppressedEntry> Suppressed = new List<SuppressedEntry>();
        public List<FaultEntry> Faults = new List<FaultEntry>();
        public List<WrittenOverride> WrittenAdd = new List<WrittenOverride>();
        public List<WrittenOverride> WrittenRemove = new List<WrittenOverride>();
        public Dictionary<(string Target, string Prop), List<(string Source, string Field)>> Shared =
            new Dictionary<(string, string), List<(string, string)>>();
        public HashSet<string> ComponentKeys = new HashSet<string>(StringComparer.Ordinal);
        public Dictionary<string, DesignEntry> BaseEntryById = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
        public HashSet<string> Absorbed = new HashSet<string>(StringComparer.Ordinal);
        public Dictionary<string, string> Excluded = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> Passed = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    sealed class AnchorBuild
    {
        public readonly string Id; public string Parent, From; public List<SourceName> Names;
        public AnchorBuild(string id) { Id = id; }
    }

    static class InProcessSession
    {
        static (int Version, string DocPath, long Stamp, long Size, PlanState State)? InspectCache;
        static (int Version, string DocPath, long Stamp, long Size, bool IncludeInternal, List<TreeNode> Nodes, List<object> Conflicts)? TreeCache;

        internal static double LastTreeMs, LastFieldsMs, LastSyncMs;

        internal static readonly Dictionary<string, Func<string, bool>> Families =
            new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal)
            {
                ["unity"] = a => a.StartsWith("GlobalObjectId_V1-", StringComparison.Ordinal),
                ["type"] = a => TypeAddrPure.TryParse("type:" + a, out _, out _, out _, out _)
            };

        internal static string TargetText(RuleRow r) => r.Target.Family == "type" ? "type:" + r.Target.Address : r.Target.Address;
        internal static bool WholeRow(RuleRow r) => r.Field.Length == 0 && r.Property.Length == 0;
        internal static bool WholeRow(string[] r) => r != null && r.Length == 4 && string.IsNullOrEmpty(r[1]) && string.IsNullOrEmpty(r[3]);
        internal static string CoreStr(CoreValue v, string k) => v?.Get(k) is CoreValue c && c.Kind == CoreValueKind.String ? c.StringValue : null;
        internal static bool CoreFlag(CoreValue v, string k) => v?.Get(k) is CoreValue c && c.Kind == CoreValueKind.Bool && c.BoolValue;
        internal static Map Fail(string error) => new Map { ["ok"] = false, ["error"] = error };

        internal static void ClearCaches() { InProcessSource.ClearCaches(); InspectCache = null; TreeCache = null; }
        internal static void Invalidate(IEnumerable<string> paths) { if (paths == null) return; InspectCache = null; TreeCache = null; InProcessSource.Invalidate(paths); }

        internal static Map Handle(string command, Map req, Workspace ws)
        {
            try
            {
                var workDir = req.At("work").Str() ?? Kernel.WorkDirectory;
                var refresh = req.At("refresh").Flag();
                var input = ws != null ? ws.ReadPlanInput() : new PlanInput();
                if (input.Docs.Count == 0 && req.At("docs") is List<object> reqDocs)
                    input.Docs = reqDocs.Select(d => d.Str()).Where(s => !string.IsNullOrEmpty(s)).ToList();
                switch (command)
                {
                    case "status": return HandleStatus(input, workDir, refresh);
                    case "tree": { var sw = Stopwatch.StartNew(); var r = HandleTree(input, workDir, refresh, req, ws); LastTreeMs = sw.Elapsed.TotalMilliseconds; return r; }
                    case "fields": { var sw = Stopwatch.StartNew(); var r = HandleFields(input, workDir, refresh, req, ws); LastFieldsMs = sw.Elapsed.TotalMilliseconds; return r; }
                    case "preview": return InProcessTarget.HandlePreview(input, workDir, refresh, req);
                    default: return Fail($"in-process kernel does not handle '{command}'");
                }
            }
            catch (Exception ex) { return Fail(ex.Message); }
        }

        static Map HandleStatus(PlanInput input, string workDir, bool refresh)
        {
            var docList = new List<object>(input.Docs.Count);
            foreach (var p in input.Docs)
            {
                var d = InProcessSource.LoadDoc(p, workDir, refresh);
                var doc = new Doc
                {
                    source = d.SourcePath, id = d.DocumentId, name = d.Name, assetDir = d.AssetDir,
                    pages = d.Pages.Where(pg => !pg.InternalOnly).Select(pg => new DesignPage { id = pg.Id, name = pg.Name, roots = new List<string>(pg.Roots) }).ToList(),
                    frames = d.Frames.Select(f => new Frame { id = f.Id, name = f.Name, sketch = new Sketch { w = (float)f.W, h = (float)f.H } }).ToList(),
                };
                var entry = new Map { ["$doc"] = doc, ["source"] = d.SourcePath };
                if (!d.NoIdentity) entry["fileKey"] = d.FileKey; else entry["noIdentity"] = true;
                docList.Add(entry);
            }
            return new Map { ["ok"] = true, ["docs"] = docList, ["kinds"] = new Map { ["figma"] = DesignDocument.Declarations() } };
        }

        internal static RuleCtx ParseRules(PlanInput input)
        {
            var ctx = new RuleCtx();
            ctx.GeneratedComponents.UnionWith(input.GeneratedComponents);
            var tables = new List<IReadOnlyList<string[]>>(input.Tables.Count + 1);
            tables.AddRange(input.Tables);
            ctx.RecordTable = tables.Count;
            tables.Add(input.Records);
            var validated = Rules.ValidateRules(tables, Families, "unity");
            foreach (var f in validated.Faults) ctx.Faults.Add(new FaultEntry { kind = f.Kind, row = f.Row, reason = f.Reason });
            foreach (var r in validated.Rows)
            {
                if (r.Table == ctx.RecordTable && (!WholeRow(r) || r.Target.Family != "unity"))
                { ctx.Faults.Add(new FaultEntry { kind = "bad-record", row = r.Raw, reason = "a record is [key, \"\", gid, \"\"]" }); continue; }
                ctx.Rows.Add(r);
                if (!ctx.ByKey.TryGetValue(r.Key, out var bucket)) ctx.ByKey[r.Key] = bucket = new List<RuleRow>();
                bucket.Add(r);
            }
            return ctx;
        }

        static FaultEntry ToFaultEntry(CoreValue cv)
        {
            if (cv == null || cv.Kind != CoreValueKind.Object) return new FaultEntry { kind = "fault" };
            var targets = cv.Get("targets") is CoreValue tv && tv.Kind == CoreValueKind.Array
                ? tv.ArrayValue.Where(x => x.Kind == CoreValueKind.String).Select(x => x.StringValue).ToList() : null;
            return new FaultEntry
            {
                kind = CoreStr(cv, "kind"), source = CoreStr(cv, "source"), target = CoreStr(cv, "target"),
                field = CoreStr(cv, "field"), property = CoreStr(cv, "property"), reason = CoreStr(cv, "reason"),
                master = CoreStr(cv, "master"), targets = targets, templateOnly = CoreFlag(cv, "templateOnly"),
            };
        }

        static SuppressedEntry ToSuppressedEntry(CoreValue cv)
        {
            if (cv == null || cv.Kind != CoreValueKind.Object) return null;
            static string RankStr(CoreValue rv) =>
                rv?.Kind == CoreValueKind.Array && rv.ArrayValue.Count == 2
                    ? SuppressedEntry.Priority((int)rv.ArrayValue[0].NumberValue, (int)rv.ArrayValue[1].NumberValue)
                    : rv?.Kind == CoreValueKind.Number ? $"rank {(int)rv.NumberValue}" : null;
            var tgt = cv.Get("target");
            var byVal = cv.Get("by");
            return new SuppressedEntry
            {
                kind = CoreStr(cv, "kind"), source = CoreStr(cv, "source"), attr = CoreStr(cv, "attr"),
                target = tgt?.Kind == CoreValueKind.Object ? CoreStr(tgt, "node") : tgt?.Kind == CoreValueKind.String ? tgt.StringValue : null,
                tattr = CoreStr(cv, "tattr"),
                by = byVal == null ? null : byVal.Kind == CoreValueKind.String ? byVal.StringValue : Leaf.Sources(Json.FromCore(byVal)),
                reason = CoreStr(cv, "reason"), rank = RankStr(cv.Get("rank")), winnerRank = RankStr(cv.Get("winnerRank")),
            };
        }

        internal static PlanState BuildTopology(
            DesignDocument doc, RuleCtx rCtx, PlanInput input, List<DesignEntry> entries,
            bool trust, bool targetsOnly, string intoGid, bool addMode, PlacementResult placement = null)
        {
            placement ??= Placement.ResolvePlacement(InProcessSource.ToPlacementInput(doc, rCtx, input, entries));
            var state = new PlanState { Doc = doc, Rules = rCtx, TargetGraph = new UnityTargetGraph(), Placement = placement };
            var docKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                state.EntryById[e.Names[0].Key] = e;
                foreach (var nm in e.Names) docKeys.Add(nm.Key);
                if (!string.IsNullOrEmpty(e.ComponentSet)) docKeys.Add(e.ComponentSet);
            }

            var seeds = new HashSet<string>(StringComparer.Ordinal);
            var recordSeeds = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(intoGid)) seeds.Add(intoGid);
            foreach (var r in rCtx.Rows)
                if (r.Target.Family == "unity" && !string.IsNullOrEmpty(r.Target.Address) && docKeys.Contains(r.Key))
                { seeds.Add(r.Target.Address); if (r.Table == rCtx.RecordTable) recordSeeds.Add(r.Target.Address); }
            if (!addMode) foreach (var m in input.Made) seeds.Add(m);
            state.TargetGraph.LoadFromSeeds(seeds, collectLocks: addMode || !trust);
            if (!string.IsNullOrEmpty(intoGid) && !state.TargetGraph.Nodes.ContainsKey(intoGid))
                state.TargetGraph.Nodes[intoGid] = new TargetNodeInput(intoGid, null, 0, null, new Dictionary<string, string>(StringComparer.Ordinal), true);

            var anchors = new List<AnchorBuild>();
            var masterLinks = new Dictionary<string, (string Id, DesignEntry Entry, AnchorBuild Anchor)>(StringComparer.Ordinal);
            DesignEntry MemberOfDef(DesignEntry def, SourceNameEntry n)
            {
                var rel = DesignDocument.RelOf(n);
                return rel == null ? null : rel.Length == 0 ? def : def.FindInScope(def.Address.Split(';')[0] + ";" + rel);
            }
            bool Defines(DesignEntry e, SourceNameEntry n) =>
                n.At == "own" || n.At == "only" || (n.At == "component" && n.Token != null && doc.Authoritative.TryGetValue(n.Token, out var def) && MemberOfDef(def, n) == e);

            var scopedMaster = !string.IsNullOrEmpty(input.ComponentRoot);
            var liveIds = addMode ? null : new HashSet<string>(entries.Select(e => e.Address), StringComparer.Ordinal);
            string MasterOf(DesignEntry e, SourceNameEntry n)
            {
                if (n == null || string.IsNullOrEmpty(n.Key)) return null;
                if (!masterLinks.TryGetValue(n.Key, out var link))
                {
                    DesignEntry auth = null, dep = null;
                    if (n.Token != null) { doc.Authoritative.TryGetValue(n.Token, out auth); doc.InternalMasters.TryGetValue(n.Token, out dep); }
                    var own = auth != null ? MemberOfDef(auth, n) : (scopedMaster && dep != null ? MemberOfDef(dep, n) : null);
                    if (!addMode && own != null && (!own.Internal || scopedMaster) && liveIds.Contains(own.Address) && InProcessSource.EnclosingPlacedMaster(own) == null)
                    { link = (own.Address, own, null); masterLinks[n.Key] = link; state.MasterEntries[link.Id] = own; }
                    else
                    {
                        var anchor = new AnchorBuild("master:" + n.Key) { Names = new List<SourceName> { new SourceName(n.Key, "spec") } };
                        var entry = own ?? (dep != null ? MemberOfDef(dep, n) : null);
                        var def = auth ?? dep;
                        if (def?.ComponentSet != null && def.ComponentSet != n.Token)
                            anchor.Names.Add(new SourceName(def.ComponentSet + n.Key.Substring(n.Token.Length), "spec"));
                        if (!addMode && entry?.Type == "INSTANCE" && entry.Component != null && entry.Component != n.Token)
                            anchor.From = MasterOf(null, new SourceNameEntry { Key = entry.Component, Token = entry.Component, At = "component" });
                        link = (anchor.Id, entry, anchor);
                        masterLinks[n.Key] = link; state.MasterEntries[anchor.Id] = entry; state.SpecOwner[n.Key] = anchor.Id; anchors.Add(anchor);
                    }
                }
                if (link.Anchor != null && link.Anchor.Parent == null && n.Key != n.Token && e?.Parent != null)
                {
                    var pId = MasterOf(e.Parent, e.Parent.Names.FirstOrDefault(x => x.At == "component" && x.Token == n.Token));
                    if (pId != null && pId.StartsWith("master:", StringComparison.Ordinal)) link.Anchor.Parent = pId;
                }
                return link.Id;
            }

            var fieldsByKey = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var r in rCtx.Rows)
            {
                if (r.Table == rCtx.RecordTable || r.Field.Length == 0 || r.Field.StartsWith("=", StringComparison.Ordinal)) continue;
                if (!fieldsByKey.TryGetValue(r.Key, out var fs)) fieldsByKey[r.Key] = fs = new HashSet<string>(StringComparer.Ordinal);
                fs.Add(r.Field);
            }
            var siblingProps = new Dictionary<(string Field, string Prop), Dictionary<string, List<string>>>();
            if (!addMode)
                foreach (var cw in input.CompanionWrites)
                {
                    if (cw.Script == null || cw.Field == null || cw.Paths == null || cw.Paths.Length <= 1) continue;
                    var key = (cw.Field, cw.Paths[0]);
                    if (!siblingProps.TryGetValue(key, out var prov)) siblingProps[key] = prov = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    prov[cw.Script] = cw.Paths.Skip(1).ToList();
                }

            var paired = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in rCtx.Rows)
            {
                if (r.Table == rCtx.RecordTable || !WholeRow(r)) continue;
                if (r.Target.Family == "unity" && !paired.ContainsKey(r.Key) && UnityTargetGraph.IsPrefabAsset(r.Target.Address))
                    paired[r.Key] = r.Target.Address;
                else if (r.Target.Family == "type" && TargetText(r) != "type:1")
                {
                    var tt = TargetText(r);
                    if (!rCtx.Defaults.TryGetValue(r.Key, out var win))
                        rCtx.Defaults[r.Key] = win = (r.Table, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
                    if (r.Table == win.Table) win.Types.Add(tt); else if (!win.Types.Contains(tt)) win.Omitted.Add(tt);
                }
            }

            DesignEntry EnclosingInst(DesignEntry e)
            {
                if (placement.Mounts.Contains(e.Id)) return null;
                if (placement.InheritedBy.TryGetValue(e.Id, out var inhId)) return doc.ById.TryGetValue(inhId, out var inh) ? inh : null;
                for (var p = e.Parent; p != null; p = p.Parent)
                {
                    if (p.Type == "INSTANCE" && p.Component != null && !placement.Expanded.Contains(p.Id)) return p;
                    if (placement.Mounts.Contains(p.Id)) return null;
                }
                return null;
            }

            var rootSet = addMode ? new HashSet<DesignEntry>(entries) : null;
            var rootIndex = 0;
            var neededFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                var sid = e.Names[0].Key;
                foreach (var nm in e.Names)
                {
                    if (nm.At == "component") state.ComponentKeys.Add(nm.Key);
                    if (nm.At == "own" || nm.At == "only" || (!addMode && nm.At == "component" && Defines(e, nm)))
                        if (!state.SpecOwner.ContainsKey(nm.Key)) state.SpecOwner[nm.Key] = sid;
                }

                var enc = EnclosingInst(e);
                var placedM = InProcessSource.EnclosingPlacedMaster(e);
                var placedSlot = placedM != null && placedM != e && (enc == null || placedM.Depth > enc.Depth);
                var token = placedSlot ? (placedM.Component ?? placedM.Names.FirstOrDefault(x => x.At == "component" && x.Key == x.Token)?.Token) : enc?.Component;
                var isInstance = e.Type == "INSTANCE" && e.Component != null && !placement.Expanded.Contains(e.Id);
                var mounted = placement.Mounts.Contains(e.Id);
                string Bind(SourceNameEntry n, bool placed) => n != null && (placed || addMode || !Defines(e, n)) ? MasterOf(e, n) : null;
                var own = placedM == e ? MasterOf(e, e.Names.FirstOrDefault(x => x.At == "component" && x.Key == x.Token))
                    : isInstance ? Bind(e.Names.FirstOrDefault(x => x.At == "component" && x.Token == e.Component), placedM != null) : null;
                var slot = token != null && placedM != e && !(isInstance && mounted)
                    ? Bind(e.Names.FirstOrDefault(x => x.At == "component" && x.Token == token), isInstance ? placedM != null : placedSlot) : null;
                var from = slot; string proto = null;
                DesignEntry frameMaster = slot != null && state.MasterEntries.TryGetValue(slot, out var sm) ? sm
                    : own != null && state.MasterEntries.TryGetValue(own, out var om) ? om : null;
                if (placedM == e) from = own;
                else if (isInstance && mounted) proto = own;
                else if (isInstance && token != null)
                {
                    if (frameMaster == null) from = own ?? from;
                    var swapped = !placement.InheritedBy.ContainsKey(e.Id) && (e.WasComponent != null || e.Swapped || (frameMaster?.Component != null && frameMaster.Component != e.Component));
                    if (swapped && own != null)
                    { if (own != from) proto = own; if (state.MasterEntries.TryGetValue(own, out var ome)) frameMaster = ome; }
                }
                else if (isInstance) from = addMode ? (slot ?? own) : own;
                else if (addMode) from = slot ?? own;

                if (from != null || proto != null) state.BaseEntryById[sid] = frameMaster;
                var baseNode = from != null || proto != null ? frameMaster : null;
                placement.DetachedTokens.TryGetValue(e.Id, out var detachedTokens);

                var names = new List<SourceName>(e.Names.Count);
                neededFields.Clear();
                foreach (var x in e.Names)
                {
                    if (detachedTokens != null && x.At == "component" && DesignDocument.RelOf(x) != "" && detachedTokens.Contains(x.Token)) continue;
                    var reach = x.At == "own" || x.At == "only" || (!addMode && x.At == "component" && Defines(e, x)) ? "spec" : x.At == "component" ? "comp" : "gen";
                    names.Add(new SourceName(x.Key, reach, x.At == "component" ? (DesignDocument.RelOf(x) != "" ? "member" : "root") : null));
                    if (fieldsByKey.TryGetValue(x.Key, out var fs)) neededFields.UnionWith(fs);
                }

                var facts = new Dictionary<string, SourceFact>(StringComparer.Ordinal);
                foreach (var f in neededFields)
                    if (DesignDocument.TryReadField(doc, e, f, out var val, out var syn))
                    {
                        var origin = !addMode && baseNode != null ? DesignDocument.OriginOf(doc, e, baseNode, null, f, syn) : "own";
                        facts[f] = SourceFact.Set(Json.ToCore(val), origin == "inherited" || origin == "synthetic", f.StartsWith("transform.", StringComparison.Ordinal) || f == "size.x" || f == "size.y");
                    }

                var parentId = e.Parent != null && (!addMode || rootSet.Contains(e.Parent)) ? e.Parent.Names[0].Key : null;
                var sNode = new SourceNodeInput(sid, parentId, e.Parent != null ? e.ChildIndex : rootIndex++, from, proto, names, facts,
                    inserted: mounted || (!addMode && enc != null && slot == null && doc.ReadSlotContentId(enc) != null));
                state.SourceNodes.Add(sNode);
                state.NodeById[sid] = sNode;
            }
            foreach (var a in anchors)
            {
                state.ComponentKeys.Add(a.Names[0].Key);
                var finalized = new SourceNodeInput(a.Id, a.Parent, 0, a.From, names: a.Names, anchor: true);
                state.SourceNodes.Add(finalized);
                state.NodeById[finalized.Id] = finalized;
            }

            bool IsMemberTarget(string key, string target)
            {
                if (!state.ComponentKeys.Contains(key) || !UnityTargetGraph.TryParseGid(target, out var type, out var guid, out _, out _) || type != 1) return false;
                if (!paired.TryGetValue(key, out var root)) return true;
                if (!UnityTargetGraph.TryParseGid(root, out _, out var rootGuid, out _, out _) || rootGuid != guid) return false;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (var cur = state.TargetGraph.PartOwner.TryGetValue(target, out var ow) ? ow : target; cur != null && seen.Add(cur);)
                { if (cur == root) return true; cur = state.TargetGraph.Nodes.TryGetValue(cur, out var tn) ? tn.Parent : null; }
                return false;
            }

            var kernelTables = Enumerable.Range(0, Math.Max(1, rCtx.RecordTable)).Select(_ => new List<string[]>()).ToArray();
            var records = new List<(string Source, string Target)>();
            var absent = new HashSet<string>(StringComparer.Ordinal);
            bool Alive(string target)
            {
                if (addMode || !target.StartsWith("=", StringComparison.Ordinal)) return true;
                var gid = target.Substring(1);
                if (!state.TargetGraph.IsGone(gid)) return true;
                absent.Add(gid); return false;
            }
            void EmitDecl(RuleRow r, string field, string target, string prop)
            {
                if (!Alive(target)) return;
                kernelTables[r.Table].Add(new[] { r.Key, field, target, prop });
                var dk = r.Key + "\0" + field + "\0" + target + "\0" + prop;
                if (!rCtx.DeclSource.ContainsKey(dk)) rCtx.DeclSource[dk] = r;
                if (!addMode && field.Length == 0 && target.StartsWith("=", StringComparison.Ordinal) &&
                    input.Made.Contains(target.Substring(1)) && state.SpecOwner.TryGetValue(r.Key, out var owner))
                    records.Add((owner, target.Substring(1)));
            }

            var inheritedParts = new List<string>();
            foreach (var r in rCtx.Rows)
            {
                if (r.Table == rCtx.RecordTable)
                { if (state.SpecOwner.TryGetValue(r.Key, out var owner) && Alive("=" + r.Target.Address)) records.Add((owner, r.Target.Address)); continue; }
                if (!docKeys.Contains(r.Key) && !state.ComponentKeys.Contains(r.Key)) continue;
                var isType = r.Target.Family == "type"; var tt = TargetText(r);
                if (!addMode && isType && tt != "type:1" && rCtx.Defaults.TryGetValue(r.Key, out var win) && r.Table > win.Table && (WholeRow(r) || win.Omitted.Contains(tt)))
                    continue;
                if (WholeRow(r))
                {
                    if (r.Target.IsNone || r.Target.IsPass) EmitDecl(r, "", r.Target.IsNone ? "none" : "pass", "");
                    else if (isType && tt != "type:1") EmitDecl(r, "", "./" + tt, "");
                    else if (r.Target.Family == "unity" && UnityTargetGraph.IsPrefabAsset(r.Target.Address)) EmitDecl(r, "", "=" + r.Target.Address, "");
                    continue;
                }
                var attr = r.Field.Length == 0 ? InProcessSource.SelfField : r.Field;
                var at = isType ? (tt == "type:1" ? "." : "./" + tt) : (IsMemberTarget(r.Key, r.Target.Address) ? "./src:" : "=") + r.Target.Address;
                if (at.StartsWith("./src:", StringComparison.Ordinal)) inheritedParts.Add(at.Substring(2));
                EmitDecl(r, attr, at, r.Property);
                if (!addMode && siblingProps.TryGetValue((attr, r.Property), out var prov))
                {
                    var script = isType ? InProcessTarget.ParseTypeScript(tt) : state.TargetGraph.ScriptGuidOf(r.Target.Address);
                    if (script != null && prov.TryGetValue(script, out var siblings))
                        foreach (var sib in siblings)
                            if (!(rCtx.ByKey.TryGetValue(r.Key, out var br) && br.Any(o => o.Table == r.Table && o.Field == r.Field && TargetText(o) == tt && o.Property == sib)))
                                EmitDecl(r, attr, at, sib);
                }
            }
            if (addMode) kernelTables[0].Add(new[] { entries[0].Names[0].Key, "", "^" + intoGid, "" });
            if (!addMode && trust)
                foreach (var s in recordSeeds)
                    if (UnityTargetGraph.TryParseGid(s, out var st, out _, out _, out _) && st == 2 && !state.TargetGraph.Nodes.ContainsKey(s))
                        state.TargetGraph.Nodes[s] = new TargetNodeInput(s, null, 0, null, parts: null, partsKnown: false);

            var written = new List<(string, string, string)>();
            var detached = new List<string>();
            if (!addMode)
            {
                written.AddRange(input.WrittenOverrides);
                foreach (var k in input.DetachedNodes) if (state.SpecOwner.TryGetValue(k, out var ow)) detached.Add(ow);
            }
            var targetInput = new TopologyTargetInput(state.TargetGraph.Nodes.Values.ToList(), inheritedParts, complete: false);
            var ownership = new TopologyOwnership(records, state.TargetGraph.Claims, written, detached);
            var policy = new TopologyPolicy { Insertions = true, Execution = addMode || !targetsOnly, TargetsOnly = !addMode && targetsOnly };
            var refPairs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in rCtx.Rows)
                if (r.Table != rCtx.RecordTable && WholeRow(r) && r.Target.Family == "unity" && !refPairs.ContainsKey(r.Key))
                    refPairs[r.Key] = r.Target.Address;

            SlotIntent Evaluate(SlotCandidate cand) =>
                addMode || cand.Intent.IsUnset || cand.Target.Node == null || !state.EntryById.TryGetValue(cand.Origins[0].Source, out var entry)
                    ? cand.Intent : SlotIntent.Set(Json.ToCore(InProcessSource.Quantize(InProcessSource.EvaluateValue(entry, cand.Origins[0].Field, refPairs, state))));

            var syntheticDecls = new Dictionary<(string Source, string Field), string[]>();
            var recordTargets = new HashSet<string>(records.Select(x => x.Target), StringComparer.Ordinal);
            ReconcileResult result;
            if (addMode)
                result = Slots.Reconcile(new TopologyInput(state.SourceNodes), targetInput, kernelTables, ownership, policy, Evaluate);
            else
            {
                var topo = Topology.ResolveTopology(new TopologyInput(state.SourceNodes), targetInput, kernelTables, ownership, policy);
                var filtered = InProcessSource.DefaultLayouts(doc, state, topo, rCtx, syntheticDecls, out var layoutPuts, out var layoutFaults);
                var arb = Slots.ArbitrateSlots(filtered, Evaluate);
                result = new ReconcileResult(
                    topo.Pairs, topo.Creates, topo.Replaces, arb.Puts.Concat(layoutPuts).ToList(), arb.Clears, topo.Absorbed,
                    CanonicalJson.ByCanon(topo.Suppressed.Concat(arb.Suppressed), CanonicalJson.Stringify),
                    CanonicalJson.ByCanon(topo.Faults.Concat(arb.Faults).Concat(layoutFaults), CanonicalJson.Stringify),
                    topo.Needs, topo.Excluded, topo.Passed);
            }
            state.Result = result;
            foreach (var kv in result.Excluded) state.Excluded[kv.Key] = kv.Value;
            foreach (var kv in result.Passed) state.Passed[kv.Key] = kv.Value;
            foreach (var p in result.Pairs) { var arr = p.ArrayValue; state.Pairs[arr[0].StringValue] = (arr[1].StringValue, arr[2].StringValue); }
            foreach (var a in result.Absorbed) state.Absorbed.Add(a);
            foreach (var s in result.Suppressed)
            {
                var se = ToSuppressedEntry(s);
                if (se == null) continue;
                if (se.kind == "claimed" && se.target != null && se.tattr != null && state.TargetGraph.ClaimReasonOf(se.target, se.tattr) is string reason && !string.IsNullOrEmpty(reason))
                    se.reason = reason;
                state.Suppressed.Add(se);
            }
            foreach (var f in result.Faults) state.Faults.Add(ToFaultEntry(f));
            foreach (var rVal in result.Replaces)
            {
                var toGid = CoreStr(rVal, "to");
                UnityTargetGraph.TryParseGid(toGid, out var tt, out var tg, out _, out _);
                state.Replaces.Add(new TargetOp
                {
                    kind = "swap-prefab", seed = CoreStr(rVal, "seed"), from = CoreStr(rVal, "from"), to = toGid,
                    toAssetGuid = tt == 1 ? tg : null,
                    pair = new List<object> { CoreStr(rVal, "seed") ?? "", "", CoreStr(rVal.Get("target"), "node") ?? "", "" },
                    keepOverrides = new List<SwapKeepRule>(), dropOverrides = new List<string>(),
                });
            }
            if (!addMode)
            {
                foreach (var gid in absent.OrderBy(x => x, StringComparer.Ordinal)) state.Faults.Add(new FaultEntry { kind = "missing-target", target = gid });
                state.Faults.AddRange(rCtx.Faults);
                InProcessTarget.LowerOutputs(state, refPairs, input.RefreshMaster, syntheticDecls, input.Made, recordTargets);
            }
            return state;
        }

        static PlanState GetOrBuildInspectPlan(DesignDocument doc, PlanInput input, Workspace ws, bool refresh)
        {
            var version = ws != null ? ws.WorkspaceVersion : -1;
            if (!refresh && version >= 0 && InspectCache is var c && c.HasValue &&
                c.Value.Version == version && c.Value.DocPath == doc.SourcePath && c.Value.Stamp == doc.StampTicks && c.Value.Size == doc.FileSize)
                return c.Value.State;
            var built = BuildTopology(doc, ParseRules(input), input, doc.All.Where(e => !e.Internal).ToList(), true, true, null, false);
            if (version >= 0) InspectCache = (version, doc.SourcePath, doc.StampTicks, doc.FileSize, built);
            return built;
        }

        static Map HandleTree(PlanInput input, string workDir, bool refresh, Map req, Workspace ws)
        {
            if (input.Docs.Count == 0) return Fail("No active document");
            var doc = InProcessSource.LoadDoc(input.Docs[Math.Min(Math.Max(0, req.At("doc").Int()), input.Docs.Count - 1)], workDir, refresh);
            var includeInternal = req.At("includeInternal").Flag();
            var version = ws != null ? ws.WorkspaceVersion : -1;
            if (!refresh && version >= 0 && TreeCache is var tc && tc.HasValue &&
                tc.Value.Version == version && tc.Value.DocPath == doc.SourcePath && tc.Value.Stamp == doc.StampTicks &&
                tc.Value.Size == doc.FileSize && tc.Value.IncludeInternal == includeInternal)
            {
                var hit = new Map { ["ok"] = true, ["$nodes"] = tc.Value.Nodes };
                if (tc.Value.Conflicts.Count > 0) hit["conflicts"] = tc.Value.Conflicts;
                return hit;
            }
            var state = GetOrBuildInspectPlan(doc, input, ws, refresh);
            var conflicts = new List<object>();
            foreach (var f in state.Faults)
            {
                if (f.kind != "conflict" || f.targets == null || f.targets.Count == 0 || f.source == null ||
                    !state.NodeById.TryGetValue(f.source, out var master) || !master.Anchor) continue;
                var key = master.Names[0].Key;
                var example = doc.All.FirstOrDefault(e => !e.Internal && e.Names.Any(n => n.Key == key));
                if (example == null) continue;
                var label = string.Join(" / ", new[] { example.Name, InProcessSource.DefOf(doc, key)?.Name }.Where(s => !string.IsNullOrEmpty(s)));
                conflicts.Add(new Map { ["key"] = key, ["label"] = label, ["targets"] = f.targets.Cast<object>().ToList() });
            }

            var shown = doc.All.Where(e => includeInternal || !e.Internal).ToList();
            var suppBySrc = state.Suppressed.GroupBy(s => s.source ?? "").ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var faultBySrc = state.Faults.GroupBy(f => f.source ?? "").ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var repBySeed = state.Replaces.GroupBy(r => r.seed ?? "").ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var roleMap = new Dictionary<DesignEntry, string>();
            string RoleOf(DesignEntry e)
            {
                if (roleMap.TryGetValue(e, out var cached)) return cached;
                var role = (e.Parent != null ? RoleOf(e.Parent) : null) != null ? "member"
                    : InProcessTarget.ComponentsOf(e, state.Rules).Unity is string u && UnityTargetGraph.IsPrefabAsset(u) ? "instance" : null;
                return roleMap[e] = role;
            }
            List<object> PairRow(string sid, string unity, string via)
            {
                if (string.IsNullOrEmpty(unity)) return null;
                if (via == "record") return new List<object> { sid, "", unity, "" };
                if (via == "rule" && state.NodeById.TryGetValue(sid, out var sn))
                    foreach (var n in sn.Names)
                        if (state.Rules.ByKey.TryGetValue(n.Key, out var rows) &&
                            rows.FirstOrDefault(r => r.Table != state.Rules.RecordTable && WholeRow(r) && r.Target.Address == unity) is RuleRow m)
                            return m.Raw.Cast<object>().ToList();
                return null;
            }

            var nodes = new List<TreeNode>(shown.Count);
            var ovSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in InProcessSource.ReverseZ(shown))
            {
                var sid = e.Names[0].Key;
                state.Pairs.TryGetValue(sid, out var pair);
                state.NodeById.TryGetValue(sid, out var sn);
                var hasRoot = doc.ById.TryGetValue(e.FrameId ?? "", out var fe) && fe.HasAbsBounds;
                var ovCount = 0;
                if (state.BaseEntryById.TryGetValue(sid, out var bn) && bn != null)
                {
                    if (e.HasProvenance)
                    {
                        ovSet.Clear();
                        if (e.OverriddenFields != null) ovSet.UnionWith(e.OverriddenFields);
                        if (e.PropFields != null) ovSet.UnionWith(e.PropFields);
                        if (e.DerivedFields != null) ovSet.UnionWith(e.DerivedFields);
                        ovCount = ovSet.Count + (e.Swapped ? 1 : 0);
                    }
                    else
                        foreach (var cell in DesignDocument.CellsOf(doc, e))
                            if (DesignDocument.OriginOf(doc, e, bn, null, cell.Path, cell.Synthetic) is "overridden" or "component-prop" or "derived-layout" or "swapped") ovCount++;
                }

                var names = new List<string>(e.Names.Count); var scopes = new List<string>(e.Names.Count);
                var scopeLabels = new List<(string, string)>(e.Names.Count); var reaches = new List<string>(e.Names.Count);
                for (var i = 0; i < e.Names.Count; i++)
                {
                    var n = e.Names[i]; names.Add(n.Key); scopes.Add(n.At);
                    reaches.Add(sn != null && i < sn.Names.Count ? sn.Names[i].Reach : "gen");
                    scopeLabels.Add((n.ScopeKind, n.ScopeKind != null ? InProcessSource.DefOf(doc, n.Token)?.Name : null));
                }
                var reasons = suppBySrc.TryGetValue(sid, out var sl) ? sl : new List<SuppressedEntry>(0);
                var issues = faultBySrc.TryGetValue(sid, out var fl) ? fl : new List<FaultEntry>(0);
                repBySeed.TryGetValue(sid, out var rep);
                state.Excluded.TryGetValue(sid, out var skip);
                state.Passed.TryGetValue(sid, out var pass);
                nodes.Add(new TreeNode
                {
                    id = e.Id, key = sid, names = names, scopes = scopes, scopeLabels = scopeLabels, reaches = reaches,
                    name = e.Name, type = e.Type, assetKeys = doc.SourceAssetKeys(e), depth = e.Depth, parent = e.Parent?.Id,
                    unity = pair.Unity, pair = PairRow(sid, pair.Unity, pair.Via), corrKind = pair.Via ?? "unpaired",
                    skip = skip, pass = pass, mismatchMaster = issues.FirstOrDefault(f => f.kind == "mismatch")?.master,
                    swap = InProcessTarget.SwapOf(state, rep, reasons, issues),
                    x = (float)(e.HasAbsBounds ? e.AbsX - (hasRoot ? fe.AbsX : 0d) : 0d),
                    y = (float)(e.HasAbsBounds ? e.AbsY - (hasRoot ? fe.AbsY : 0d) : 0d),
                    w = (float)(e.HasAbsBounds ? e.AbsW : e.SizeX), h = (float)(e.HasAbsBounds ? e.AbsH : e.SizeY),
                    visible = e.Visible, isInternal = e.Internal, overrideCount = ovCount,
                    faultCount = issues.Count, suppressedCount = reasons.Count, role = RoleOf(e), characters = e.Characters,
                });
            }
            if (version >= 0) TreeCache = (version, doc.SourcePath, doc.StampTicks, doc.FileSize, includeInternal, nodes, conflicts);
            var outMap = new Map { ["ok"] = true, ["$nodes"] = nodes };
            if (conflicts.Count > 0) outMap["conflicts"] = conflicts;
            return outMap;
        }

        static Map HandleFields(PlanInput input, string workDir, bool refresh, Map req, Workspace ws)
        {
            if (input.Docs.Count == 0) return Fail("No active document");
            var doc = InProcessSource.LoadDoc(input.Docs[Math.Min(Math.Max(0, req.At("doc").Int()), input.Docs.Count - 1)], workDir, refresh);
            var rCtx = ParseRules(input);
            var nodeId = req.At("node").Str();
            if (nodeId == null || !doc.ById.TryGetValue(nodeId, out var e)) throw new InvalidOperationException($"node {nodeId} not found");

            var sourceOnly = req.At("projection").Str() == "source";
            var plan = sourceOnly ? null : GetOrBuildInspectPlan(doc, input, ws, refresh);
            var sid = e.Names[0].Key;
            var resolvedLeaves = plan == null ? new List<Leaf>() : plan.Ops.Where(l => l.at == sid).Cast<Leaf>().ToList();
            var suppressed = plan == null ? new List<SuppressedEntry>() : plan.Suppressed.Where(s => s.source == sid).ToList();
            var faults = plan == null ? new List<FaultEntry>() : plan.Faults.Where(f => f.source == sid).ToList();
            var baseNode = plan != null && plan.BaseEntryById.TryGetValue(sid, out var bn) ? bn : null;

            var leaves = new List<Leaf>();
            if (!sourceOnly)
            {
                var bestRows = new Dictionary<(string Field, string Target, string Prop), (int NameIdx, RuleRow Row)>();
                for (var i = 0; i < e.Names.Count; i++)
                {
                    if (!rCtx.ByKey.TryGetValue(e.Names[i].Key, out var nRows)) continue;
                    foreach (var r in nRows)
                    {
                        if (r.Table == rCtx.RecordTable || WholeRow(r)) continue;
                        var slot = (r.Field, TargetText(r), r.Property);
                        if (!bestRows.TryGetValue(slot, out var prev) || i < prev.NameIdx || (i == prev.NameIdx && r.Table < prev.Row.Table))
                            bestRows[slot] = (i, r);
                    }
                }
                var matchedResolved = new HashSet<Leaf>();
                foreach (var br in bestRows.Values)
                {
                    var r = br.Row;
                    var match = resolvedLeaves.FirstOrDefault(l =>
                        l.declared != null && l.declared.Count == 4 &&
                        l.declared[0].Str() == r.Key && l.declared[1].Str() == r.Field &&
                        l.declared[2].Str() == r.Raw[2] && l.declared[3].Str() == r.Property);
                    if (match != null) { matchedResolved.Add(match); leaves.Add(match); }
                    else { var rawList = r.Raw.Cast<object>().ToList(); leaves.Add(new Leaf { pair = rawList, declared = rawList, at = sid, declarationOnly = true }); }
                }
                foreach (var rl in resolvedLeaves) if (!matchedResolved.Contains(rl)) leaves.Add(rl);
            }

            var cells = DesignDocument.CellsOf(doc, e);
            var fields = new List<Field>(cells.Count);
            var compLabel = doc.ComponentLabelOf(e);
            foreach (var c in cells)
            {
                var disp = DesignDocument.DisplayOf(c.Path);
                var display = c.Kind == "ref.component" && compLabel != null ? compLabel : null;
                if (display == null && c.Path == "fontName" && c.Value is Map fn)
                {
                    var parts = new[] { fn.At("family").Str(), fn.At("style").Str() }.Where(x => !string.IsNullOrEmpty(x)).ToArray();
                    if (parts.Length > 0) display = string.Join(" / ", parts);
                }
                fields.Add(new Field
                {
                    path = c.Path, value = c.Value, kind = c.Kind, section = disp.Section, label = disp.Label, sectionOrder = disp.Order,
                    overrideSource = baseNode != null ? DesignDocument.OriginOf(doc, e, baseNode, null, c.Path, c.Synthetic) : (c.Synthetic ? "synthetic" : "own"),
                    displayValue = display,
                    pairs = leaves.Where(l => l.declared != null && l.declared.Count > 1 && l.declared[1].Str() == c.Path).ToList(),
                    suppressed = suppressed.Where(s => s.attr == c.Path).ToList(),
                    refs = BuildRefs(e, c, rCtx),
                });
            }
            var outMap = new Map { ["ok"] = true, ["key"] = sid, ["$fields"] = fields, ["components"] = InProcessTarget.ComponentsOf(e, rCtx).ToMap() };
            if (!sourceOnly)
            {
                outMap["facts"] = plan.Facts.TryGetValue(sid, out var fx) ? new Map { [sid] = fx } : new Map();
                outMap["suppressed"] = suppressed.Cast<object>().ToList();
                outMap["faults"] = faults.Cast<object>().ToList();
                if (InProcessTarget.SwapOf(plan, plan.Replaces.FirstOrDefault(r => r.seed == sid), suppressed, faults) is SwapInfo swap) outMap["swap"] = swap;
            }
            return outMap;
        }

        static List<(string key, string label, List<List<object>> rows)> BuildRefs(
            DesignEntry e, (string Path, object Value, string Kind, bool Synthetic) c, RuleCtx rCtx)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (c.Kind == "ref.component" && e.Component != null) keys.Add("asset:" + e.Component);
            if (c.Kind == "font.name" && c.Value is Map fm) keys.Add($"font:{fm.At("family").Str() ?? ""}/{fm.At("style").Str() ?? ""}");
            if (c.Kind == "paints" && c.Value is List<object> ps)
                foreach (var p in ps)
                    if ((p.At("image").At("hash").Str() ?? p.At("imageHash").Str()) is string h && !string.IsNullOrEmpty(h)) keys.Add("image:" + h);
            var list = new List<(string, string, List<List<object>>)>();
            foreach (var k in keys)
            {
                var rows = new List<List<object>>();
                foreach (var rk in new[] { $"ref:{e.Address}/{k}", k })
                    if (rCtx.ByKey.TryGetValue(rk, out var rs))
                        foreach (var r in rs) if (WholeRow(r)) rows.Add(r.Raw.Cast<object>().ToList());
                list.Add((k, k.StartsWith("font:", StringComparison.Ordinal) ? k.Substring(5).Replace('/', ' ') : k.StartsWith("image:", StringComparison.Ordinal) ? "Image Asset" : k, rows));
            }
            return list;
        }

        internal static List<(string Key, List<string> Types)> ComponentRules(Workspace ws, IEnumerable<(string NodeId, string Key)> selection)
        {
            Kernel.RecordInProcess("fields");
            var input = ws.ReadPlanInput();
            var doc = InProcessSource.LoadDoc(input.Docs[0], Kernel.WorkDirectory, false);
            var rCtx = ParseRules(input);
            var groups = new List<(string, List<string>)>();
            foreach (var (nodeId, reqKey) in selection)
            {
                if (!doc.ById.TryGetValue(nodeId, out var e)) continue;
                var choice = InProcessTarget.ComponentsOf(e, rCtx);
                var types = choice.Kind == "types" ? choice.Rows.Select(r => r[2]).Where(t => t != null && t.StartsWith("type:", StringComparison.Ordinal)).ToList() : new List<string>();
                groups.Add((reqKey ?? choice.Key ?? e.Type, types));
            }
            return groups;
        }

        internal static SyncPlanResult PlanSync(
            Workspace ws, bool fresh = false, string componentRoot = null, string refreshMaster = null,
            List<string> componentSlots = null, List<string> additiveTypes = null)
        {
            Kernel.RecordInProcess("sync");
            var sw = Stopwatch.StartNew();
            try
            {
                if (string.IsNullOrEmpty(ws?.CurrentDoc)) return new SyncPlanResult { ok = false, error = "No active document" };
                var input = ws.ReadPlanInput();
                input.ComponentRoot = componentRoot; input.RefreshMaster = refreshMaster;
                input.ComponentSlots = componentSlots; input.AdditiveTypes = additiveTypes;
                var doc = InProcessSource.LoadDoc(ws.CurrentDoc, Kernel.WorkDirectory, false);
                var entries = !string.IsNullOrEmpty(componentRoot) ? InProcessSource.ComponentSubtree(doc, componentRoot) : doc.All.Where(e => !e.Internal).ToList();
                input = InProcessTarget.ApplyMasterRequest(input, entries);
                var state = BuildTopology(doc, ParseRules(input), input, entries, false, false, null, false);
                var ops = state.Ops.Where(op => op.kind is "set-prop" or "set-mod" or "revert-mod" or "add-components" or "swap-prefab").Concat(state.Replaces).ToList();
                var pairMap = state.Pairs.ToDictionary(kv => kv.Key, kv => kv.Value.Unity, StringComparer.Ordinal);
                LastSyncMs = sw.Elapsed.TotalMilliseconds;
                return new SyncPlanResult
                {
                    ok = true, ops = ops, members = state.Members,
                    designNodes = !string.IsNullOrEmpty(componentRoot) ? new List<DesignLinkNode>() : InProcessSource.CollectDesignLinks(doc, pairMap),
                    facts = state.Facts, suppressed = state.Suppressed.Where(s => s.kind == "claimed").ToList(),
                    faults = state.Faults, writtenAdd = state.WrittenAdd, writtenRemove = state.WrittenRemove,
                    shared = state.Shared, resolved = state.TargetGraph.ResolvedObjects,
                };
            }
            catch (Exception ex) { LastSyncMs = sw.Elapsed.TotalMilliseconds; return new SyncPlanResult { ok = false, error = ex.Message }; }
        }
    }
}
