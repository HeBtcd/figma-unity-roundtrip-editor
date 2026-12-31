using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace F2U
{
    [Serializable]
    class Edit
    {
        public int group;
        public string path, prefabGuid;
        public string beforeKey, afterKey;
        public bool beforeNull, afterNull;
        [NonSerialized] string beforeText, afterText;
        public List<UnityEngine.Object> made;
        public List<string> ids;
        public List<string> assets;

        public void Register(string label)
        {
            group = Undo.GetCurrentGroup();
            var marker = WorkspaceUndo.instance;
            Undo.RegisterCompleteObjectUndo(marker, label);
            marker.revision++;
            Journal.instance.edits.Add(this);
        }

        public void SetBefore(string text)
        {
            beforeNull = text == null;
            beforeText = text;
            beforeKey = null;
        }

        public void SetAfter(string text)
        {
            afterNull = text == null;
            afterText = text;
            afterKey = null;
        }

        string Read(string key, string side) => TextCache.Read(key, side + " state for " + path)
            ?? throw new InvalidOperationException("Missing " + side + " cache key for " + path);

        public string BeforeText() => beforeNull ? null : beforeText ?? Read(beforeKey, "before");
        public string AfterText() => afterNull ? null : afterText ?? Read(afterKey, "after");

        public void FlushToCache()
        {
            if (!beforeNull) TextCache.Flush(ref beforeKey, beforeText);
            if (!afterNull) TextCache.Flush(ref afterKey, afterText);
        }

        public void AddCacheKeys(HashSet<string> keys)
        {
            if (!string.IsNullOrEmpty(beforeKey)) keys.Add(beforeKey);
            if (!string.IsNullOrEmpty(afterKey)) keys.Add(afterKey);
        }
    }

    class Journal : ScriptableSingleton<Journal>
    {
        public List<Edit> edits = new List<Edit>();

        internal sealed class AssetBatch : IDisposable
        {
            internal AssetBatch() => AssetDatabase.StartAssetEditing();
            public void Dispose() => AssetDatabase.StopAssetEditing();
        }

        internal sealed class Transaction : IDisposable
        {
            readonly Workspace workspace;
            readonly int start;
            readonly Dictionary<string, byte[]> files = new(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, string> replay = new(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, Workspace.Pending> drafts = new(StringComparer.OrdinalIgnoreCase);
            readonly List<string> folders = new();
            internal readonly int Group;
            bool committed;

            public Transaction(Workspace workspace)
            {
                if (workspace.Writes != null) throw new InvalidOperationException("A write is already in progress.");
                this.workspace = workspace;
                start = instance.edits.Count;
                Undo.IncrementCurrentGroup();
                Group = Undo.GetCurrentGroup();
                workspace.Writes = this;
            }

            internal void Track(UnityEngine.Object target)
            {
                if (!target || !EditorUtility.IsPersistent(target)) return;
                var path = AssetDatabase.GetAssetPath(target);
                if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) Track(path, "Figma Unity Roundtrip Sync");
            }

            internal bool Records(UnityEngine.Object target) =>
                EditorUtility.IsPersistent(target) && replay.ContainsKey(AssetDatabase.GetAssetPath(target));

            internal static bool HasPendingChanges(string path)
            {
                var stage = UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage();
                if (stage != null && stage.assetPath == path && stage.scene.isDirty) return true;
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                return root && root.GetComponentsInChildren<Component>(true).Any(c =>
                    c && (EditorUtility.IsDirty(c) || c is Transform && EditorUtility.IsDirty(c.gameObject)));
            }

            internal void Track(string path, string label = null)
            {
                if (string.IsNullOrEmpty(path)) return;
                if (files.ContainsKey(path)) { if (label != null) replay[path] = label; return; }
                var present = File.Exists(path);
                if (present && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && HasPendingChanges(path))
                    throw new InvalidOperationException("Save unsaved prefab changes first: " + path);
                if (label != null) replay[path] = label;
                files[path] = present ? File.ReadAllBytes(path) : null;
                if (!path.StartsWith("Assets/",StringComparison.Ordinal)) return;
                var meta = path + ".meta";
                files[meta] = File.Exists(meta) ? File.ReadAllBytes(meta) : null;
                drafts[path] = workspace.FindPending(path)?.Copy();
                for (var dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir) && !Directory.Exists(dir); dir = Path.GetDirectoryName(dir))
                    if (!folders.Contains(dir)) folders.Add(dir);
            }

            internal void SavePrefabs()
            {
                using var batch = new AssetBatch();
                foreach (var path in files.Keys.Where(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)).ToArray())
                    AssetDatabase.SaveAssetIfDirty(AssetDatabase.GUIDFromAssetPath(path));
            }

            internal void Complete()
            {
                foreach (var (path, label) in replay)
                {
                    var original = files[path];
                    if (original == null && path != ValueBaseline.StatePath) continue;
                    var after = File.ReadAllBytes(path);
                    if (original != null && original.SequenceEqual(after)) continue;
                    new Edit
                    {
                        path = path,
                        prefabGuid = Workspace.PrefabGuid(path),
                        beforeNull = original == null,
                        beforeKey = TextCache.StoreBytes(TextCache.DefaultDirectory, original),
                        afterKey = TextCache.StoreBytes(TextCache.DefaultDirectory, after)
                    }.Register(label);
                }
                Undo.CollapseUndoOperations(Group);
                Collapse(Group);
                committed = true;
                workspace.Writes = null;
            }

            public void Dispose()
            {
                if (committed) return;
                using var hold = RoundtripWindow.Hold();
                var edits = instance.edits;
                if (edits.Count > start) edits.RemoveRange(start, edits.Count - start);
                var errors = new List<Exception>();
                void Restore(Action action)
                {
                    try { action(); }
                    catch (Exception e) { errors.Add(e); }
                }
                Restore(() => Undo.RevertAllDownToGroup(Group));
                workspace.Writes = null;
                var changed = new HashSet<string>();
                foreach (var pair in files) Restore(() =>
                {
                    var path = pair.Key;
                    if (pair.Value == null)
                    {
                        if (!File.Exists(path)) return;
                        File.Delete(path);
                    }
                    else
                    {
                        if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(pair.Value)) return;
                        File.WriteAllBytes(path, pair.Value);
                    }
                    if (path.StartsWith("Assets/",StringComparison.Ordinal))
                        changed.Add(path.EndsWith(".meta",StringComparison.Ordinal) ? path[..^5] : path);
                });
                foreach (var dir in folders.OrderByDescending(x => x.Length)) Restore(() =>
                {
                    if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) return;
                    Directory.Delete(dir);
                    File.Delete(dir + ".meta");
                });
                foreach (var entry in drafts)
                {
                    workspace.pending.RemoveAll(p => RoundtripSettings.SamePath(p.path, entry.Key));
                    if (entry.Value != null) workspace.pending.Add(entry.Value);
                }
                workspace.InvalidateCache();
                foreach (var path in replay.Keys.Where(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && files.TryGetValue(p, out var bytes) && bytes != null))
                    Restore(() => AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate));
                Restore(workspace.Commit);
                if (changed.Count > 0)
                {
                    Restore(() => AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport));
                    Kernel.NotifyPathsInvalidated(changed.ToArray());
                }
                if (errors.Count != 0) throw new AggregateException("Could not restore all changes", errors);
            }
        }

        public static void Collapse(int group)
        {
            foreach (var e in instance.edits)
                if (e.group >= group) e.group = group;
        }
    }
}
