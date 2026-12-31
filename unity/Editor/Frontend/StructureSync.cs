using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace F2U
{
    internal static class MasterRecords
    {
        public const string Key = "masters";
        public static readonly string[] LegacyKeys = { "prefabBindings", "prefabSets", "prefabSlots", "prefabFingerprints", "prefabStructures" };

        static Dictionary<string, object> Canonical(Dictionary<string, object> table) =>
            table.At(Key).Obj();

        static Dictionary<string, object> EntryOrNull(Dictionary<string, object> table, string key) =>
            Canonical(table)?.At(key).Obj();

        public static Dictionary<string, List<object>> AllBindings(Dictionary<string, object> table)
        {
            var result = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            if (table == null) return result;
            if (table.At("prefabBindings").Obj() is { } legacy)
                foreach (var kv in legacy) result[kv.Key] = kv.Value.Arr();
            if (Canonical(table) is { } masters)
                foreach (var kv in masters)
                    if (kv.Value.Obj() is { } e && e.TryGetValue("bindings", out var b))
                        result[kv.Key] = b.Arr();
            return result;
        }

        public static List<object> BindingsOf(Dictionary<string, object> table, string key)
        {
            var e = EntryOrNull(table, key);
            if (e != null && e.TryGetValue("bindings", out var b)) return b.Arr();
            return table.At("prefabBindings").At(key).Arr();
        }

        public static string SetOf(Dictionary<string, object> table, string key)
        {
            var e = EntryOrNull(table, key);
            if (e != null && e.TryGetValue("set", out var s)) return s.Str();
            return table.At("prefabSets").At(key).Str();
        }

        public static List<string> SlotsOf(Dictionary<string, object> table, string key)
        {
            var e = EntryOrNull(table, key);
            var raw = e != null && e.TryGetValue("slots", out var s) ? s : table.At("prefabSlots").At(key);
            return raw is List<object> ls ? ls.Select(x => x.Str()).Where(x => !string.IsNullOrEmpty(x)).ToList() : null;
        }

        public static Dictionary<string, List<string>> AllSlots(Dictionary<string, object> table)
        {
            var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (table == null) return result;
            if (table.At("prefabSlots").Obj() is { } legacy)
                foreach (var kv in legacy)
                    result[kv.Key] = kv.Value.Arr().Select(x => x.Str()).Where(s => !string.IsNullOrEmpty(s)).ToList();
            if (Canonical(table) is { } masters)
                foreach (var kv in masters)
                    if (kv.Value.Obj() is { } e && e.TryGetValue("slots", out var s))
                        result[kv.Key] = s.Arr().Select(x => x.Str()).Where(x => !string.IsNullOrEmpty(x)).ToList();
            return result;
        }

        public static string FingerprintOf(Dictionary<string, object> table, string key)
        {
            var e = EntryOrNull(table, key);
            if (e != null && e.TryGetValue("fingerprint", out var f)) return f.Str();
            return table.At("prefabFingerprints").At(key).Str();
        }

        public static Dictionary<string, string> AllFingerprints(Dictionary<string, object> table)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (table == null) return result;
            if (table.At("prefabFingerprints").Obj() is { } legacy)
                foreach (var kv in legacy)
                    if (kv.Value.Str() is { } s) result[kv.Key] = s;
            if (Canonical(table) is { } masters)
                foreach (var kv in masters)
                    if (kv.Value.Obj() is { } e && e.TryGetValue("fingerprint", out var f) && f.Str() is { } s)
                        result[kv.Key] = s;
            return result;
        }

        public static object StructureOf(Dictionary<string, object> table, string key)
        {
            var e = EntryOrNull(table, key);
            if (e != null && e.TryGetValue("structure", out var s)) return s;
            return table.At("prefabStructures").At(key);
        }

        public static Dictionary<string, object> EnsureCanonical(Dictionary<string, object> table)
        {
            var masters = Canonical(table) ?? new Dictionary<string, object>(StringComparer.Ordinal);
            Dictionary<string, object> GetOrCreate(string k)
            {
                if (masters.TryGetValue(k, out var existing) && existing is Dictionary<string, object> d) return d;
                var created = new Dictionary<string, object>(StringComparer.Ordinal);
                masters[k] = created;
                return created;
            }
            void Migrate(string legacyKey, string field)
            {
                if (table.At(legacyKey).Obj() is not { } leg) return;
                foreach (var kv in leg)
                {
                    var e = GetOrCreate(kv.Key);
                    if (!e.ContainsKey(field)) e[field] = kv.Value;
                }
                table.Remove(legacyKey);
            }
            Migrate("prefabBindings", "bindings");
            Migrate("prefabSets", "set");
            Migrate("prefabSlots", "slots");
            Migrate("prefabFingerprints", "fingerprint");
            Migrate("prefabStructures", "structure");
            if (masters.Count > 0) table[Key] = masters;
            else table.Remove(Key);
            return masters;
        }

        public static Dictionary<string, object> MutableEntry(Dictionary<string, object> table, string key)
        {
            var masters = EnsureCanonical(table);
            table[Key] = masters;
            if (!masters.TryGetValue(key, out var raw) || raw is not Dictionary<string, object> entry)
            {
                entry = new Dictionary<string, object>(StringComparer.Ordinal);
                masters[key] = entry;
            }
            return entry;
        }

        public static void SetBindings(Dictionary<string, object> table, string key, List<object> bindings) =>
            MutableEntry(table, key)["bindings"] = bindings;

        public static void SetStructure(Dictionary<string, object> table, string key, Dictionary<string, object> structure) =>
            MutableEntry(table, key)["structure"] = structure;

        public static void SetFingerprint(Dictionary<string, object> table, string key, string fingerprint)
        {
            var entry = MutableEntry(table, key);
            if (!string.IsNullOrEmpty(fingerprint)) entry["fingerprint"] = fingerprint;
            else entry.Remove("fingerprint");
        }

        public static void SetComponentSet(Dictionary<string, object> table, string key, string setKey)
        {
            var entry = MutableEntry(table, key);
            if (!string.IsNullOrEmpty(setKey)) entry["set"] = setKey;
            else entry.Remove("set");
        }
    }

    sealed partial class RoundtripActions
    {
        internal sealed class StructureConflict : InvalidOperationException
        {
            public readonly string componentName;
            public readonly List<(string layer, string current, string expected)> mismatches;

            public StructureConflict(string message, string name, List<(string, string, string)> mismatches) : base(message)
            {
                componentName = name;
                this.mismatches = mismatches;
            }
        }

        static Dictionary<string, object> StructureEntryToMap(string key, string unity, string template, int siblingIndex,
            List<string> components, string parentKey, List<StructureRemoval> removals, Func<string, string> saved, bool compare)
        {
            var item = new Dictionary<string, object> { ["key"] = key, ["unity"] = saved(unity) };
            if (template != null) item["template"] = template;
            if (siblingIndex >= 0) item["siblingIndex"] = (double)siblingIndex;
            if (components != null && components.Count > 0) item["components"] = components.Cast<object>().ToList();
            if (parentKey != null) item["parentKey"] = parentKey;
            var remList = new List<object>();
            foreach (var r in removals ?? Enumerable.Empty<StructureRemoval>())
            {
                var row = new Dictionary<string, object> { ["source"] = r.source };
                if (r.replacement != null) row["replacement"] = saved(r.replacement);
                if (r.members != null && r.members.Count > 0)
                    row["members"] = r.members.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => (object)p.Value);
                if (!compare && r.cleared != null && r.cleared.Count > 0)
                    row["cleared"] = r.cleared.Select(c => (object)new Dictionary<string, object> { ["owner"] = c.owner, ["property"] = c.property }).ToList();
                remList.Add(row);
            }
            item["removals"] = remList;
            return item;
        }

        static Dictionary<string, object> StructureToMap(StructurePlan plan, Func<string, string> saved, bool compare = false)
        {
            var keys = new Dictionary<string, string>(StringComparer.Ordinal) { [plan.unity] = plan.key };
            foreach (var p in plan.places ?? Enumerable.Empty<AddPlace>()) keys[p.unity] = p.key;
            var record = StructureEntryToMap(plan.key, plan.unity, plan.template, -1, null, null, plan.removals, saved, compare);
            var added = new List<object>(plan.added.Count);
            foreach (var e in plan.added)
            {
                var pKey = e.parentKey ?? (e.parent != null && keys.TryGetValue(e.parent, out var pk) ? pk : null);
                added.Add(StructureEntryToMap(e.key, e.unity, e.template, e.siblingIndex, e.components, pKey, e.removals, saved, compare));
                keys[e.unity] = e.key;
                foreach (var p in e.places ?? Enumerable.Empty<AddPlace>()) keys[p.unity] = p.key;
            }
            record["added"] = added;
            return record;
        }

        static List<StructureRemoval> ReadRemovals(object raw)
        {
            var list = new List<StructureRemoval>();
            foreach (var r in raw.Arr())
            {
                var members = r.At("members").Obj();
                var cleared = r.At("cleared").Arr();
                list.Add(new StructureRemoval
                {
                    source = r.At("source").Str(),
                    replacement = r.At("replacement").Str(),
                    members = members?.ToDictionary(kv => kv.Key, kv => kv.Value.Str(), StringComparer.Ordinal),
                    cleared = cleared.Count == 0 ? null : cleared.Select(c => new ClearedLink
                    {
                        owner = c.At("owner").Str(), property = c.At("property").Str(),
                    }).ToList(),
                });
            }
            return list;
        }

        static StructurePlan RecordToStructure(object raw)
        {
            if (raw.Obj() == null) return null;
            var added = new List<AddNode>();
            foreach (var e in raw.At("added").Arr())
            {
                var sib = e.At("siblingIndex") is double sd && sd >= 0 ? (int)sd : -1;
                added.Add(new AddNode
                {
                    key = e.At("key").Str(),
                    unity = e.At("unity").Str(),
                    template = e.At("template").Str(),
                    parentKey = e.At("parentKey").Str(),
                    siblingIndex = sib,
                    components = e.At("components") is List<object> cs ? cs.Select(c => c.Str()).ToList() : null,
                    removals = ReadRemovals(e.At("removals")),
                });
            }
            return new StructurePlan
            {
                key = raw.At("key").Str(),
                unity = raw.At("unity").Str(),
                template = raw.At("template").Str(),
                removals = ReadRemovals(raw.At("removals")),
                added = added,
            };
        }

        static string StructureSignature(StructurePlan plan)
        {
            if (plan == null) return "";
            var keys = plan.added.ToDictionary(c => c.unity, c => c.key, StringComparer.Ordinal);
            return Json.Write(StructureToMap(plan, id => keys.TryGetValue(id, out var k) ? k : id, compare: true));
        }

        static void RememberStructure(Dictionary<string, object> table, StructurePlan plan, Func<string, string> saved)
        {
            var records = table.At("prefabOverrides").Obj() ?? new Dictionary<string, object>(StringComparer.Ordinal);
            if (plan.added.Count == 0 && plan.removals.Count == 0) records.Remove(plan.key);
            else records[plan.key] = StructureToMap(plan, saved);
            if (records.Count > 0) table["prefabOverrides"] = records;
            else table.Remove("prefabOverrides");
        }

        static IEnumerable<(string bindingKey, string unity)> MasterParts(AddPlan plan)
        {
            foreach (var a in plan.added)
            {
                yield return (a.bindingKey, a.unity);
                foreach (var p in a.places ?? Enumerable.Empty<AddPlace>()) yield return (p.bindingKey, p.unity);
                foreach (var p in a.members ?? Enumerable.Empty<AddPlace>()) yield return (p.bindingKey, p.unity);
            }
        }

        static Dictionary<string, string> MasterIds(List<object> bindings) =>
            bindings.Select(r => r.Arr()).Where(r => RuleTable.Valid(r) && RuleTable.Whole(r))
                .ToDictionary(r => r[0].Str(), r => r[2].Str(), StringComparer.Ordinal);

        static StructurePlan MasterStructure(string key, AddPlan plan)
        {
            string RequireKey(string name)
            {
                if (string.IsNullOrEmpty(name)) throw new InvalidOperationException("Missing member identity in " + key);
                return name;
            }
            if (plan.added.Count == 0 || RequireKey(plan.added[0].bindingKey) != key || plan.added[0].template != null)
                throw new InvalidOperationException("Invalid generated master " + key);
            var root = plan.added[0];
            var rest = new List<AddNode>(plan.added.Count - 1);
            for (var i = 1; i < plan.added.Count; i++)
            {
                var a = plan.added[i];
                rest.Add(new AddNode
                {
                    key = RequireKey(a.bindingKey),
                    unity = a.unity,
                    parent = a.parent,
                    template = a.template,
                    siblingIndex = a.siblingIndex,
                    components = a.components,
                    places = (a.places ?? new List<AddPlace>()).Select(p => new AddPlace
                    {
                        key = RequireKey(p.bindingKey), source = p.source, unity = p.unity, bindingKey = p.bindingKey, components = p.components,
                    }).ToList(),
                    removals = a.removals ?? new List<StructureRemoval>(),
                });
            }
            return new StructurePlan
            {
                key = key,
                unity = root.unity,
                places = (root.places ?? new List<AddPlace>()).Select(p => new AddPlace
                {
                    key = RequireKey(p.bindingKey), source = p.source, unity = p.unity, bindingKey = p.bindingKey, components = p.components,
                }).ToList(),
                removals = root.removals ?? new List<StructureRemoval>(),
                added = rest,
            };
        }

        static void RememberMasterStructure(Dictionary<string, object> table, string key, AddPlan plan, List<object> bindings)
        {
            var ids = MasterIds(bindings);
            var saved = MasterParts(plan).ToDictionary(p => p.unity, p => ids[p.bindingKey], StringComparer.Ordinal);
            MasterRecords.SetStructure(table, key, StructureToMap(MasterStructure(key, plan), id => saved[id]));
        }

        static void RememberMaster(Dictionary<string, object> table, string key, string fingerprint) =>
            MasterRecords.SetFingerprint(table, key, fingerprint);

        static StructurePlan LegacyMaster(string key, Dictionary<string, string> ids, Dictionary<string, GameObject> known)
        {
            var added = new List<AddNode>();
            foreach (var pair in ids)
            {
                if (pair.Key == key) continue;
                if (!known.TryGetValue(pair.Value, out var go))
                    throw new InvalidOperationException("Missing legacy master member " + pair.Key);
                if (PrefabUtility.IsPartOfPrefabInstance(go) && !PrefabUtility.IsOutermostPrefabInstanceRoot(go) &&
                    !PrefabUtility.IsAddedGameObjectOverride(go)) continue;
                var template = PrefabUtility.IsAnyPrefabInstanceRoot(go)
                    ? AssetDatabase.AssetPathToGUID(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go)) : null;
                added.Add(new AddNode { key = pair.Key, unity = pair.Value, template = template });
            }
            return new StructurePlan { key = key, unity = ids[key], added = added };
        }

        AddPlan PlanMasterStructure(string file, string key, string gid, string path, List<string> types, string fingerprint)
        {
            var table = Workspace.TableOf(w.TextOf(file));
            var slots = MasterRecords.SlotsOf(table, key);
            var plan = InProcess.InProcessKernel.PlanAdd(w, null, Apply.Holder, refresh: false,
                componentRoot: key, refreshMaster: gid, planMaster: true, additiveTypes: types, componentSlots: slots);
            if (!plan.ok || plan.fingerprint != fingerprint)
                throw new InvalidOperationException(plan.error ?? "Design changed while syncing " + key);
            if (plan.faults.Any(f => f.kind == "unplaceable") ||
                plan.added.Any(e => e.copy != null) ||
                plan.outcomes.Values.Any(v => v is "blocked" or "waiting" or "kept"))
            {
                var name = plan.added.FirstOrDefault()?.name ?? Path.GetFileNameWithoutExtension(path);
                var rejected = plan.outcomes.Where(x => x.Value is "kept" or "blocked" or "waiting").Select(x => x.Key).ToList();
                string Label(string id) => Path.GetFileNameWithoutExtension(PrefabDraft.AssetPathOf(id)) ?? id;
                string AssetName(string id) => Path.GetFileNameWithoutExtension(PrefabDraft.AssetPathOf(id)) ?? "Missing prefab";
                var mismatches = plan.faults.Where(f => f.kind == "mismatch" && f.source != null && rejected.Contains(f.source)).ToList();
                var conflicts = mismatches.Select(f =>
                    $"{f.source.Split(';').Last()}  当前 {Label(f.target)}，映射 {Label(f.master)}").ToList();
                var choices = mismatches.Select(f => (f.source, AssetName(f.target), AssetName(f.master))).ToList();
                var details = conflicts.Count > 0 ? string.Join("\n", conflicts.Take(6))
                    : "未能生成完整的组件层级，请检查嵌套引用和放置规则。 " + string.Join(", ", rejected.Take(6));
                throw new StructureConflict($"{name} 结构冲突，已停止同步。\n{details}\n请在 Rules 核对组件映射和原实例，确认后再同步。\n{path}", name, choices);
            }
            return plan;
        }

        bool RefreshMasterStructure(string file, string key, string gid, string path, AddPlan plan)
        {
            var table = Workspace.TableOf(w.TextOf(file));
            var desired = MasterStructure(key, plan);
            var bindings = MasterRecords.BindingsOf(table, key);
            var oldIds = MasterIds(bindings);
            using var draft = new PrefabDraft(path);
            var asset = draft.Asset;
            if (Apply.Gid(asset) != gid) throw new InvalidOperationException("Master root changed for " + key);
            var known = draft.Members();
            var old = MasterRecords.StructureOf(table, key) is object rawOld
                ? RecordToStructure(rawOld)
                : LegacyMaster(key, oldIds, known);
            if (old.unity != gid || old.added.Any(e => !oldIds.TryGetValue(e.key, out var id) || id != e.unity))
                throw new InvalidOperationException("Stale member records for " + key);
            var created = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            var changed = Apply.Reconcile(draft.Root, desired, old, known, created,
                problem => throw new InvalidOperationException(problem), master: true);
            if (changed)
            {
                var deleted = new HashSet<string>(known.Where(p => p.Value == null).Select(p => p.Key), StringComparer.Ordinal);
                if (deleted.Count > 0)
                {
                    var removed = new HashSet<GameObject>(asset.GetComponentsInChildren<Transform>(true)
                        .Select(t => t.gameObject).Where(go => deleted.Contains(Apply.Gid(go))));
                    var paths = Workspace.RowsOf(table).Concat(MasterRecords.AllBindings(table).Values
                        .SelectMany(group => group.Select(row => row.Arr())))
                        .Where(r => IsRow(r) && Whole(r)).Select(r => PrefabDraft.AssetPathOf(r[2].Str()))
                        .Where(p => p != null && p != path && p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                        .Distinct().Where(p => AssetDatabase.GetDependencies(p, true).Contains(path));
                    Apply.CheckMasterLinks(removed, paths);
                }
                draft.Save(w);
            }
            var next = new List<object>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (bindingKey, unity) in MasterParts(plan))
            {
                var go = created[unity];
                var id = Apply.GidInAsset(go, path);
                if (PrefabDraft.AssetPathOf(id) != path || !seen.Add(id) ||
                    (oldIds.TryGetValue(bindingKey, out var prior) && known.TryGetValue(prior, out var retained) &&
                     retained != null && (retained != go || prior != id)))
                    throw new InvalidOperationException("Cannot preserve master identity " + bindingKey);
                next.Add(new List<object> { bindingKey, "", id, "" });
            }
            next.AddRange(bindings.Where(r => !Whole(r.Arr())));
            MasterRecords.SetBindings(table, key, next);
            RememberMasterStructure(table, key, plan, next);
            var written = w.WrittenOverridesAt(file);
            draft.Prune(written);
            w.WriteRecordsAtomic(file, Workspace.RecordsText(Workspace.RowsOf(table), written, table), true);
            w.Commit();
            return changed;
        }

        async Task<bool> SyncMasters(InProcess.StructurePlanResult plan, string file, int group, List<string> types, Action<string> status)
        {
            var table = Workspace.TableOf(w.TextOf(file));
            var completed = new Dictionary<string, string>(StringComparer.Ordinal);
            var issues = new List<string>();
            var writes = 0;
            AddPlan firstPlan = null;
            var plans = new List<(string key, string gid, string path, string fingerprint)>();
            for (var i = 0; i < plan.masters.Count; i++)
            {
                var key = plan.masters[i].key;
                var fingerprint = plan.masters[i].fingerprint;
                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(fingerprint) || MasterRecords.FingerprintOf(table, key) == fingerprint) continue;
                var root = MasterRecords.BindingsOf(table, key).Select(r => r.Arr())
                    .FirstOrDefault(r => IsRow(r) && Whole(r) && r[0].Str() == key);
                if (root == null || w.PrefabRule("prefabComponents", key) != null) continue;
                var gid = root[2].Str();
                var path = PrefabDraft.AssetPathOf(gid);
                if (string.IsNullOrEmpty(path) || !path.StartsWith(RoundtripSettings.Generated.TrimEnd('/') + "/", StringComparison.Ordinal) ||
                    !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                var stage = PrefabStageUtility.GetCurrentPrefabStage();
                if (stage != null && stage.assetPath == path && stage.scene.isDirty)
                    throw new InvalidOperationException("Save unsaved prefab changes first: " + path);
                status?.Invoke($"Checking components ({i + 1}/{plan.masters.Count})");
                var answer = PlanMasterStructure(file, key, gid, path, types, fingerprint);
                if (plans.Count == 0) firstPlan = answer;
                plans.Add((key, gid, path, fingerprint));
            }
            for (var i = 0; i < plans.Count; i++)
            {
                var (key, gid, path, fingerprint) = plans[i];
                status?.Invoke($"Syncing components ({i + 1}/{plans.Count})");
                var current = i == 0 ? firstPlan : PlanMasterStructure(file, key, gid, path, types, fingerprint);
                if (RefreshMasterStructure(file, key, gid, path, current)) writes++;
                var slots = MasterRecords.SlotsOf(table, key);
                await Sync(group, componentRoot: key, componentPath: path, refreshMaster: gid,
                    componentSlots: slots, additiveTypes: types);
                writes += lastWrites;
                if (lastWrites > 0) Kernel.NotifyPathsInvalidated(new[] { path });
                if (string.IsNullOrEmpty(lastSyncIssue)) completed[key] = fingerprint;
                else issues.Add(path + "\n" + lastSyncIssue);
            }
            lastWrites = writes;
            lastSyncIssue = issues.Count > 0 ? string.Join("\n", issues) : null;
            if (completed.Count == 0) return writes > 0;
            table = Workspace.TableOf(w.TextOf(file));
            foreach (var item in completed) RememberMaster(table, item.Key, item.Value);
            w.WriteRecordsAtomic(file, Workspace.PairsText(Workspace.RowsOf(table), table), true);
            w.Commit();
            return true;
        }

        async Task<bool> SyncStructures(int group, Action<string> status)
        {
            if (string.IsNullOrEmpty(w.CurrentDoc) || !w.Tables().Any(RoundtripSettings.IsBuiltinDefault)) return false;
            var file = RoundtripSettings.RecordsFile(w.CurrentDoc);
            var table = Workspace.TableOf(w.TextOf(file));
            if (MasterRecords.AllBindings(table).Count == 0) return false;
            var previousRaw = table.At("prefabOverrides").Obj() ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var previous = previousRaw.ToDictionary(kv => kv.Key, kv => RecordToStructure(kv.Value), StringComparer.Ordinal);
            var types = AdditiveInputTypes();

            InProcess.StructurePlanResult Plan(bool mastersOnly = false)
            {
                var fps = MasterRecords.AllFingerprints(table);
                var result = InProcess.InProcessKernel.PlanStructures(w, previous.Keys.ToList(), mastersOnly, fps, types);
                if (!result.ok) throw new InvalidOperationException(result.error ?? "Missing structural prefab plan");
                return result;
            }
            async Task<InProcess.StructurePlanResult> WithDependencies(bool mastersOnly)
            {
                var result = Plan(mastersOnly);
                if (result.components.Count == 0) return result;
                await GenerateDependencies(result.components.Cast<object>().ToList(), new List<UnityEngine.Object>(), new HashSet<string>(),
                    RoundtripSettings.Generated, group, types, status);
                table = Workspace.TableOf(w.TextOf(file));
                result = Plan(mastersOnly);
                if (result.components.Count > 0) throw new InvalidOperationException("Missing nested prefab dependency");
                return result;
            }

            var masters = await WithDependencies(true);
            var refreshedMasters = await SyncMasters(masters, file, group, types, status);
            if (refreshedMasters) table = Workspace.TableOf(w.TextOf(file));
            var answer = await WithDependencies(false);
            var changed = answer.structures
                .Where(plan => StructureSignature(plan) != StructureSignature(previous.TryGetValue(plan.key, out var p) ? p : null))
                .GroupBy(plan => PrefabDraft.AssetPathOf(plan.unity)).ToList();
            if (changed.Count == 0) return refreshedMasters;
            var rows = w.RowsAt(file);
            var written = w.WrittenOverridesAt(file);
            foreach (var asset in changed)
            {
                var path = asset.Key;
                if (string.IsNullOrEmpty(path) || !path.StartsWith(RoundtripSettings.Generated.TrimEnd('/') + "/", StringComparison.Ordinal) ||
                    !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Refusing structural sync outside generated assets: " + path);
                ReconcileStructures(path, asset, previous, table, rows, written, answer);
            }
            w.WriteRecordsAtomic(file, Workspace.RecordsText(rows, written, table), true);
            w.Commit();
            return true;
        }

        void ReconcileStructures(string path, IEnumerable<StructurePlan> plans, Dictionary<string, StructurePlan> previous,
            Dictionary<string, object> table, List<List<object>> rows, List<List<string>> written, InProcess.StructurePlanResult answer)
        {
            using var draft = new PrefabDraft(path);
            var known = draft.Members();
            var created = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            var obsolete = new HashSet<string>(StringComparer.Ordinal);
            var changed = false;
            if (answer.designNodes.Count != 0)
            {
                var objects = known.ToDictionary(p => p.Key, p => (UnityEngine.Object)p.Value);
                foreach (var (owner, field) in DesignLinkWriter.MissingOptionalLinks(answer.designNodes, objects))
                {
                    if (owner == null || owner.transform.root != draft.Root.transform) continue;
                    using var so = new SerializedObject(owner);
                    var prop = so.FindProperty(field);
                    if (prop == null || prop.propertyType != SerializedPropertyType.ObjectReference ||
                        prop.objectReferenceInstanceIDValue == 0) continue;
                    prop.objectReferenceValue = null;
                    changed |= so.ApplyModifiedPropertiesWithoutUndo();
                }
            }
            foreach (var plan in plans)
            {
                previous.TryGetValue(plan.key, out var old);
                if (!known.TryGetValue(plan.unity, out var host) || host == null ||
                    !rows.Any(r => IsRow(r) && Whole(r) && r[0].Str() == plan.key && r[2].Str() == plan.unity) ||
                    (old != null && (old.unity != plan.unity || old.template != plan.template)) ||
                    PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(host) != AssetDatabase.GUIDToAssetPath(plan.template))
                    throw new InvalidOperationException("Changed or missing prefab placement: " + plan.key);
                if (old != null) foreach (var child in old.added) obsolete.Add(child.unity);
                changed |= Apply.Reconcile(host, plan, old ?? new StructurePlan { key = plan.key, unity = plan.unity, template = plan.template },
                    known, created, message => generationWarnings.Add(message));
            }
            if (changed) draft.Save(w);
            var ids = created.ToDictionary(p => p.Key, p => Apply.GidInAsset(p.Value, path), StringComparer.Ordinal);
            string Saved(string id) => ids.TryGetValue(id, out var saved) ? saved : id;
            rows.RemoveAll(r => IsRow(r) && Whole(r) && obsolete.Contains(r[2].Str()));
            foreach (var plan in plans)
            {
                foreach (var child in plan.added)
                {
                    var id = ids[child.unity];
                    if (PrefabDraft.AssetPathOf(id) != path || rows.Any(r => IsRow(r) && Whole(r) && r[0].Str() == child.key))
                        throw new InvalidOperationException("Ambiguous prefab member " + child.key);
                    rows.Add(new List<object> { child.key, "", id, "" });
                }
                RememberStructure(table, plan, Saved);
            }
            draft.Prune(written);
        }
    }
}
