using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace F2U
{
    static partial class Apply
    {
        public static string Gid(Object o)
        {
            if (o == null) return null;
            var go = o as GameObject ?? (o as Component)?.gameObject;
            var stage = go != null ? PrefabStageUtility.GetPrefabStage(go) : null;
            if (stage != null)
            {
                var id = GlobalObjectId.GetGlobalObjectIdSlow(o);
                return id.identifierType == 0 ? Unnamed : Gids.Asset(AssetDatabase.AssetPathToGUID(stage.assetPath), id.targetObjectId, id.targetPrefabId);
            }
            if (go != null && EditorSceneManager.IsPreviewScene(go.scene))
            {
                var root = go.transform.root.gameObject;
                var hostPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
                if (!string.IsNullOrEmpty(hostPath))
                {
                    var inHost = GidInAsset(o, hostPath);
                    if (!string.IsNullOrEmpty(inHost)) return inHost;
                }
                var src = PrefabUtility.GetCorrespondingObjectFromSource(o);
                if (src != null) return Text(GlobalObjectId.GetGlobalObjectIdSlow(src));
            }
            return Text(GlobalObjectId.GetGlobalObjectIdSlow(o));
        }

        internal static Object ResolveSavedObject(Object o, string hostAssetPath, GameObject hostRoot = null)
        {
            if (o == null || string.IsNullOrEmpty(hostAssetPath)) return null;
            var direct = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(o, hostAssetPath);
            if (direct != null) return direct;
            var go = o as GameObject ?? (o as Component)?.gameObject;
            if (go == null) return null;
            if (PrefabStageUtility.GetPrefabStage(go)?.assetPath == hostAssetPath) return o;
            hostRoot ??= AssetDatabase.LoadAssetAtPath<GameObject>(hostAssetPath);
            if (hostRoot == null) return null;
            var counterpart = Counterpart(go.transform.root, go.transform, hostRoot.transform);
            if (counterpart == null) return null;
            if (!(o is Component comp)) return counterpart.gameObject;
            var type = comp.GetType();
            var ordinal = go.GetComponents<Component>().TakeWhile(c => c != comp)
                .Count(c => c && c.GetType() == type);
            return counterpart.GetComponents<Component>().Where(c => c && c.GetType() == type)
                .ElementAtOrDefault(ordinal);
        }

        internal static string FoldedGidInAsset(Object target, string hostAssetPath)
        {
            if (target == null || string.IsNullOrEmpty(hostAssetPath)) return null;
            var id = GlobalObjectId.GetGlobalObjectIdSlow(target);
            if (id.identifierType == 0) return null;
            if (id.identifierType == 1 && id.targetPrefabId != 0)
                return Gids.Asset(AssetDatabase.AssetPathToGUID(hostAssetPath), id.targetObjectId, id.targetPrefabId);
            return id.ToString();
        }

        public static string GidInAsset(Object o, string hostAssetPath, GameObject hostRoot = null)
        {
            if (o == null || string.IsNullOrEmpty(hostAssetPath)) return null;
            var go = o as GameObject ?? (o as Component)?.gameObject;
            if (go != null && PrefabStageUtility.GetPrefabStage(go)?.assetPath == hostAssetPath) return Gid(o);
            var target = ResolveSavedObject(o, hostAssetPath, hostRoot);
            return FoldedGidInAsset(target, hostAssetPath);
        }

        internal static Dictionary<string, (GameObject Go, string Gid)> ResolveSavedObjects(
            Dictionary<string, GameObject> created, string hostAssetPath)
        {
            var result = new Dictionary<string, (GameObject Go, string Gid)>(created.Count, System.StringComparer.Ordinal);
            var hostRoot = AssetDatabase.LoadAssetAtPath<GameObject>(hostAssetPath);
            foreach (var kv in created)
            {
                var savedGo = ResolveSavedObject(kv.Value, hostAssetPath, hostRoot) as GameObject;
                var gid = savedGo != null ? FoldedGidInAsset(savedGo, hostAssetPath) : null;
                if (savedGo != null && !string.IsNullOrEmpty(gid))
                    result[kv.Key] = (savedGo, gid);
            }
            return result;
        }

        const string Unnamed = "GlobalObjectId_V1-0-00000000000000000000000000000000-0-0";

        public static bool Unsaved(string gid) => gid == Unnamed;

        static string Text(GlobalObjectId id) =>
            id.identifierType == 1 && id.targetPrefabId != 0 ? Gids.Asset(id.assetGUID.ToString(), id.targetObjectId, id.targetPrefabId) : id.ToString();

        internal static IEnumerable<Object> Parts(GameObject root) =>
            root.GetComponentsInChildren<Transform>(true).SelectMany(t => new Object[] { t.gameObject }.Concat(t.GetComponents<Component>().Where(c => c != null)));

        public static bool IsOverridden(Object o, string path)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(o);
            var mods = PrefabUtility.GetPropertyModifications(o);
            return source != null && mods != null && mods.Any(m => m.target == source && Under(m.propertyPath, path));
        }

        public static bool Under(string propertyPath, string path) =>
            propertyPath == path || propertyPath.StartsWith(path + ".", System.StringComparison.Ordinal);

        public static Object Resolve(string gid)
        {
            if (string.IsNullOrEmpty(gid) || !GlobalObjectId.TryParse(gid, out var id)) return null;
            if (id.identifierType != 1 || id.targetPrefabId == 0 && PrefabStageUtility.GetCurrentPrefabStage() == null)
                return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id);
            return ResolveAll(new[] { gid }).TryGetValue(gid, out var value) ? value : null;
        }

        public static bool DeadGid(string gid) =>
            gid != null && gid.StartsWith("GlobalObjectId_V1-") && gid.Contains("-00000000000000000000000000000000-");

        static bool SameMember(GlobalObjectId requested, Object value)
        {
            if (value == null) return false;
            var source = PrefabUtility.GetCorrespondingObjectFromSource(value);
            var instance = PrefabUtility.GetPrefabInstanceHandle(value);
            return source && instance &&
                GlobalObjectId.GetGlobalObjectIdSlow(source).targetObjectId == requested.targetObjectId &&
                GlobalObjectId.GetGlobalObjectIdSlow(instance).targetObjectId == requested.targetPrefabId;
        }

        public static Dictionary<string, Object> ResolveAll(IEnumerable<string> gids)
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            var stageGuid = stage == null ? null : AssetDatabase.AssetPathToGUID(stage.assetPath);
            Dictionary<ulong, Object> staged = null;
            var addresses = new List<(string key, GlobalObjectId id)>();
            var native = new List<GlobalObjectId>();
            foreach (var key in gids.Distinct())
            {
                if (string.IsNullOrEmpty(key) || !GlobalObjectId.TryParse(key, out var id)) continue;
                var physical = id;
                if (id.identifierType == 1 && id.targetPrefabId != 0 && !GlobalObjectId.TryParse(Text(id), out physical)) continue;
                addresses.Add((key, id));
                native.Add(physical);
            }
            var objects = new Object[native.Count];
            if (native.Count > 0) GlobalObjectId.GlobalObjectIdentifiersToObjectsSlow(native.ToArray(), objects);
            var result = new Dictionary<string, Object>();
            for (var i = 0; i < addresses.Count; i++)
            {
                var (key, id) = addresses[i];
                var target = objects[i];
                if (id.identifierType == 1 && id.targetPrefabId != 0 && !SameMember(id, target)) continue;
                if (stage != null && id.identifierType == 1 && id.assetGUID.ToString() == stageGuid)
                {
                    staged ??= Parts(stage.prefabContentsRoot).Select(p => (part: p, id: GlobalObjectId.GetGlobalObjectIdSlow(p)))
                        .Where(p => p.id.identifierType != 0)
                        .ToDictionary(p => Gids.FileId(p.id.targetObjectId, p.id.targetPrefabId), p => p.part);
                    if (target == null || target is GameObject || target is Component)
                        staged.TryGetValue(native[i].targetObjectId, out target);
                }
                if (target) result.Add(key, target);
            }
            return result;
        }

        public static Dictionary<string, object> Objects(Dictionary<string, Object> resolved)
        {
            var owners = new Dictionary<GameObject, object>();
            var result = new Dictionary<string, object>();
            foreach (var (id, part) in resolved)
            {
                if (!part) { result[id] = null; continue; }
                var go = part as GameObject ?? (part as Component)?.gameObject;
                if (!go) { result[id] = new Dictionary<string, object> { ["parent"] = null }; continue; }
                if (!owners.TryGetValue(go, out var state)) owners[go] = state = Describe(go);
                result[id] = state;
            }
            return result;
        }

        static object Describe(GameObject go)
        {
            string Asset(GameObject owner)
            {
                var path = owner ? PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(owner) : null;
                return string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path);
            }

            var claims = new List<object>();
            var components = new List<object>();
            var counts = new Dictionary<string, int>();
            AppendClaims(go, claims);
            foreach (var c in go.GetComponents<Component>())
            {
                if (!c) continue;
                var id = GlobalObjectId.GetGlobalObjectIdSlow(c);
                var objectId = id.identifierType == 1 ? Gids.FileId(id.targetObjectId, id.targetPrefabId) : id.targetObjectId;
                var script = c is MonoBehaviour mb &&
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(MonoScript.FromMonoBehaviour(mb), out var guid, out long _) ? guid : null;
                var address = TypeAddr(c.GetType(), script);
                var key = address ?? c.GetType().FullName ?? c.GetType().Name;
                counts.TryGetValue(key, out var ordinal);
                counts[key] = ordinal + 1;
                components.Add(new Dictionary<string, object>
                {
                    ["cls"] = (double)ClassIdOf(c.GetType()),
                    ["type"] = address,
                    ["object"] = objectId.ToString(CultureInfo.InvariantCulture),
                    ["gid"] = Gid(c),
                    ["script"] = script,
                    ["ordinal"] = (double)ordinal,
                    ["srcId"] = Gid(PrefabUtility.GetCorrespondingObjectFromSource(c)),
                });
                AppendClaims(c, claims);
            }

            var parent = go.transform.parent;
            var fact = new Dictionary<string, object>
            {
                ["parent"] = Gid(parent ? parent.gameObject : null),
                ["siblingIndex"] = (double)go.transform.GetSiblingIndex(),
                ["prefab"] = new Dictionary<string, object>
                {
                    ["assetGuid"] = Asset(PrefabUtility.GetNearestPrefabInstanceRoot(go)),
                    ["srcChain"] = SourceChain(go).Select(Gid).Where(g => !string.IsNullOrEmpty(g)).ToList(),
                },
                ["comps"] = components,
            };
            var source = Asset(PrefabUtility.GetOutermostPrefabInstanceRoot(go));
            if (source != null) fact["source"] = source;
            if (claims.Count > 0) fact["claims"] = claims;
            return fact;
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

        static void AppendClaims(Object part, List<object> claimsList)
        {
            var locks = RoundtripCompanions.CollectLocksWithReason(part, null);
            if (locks.Count == 0) return;
            var gid = Gid(part);
            if (string.IsNullOrEmpty(gid)) return;
            foreach (var (prop, reason) in locks)
            {
                claimsList.Add(new Dictionary<string, object>
                {
                    ["target"] = gid,
                    ["prop"] = prop,
                    ["reason"] = reason,
                });
            }
        }

        public static bool Named(string gid) => gid != null && !gid.Contains("-00000000000000000000000000000000-");

        public static object Read(SerializedProperty p)
        {
            switch (p.propertyType)
            {
                case SerializedPropertyType.Float: return (double)p.floatValue;
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask: return (double)p.longValue;
                case SerializedPropertyType.Enum:
                case SerializedPropertyType.Character: return (double)p.intValue;
                case SerializedPropertyType.Boolean: return p.boolValue ? 1.0 : 0.0;
                case SerializedPropertyType.String: return p.stringValue;
                case SerializedPropertyType.Color:
                    var c = p.colorValue;
                    return new Dictionary<string, object> { ["r"] = (double)c.r, ["g"] = (double)c.g, ["b"] = (double)c.b, ["a"] = (double)c.a };
                case SerializedPropertyType.Vector2:
                    var v2 = p.vector2Value;
                    return new Dictionary<string, object> { ["x"] = (double)v2.x, ["y"] = (double)v2.y };
                case SerializedPropertyType.Vector3:
                    var v3 = p.vector3Value;
                    return new Dictionary<string, object> { ["x"] = (double)v3.x, ["y"] = (double)v3.y, ["z"] = (double)v3.z };
                case SerializedPropertyType.Vector4:
                    var v4 = p.vector4Value;
                    return new Dictionary<string, object> { ["x"] = (double)v4.x, ["y"] = (double)v4.y, ["z"] = (double)v4.z, ["w"] = (double)v4.w };
                case SerializedPropertyType.Quaternion:
                    var q = p.quaternionValue;
                    return new Dictionary<string, object> { ["x"] = (double)q.x, ["y"] = (double)q.y, ["z"] = (double)q.z, ["w"] = (double)q.w };
                case SerializedPropertyType.Rect:
                    var r = p.rectValue;
                    return new Dictionary<string, object> { ["x"] = (double)r.x, ["y"] = (double)r.y, ["width"] = (double)r.width, ["height"] = (double)r.height };
                case SerializedPropertyType.Bounds:
                    var b = p.boundsValue;
                    return new Dictionary<string, object>
                    {
                        ["center"] = new Dictionary<string, object> { ["x"] = (double)b.center.x, ["y"] = (double)b.center.y, ["z"] = (double)b.center.z },
                        ["size"] = new Dictionary<string, object> { ["x"] = (double)b.size.x, ["y"] = (double)b.size.y, ["z"] = (double)b.size.z },
                    };
                case SerializedPropertyType.Vector2Int:
                    var v2i = p.vector2IntValue;
                    return new Dictionary<string, object> { ["x"] = (double)v2i.x, ["y"] = (double)v2i.y };
                case SerializedPropertyType.Vector3Int:
                    var v3i = p.vector3IntValue;
                    return new Dictionary<string, object> { ["x"] = (double)v3i.x, ["y"] = (double)v3i.y, ["z"] = (double)v3i.z };
                case SerializedPropertyType.RectInt:
                    var ri = p.rectIntValue;
                    return new Dictionary<string, object> { ["x"] = (double)ri.x, ["y"] = (double)ri.y, ["width"] = (double)ri.width, ["height"] = (double)ri.height };
                case SerializedPropertyType.BoundsInt:
                    var bi = p.boundsIntValue;
                    return new Dictionary<string, object>
                    {
                        ["position"] = new Dictionary<string, object> { ["x"] = (double)bi.position.x, ["y"] = (double)bi.position.y, ["z"] = (double)bi.position.z },
                        ["size"] = new Dictionary<string, object> { ["x"] = (double)bi.size.x, ["y"] = (double)bi.size.y, ["z"] = (double)bi.size.z },
                    };
                case SerializedPropertyType.ObjectReference:
                    var o = p.objectReferenceValue;
                    if (o == null) return new Dictionary<string, object> { ["$ref"] = "0" };
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out var guid, out long fid))
                        return new Dictionary<string, object> { ["$ref"] = fid.ToString(CultureInfo.InvariantCulture), ["guid"] = guid, ["type"] = 3.0 };
                    return new Dictionary<string, object> { ["$ref"] = Gid(o) };
            }
            if (p.isArray)
            {
                var arr = new List<object>();
                for (var i = 0; i < p.arraySize; i++)
                    arr.Add(Read(p.GetArrayElementAtIndex(i)));
                return arr;
            }
            if (!p.hasChildren) return null;
            var d = new Dictionary<string, object>();
            var depth = p.depth;
            var it = p.Copy();
            var end = p.GetEndProperty();
            if (it.Next(true))
                while (!SerializedProperty.EqualContents(it, end))
                {
                    if (it.depth == depth + 1)
                        d[it.name] = Read(it);
                    if (!it.Next(false)) break;
                }
            return d;
        }

        static readonly string[] XY = { "x", "y" };
        static readonly string[] XYZ = { "x", "y", "z" };
        static readonly string[] XYZW = { "x", "y", "z", "w" };
        static readonly string[] Region = { "x", "y", "width", "height" };

        internal static string[] Coordinates(SerializedPropertyType type) => type switch
        {
            SerializedPropertyType.Vector2 or SerializedPropertyType.Vector2Int => XY,
            SerializedPropertyType.Vector3 or SerializedPropertyType.Vector3Int => XYZ,
            SerializedPropertyType.Vector4 => XYZW,
            SerializedPropertyType.Rect or SerializedPropertyType.RectInt => Region,
            _ => null
        };

        public sealed class PropertySlot : IMirrorSlot
        {
            readonly SerializedProperty p;

            public PropertySlot(SerializedProperty p) { this.p = p; }

            public MirrorShape Shape
            {
                get
                {
                    switch (p.propertyType)
                    {
                        case SerializedPropertyType.Float: return MirrorShape.Number;
                        case SerializedPropertyType.Integer: return MirrorShape.Integer;
                        case SerializedPropertyType.Boolean: return MirrorShape.Bool;
                        case SerializedPropertyType.String: return MirrorShape.String;
                        case SerializedPropertyType.Enum: return MirrorShape.Enum;
                        case SerializedPropertyType.Color: return MirrorShape.Color;
                        case SerializedPropertyType.ObjectReference: return MirrorShape.Reference;
                        case SerializedPropertyType.Vector2: case SerializedPropertyType.Vector3: case SerializedPropertyType.Vector4: return MirrorShape.Vector;
                        case SerializedPropertyType.Generic: return p.isArray ? MirrorShape.List : MirrorShape.Struct;
                        default: return MirrorShape.Other;
                    }
                }
            }

            public IReadOnlyList<string> Names
            {
                get
                {
                    switch (p.propertyType)
                    {
                        case SerializedPropertyType.Enum: return p.enumNames;
                        case SerializedPropertyType.Vector2:
                        case SerializedPropertyType.Vector3:
                        case SerializedPropertyType.Vector4:
                            return Coordinates(p.propertyType);
                    }
                    var names = new List<string>();
                    var it = p.Copy();
                    var end = p.GetEndProperty();
                    if (it.NextVisible(true))
                        while (!SerializedProperty.EqualContents(it, end))
                        {
                            names.Add(it.name);
                            if (!it.NextVisible(false)) break;
                        }
                    return names;
                }
            }

            public IMirrorSlot Field(string name) => new PropertySlot(p.FindPropertyRelative(name));
            public bool SetReference(object value)
            {
                if (value == null) { p.objectReferenceValue = null; return true; }
                if (string.IsNullOrEmpty(value.At("guid").Str()) || value.At("$ref") == null) return false;
                var asset = Asset(value);
                if (asset == null) return false;
                p.objectReferenceValue = asset;
                return p.objectReferenceValue == asset;
            }
            public IMirrorSlot Element(int index) => new PropertySlot(p.GetArrayElementAtIndex(index));
            public void Resize(int count) => p.arraySize = count;
            public void SetNumber(double value) { if (p.propertyType == SerializedPropertyType.Integer) p.longValue = (long)value; else p.doubleValue = value; }
            public void SetBool(bool value) => p.boolValue = value;
            public void SetString(string value) => p.stringValue = value;
            public void SetMember(int index) => p.enumValueIndex = index;
            public void SetColor(double r, double g, double b, double a) => p.colorValue = new Color((float)r, (float)g, (float)b, (float)a);

            public void SetVector(double[] c)
            {
                switch (p.propertyType)
                {
                    case SerializedPropertyType.Vector2: p.vector2Value = new Vector2((float)c[0], (float)c[1]); break;
                    case SerializedPropertyType.Vector3: p.vector3Value = new Vector3((float)c[0], (float)c[1], (float)c[2]); break;
                    default: p.vector4Value = new Vector4((float)c[0], (float)c[1], (float)c[2], (float)c[3]); break;
                }
            }
        }

        public static bool Write(SerializedProperty p, object v)
        {
            switch (p.propertyType)
            {
                case SerializedPropertyType.Float: p.floatValue = (float)Num(v); return true;
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask: p.longValue = (long)System.Math.Round(Num(v)); return true;
                case SerializedPropertyType.Enum:
                case SerializedPropertyType.Character: p.intValue = (int)System.Math.Round(Num(v)); return true;
                case SerializedPropertyType.Boolean: p.boolValue = v is bool b ? b : Num(v) != 0; return true;
                case SerializedPropertyType.String: p.stringValue = v as string ?? ""; return true;
                case SerializedPropertyType.Color:
                    var c = p.colorValue;
                    p.colorValue = new Color(Part(v, "r", c.r), Part(v, "g", c.g), Part(v, "b", c.b), Part(v, "a", c.a));
                    return true;
                case SerializedPropertyType.Vector2:
                    var v2 = p.vector2Value;
                    p.vector2Value = new Vector2(Part(v, "x", v2.x), Part(v, "y", v2.y));
                    return true;
                case SerializedPropertyType.Vector3:
                    p.vector3Value = Point(v, p.vector3Value);
                    return true;
                case SerializedPropertyType.Vector4:
                    var v4 = p.vector4Value;
                    p.vector4Value = new Vector4(Part(v, "x", v4.x), Part(v, "y", v4.y), Part(v, "z", v4.z), Part(v, "w", v4.w));
                    return true;
                case SerializedPropertyType.Quaternion:
                    var q = p.quaternionValue;
                    p.quaternionValue = new Quaternion(Part(v, "x", q.x), Part(v, "y", q.y), Part(v, "z", q.z), Part(v, "w", q.w));
                    return true;
                case SerializedPropertyType.Rect:
                    var r = p.rectValue;
                    p.rectValue = new Rect(Part(v, "x", r.x), Part(v, "y", r.y), Part(v, "width", r.width), Part(v, "height", r.height));
                    return true;
                case SerializedPropertyType.Bounds:
                    var bounds = p.boundsValue;
                    var center = v.At("center") ?? v.At("m_Center");
                    var size = v.At("size");
                    bounds.center = Point(center, bounds.center);
                    if (size != null) bounds.size = Point(size, bounds.size);
                    else bounds.extents = Point(v.At("m_Extent"), bounds.extents);
                    p.boundsValue = bounds;
                    return true;
                case SerializedPropertyType.Vector2Int:
                    var v2i = p.vector2IntValue;
                    p.vector2IntValue = new Vector2Int(PartInt(v, "x", v2i.x), PartInt(v, "y", v2i.y));
                    return true;
                case SerializedPropertyType.Vector3Int:
                    p.vector3IntValue = Point(v, p.vector3IntValue);
                    return true;
                case SerializedPropertyType.RectInt:
                    var ri = p.rectIntValue;
                    p.rectIntValue = new RectInt(PartInt(v, "x", ri.x), PartInt(v, "y", ri.y), PartInt(v, "width", ri.width), PartInt(v, "height", ri.height));
                    return true;
                case SerializedPropertyType.BoundsInt:
                    var grid = p.boundsIntValue;
                    grid.position = Point(v.At("position") ?? v.At("m_Position"), grid.position);
                    grid.size = Point(v.At("size") ?? v.At("m_Size"), grid.size);
                    p.boundsIntValue = grid;
                    return true;
                case SerializedPropertyType.ObjectReference:
                    if (v.At("$ref").Str() is string gid && gid.StartsWith("GlobalObjectId"))
                    {
                        var target = Resolve(gid);
                        p.objectReferenceValue = target;
                        if (p.objectReferenceValue == null && target is GameObject go)
                            foreach (var comp in go.GetComponents<Component>())
                            {
                                p.objectReferenceValue = comp;
                                if (p.objectReferenceValue != null) break;
                            }
                        return target == null || p.objectReferenceValue != null;
                    }
                    p.objectReferenceValue = Asset(v);
                    return true;
            }
            if (p.isArray && v is List<object> arr)
            {
                p.arraySize = arr.Count;
                var allOk = true;
                for (var i = 0; i < arr.Count; i++)
                    allOk &= Write(p.GetArrayElementAtIndex(i), arr[i]);
                return allOk;
            }
            if (!(v is Dictionary<string, object> parts)) return false;
            var ok = true;
            foreach (var kv in parts)
            {
                var child = p.FindPropertyRelative(kv.Key);
                ok &= child != null && Write(child, kv.Value);
            }
            return ok;
        }

        static double Num(object v) => v is double d ? d : v is bool b ? (b ? 1 : 0)
            : double.TryParse(v as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : 0;

        static float Part(object v, string key, float fallback) => v.At(key) is double d ? (float)d : fallback;
        static int PartInt(object v, string key, int fallback) => v.At(key) is double d ? (int)System.Math.Round(d) : fallback;

        static Vector3 Point(object data, Vector3 point) => new Vector3(
            Part(data, "x", point.x), Part(data, "y", point.y), Part(data, "z", point.z));

        static Vector3Int Point(object data, Vector3Int point) => new Vector3Int(
            PartInt(data, "x", point.x), PartInt(data, "y", point.y), PartInt(data, "z", point.z));

        internal static Object Asset(object v)
        {
            var guid = v.At("guid").Str();
            var id = v.At("$ref") is double n ? ((long)n).ToString(CultureInfo.InvariantCulture) : v.At("$ref").Str();
            if (string.IsNullOrEmpty(guid) || id == null || id == "0") return null;
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)))
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out _, out long fid) && fid.ToString(CultureInfo.InvariantCulture) == id) return o;
            return null;
        }

        public class Batch : System.IDisposable
        {
            readonly Dictionary<Object, SerializedObject> objects = new Dictionary<Object, SerializedObject>();
            readonly Dictionary<string, Object> resolved;
            readonly System.Action<SerializedObject> apply;
            bool disposed;

            public Batch(Dictionary<string, Object> resolved = null, bool useUndo = true)
                : this(resolved, useUndo ? so => so.ApplyModifiedProperties() : so => so.ApplyModifiedPropertiesWithoutUndo()) { }

            internal Batch(Dictionary<string, Object> resolved, System.Action<SerializedObject> apply)
            {
                this.resolved = resolved;
                this.apply = apply;
            }

            public SerializedProperty Find(string gid, string path)
            {
                var o = resolved != null ? (resolved.TryGetValue(gid, out var r) ? r : null) : Resolve(gid);
                if (o == null) return null;
                if (EditorUtility.IsPersistent(o) && AssetDatabase.GetAssetPath(o).StartsWith("Packages/", System.StringComparison.Ordinal)) return null;
                if (!objects.TryGetValue(o, out var so)) objects[o] = so = new SerializedObject(o);
                return so.FindProperty(path);
            }

            public void Flush(Object o)
            {
                if (o != null && objects.TryGetValue(o, out var so)) apply(so);
            }

            public void Done()
            {
                foreach (var so in objects.Values)
                {
                    apply(so);
                    so.Dispose();
                }
                objects.Clear();
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                foreach (var so in objects.Values) so.Dispose();
                objects.Clear();
            }
        }

        public static bool Revert(string gid, string path, Dictionary<string, Object> resolved = null, bool useUndo = true)
        {
            var o = resolved != null && resolved.TryGetValue(gid, out var r) ? r : Resolve(gid);
            if (o == null) return false;
            if (!PrefabUtility.IsPartOfPrefabInstance(o)) return true;
            using (var so = new SerializedObject(o))
            {
                var p = so.FindProperty(path);
                if (p == null) return false;
                if (p.prefabOverride)
                    PrefabUtility.RevertPropertyOverride(p, useUndo ? InteractionMode.UserAction : InteractionMode.AutomatedAction);
                return true;
            }
        }

        public static bool Driven(Object o, string property) => RoundtripCompanions.IsLocked(o, property);

        static System.Type uiGraphicType;
        static bool uiGraphicLookedUp;

        internal static bool IsUiGraphic(System.Type t)
        {
            if (t == null) return false;
            if (!uiGraphicLookedUp)
            {
                uiGraphicLookedUp = true;
                uiGraphicType = System.Type.GetType("UnityEngine.UI.Graphic, UnityEngine.UI");
            }
            return uiGraphicType != null && uiGraphicType.IsAssignableFrom(t);
        }

        internal static Component AddComponentSafe(GameObject go, System.Type t)
        {
            if (go == null || t == null) return null;
            if (IsUiGraphic(t) && go.GetComponent<CanvasRenderer>() == null)
                go.AddComponent<CanvasRenderer>();
            return go.AddComponent(t);
        }

        static readonly System.Type[] PointerHandlers =
        {
            typeof(UnityEngine.EventSystems.IPointerClickHandler),
            typeof(UnityEngine.EventSystems.IPointerDownHandler),
            typeof(UnityEngine.EventSystems.IDragHandler),
            typeof(UnityEngine.EventSystems.IScrollHandler),
            typeof(UnityEngine.EventSystems.IPointerEnterHandler)
        };

        internal static bool IsInputOnly(System.Type type) =>
            type != null && !IsUiGraphic(type) && (typeof(UnityEngine.UI.Selectable).IsAssignableFrom(type)
                || PointerHandlers.Any(handler => handler.IsAssignableFrom(type)));

        // A decorative stroke in front of a control must not steal its clicks.
        // For generated objects only, make the explicit handler's rectangle
        // the hit target, even when all the visible art is on children.
        internal static void ConfigureGeneratedInput(GameObject go, bool newObject, bool optionalGraphic = false)
        {
            var selectable = go.GetComponent<UnityEngine.UI.Selectable>();
            var interactive = selectable != null;
            foreach (var handler in PointerHandlers)
            {
                if (interactive) break;
                interactive = go.GetComponent(handler) != null;
            }
            var graphic = go.GetComponent<UnityEngine.UI.Graphic>();
            if (!interactive)
            {
                if (newObject && graphic != null) graphic.raycastTarget = false;
                return;
            }
            if (graphic == null)
            {
                if (optionalGraphic) return;
                var image = go.AddComponent<UnityEngine.UI.Image>();
                image.color = Color.clear;
                graphic = image;
            }
            if (!graphic.raycastTarget)
            {
                graphic.raycastTarget = true;
                if (!newObject && PrefabUtility.GetCorrespondingObjectFromSource(graphic) != null)
                    PrefabUtility.RecordPrefabInstancePropertyModifications(graphic);
            }
            if (selectable != null && selectable.targetGraphic == null) selectable.targetGraphic = graphic;
        }

        internal static int ClassIdOf(System.Type t)
        {
            if (t == typeof(GameObject)) return 1;
            if (t == typeof(Transform)) return 4;
            if (t == typeof(RectTransform)) return 224;
            if (t == typeof(Canvas)) return 223;
            if (t == typeof(CanvasRenderer)) return 222;
            if (t == typeof(CanvasGroup)) return 225;
            return typeof(MonoBehaviour).IsAssignableFrom(t) ? 114 : 0;
        }

        static readonly Dictionary<int, System.Type> KnownNumericBuiltin = new Dictionary<int, System.Type>
        {
            [1] = typeof(GameObject),
            [4] = typeof(Transform),
            [222] = typeof(CanvasRenderer),
            [223] = typeof(Canvas),
            [224] = typeof(RectTransform),
            [225] = typeof(CanvasGroup),
        };

        static Dictionary<string, System.Type> builtinByName;
        static List<System.Type> builtinTypeList;

        static void EnsureBuiltinCache()
        {
            if (builtinByName != null) return;
            builtinByName = new Dictionary<string, System.Type>(System.StringComparer.Ordinal);
            builtinTypeList = new List<System.Type>();
            foreach (var t in TypeCache.GetTypesDerivedFrom<Component>())
            {
                if (t == null || t.IsAbstract || t.IsGenericTypeDefinition || !t.IsPublic) continue;
                if (typeof(MonoBehaviour).IsAssignableFrom(t)) continue;
                if (string.IsNullOrEmpty(t.FullName)) continue;
                if ((t.Namespace ?? "").StartsWith("UnityEditor", System.StringComparison.Ordinal)) continue;
                if (!builtinByName.ContainsKey(t.FullName))
                    builtinByName[t.FullName] = t;
                if (t != typeof(RectTransform) && t != typeof(Transform))
                    builtinTypeList.Add(t);
            }
            builtinTypeList.Sort((a, b) => string.Compare(a.Name, b.Name, System.StringComparison.OrdinalIgnoreCase));
        }

        public static IEnumerable<System.Type> BuiltinTypes
        {
            get
            {
                EnsureBuiltinCache();
                return builtinTypeList;
            }
        }

        public static string TypeAddr(System.Type t, string script = null, int ordinal = 0)
        {
            if (t == null) return null;
            if (typeof(MonoBehaviour).IsAssignableFrom(t))
                return script != null ? TypeAddrPure.Format(114, script: script, ordinal: ordinal) : null;
            var cls = ClassIdOf(t);
            if (cls != 0)
                return TypeAddrPure.Format(cls, ordinal: ordinal);
            if (typeof(Component).IsAssignableFrom(t) && !string.IsNullOrEmpty(t.FullName))
                return TypeAddrPure.Format(0, builtin: t.FullName, ordinal: ordinal);
            return null;
        }

        public static string TypeAddr(Object o)
        {
            if (o is GameObject) return "type:1";
            var c = o as Component;
            if (c == null) return null;
            if (c is MonoBehaviour mb)
            {
                var script = MonoScript.FromMonoBehaviour(mb);
                var guid = script != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(script)) : null;
                return string.IsNullOrEmpty(guid) ? null : "type:114:" + guid;
            }
            return TypeAddr(c.GetType());
        }

        public static string TypeName(string addr) => TypeOf(addr)?.Name ?? addr;

        public static int TypeOrdinalOf(string addr) =>
            TypeAddrPure.TryParse(addr, out _, out _, out _, out var ord) ? ord : 0;

        public static System.Type TypeOf(string addr)
        {
            if (!TypeAddrPure.TryParse(addr, out var cls, out var script, out var builtin, out _)) return null;
            if (!string.IsNullOrEmpty(builtin))
            {
                EnsureBuiltinCache();
                if (builtinByName.TryGetValue(builtin, out var found)) return found;
                foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
                {
                    var t = asm.GetType(builtin, false);
                    if (t != null && typeof(Component).IsAssignableFrom(t))
                    {
                        builtinByName[builtin] = t;
                        return t;
                    }
                }
                return null;
            }
            if (cls == 114 && !string.IsNullOrEmpty(script))
            {
                var mono = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(script));
                return mono != null ? mono.GetClass() : null;
            }
            return KnownNumericBuiltin.TryGetValue(cls, out var known) ? known : null;
        }

        public static Object GetPartByAddr(GameObject go, string addr)
        {
            if (go == null || string.IsNullOrEmpty(addr)) return null;
            if (addr.StartsWith("src:", System.StringComparison.Ordinal))
            {
                var srcObj = Resolve(addr.Substring(4));
                if (srcObj == null) return null;
                foreach (var part in Parts(go))
                {
                    if (part == srcObj || SourceChain(part).Contains(srcObj))
                        return part;
                }
                return null;
            }
            var t = TypeOf(addr);
            if (t == null) return null;
            if (t == typeof(GameObject)) return go;
            if (t == typeof(Transform)) return go.transform;
            var ordinal = TypeOrdinalOf(addr);
            var comps = go.GetComponents(t);
            return ordinal >= 0 && ordinal < comps.Length ? comps[ordinal] : null;
        }

        public static Transform Counterpart(Transform srcRoot, Transform srcPart, Transform copyRoot)
        {
            var path = new List<int>();
            for (var t = srcPart; t != srcRoot; t = t.parent)
            {
                if (t == null) return null;
                path.Add(t.GetSiblingIndex());
            }
            var c = copyRoot;
            for (var i = path.Count - 1; i >= 0; i--)
            {
                if (path[i] >= c.childCount) return null;
                c = c.GetChild(path[i]);
            }
            return c;
        }

        // Instance-only rules can add a handler to the root or to one of the
        // inherited children. Never modify the source prefab or duplicate an
        // existing component on a bound object.
        internal static void AddParts(GameObject go, IEnumerable<string> parts, bool inherited, System.Action<string> warn, bool optionalGraphic = false)
        {
            var addedHandler = false;
            foreach (var addr in parts ?? Enumerable.Empty<string>())
            {
                var type = TypeOf(addr);
                if (type == null || type == typeof(RectTransform) || type == typeof(Transform) || type == typeof(GameObject)) continue;
                if (inherited && go.GetComponent(type) != null) continue;
                try
                {
                    if (AddComponentSafe(go, type) == null) warn($"Component {addr} not added on {go.name}");
                    else addedHandler |= typeof(UnityEngine.EventSystems.IEventSystemHandler).IsAssignableFrom(type);
                }
                catch (System.Exception e) { warn($"Component {addr} not added on {go.name}: {e.Message}"); }
            }
            if (!inherited || addedHandler) ConfigureGeneratedInput(go, !inherited, optionalGraphic);
        }

        public static void Add(Dictionary<string, object> answer, string into, Transform holder,
            out List<GameObject> made, out Dictionary<string, GameObject> created, out string problem,
            Dictionary<string, GameObject> bound = null, System.Action<GameObject> createdRoot = null)
        {
            var plan = answer != null && answer.TryGetValue("$addPlan", out var ready) ? ready as AddPlan : null;
            Add(plan, into, holder, out made, out created, out problem, bound, createdRoot);
        }

        internal static void Add(AddPlan plan, string into, Transform holder,
            out List<GameObject> made, out Dictionary<string, GameObject> created, out string problem,
            Dictionary<string, GameObject> bound = null, System.Action<GameObject> createdRoot = null)
        {
            made = new List<GameObject>();
            var problems = new List<string>();
            var references = new List<Redirect>();
            var byKernel = created = bound ?? new Dictionary<string, GameObject>();
            var entries = plan?.added ?? new List<AddNode>();
            var sources = ResolveAll(entries.SelectMany(e =>
                (e.places ?? Enumerable.Empty<AddPlace>()).Concat(e.members ?? Enumerable.Empty<AddPlace>())
                .Select(p => p.source)
                .Concat((e.removals ?? Enumerable.Empty<StructureRemoval>()).Select(r => r.source))
                .Append(e.planned)));
            GameObject Source(string id) => id != null && sources.TryGetValue(id, out var o) ? o as GameObject : null;
            foreach (var entry in entries)
            {
                var parentGid = entry.parent;
                GameObject parent;
                var nested = byKernel.TryGetValue(parentGid ?? "", out var m);
                if (nested) parent = m;
                else if (parentGid == Holder || parentGid == into && !string.IsNullOrEmpty(into)) parent = holder.gameObject;
                else if (Resolve(parentGid) is GameObject existing) parent = existing;
                else { problems.Add($"{entry.key}: its parent {parentGid} was not made; not made"); continue; }
                GameObject go;
                if (entry.copy != null)
                {
                    var src = Resolve(entry.copy) as GameObject;
                    if (src == null) { problems.Add($"{entry.key}: the object to copy does not exist; not made"); continue; }
                    go = Object.Instantiate(src, parent.transform, false);
                    if (!nested) createdRoot?.Invoke(go);
                    go.name = entry.name ?? src.name;
                    foreach (var member in entry.members ?? Enumerable.Empty<AddPlace>())
                    {
                        var part = Source(member.source);
                        var mine = part != null ? Counterpart(src.transform, part.transform, go.transform) : null;
                        if (mine == null) { problems.Add($"{member.key}: no counterpart in the copy; not made"); continue; }
                        AddParts(mine.gameObject, member.components, true, problems.Add);
                        made.Add(mine.gameObject);
                        byKernel.Add(member.unity, mine.gameObject);
                    }
                }
                else if (entry.template != null)
                {
                    var src = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(entry.template));
                    if (src == null) { problems.Add($"{entry.key}: template {entry.template} does not exist; not made"); continue; }
                    go = (GameObject)PrefabUtility.InstantiatePrefab(src, parent.transform);
                    if (!nested) createdRoot?.Invoke(go);
                    var at = Source(entry.planned);
                    if (at != null && at != src && PrefabUtility.IsPartOfPrefabInstance(at))
                    {
                        var why = TransferOverrides(at, go);
                        if (why != null) problems.Add($"{entry.key}: {why}");
                    }
                    var places = entry.places;
                    var srcPath = AssetDatabase.GetAssetPath(src);
                    var members = places == null || places.Count == 0 ? null : MembersOf(go);
                    foreach (var place in places ?? Enumerable.Empty<AddPlace>())
                    {
                        var part = Source(place.source);
                        if (part != null && at != null && at != src && IsUnder(part, at))
                            part = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(part, srcPath);
                        GameObject mine = null;
                        if (part != null)
                        {
                            members.TryGetValue(part, out mine);
                            if (mine == null && IsUnder(part, src))
                                mine = Counterpart(src.transform, part.transform, go.transform)?.gameObject;
                        }
                        if (mine != null)
                        {
                            AddParts(mine, place.components, true, problems.Add);
                            byKernel.Add(place.unity, mine);
                        }
                        else
                        {
                            problems.Add($"{place.key}: no counterpart in template prefab {srcPath} for planned member {place.source}");
                        }
                    }
                    if (entry.removals != null && entry.removals.Count > 0)
                        RemoveDefaults(go, entry, sources, references);
                }
                else
                {
                    go = new GameObject(entry.name ?? "node", typeof(RectTransform));
                    go.transform.SetParent(parent.transform, false);
                    if (!nested) createdRoot?.Invoke(go);
                }
                if (entry.siblingIndex >= 0 && go.transform.GetSiblingIndex() != entry.siblingIndex)
                    go.transform.SetSiblingIndex(entry.siblingIndex);
                AddParts(go, entry.components, entry.template != null || entry.copy != null, problems.Add, entry.optionalGraphic);
                byKernel.Add(entry.unity, go);
                made.Add(go);
            }
            if (references.Count > 0) RepairReferences(references, byKernel);
            problem = problems.Count > 0 ? string.Join("\n", problems) : null;
        }

        static System.Func<PropertyModification, (Object target, string path)> SwapTargets(
            GameObject old, GameObject next, List<SwapKeepRule> keep, HashSet<Object> valid)
        {
            var explicitTargets = new Dictionary<(string, string), (string target, string path)>();
            var paths = new HashSet<string>();
            foreach (var entry in keep ?? Enumerable.Empty<SwapKeepRule>())
            {
                if (entry == null) continue;
                if (entry.source != null && entry.field != null && entry.fromTarget == null) continue;
                var member = entry.fromTarget;
                var property = entry.fromProp ?? entry.propertyPath;
                if (string.IsNullOrEmpty(property)) continue;
                if (string.IsNullOrEmpty(member)) paths.Add(property);
                else explicitTargets[(member, property)] = (entry.toTarget ?? member, entry.toProp ?? property);
            }

            static (string, System.Type, int) Key(GameObject root, Object part)
            {
                var t = part is GameObject go ? go.transform : ((Component)part).transform;
                var index = part is Component c ? System.Array.IndexOf(c.GetComponents(c.GetType()), c) : 0;
                return (AnimationUtility.CalculateTransformPath(t, root.transform), part.GetType(), index);
            }
            var byId = valid.ToLookup(Gid);
            var from = Parts(old).SelectMany(part => SourceChain(part).Select(source => (part, source)))
                .ToLookup(x => x.source, x => x.part);
            var to = Parts(next).ToLookup(part => Key(next, part));
            return m =>
            {
                if (explicitTargets.TryGetValue((Gid(m.target), m.propertyPath), out var rule))
                    return (byId[rule.target].SingleOrDefault(), rule.path);
                if ((explicitTargets.Count > 0 || paths.Count > 0) && !paths.Any(p => Under(m.propertyPath, p)))
                    return default;
                var prior = from[m.target].SingleOrDefault();
                var match = prior ? to[Key(old, prior)].SingleOrDefault() : null;
                return (match ? PrefabUtility.GetCorrespondingObjectFromSource(match) : null, m.propertyPath);
            };
        }

        internal static string TransferOverrides(GameObject old, GameObject next, TargetOp swap = null,
            List<PropertyModification> missing = null)
        {
            var mods = PrefabUtility.GetPropertyModifications(old);
            if (mods == null || mods.Length == 0) return null;
            var valid = Parts(next).SelectMany(SourceChain).ToHashSet();
            var resolve = swap == null ? null : SwapTargets(old, next, swap.keepOverrides, valid);
            var path = AssetDatabase.GetAssetPath(old);
            var kept = new List<PropertyModification>();
            var lost = missing ?? new List<PropertyModification>();

            Object Reference(PropertyModification m)
            {
                var reference = m.objectReference;
                if (IsUnder(reference, old))
                {
                    if (swap == null) return Mapped(reference, old, next);
                    var link = Capture(m.target as Component ?? old.transform, m.propertyPath, reference, old,
                        new Destination { host = old, restored = next });
                    return CorrespondingPart(link, next);
                }
                if (swap != null || string.IsNullOrEmpty(path) || AssetDatabase.GetAssetPath(reference) != path)
                    return reference;
                var source = PrefabUtility.GetCorrespondingObjectFromSource(reference);
                return source && valid.Contains(source) ? source : null;
            }

            foreach (var m in mods)
            {
                if (m == null) continue;
                if (swap != null && !m.target) { lost.Add(m); continue; }
                var (target, property) = resolve == null ? (m.target, m.propertyPath) : resolve(m);
                if (!target || !valid.Contains(target)) { lost.Add(m); continue; }
                var reference = m.objectReference ? Reference(m) : null;
                if (m.objectReference && !reference) { lost.Add(m); continue; }
                kept.Add(new PropertyModification
                {
                    target = target, propertyPath = property, value = m.value, objectReference = reference,
                });
            }
            if (kept.Count > 0 || swap == null) PrefabUtility.SetPropertyModifications(next, kept.ToArray());
            if (lost.Count == 0) return null;
            var fields = lost.Select(m => m.propertyPath).Distinct();
            return swap == null ? $"overrides not carried over: {string.Join(", ", fields)}" :
                $"swap dropped {lost.Count} override(s): {string.Join(", ", fields.Take(6))}";
        }

        static bool IsUnder(Object o, GameObject root)
        {
            var t = (o as GameObject)?.transform ?? (o as Component)?.transform;
            return t != null && (t == root.transform || t.IsChildOf(root.transform));
        }

        static Object Mapped(Object o, GameObject at, GameObject go)
        {
            if (!IsUnder(o, at)) return null;
            var t = (o as GameObject)?.transform ?? ((Component)o).transform;
            var mine = Counterpart(at.transform, t, go.transform);
            if (mine == null) return null;
            if (o is GameObject) return mine.gameObject;
            var all = t.GetComponents(o.GetType());
            var i = System.Array.IndexOf(all, o);
            var theirs = mine.GetComponents(o.GetType());
            return i >= 0 && i < theirs.Length ? theirs[i] : null;
        }

        public const string Holder = "GlobalObjectId_V1-2-00000000000000000000000000000000-0-0";
    }
}
