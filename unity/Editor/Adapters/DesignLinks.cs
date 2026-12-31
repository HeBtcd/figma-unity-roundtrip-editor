using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace F2U
{
    static class DesignLinkWriter
    {
        static IEnumerable<(Component owner, string path, Component target)> DesignLinks(
            IReadOnlyList<DesignLinkNode> designNodes, Dictionary<string, Object> resolved)
        {
            var bindings = DesignBindings.Resolve(designNodes).ToList();
            if (bindings.Count == 0) yield break;
            var extra = Apply.ResolveAll(bindings.SelectMany(b => new[] { b.owner, b.target })
                .Where(gid => gid != null && !resolved.ContainsKey(gid)));
            GameObject Member(string gid)
            {
                if (!resolved.TryGetValue(gid, out var obj)) extra.TryGetValue(gid, out obj);
                if (obj == null) return null;
                return obj is Component part ? part.gameObject : obj as GameObject;
            }

            foreach (var group in bindings.GroupBy(b => (b.owner, b.path)))
            {
                var (gid, path, dest) = group.First();
                if (group.Any(b => b.target != dest)) continue;
                var go = Member(gid);
                if (go == null) continue;
                var owner = go.GetComponent<Selectable>();
                if (owner == null || Apply.Driven(owner, path)) continue;
                if (EditorUtility.IsPersistent(owner) &&
                    AssetDatabase.GetAssetPath(owner).StartsWith("Packages/", StringComparison.Ordinal)) continue;
                Component target = null;
                if (dest != null)
                {
                    var other = Member(dest);
                    if (other == null || other.scene != go.scene) continue;
                    if (EditorUtility.IsPersistent(owner) && other.transform.root != go.transform.root) continue;
                    target = other.GetComponent(path == "m_TargetGraphic" ? typeof(Graphic) : typeof(Selectable));
                    if (target == null) continue;
                }
                yield return (owner, path, target);
            }
        }

        internal static IEnumerable<(Component owner, string path)> MissingOptionalLinks(
            IReadOnlyList<DesignLinkNode> designNodes, Dictionary<string, Object> resolved) =>
            DesignLinks(designNodes, resolved).Where(link => link.target == null).Select(link => (link.owner, link.path));

        // Source identity alone is insufficient when two instances share one prefab.
        static bool InheritedLink(Component owner, string path, Component target)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(owner);
            if (source == null) return false;
            using (var so = new SerializedObject(source))
            {
                var property = so.FindProperty(path);
                if (property == null) return false;
                if (target == null) return property.objectReferenceValue == null && property.objectReferenceInstanceIDValue == 0;
                if (property.objectReferenceValue == null) return false;
                var asset = AssetDatabase.GetAssetPath(source);
                if (string.IsNullOrEmpty(asset)) return false;
                // A nested target can have a different nearest prefab. Compare
                // both members in the same source asset and instance subtree.
                var root = source.transform.root.gameObject;
                for (var t = owner.transform; t != null; t = t.parent)
                {
                    if (PrefabUtility.GetCorrespondingObjectFromSourceAtPath(t.gameObject, asset) != root) continue;
                    return target.transform.IsChildOf(t) &&
                        PrefabUtility.GetCorrespondingObjectFromSourceAtPath(target, asset) == property.objectReferenceValue;
                }
                return false;
            }
        }

        const string NavigationModePath = "m_Navigation.m_Mode";

        static bool IsNavigationLink(string path) =>
            path != null && path.StartsWith("m_Navigation.m_SelectOn", StringComparison.Ordinal);

        static int PrefabDepth(Object o)
        {
            var depth = 0;
            for (var s = PrefabUtility.GetCorrespondingObjectFromSource(o); s != null; s = PrefabUtility.GetCorrespondingObjectFromSource(s))
                depth++;
            return depth;
        }

        static bool InheritedEnum(Component owner, string path, int value)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(owner);
            if (source == null) return false;
            using (var so = new SerializedObject(source))
            {
                var property = so.FindProperty(path);
                return property != null && property.propertyType == SerializedPropertyType.Enum && property.intValue == value;
            }
        }

        static bool ActiveUnder(Transform node, Transform root)
        {
            for (var t = node; t != root; t = t.parent)
                if (t == null || !t.gameObject.activeSelf) return false;
            return true;
        }

        static bool HasRaycastHitArea(Selectable owner)
        {
            var root = owner.transform;
            foreach (var g in owner.GetComponentsInChildren<Graphic>(true))
                if (g != null && g.enabled && g.raycastTarget && ActiveUnder(g.transform, root))
                    return true;
            return false;
        }

        internal static int WriteLinks(Workspace w, IReadOnlyList<DesignLinkNode> designNodes, Dictionary<string, Object> resolved, Action<string> warn = null)
        {
            var overrides = new PrefabOverrides();
            var linkOwners = new HashSet<Selectable>();
            var explicitNavOwners = new HashSet<Selectable>();
            int changed = 0;
            void Write(SerializedProperty p, bool same, bool inherited, Action assign)
            {
                var owner = p.serializedObject.targetObject;
                var path = p.propertyPath;
                var clear = inherited && Apply.IsOverridden(owner, path);
                if (!same || clear) w.Writes?.Track(owner);
                if (!same)
                {
                    assign();
                    if (!inherited) overrides.Capture(p);
                    w.ApplyChanges(p.serializedObject);
                    changed++;
                }
                if (clear || (inherited && !same && Apply.IsOverridden(owner, path))) overrides.Revert(owner, path);
            }
            foreach (var (owner, path, target) in DesignLinks(designNodes, resolved))
            {
                var selectable = owner as Selectable;
                if (selectable != null) linkOwners.Add(selectable);
                using var so = new SerializedObject(owner);
                var p = so.FindProperty(path);
                if (p == null || p.propertyType != SerializedPropertyType.ObjectReference) continue;
                if (selectable != null && IsNavigationLink(path) && !Apply.Driven(owner, NavigationModePath))
                    explicitNavOwners.Add(selectable);
                var same = p.objectReferenceValue == target && (target != null || p.objectReferenceInstanceIDValue == 0);
                Write(p, same, InheritedLink(owner, path, target), () => p.objectReferenceValue = target);
            }
            const int explicitMode = (int)Navigation.Mode.Explicit;
            foreach (var owner in explicitNavOwners.OrderBy(PrefabDepth))
            {
                using var so = new SerializedObject(owner);
                var p = so.FindProperty(NavigationModePath);
                if (p == null || p.propertyType != SerializedPropertyType.Enum) continue;
                Write(p, p.intValue == explicitMode, InheritedEnum(owner, NavigationModePath, explicitMode), () => p.intValue = explicitMode);
            }
            overrides.Commit();
            if (warn != null)
            {
                foreach (var owner in linkOwners)
                {
                    if (owner == null || owner.targetGraphic != null || HasRaycastHitArea(owner)) continue;
                    var at = AnimationUtility.CalculateTransformPath(owner.transform, null);
                    warn($"Selectable '{at}' has no targetGraphic and no active raycastable Graphic on itself or its descendants; mouse/pointer input has no raycast hit area.");
                }
            }
            return changed + overrides.ClearCount;
        }
    }
}
