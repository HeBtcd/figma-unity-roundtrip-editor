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
        public readonly Dictionary<string, TargetNodeInput> Nodes = new Dictionary<string, TargetNodeInput>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> OwnerFrom = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> PartOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> ScriptGuids = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly HashSet<string> LoadedGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string Target, string Path)> Claims = new List<(string, string)>();
        public readonly Dictionary<string, string> ClaimReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly HashSet<string> Unseen = new HashSet<string>(StringComparer.Ordinal);
        public readonly Dictionary<string, Object> ResolvedObjects = new Dictionary<string, Object>(StringComparer.Ordinal);
        readonly HashSet<string> claimedSet = new HashSet<string>(StringComparer.Ordinal);

        public static bool IsPrefabAsset(string gid)
        {
            if (string.IsNullOrEmpty(gid) || !GlobalObjectId.TryParse(gid, out var id)) return false;
            if (id.identifierType == 2) return true;
            if (id.identifierType != 1) return false;
            var path = AssetDatabase.GUIDToAssetPath(id.assetGUID.ToString());
            return !string.IsNullOrEmpty(path) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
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

            foreach (var kv in new Dictionary<string, TargetNodeInput>(Nodes))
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
                        LoadAsset(fg, collectLocks);
                    if (!Nodes.ContainsKey(from))
                    {
                        if (TryParseGid(from, out _, out _, out _, out _)) Unseen.Add(from);
                        from = null;
                    }
                }
                if (parent != n.Parent || from != n.From)
                    Nodes[kv.Key] = new TargetNodeInput(n.Id, parent, n.Order, from, n.Parts, n.PartsKnown, n.Instantiable);
            }
        }

        public void LoadAsset(string guid, bool collectLocks = true)
        {
            if (string.IsNullOrEmpty(guid) || !LoadedGuids.Add(guid)) return;
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) return;
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (root == null) return;
            var sourceGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            VisitGo(root, null, 0, isRoot: true, collectLocks, sourceGuids);
            foreach (var sg in sourceGuids) LoadAsset(sg, collectLocks);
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
