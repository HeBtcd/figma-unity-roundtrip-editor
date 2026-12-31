using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace F2U
{
    sealed partial class RoundtripActions
    {
        readonly Workspace w;
        readonly EditorState state;
        readonly Func<Dictionary<string, object>, Dictionary<string, object>> reqFactory;
        readonly Func<string, string> figmaKindOf;
        readonly Action<string> onError;
        readonly Func<bool, Task> reloadCallback;
        readonly Action<List<Leaf>> onSyncLeaves;
        readonly Action<List<List<object>>, List<List<object>>> onRulesMutated;

        public event Action<OperationResult> Completed;
        public string LastResultDetail { get; private set; }
        public string LastFailure { get; private set; }
        public Exception Failure { get; private set; }
        public readonly List<(string kind, string source, string field, bool outside)> ReviewItems = new List<(string, string, string, bool)>();

        public void ReportFailure(string prefix, Exception exception)
        {
            Failure = exception;
            LastFailure = prefix + exception.Message;
            onError?.Invoke(LastFailure);
        }
        int lastWrites;
        string lastSyncIssue;
        readonly List<(int pass, int planned, int issues, string note)> outsidePlans = new List<(int, int, int, string)>();
        readonly List<string> generationWarnings = new List<string>();
        readonly Dictionary<Object, List<RenderNotice>> renderLimits = new Dictionary<Object, List<RenderNotice>>();
        public List<RenderNotice> LastRenderNotices { get; private set; } = new List<RenderNotice>();
        public string LastResultIssue { get; private set; }
        public Object LastOutput { get; private set; }
        public List<object> LastFontIssues { get; private set; } = new List<object>();

        void ReportResult(string action, string label, Object output = null)
        {
            var path = output != null ? AssetDatabase.GetAssetPath(output) : null;
            var limits = LastRenderNotices = renderLimits.Where(kv => kv.Key != null).SelectMany(kv => kv.Value).ToList();
            var notes = "";
            if (output != null && generationWarnings.Count > 0)
            {
                notes += "\n\nDuring generation (before sync)\n" + string.Join("\n", generationWarnings);
            }
            notes += RenderNotice.Block(limits);
            if (outsidePlans.Count > 0)
            {
                var peak = outsidePlans.Max(x => x.planned);
                var issues = outsidePlans.Max(x => x.issues);
                if (peak > 0) label += " (includes plans outside selection)";
                var scope = new List<string>();
                if (peak > 0) scope.Add($"{peak} planned writes");
                if (issues > 0) scope.Add($"{issues} issues");
                // Plans can repeat as the document settles. Group identical reports and never add their counts.
                notes += "\n\nElsewhere in the document, " + string.Join(", ", scope) + " (peak per pass)\n"
                    + string.Join("\n", outsidePlans.GroupBy(x => x.note).Select(g =>
                        (g.Count() == 1 ? "Pass " : "Passes ") + string.Join(", ", g.Select(x => x.pass)) + "\n" + g.Key));
            }
            if (limits.Count > 0 || (output != null && generationWarnings.Count > 0)) label += " with warnings";
            var detail = string.IsNullOrEmpty(path) ? label : label + "\n" + path;
            LastOutput = output;
            LastResultIssue = null;
            if (!string.IsNullOrEmpty(lastSyncIssue))
            {
                LastResultIssue = label + ". " + lastSyncIssue + (string.IsNullOrEmpty(path) ? "" : "\n" + path) + notes;
                onError?.Invoke(LastResultIssue);
                return;
            }
            LastResultDetail = detail + notes;
            Completed?.Invoke(OperationResult.Sync(action, this, output));
        }

        public RoundtripActions(
            Workspace w,
            EditorState state,
            Func<Dictionary<string, object>, Dictionary<string, object>> reqFactory,
            Func<string, string> figmaKindOf,
            Action<string> onError,
            Func<bool, Task> reloadCallback,
            Action<List<Leaf>> onSyncLeaves,
            Func<EditorFoldState> current,
            Action<List<List<object>>, List<List<object>>> onRulesMutated = null)
        {
            this.current = current;
            this.w = w;
            this.state = state;
            this.reqFactory = reqFactory;
            this.figmaKindOf = figmaKindOf;
            this.onError = onError;
            this.reloadCallback = reloadCallback;
            this.onSyncLeaves = onSyncLeaves;
            this.onRulesMutated = onRulesMutated;
        }

        readonly Func<EditorFoldState> current;
        internal bool ValidationPending => current().Nodes?.Any(n => n.validationPending) == true;
        internal bool CanEditRules => !state.IsBusy(BusyDomain.Unity) && !state.IsBusy(BusyDomain.Doc) &&
            !string.IsNullOrEmpty(w.CurrentDoc) && w.CurrentDoc == current().CurrentDoc;
        internal bool CanWriteAssets => CanEditRules && !state.BlockingBusy && !ValidationPending;
        internal bool CanSaveRules => !state.BlockingBusy && EditorState.PendingRuleFileCount() > 0;

        bool IsCurrent(TreeNode node) => node != null && current().FindNode(node.id) == node;

        internal bool TablePinned(string path) => w.IsWriteTarget(path) ||
            RoundtripSettings.SamePath(path, RoundtripSettings.DocumentRule(w.CurrentDoc));

        internal int AdjacentTable(string path, int direction)
        {
            if (state.BlockingBusy || TablePinned(path) || (direction != 1 && direction != -1)) return -1;
            var tables = RoundtripSettings.Tables;
            var index = tables.FindIndex(t => RoundtripSettings.SamePath(t, path));
            if (index < 0) return -1;
            for (var i = index + direction; i >= 0 && i < tables.Count; i += direction)
                if (!TablePinned(tables[i])) return i;
            return -1;
        }

        internal bool MoveTable(string path, int direction)
        {
            var next = AdjacentTable(path, direction);
            if (next < 0) return false;
            var index = RoundtripSettings.Tables.FindIndex(t => RoundtripSettings.SamePath(t, path));
            RoundtripSettings.MoveTable(index, next - index);
            return true;
        }

        internal bool RemoveTable(string path)
        {
            if (state.BlockingBusy || EditorState.PendingRulePaths().Any(p => RoundtripSettings.SamePath(p, path))
                || !RoundtripSettings.Tables.Any(p => RoundtripSettings.SamePath(p, path))) return false;
            RoundtripSettings.RemoveTable(path);
            return true;
        }

        internal bool AddTable(string path)
        {
            if (state.BlockingBusy || string.IsNullOrEmpty(path)) return false;
            var table = RoundtripSettings.ToProjectPath(path);
            if (string.IsNullOrEmpty(table) || RoundtripSettings.Tables.Any(p => RoundtripSettings.SamePath(p, table))) return false;
            RoundtripSettings.AddTable(table);
            return true;
        }

        internal bool ChooseWriteTarget(string path)
        {
            if (state.BlockingBusy) return false;
            if (!string.IsNullOrEmpty(path) && (!CanEditRules || !w.TablePresent(path)
                || !RoundtripSettings.Tables.Any(t => RoundtripSettings.SamePath(t, path))
                || EditorState.Unwritable(path) != null || RoundtripSettings.IsBuiltinDefault(path))) return false;
            RoundtripSettings.SetWriteTarget(path);
            return true;
        }

        internal bool ChooseOutputFolder(string path)
        {
            if (state.BlockingBusy || !AssetDatabase.IsValidFolder(path) ||
                !(path == "Assets" || path.StartsWith("Assets/", StringComparison.Ordinal))) return false;
            RoundtripSettings.SetPaths(RoundtripSettings.Bindings, path, RoundtripSettings.Records);
            return true;
        }

        internal bool DocumentEditable(string doc) => CanEditRules && !string.IsNullOrEmpty(doc)
            && RoundtripSettings.SamePath(doc, RoundtripSettings.DocumentRule(w.CurrentDoc))
            && w.IsWriteTarget(doc) && EditorState.CurrentWriteTarget(w, out _) != null;

        internal bool SetExpanded(string doc, int version, string key, bool expand, string label) =>
            DocumentEditable(doc) && version == w.WorkspaceVersion &&
            w.SetOption(doc, "expandComponents", key, expand, label);

        internal bool ExcludePrefab(string doc, int version, string guid, bool exclude) =>
            DocumentEditable(doc) && version == w.WorkspaceVersion && !string.IsNullOrEmpty(guid) &&
            w.SetOption(doc, "useFigmaLayers", guid, exclude, exclude ? "Use Figma layers" : "Restore prefab");

        internal bool ExcludeRule(string doc, int version, string table, List<object> row, bool exclude) =>
            DocumentEditable(doc) && version == w.WorkspaceVersion && w.SetRuleExcluded(doc, table, row, exclude);

        internal Task<bool> PairAsset(string write, HashSet<string> keys, string asset)
        {
            if (!CanEditRules || !w.IsWriteTarget(write) || string.IsNullOrEmpty(asset)) return Task.FromResult(false);
            var replace = w.RowsAt(write).Where(row => IsRow(row) && keys.Contains(row[0] as string) && Whole(row)).ToList();
            var add = keys.OrderBy(k => k, StringComparer.Ordinal)
                .Select(k => new List<object> { k, "", asset, "" }).ToList();
            return SetRows("Pair Asset", add, replace);
        }

        internal Task<bool> SetLayerScope(TreeNode node, string key, string scope)
        {
            if (!CanEditRules || !IsCurrent(node) || !node.names.Contains(key)) return Task.FromResult(false);
            var index = node.names.IndexOf(key);
            if (index < node.scopes.Count && node.scopes[index] == "type") return Task.FromResult(false);
            if (scope == "pass" && (node.children == null || node.children.Count == 0) && node.type != "FRAME") scope = "none";
            var pass = scope == "pass";
            if (!pass && scope != "none") return Task.FromResult(false);
            var previous = pass ? FigmaTreePane.ResolveExcludeKey(node) : FigmaTreePane.ResolvePassKey(node);
            var remove = new List<List<object>>();
            if (!string.IsNullOrEmpty(previous) && (pass ? FigmaTreePane.IsExcluded(node) : FigmaTreePane.IsPassThrough(node)))
            {
                var row = new List<object> { previous, "", pass ? "none" : "pass", "" };
                if (w.IsWritableRow(row)) remove.Add(row);
            }
            RoundtripWindow.LogGesture("scope-" + scope, key);
            return SetRows(pass ? "Pass-through" : "Exclude",
                new List<List<object>> { new List<object> { key, "", scope, "" } }, remove);
        }

        (string doc, int version) Stamp => (w.CurrentDoc, w.WorkspaceVersion);

        void Validate((string doc, int version) stamp)
        {
            if (stamp != Stamp) throw new InvalidOperationException("文档或配对已变化，请重新操作。");
        }

        internal Func<bool> CaptureEdit()
        {
            var stamp = Stamp;
            var target = RoundtripSettings.WriteTargetOf(stamp.doc);
            return () => CanEditRules && stamp == Stamp
                && RoundtripSettings.SamePath(target, RoundtripSettings.WriteTargetOf(stamp.doc));
        }

        internal Action PrepareUnpair(IReadOnlyList<TreeNode> nodes)
        {
            var valid = CaptureEdit();
            var selected = nodes.ToArray();
            var rows = selected.Select(n => n?.pair?.ToList()).ToArray();
            return () =>
            {
                if (!valid()) return;
                for (var i = 0; i < selected.Length; i++)
                    if (!IsCurrent(selected[i]) || !IsRow(rows[i]) || !IsRow(selected[i].pair)
                        || !Workspace.Same(rows[i], selected[i].pair) || !w.IsWritableRow(rows[i])) return;
                _ = UnpairBulk(selected);
            };
        }

        internal Task<bool> Unbind(List<List<object>> rows)
        {
            if (!CanEditRules || rows == null || rows.Count == 0 ||
                rows.Any(row => !IsRow(row) || !w.IsWritableRow(row))) return Task.FromResult(false);
            return SetRows(rows.Count == 1 ? "Unpair" : "Unbind All", null, rows);
        }

        internal Task AutoSync(string path, TreeNode root)
        {
            if (!CanWriteAssets || path != w.CurrentDoc || !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                || !IsCurrent(root) || !string.IsNullOrEmpty(current().LastError)
                || !w.PrefabRule("prefabExports", root.key).At("auto").Flag()
                || string.IsNullOrEmpty(root.unity) || Apply.Resolve(root.unity) == null
                || !w.RowsReadOnlyAt(RoundtripSettings.RecordsFile(path))
                    .Any(row => row[0].Str() == root.key && row[2].Str() == root.unity))
                return Task.CompletedTask;
            return RunSync(true);
        }

        static bool Whole(List<object> row) => RuleTable.Whole(row);
        static bool IsRow(List<object> row) => RuleTable.Valid(row);
        static bool ObjectTarget(string gid) =>
            gid != null && (gid.StartsWith("GlobalObjectId_V1-2-", StringComparison.Ordinal)
                || (gid.StartsWith("GlobalObjectId_V1-1-", StringComparison.Ordinal) && (PrefabDraft.AssetPathOf(gid) ?? "").EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)));

        internal Task<bool> BindProperty(string key, string field, string address, string target, string property)
        {
            try
            {
                var primary = RoundtripCompanions.PrimaryProperty(target, field, property);
                return SetPair(new List<object> { key, field, address, primary }, true, "Bind property");
            }
            catch (Exception error)
            {
                onError?.Invoke(error.Message);
                return Task.FromResult(false);
            }
        }

        public Task<bool> SetPair(List<object> pair, bool on, string label)
        {
            if (!CanEditRules) return Task.FromResult(false);
            RoundtripWindow.LogGesture(on ? "pair" : "unpair", pair);
            if (!IsRow(pair)) return Task.FromResult(false);
            return on ? SetRows(label, new List<List<object>> { pair }, null)
                      : SetRows(label, null, new List<List<object>> { pair });
        }

        internal static List<TreeNode> TopMostNodes(IReadOnlyList<TreeNode> nodes, Func<string, TreeNode> findNode)
        {
            if (nodes == null) return new();
            var valid = nodes.Where(n => !string.IsNullOrEmpty(n?.id)).ToList();
            if (findNode == null || valid.Count == 0) return valid;
            var selected = valid.Select(n => n.id).ToHashSet();
            return valid.FindAll(n =>
            {
                for (var x = n; x.parent != null && findNode(x.parent) is TreeNode parent; x = parent)
                    if (selected.Contains(parent.id)) return false;
                return true;
            });
        }

        internal static List<TreeNode> GeneratableRoots(IReadOnlyList<TreeNode> nodes, Func<string, TreeNode> findNode)
            => TopMostNodes(nodes, findNode).FindAll(FigmaTreePane.CanGenerateNode);

        public Task<bool> SetBulkWholeRule(IReadOnlyList<TreeNode> nodes, string sentinel, bool on, string label, Func<string, TreeNode> findNode)
        {
            if (!CanEditRules || nodes == null || nodes.Count == 0 || nodes.Any(n => !IsCurrent(n))) return Task.FromResult(false);
            string Key(TreeNode n) => (on ? null : sentinel) switch {
                "none" => FigmaTreePane.ResolveExcludeKey(n),
                "pass" => FigmaTreePane.ResolvePassKey(n),
                _ => n.names?.FirstOrDefault()
            };
            var effective = on ? TopMostNodes(nodes, findNode) : nodes;
            var rows = effective.Select(Key).Where(k => !string.IsNullOrEmpty(k)).Distinct()
                .Select(key => new List<object> { key, "", sentinel, "" }).ToList();
            if (rows.Count == 0) return Task.FromResult(false);
            RoundtripWindow.LogGesture(on ? "bulk-" + sentinel : "bulk-un-" + sentinel, rows.Count);
            return on ? SetRows(label, rows, null) : SetRows(label, null, rows);
        }

        public Task<bool> SetNodeScope(TreeNode n, string targetScope) =>
            n == null ? Task.FromResult(false) : SetBulkScope(new[] { n }, targetScope, null);

        public Task<bool> SetBulkScope(IReadOnlyList<TreeNode> nodes, string targetScope, Func<string, TreeNode> findNode)
        {
            if (!CanEditRules || nodes == null || nodes.Count == 0 || nodes.Any(n => !IsCurrent(n)) ||
                targetScope is not ("none" or "pass" or "normal")) return Task.FromResult(false);
            var roots = targetScope == "none" && findNode != null ? TopMostNodes(nodes, findNode).ToHashSet() : null;
            var add = new List<List<object>>();
            var remove = new List<List<object>>();
            var seen = new HashSet<(bool insert, string key, string rule)>();
            void Edit(bool insert, string key, string rule)
            {
                if (!string.IsNullOrEmpty(key) && seen.Add((insert, key, rule)))
                    (insert ? add : remove).Add(new() { key, "", rule, "" });
            }
            foreach (var node in nodes)
            {
                var scope = targetScope == "pass" && !(node.children?.Count > 0) ? "none" : targetScope;
                var excluded = FigmaTreePane.IsExcluded(node);
                var pass = FigmaTreePane.IsPassThrough(node);
                if (excluded && scope != "none") Edit(false, FigmaTreePane.ResolveExcludeKey(node), "none");
                if (pass && scope != "pass") Edit(false, FigmaTreePane.ResolvePassKey(node), "pass");
                if (scope == "normal" || (scope == "none" ? excluded : pass) || roots != null && !roots.Contains(node)) continue;
                Edit(true, node.names?.FirstOrDefault(), scope);
            }
            if (seen.Count == 0) return Task.FromResult(false);
            var label = targetScope == "pass" ? "Pass-through" : targetScope == "none" ? "Exclude" : "Include";
            RoundtripWindow.LogGesture(nodes.Count > 1 ? "bulk-scope-" + targetScope : "scope-" + targetScope, add.Count + remove.Count);
            return SetRows(label, add, remove);
        }

        internal bool CanDetachRecord(TreeNode node)
        {
            if (node == null || node.validationPending || node.corrKind != "record" || string.IsNullOrEmpty(w.CurrentDoc)
                || !IsRow(node.pair) || !Whole(node.pair) || node.pair[2].Str() != node.unity) return false;
            var file = RoundtripSettings.RecordsFile(w.CurrentDoc);
            return !string.IsNullOrEmpty(file) && w.HasRow(file, node.pair) && File.Exists(file)
                && (File.GetAttributes(file) & FileAttributes.ReadOnly) == 0;
        }

        internal Task<bool> UnpairNode(TreeNode node)
        {
            if (!CanWriteAssets || !IsCurrent(node)) return Task.FromResult(false);
            if (node.corrKind != "record") return Unbind(new List<List<object>> { node.pair });
            if (!CanDetachRecord(node)) return Task.FromResult(false);
            var file = RoundtripSettings.RecordsFile(w.CurrentDoc);
            var table = Workspace.TableOf(w.TextOf(file));
            var rows = table.At("pairs").Arr();
            var removed = rows.RemoveAll(r => r is List<object> pair && IsRow(pair) && Workspace.Same(pair, node.pair));
            if (removed != 1) return Task.FromResult(false);
            var pairToRemove = node.pair;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Unpair");
            var detached = table.At("detachedNodes").Arr() ?? new List<object>();
            if (!detached.Contains(pairToRemove[0])) detached.Add(pairToRemove[0]);
            table["detachedNodes"] = detached;
            w.WriteRecordsAtomic(file, Json.Write(table), true, "Unpair");
            w.Commit();
            RoundtripWindow.LogGesture("unpair-record", pairToRemove);
            onRulesMutated?.Invoke(null, new List<List<object>> { pairToRemove });
            return Task.FromResult(true);
        }

        public Task<bool> UnpairBulk(IReadOnlyList<TreeNode> nodes)
        {
            if (!CanEditRules || nodes == null || nodes.Any(n => !IsCurrent(n))) return Task.FromResult(false);
            var seen = new HashSet<RowKey>();
            var remove = nodes.Select(n => n.pair).Where(row => IsRow(row) && w.IsWritableRow(row)
                && seen.Add(new RowKey(row))).ToList();
            if (remove.Count == 0) return Task.FromResult(false);
            RoundtripWindow.LogGesture("bulk-unpair", remove.Count);
            return SetRows("Unpair", null, remove);
        }

        public async Task<int> GenerateBulk(IReadOnlyList<TreeNode> nodes, Func<string, TreeNode> findNode)
        {
            if (!CanWriteAssets || nodes == null || nodes.Count == 0 || nodes.Any(n => !IsCurrent(n))) return 0;
            using var hold = RoundtripWindow.Hold();
            var eligible = new List<TreeNode>();
            var skipped = new List<TreeNode>();
            foreach (var node in TopMostNodes(nodes, findNode))
                (FigmaTreePane.CanGenerateNode(node) ? eligible : skipped).Add(node);
            string SkippedNames() => string.Join(", ", skipped.Select(n => n.name ?? n.id ?? "?"));
            if (eligible.Count == 0)
            {
                if (skipped.Count > 0) onError?.Invoke("Skipped (ineligible): " + SkippedNames());
                return 0;
            }

            using var busy = AssetBusy("Generating");
            var made = new List<Object>(eligible.Count);
            await WriteAndSync(true, busy.SetLabel, generate: async group =>
            {
                var roots = new List<object>(eligible.Count);
                var seen = new HashSet<string>();
                for (var i = 0; i < eligible.Count; i++)
                {
                    var n = eligible[i];
                    busy.SetLabel($"Generating ({i + 1}/{eligible.Count})");
                    var beforeCount = made.Count;
                    var into = n.parent != null ? findNode?.Invoke(n.parent)?.unity : null;
                    await GenerateOne(n, made, seen, RoundtripSettings.Generated, group, into, busy.SetLabel);
                    if (made.Count == beforeCount) skipped.Add(n);
                    else roots.Add(n.id);
                }
                if (made.Count > 0) RoundtripWindow.LogGesture("bulk-generate", made.Count);
                return roots;
            });

            if (skipped.Count > 0)
            {
                var note = "Skipped: " + SkippedNames();
                if (made.Count == 0)
                {
                    onError?.Invoke(string.IsNullOrEmpty(lastSyncIssue) ? note : note + " | " + lastSyncIssue);
                    return 0;
                }
                lastSyncIssue = string.IsNullOrEmpty(lastSyncIssue) ? note : lastSyncIssue + "\n" + note;
                foreach (var node in skipped) ReviewItems.Add(("skipped", node.key, null, false));
            }
            ReportResult($"Generated {made.Count}", $"Generated {made.Count} ({lastWrites} writes)", made.LastOrDefault());
            return made.Count;
        }

        public async Task<bool> SetRows(string label, List<List<object>> add, List<List<object>> remove, bool exact = false)
        {
            if (!CanEditRules) return false;
            using var hold = RoundtripWindow.Hold();
            add ??= new List<List<object>>();
            remove ??= new List<List<object>>();
            if (!add.All(IsRow) || !remove.All(IsRow)) return false;
            if (add.Count == 0 && remove.Count == 0) return false;

            var file = EditorState.CurrentWriteTarget(w, out var reason);
            if (file == null)
            {
                onError?.Invoke(reason);
                return false;
            }

            var rows = w.RowsAt(file);
            if (remove.Any(r => !w.HasRow(file, r))) return false;
            RuleTable.Edit(rows, add, remove, exact, ObjectTarget);
            var next = w.EditedRulesText(file,rows,add);
            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);
            w.Change(label,file,next);
            Undo.CollapseUndoOperations(group);
            Journal.Collapse(group);
            if (onRulesMutated != null)
            {
                onRulesMutated(add, remove);
                return true;
            }
            if (reloadCallback != null) await reloadCallback(false);
            return true;
        }

        public Task AddComponentType(TreeNode n, string key, string addr)
        {
            return AddComponentTypes(new[] { (node: n, key) }, addr);
        }

        public async Task AddComponentTypes(IEnumerable<(TreeNode node, string key)> choices, string addr)
        {
            if (!CanEditRules) return;
            var selected = choices.Where(c => c.node != null && !string.IsNullOrEmpty(c.key))
                .GroupBy(c => c.key).Select(g => g.First()).ToList();
            if (selected.Count == 0 || selected.Any(c => !IsCurrent(c.node))) return;
            var valid = CaptureEdit();
            using var busy = state.EnterBusy("Adding component", BusyDomain.Rule);
            try
            {
                var groups = InProcess.InProcessKernel.ComponentRules(w, selected.Select(c => (c.node.id, c.key)));
                if (!valid())
                {
                    onError?.Invoke("The document changed while adding the component. Select the layers again.");
                    return;
                }
                var add = new List<List<object>>();
                foreach (var (key, types) in groups)
                {
                    RoundtripWindow.LogGesture("add-component", new List<object> { key, addr });
                    foreach (var type in types.Append(addr).Distinct())
                        add.Add(new List<object> { key, "", type, "" });
                }
                if (add.Count == 0) throw new InvalidDataException("Could not read the existing component rules.");
                await SetRows("Add Component", add, null);
            }
            catch (Exception e) { onError?.Invoke(e.Message); }
        }

        public Task RemoveComponentType(List<object> row)
        {
            if (!CanEditRules || !IsRow(row) || !w.IsWritableRow(row)) return Task.CompletedTask;
            RoundtripWindow.LogGesture("remove-component", row);
            return SetRows("Remove Component", null, new List<List<object>> { row });
        }

        public bool SaveRules()
        {
            if (!CanSaveRules) return false;
            var paths = EditorState.PendingRulePaths();
            if (paths.Count == 0) return false;
            var wrote = false;
            try
            {
                foreach (var path in paths)
                {
                    var reason = EditorState.SaveBlockReason(path);
                    if (reason != null) throw new InvalidOperationException(path + "\n" + reason);
                }
                foreach (var path in paths) wrote |= w.WritePending(path);
                w.FlushPendingToDisk();
                if (EditorState.HasRulePending())
                    throw new IOException("Some rule tables are still pending. Check file permissions.");
            }
            catch (Exception ex)
            {
                onError?.Invoke("Could not save rules. " + ex.Message);
                return false;
            }
            finally
            {
                if (wrote) AssetDatabase.Refresh();
            }
            RoundtripWindow.RulesSaved();
            LastResultDetail = string.Join("\n", paths);
            Completed?.Invoke(new OperationResult("Rules saved"));
            return true;
        }

        public bool DiscardPending()
        {
            if (!CanSaveRules) return false;
            var discarded = EditorState.PendingRulePaths();
            if (discarded.Count == 0) return false;
            foreach (var path in discarded) w.SetPending(path, null);
            Journal.instance.edits.RemoveAll(e => e != null && discarded.Any(p => RoundtripSettings.SamePath(p, e.path)));
            w.Commit();
            _ = reloadCallback?.Invoke(false);
            LastResultDetail = string.Join("\n", discarded);
            Completed?.Invoke(new OperationResult("Edits discarded"));
            return true;
        }

        static Task YieldFrame()
        {
            var tcs = new TaskCompletionSource<bool>();
            EditorApplication.CallbackFunction tick = null;
            tick = () =>
            {
                EditorApplication.update -= tick;
                tcs.TrySetResult(true);
            };
            EditorApplication.update += tick;
            return tcs.Task;
        }

        EditorState.BusyScope AssetBusy(string label) =>
            state.EnterBusy(label, BusyDomain.Rule, BusyDomain.Unity, BusyDomain.Preview);

        async Task WriteAndSync(bool fresh, Action<string> status, SwapConfirmation confirm = null,
            Func<int, Task<List<object>>> generate = null)
        {
            var start = Stamp;
            await YieldFrame();
            if (generate != null) await EnsureTmp();
            Validate(start);
            using var writes = new Journal.Transaction(w);
            w.SweepDead();
            List<object> roots = null;
            if (generate != null)
            {
                generationWarnings.Clear();
                lastSyncIssue = null;
                roots = await generate(writes.Group);
                if (roots.Count == 0) return;
                status("Syncing document");
                var generated = Stamp;
                await YieldFrame();
                Validate(generated);
            }
            await Sync(writes.Group, fresh, status, confirm, roots);
            if (confirm != null && !confirm.Applied)
                throw new InvalidOperationException("The replacement was not applied. Review it again.");
            if (roots != null) w.WritePending(RoundtripSettings.Records);
            writes.Complete();
            if (reloadCallback != null && (fresh || start != Stamp || lastWrites != 0))
            {
                status("Reloading");
                await reloadCallback(roots != null || confirm != null);
            }
        }

        public async Task<Object> GeneratePrefab(TreeNode n, string folder = null, string into = null)
        {
            if (!CanWriteAssets || !IsCurrent(n)) return null;
            using var hold = RoundtripWindow.Hold();
            using var busy = AssetBusy("Generating");
            var made = new List<Object>();
            GameObject existing = null;
            await WriteAndSync(true, busy.SetLabel, generate: async group =>
            {
                var record = w.RowsReadOnlyAt(RoundtripSettings.RecordsFile(w.CurrentDoc))
                    .FirstOrDefault(row => IsRow(row) && Whole(row) && row[0].Str() == n.key
                        && (string.IsNullOrEmpty(n.unity) || row[2].Str() == n.unity));
                if (record != null) existing = ResolveGeneratedObject(record[2].Str());
                if (existing != null) made.Add(existing);
                else await GenerateOne(n, made, new HashSet<string>(), folder ?? RoundtripSettings.Generated, group, into, busy.SetLabel);
                return made.Count == 0 ? new List<object>() : new List<object> { n.id };
            });
            if (made.Count == 0)
            {
                if (string.IsNullOrEmpty(lastSyncIssue)) onError?.Invoke("No object generated for " + n.name + ". Check the layer and its rules.");
                return null;
            }
            var output = made[made.Count - 1];
            var action = existing != null ? "Synced" : string.IsNullOrEmpty(into) ? "Generated" : "Added";
            ReportResult(action + " " + n.name, action + " " + n.name + $" ({lastWrites} writes)", output);
            return output;
        }

        public async Task RunSync(bool fresh = false)
        {
            if (!CanWriteAssets) return;
            generationWarnings.Clear();
            await SyncDocument(fresh);
        }

        public async Task<bool> ConfirmSwap(TreeNode node, SwapInfo shown)
        {
            if (!CanWriteAssets || !IsCurrent(node) || shown?.owned != true || node.swap?.owned != true ||
                string.IsNullOrEmpty(node.unity) || string.IsNullOrEmpty(node.key) ||
                string.IsNullOrEmpty(shown.toAssetGuid) || shown.Selection != node.swap.Selection) return false;
            return await SyncDocument(true, new SwapConfirmation(w, node, shown));
        }

        async Task<bool> SyncDocument(bool fresh, SwapConfirmation confirm = null)
        {
            using var busy = AssetBusy(confirm == null ? "Syncing" : "Swapping Prefab");
            try
            {
                await WriteAndSync(fresh, busy.SetLabel, confirm);
                if (confirm != null) ReportResult("Prefab swapped", "Prefab swap, " + lastWrites + " writes");
                else ReportResult(lastWrites == 0 ? "No changes" : "Synced",
                    lastWrites == 0 && string.IsNullOrEmpty(lastSyncIssue) ? "No changes" : $"Synced {lastWrites} properties");
                return string.IsNullOrEmpty(lastSyncIssue);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                ReportFailure(confirm == null ? "Sync failed: " : "Prefab swap failed: ", e);
                return false;
            }
        }

        static string DroppedReport(List<(string why, Leaf leaf)> dropped, IReadOnlyDictionary<string, Object> resolved)
        {
            if (dropped.Count == 0) return null;
            string Location(Leaf leaf)
            {
                var id = leaf.Unity;
                if (!string.IsNullOrEmpty(id) && resolved.TryGetValue(id, out var target) && target != null)
                {
                    var node = target is Component component ? component.transform : (target as GameObject)?.transform;
                    if (node != null)
                        return AnimationUtility.CalculateTransformPath(node, null) + " / " + leaf.Property;
                }
                return (leaf.at ?? id) + " / " + leaf.Property;
            }
            var lines = dropped.GroupBy(d => d.why).OrderByDescending(g => g.Count()).Select(g =>
                g.Key + "\n" + string.Join("\n", g.Take(3).Select(d => "  " + Location(d.leaf))) +
                (g.Count() > 3 ? "\n  " + (g.Count() - 3) + " more" : ""));
            return "Figma Unity Roundtrip sync: " + dropped.Count + " planned write(s) not made in Unity\n" + string.Join("\n", lines);
        }

        static List<string> EnsureAssetFolders(string dir)
        {
            var newFolders = new List<string>();
            for (var d = dir; !string.IsNullOrEmpty(d) && !AssetDatabase.IsValidFolder(d); d = Path.GetDirectoryName(d)?.Replace('\\', '/'))
                newFolders.Insert(0, d);
            foreach (var d in newFolders)
            {
                var slash = d.LastIndexOf('/');
                if (slash > 0 && AssetDatabase.IsValidFolder(d.Substring(0, slash)))
                    AssetDatabase.CreateFolder(d.Substring(0, slash), d.Substring(slash + 1));
                else
                {
                    Directory.CreateDirectory(d);
                    AssetDatabase.ImportAsset(d);
                }
            }
            return newFolders;
        }

        int WriteImageAssets(List<object> imageAssets) => 0;

        sealed class SwapConfirmation
        {
            readonly string doc, key, target, selection;
            readonly int version;
            public bool Applied { get; private set; }

            public SwapConfirmation(Workspace workspace, TreeNode node, SwapInfo shown)
            {
                doc = workspace.CurrentDoc;
                version = workspace.WorkspaceVersion;
                key = node.key;
                target = node.unity;
                selection = shown.Selection;
            }

            public bool Matches(TargetOp op) => !Applied && op.kind == "swap-prefab" && op.seed == key &&
                op.target == target && op.SwapSelection == selection;

            public void Validate(Workspace workspace, IEnumerable<TargetOp> ops)
            {
                if (Applied) return;
                var candidates = ops.Where(op => op?.kind == "swap-prefab" && (op.seed == key || op.target == target)).ToArray();
                if (workspace.CurrentDoc != doc || workspace.WorkspaceVersion != version ||
                    candidates.Length != 1 || !Matches(candidates[0]))
                    throw new InvalidOperationException("The replacement changed. Review it again.");
            }

            public void Complete() => Applied = true;
        }

        int ExtendGeneratedPrefabs(IEnumerable<TargetOp> ops, Dictionary<string, Object> resolved)
        {
            var targets = new List<(string path, GameObject go, Type type, float? alpha)>();
            foreach (var op in ops)
            {
                // Materialize clipping in the asset before saving. OnValidate's delayed
                // callback may run only after the prefab contents have been unloaded.
                if (op?.kind == "set-prop" && op.property == "frameMaskDisabled" &&
                    op.value is bool disabled && !disabled && resolved.TryGetValue(op.target, out var targetClip) &&
                    targetClip is Component clip && clip is IFigmaGroupOpacity &&
                    !clip.GetComponent<UnityEngine.UI.RectMask2D>() && !PrefabUtility.IsPartOfPrefabInstance(clip))
                {
                    var pathClip = AssetDatabase.GetAssetPath(clip);
                    if (pathClip.StartsWith(RoundtripSettings.Generated.TrimEnd('/') + "/", StringComparison.Ordinal)
                        && pathClip.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                        targets.Add((pathClip, clip.gameObject, typeof(UnityEngine.UI.RectMask2D), null));
                }

                if (op?.composite == true && op.kind == "set-prop" && op.value is double opacity &&
                    opacity >= 0 && opacity <= 1 && resolved.TryGetValue(op.target, out var objOpacity) &&
                    objOpacity is Component graphic && graphic is IFigmaGroupOpacity surface &&
                    surface.NeedsGroupOpacity((float)opacity))
                {
                    var owner = graphic.gameObject;
                    var asset = AssetDatabase.GetAssetPath(owner);
                    if (asset.StartsWith("Assets/", StringComparison.Ordinal) &&
                        asset.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) &&
                        !PrefabUtility.IsPartOfPrefabInstance(owner))
                        targets.Add((asset, owner, graphic.GetType(), (float)opacity));
                }
                if (op == null || op.kind != "add-components") continue;
                if (!resolved.TryGetValue(op.target, out var obj) || !(obj is GameObject go))
                    throw new InvalidDataException($"Component target is no longer available: {op.target}");
                var path = AssetDatabase.GetAssetPath(go);
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                    !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
                    PrefabUtility.IsPartOfPrefabInstance(go))
                    throw new InvalidOperationException($"Cannot extend a nested or read-only target: {go.name}");
                foreach (var addr in op.components ?? new List<object>())
                {
                    var type = Apply.TypeOf(addr.Str());
                    if (type == null || type.IsAbstract || !typeof(Component).IsAssignableFrom(type))
                        throw new InvalidDataException($"Unknown component type {addr} on {go.name}");
                    if (go.GetComponent(type) == null) targets.Add((path, go, type, null));
                }
            }
            if (targets.Count == 0) return 0;
            foreach (var target in targets) w.Writes.Track(target.path);
            w.Writes.SavePrefabs();
            const string label = "Figma Unity Roundtrip Add Components";
            var added = 0;
            foreach (var group in targets.GroupBy(t => t.path))
            {
                var path = group.Key;
                using var draft = new PrefabDraft(path);
                var count = 0;
                var extended = new HashSet<GameObject>();
                // Explicitly requested components always take precedence.
                foreach (var item in group.OrderBy(item => item.alpha.HasValue))
                {
                    var target = draft.Find(item.go);
                    if (target == null || target.name != item.go.name || PrefabUtility.IsPartOfPrefabInstance(target))
                        throw new InvalidOperationException($"Component target changed in {path}: {item.go.name}");
                    if (item.alpha.HasValue)
                    {
                        if (target.GetComponent(item.type) is IFigmaGroupOpacity surface &&
                            surface.NeedsGroupOpacity(item.alpha.Value))
                        {
                            surface.SetGroupOpacity(item.alpha.Value);
                            count++;
                        }
                        continue;
                    }
                    if (target.GetComponent(item.type) != null) continue;
                    if (Apply.AddComponentSafe(target.gameObject, item.type) == null)
                        throw new InvalidOperationException($"Could not add {item.type.Name} to {item.go.name} in {path}");
                    extended.Add(target.gameObject);
                    count++;
                }
                foreach (var go in extended) Apply.ConfigureGeneratedInput(go, false);
                if (count == 0) continue;
                draft.Save(w, label);
                added += count;
            }
            return added;
        }

        InProcess.SyncPlanResult RunPlanSync(bool fresh, string componentRoot = null, string refreshMaster = null,
            List<string> componentSlots = null, List<string> additiveTypes = null)
        {
            var stamp = Stamp;
            var plan = InProcess.InProcessKernel.PlanSync(w, fresh, componentRoot, refreshMaster, componentSlots, additiveTypes);
            Validate(stamp);
            ValueBaseline.CheckMigration(w);
            if (!plan.ok) throw new InvalidOperationException(plan.error ?? "Sync interrupted");
            return plan;
        }

        async Task Sync(int group, bool fresh = false, Action<string> setStatus = null, SwapConfirmation confirmSwaps = null,
            List<object> generationRoots = null, string componentRoot = null, string componentPath = null,
            List<string> componentSlots = null, List<string> additiveTypes = null, string refreshMaster = null)
        {
            using var hold = RoundtripWindow.Hold();
            lastWrites = 0;
            lastSyncIssue = null;
            outsidePlans.Clear();
            renderLimits.Clear();
            LastFontIssues = new List<object>();
            generationRoots ??= new List<object>();
            ValueBaseline.CheckMigration(w);
            string masterIssues = null;
            if (componentRoot == null && generationRoots.Count == 0 && confirmSwaps == null)
            {
                fresh |= await SyncStructures(group, setStatus);
                masterIssues = lastSyncIssue;
            }
            var valuePlan = new PairValueExecution(w);
            List<Leaf> materializedLeaves = null;
            string faultReport = null;
            for (var pass = 0; pass < 3; pass++)
            {
                setStatus?.Invoke("Syncing document");
                if (componentPath != null) Kernel.NotifyPathsInvalidated(new[] { componentPath });
                var plan = RunPlanSync(fresh || pass > 0, componentRoot, refreshMaster, componentSlots, additiveTypes);
                var resolved = plan.resolved;
                var ops = plan.ops;
                confirmSwaps?.Validate(w, ops);
                var additions = ExtendGeneratedPrefabs(ops, resolved);
                if (additions != 0)
                {
                    lastWrites += additions;
                    w.Commit();
                    if (pass == 2) throw new InvalidOperationException("New components need another sync to resolve their properties.");
                    continue;
                }

                faultReport = FaultReport.Of(plan.faults, "sync");
                Undo.SetCurrentGroupName("Figma Unity Roundtrip Sync");
                var dropped = new List<(string why, Leaf leaf)>();
                var invalidatedTargetGids = new HashSet<string>(StringComparer.Ordinal);
                var structuralChanges = 0;
                materializedLeaves = ops.Where(op => op.kind is "set-prop" or "set-mod" or "revert-mod").Cast<Leaf>().ToList();
                var changed = 0;

                using (new Journal.AssetBatch())
                {
                    foreach (var op in ops.Where(o => confirmSwaps?.Matches(o) == true))
                    {
                        if (!ExecuteSwapPrefab(op, resolved, invalidatedTargetGids, out var swappedGo, out var error))
                            throw new InvalidOperationException(error ?? "Replacement failed.");
                        confirmSwaps.Complete();
                        var newGid = Apply.Gid(swappedGo);
                        if (!string.IsNullOrEmpty(newGid)) resolved[newGid] = swappedGo;
                        structuralChanges++;
                    }
                    changed = valuePlan.Execute(plan, materializedLeaves, resolved, figmaKindOf, dropped, out var writtenAdd, out var writtenRemove);
                    if (plan.designNodes.Count > 0)
                        changed += DesignLinkWriter.WriteLinks(w, plan.designNodes, resolved, msg =>
                        {
                            generationWarnings.Add(msg);
                            Debug.LogWarning(msg);
                        });

                    foreach (var g in materializedLeaves.GroupBy(l => (l.resolution as Land.LandedResolution)?.target))
                    {
                        if (g.Key == null) continue;
                        var cause = g.First();
                        RenderNotice Note(string why)
                        {
                            var tr = (g.Key as Component)?.transform;
                            return new RenderNotice {
                                layer = g.Key.name, source = cause.at ?? cause.Key, target = cause.Unity, reason = why,
                                context = tr?.parent != null && tr.parent != tr.root ? tr.parent.name + " / " + g.Key.name : g.Key.name,
                                root = tr?.root.name, asset = tr != null ? tr.root.GetInstanceID() : g.Key.GetInstanceID(),
                            };
                        }
                        if (g.Key is IFigmaMirror mirror)
                            renderLimits[g.Key] = mirror.Unsupported().Select(Note).ToList();
                        else if (g.Any(l => l.Property == "m_fontColor" &&
                            PaintExtractPure.TryTextGradient(l.value, out _, out _, out _, out _)))
                            renderLimits[g.Key] = new List<RenderNotice> { Note("Linear text gradient reduced to its average color") };
                    }
                    UpdateWrittenOverridesLedger(writtenAdd, writtenRemove, invalidatedTargetGids);
                }

                ReviewItems.Clear();
                foreach (var item in plan.faults)
                    ReviewItems.Add((item.kind, item.source ?? (item.row != null && item.row.Length > 0 ? item.row[0] : null), item.field, false));
                foreach (var drop in dropped)
                    ReviewItems.Add(("dropped", drop.leaf.at ?? drop.leaf.Key, drop.leaf.FieldPath, false));
                faultReport = string.Join("\n", new[] { faultReport, DroppedReport(dropped, resolved) }.Where(x => x != null));
                if (faultReport.Length == 0) faultReport = null;

                var passWritten = structuralChanges + changed;
                w.Commit();
                valuePlan.Verify();
                if (passWritten == 0) break;
                lastWrites += passWritten;
            }

            if (lastWrites > 0) w.Writes.SavePrefabs();
            valuePlan.Commit();
            if (generationWarnings.Count > 0) ReviewItems.Add(("component", null, null, false));
            lastSyncIssue = string.Join("\n", new[] { masterIssues, faultReport }.Where(x => !string.IsNullOrEmpty(x)));
            if (lastSyncIssue.Length == 0) lastSyncIssue = null;
            if (faultReport != null) Debug.LogWarning(faultReport);
            onSyncLeaves?.Invoke(materializedLeaves);
            await Task.CompletedTask;
        }

        bool ExecuteSwapPrefab(TargetOp op, Dictionary<string, Object> resolved, HashSet<string> invalidatedGids, out GameObject newGo, out string error)
        {
            newGo = null;
            error = null;
            if (op == null || string.IsNullOrEmpty(op.target) || string.IsNullOrEmpty(op.toAssetGuid))
            {
                error = "swap-prefab missing target or toAssetGuid";
                return false;
            }
            var oldObj = resolved != null && resolved.TryGetValue(op.target, out var rObj) ? rObj : Apply.Resolve(op.target);
            var oldGo = oldObj as GameObject ?? (oldObj as Component)?.gameObject;
            if (oldGo == null) { error = "swap-prefab target not found: " + op.target; return false; }
            if (EditorUtility.IsPersistent(oldGo)) { error = "swap-prefab on persistent prefab asset requires prefab stage: " + op.target; return false; }
            if (PrefabUtility.IsPartOfPrefabInstance(oldGo) && (PrefabUtility.GetAddedGameObjects(oldGo).Count != 0 ||
                PrefabUtility.GetRemovedGameObjects(oldGo).Count != 0 || PrefabUtility.GetAddedComponents(oldGo).Count != 0 ||
                PrefabUtility.GetRemovedComponents(oldGo).Count != 0))
            {
                error = $"Cannot replace {oldGo.name} with local hierarchy edits.";
                return false;
            }
            var newPath = AssetDatabase.GUIDToAssetPath(op.toAssetGuid);
            var newAsset = !string.IsNullOrEmpty(newPath) ? AssetDatabase.LoadAssetAtPath<GameObject>(newPath) : null;
            if (newAsset == null) { error = "swap-prefab target asset not found: " + op.toAssetGuid; return false; }

            var parent = oldGo.transform.parent;
            var sib = oldGo.transform.GetSiblingIndex();
            var scene = oldGo.scene;

            newGo = (GameObject)PrefabUtility.InstantiatePrefab(newAsset, parent);
            if (newGo == null) { error = "failed to instantiate prefab: " + newPath; return false; }
            newGo.transform.SetSiblingIndex(sib);
            newGo.name = oldGo.name;

            Undo.RegisterCreatedObjectUndo(newGo, "Figma Unity Roundtrip Swap Prefab");
            var missing = new List<PropertyModification>();
            var reason = Apply.TransferOverrides(oldGo, newGo, op, missing);
            using var scratch = new Land.Scratch();
            if (!scratch.ReproducesGeometry(oldGo, missing))
            {
                error = $"Cannot replace {oldGo.name} without losing local edits. {reason}";
                return false;
            }

            var recordsFile = !string.IsNullOrEmpty(w.CurrentDoc) ? RoundtripSettings.RecordsFile(w.CurrentDoc) : null;
            var records = string.IsNullOrEmpty(recordsFile) ? null : w.TextOf(recordsFile);
            var moved = Apply.PreserveSceneLinks(oldGo, newGo, records, invalidatedGids);
            Undo.DestroyObjectImmediate(oldGo);
            if (scene.IsValid())
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
            if (moved != records)
            {
                w.Change("Figma Unity Roundtrip Swap Prefab", recordsFile, moved, made: new List<GameObject> { newGo });
                w.WritePending(recordsFile);
            }
            return true;
        }

        void UpdateWrittenOverridesLedger(
            List<WrittenOverride> add,
            List<WrittenOverride> remove,
            HashSet<string> invalidatedGids)
        {
            if (add.Count == 0 && remove.Count == 0 && invalidatedGids.Count == 0) return;
            var doc = w.CurrentDoc;
            if (string.IsNullOrEmpty(doc)) return;
            var recordsFile = RoundtripSettings.RecordsFile(doc);
            var existing = w.WrittenOverridesAt(recordsFile) ?? new List<List<string>>();
            var nextWritten = RoundtripCore.ManagedBaseline.UpdateOverrides(
                existing.Where(r => r?.Count == 3).Select(r => new RoundtripCore.OverrideRecord(r[0] ?? "", r[1] ?? "", r[2] ?? "")),
                add.Select(r => new RoundtripCore.OverrideRecord(r.source ?? "", r.target ?? "", r.property ?? "")),
                remove.Select(r => new RoundtripCore.OverrideRecord(r.source ?? "", r.target ?? "", r.property ?? "")),
                invalidatedGids);
            if (nextWritten == null) return;
            var rows = w.RowsAt(recordsFile);
            var table = Workspace.TableOf(w.TextOf(recordsFile));
            var nextText = Workspace.RecordsText(rows, nextWritten.Select(r => new List<string> { r.Source, r.Target, r.Property }).ToList(), table);
            w.WriteRecordsAtomic(recordsFile, nextText, useUndo: true, label: "Figma Unity Roundtrip Sync");
        }

        // Children added to an instance are addressed in the containing
        // prefab. Their folded ids need the same member index used by Sync.
        static GameObject ResolveGeneratedObject(string id) =>
            !string.IsNullOrEmpty(id) && Apply.ResolveAll(new[] { id }).TryGetValue(id, out var obj) ? obj as GameObject : null;

        async Task<AddPlan> GenerateInto(string id, string name, string into, List<Object> made)
        {
            var target = ResolveGeneratedObject(into);
            if (target == null) throw new InvalidOperationException($"{name}: its parent's counterpart {into} does not exist");
            var (plan, recordsFile) = PlanGeneration(id, name, into, made.Count > 0);
            if (plan == null) return null;

            const string label = "Figma Unity Roundtrip Generate";
            var path = EditorUtility.IsPersistent(target) ? AssetDatabase.GetAssetPath(target) : null;
            using var draft = path == null ? null : new PrefabDraft(path);
            var host = draft == null ? target.transform : draft.Find(target);
            if (host == null) throw new InvalidOperationException($"{name}: {into} was not found in {path}");
            Apply.Add(plan, into, host, out var objects, out var created, out var problem,
                createdRoot: draft == null ? go => Undo.RegisterCreatedObjectUndo(go, label) : null);
            if (objects.Count == 0) throw new InvalidOperationException(problem ?? "add failed");
            if (problem != null) Debug.LogWarning($"add {name}:\n{problem}");

            if (draft == null) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(target.scene);
            else draft.Save(w, label);
            var saved = draft == null ? null : Apply.ResolveSavedObjects(created, path);
            var content = SavedRecords(plan, recordsFile, handle =>
                draft == null ? Apply.Gid(created[handle]) : (saved.TryGetValue(handle, out var s) ? s.Gid : null));
            w.Change(label, recordsFile, content, made: draft == null ? objects : null);
            if (draft != null) CheckSavedPlacements(plan, saved, path);
            made.Add(draft == null ? objects[0] : draft.Asset);
            await Task.CompletedTask;
            return plan;
        }

        void CheckSavedPlacements(AddPlan plan, Dictionary<string, (GameObject Go, string Gid)> saved, string path)
        {
            foreach (var entry in plan.added)
            {
                if (entry.siblingIndex < 0) continue;
                if (saved != null && saved.TryGetValue(entry.unity, out var s) && s.Go != null
                    && PrefabDraft.AssetPathOf(s.Gid) == path && s.Go.transform.GetSiblingIndex() == entry.siblingIndex
                    && (entry.template == null || PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(s.Go) == AssetDatabase.GUIDToAssetPath(entry.template)))
                    continue;
                generationWarnings.Add($"Could not verify saved placement {entry.key} at sibling index {entry.siblingIndex} in {path}");
            }
        }

        (AddPlan plan, string recordsFile) PlanGeneration(string id, string name, string into, bool refresh, string componentRoot = null)
        {
            ValueBaseline.CheckMigration(w);
            var recordsFile = RoundtripSettings.RecordsFile(w.CurrentDoc);
            RoundtripWindow.LogGesture("add", new Dictionary<string, object> { ["node"] = id, ["into"] = into, ["componentRoot"] = componentRoot });
            var plan = InProcess.InProcessKernel.PlanAdd(w, id, into, refresh, componentRoot);
            if (!plan.ok)
            {
                lastSyncIssue = plan.error;
                onError?.Invoke(lastSyncIssue);
                return (null, recordsFile);
            }
            var addFaults = FaultReport.Of(plan.faults, "add " + name);
            if (addFaults != null) { generationWarnings.Add(addFaults); Debug.LogWarning(addFaults); }
            return (plan.added.Count == 0 ? null : plan, recordsFile);
        }

        string SavedRecords(AddPlan plan, string file, Func<string, string> resolve, bool master = false)
        {
            var rows = w.RowsAt(file);
            var table = Workspace.TableOf(w.TextOf(file)) ?? new Dictionary<string, object>();
            var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
            var fresh = new List<List<object>>(plan.records.Count);
            foreach (var (key, handle) in plan.records)
            {
                var target = resolve(handle);
                if (string.IsNullOrEmpty(target)) throw new InvalidOperationException("Unsaved object " + key);
                resolved[handle] = target;
                fresh.Add(new List<object> { key, "", target, "" });
            }
            var replaced = fresh.ToDictionary(r => r[0].Str());
            rows.RemoveAll(r => replaced.TryGetValue(r[0].Str(), out var next) && RuleTable.SameSlot(r, next, ObjectTarget));
            rows.AddRange(fresh);
            if (!master)
            {
                foreach (var sp in plan.structures)
                    RememberStructure(table, sp, id => resolved.TryGetValue(id, out var s) ? s : id);
            }
            return Workspace.PairsText(rows, table);
        }

        List<string> AdditiveInputTypes() => w.Tables().SelectMany(w.RowsReadOnlyAt)
            .Where(r => IsRow(r) && Whole(r))
            .Select(r => r[2].Str()).Where(a => a.StartsWith("type:", StringComparison.Ordinal))
            .Distinct().Where(a => Apply.IsInputOnly(Apply.TypeOf(a))).ToList();

        async Task GenerateOne(TreeNode node, List<Object> made, HashSet<string> seen, string folder, int group,
            string into, Action<string> status)
        {
            var recipe = w.PrefabRule("prefabExports", node.key);
            var components = recipe.At("components").Arr();
            List<string> additiveTypes = null;
            if (w.Tables().Any(RoundtripSettings.IsBuiltinDefault))
            {
                additiveTypes = AdditiveInputTypes();
                var plan = InProcess.InProcessKernel.PlanComponents(w, node.id, components.Select(c => c.Str()),
                    w.ExpandedPrefabKeys().Select(x => x.Str()), additiveTypes);
                if (!plan.ok) throw new InvalidOperationException(plan.error ?? "Missing prefab component plan.");
                components = plan.components.Select(c => (object)c).ToList();
                foreach (var warning in plan.warnings) generationWarnings.Add(warning);
            }
            await GenerateDependencies(components, made, seen, folder, group, additiveTypes, status);
            status?.Invoke("Generating " + node.name);
            var beforeRoot = made.Count;
            if (!string.IsNullOrEmpty(into)) await GenerateInto(node.id, node.name, into, made);
            else await GenerateAsset(node.id, recipe.At("name").Str() ?? node.name, made, folder, group);
            if (made.Count == beforeRoot && components.Count > 0)
                throw new InvalidOperationException(lastSyncIssue ?? "Cannot generate " + node.name);
        }

        async Task GenerateDependencies(List<object> components, List<Object> made, HashSet<string> seen,
            string folder, int group, List<string> additiveTypes, Action<string> status)
        {
            for (var i = 0; i < components.Count; i++)
            {
                var item = components[i];
                var typed = item as InProcess.ComponentPlanItem;
                var key = typed?.key ?? item.Str();
                if (string.IsNullOrEmpty(key) || seen.Contains(key)) continue;
                if (item is string && w.GeneratedBindings().Any(rows => rows.Any(r => r.Arr()[0].Str() == key))) continue;
                var configured = w.PrefabRule("prefabComponents", key);
                var automatic = configured == null;
                var fields = (configured as List<object>) ?? typed?.fields;
                if (fields == null) throw new InvalidOperationException("Missing prefab component rule: " + key);
                status?.Invoke($"Generating components ({i + 1}/{components.Count})");
                await GenerateAsset(null, key, made, automatic ? folder.TrimEnd('/') + "/Components" : folder, group,
                    key, fields, automatic, typed?.setKey, additiveTypes);
                seen.Add(key);
            }
        }

        List<object> BindGeneratedComponent(AddPlan plan, string componentRoot, List<object> fields,
            Dictionary<string, (GameObject Go, string Gid)> saved, string path, bool automatic, string addProblems)
        {
            var members = new Dictionary<string, (GameObject Go, string Gid)>(StringComparer.Ordinal);
            var requiredKeys = new List<string>();
            foreach (var entry in plan.added)
            {
                if (!string.IsNullOrEmpty(entry.bindingKey)) requiredKeys.Add(entry.bindingKey);
                void Index(string key, string unity, bool isRoot)
                {
                    if (string.IsNullOrEmpty(key)) return;
                    if (automatic && !isRoot) requiredKeys.Add(key);
                    if (saved.TryGetValue(unity, out var s)) members[key] = s;
                }
                Index(entry.bindingKey, entry.unity, true);
                foreach (var p in entry.places ?? Enumerable.Empty<AddPlace>()) Index(p.bindingKey, p.unity, false);
                foreach (var p in entry.members ?? Enumerable.Empty<AddPlace>()) Index(p.bindingKey, p.unity, false);
            }
            return GeneratedPrefab.Bindings(componentRoot, requiredKeys, fields,
                key => members.ContainsKey(key),
                (key, addr) =>
                {
                    var s = members[key];
                    return addr == "type:1" ? s.Gid : Apply.FoldedGidInAsset(Apply.GetPartByAddr(s.Go, addr), path);
                },
                automatic ? generationWarnings.Add : null,
                addProblems);
        }

        async Task GenerateAsset(string id, string name, List<Object> made, string folder, int group,
            string componentRoot = null, List<object> fields = null, bool automatic = false, string setKey = null,
            List<string> additiveTypes = null)
        {
            var (plan, recordsFile) = PlanGeneration(id, name, Apply.Holder, !automatic && made.Count > 0, componentRoot);
            if (plan == null)
            {
                if (componentRoot != null) throw new InvalidOperationException("Cannot generate prefab component: " + componentRoot);
                return;
            }
            List<object> bindings = null;
            if (componentRoot != null) name = plan.added[0].name ?? name;
            var holder = new GameObject(name);
            string content, problem;
            List<GameObject> objects;
            Dictionary<string, GameObject> created;
            try { Apply.Add(plan, Apply.Holder, holder.transform, out objects, out created, out problem); }
            catch { Object.DestroyImmediate(holder); throw; }
            if (objects.Count == 0)
            {
                Object.DestroyImmediate(holder);
                throw new InvalidOperationException(problem ?? "add failed");
            }
            if (problem != null) Debug.LogWarning($"add {name}:\n{problem}");

            var dir = folder ?? RoundtripSettings.Generated;
            var newFolders = EnsureAssetFolders(dir);
            var root = holder.transform.childCount == 1 ? holder.transform.GetChild(0).gameObject : holder;
            if (root != holder) root.transform.SetParent(null);
            var file = automatic ? GeneratedPrefab.ComponentFile(name, componentRoot)
                : new string(name.Select(c => c == '/' || Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
            var path = AssetDatabase.GenerateUniqueAssetPath(dir + "/" + (file.Length > 0 ? file : "Roundtrip") + ".prefab");
            w.Writes?.Track(path);
            GameObject asset;
            Dictionary<string, (GameObject Go, string Gid)> saved;
            try
            {
                asset = PrefabUtility.SaveAsPrefabAssetAndConnect(root, path, InteractionMode.AutomatedAction);
                if (asset == null) throw new InvalidOperationException("Failed to save prefab asset at " + path);
                Undo.RegisterCreatedObjectUndo(asset, "Figma Unity Roundtrip Generate");
                saved = Apply.ResolveSavedObjects(created, path);
                content = SavedRecords(plan, recordsFile, handle => saved.TryGetValue(handle, out var s) ? s.Gid : null, componentRoot != null);
                if (componentRoot != null) bindings = BindGeneratedComponent(plan, componentRoot, fields, saved, path, automatic, problem);
            }
            finally
            {
                Object.DestroyImmediate(root);
                if (root != holder) Object.DestroyImmediate(holder);
            }

            var files = new List<string>(newFolders) { path };
            var originalPairs = componentRoot == null ? null : w.RowsAt(recordsFile);
            w.Change("Figma Unity Roundtrip Generate", recordsFile, content, assets: files);
            CheckSavedPlacements(plan, saved, path);
            made.Add(asset);
            if (componentRoot != null)
            {
                await Sync(group, true, componentRoot: componentRoot, componentPath: automatic ? path : null, additiveTypes: additiveTypes);
                if (automatic) Kernel.NotifyPathsInvalidated(new[] { path });
                if (!string.IsNullOrEmpty(lastSyncIssue)) generationWarnings.Add(name + "\n" + lastSyncIssue);
                var table = Workspace.TableOf(w.TextOf(recordsFile));
                var generated = table.At("prefabBindings") as Dictionary<string, object> ?? new Dictionary<string, object>();
                generated[componentRoot] = bindings;
                if (automatic) RememberMasterStructure(table, componentRoot, plan, bindings);
                table["prefabBindings"] = generated;
                if (automatic && string.IsNullOrEmpty(lastSyncIssue) && !string.IsNullOrEmpty(plan.fingerprint))
                    RememberMaster(table, componentRoot, plan.fingerprint);
                else table.At("prefabFingerprints").Obj()?.Remove(componentRoot);
                var sets = table.At("prefabSets").Obj();
                if (!string.IsNullOrEmpty(setKey))
                {
                    sets ??= new Dictionary<string, object>();
                    sets[componentRoot] = setKey;
                    table["prefabSets"] = sets;
                }
                else sets?.Remove(componentRoot);
                w.Change("Figma Unity Roundtrip Bind Component", recordsFile, Workspace.PairsText(originalPairs, table));
            }
        }

        static Task EnsureTmp()
        {
            if (AssetDatabase.FindAssets("t:TMP_Settings").Length > 0) return Task.CompletedTask;
            var pkg = new[] { "com.unity.ugui", "com.unity.textmeshpro" }
                .Select(UnityEditor.PackageManager.PackageInfo.FindForPackageName)
                .Where(i => i != null)
                .Select(i => Path.Combine(i.resolvedPath, "Package Resources", "TMP Essential Resources.unitypackage"))
                .FirstOrDefault(File.Exists);
            if (pkg == null) return Task.CompletedTask;
            var done = new TaskCompletionSource<bool>();
            AssetDatabase.ImportPackageCallback ok = null;
            AssetDatabase.ImportPackageFailedCallback bad = null;
            void Finish(bool r) { AssetDatabase.importPackageCompleted -= ok; AssetDatabase.importPackageFailed -= bad; done.TrySetResult(r); }
            ok = _ => Finish(true);
            bad = (_, __) => Finish(false);
            AssetDatabase.importPackageCompleted += ok;
            AssetDatabase.importPackageFailed += bad;
            AssetDatabase.ImportPackage(pkg, false);
            return done.Task;
        }

    }
}
