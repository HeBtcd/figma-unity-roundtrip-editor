using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace F2U
{
    sealed class PrefabDraft : IDisposable
    {
        internal static string AssetPathOf(string gid) =>
            gid != null && GlobalObjectId.TryParse(gid, out var id) ? AssetDatabase.GUIDToAssetPath(id.assetGUID) : null;

        readonly string path;
        internal readonly GameObject Root;
        internal GameObject Asset { get; private set; }

        internal PrefabDraft(string path)
        {
            this.path = path;
            Asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Root = PrefabUtility.LoadPrefabContents(path);
        }

        internal Transform Find(GameObject go) => Apply.Counterpart(Asset.transform, go.transform, Root.transform);

        internal Dictionary<string, GameObject> Members() =>
            Asset.GetComponentsInChildren<Transform>(true).ToDictionary(t => Apply.Gid(t.gameObject),
                t => Find(t.gameObject).gameObject);

        internal void Save(Workspace workspace, string label = "Figma Unity Roundtrip Sync")
        {
            workspace.Writes.Track(path, label);
            Asset = PrefabUtility.SaveAsPrefabAsset(Root, path);
            if (!Asset) throw new InvalidOperationException("Could not save " + path);
            Kernel.NotifyPathsInvalidated(new[] { path });
        }

        internal void Prune(List<List<string>> written)
        {
            var current = new HashSet<string>(Apply.Parts(Asset).Select(Apply.Gid));
            written.RemoveAll(r => AssetPathOf(r[1]) == path && !current.Contains(r[1]));
        }

        public void Dispose() => PrefabUtility.UnloadPrefabContents(Root);
    }
}
