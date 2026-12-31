using System;
using System.Collections.Generic;
using RoundtripCore;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace F2U.InProcess
{
    sealed class UnityTargetGraph
    {
        sealed class AssetSnapshot
        {
            public string Guid, Path, DepHash;
            public bool CollectLocks;
            public Object Root;
            public readonly Dictionary<string, TargetNodeInput> Nodes = new Dictionary<string, TargetNodeInput>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> OwnerFrom = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> PartOwner = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> ScriptGuids = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly List<(string Target, string Path, string Reason)> Claims = new List<(string, string, string)>();
            public readonly Dictionary<string, Object> ResolvedObjects = new Dictionary<string, Object>(StringComparer.Ordinal);
            public readonly HashSet<string> SourceGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        static readonly Dictionary<string, bool> IsPrefabCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, AssetSnapshot> SnapshotCache = new Dictionary<string, AssetSnapshot>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> DepHashCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal static void ClearCaches()
        {
            IsPrefabCache.Clear();
            SnapshotCache.Clear();
            DepHashCache.Clear();
        }

        internal static void Invalidate(IEnumerable<string> paths)
        {
            if (paths == null) return;
            foreach (var raw in paths)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                var p = raw.Replace('\\', '/');
                DepHashCache.Remove(p);
                var g = AssetDatabase.AssetPathToGUID(p);
                if (!string.IsNullOrEmpty(g))
                {
                    IsPrefabCache.Remove(g);
                    SnapshotCache.Remove(g);
                }
            }
        }

        static string GetDepHash(string path)
        {
            if (DepHashCache.TryGetValue(path, out var h)) return h;
            h = AssetDatabase.GetAssetDependencyHash(path).ToString();
            DepHashCache[path] = h;
            return h;
        }

        public static string DepHashSignature(IEnumerable<string> guids)
        {
            if (guids == null) return "";
            var list = new List<string>();
            foreach (var g in guids)
            {
                var p = AssetDatabase.GUIDToAssetPath(g);
                if (string.IsNullOrEmpty(p)) list.Add(g + ":missing");
                else list.Add(g + ":" + GetDepHash(p));
            }
            list.Sort(StringComparer.Ordinal);
            ulong h = 14695981039346656037UL;
            foreach (var s in list)
            {
                for (var i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
                h ^= 124; h *= 1099511628211UL;
            }
            return list.Count + ":" + h.ToString("x16");
        }

        public readonly Dictionary<string, TargetNodeInput> Nodes = new Dictionary<string, TargetNodeInput>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> OwnerFrom = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> PartOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> ScriptGuids = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly HashSet<string> LoadedGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string Target, string Path)> Claims = new List<(string, string)>();
        public readonly Dictionary<string, string> ClaimReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly HashSet<string> Unseen = new HashSet<string>(StringComparer.Ordinal);
        public readonly Dictionary<string, Object> ResolvedObjects = new Dictionary<string, Object>(StringComparer.Ordinal);
        public bool HasLiveSceneObject;
        readonly HashSet<string> claimedSet = new HashSet<string>(StringComparer.Ordinal);

        public static bool IsPrefabAsset(string gid)
        {
            if (string.IsNullOrEmpty(gid) || !GlobalObjectId.TryParse(gid, out var id)) return false;
            if (id.identifierType == 2) return true;
            if (id.identifierType != 1) return false;
            var g = id.assetGUID.ToString();
            if (IsPrefabCache.TryGetValue(g, out var hit)) return hit;
            var path = AssetDatabase.GUIDToAssetPath(g);
            var ok = !string.IsNullOrEmpty(path) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
            IsPrefabCache[g] = ok;
            return ok;
        }

        public static bool TryParseGid(string gid, out int type, out string guid, out ulong objId, out ulong prefabId)
        {
            type = 0; guid = null; objId = 0; prefabId = 0;
            if (string.IsNullOrEmpty(gid) || !GlobalObjectId.TryParse(gid, out var id)) return false;
            type = id.identifierType;
            guid = id.assetGUID.ToString();
            objId = id.targetObjectId;
            prefabId = id.targetPrefabId;
            return true;
        }

        void AddClaim(string target, string prop, string reason)
        {
            if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(prop)) return;
            var key = target + "\0" + prop;
            if (claimedSet.Add(key)) Claims.Add((target, prop));
            if (!string.IsNullOrEmpty(reason)) ClaimReasons[key] = reason;
        }

        void CollectLocks(Object obj, string gid)
        {
            if (!obj || string.IsNullOrEmpty(gid)) return;
            foreach (var (prop, reason) in RoundtripCompanions.CollectLocksWithReason(obj, null))
                AddClaim(gid, prop, reason);
        }

        void RecordScript(Component c, string gid)
        {
            if (c is MonoBehaviour mb && MonoScript.FromMonoBehaviour(mb) is MonoScript ms &&
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(ms, out var sGuid, out long _))
                ScriptGuids[gid] = sGuid;
        }

        static void RegisterPart(Dictionary<string, string> parts, Dictionary<string, int> counts,
            int cls, string script, string typeName, string gid)
        {
            var keys = new List<string>(2);
            if (cls > 0) keys.Add(cls == 114 && !string.IsNullOrEmpty(script) ? $"type:{cls}:{script}" : $"type:{cls}");
            if (!string.IsNullOrEmpty(typeName) && (cls == 0 || (cls != 1 && cls != 4 && cls != 114 && cls != 222 && cls != 223 && cls != 224 && cls != 225)))
            {
                keys.Add("type:builtin:" + typeName);
                if (!typeName.Contains(".")) keys.Add("type:builtin:UnityEngine." + typeName);
            }
            foreach (var baseKey in keys)
            {
                counts.TryGetValue(baseKey, out var cur);
                counts[baseKey] = cur + 1;
                if (cur == 0 && !parts.ContainsKey(baseKey)) parts[baseKey] = gid;
                parts[$"{baseKey}#{cur}"] = gid;
            }
        }

        static List<Object> SourceChain(Object o)
        {
            var chain = new List<Object>();
            var seen = new HashSet<Object>();
            var cur = o;
            for (var depth = 0; depth < 16 && cur != null; depth++)
            {
                var next = PrefabUtility.GetCorrespondingObjectFromSource(cur);
                if (next == null || !seen.Add(next)) break;
                chain.Add(next);
                cur = next;
            }
            return chain;
        }

        public void LoadFromSeeds(IEnumerable<string> seeds, bool collectLocks = true)
        {
            var sceneSeeds = new List<string>();
            foreach (var s in seeds)
            {
                if (!TryParseGid(s, out var type, out var guid, out _, out _)) continue;
                if (type == 1) LoadAsset(guid, collectLocks);
                else if (type == 2) sceneSeeds.Add(s);
            }

            if (sceneSeeds.Count > 0)
            {
                var sourceGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var resolved = Apply.ResolveAll(sceneSeeds);
                foreach (var kv in resolved)
                {
                    HasLiveSceneObject = true;
                    ResolvedObjects[kv.Key] = kv.Value;
                    var go = kv.Value as GameObject ?? (kv.Value as Component)?.gameObject;
                    if (go != null)
                        VisitGo(go, go.transform.parent != null ? Apply.Gid(go.transform.parent.gameObject) : null,
                            go.transform.GetSiblingIndex(), isRoot: false, collectLocks, sourceGuids);
                }
                foreach (var s in sceneSeeds)
                    if (!resolved.ContainsKey(s)) Unseen.Add(s);
                foreach (var sg in sourceGuids) LoadAsset(sg, collectLocks);
            }

            List<(string Key, TargetNodeInput Val)> patches = null;
            foreach (var kv in Nodes)
            {
                var n = kv.Value;
                var parent = n.Parent;
                var from = n.From;
                if (parent != null && !Nodes.ContainsKey(parent))
                {
                    if (TryParseGid(parent, out _, out _, out _, out _)) Unseen.Add(parent);
                    parent = null;
                }
                if (from != null && !Nodes.ContainsKey(from))
                {
                    if (TryParseGid(from, out var ft, out var fg, out _, out _) && ft == 1 && !LoadedGuids.Contains(fg))
                        (patches ??= new List<(string, TargetNodeInput)>()).Add((kv.Key, n));
                }
                if (parent != n.Parent || from != n.From)
                    (patches ??= new List<(string, TargetNodeInput)>()).Add((kv.Key, n));
            }
            if (patches != null)
            {
                foreach (var (key, _) in patches)
                {
                    var n = Nodes[key];
                    var parent = n.Parent;
                    var from = n.From;
                    if (parent != null && !Nodes.ContainsKey(parent))
                    {
                        if (TryParseGid(parent, out _, out _, out _, out _)) Unseen.Add(parent);
                        parent = null;
                    }
                    if (from != null && !Nodes.ContainsKey(from))
                    {
                        if (TryParseGid(from, out var ft, out var fg, out _, out _) && ft == 1 && !LoadedGuids.Contains(fg))
                            LoadAsset(fg, collectLocks);
                        if (!Nodes.ContainsKey(from))
                        {
                            if (TryParseGid(from, out _, out _, out _, out _)) Unseen.Add(from);
                            from = null;
                        }
                    }
                    if (parent != n.Parent || from != n.From)
                        Nodes[key] = new TargetNodeInput(n.Id, parent, n.Order, from, n.Parts, n.PartsKnown, n.Instantiable);
                }
            }
        }

        AssetSnapshot BuildSnapshot(string guid, string path, string depHash, GameObject root, bool collectLocks)
        {
            var snap = new AssetSnapshot { Guid = guid, Path = path, DepHash = depHash, CollectLocks = collectLocks, Root = root };
            void Visit(GameObject go, string parentGid, int order, bool isRoot)
            {
                var gid = Apply.Gid(go);
                if (string.IsNullOrEmpty(gid) || snap.Nodes.ContainsKey(gid)) return;
                snap.ResolvedObjects[gid] = go;
                if (collectLocks)
                    foreach (var (prop, reason) in RoundtripCompanions.CollectLocksWithReason(go, null))
                        snap.Claims.Add((gid, prop, reason));

                var parts = new Dictionary<string, string>(StringComparer.Ordinal);
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                void Identify(Object obj, string targetGid)
                {
                    foreach (var src in SourceChain(obj))
                    {
                        var sg = Apply.Gid(src);
                        if (string.IsNullOrEmpty(sg)) continue;
                        parts["src:" + sg] = targetGid;
                        if (TryParseGid(sg, out var st, out var sGuid, out _, out _) && st == 1) snap.SourceGuids.Add(sGuid);
                    }
                    if (!parts.ContainsKey("src:" + targetGid)) parts["src:" + targetGid] = targetGid;
                }

                var goChain = SourceChain(go);
                var fromGid = goChain.Count > 0 ? Apply.Gid(goChain[0]) : null;
                Identify(go, gid);
                snap.PartOwner[gid] = gid;

                foreach (var c in go.GetComponents<Component>())
                {
                    if (!c) continue;
                    var cg = Apply.Gid(c);
                    if (string.IsNullOrEmpty(cg)) continue;
                    snap.ResolvedObjects[cg] = c;
                    snap.PartOwner[cg] = gid;
                    if (collectLocks)
                        foreach (var (prop, reason) in RoundtripCompanions.CollectLocksWithReason(c, null))
                            snap.Claims.Add((cg, prop, reason));
                    string sGuid = null;
                    if (c is MonoBehaviour mb && MonoScript.FromMonoBehaviour(mb) is MonoScript ms &&
                        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(ms, out sGuid, out long _))
                        snap.ScriptGuids[cg] = sGuid;
                    var cls = Apply.ClassIdOf(c.GetType());
                    RegisterPart(parts, counts, cls, sGuid, c.GetType().Name, cg);
                    Identify(c, cg);
                }

                snap.Nodes[gid] = new TargetNodeInput(gid, parentGid, order, fromGid, parts, partsKnown: true, instantiable: isRoot);
                if (!string.IsNullOrEmpty(fromGid)) snap.OwnerFrom[gid] = fromGid;
                var tr = go.transform;
                for (var i = 0; i < tr.childCount; i++)
                    Visit(tr.GetChild(i).gameObject, gid, i, isRoot: false);
            }
            Visit(root, null, 0, isRoot: true);
            return snap;
        }

        void MergeSnapshot(AssetSnapshot snap, bool collectLocks)
        {
            foreach (var kv in snap.Nodes) if (!Nodes.ContainsKey(kv.Key)) Nodes[kv.Key] = kv.Value;
            foreach (var kv in snap.OwnerFrom) if (!OwnerFrom.ContainsKey(kv.Key)) OwnerFrom[kv.Key] = kv.Value;
            foreach (var kv in snap.PartOwner) if (!PartOwner.ContainsKey(kv.Key)) PartOwner[kv.Key] = kv.Value;
            foreach (var kv in snap.ScriptGuids) if (!ScriptGuids.ContainsKey(kv.Key)) ScriptGuids[kv.Key] = kv.Value;
            foreach (var kv in snap.ResolvedObjects) if (!ResolvedObjects.ContainsKey(kv.Key)) ResolvedObjects[kv.Key] = kv.Value;
            if (collectLocks)
                foreach (var (t, p, r) in snap.Claims)
                    AddClaim(t, p, r);
        }

        public void LoadAsset(string guid, bool collectLocks = true)
        {
            if (string.IsNullOrEmpty(guid) || !LoadedGuids.Add(guid)) return;
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) return;
            var depHash = GetDepHash(path);
            if (!SnapshotCache.TryGetValue(guid, out var snap) ||
                snap.Path != path || snap.DepHash != depHash || !snap.Root ||
                (collectLocks && !snap.CollectLocks))
            {
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (root == null) return;
                snap = BuildSnapshot(guid, path, depHash, root, collectLocks);
                SnapshotCache[guid] = snap;
            }
            MergeSnapshot(snap, collectLocks);
            foreach (var sg in snap.SourceGuids) LoadAsset(sg, collectLocks);
        }

        void VisitGo(GameObject go, string parentGid, int order, bool isRoot, bool collectLocks, HashSet<string> sourceGuids)
        {
            var gid = Apply.Gid(go);
            if (string.IsNullOrEmpty(gid) || Nodes.ContainsKey(gid)) return;
            ResolvedObjects[gid] = go;
            if (collectLocks) CollectLocks(go, gid);

            var parts = new Dictionary<string, string>(StringComparer.Ordinal);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);

            void Identify(Object obj, string targetGid)
            {
                foreach (var src in SourceChain(obj))
                {
                    var sg = Apply.Gid(src);
                    if (string.IsNullOrEmpty(sg)) continue;
                    parts["src:" + sg] = targetGid;
                    if (TryParseGid(sg, out var st, out var sGuid, out _, out _) && st == 1) sourceGuids.Add(sGuid);
                }
                if (!parts.ContainsKey("src:" + targetGid)) parts["src:" + targetGid] = targetGid;
            }

            var goChain = SourceChain(go);
            var fromGid = goChain.Count > 0 ? Apply.Gid(goChain[0]) : null;
            Identify(go, gid);
            PartOwner[gid] = gid;

            foreach (var c in go.GetComponents<Component>())
            {
                if (!c) continue;
                var cg = Apply.Gid(c);
                if (string.IsNullOrEmpty(cg)) continue;
                ResolvedObjects[cg] = c;
                PartOwner[cg] = gid;
                if (collectLocks) CollectLocks(c, cg);
                RecordScript(c, cg);
                ScriptGuids.TryGetValue(cg, out var sGuid);
                var cls = Apply.ClassIdOf(c.GetType());
                RegisterPart(parts, counts, cls, sGuid, c.GetType().Name, cg);
                Identify(c, cg);
            }

            Nodes[gid] = new TargetNodeInput(gid, parentGid, order, fromGid, parts, partsKnown: true, instantiable: isRoot);
            if (!string.IsNullOrEmpty(fromGid)) OwnerFrom[gid] = fromGid;

            var tr = go.transform;
            for (var i = 0; i < tr.childCount; i++)
                VisitGo(tr.GetChild(i).gameObject, gid, i, isRoot: false, collectLocks, sourceGuids);
        }

        public bool Exists(string gid) => Nodes.ContainsKey(gid) || PartOwner.ContainsKey(gid);

        public bool IsGone(string gid)
        {
            if (Exists(gid)) return false;
            return TryParseGid(gid, out var type, out var guid, out _, out _) && type == 1 && LoadedGuids.Contains(guid);
        }

        public string ScriptGuidOf(string gid)
        {
            if (ScriptGuids.TryGetValue(gid, out var s)) return s;
            if (ResolvedObjects.TryGetValue(gid, out var o) && o is Component c)
            {
                RecordScript(c, gid);
                ScriptGuids.TryGetValue(gid, out s);
            }
            return s;
        }

        public string OwnerFromOf(string targetGid)
        {
            var owner = PartOwner.TryGetValue(targetGid, out var o) ? o : targetGid;
            return OwnerFrom.TryGetValue(owner, out var f) ? f : null;
        }

        public string ClaimReasonOf(string targetGid, string prop) =>
            ClaimReasons.TryGetValue(targetGid + "\0" + prop, out var r) ? r : null;
    }
}
