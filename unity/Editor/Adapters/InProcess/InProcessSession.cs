using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RoundtripCore;
using Map = System.Collections.Generic.Dictionary<string, object>;
using Object = UnityEngine.Object;

namespace F2U.InProcess
{
    sealed class StatusResult
    {
        public bool ok; public string error, fileKey;
        public Doc doc;
        public Dictionary<string, object> kinds = new Dictionary<string, object>(StringComparer.Ordinal);
    }

    sealed class TreeResult
    {
        public bool ok; public string error;
        public List<TreeNode> nodes = new List<TreeNode>();
        public List<PrefabConflict> conflicts = new List<PrefabConflict>();
    }

    sealed class FieldsResult
    {
        public bool ok; public string error, key;
        public List<Field> fields = new List<Field>();
        public CompInfo components;
        public Dictionary<string, object> facts;
        public List<SuppressedEntry> suppressed = new List<SuppressedEntry>();
        public List<FaultEntry> faults = new List<FaultEntry>();
        public SwapInfo swap;
    }

    sealed class PreviewResult
    {
        public bool ok; public string error;
        public PreviewAnswer preview;
        public AddPlan addPlan;
    }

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
        public SyncPlanResult CachedSync;
    }

    sealed class AnchorBuild
    {
        public readonly string Id; public string Parent, From; public List<SourceName> Names;
        public AnchorBuild(string id) { Id = id; }
    }

    sealed class SourceProjection
    {
        public string DocPath, RulesFp, ComponentRoot;
        public long Stamp, Size;
        public bool AddMode, HasSceneSeeds;
        public RuleCtx Rules;
        public PlacementResult Placement;
        public HashSet<string> DocKeys = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> Seeds = new HashSet<string>(StringComparer.Ordinal);
        public HashSet<string> RecordSeeds = new HashSet<string>(StringComparer.Ordinal);
        public Dictionary<string, DesignEntry> EntryById = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
        public Dictionary<string, DesignEntry> MasterEntries = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
        public Dictionary<string, SourceNodeInput> NodeById = new Dictionary<string, SourceNodeInput>(StringComparer.Ordinal);
        public Dictionary<string, string> SpecOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        public HashSet<string> ComponentKeys = new HashSet<string>(StringComparer.Ordinal);
        public Dictionary<string, DesignEntry> BaseEntryById = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
        public List<SourceNodeInput> SourceNodes = new List<SourceNodeInput>();
        public Dictionary<string, string> Paired = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> RefPairs = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<(string Field, string Prop), Dictionary<string, List<string>>> SiblingProps =
            new Dictionary<(string, string), Dictionary<string, List<string>>>();
    }

    static class InProcessSession
    {
        static (int Version, string DocPath, long Stamp, long Size, PlanState State)? InspectCache;
        static (int Version, string DocPath, long Stamp, long Size, bool IncludeInternal, List<TreeNode> Nodes, List<PrefabConflict> Conflicts)? TreeCache;
        static readonly Dictionary<string, SourceProjection> SourceCache = new Dictionary<string, SourceProjection>(StringComparer.Ordinal);
        static readonly Dictionary<string, PlanState> PlanCache = new Dictionary<string, PlanState>(StringComparer.Ordinal);

        internal static double LastTreeMs, LastFieldsMs, LastSyncMs;
        internal static string LastBuildTiming = "";
        internal static string LastSyncTiming = "";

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

        internal static void ClearCaches()
        {
            InProcessSource.ClearCaches();
            UnityTargetGraph.ClearCaches();
            SourceCache.Clear();
            PlanCache.Clear();
            InspectCache = null;
            TreeCache = null;
        }

        internal static void Invalidate(IEnumerable<string> paths)
        {
            if (paths == null) return;
            InspectCache = null;
            TreeCache = null;
            PlanCache.Clear();
            UnityTargetGraph.Invalidate(paths);
            InProcessSource.Invalidate(paths);
        }

        static ulong HashAdd(ulong h, string s)
        {
            if (s != null) for (var i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
            h ^= 31; h *= 1099511628211UL;
            return h;
        }

        static string ComputeRulesFingerprint(PlanInput input)
        {
            ulong h = 14695981039346656037UL;
            h = HashAdd(h, input.ComponentRoot);
            h = HashAdd(h, input.RefreshMaster);
            h = HashAdd(h, input.PlanMaster ? "1" : "0");
            foreach (var t in input.Tables)
            {
                h = HashAdd(h, "T:" + t.Count);
                foreach (var r in t) for (var i = 0; i < r.Length; i++) h = HashAdd(h, r[i]);
            }
            h = HashAdd(h, "R:" + input.Records.Count);
            foreach (var r in input.Records) for (var i = 0; i < r.Length; i++) h = HashAdd(h, r[i]);
            foreach (var g in input.GeneratedComponents.OrderBy(x => x, StringComparer.Ordinal)) h = HashAdd(h, g);
            foreach (var m in input.Made.OrderBy(x => x, StringComparer.Ordinal)) h = HashAdd(h, m);
            foreach (var d in input.DetachedNodes) h = HashAdd(h, d);
            foreach (var e in input.ExpandedKeys) h = HashAdd(h, e);
            if (input.PrefabSlots.Count > 0)
                foreach (var kv in input.PrefabSlots.OrderBy(x => x.Key, StringComparer.Ordinal))
                { h = HashAdd(h, kv.Key); foreach (var s in kv.Value) h = HashAdd(h, s); }
            if (input.ComponentSlots != null) foreach (var s in input.ComponentSlots) h = HashAdd(h, s);
            if (input.AdditiveTypes != null) foreach (var s in input.AdditiveTypes) h = HashAdd(h, s);
            if (input.CompanionWrites != null)
                foreach (var cw in input.CompanionWrites)
                { h = HashAdd(h, cw.Script); h = HashAdd(h, cw.Field); if (cw.Paths != null) foreach (var p in cw.Paths) h = HashAdd(h, p); }
            return h.ToString("x16");
        }

        static string ComputeWrittenFingerprint(List<(string Source, string Target, string Property)> written)
        {
            if (written == null || written.Count == 0) return "0";
            ulong h = 14695981039346656037UL;
            for (var i = 0; i < written.Count; i++)
            {
                h = HashAdd(h, written[i].Source);
                h = HashAdd(h, written[i].Target);
                h = HashAdd(h, written[i].Property);
            }
            return written.Count + ":" + h.ToString("x16");
        }

        internal static StatusResult GetStatus(Workspace ws, bool refresh)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var input = ws != null ? ws.ReadPlanInput() : new PlanInput();
                if (input.Docs.Count == 0) return new StatusResult { ok = true, kinds = DesignDocument.Declarations() };
                var d = InProcessSource.LoadDoc(input.Docs[0], Kernel.WorkDirectory, refresh);
                var doc = new Doc
                {
                    source = d.SourcePath, id = d.DocumentId, name = d.Name, assetDir = d.AssetDir,
                    pages = d.Pages.Where(pg => !pg.InternalOnly).Select(pg => new DesignPage { id = pg.Id, name = pg.Name, roots = new List<string>(pg.Roots) }).ToList(),
                    frames = d.Frames.Select(f => new Frame { id = f.Id, name = f.Name, sketch = new Sketch { w = (float)f.W, h = (float)f.H } }).ToList(),
                };
                return new StatusResult { ok = true, doc = doc, fileKey = d.NoIdentity ? null : d.FileKey, kinds = DesignDocument.Declarations() };
            }
            catch (Exception ex) { return new StatusResult { ok = false, error = ex.Message }; }
            finally { Kernel.RecordInProcess("status", sw.ElapsedMilliseconds); }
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

        static SourceProjection GetOrBuildProjection(
            DesignDocument doc, RuleCtx rCtx, PlanInput input, List<DesignEntry> entries,
            bool addMode, PlacementResult placement, string rulesFp, out double msPlace, out double msSource)
        {
            var canCache = !addMode && placement == null;
            var cacheKey = canCache ? $"{doc.SourcePath}|{doc.StampTicks}|{doc.FileSize}|{rulesFp}|{input.ComponentRoot ?? ""}" : null;
            if (cacheKey != null && SourceCache.TryGetValue(cacheKey, out var cachedProj))
            {
                msPlace = 0;
                msSource = 0;
                return cachedProj;
            }

            var sw = Stopwatch.StartNew();
            placement ??= Placement.ResolvePlacement(InProcessSource.ToPlacementInput(doc, rCtx, input, entries));
            msPlace = sw.Elapsed.TotalMilliseconds;
            var s0 = msPlace;

            var proj = new SourceProjection
            {
                DocPath = doc.SourcePath, Stamp = doc.StampTicks, Size = doc.FileSize,
                RulesFp = rulesFp, ComponentRoot = input.ComponentRoot, AddMode = addMode,
                Rules = rCtx, Placement = placement,
            };
            foreach (var e in entries)
            {
                proj.EntryById[e.Names[0].Key] = e;
                foreach (var nm in e.Names) proj.DocKeys.Add(nm.Key);
                if (!string.IsNullOrEmpty(e.ComponentSet)) proj.DocKeys.Add(e.ComponentSet);
            }
            foreach (var r in rCtx.Rows)
            {
                if (r.Target.Family == "unity" && !string.IsNullOrEmpty(r.Target.Address) && proj.DocKeys.Contains(r.Key))
                {
                    proj.Seeds.Add(r.Target.Address);
                    if (r.Table == rCtx.RecordTable) proj.RecordSeeds.Add(r.Target.Address);
                    if (UnityTargetGraph.TryParseGid(r.Target.Address, out var gt, out _, out _, out _) && gt == 2)
                        proj.HasSceneSeeds = true;
                }
            }
            if (!addMode)
                foreach (var m in input.Made)
                {
                    proj.Seeds.Add(m);
                    if (UnityTargetGraph.TryParseGid(m, out var gt, out _, out _, out _) && gt == 2)
                        proj.HasSceneSeeds = true;
                }

            var defPrefixes = new Dictionary<DesignEntry, string>();
            DesignEntry MemberOfDef(DesignEntry def, SourceNameEntry n)
            {
                var rel = DesignDocument.RelOf(n);
                if (rel == null) return null;
                if (rel.Length == 0) return def;
                if (!defPrefixes.TryGetValue(def, out var prefix))
                {
                    var semi = def.Address.IndexOf(';');
                    prefix = (semi >= 0 ? def.Address.Substring(0, semi) : def.Address) + ";";
                    defPrefixes[def] = prefix;
                }
                return def.FindInScope(prefix + rel);
            }
            bool Defines(DesignEntry e, SourceNameEntry n) =>
                n.At == "own" || n.At == "only" || (n.At == "component" && n.Token != null && doc.Authoritative.TryGetValue(n.Token, out var def) && MemberOfDef(def, n) == e);

            var anchors = new List<AnchorBuild>();
            var masterLinks = new Dictionary<string, (string Id, DesignEntry Entry, AnchorBuild Anchor)>(StringComparer.Ordinal);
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
                    { link = (own.Address, own, null); masterLinks[n.Key] = link; proj.MasterEntries[link.Id] = own; }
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
                        masterLinks[n.Key] = link; proj.MasterEntries[anchor.Id] = entry; proj.SpecOwner[n.Key] = anchor.Id; anchors.Add(anchor);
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
            if (!addMode)
                foreach (var cw in input.CompanionWrites)
                {
                    if (cw.Script == null || cw.Field == null || cw.Paths == null || cw.Paths.Length <= 1) continue;
                    var key = (cw.Field, cw.Paths[0]);
                    if (!proj.SiblingProps.TryGetValue(key, out var prov)) proj.SiblingProps[key] = prov = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    prov[cw.Script] = cw.Paths.Skip(1).ToList();
                }

            foreach (var r in rCtx.Rows)
            {
                if (r.Table == rCtx.RecordTable || !WholeRow(r)) continue;
                if (r.Target.Family == "unity")
                {
                    if (!proj.RefPairs.ContainsKey(r.Key)) proj.RefPairs[r.Key] = r.Target.Address;
                    if (!proj.Paired.ContainsKey(r.Key) && UnityTargetGraph.IsPrefabAsset(r.Target.Address))
                        proj.Paired[r.Key] = r.Target.Address;
                }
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
                    if (nm.At == "component") proj.ComponentKeys.Add(nm.Key);
                    if (nm.At == "own" || nm.At == "only" || (!addMode && nm.At == "component" && Defines(e, nm)))
                        if (!proj.SpecOwner.ContainsKey(nm.Key)) proj.SpecOwner[nm.Key] = sid;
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
                DesignEntry frameMaster = slot != null && proj.MasterEntries.TryGetValue(slot, out var sm) ? sm
                    : own != null && proj.MasterEntries.TryGetValue(own, out var om) ? om : null;
                if (placedM == e) from = own;
                else if (isInstance && mounted) proto = own;
                else if (isInstance && token != null)
                {
                    if (frameMaster == null) from = own ?? from;
                    var swapped = !placement.InheritedBy.ContainsKey(e.Id) && (e.WasComponent != null || e.Swapped || (frameMaster?.Component != null && frameMaster.Component != e.Component));
                    if (swapped && own != null)
                    { if (own != from) proto = own; if (proj.MasterEntries.TryGetValue(own, out var ome)) frameMaster = ome; }
                }
                else if (isInstance) from = addMode ? (slot ?? own) : own;
                else if (addMode) from = slot ?? own;

                if (from != null || proto != null) proj.BaseEntryById[sid] = frameMaster;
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

                var facts = neededFields.Count == 0 ? null : new Dictionary<string, SourceFact>(neededFields.Count, StringComparer.Ordinal);
                foreach (var f in neededFields)
                    if (DesignDocument.TryReadField(doc, e, f, out var val, out var syn))
                    {
                        var origin = !addMode && baseNode != null ? DesignDocument.OriginOf(doc, e, baseNode, null, f, syn) : "own";
                        facts[f] = SourceFact.Set(Json.ToCore(val), origin == "inherited" || origin == "synthetic", f.StartsWith("transform.", StringComparison.Ordinal) || f == "size.x" || f == "size.y");
                    }

                var parentId = e.Parent != null && (!addMode || rootSet.Contains(e.Parent)) ? e.Parent.Names[0].Key : null;
                var sNode = new SourceNodeInput(sid, parentId, e.Parent != null ? e.ChildIndex : rootIndex++, from, proto, names, facts,
                    inserted: mounted || (!addMode && enc != null && slot == null && doc.ReadSlotContentId(enc) != null));
                proj.SourceNodes.Add(sNode);
                proj.NodeById[sid] = sNode;
            }
            foreach (var a in anchors)
            {
                proj.ComponentKeys.Add(a.Names[0].Key);
                var finalized = new SourceNodeInput(a.Id, a.Parent, 0, a.From, names: a.Names, anchor: true);
                proj.SourceNodes.Add(finalized);
                proj.NodeById[finalized.Id] = finalized;
            }
            msSource = sw.Elapsed.TotalMilliseconds - s0;
            if (cacheKey != null)
            {
                if (SourceCache.Count > 8) SourceCache.Clear();
                SourceCache[cacheKey] = proj;
            }
            return proj;
        }

        internal static PlanState BuildTopology(
            DesignDocument doc, RuleCtx rCtx, PlanInput input, List<DesignEntry> entries,
            bool trust, bool targetsOnly, string intoGid, bool addMode, PlacementResult placement = null)
        {
            var tSw = Stopwatch.StartNew();
            var rulesFp = ComputeRulesFingerprint(input);
            var proj = GetOrBuildProjection(doc, rCtx, input, entries, addMode, placement, rulesFp, out var msPlace, out var msSrcProj);
            rCtx = proj.Rules;
            var tTarget0 = tSw.Elapsed.TotalMilliseconds;

            var targetGraph = new UnityTargetGraph();
            if (!string.IsNullOrEmpty(intoGid))
            {
                var allSeeds = new HashSet<string>(proj.Seeds, StringComparer.Ordinal) { intoGid };
                targetGraph.LoadFromSeeds(allSeeds, collectLocks: addMode || !trust);
            }
            else
            {
                targetGraph.LoadFromSeeds(proj.Seeds, collectLocks: addMode || !trust);
            }
            if (!string.IsNullOrEmpty(intoGid) && !targetGraph.Nodes.ContainsKey(intoGid))
                targetGraph.Nodes[intoGid] = new TargetNodeInput(intoGid, null, 0, null, new Dictionary<string, string>(StringComparer.Ordinal), true);
            var msTarget = tSw.Elapsed.TotalMilliseconds - tTarget0;

            string planKey = null;
            if (!addMode && string.IsNullOrEmpty(intoGid) && !targetGraph.HasLiveSceneObject)
            {
                var depGuids = proj.HasSceneSeeds
                    ? targetGraph.LoadedGuids.Concat(proj.RecordSeeds).Distinct(StringComparer.OrdinalIgnoreCase)
                    : (IEnumerable<string>)targetGraph.LoadedGuids;
                var depSig = UnityTargetGraph.DepHashSignature(depGuids);
                var writtenFp = ComputeWrittenFingerprint(input.WrittenOverrides);
                planKey = $"{doc.SourcePath}|{doc.StampTicks}|{doc.FileSize}|{rulesFp}|{writtenFp}|{depSig}|{(trust ? 1 : 0)}|{(targetsOnly ? 1 : 0)}|{input.ComponentRoot ?? ""}";
                if (PlanCache.TryGetValue(planKey, out var cachedPlan))
                {
                    LastBuildTiming = $"CACHE_HIT add={addMode} trust={trust} targetsOnly={targetsOnly} docNodes={entries.Count} loadedGuids={targetGraph.LoadedGuids.Count} target={msTarget:F1}ms total={tSw.Elapsed.TotalMilliseconds:F1}ms";
                    return cachedPlan;
                }
            }

            var tSrcEmit0 = tSw.Elapsed.TotalMilliseconds;
            var state = new PlanState
            {
                Doc = doc, Rules = rCtx, TargetGraph = targetGraph, Placement = proj.Placement,
                SourceNodes = proj.SourceNodes, EntryById = proj.EntryById, MasterEntries = proj.MasterEntries,
                NodeById = proj.NodeById, SpecOwner = proj.SpecOwner, ComponentKeys = proj.ComponentKeys,
                BaseEntryById = proj.BaseEntryById,
            };

            bool IsMemberTarget(string key, string target)
            {
                if (!state.ComponentKeys.Contains(key) || !UnityTargetGraph.TryParseGid(target, out var type, out var guid, out _, out _) || type != 1) return false;
                if (!proj.Paired.TryGetValue(key, out var root)) return true;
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
                if (!proj.DocKeys.Contains(r.Key) && !state.ComponentKeys.Contains(r.Key)) continue;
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
                if (!addMode && proj.SiblingProps.TryGetValue((attr, r.Property), out var prov))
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
                foreach (var s in proj.RecordSeeds)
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
            var refPairs = proj.RefPairs;

            SlotIntent Evaluate(SlotCandidate cand) =>
                addMode || cand.Intent.IsUnset || cand.Target.Node == null || !state.EntryById.TryGetValue(cand.Origins[0].Source, out var entry)
                    ? cand.Intent : SlotIntent.Set(Json.ToCore(InProcessSource.Quantize(InProcessSource.EvaluateValue(entry, cand.Origins[0].Field, refPairs, state))));

            var syntheticDecls = new Dictionary<(string Source, string Field), string[]>();
            var recordTargets = new HashSet<string>(records.Select(x => x.Target), StringComparer.Ordinal);
            var msSource = msSrcProj + (tSw.Elapsed.TotalMilliseconds - tSrcEmit0);
            var tCore0 = tSw.Elapsed.TotalMilliseconds;
            ReconcileResult result;
            double msTopo = 0, msLayout = 0, msArb = 0;
            if (addMode)
            {
                result = Slots.Reconcile(new TopologyInput(state.SourceNodes), targetInput, kernelTables, ownership, policy, Evaluate);
                msTopo = tSw.Elapsed.TotalMilliseconds - tCore0;
            }
            else
            {
                var topo = Topology.ResolveTopology(new TopologyInput(state.SourceNodes), targetInput, kernelTables, ownership, policy);
                msTopo = tSw.Elapsed.TotalMilliseconds - tCore0;
                var tLay0 = tSw.Elapsed.TotalMilliseconds;
                var filtered = InProcessSource.DefaultLayouts(doc, state, topo, rCtx, syntheticDecls, out var layoutPuts, out var layoutFaults);
                msLayout = tSw.Elapsed.TotalMilliseconds - tLay0;
                var tArb0 = tSw.Elapsed.TotalMilliseconds;
                var arb = Slots.ArbitrateSlots(filtered, Evaluate);
                msArb = tSw.Elapsed.TotalMilliseconds - tArb0;
                result = new ReconcileResult(
                    topo.Pairs, topo.Creates, topo.Replaces, arb.Puts.Concat(layoutPuts).ToList(), arb.Clears, topo.Absorbed,
                    CanonicalJson.ByCanon(topo.Suppressed.Concat(arb.Suppressed), CanonicalJson.Stringify),
                    CanonicalJson.ByCanon(topo.Faults.Concat(arb.Faults).Concat(layoutFaults), CanonicalJson.Stringify),
                    topo.Needs, topo.Excluded, topo.Passed);
            }
            var tLow0 = tSw.Elapsed.TotalMilliseconds;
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
            var msLower = tSw.Elapsed.TotalMilliseconds - tLow0;
            LastBuildTiming = $"add={addMode} trust={trust} targetsOnly={targetsOnly} docNodes={entries.Count} srcNodes={state.SourceNodes.Count} loadedGuids={state.TargetGraph.LoadedGuids.Count} tgtNodes={state.TargetGraph.Nodes.Count} place={msPlace:F1}ms target={msTarget:F1}ms source={msSource:F1}ms topo={msTopo:F1}ms layout={msLayout:F1}ms arb={msArb:F1}ms lower={msLower:F1}ms total={tSw.Elapsed.TotalMilliseconds:F1}ms";
            if (planKey != null)
            {
                if (PlanCache.Count > 16) PlanCache.Clear();
                PlanCache[planKey] = state;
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

        internal static TreeResult GetTree(Workspace ws, bool refresh, bool includeInternal)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var input = ws != null ? ws.ReadPlanInput() : new PlanInput();
                if (input.Docs.Count == 0) return new TreeResult { ok = false, error = "No active document" };
                var doc = InProcessSource.LoadDoc(input.Docs[0], Kernel.WorkDirectory, refresh);
                var version = ws != null ? ws.WorkspaceVersion : -1;
                if (!refresh && version >= 0 && TreeCache is var tc && tc.HasValue &&
                    tc.Value.Version == version && tc.Value.DocPath == doc.SourcePath && tc.Value.Stamp == doc.StampTicks &&
                    tc.Value.Size == doc.FileSize && tc.Value.IncludeInternal == includeInternal)
                    return new TreeResult { ok = true, nodes = tc.Value.Nodes, conflicts = tc.Value.Conflicts };

                var state = GetOrBuildInspectPlan(doc, input, ws, refresh);
                var conflicts = new List<PrefabConflict>();
                foreach (var f in state.Faults)
                {
                    if (f.kind != "conflict" || f.targets == null || f.targets.Count == 0 || f.source == null ||
                        !state.NodeById.TryGetValue(f.source, out var master) || !master.Anchor) continue;
                    var key = master.Names[0].Key;
                    var example = doc.All.FirstOrDefault(e => !e.Internal && e.Names.Any(n => n.Key == key));
                    if (example == null) continue;
                    var label = string.Join(" / ", new[] { example.Name, InProcessSource.DefOf(doc, key)?.Name }.Where(s => !string.IsNullOrEmpty(s)));
                    conflicts.Add(new PrefabConflict { key = key, label = label, targets = new List<string>(f.targets) });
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
                return new TreeResult { ok = true, nodes = nodes, conflicts = conflicts };
            }
            catch (Exception ex) { return new TreeResult { ok = false, error = ex.Message }; }
            finally { LastTreeMs = sw.Elapsed.TotalMilliseconds; Kernel.RecordInProcess("tree", sw.ElapsedMilliseconds); }
        }

        internal static FieldsResult GetFields(Workspace ws, string nodeId, bool sourceOnly, bool refresh)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var input = ws != null ? ws.ReadPlanInput() : new PlanInput();
                if (input.Docs.Count == 0) return new FieldsResult { ok = false, error = "No active document" };
                var doc = InProcessSource.LoadDoc(input.Docs[0], Kernel.WorkDirectory, refresh);
                var rCtx = ParseRules(input);
                if (nodeId == null || !doc.ById.TryGetValue(nodeId, out var e))
                    return new FieldsResult { ok = false, error = $"node {nodeId} not found" };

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
                        fn.TryGetValue("family", out var famObj); fn.TryGetValue("style", out var styObj);
                        var parts = new[] { famObj as string, styObj as string }.Where(x => !string.IsNullOrEmpty(x)).ToArray();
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
                return new FieldsResult
                {
                    ok = true, key = sid, fields = fields, components = InProcessTarget.ComponentsOf(e, rCtx).ToCompInfo(),
                    facts = !sourceOnly && plan.Facts.TryGetValue(sid, out var fx) ? fx : null,
                    suppressed = suppressed, faults = faults,
                    swap = !sourceOnly ? InProcessTarget.SwapOf(plan, plan.Replaces.FirstOrDefault(r => r.seed == sid), suppressed, faults) : null,
                };
            }
            catch (Exception ex) { return new FieldsResult { ok = false, error = ex.Message }; }
            finally { LastFieldsMs = sw.Elapsed.TotalMilliseconds; Kernel.RecordInProcess("fields", sw.ElapsedMilliseconds); }
        }

        static List<(string key, string label, List<List<object>> rows)> BuildRefs(
            DesignEntry e, (string Path, object Value, string Kind, bool Synthetic) c, RuleCtx rCtx)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (c.Kind == "ref.component" && e.Component != null) keys.Add("asset:" + e.Component);
            if (c.Kind == "font.name" && c.Value is Map fm)
            {
                fm.TryGetValue("family", out var famObj); fm.TryGetValue("style", out var styObj);
                keys.Add($"font:{famObj as string ?? ""}/{styObj as string ?? ""}");
            }
            if (c.Kind == "paints" && c.Value is List<object> ps)
                foreach (var p in ps)
                    if (DesignDocument.PaintImageHash(p) is string h) keys.Add("image:" + h);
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
                var msInput = sw.Elapsed.TotalMilliseconds;
                var doc = InProcessSource.LoadDoc(ws.CurrentDoc, Kernel.WorkDirectory, false);
                var entries = !string.IsNullOrEmpty(componentRoot) ? InProcessSource.ComponentSubtree(doc, componentRoot) : doc.All.Where(e => !e.Internal).ToList();
                input = InProcessTarget.ApplyMasterRequest(input, entries);
                var msRulesPrep = sw.Elapsed.TotalMilliseconds - msInput;
                var tBuild0 = sw.Elapsed.TotalMilliseconds;
                var state = BuildTopology(doc, ParseRules(input), input, entries, false, false, null, false);
                var buildInfo = LastBuildTiming;
                var msBuild = sw.Elapsed.TotalMilliseconds - tBuild0;
                var tPost0 = sw.Elapsed.TotalMilliseconds;
                if (state.CachedSync == null)
                {
                    var ops = state.Ops.Where(op => op.kind is "set-prop" or "set-mod" or "revert-mod" or "add-components" or "swap-prefab").Concat(state.Replaces).ToList();
                    var pairMap = state.Pairs.ToDictionary(kv => kv.Key, kv => kv.Value.Unity, StringComparer.Ordinal);
                    state.CachedSync = new SyncPlanResult
                    {
                        ok = true, ops = ops, members = state.Members,
                        designNodes = !string.IsNullOrEmpty(componentRoot) ? new List<DesignLinkNode>() : InProcessSource.CollectDesignLinks(doc, pairMap),
                        facts = state.Facts, suppressed = state.Suppressed.Where(s => s.kind == "claimed").ToList(),
                        faults = state.Faults, writtenAdd = state.WrittenAdd, writtenRemove = state.WrittenRemove,
                        shared = state.Shared, resolved = state.TargetGraph.ResolvedObjects,
                    };
                }
                var msPost = sw.Elapsed.TotalMilliseconds - tPost0;
                LastSyncMs = sw.Elapsed.TotalMilliseconds;
                LastSyncTiming = $"input={msInput:F1}ms prep={msRulesPrep:F1}ms build={msBuild:F1}ms post={msPost:F1}ms total={LastSyncMs:F1}ms [{buildInfo}]";
                return state.CachedSync;
            }
            catch (Exception ex) { LastSyncMs = sw.Elapsed.TotalMilliseconds; LastSyncTiming = "ERR " + ex.Message; return new SyncPlanResult { ok = false, error = ex.Message }; }
        }
    }
}
