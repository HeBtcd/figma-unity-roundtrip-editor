using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace F2U
{
    // The journal owns the file snapshots. Registering Workspace itself would also
    // restore unrelated drafts, discarded edits, and the document open at the time.
    sealed class WorkspaceUndo : ScriptableSingleton<WorkspaceUndo>
    {
        public int revision;
    }

    [FilePath("UserSettings/Roundtrip.asset", FilePathAttribute.Location.ProjectFolder)]
    class Workspace : ScriptableSingleton<Workspace>
    {
        const string UndoneDir = "Library/RoundtripUndone";

        sealed class CachedTable
        {
            public readonly (Pending draft, int revision, string key, bool deleted) version;
            public readonly Dictionary<string, object> table;
            public readonly List<List<object>> rows;
            public readonly HashSet<RowKey> rowSet = new();
            public readonly List<List<string>> writtenOverrides = new();

            internal CachedTable(Pending pending, string text)
            {
                version = Version(pending);
                table = TableOf(text);
                rows = RowsOf(table);
                foreach (var row in rows)
                    if (RowKey.TryFrom(row, out var key)) rowSet.Add(key);
                foreach (var item in table.At("writtenOverrides").Arr())
                    if (item.Arr() is { Count: 3 } a && a[0] is string source &&
                        a[1] is string target && a[2] is string path && target.Length > 0 && path.Length > 0)
                        writtenOverrides.Add(new() { source, target, path });
            }

            internal static (Pending, int, string, bool) Version(Pending p) =>
                (p, p?.rev ?? 0, p?.key, p?.remove == true);
        }

        static readonly CachedTable Empty = new(null, null);
        [NonSerialized] readonly Dictionary<string, CachedTable> tableCache = new Dictionary<string, CachedTable>(StringComparer.OrdinalIgnoreCase);
        [NonSerialized] readonly Dictionary<string, string> selfWriteHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        [NonSerialized] ILookup<string, string> written;
        [NonSerialized] bool commitDirty;
        [NonSerialized] int workspaceVersion = 1;
        [NonSerialized] string lastMissingRulesKey;

        public int WorkspaceVersion => workspaceVersion;

        static string NormPath(string path) => string.IsNullOrEmpty(path) ? "" : path.Replace('\\', '/');

        internal Pending FindPending(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var norm = NormPath(path);
            return pending.Find(p => p != null && string.Equals(NormPath(p.path), norm, StringComparison.OrdinalIgnoreCase));
        }

        static string HashText(string text)
        {
            using var sha = SHA256.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
            return Convert.ToBase64String(bytes);
        }

        internal static string RuleHash(string text) => text == null ? "missing" : HashText(text);

        static bool IsRuleFile(string path) =>
            path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !RoundtripSettings.IsRecords(path);

        internal void MarkSelfWrite(string path, string content)
        {
            if (string.IsNullOrEmpty(path)) return;
            selfWriteHashes[NormPath(path)] = HashText(content ?? "");
        }

        internal bool ConsumeSelfWrite(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var norm = NormPath(path);
            if (!selfWriteHashes.TryGetValue(norm, out var expected)) return false;
            selfWriteHashes.Remove(norm);
            try { return File.Exists(path) && HashText(File.ReadAllText(path)) == expected; }
            catch { return false; }
        }

        static string PhysicalPath(string path) =>
            RoundtripSettings.IsBuiltinDefault(path) ? RoundtripSettings.BuiltinDefaultPath : path;

        internal void ForgetTable(string path)
        {
            tableCache.Remove(NormPath(PhysicalPath(path)));
            written = null;
        }

        public void InvalidateCache(string path = null)
        {
            if (string.IsNullOrEmpty(path)) tableCache.Clear();
            else ForgetTable(path);
            written = null;
            workspaceVersion++;
        }

        public void InvalidatePaths(IEnumerable<string> paths)
        {
            if (paths == null) return;
            var any = false;
            foreach (var p in paths)
            {
                if (string.IsNullOrEmpty(p)) continue;
                if (!any)
                    any = tableCache.ContainsKey(NormPath(PhysicalPath(p))) || RoundtripSettings.IsRecords(p)
                        || IsPrefabPath(p) || p.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                        || RoundtripSettings.SamePath(p, CurrentDoc)
                        || RoundtripSettings.SamePath(p, RoundtripSettings.DocumentRule(CurrentDoc))
                        || RoundtripSettings.Tables.Any(t => RoundtripSettings.SamePath(p, t));
                ForgetTable(p);
            }
            if (any) workspaceVersion++;
        }

        CachedTable Materialize(string path)
        {
            if (string.IsNullOrEmpty(path)) return Empty;
            var key = NormPath(PhysicalPath(path));
            var draft = RoundtripSettings.IsBuiltinDefault(path) ? null : FindPending(key);
            if (tableCache.TryGetValue(key, out var hit) && hit.version == CachedTable.Version(draft)) return hit;
            return tableCache[key] = new CachedTable(draft, Read(key, draft));
        }

        public List<string> docs = new List<string>();
        public List<string> recentDocs = new List<string>();
        public int activeDoc;
        public string selectedNode;

        [Serializable]
        public class Pending
        {
            public string path;
            public string key;
            public bool remove;
            public string ruleBaseHash;
            internal Pending Copy() => (Pending)MemberwiseClone();
            [NonSerialized] public string text;
            [NonSerialized] public int rev;

            internal string Read()
            {
                if (remove || text != null) return remove ? null : text;
                if (string.IsNullOrEmpty(key) || !TextCache.TryRead(TextCache.DefaultDirectory, key, out text))
                    throw PendingStorageException(this);
                return text;
            }
        }
        [NonSerialized] internal Journal.Transaction Writes;
        public List<Pending> pending = new List<Pending>();

        static InvalidOperationException PendingStorageException(Pending p) =>
            new InvalidOperationException("Pending content for " + p.path + " is missing from " + TextCache.PathFor(TextCache.DefaultDirectory, p.key));

        void FlushKeys()
        {
            foreach (var draft in pending)
                if (draft != null && !draft.remove) TextCache.Flush(ref draft.key, draft.text);
            foreach (var edit in Journal.instance.edits) edit?.FlushToCache();
        }

        public void MarkDirty() => commitDirty = true;

        public void FlushPendingToDisk()
        {
            FlushKeys();
            if (!commitDirty) return;
            commitDirty = false;
            Save(true);
        }

        public void Commit()
        {
            FlushKeys();
            commitDirty = false;
            Save(true);
        }

        static List<Edit> edits => Journal.instance.edits;

        public void Change(string label, string path, string content, List<GameObject> made = null, List<string> assets = null, string before = null, bool persist = false)
        {
            var previous = before ?? TextOf(path);
            if (IsRuleFile(path) && previous == content) return;
            // Each edit tracks either scene objects or generated prefabs. Keep the
            // original GUID alongside each prefab path in case that path is reused.
            var prefabs = assets?.Select(NormPath).Where(IsPrefabPath).ToList();
            Writes?.Track(path);
            var batch = made?.ToHashSet();
            var members = batch?.Where(o => !batch.Contains(o.transform.parent?.gameObject))
                .SelectMany(Apply.Parts).Distinct().ToList();
            var edit = new Edit
            {
                path = path,
                made = members, assets = prefabs,
                ids = members?.Select(Apply.Gid).ToList() ?? prefabs?.Select(p => AssetDatabase.AssetPathToGUID(p)).ToList(),
            };
            edit.SetBefore(previous);
            edit.SetAfter(content);
            edit.Register(label);
            Put(path, content, previous, replay: false);
            if (persist) Commit(); else MarkDirty();
        }

        internal void ApplyChanges(SerializedObject so)
        {
            if (Writes?.Records(so.targetObject) == true) so.ApplyModifiedPropertiesWithoutUndo();
            else so.ApplyModifiedProperties();
        }

        static bool SavedFile(string path) => IsPrefabPath(path) || path == ValueBaseline.StatePath;

        public void Follow()
        {
            var moves = new Dictionary<string, string>();
            foreach (var e in edits)
            {
                if (e.made == null) continue;
                for (var i = 0; i < e.made.Count; i++)
                {
                    if (e.made[i] == null) continue;
                    var now = Apply.Gid(e.made[i]);
                    if (now == e.ids[i] || Apply.Unsaved(now)) continue;
                    moves[e.ids[i]] = now;
                    e.ids[i] = now;
                }
            }
            if (moves.Count == 0) return;
            string Move(string text) => Gids.Rebind(text, id => moves.TryGetValue(id, out var to) ? to : null, true);
            foreach (var group in edits.Where(e => e.path != null && !SavedFile(e.path)).GroupBy(e => e.path))
            {
                foreach (var e in group)
                {
                    var before = e.BeforeText();
                    var after = e.AfterText();
                    var previous = Move(before);
                    var next = Move(after);
                    if (before != previous) e.SetBefore(previous);
                    if (after != next) e.SetAfter(next);
                }
                var path = group.Key;
                var text = TextOf(path);
                if (text == null) continue;
                var moved = Move(text);
                if (moved != text) SetPending(path, moved);
            }
        }

        internal static void FollowMove(string from, string to)
        {
            var w = instance;
            var absFrom = Path.GetFullPath(from).Replace('\\', '/');
            var absTo = Path.GetFullPath(to).Replace('\\', '/');
            var dirty = false;
            for (var i = 0; i < w.docs.Count; i++)
                if (w.docs[i] == absFrom || w.docs[i].StartsWith(absFrom + "/"))
                {
                    w.docs[i] = absTo + w.docs[i].Substring(absFrom.Length);
                    dirty = true;
                }
            foreach (var p in w.pending)
                if (p.path != null && (p.path == from || p.path.StartsWith(from + "/"))) { p.path = to + p.path.Substring(from.Length); dirty = true; }
            foreach (var edit in edits)
                if (edit.path != null && (edit.path == from || edit.path.StartsWith(from + "/")))
                    edit.path = to + edit.path.Substring(from.Length);
            if (dirty)
            {
                w.InvalidateCache();
                w.Commit();
            }
        }

        static void SweepPendingCacheOnce(Workspace w)
        {
            if (!Directory.Exists(TextCache.DefaultDirectory)) return;
            var keep = new HashSet<string>(w.pending.Where(p => p != null && !string.IsNullOrEmpty(p.key)).Select(p => p.key));
            foreach (var e in edits) e.AddCacheKeys(keep);
            foreach (var file in Directory.GetFiles(TextCache.DefaultDirectory, "*.tmp")) File.Delete(file);
            foreach (var file in Directory.GetFiles(TextCache.DefaultDirectory, "*.txt"))
            {
                var key = Path.GetFileNameWithoutExtension(file);
                if (!keep.Contains(key)) File.Delete(file);
            }
        }

        static void OnBeforeReloadOrQuit() => instance.FlushPendingToDisk();

        [InitializeOnLoadMethod]
        static void Hook()
        {
            Undo.undoRedoEvent -= OnUndoRedo;
            Undo.undoRedoEvent += OnUndoRedo;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReloadOrQuit;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReloadOrQuit;
            EditorApplication.quitting -= OnBeforeReloadOrQuit;
            EditorApplication.quitting += OnBeforeReloadOrQuit;
            var w = instance;
            // A parked prefab may be the only surviving copy after a failed restore.
            if (!SessionState.GetBool("Roundtrip.pendingcache.swept", false))
            {
                SessionState.SetBool("Roundtrip.pendingcache.swept", true);
                try { SweepPendingCacheOnce(w); }
                catch (Exception e) { Debug.LogWarning("Figma Unity Roundtrip pending cache cleanup failed: " + e.Message); }
            }
        }

        static void OnUndoRedo(in UndoRedoInfo info)
        {
            var w = instance;
            var group = info.undoGroup;
            var mine = edits.Where(e => e.group == group).ToList();
            if (mine.Count == 0) return;
            // A collapsed group can touch a single file more than once. Only its
            // initial and final states matter, including when it created the file.
            var redo = info.isRedo;
            var changes = mine.GroupBy(e => NormPath(e.path), StringComparer.OrdinalIgnoreCase)
                .Select(g => (path: g.Key, g.Last().prefabGuid, from: redo ? g.First().BeforeText() : g.Last().AfterText(),
                    to: redo ? g.Last().AfterText() : g.First().BeforeText())).ToList();
            foreach (var (path, guid, from, _) in changes.Where(c => SavedFile(c.path)))
            {
                if (ValueBaseline.Read(path) == from?.TrimStart('\uFEFF') && (string.IsNullOrEmpty(guid) || PrefabGuid(path) == guid)
                    && (!IsPrefabPath(path) || !Journal.Transaction.HasPendingChanges(path))) continue;
                Debug.LogWarning("Preserved external changes to " + path);
                return;
            }
            var movedAssets = false;
            foreach (var e in mine.Where(e => e.assets?.Count > 0)) movedAssets |= Park(e, redo);
            foreach (var (path, _, from, to) in changes)
            {
                if (SavedFile(path)) ValueBaseline.Replace(path, from?.TrimStart('\uFEFF'), to);
                else w.Put(path, to, from, replay: true);
            }
            w.MarkDirty();
            if (redo && mine.Any(e => e.made?.Count > 0)) w.Follow();
            var wroteRecords = false;
            foreach (var (path, _, _, _) in changes)
            {
                if (RoundtripSettings.IsRecords(path)) wroteRecords |= w.WritePending(path);
                else if (IsPrefabPath(path)) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            }
            if (movedAssets) AssetDatabase.Refresh();
            if (wroteRecords && (movedAssets || mine.Any(e => e.made?.Count > 0 || e.path != null && IsPrefabPath(e.path)))) EditorApplication.delayCall += () => RoundtripWindow.Changed();
            w.InvalidateCache();
        }

        static bool IsPrefabPath(string path) => path.StartsWith("Assets/", StringComparison.Ordinal)
            && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
            && !path.Split('/').Any(part => part == "." || part == ".." || part.Length == 0);

        internal static string PrefabGuid(string path)
        {
            if (!File.Exists(path + ".meta")) return null;
            return File.ReadLines(path + ".meta").FirstOrDefault(line => line.StartsWith("guid: ", StringComparison.Ordinal))?.Substring(6).Trim();
        }

        static bool Park(Edit e, bool back)
        {
            bool Exists(string p) => File.Exists(p) || Directory.Exists(p);
            bool Occupied(string p) => Exists(p) || Exists(p + ".meta");
            var moved = false;
            for (var i = 0; i < e.assets.Count; i++)
            {
                var path = NormPath(e.assets[i]);
                if (!IsPrefabPath(path)) continue; // Older journals can also list folders.
                var guid = e.ids != null && i < e.ids.Count ? e.ids[i] : null;
                var away = UndoneDir + "/" + e.group + "/" + (Guid.TryParseExact(guid, "N", out _) ? guid + "/" : "") + Path.GetFileName(path);
                var source = back ? away : path;
                var dest = back ? path : away;
                try
                {
                    var actual = PrefabGuid(source);
                    // Older entries only recorded the new prefab GUID in the generated rows.
                    var key = "GlobalObjectId_V1-1-" + actual + "-";
                    var matches = string.IsNullOrEmpty(guid)
                        ? e.AfterText()?.Contains(key) == true && e.BeforeText()?.Contains(key) != true
                        : string.Equals(guid, actual, StringComparison.OrdinalIgnoreCase);
                    if (!File.Exists(source) || !Guid.TryParseExact(actual, "N", out _) || !matches)
                    {
                        Debug.LogWarning($"Figma Unity Roundtrip could not verify the generated prefab and .meta at {source}. No files moved.");
                        continue;
                    }
                    if (Occupied(dest))
                    {
                        if (!back || PrefabGuid(dest) == actual)
                        {
                            Debug.LogWarning($"Figma Unity Roundtrip kept {source} in place because {dest} is occupied.");
                            continue;
                        }
                        var stem = path.Substring(0, path.Length - ".prefab".Length);
                        for (var n = 1; Occupied(dest); n++) dest = $"{stem} (restored {n}).prefab";
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Move(source, dest);
                    try { File.Move(source + ".meta", dest + ".meta"); }
                    catch { File.Move(dest, source); throw; }
                    moved = true;
                    if (back && dest != path)
                    {
                        e.assets[i] = dest;
                        Debug.LogWarning($"Figma Unity Roundtrip restored the generated prefab to {dest}. The existing file at {path} was kept.");
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"Figma Unity Roundtrip could not move {source} to {dest}. {ex.Message}");
                }
            }
            return moved;
        }

        static bool RuleMatchesDisk(string path, string content, Pending draft)
        {
            // Undoing the last unsaved change reveals the file, including external edits.
            if (draft != null && draft.ruleBaseHash == RuleHash(content)) return true;
            try { return content == (File.Exists(path) ? File.ReadAllText(path) : null); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Keep the requested version pending. Save will check the file again.
                return false;
            }
        }

        void Put(string path, string content, string previous, bool replay)
        {
            var norm = NormPath(path);
            var p = FindPending(norm);
            var clear = content == null && (!replay || !File.Exists(norm));
            if (!clear && IsRuleFile(norm))
            {
                // Save does not clear Undo history. A replay can return to the disk
                // version in either direction, or stage a real deletion after Save.
                clear = !replay && p == null ? content == previous : RuleMatchesDisk(norm, content, p);
            }
            if (clear) pending.RemoveAll(x => x != null && string.Equals(NormPath(x.path), norm, StringComparison.OrdinalIgnoreCase));
            else
            {
                if (p == null)
                {
                    pending.Add(p = new Pending { path = norm });
                    if (IsRuleFile(norm)) p.ruleBaseHash = RuleHash(previous);
                }
                p.text = content;
                p.key = null;
                p.rev++;
                p.remove = content == null;
            }
            InvalidateCache(norm);
        }

        public string CurrentDoc => docs.Count > 0 ? docs[0] : null;
        public string ActiveDoc => CurrentDoc;

        public string ContentOf(string path) => FindPending(path)?.Read();

        public void SetPending(string path, string content, bool persist = false)
        {
            var previous = content != null && IsRuleFile(path) ? TextOf(path) : null;
            Put(path, content, previous, replay: false);
            if (persist) Commit(); else MarkDirty();
        }

        static string Read(string path, Pending draft) =>
            draft != null ? draft.Read() : File.Exists(path) ? File.ReadAllText(path) : null;

        public string TextOf(string path) =>
            Read(PhysicalPath(path), RoundtripSettings.IsBuiltinDefault(path) ? null : FindPending(path));

        public static Dictionary<string, object> TableOf(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try { return Json.Parse(text.TrimStart('﻿')) as Dictionary<string, object>; }
            catch (FormatException) { return null; }
        }

        public static List<List<object>> RowsOf(Dictionary<string, object> table) =>
            table.At("pairs").Arr().Select(row => row.Arr()).Where(RuleTable.Valid).ToList();

        public Dictionary<string, object> TableAt(string path) => Materialize(path).table;

        public IReadOnlyList<List<object>> RowsReadOnlyAt(string path) => Materialize(path).rows;

        public List<List<object>> RowsAt(string path) => new List<List<object>>(Materialize(path).rows);

        public bool HasRow(string path, List<object> row) =>
            !string.IsNullOrEmpty(path) && RowKey.TryFrom(row, out var rk) && Materialize(path).rowSet.Contains(rk);

        public bool IsWritableRow(List<object> row)
        {
            var wt = RoundtripSettings.WriteTargetOf(CurrentDoc);
            return !string.IsNullOrEmpty(wt) && IsEffectiveRow(wt, row);
        }

        public List<List<string>> WrittenOverridesAt(string path) =>
            Materialize(path).writtenOverrides.Select(w => new List<string>(w)).ToList();

        public bool HasWrittenOverride(string targetGid, string propPath, bool exact = false)
        {
            if (string.IsNullOrEmpty(targetGid) || string.IsNullOrEmpty(propPath)) return false;
            written ??= RecordTables().SelectMany(t => Materialize(t).writtenOverrides).ToLookup(r => r[1], r => r[2]);
            return written[targetGid].Any(p => p == propPath || !exact && p.StartsWith(propPath + ".", StringComparison.Ordinal));
        }

        public static string RecordsText(IEnumerable<List<object>> rows, IEnumerable<List<string>> writtenOverrides, Dictionary<string, object> table = null)
        {
            var copy = table != null ? new Dictionary<string, object>(table) : new Dictionary<string, object>();
            if (writtenOverrides != null)
            {
                var deduped = RoundtripCore.ManagedBaseline.CanonicalOverrides(
                    writtenOverrides.Where(r => r?.Count == 3 && !string.IsNullOrEmpty(r[1]) && !string.IsNullOrEmpty(r[2]))
                        .Select(r => new RoundtripCore.OverrideRecord(r[0] ?? "", r[1], r[2])))
                    .Select(r => new List<string> { r.Source, r.Target, r.Property }).ToList();
                if (deduped.Count > 0) copy["writtenOverrides"] = deduped;
                else copy.Remove("writtenOverrides");
            }
            return PairsText(rows ?? Enumerable.Empty<List<object>>(), copy);
        }

        public void WriteRecordsAtomic(string path, string content, bool useUndo = false, string label = "Figma Unity Roundtrip Sync")
        {
            if (string.IsNullOrEmpty(path)) return;
            var norm = NormPath(path);
            Writes?.Track(norm);
            if (useUndo)
            {
                Change(label, norm, content);
                WritePending(norm);
                return;
            }
            pending.RemoveAll(p => string.Equals(NormPath(p.path), norm, StringComparison.OrdinalIgnoreCase));
            if (norm.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(norm) || File.ReadAllText(norm) != content)
                {
                    if (!File.Exists(norm) || (File.GetAttributes(norm) & FileAttributes.ReadOnly) == 0)
                    {
                        var dir = Path.GetDirectoryName(norm);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        MarkSelfWrite(norm, content);
                        File.WriteAllText(norm, content);
                    }
                }
            }
            InvalidateCache(norm);
            Commit();
        }

        public bool IsWriteTarget(string path)
        {
            var wt = RoundtripSettings.WriteTargetOf(CurrentDoc);
            return RoundtripSettings.SamePath(wt, path);
        }

        public List<object> KernelDocs()
        {
            var cur = CurrentDoc;
            return string.IsNullOrEmpty(cur) ? new List<object>() : new List<object> { cur };
        }

        static int Compare(List<object> x, List<object> y)
        {
            for (var i = 0; i < 4; i++)
            {
                var c = string.CompareOrdinal(x[i] as string ?? "", y[i] as string ?? "");
                if (c != 0) return c;
            }
            return 0;
        }

        public static bool Same(List<object> x, List<object> y) => Compare(x, y) == 0;

        static string EncodedRows(IEnumerable<List<object>> rows)
        {
            var sorted = rows.ToList();
            sorted.Sort(Compare);
            var lines = new List<string>();
            for (var i = 0; i < sorted.Count; i++)
                if (i == 0 || !Same(sorted[i], sorted[i - 1]))
                    lines.Add("    [" + string.Join(", ", sorted[i].Select(Json.Write)) + "]");
            return "[\n" + string.Join(",\n", lines) + (lines.Count > 0 ? "\n" : "") + "  ]";
        }

        public static string PairsText(IEnumerable<List<object>> rows, Dictionary<string, object> table)
        {
            var rowList = (rows ?? Enumerable.Empty<List<object>>()).ToList();
            var sb = new System.Text.StringBuilder("{");
            if (table != null)
                foreach (var kv in table)
                    if (kv.Key != "pairs")
                    {
                        object value = kv.Value;
                        if (sb.Length > 1) sb.Append(",");
                        sb.Append("\n  ").Append(Json.Write(kv.Key)).Append(": ").Append(Json.Write(value));
                    }
            if (sb.Length > 1) sb.Append(",");
            sb.Append("\n  \"pairs\": ").Append(EncodedRows(rowList)).Append("\n}\n");
            return sb.ToString();
        }

        public List<string> RecordTables()
        {
            var dir = RoundtripSettings.Records;
            var paths = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json")
                .Select(p => p.Replace('\\', '/')).Where(RoundtripSettings.IsRecords).ToList() : new List<string>();
            foreach (var p in pending)
                if (RoundtripSettings.IsRecords(p.path) && !paths.Contains(p.path) && p.Read() != null)
                    paths.Add(p.path);
            paths.Sort(StringComparer.Ordinal);
            return paths;
        }

        public bool TablePresent(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (RoundtripSettings.IsBuiltinDefault(path)) return File.Exists(RoundtripSettings.BuiltinDefaultPath);
            if (FindPending(path) is Pending p) return p.Read() != null;
            return File.Exists(path);
        }

        public List<string> MissingRules()
        {
            var missing = new List<string>();
            foreach (var r in RoundtripSettings.Tables)
            {
                if (string.IsNullOrEmpty(r) || RoundtripSettings.IsBuiltinDefault(r)) continue;
                if (!TablePresent(r)) missing.Add(r);
            }
            return missing;
        }

        public List<string> Tables()
        {
            var missing = MissingRules();
            if (missing.Count > 0)
            {
                var key = string.Join("|", missing);
                if (!string.Equals(key, lastMissingRulesKey, StringComparison.Ordinal))
                {
                    lastMissingRulesKey = key;
                    Debug.LogWarning("F2U missing rule table file(s): " + string.Join(", ", missing));
                }
            }
            else
            {
                lastMissingRulesKey = null;
            }

            return RuleChainDisplay().Where(TablePresent).ToList();
        }

        // Same order as the resolver. Keep missing configured entries visible so they can be fixed.
        public List<string> RuleChainDisplay()
        {
            var chain = new List<string>();
            var wt = RoundtripSettings.WriteTargetOf(CurrentDoc);
            if (!string.IsNullOrEmpty(wt)) chain.Add(wt);
            var docRule = RoundtripSettings.DocumentRule(CurrentDoc);
            foreach (var path in RoundtripSettings.InheritedRulesFor(CurrentDoc))
            {
                if (RoundtripSettings.SamePath(path, docRule) && !TablePresent(path)
                    && !RoundtripSettings.Tables.Any(t => RoundtripSettings.SamePath(t, path))) continue;
                chain.Add(path);
            }
            return chain;
        }

        // Document exceptions identify both the source table and its complete declaration.
        // Keep the original pairs available for editing, restoring and lower-priority matches.
        const string Exclusions = "excludedRules";
        Dictionary<string, object> DocumentTable => TableAt(RoundtripSettings.DocumentRule(CurrentDoc));

        static bool MatchesExclusion(object entry, string source, List<object> row) =>
            RoundtripSettings.SamePath(entry.At("table").Str(), source)
            && entry.At("row") is List<object> saved && saved.SequenceEqual(row);

        public bool IsRuleExcluded(string source, List<object> row) =>
            row != null && DocumentTable.At(Exclusions).Arr().Any(e => MatchesExclusion(e, source, row));

        // Rebinding a previously excluded choice restores only that declaration.
        // An identical row from a shared table must keep its own exclusion.
        public string EditedRulesText(string file, List<List<object>> rows, List<List<object>> added)
        {
            var before = TextOf(file);
            if (before == null) return PairsText(rows, null);
            var table = TableOf(before);
            var excluded = table.At(Exclusions).Arr();
            if (excluded.RemoveAll(e => added.Any(r => MatchesExclusion(e, file, r))) > 0)
                before = Json.WithMember(before, Exclusions, excluded.Count == 0 ? null : excluded);
            before = Json.WithEncodedMember(before, "pairs", EncodedRows(rows));
            return before;
        }

        static bool LegacyDisabled(List<object> guids, List<object> row) =>
            guids.Count > 0 && row?.Count == 4 && GlobalObjectId.TryParse(row[2].Str(), out var id)
            && guids.Contains(id.assetGUID.ToString());

        public bool IsLegacyDisabled(List<object> row) => LegacyDisabled(DocumentTable.At("useFigmaLayers").Arr(), row);

        // A property on a prefab member requires the corresponding instance.
        // Leave the authored row intact so restoring the mapping restores its values.
        bool MemberWithoutPrefab(List<object> row)
        {
            if (row.Count != 4 || string.IsNullOrEmpty(row[3].Str())) return false;
            foreach (var entry in DocumentTable.At(Exclusions).Arr())
            {
                var root = entry.At("row").Arr();
                if (root.Count != 4 || root[0].Str() != row[0].Str() || root[1].Str() != "" || root[3].Str() != "") continue;
                if (!GlobalObjectId.TryParse(row[2].Str(), out var target)
                    || !GlobalObjectId.TryParse(root[2].Str(), out var owner)
                    || !target.assetGUID.Equals(owner.assetGUID)) continue;
                var tables = Tables();
                if (!tables.Any(t => RoundtripSettings.SamePath(t, entry.At("table").Str()) && HasRow(t, root))
                    || tables.Any(t => HasRow(t, root) && !IsRuleExcluded(t, root))
                    || GeneratedBindings().Any(group => group.Any(r => r is List<object> pair && pair.SequenceEqual(root)))) continue;
                if (Apply.Resolve(root[2].Str()) is GameObject asset && PrefabUtility.IsPartOfPrefabAsset(asset)
                    && !asset.transform.parent && Apply.Resolve(row[2].Str()) is Component member
                    && member.transform.IsChildOf(asset.transform)) return true;
            }
            return false;
        }

        public bool IsEffectiveRow(string source, List<object> row) =>
            HasRow(source, row) && !IsRuleExcluded(source, row) && !IsLegacyDisabled(row) && !MemberWithoutPrefab(row);

        internal bool SetOption(string doc, string section, object value, bool enabled, string label, Predicate<object> matches = null)
        {
            var before = TextOf(doc);
            var table = TableOf(before);
            if (before != null && table == null ||
                table != null && table.TryGetValue(section, out var raw) && raw is not List<object>) return false;
            var items = table.At(section).Arr();
            matches ??= item => Equals(item, value);
            if (items.Exists(matches) == enabled) return false;
            if (enabled) items.Add(value);
            else items.RemoveAll(matches);
            var empty = section == Exclusions ? "{\n  \"pairs\": []\n}\n" : "{\"pairs\":[]}";
            var text = Json.WithMember(before ?? empty, section, items.Count == 0 ? null : items);
            Undo.IncrementCurrentGroup();
            Change(label, doc, text, before: before);
            return true;
        }

        internal bool SetRuleExcluded(string doc, string source, List<object> row, bool excluded)
        {
            if (row == null || row.Count != 4 || !row.All(v => v is string)) return false;
            var path = Tables().FirstOrDefault(p => RoundtripSettings.SamePath(p, source));
            if (path == null || RoundtripSettings.IsRecords(path) || !HasRow(path, row)) return false;
            var entry = new Dictionary<string, object> { ["table"] = NormPath(path), ["row"] = row };
            return SetOption(doc, Exclusions, entry, excluded,
                excluded ? "Exclude rule in document" : "Restore rule in document", e => MatchesExclusion(e, path, row));
        }

        RuleTable RulesAt(string source)
        {
            var table = DocumentTable;
            var guids = table.At("useFigmaLayers").Arr();
            var rows = RowsReadOnlyAt(source).Where(r => !LegacyDisabled(guids, r)).ToList();
            var entries = table.At(Exclusions).Arr();
            var removed = entries.Where(e => RoundtripSettings.SamePath(e.At("table").Str(), source))
                .Select(e => e.At("row").Arr());
            if (entries.Count != 0) removed = removed.Concat(rows.Where(MemberWithoutPrefab));
            return new RuleTable(rows, removed);
        }

        public IEnumerable<List<object>> EffectiveRowsAt(string source) => RulesAt(source).Effective;

        public object PrefabRule(string section, string key)
        {
            foreach (var path in Tables())
            {
                var value = TableAt(path).At(section).At(key);
                if (value != null)
                {
                    return value;
                }
            }
            return null;
        }

        static bool WholeObjectRow(List<object> row) =>
            row?.Count == 4 && row[1].Str() == "" && row[3].Str() == ""
            && row[2].Str()?.StartsWith("GlobalObjectId_V1-", StringComparison.Ordinal) == true;

        // Legacy exclusions are removed before the engine sees the tables.
        // Preserve the user's choice to expand these instances into layers.
        public List<object> ExpandedPrefabKeys()
        {
            var expanded = DocumentTable.At("expandComponents").Arr().Where(k => !string.IsNullOrEmpty(k.Str()));
            var guids = DocumentTable.At("useFigmaLayers").Arr();
            if (guids.Count > 0)
                expanded = expanded.Concat(Tables().SelectMany(t => RowsReadOnlyAt(t))
                    .Where(r => WholeObjectRow(r) && LegacyDisabled(guids, r)).Select(r => r[0]));
            return expanded.Distinct().ToList();
        }

        /// <summary>
        /// Only load live bindings from this document. A newly mapped or
        /// explicitly excluded prefab takes precedence over the entire group,
        /// including generated member fields targeting the previous asset.
        /// </summary>
        public IEnumerable<List<object>> GeneratedBindings() => ValidGeneratedBindings().Select(group => group.rows);

        IEnumerable<(string key, List<object> rows)> ValidGeneratedBindings()
        {
            if (string.IsNullOrEmpty(CurrentDoc))
            {
                yield break;
            }
            var table = TableAt(RoundtripSettings.RecordsFile(CurrentDoc));
            if (!(table.At("prefabBindings") is Dictionary<string, object> bindings))
            {
                yield break;
            }
            var declared = new HashSet<string>(Tables().SelectMany(t => RowsReadOnlyAt(t))
                .Where(WholeObjectRow).Select(r => r[0].Str()), StringComparer.Ordinal);
            declared.UnionWith(DocumentTable.At("expandComponents").Arr().OfType<string>());
            foreach (var entry in bindings)
            {
                var set = table.At("prefabSets").At(entry.Key).Str();
                if (declared.Contains(entry.Key) || (set != null && declared.Contains(set))) continue;
                var rows = entry.Value.Arr();
                var root = rows.Select(row => row.Arr()).FirstOrDefault(row => WholeObjectRow(row) && row[0].Str() == entry.Key);
                if (root != null && Apply.Resolve(root[2].Str()) is GameObject go && go.transform.parent == null)
                {
                    yield return (entry.Key, rows);
                }
            }
        }

        internal InProcess.PlanInput ReadPlanInput()
        {
            var input = new InProcess.PlanInput
            {
                Docs = KernelDocs().Select(d => d.Str()).Where(s => !string.IsNullOrEmpty(s)).ToList(),
                CompanionWrites = RoundtripCompanions.BindingEntries(),
                ExpandedKeys = ExpandedPrefabKeys().Select(x => x.Str()).Where(s => !string.IsNullOrEmpty(s)).ToList(),
            };
            static string[] ToArr(List<object> row)
            {
                if (row == null) return Array.Empty<string>();
                var arr = new string[row.Count];
                for (var i = 0; i < row.Count; i++) arr[i] = row[i] as string;
                return arr;
            }
            foreach (var source in Tables())
                input.Tables.Add(RulesAt(source).Effective.Select(ToArr).ToList());
            foreach (var (key, rows) in ValidGeneratedBindings())
            {
                input.GeneratedComponents.Add(key);
                input.Tables.Add(rows.Select(r => ToArr(r.Arr())).ToList());
            }
            var document = string.IsNullOrEmpty(CurrentDoc) ? null : TableAt(RoundtripSettings.RecordsFile(CurrentDoc));
            if (document.At("prefabSlots").Obj() is Dictionary<string, object> pSlots)
            {
                foreach (var kv in pSlots)
                    input.PrefabSlots[kv.Key] = kv.Value.Arr().Select(x => x.Str()).Where(s => !string.IsNullOrEmpty(s)).ToList();
            }
            foreach (var s in document.At("detachedNodes").Arr())
                if (s is string ds && !string.IsNullOrEmpty(ds)) input.DetachedNodes.Add(ds);
            var seen = new HashSet<(string, string, string)>();
            foreach (var t in RecordTables().Select(Materialize))
            {
                foreach (var r in t.rows)
                {
                    var gid = r[2].Str();
                    if (Apply.DeadGid(gid)) continue;
                    input.Records.Add(ToArr(r));
                    if (r[1].Str() == "" && r[3].Str() == "" && !string.IsNullOrEmpty(gid))
                        input.Made.Add(gid);
                }
                foreach (var w in t.writtenOverrides)
                    if (!Apply.DeadGid(w[1]) && seen.Add((w[0], w[1], w[2])))
                        input.WrittenOverrides.Add((w[0], w[1], w[2]));
            }
            return input;
        }

        public int SweepDead(string label = "Sweep Dead Pairings")
        {
            var tables = RecordTables().Concat(Tables()).ToList();
            var rows = tables.ToDictionary(t => t, RowsAt);
            var gids = rows.Values.SelectMany(rs => rs).Select(r => r[2] as string)
                .Where(g => g != null && g.StartsWith("GlobalObjectId_V1-1-") && !Apply.DeadGid(g))
                .Distinct().ToList();
            if (gids.Count == 0) return 0;
            var alive = Apply.ResolveAll(gids);
            var dead = new HashSet<string>(gids.Where(g => !alive.ContainsKey(g)));
            if (dead.Count == 0) return 0;
            var cut = 0;
            foreach (var path in tables)
            {
                if (!RoundtripSettings.IsRecords(path) && (!IsWriteTarget(path) || !EditorState.Writable(path))) continue;
                var rs = rows[path];
                var n = rs.RemoveAll(r => dead.Contains(r[2] as string));
                if (n == 0) continue;
                cut += n;
                Change(label, path, PairsText(rs, TableOf(TextOf(path))));
            }
            return cut;
        }

        public bool WritePending(string under = null)
        {
            var wrote = false;
            var touched = false;
            var records = RoundtripSettings.SamePath(under, RoundtripSettings.Records);
            bool Selected(Pending p) => p?.path != null && p.path.StartsWith("Assets/", StringComparison.Ordinal)
                && (under == null
                    ? !p.path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                    : RoundtripSettings.SamePath(p.path, under) || (records && RoundtripSettings.IsRecords(p.path)));
            foreach (var p in pending)
            {
                if (!Selected(p)) continue;
                if (IsRuleFile(p.path) || !string.IsNullOrEmpty(p.ruleBaseHash))
                {
                    var reason = EditorState.SaveBlockReason(p.path);
                    if (reason != null) throw new InvalidOperationException(p.path + "\n" + reason);
                }
                p.Read();
            }
            for (var i = pending.Count - 1; i >= 0; i--)
            {
                var p = pending[i];
                if (!Selected(p)) continue;
                Writes?.Track(p.path);
                var content = p.Read();
                if (content == null)
                {
                    if (!File.Exists(p.path)) { pending.RemoveAt(i); touched = true; continue; }
                    File.Delete(p.path);
                    if (File.Exists(p.path + ".meta")) File.Delete(p.path + ".meta");
                    pending.RemoveAt(i);
                    wrote = true;
                    touched = true;
                    continue;
                }
                if (File.Exists(p.path) && File.ReadAllText(p.path) == content) { pending.RemoveAt(i); touched = true; continue; }
                if (File.Exists(p.path) && (File.GetAttributes(p.path) & FileAttributes.ReadOnly) != 0) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(p.path));
                File.WriteAllText(p.path, content);
                if (RoundtripSettings.IsRecords(p.path) || IsRuleFile(p.path)) MarkSelfWrite(p.path, content);
                pending.RemoveAt(i);
                InvalidateCache(p.path);
                wrote = true;
                touched = true;
            }
            if (touched) Commit();
            return wrote;
        }

        public static bool IsDoc(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var l = path.ToLowerInvariant();
            if (!l.EndsWith(".zip") && !l.EndsWith(".json")) return false;
            if (l.EndsWith(".zip")) return true;
            var root = Path.GetFullPath(".").Replace('\\', '/') + "/";
            var rel = path.Replace('\\', '/');
            if (rel.StartsWith(root, StringComparison.OrdinalIgnoreCase)) rel = rel.Substring(root.Length);
            return !RoundtripSettings.IsRecords(rel)
                && !RoundtripSettings.Tables.Contains(rel);
        }

        public bool OpenDoc(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            path = Path.GetFullPath(path).Replace('\\', '/');
            if (!IsDoc(path) || !File.Exists(path)) return false;
            docs = new List<string> { path };
            activeDoc = 0;
            selectedNode = null;
            recentDocs.RemoveAll(r => RoundtripSettings.SamePath(r, path));
            recentDocs.Insert(0, path);
            if (recentDocs.Count > 8) recentDocs.RemoveRange(8, recentDocs.Count - 8);
            InvalidateCache();
            Commit();
            return true;
        }

        public void CloseDoc()
        {
            docs.Clear();
            activeDoc = 0;
            selectedNode = null;
            InvalidateCache();
            Commit();
        }

        public bool AddDoc(string path) => OpenDoc(path);

        public void RemoveDoc(int index) => CloseDoc();
    }
}
