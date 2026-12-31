using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace F2U
{
    static partial class Apply
    {
        static Dictionary<GameObject, GameObject> MembersOf(GameObject host)
        {
            var members = new Dictionary<GameObject, GameObject>();
            var path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(host);
            foreach (var child in host.GetComponentsInChildren<Transform>(true))
            {
                var src = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(child.gameObject, path);
                if (src != null) members.Add(src, child.gameObject);
            }
            return members;
        }

        static GameObject Member(GameObject host, string source, Dictionary<string, Object> sources,
            Dictionary<GameObject, GameObject> members)
        {
            if (source != null && sources.TryGetValue(source, out var src) && src is GameObject original &&
                members.TryGetValue(original, out var member) && member != null && member != host)
                return member;
            throw new InvalidOperationException($"Cannot identify inherited member {source} in {host.name}.");
        }

        static void RemoveDefaults(GameObject host, AddNode entry, Dictionary<string, Object> sources, List<Redirect> references)
        {
            var members = MembersOf(host);
            var outgoing = new Dictionary<GameObject, Destination>();
            foreach (var removal in entry.removals)
            {
                var child = Member(host, removal.source, sources, members);
                outgoing.Add(child, Removing(host, removal, sources));
            }
            RemoveChildren(host, outgoing, references);
        }

        struct Destination
        {
            public string added;
            public GameObject restored, host, source;
            public StructureRemoval removal, previous;
        }

        static Destination Removing(GameObject host, StructureRemoval removal, Dictionary<string, Object> sources) =>
            new Destination
            {
                host = host, removal = removal, added = removal.replacement,
                source = removal.source != null && sources.TryGetValue(removal.source, out var s) ? s as GameObject : null,
            };

        sealed class Redirect
        {
            public Component owner;
            public string property;
            public Destination destination;
            public string member;
            public Type component;
            public string description;
        }

        static string TemplateMember(GameObject go, string path) =>
            EditorUtility.IsPersistent(go) ? Gid(go) : string.IsNullOrEmpty(path) ? null :
                Gid(PrefabUtility.GetCorrespondingObjectFromSourceAtPath(go, path));

        static string MappedMember(StructureRemoval removal, string id, bool reverse, string message)
        {
            var map = removal?.members;
            string target = reverse ? id : (map != null && map.TryGetValue(id, out var mv) ? mv : null);
            if (map == null || string.IsNullOrEmpty(target)) throw new InvalidOperationException(message);
            string source = null;
            foreach (var pair in map)
            {
                if (pair.Value != target) continue;
                if (source != null) throw new InvalidOperationException(message);
                source = pair.Key;
            }
            if (string.IsNullOrEmpty(source)) throw new InvalidOperationException(message);
            return reverse ? source : target;
        }

        static Component UniqueComponent(GameObject go, Type type)
        {
            var exact = go.GetComponents(type).Where(c => c != null && c.GetType() == type).ToArray();
            return exact.Length == 1 ? exact[0] : null;
        }

        static Redirect Capture(Component owner, string property, Object target, GameObject root, Destination dest)
        {
            var go = target as GameObject ?? ((Component)target).gameObject;
            var message = $"Cannot safely redirect {owner.name}.{property} to a replacement for {go.name} ({target.GetType().Name}).";
            string member = null;
            if (go != root)
            {
                var scope = dest.previous != null ? root : dest.host ?? root;
                var path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(scope);
                member = TemplateMember(go, path);
                if (string.IsNullOrEmpty(member)) throw new InvalidOperationException(message);
                if (dest.previous != null) member = MappedMember(dest.previous, member, true, message);
                if (dest.added != null && dest.removal != null)
                    member = MappedMember(dest.removal, member, false, message);
            }
            var type = target is Component ? target.GetType() : null;
            if (type != null && UniqueComponent(go, type) != target) throw new InvalidOperationException(message);
            return new Redirect
            {
                owner = owner, property = property, destination = dest,
                member = member, component = type, description = message,
            };
        }

        static Object CorrespondingPart(Redirect link, GameObject go)
        {
            if (link.member != null)
            {
                var scope = link.destination.added == null ? link.destination.host : go;
                var path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(scope);
                GameObject match = null;
                foreach (var child in go.GetComponentsInChildren<Transform>(true))
                {
                    if (child.gameObject == go || TemplateMember(child.gameObject, path) != link.member) continue;
                    if (match != null) throw new InvalidOperationException(link.description);
                    match = child.gameObject;
                }
                if (match == null) throw new InvalidOperationException(link.description);
                go = match;
            }
            Object part = link.component == null ? (Object)go : UniqueComponent(go, link.component);
            if (part == null) throw new InvalidOperationException(link.description);
            return part;
        }

        static void RecordClear(Redirect link)
        {
            var dest = link.destination;
            if (dest.host == null || dest.source == null || !IsUnder(link.owner, dest.host))
                throw new InvalidOperationException(link.description);
            var path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(dest.host);
            var original = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(link.owner, path);
            if (original == null) throw new InvalidOperationException(link.description);
            using var so = new SerializedObject(original);
            if (so.FindProperty(link.property)?.objectReferenceValue != CorrespondingPart(link, dest.source))
                throw new InvalidOperationException(link.description);
            dest.removal.cleared ??= new List<ClearedLink>();
            dest.removal.cleared.Add(new ClearedLink { owner = Gid(original), property = link.property });
        }

        static IEnumerable<(string property, Object target, GameObject go)> ObjectLinks(Component owner)
        {
            using var so = new SerializedObject(owner);
            using var p = so.GetIterator();
            var enter = true;
            HashSet<long> visited = null;
            while (p.Next(enter))
            {
                enter = p.propertyType == SerializedPropertyType.Generic || p.propertyType == SerializedPropertyType.ExposedReference;
                if (p.propertyType == SerializedPropertyType.ManagedReference)
                    enter = (visited ??= new HashSet<long>()).Add(p.managedReferenceId);
                if (p.propertyType != SerializedPropertyType.ObjectReference) continue;
                var target = p.objectReferenceValue;
                if (target == null) continue;
                var go = target as GameObject ?? (target as Component)?.gameObject;
                if (go == null) continue;
                yield return (p.propertyPath, target, go);
            }
        }

        internal static void CheckMasterLinks(HashSet<GameObject> removed, IEnumerable<string> paths)
        {
            if (removed.Count == 0) return;
            bool Departing(GameObject go) => removed.Contains(go) || SourceChain(go).Any(o => o is GameObject g && removed.Contains(g));
            foreach (var path in paths)
            {
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (root == null) throw new InvalidOperationException("Cannot inspect references in " + path);
                foreach (var owner in root.GetComponentsInChildren<Component>(true))
                {
                    if (owner == null || owner is Transform || Departing(owner.gameObject)) continue;
                    foreach (var (property, _, go) in ObjectLinks(owner))
                        if (Departing(go))
                            throw new InvalidOperationException($"Cannot remove {go.name}, referenced by {path} {owner.name}.{property}.");
                }
            }
        }

        static GameObject Leaving(Transform t, Dictionary<GameObject, Destination> outgoing)
        {
            for (; t != null; t = t.parent)
                if (outgoing.ContainsKey(t.gameObject)) return t.gameObject;
            return null;
        }

        internal static string PreserveSceneLinks(GameObject old, GameObject replacement, string records, HashSet<string> invalidated)
        {
            var dest = new Destination { host = old, restored = replacement };
            var parts = Parts(old).ToDictionary(Gid);
            invalidated.UnionWith(parts.Keys);
            string Rebind(string id) => parts.TryGetValue(id, out var part)
                ? Gid(CorrespondingPart(Capture(old.transform, "pairs", part, old, dest), replacement)) : null;
            var updated = Gids.Rebind(records, Rebind, false);
            var outgoing = new Dictionary<GameObject, Destination> { [old] = dest };
            var references = new List<Redirect>();
            foreach (var root in old.scene.GetRootGameObjects()) CaptureLinks(root, outgoing, references);
            RepairReferences(references, null, true);
            return updated;
        }

        static void CaptureLinks(GameObject scope, Dictionary<GameObject, Destination> outgoing, List<Redirect> references)
        {
            foreach (var owner in scope.GetComponentsInChildren<Component>(true))
            {
                if (owner == null || owner is Transform || Leaving(owner.transform, outgoing) != null) continue;
                foreach (var (property, target, go) in ObjectLinks(owner))
                {
                    var root = Leaving(go.transform, outgoing);
                    if (root == null) continue;
                    var dest = outgoing[root];
                    var link = Capture(owner, property, target, root, dest);
                    if (dest.added == null && dest.restored == null) RecordClear(link);
                    references.Add(link);
                }
            }
        }

        static void RemoveChildren(GameObject scope, Dictionary<GameObject, Destination> outgoing, List<Redirect> references)
        {
            if (outgoing.Count == 0) return;
            CaptureLinks(scope, outgoing, references);
            foreach (var root in outgoing.Keys.Where(x => Leaving(x.transform.parent, outgoing) == null).ToList())
                Object.DestroyImmediate(root);
        }

        static void RepairReferences(List<Redirect> references, Dictionary<string, GameObject> created, bool undo = false)
        {
            foreach (var link in references)
            {
                var go = link.destination.restored;
                if (link.destination.added != null) created.TryGetValue(link.destination.added, out go);
                if (link.owner == null || (go == null && (link.destination.added != null || link.destination.removal == null)))
                    throw new InvalidOperationException(link.description);
                var replacement = go == null ? null : CorrespondingPart(link, go);
                using var so = new SerializedObject(link.owner);
                var p = so.FindProperty(link.property);
                if (p == null || p.propertyType != SerializedPropertyType.ObjectReference)
                    throw new InvalidOperationException(link.description);
                if (replacement != null && p.objectReferenceValue == replacement) continue;
                p.objectReferenceValue = replacement;
                if (undo) so.ApplyModifiedProperties();
                else so.ApplyModifiedPropertiesWithoutUndo();
                so.Update();
                var saved = so.FindProperty(link.property);
                if (saved == null || saved.objectReferenceValue != replacement ||
                    (replacement == null && saved.objectReferenceInstanceIDValue != 0))
                    throw new InvalidOperationException(link.description);
            }
        }

        static void RestoreCleared(GameObject root, StructureRemoval record, Destination dest, Dictionary<string, Object> sources,
            Dictionary<GameObject, GameObject> members, List<Redirect> references)
        {
            var fields = record.cleared;
            if (fields == null || fields.Count == 0) return;
            if (dest.added == null && dest.restored == null)
            {
                dest.removal.cleared = new List<ClearedLink>(fields);
                return;
            }
            var path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
            var original = sources[record.source] as GameObject;
            foreach (var field in fields)
            {
                if (!sources.TryGetValue(field.owner, out var src) || !(src is Component source) ||
                    !members.TryGetValue(source.gameObject, out var go)) continue;
                var owner = go.GetComponents(source.GetType()).SingleOrDefault(c =>
                    PrefabUtility.GetCorrespondingObjectFromSourceAtPath(c, path) == source);
                if (owner == null) continue;
                using var so = new SerializedObject(owner);
                var current = so.FindProperty(field.property);
                if (current == null || current.propertyType != SerializedPropertyType.ObjectReference ||
                    current.objectReferenceValue != null || current.objectReferenceInstanceIDValue != 0) continue;
                using var asset = new SerializedObject(source);
                var target = asset.FindProperty(field.property)?.objectReferenceValue;
                if (target == null || !IsUnder(target, original)) continue;
                if (dest.restored != null && current.prefabOverride)
                    PrefabUtility.RevertPropertyOverride(current, InteractionMode.AutomatedAction);
                references.Add(Capture(owner, field.property, target, original, dest));
            }
        }

        internal static bool Reconcile(GameObject host, StructurePlan desired, StructurePlan previous,
            Dictionary<string, GameObject> known, Dictionary<string, GameObject> created, Action<string> warn, bool master = false)
        {
            string Template(GameObject go) => PrefabUtility.IsAnyPrefabInstanceRoot(go)
                ? AssetDatabase.AssetPathToGUID(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go)) : null;
            var template = desired.template;
            if (host == null || EditorUtility.IsPersistent(host) || (master ? host.transform.parent != null || template != null : template == null) ||
                Template(host) != template)
                throw new InvalidOperationException($"Cannot edit instance {desired.key} of prefab {template}.");

            var old = previous.added.ToDictionary(e => e.key);
            var next = desired.added;
            var byKey = next.ToDictionary(e => e.key);
            var bound = new Dictionary<string, GameObject> { [desired.unity] = host };
            var outgoing = new Dictionary<GameObject, Destination>();
            var scopes = new List<(GameObject root, List<AddPlace> places, List<StructureRemoval> removals, List<StructureRemoval> prevRemovals)>
                { (host, desired.places ?? new List<AddPlace>(), desired.removals ?? new List<StructureRemoval>(), previous.removals ?? new List<StructureRemoval>()) };
            var path = master ? null : AssetDatabase.GUIDToAssetPath(template);
            foreach (var pair in old)
            {
                var record = pair.Value;
                var id = record.unity;
                if (id == null || !known.TryGetValue(id, out var go) || go == null || go == host || !IsUnder(go, host) ||
                    (!master && PrefabUtility.GetCorrespondingObjectFromSourceAtPath(go, path) != null) ||
                    Template(go) != record.template)
                    throw new InvalidOperationException($"Recorded addition {pair.Key} has changed in {host.name}.");
                byKey.TryGetValue(pair.Key, out var plan);
                if (plan != null && plan.template == record.template)
                {
                    bound.Add(plan.unity, go);
                    scopes.Add((go, plan.places ?? new List<AddPlace>(), plan.removals ?? new List<StructureRemoval>(), record.removals ?? new List<StructureRemoval>()));
                }
                else outgoing.Add(go, new Destination { added = plan?.unity });
            }
            for (var i = scopes.Count - 1; i > 0; i--)
            {
                var item = scopes[i];
                if (!outgoing.Keys.Any(root => IsUnder(item.root, root))) continue;
                var match = next.FirstOrDefault(n => bound.TryGetValue(n.unity, out var b) && b == item.root);
                if (match != null) bound.Remove(match.unity);
                outgoing.Add(item.root, new Destination { added = match?.unity });
                scopes.RemoveAt(i);
            }

            var changed = false;
            var references = new List<Redirect>();
            var parents = new HashSet<string>(next.Select(e => e.parent).Where(p => p != null));
            var sourceIds = new List<string>();
            foreach (var s in scopes)
            {
                foreach (var p in s.places) if (p.source != null) sourceIds.Add(p.source);
                foreach (var r in s.removals)
                {
                    if (r.source != null) sourceIds.Add(r.source);
                    if (r.cleared != null) foreach (var f in r.cleared) if (f.owner != null) sourceIds.Add(f.owner);
                }
                foreach (var r in s.prevRemovals)
                {
                    if (r.source != null) sourceIds.Add(r.source);
                    if (r.cleared != null) foreach (var f in r.cleared) if (f.owner != null) sourceIds.Add(f.owner);
                }
            }
            var sources = ResolveAll(sourceIds);

            foreach (var (root, allPlaces, removals, prevRemovals) in scopes)
            {
                var prior = prevRemovals.ToDictionary(r => r.source);
                var wanted = removals.ToDictionary(r => r.source);
                var places = allPlaces.Where(p => master || parents.Contains(p.unity)).ToList();
                if (prior.Count == 0 && wanted.Count == 0 && places.Count == 0) continue;

                foreach (var source in prior.Keys)
                {
                    sources.TryGetValue(source, out var asset);
                    var removed = PrefabUtility.GetRemovedGameObjects(root).SingleOrDefault(r =>
                        r.assetGameObject != null && r.assetGameObject == asset &&
                        IsUnder(r.parentOfRemovedGameObjectInInstance, root));
                    if (removed == null) throw new InvalidOperationException($"Missing recorded removal {source} in {root.name}.");
                    if (wanted.ContainsKey(source)) continue;
                    removed.Revert(InteractionMode.AutomatedAction);
                    changed = true;
                }
                var members = MembersOf(root);
                foreach (var place in places)
                    bound.Add(place.unity, Member(root, place.source, sources, members));
                foreach (var pair in wanted)
                {
                    if (prior.ContainsKey(pair.Key)) continue;
                    var child = Member(root, pair.Key, sources, members);
                    outgoing.Add(child, Removing(root, pair.Value, sources));
                }
                foreach (var pair in prior)
                {
                    var dest = wanted.TryGetValue(pair.Key, out var removal)
                        ? Removing(root, removal, sources)
                        : new Destination { host = root, restored = Member(root, pair.Key, sources, members) };
                    RestoreCleared(root, pair.Value, dest, sources, members, references);
                    var replacement = pair.Value.replacement;
                    if (replacement == null) continue;
                    if (!known.TryGetValue(replacement, out var added) || added == null)
                        throw new InvalidOperationException($"Missing recorded replacement {replacement} in {root.name}.");
                    if (!outgoing.ContainsKey(added)) continue;
                    dest.previous = pair.Value;
                    outgoing[added] = dest;
                }
            }

            foreach (var root in outgoing.Keys)
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    if (!outgoing.ContainsKey(t.gameObject) && (PrefabUtility.IsAddedGameObjectOverride(t.gameObject) ||
                        (master && (!PrefabUtility.IsPartOfPrefabInstance(t.gameObject) || PrefabUtility.IsOutermostPrefabInstanceRoot(t.gameObject)))))
                        throw new InvalidOperationException($"Cannot remove {root.name} with an untracked added child {t.name}.");
            RemoveChildren(host.transform.root.gameObject, outgoing, references);
            var pending = next.Where(e => !bound.ContainsKey(e.unity)).ToList();
            if (pending.Count > 0)
            {
                Add(new AddPlan { ok = true, added = pending }, "", host.transform, out _, out _, out var problem, bound);
                if (problem != null) warn?.Invoke(problem);
            }
            foreach (var item in next)
            {
                if (!bound.TryGetValue(item.unity, out var go) || go == null || !IsUnder(go, host) ||
                    !bound.TryGetValue(item.parent, out var parent) || go.transform.parent != parent.transform)
                    throw new InvalidOperationException($"Cannot place {item.key} under {host.name}.");
                created[item.unity] = go;
                var index = item.siblingIndex;
                if (index < 0 || go.transform.GetSiblingIndex() == index) continue;
                if (old.TryGetValue(item.key, out var before) && before.siblingIndex == index && known[before.unity] == go) continue;
                go.transform.SetSiblingIndex(index);
                changed = true;
            }
            if (master) foreach (var pair in bound) created[pair.Key] = pair.Value;
            RepairReferences(references, bound);
            return changed || outgoing.Count != 0 || pending.Count != 0;
        }
    }
}
