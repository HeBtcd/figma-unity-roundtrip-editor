using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using RoundtripCore;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace F2U.InProcess
{
    readonly struct CompChoice
    {
        public readonly string Kind, Key, Unity;
        public readonly List<string[]> Rows;
        public CompChoice(string kind, string key, string unity, List<string[]> rows)
        { Kind = kind; Key = key; Unity = unity; Rows = rows; }

        public CompInfo ToCompInfo() => new CompInfo
        {
            kind = Kind, key = Key, unity = Unity,
            rows = Rows.Select(r => r.Cast<object>().ToList()).ToList(),
        };
    }

    static class InProcessTarget
    {
        internal static CompChoice ComponentsOf(DesignEntry e, RuleCtx rCtx)
        {
            foreach (var n in e.Names)
            {
                if (!rCtx.ByKey.TryGetValue(n.Key, out var all)) continue;
                var matches = all.Where(r => InProcessSession.WholeRow(r) &&
                    (r.Target.IsNone || r.Target.IsPass ||
                     (n.At == "component" && DesignDocument.RelOf(n) == "" && r.Target.Family == "unity" && UnityTargetGraph.IsPrefabAsset(r.Target.Address)) ||
                     (r.Target.Family == "type" && InProcessSession.TargetText(r) != "type:1"))).ToList();
                if (matches.Count == 0) continue;
                var bestTable = matches.Min(r => r.Table);
                var best = matches.Where(r => r.Table == bestTable).ToList();
                var none = best.FirstOrDefault(r => r.Target.IsNone);
                if (none != null) return new CompChoice("none", n.Key, null, new List<string[]> { none.Raw });
                var pass = best.FirstOrDefault(r => r.Target.IsPass);
                if (pass != null) return new CompChoice("pass", n.Key, null, new List<string[]> { pass.Raw });
                if (n.At == "component" && DesignDocument.RelOf(n) == "")
                {
                    var obj = best.FirstOrDefault(r => r.Target.Family == "unity" && UnityTargetGraph.IsPrefabAsset(r.Target.Address));
                    if (obj != null) return new CompChoice("object", n.Key, obj.Target.Address, new List<string[]> { obj.Raw });
                }
                var types = best.Where(r => r.Target.Family == "type" && InProcessSession.TargetText(r) != "type:1").ToList();
                if (types.Count > 0) return new CompChoice("types", n.Key, null, types.Select(r => r.Raw).ToList());
            }
            return new CompChoice("types", null, null, new List<string[]>());
        }

        internal static string ParseTypeScript(string typeAddr) =>
            TypeAddrPure.TryParse(typeAddr, out _, out var script, out _, out _) ? script : null;

        internal static SwapInfo SwapOf(PlanState state, TargetOp replacement, IEnumerable<SuppressedEntry> reasons, IEnumerable<FaultEntry> issues)
        {
            if (replacement != null) return replacement.BuildSwapInfo(owned: true);
            var mismatch = issues.FirstOrDefault(f => f.kind == "mismatch");
            if (mismatch == null || !reasons.Any(s => s.kind == "non-owned-swap")) return null;
            UnityTargetGraph.TryParseGid(mismatch.master, out var mt, out var mg, out _, out _);
            return new SwapInfo
            {
                from = mismatch.target != null ? state.TargetGraph.OwnerFromOf(mismatch.target) : null,
                to = mismatch.master, toAssetGuid = mt == 1 ? mg : null, owned = false,
            };
        }

        internal static PlanInput ApplyMasterRequest(PlanInput input, IReadOnlyList<DesignEntry> entries)
        {
            if (string.IsNullOrEmpty(input.RefreshMaster) || string.IsNullOrEmpty(input.ComponentRoot)) return input;
            var key = input.ComponentRoot;
            if (!input.GeneratedComponents.Contains(key))
                throw new InvalidOperationException("Missing generated master binding");
            if (!UnityTargetGraph.TryParseGid(input.RefreshMaster, out _, out var guid, out _, out _))
                throw new InvalidOperationException("Missing or ambiguous generated master: " + key);
            var matching = input.Tables.Where(rows => rows.Any(r =>
                InProcessSession.WholeRow(r) && r[0] == key && r[2] == input.RefreshMaster)).ToList();
            if (matching.Count != 1)
                throw new InvalidOperationException("Missing or ambiguous generated master: " + key);
            var group = matching[0];
            var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in group)
            {
                if (!InProcessSession.WholeRow(r)) continue;
                var name = r[0]; var target = r[2];
                if (!UnityTargetGraph.TryParseGid(target, out _, out var tg, out _, out _) || tg != guid ||
                    bindings.ContainsKey(name) || !ids.Add(target))
                    throw new InvalidOperationException("Invalid master member: " + name);
                bindings[name] = target;
            }
            var copy = input.CloneFor(stripRecords: true);
            copy.Tables.Remove(group);
            copy.GeneratedComponents.Remove(key);
            copy.WrittenOverrides = input.WrittenOverrides
                .Where(w => UnityTargetGraph.TryParseGid(w.Target, out _, out var wg, out _, out _) && wg == guid).ToList();
            if (!input.PlanMaster)
                foreach (var e in entries)
                {
                    var name = e.Names.FirstOrDefault(n => n.Token == key)?.Key;
                    if (name != null && bindings.TryGetValue(name, out var tgt))
                    { copy.Records.Add(new[] { e.Address, "", tgt, "" }); copy.Made.Add(tgt); }
                }
            return copy;
        }

        internal static void LowerOutputs(
            PlanState state, Dictionary<string, string> refPairs, string refreshMaster,
            Dictionary<(string Source, string Field), string[]> syntheticDecls,
            HashSet<string> made, HashSet<string> recordTargets)
        {
            var rCtx = state.Rules;
            var ownerOf = state.TargetGraph.PartOwner;
            var waiting = new HashSet<string>(StringComparer.Ordinal);

            RuleRow FindDecl(string sid, string field, string target, string prop)
            {
                if (!state.NodeById.TryGetValue(sid, out var sn)) return null;
                foreach (var n in sn.Names)
                {
                    foreach (var pfx in new[] { "=", "./src:", "./", "" })
                    {
                        var tgt = pfx == "" ? "." : (pfx == "./" ? (target.StartsWith("type:", StringComparison.Ordinal) ? "./" + target : null) : pfx + target);
                        if (tgt != null && rCtx.DeclSource.TryGetValue(n.Key + "\0" + field + "\0" + tgt + "\0" + prop, out var row)) return row;
                    }
                    if (!rCtx.ByKey.TryGetValue(n.Key, out var rows)) continue;
                    var exact = rows.FirstOrDefault(r => r.Table != rCtx.RecordTable &&
                        (r.Field == field || (r.Field.Length == 0 && field == InProcessSource.SelfField)) &&
                        (r.Target.Address == target || r.Target.Family == "type") && r.Property == prop);
                    if (exact != null) return exact;
                    var viaPart = rows.FirstOrDefault(r => r.Table != rCtx.RecordTable &&
                        (r.Field == field || (r.Field.Length == 0 && field == InProcessSource.SelfField)) &&
                        r.Target.Family == "unity" && ownerOf.TryGetValue(target, out var to) &&
                        ((ownerOf.TryGetValue(r.Target.Address, out var ro) && ro == to) ||
                         (state.TargetGraph.Nodes.TryGetValue(to, out var tn) &&
                          tn.Parts.TryGetValue("src:" + r.Target.Address, out var mapped) && mapped == target)));
                    if (viaPart != null) return viaPart;
                }
                return null;
            }

            void Emit(SlotTarget target, string prop, IReadOnlyList<SlotOrigin> by, object value, bool clear)
            {
                if (target.Node == null) { if (target.Seed != null) waiting.Add(target.Seed); return; }
                if (!clear && !string.IsNullOrEmpty(refreshMaster) && target.Node == refreshMaster && prop == "m_Name") return;
                var origin = by.FirstOrDefault(o => state.EntryById.ContainsKey(o.Source)) ?? by[0];
                var sid = origin.Source; var field = origin.Field;
                var isLayout = !clear && InProcessSource.DefaultLayoutFieldByAttr.TryGetValue(prop, out var lf) && lf == field;
                List<object> declaredList; string opField;
                if (isLayout && syntheticDecls.TryGetValue((sid, field), out var synDecl))
                {
                    declaredList = new List<object> { synDecl[0], synDecl[1], synDecl[2], synDecl[3] };
                    opField = synDecl[1];
                }
                else
                {
                    var decl = FindDecl(sid, field, target.Node, prop);
                    if (decl == null)
                    { state.Faults.Add(new FaultEntry { kind = "undeclared", source = sid, field = field, target = target.Node, property = prop }); return; }
                    declaredList = new List<object> { decl.Key, decl.Field, decl.Raw[2], decl.Property };
                    opField = decl.Field.Length == 0 ? field : decl.Field;
                }
                if (!clear && by.Count == 1 && field == InProcessSource.SelfField && !state.Pairs.ContainsKey(sid))
                { waiting.Add(sid); return; }
                var derived = !string.IsNullOrEmpty(state.TargetGraph.OwnerFromOf(target.Node));
                if (clear && !derived)
                { state.Faults.Add(new FaultEntry { kind = "unlowered-clear", source = sid, field = field, target = target.Node, property = prop }); return; }
                var owner = ownerOf.TryGetValue(target.Node, out var ow) ? ow : target.Node;
                var isManaged = made.Contains(owner) || recordTargets.Contains(owner);
                var composite = !clear && !derived && field == "opacity" && prop == "opacity" && isManaged;
                var outVal = clear ? null : isLayout ? value : InProcessSource.Quantize(value);

                List<object> box = null; FrameBox frame = null;
                if (!clear && !isLayout && (field.StartsWith("transform.", StringComparison.Ordinal) || field.StartsWith("size.", StringComparison.Ordinal)) &&
                    state.EntryById.TryGetValue(sid, out var srcEntry))
                {
                    var isAssetRoot = state.TargetGraph.Nodes.TryGetValue(owner, out var ownerNode) && ownerNode.Parent == null && recordTargets.Contains(owner);
                    var parentEntry = isAssetRoot ? null : srcEntry.Parent;
                    if (parentEntry != null && parentEntry.HasSize)
                        box = new List<object> { InProcessSource.Quantize(parentEntry.SizeX), InProcessSource.Quantize(parentEntry.SizeY) };
                    var selfSize = field.StartsWith("transform.", StringComparison.Ordinal) && srcEntry.HasSize
                        ? new List<object> { InProcessSource.Quantize(srcEntry.SizeX), InProcessSource.Quantize(srcEntry.SizeY) } : null;
                    if (box != null || selfSize != null) frame = new FrameBox { parent = box, self = selfSize };
                }

                var op = new TargetOp
                {
                    kind = clear ? "revert-mod" : derived ? "set-mod" : "set-prop",
                    at = sid, pair = new List<object> { declaredList[0], opField, target.Node, prop },
                    declared = declaredList, clear = clear, composite = composite, value = outVal, box = box, frame = frame,
                    recordWritten = !clear && derived ? new WrittenOverride { source = sid, target = target.Node, property = prop } : null,
                    consumeWritten = clear ? new WrittenOverride { source = sid, target = target.Node, property = prop } : null,
                };
                if (clear || derived)
                {
                    var delta = clear ? state.WrittenRemove : state.WrittenAdd;
                    foreach (var s in by.Select(o => o.Source).Distinct(StringComparer.Ordinal))
                        delta.Add(new WrittenOverride { source = s, target = target.Node, property = prop });
                }
                if (by.Count > 1)
                {
                    var contrib = by.Select(o => (o.Source, o.Field)).ToList();
                    op.contributors = string.Join(", ", contrib.Select(x => $"{x.Source}.{x.Field}"));
                    state.Shared[(target.Node, prop)] = contrib;
                }
                state.Ops.Add(op);
                if (!clear)
                    foreach (var o in by)
                        if (!state.Facts.ContainsKey(o.Source) && state.EntryById.TryGetValue(o.Source, out var e))
                            state.Facts[o.Source] = DesignDocument.CompanionFacts(state.Doc, e);
            }

            foreach (var p in state.Result.Puts)
            {
                var origin = p.By.FirstOrDefault(o => state.EntryById.ContainsKey(o.Source)) ?? p.By[0];
                object val = p.Target.Node != null && state.EntryById.TryGetValue(origin.Source, out var entry)
                    ? (InProcessSource.EvaluateValue(entry, origin.Field, refPairs, state) ?? (p.Value.Kind != CoreValueKind.Null ? Json.FromCore(p.Value) : null))
                    : Json.FromCore(p.Value);
                Emit(p.Target, p.Attr, p.By, val, clear: false);
            }
            foreach (var c in state.Result.Clears) Emit(c.Target, c.Attr, c.By, null, clear: true);
            foreach (var s in waiting.OrderBy(x => x, StringComparer.Ordinal))
                state.Faults.Add(new FaultEntry { kind = "awaits-create", source = s });

            var nearestPaired = new Dictionary<DesignEntry, string>();
            foreach (var e in state.Doc.All)
            {
                if (e.Internal) continue;
                var sid = e.Names[0].Key;
                string parentSid = null;
                if (e.Parent != null) nearestPaired.TryGetValue(e.Parent, out parentSid);
                if (!state.Pairs.TryGetValue(sid, out var pair)) { if (parentSid != null) nearestPaired[e] = parentSid; continue; }
                nearestPaired[e] = sid;
                if (parentSid == null) continue;
                state.Members.Add(new MemberLink { parent = parentSid, source = sid, target = pair.Unity });
                if (!state.Facts.ContainsKey(sid)) state.Facts[sid] = DesignDocument.CompanionFacts(state.Doc, e);
            }
        }

        static bool AdditiveRule(List<string> additiveTypes, CompChoice rule) =>
            additiveTypes != null && rule.Kind == "types" && rule.Rows.Count > 0 && rule.Rows.All(r => additiveTypes.Contains(r[2]));

        static List<object> RootFields(DesignEntry master, RuleCtx rCtx, List<string> additiveTypes)
        {
            var rule = ComponentsOf(master, rCtx);
            var allowed = new HashSet<string>(rule.Rows.Select(r => r[2]), StringComparer.Ordinal);
            var replaces = rule.Key != null && rule.Key != master.Type && !AdditiveRule(additiveTypes, rule);
            var covered = new HashSet<(string, string)>();
            IEnumerable<RuleRow> PropsOf(string key) =>
                rCtx.ByKey.TryGetValue(key, out var rows)
                    ? rows.Where(r => r.Target.Family == "type" && !InProcessSession.WholeRow(r))
                    : Enumerable.Empty<RuleRow>();
            foreach (var key in master.Names.Where(n => n.At == "component").Select(n => n.Key).Prepend("INSTANCE"))
                foreach (var r in PropsOf(key)) covered.Add((InProcessSession.TargetText(r), r.Property));
            var fields = new List<object>();
            foreach (var r in PropsOf(master.Type))
            {
                var tt = InProcessSession.TargetText(r);
                if (!covered.Add((tt, r.Property))) continue;
                if (replaces && tt != "type:1" && tt != "type:224" && !allowed.Contains(tt)) continue;
                fields.Add(new List<object> { "", r.Field, tt, r.Property });
            }
            return fields;
        }

        internal static ComponentPlanResult PlanComponents(
            Workspace ws, string nodeId, IEnumerable<string> explicitComponents, IEnumerable<string> expandedKeys,
            List<string> additiveTypes = null)
        {
            Kernel.RecordInProcess("add");
            var input = ws.ReadPlanInput();
            if (input.Docs.Count == 0) return new ComponentPlanResult { ok = false, error = "No active document" };
            var doc = InProcessSource.LoadDoc(input.Docs[0], Kernel.WorkDirectory, false);
            if (nodeId == null || !doc.ById.TryGetValue(nodeId, out var top))
                return new ComponentPlanResult { ok = false, error = $"node {nodeId} not found" };
            return PlanComponentsCore(doc, InProcessSession.ParseRules(input), input, new[] { top }, explicitComponents, expandedKeys, additiveTypes, false);
        }

        static ComponentPlanResult PlanComponentsCore(
            DesignDocument doc, RuleCtx rCtx, PlanInput input, IEnumerable<DesignEntry> roots,
            IEnumerable<string> explicitComponents, IEnumerable<string> expandedKeys,
            List<string> additiveTypes, bool privateDefinitions)
        {
            var expanded = new HashSet<string>(expandedKeys ?? input.ExpandedKeys ?? (IEnumerable<string>)Array.Empty<string>(), StringComparer.Ordinal);
            var (depInput, masters) = InProcessSource.ToDependencyInput(doc, rCtx, roots, explicitComponents, expanded, privateDefinitions);
            var res = Dependencies.OrderComponents(depInput);
            var items = res.Ordered.Select(k => new ComponentPlanItem
            {
                key = k, setKey = masters[k].ComponentSet, fields = RootFields(masters[k], rCtx, additiveTypes),
            }).ToList();
            return new ComponentPlanResult { ok = true, components = items, warnings = res.Warnings.ToList() };
        }

        static List<MasterPlanEntry> PlanMasters(DesignDocument doc, PlanInput input, Dictionary<string, string> fingerprints, List<DesignEntry> changed)
        {
            var masters = InProcessSource.IndexMasters(doc, preferInternal: true, filter: input.GeneratedComponents);
            var masterIds = masters.ToDictionary(kv => kv.Key, kv => kv.Value.Id, StringComparer.Ordinal);
            var depNodes = InProcessSource.ToMasterNodes(doc, masters.Values);
            var ordered = new List<MasterPlanEntry>();
            foreach (var key in Dependencies.OrderMasters(input.GeneratedComponents, masterIds, depNodes))
            {
                var master = masters[key];
                var fp = doc.MasterFingerprint(master);
                ordered.Add(new MasterPlanEntry { key = key, fingerprint = fp });
                if (fingerprints == null || !fingerprints.TryGetValue(key, out var prev) || prev != fp) changed.Add(master);
            }
            return ordered;
        }

        internal static StructurePlanResult PlanStructures(
            Workspace ws, IReadOnlyList<string> structureKeys, bool mastersOnly,
            Dictionary<string, string> masterFingerprints, List<string> additiveTypes)
        {
            Kernel.RecordInProcess("sync");
            try
            {
                if (string.IsNullOrEmpty(ws?.CurrentDoc))
                    return new StructurePlanResult { ok = false, error = "No active document" };
                var input = ws.ReadPlanInput();
                input.AdditiveTypes = additiveTypes;
                var doc = InProcessSource.LoadDoc(ws.CurrentDoc, Kernel.WorkDirectory, false);
                var rCtx = InProcessSession.ParseRules(input);
                var changedMasters = new List<DesignEntry>();
                var masters = PlanMasters(doc, input, masterFingerprints, changedMasters);
                if (mastersOnly)
                {
                    var pending = changedMasters.Count > 0
                        ? PlanComponentsCore(doc, rCtx, input, changedMasters, null, input.ExpandedKeys, additiveTypes, true)
                        : new ComponentPlanResult { ok = true };
                    return pending.warnings.Count > 0
                        ? new StructurePlanResult { ok = false, error = string.Join("\n", pending.warnings) }
                        : new StructurePlanResult { ok = true, masters = masters, components = pending.components };
                }
                if (input.GeneratedComponents.Count == 0) return new StructurePlanResult { ok = true, masters = masters };

                var entries = doc.All.Where(e => !e.Internal).ToList();
                var placement = Placement.ResolvePlacement(InProcessSource.ToPlacementInput(doc, rCtx, input, entries));
                var records = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                foreach (var r in rCtx.Rows)
                {
                    if (r.Table != rCtx.RecordTable) continue;
                    if (!records.TryGetValue(r.Key, out var set)) records[r.Key] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(r.Target.Address);
                }
                var requested = structureKeys != null ? new HashSet<string>(structureKeys, StringComparer.Ordinal) : null;
                var selected = new Dictionary<string, StructurePlan>(StringComparer.Ordinal);
                var used = new HashSet<string>(StringComparer.Ordinal);
                var additions = new List<DesignEntry>();
                var changedHosts = new Dictionary<string, string>(StringComparer.Ordinal);
                var changedEntries = new List<DesignEntry>();

                foreach (var kv in placement.Hosts)
                {
                    var e = doc.ById[kv.Key]; var host = kv.Value; var key = e.Names[0].Key;
                    if (!records.TryGetValue(key, out var recSet)) continue;
                    var diff = host.Additions.Count > 0 || host.Removals.Count > 0;
                    if (!diff && requested != null && !requested.Contains(key)) continue;
                    DesignEntry anc = e.Parent;
                    while (anc != null && !placement.Hosts.ContainsKey(anc.Id)) anc = anc.Parent;
                    if (anc != null) continue;
                    if (!host.Complete)
                    {
                        if (diff || (requested != null && requested.Contains(key)))
                            throw new InvalidOperationException($"Incomplete member list for {key}");
                        continue;
                    }
                    if (recSet.Count != 1) throw new InvalidOperationException($"Ambiguous generated placement: {key}");
                    var unity = recSet.First();
                    if (!used.Add(unity)) throw new InvalidOperationException($"Ambiguous generated placement: {key}");
                    if (!UnityTargetGraph.TryParseGid(unity, out var ut, out var ug, out _, out _) || (ut != 1 && ut != 2)) continue;
                    if (rCtx.ByKey.TryGetValue(key, out var kr) && kr.Any(r => r.Table != rCtx.RecordTable && InProcessSession.WholeRow(r) && (r.Target.Family == "unity" || r.Target.IsNone || r.Target.IsPass)))
                        continue;
                    var templates = rCtx.ByKey.TryGetValue(host.Key, out var tr)
                        ? tr.Where(r => r.Table != rCtx.RecordTable && InProcessSession.WholeRow(r) && r.Target.Family == "unity" && UnityTargetGraph.IsPrefabAsset(r.Target.Address)).ToList()
                        : new List<RuleRow>();
                    if (templates.Count != 1) throw new InvalidOperationException($"Missing or ambiguous generated prefab for {key}");
                    UnityTargetGraph.TryParseGid(templates[0].Target.Address, out _, out var templateGuid, out _, out _);
                    if (ug == templateGuid) throw new InvalidOperationException($"Placement {key} points into its own definition");
                    selected[key] = new StructurePlan { key = key, unity = unity, template = templateGuid };
                    if (diff) { changedHosts[key] = unity; changedEntries.Add(e); additions.AddRange(host.Additions.Select(id => doc.ById[id])); }
                }
                if (additions.Count > 0)
                {
                    var pending = PlanComponentsCore(doc, rCtx, input, additions, null, input.ExpandedKeys, additiveTypes, false);
                    if (pending.warnings.Count > 0) throw new InvalidOperationException(string.Join("\n", pending.warnings));
                    if (pending.components.Count > 0) return new StructurePlanResult { ok = true, masters = masters, components = pending.components };
                }
                if (changedHosts.Count > 0)
                {
                    var freshInput = input.CloneFor(stripRecords: true);
                    var plan = PlanAddCore(doc, InProcessSession.ParseRules(freshInput), freshInput, changedEntries[0].Id, Apply.Holder, null, changedHosts, placement);
                    if (!plan.ok) throw new InvalidOperationException(plan.error ?? "Cannot plan generated placements");
                    foreach (var sp in plan.structures)
                    {
                        if (!selected.TryGetValue(sp.key, out var expected) || expected.unity != sp.unity || expected.template != sp.template)
                            throw new InvalidOperationException($"Mismatched generated placement: {sp.key}");
                        selected[sp.key] = sp; changedHosts.Remove(sp.key);
                    }
                    if (changedHosts.Count > 0) throw new InvalidOperationException("Cannot plan generated placements: " + string.Join(", ", changedHosts.Keys));
                }
                var uniquePairs = records.Where(kv => kv.Value.Count == 1).ToDictionary(kv => kv.Key, kv => kv.Value.First(), StringComparer.Ordinal);
                return new StructurePlanResult { ok = true, masters = masters, structures = selected.Values.ToList(), designNodes = InProcessSource.CollectDesignLinks(doc, uniquePairs) };
            }
            catch (Exception ex) { return new StructurePlanResult { ok = false, error = ex.Message }; }
        }

        static string MintFileId(string seed)
        {
            using var sha = SHA1.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(seed ?? ""));
            ulong v = 0;
            for (var i = 0; i < 8; i++) v = (v << 8) | bytes[i];
            v &= 0x7fffffffffffffffUL;
            return (v == 0 ? 1UL : v).ToString();
        }

        static string MintGid(string parent, string seed) =>
            UnityTargetGraph.TryParseGid(parent, out var type, out var guid, out _, out _)
                ? $"GlobalObjectId_V1-{type}-{guid}-{MintFileId(seed)}-0"
                : $"GlobalObjectId_V1-2-00000000000000000000000000000000-{MintFileId(seed)}-0";

        internal static AddPlan PlanAdd(
            Workspace ws, string nodeId, string into, bool refresh = false,
            string componentRoot = null, string refreshMaster = null, bool planMaster = false,
            List<string> additiveTypes = null, List<string> componentSlots = null)
        {
            Kernel.RecordInProcess("add");
            try
            {
                var input = ws.ReadPlanInput();
                if (input.Docs.Count == 0) return new AddPlan { ok = false, error = "No active document" };
                input.ComponentRoot = componentRoot; input.RefreshMaster = refreshMaster;
                input.PlanMaster = planMaster; input.AdditiveTypes = additiveTypes; input.ComponentSlots = componentSlots;
                var doc = InProcessSource.LoadDoc(input.Docs[0], Kernel.WorkDirectory, refresh);
                var entries = !string.IsNullOrEmpty(componentRoot) ? InProcessSource.ComponentSubtree(doc, componentRoot) : (IReadOnlyList<DesignEntry>)doc.All;
                input = ApplyMasterRequest(input, entries);
                return PlanAddCore(doc, InProcessSession.ParseRules(input), input, nodeId, into, componentRoot, null, null);
            }
            catch (Exception ex) { return new AddPlan { ok = false, error = ex.Message }; }
        }

        static List<StructurePlan> BuildStructurePlans(
            PlanState state, List<AddNode> added, Dictionary<string, (AddNode Host, string Unity, int Index)> placements)
        {
            var structures = new List<StructurePlan>();
            var owner = new Dictionary<string, StructurePlan>(StringComparer.Ordinal);
            var rCtx = state.Rules; var tg = state.TargetGraph;

            string SavedMember(string binding, string guid)
            {
                if (!rCtx.ByKey.TryGetValue(binding, out var rows)) return null;
                var ids = new HashSet<string>(rows.Where(r => InProcessSession.WholeRow(r) && r.Target.Family == "unity" &&
                    UnityTargetGraph.TryParseGid(r.Target.Address, out _, out var g, out _, out _) && g == guid)
                    .Select(r => r.Target.Address), StringComparer.Ordinal);
                if (ids.Count != 1) return null;
                var id = ids.First();
                return !tg.Nodes.TryGetValue(id, out var tn) || tn.Parent != null ? id : null;
            }

            foreach (var entry in added)
            {
                PlacementHost host = null;
                if (state.EntryById.TryGetValue(entry.key, out var e)) state.Placement.Hosts.TryGetValue(e.Id, out host);
                var removals = new List<StructureRemoval>();
                if (host != null && host.Removals.Count > 0)
                {
                    foreach (var rem in host.Removals)
                    {
                        var source = SavedMember(rem.Binding, entry.template);
                        if (source == null)
                        {
                            var slash = rem.Binding.IndexOf('/');
                            var compKey = slash > 0 ? rem.Binding.Substring(0, slash) : rem.Binding;
                            var savedKeys = rCtx.ByKey.Where(kv => kv.Key.StartsWith(compKey + "/", StringComparison.Ordinal) &&
                                kv.Value.Any(r => InProcessSession.WholeRow(r) && r.Target.Family == "unity" &&
                                    UnityTargetGraph.TryParseGid(r.Target.Address, out _, out var g, out _, out _) && g == entry.template))
                                .Select(kv => kv.Key.Substring(compKey.Length + 1)).ToList();
                            if (savedKeys.Count > 0)
                                throw new InvalidOperationException(
                                    $"Cannot identify inherited member {rem.Binding} of {entry.key}. " +
                                    $"Component definition drift for {compKey}: incoming member '{(slash > 0 ? rem.Binding.Substring(slash + 1) : rem.Binding)}' " +
                                    $"is absent from the saved master ({entry.template}), which contains [{string.Join(", ", savedKeys.Take(5))}{(savedKeys.Count > 5 ? ", ..." : "")}]. " +
                                    $"Update stale component instances in Figma to the same library version, or enable 'Use layers' (expandComponents) for {compKey}.");
                            throw new InvalidOperationException($"Cannot identify inherited member {rem.Binding} of {entry.key}");
                        }
                        string repUnity = null;
                        (AddNode Host, string Unity, int Index) next = default;
                        if (rem.ReplacementId != null)
                        {
                            var repEntry = state.Doc.ById[rem.ReplacementId];
                            if (!placements.TryGetValue(repEntry.Names[0].Key, out next) || next.Unity == null)
                                throw new InvalidOperationException($"Cannot place replacement for {rem.Binding} of {entry.key}");
                            repUnity = next.Unity;
                        }
                        var sr = new StructureRemoval { source = source, replacement = repUnity };
                        var repTemplate = next.Index >= 0 ? next.Host?.template : null;
                        if (repTemplate != null && rem.Members.Count > 0)
                        {
                            var map = new Dictionary<string, string>(StringComparer.Ordinal);
                            foreach (var (a, b) in rem.Members)
                            {
                                var sa = SavedMember(a, entry.template); var sb = SavedMember(b, repTemplate);
                                if (sa != null && sb != null) map[sa] = sb;
                            }
                            if (map.Count > 0) sr.members = map;
                        }
                        removals.Add(sr);
                    }
                    entry.removals = removals;
                }
                owner.TryGetValue(entry.parent ?? "", out var structure);
                if (structure != null) structure.added.Add(entry);
                else if (host != null && (removals.Count > 0 || host.Additions.Count > 0))
                {
                    if (string.IsNullOrEmpty(entry.template)) throw new InvalidOperationException($"Missing generated prefab for {entry.key}");
                    structure = new StructurePlan { key = entry.key, unity = entry.unity, template = entry.template, places = entry.places ?? new List<AddPlace>(), removals = removals };
                    structures.Add(structure);
                }
                if (structure != null)
                {
                    owner[entry.unity] = structure;
                    if (entry.places != null) foreach (var p in entry.places) owner[p.unity] = structure;
                }
            }
            return structures;
        }

        internal static AddPlan PlanAddCore(
            DesignDocument doc, RuleCtx rCtx, PlanInput input, string nodeId, string into,
            string componentRoot, Dictionary<string, string> hosts, PlacementResult placement)
        {
            var isHolder = into == Apply.Holder;
            var intoGuid = "00000000000000000000000000000000";
            if (!isHolder && (!UnityTargetGraph.TryParseGid(into, out var intoType, out intoGuid, out _, out _) || (intoType != 1 && intoType != 2)))
                return new AddPlan { ok = false, error = $"generation needs a parent object, got {into}" };

            DesignEntry top = null;
            if (!string.IsNullOrEmpty(componentRoot)) top = doc.FindMaster(componentRoot, preferInternal: true);
            else if (!string.IsNullOrEmpty(nodeId)) doc.ById.TryGetValue(nodeId, out top);
            if (top == null || (string.IsNullOrEmpty(componentRoot) && top.Internal))
                return new AddPlan { ok = false, error = "target node not found or internal" };

            var entries = new List<DesignEntry>();
            void WalkSub(DesignEntry e) { entries.Add(e); foreach (var c in e.Children) WalkSub(c); }
            if (hosts != null && hosts.Count > 0)
                foreach (var e in doc.All) { if (!e.Internal && hosts.ContainsKey(e.Names[0].Key)) WalkSub(e); }
            else WalkSub(top);

            var state = InProcessSession.BuildTopology(doc, rCtx, input, entries, false, false, into, true, placement);
            var createBySeed = new Dictionary<string, CoreValue>(StringComparer.Ordinal);
            foreach (var cv in state.Result.Creates)
                if (InProcessSession.CoreStr(cv, "seed") is string s) createBySeed[s] = cv;

            List<string> PlacementParts(string seed) =>
                rCtx.ByKey.TryGetValue(seed, out var rs)
                    ? rs.Where(r => r.Table != rCtx.RecordTable && InProcessSession.WholeRow(r) && r.Target.Family == "type")
                        .Select(InProcessSession.TargetText).Where(t => t != "type:1" && t != "type:224").Distinct(StringComparer.Ordinal).ToList()
                    : new List<string>();

            var placements = new Dictionary<string, (AddNode Host, string Unity, int Index)>(StringComparer.Ordinal);
            var added = new List<AddNode>();
            var records = new List<(string, string)>();
            var outcomes = new Dictionary<string, string>(StringComparer.Ordinal);
            var nextSibling = new Dictionary<string, int>(StringComparer.Ordinal);
            var faults = new List<FaultEntry>(state.Faults);

            foreach (var e in entries)
            {
                var seed = e.Names[0].Key;
                if (!createBySeed.TryGetValue(seed, out var c)) continue;
                var parentObj = c.Get("parent");
                var pSeed = InProcessSession.CoreStr(parentObj, "seed");
                var pNode = InProcessSession.CoreStr(parentObj, "node");
                nextSibling.TryGetValue(pSeed ?? "", out var sibIdx);
                nextSibling[pSeed ?? ""] = sibIdx + 1;

                var implied = InProcessSession.CoreFlag(c, "implied");
                var rawFrom = InProcessSession.CoreStr(c, "from");
                placements.TryGetValue(pSeed ?? "", out var pInfo);
                var parentUnity = pNode == null ? pInfo.Unity : (pNode == into ? into : null);
                if (parentUnity == null && !(implied && pInfo.Host?.template != null))
                { faults.Add(new FaultEntry { kind = "unplaceable", source = seed }); outcomes[seed] = "unplaceable"; continue; }

                if (implied && pInfo.Host != null && (pInfo.Host.template != null || pInfo.Host.copy != null))
                {
                    string memberGid = null;
                    if (pInfo.Host.copy != null || rawFrom != null)
                    {
                        var isCopy = pInfo.Host.copy != null;
                        UnityTargetGraph.TryParseGid(isCopy ? pInfo.Host.copy : pInfo.Host.parent, out _, out var cGuid, out _, out _);
                        memberGid = MintGid(isCopy ? pInfo.Host.parent : pInfo.Unity, isCopy ? $"copy:{cGuid}/{seed}" : $"place:{pInfo.Host.template}/{seed}");
                        var list = isCopy ? (pInfo.Host.members ??= new List<AddPlace>()) : (pInfo.Host.places ??= new List<AddPlace>());
                        var mParts = PlacementParts(seed);
                        list.Add(new AddPlace { key = seed, source = rawFrom, unity = memberGid, components = mParts.Count > 0 ? mParts : null });
                    }
                    placements[seed] = (pInfo.Host, memberGid, -1);
                    outcomes[seed] = pInfo.Host.copy != null ? "copied" : "implied";
                    continue;
                }

                var proto = rawFrom;
                while (proto != null && UnityTargetGraph.TryParseGid(proto, out var pt, out _, out _, out _) && pt == 1 &&
                    state.TargetGraph.Nodes.TryGetValue(proto, out var ptn) && ptn.Instantiable == false && ptn.From != null)
                    proto = ptn.From;
                var ft = 0; string fGuid = null;
                var validInst = proto != null && UnityTargetGraph.TryParseGid(proto, out ft, out fGuid, out _, out _) &&
                    (ft == 2 || (ft == 1 && (!state.TargetGraph.Nodes.TryGetValue(proto, out var fn) || fn.Instantiable != false)));
                if (proto != null && !validInst) faults.Add(new FaultEntry { kind = "uninstantiable", source = seed });
                if (!validInst) fGuid = null;
                var isCopyInst = validInst && ft == 2;
                var isPrefabInst = validInst && ft == 1;
                var isInst = isCopyInst || isPrefabInst;
                var unity = isInst && hosts != null && hosts.TryGetValue(seed, out var existingUnity) ? existingUnity
                    : isInst ? MintGid(parentUnity, $"instance:{fGuid}/{seed}")
                    : MintGid(parentUnity, $"plain:{intoGuid}/{seed}");

                var node = new AddNode
                {
                    id = e.Id ?? seed, key = seed, name = e.Name ?? seed, unity = unity, parent = parentUnity,
                    planned = rawFrom, template = isPrefabInst ? fGuid : null, copy = isCopyInst ? proto : null,
                    places = isPrefabInst ? new List<AddPlace>() : null, members = isCopyInst ? new List<AddPlace>() : null,
                    siblingIndex = (!string.IsNullOrEmpty(componentRoot) || state.Placement.Mounts.Contains(e.Id)) && pSeed != null ? sibIdx : -1,
                };
                var cParts = new List<string>();
                if (c.Get("parts") is CoreValue pv && pv.Kind == CoreValueKind.Array)
                    foreach (var p in pv.ArrayValue)
                        if (p.Kind == CoreValueKind.String && p.StringValue.StartsWith("type:", StringComparison.Ordinal) &&
                            p.StringValue != "type:224" && p.StringValue != "type:1") cParts.Add(p.StringValue);
                if (!isInst) { node.components = new List<string> { "type:224" }; node.components.AddRange(cParts); }
                else
                {
                    var instParts = PlacementParts(seed).Concat(cParts).Distinct(StringComparer.Ordinal).ToList();
                    if (instParts.Count > 0) node.components = instParts;
                }
                placements[seed] = (node, unity, added.Count);
                added.Add(node); records.Add((seed, unity)); outcomes[seed] = "made";
            }

            if (!string.IsNullOrEmpty(componentRoot))
                foreach (var a in added)
                {
                    string KeyOf(string seed) => state.EntryById.TryGetValue(seed, out var en) ? en.Names.FirstOrDefault(n => n.Token == componentRoot)?.Key : null;
                    a.bindingKey = KeyOf(a.key);
                    foreach (var p in a.places ?? Enumerable.Empty<AddPlace>()) p.bindingKey = KeyOf(p.key);
                    foreach (var p in a.members ?? Enumerable.Empty<AddPlace>()) p.bindingKey = KeyOf(p.key);
                }

            foreach (var e in entries)
            {
                var sid = e.Names[0].Key;
                if (outcomes.ContainsKey(sid)) continue;
                outcomes[sid] = state.Pairs.ContainsKey(sid) ? "kept" : state.Absorbed.Contains(sid) ? "absorbed"
                    : state.Excluded.ContainsKey(sid) ? "excluded" : state.Passed.ContainsKey(sid) ? "passed"
                    : faults.Any(f => f.source == sid) ? "blocked" : null;
                if (outcomes[sid] == null) outcomes.Remove(sid);
            }

            foreach (var scope in entries)
            {
                var links = doc.ReadUiLinks(scope);
                if (links == null) continue;
                foreach (var kv in links)
                {
                    if (!kv.Value.EndsWith("?", StringComparison.Ordinal)) continue;
                    var dot = kv.Key.LastIndexOf('.');
                    if (kv.Key.Substring(dot + 1) != "targetGraphic") continue;
                    var target = scope;
                    if (dot >= 0)
                        foreach (var role in kv.Key.Substring(0, dot).Split('/'))
                        {
                            var matches = target.Children.Where(x => x.Role == role).ToList();
                            target = matches.Count == 1 ? matches[0] : null;
                            if (target == null) break;
                        }
                    if (target != null && placements.TryGetValue(target.Names[0].Key, out var pi) && pi.Host?.key == target.Names[0].Key)
                        pi.Host.optionalGraphic = true;
                }
            }
            return new AddPlan
            {
                ok = true, fingerprint = !string.IsNullOrEmpty(componentRoot) ? doc.MasterFingerprint(top) : null,
                added = added, records = records, structures = BuildStructurePlans(state, added, placements),
                outcomes = outcomes, faults = faults, suppressed = state.Suppressed,
            };
        }

        internal static PreviewResult GetPreview(Workspace ws, string nodeId, bool refresh)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var input = ws != null ? ws.ReadPlanInput() : new PlanInput();
                if (input.Docs.Count == 0) return new PreviewResult { ok = false, error = "No active document" };
                var doc = InProcessSource.LoadDoc(input.Docs[0], Kernel.WorkDirectory, refresh);
                var rCtx = InProcessSession.ParseRules(input);
                if (nodeId == null || !doc.ById.TryGetValue(nodeId, out var top))
                    return new PreviewResult { ok = false, error = $"node {nodeId} not found" };

                var sid = top.Names[0].Key;
                var paired = rCtx.ByKey.TryGetValue(sid, out var recRows) ? recRows.FirstOrDefault(r => r.Table == rCtx.RecordTable && r.Target.Family == "unity") : null;
                if (paired != null) return new PreviewResult { ok = true, preview = new PreviewAnswer { w = (float)top.SizeX, h = (float)top.SizeY, paired = paired.Target.Address } };
                if (top.Names.Any(n => rCtx.ByKey.TryGetValue(n.Key, out var rs) && rs.Any(r => r.Table != rCtx.RecordTable && InProcessSession.WholeRow(r) && r.Target.IsNone)))
                    return new PreviewResult { ok = true, preview = new PreviewAnswer { skipped = true } };

                var plan = PlanAddCore(doc, rCtx, input, nodeId, Apply.Holder, null, null, null);
                if (!plan.ok) return new PreviewResult { ok = false, error = plan.error };
                return new PreviewResult { ok = true, addPlan = plan, preview = new PreviewAnswer { w = (float)top.SizeX, h = (float)top.SizeY, added = plan.added.Cast<object>().ToList() } };
            }
            catch (Exception ex) { return new PreviewResult { ok = false, error = ex.Message }; }
            finally { Kernel.RecordInProcess("preview", sw.ElapsedMilliseconds); }
        }
    }
}
