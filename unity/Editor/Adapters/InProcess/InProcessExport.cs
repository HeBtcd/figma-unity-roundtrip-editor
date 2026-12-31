using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace F2U.InProcess
{
    static class InProcessExport
    {
        const string TmpGuid = "f4688fdb7df04437aeb418b961361dc5";
        const string ImageGuid = "fe87c0e1cc204ed48ad3b37840f39efc";

        internal static Map Handle(string command, Map req)
        {
            var guid = req.At("guid").Str();
            var path = string.IsNullOrEmpty(guid) ? null : AssetDatabase.GUIDToAssetPath(guid);
            var prefab = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
                return new Map { ["ok"] = false, ["error"] = $"prefab not found for guid '{guid}'" };

            switch (command)
            {
                case "read-companions": return ReadCompanions(prefab, req);
                case "export-design": return ExportDesign(prefab, guid, req);
                default: return new Map { ["ok"] = false, ["error"] = $"unknown export command '{command}'" };
            }
        }

        static string ScriptGuid(MonoBehaviour mb)
        {
            if (mb == null) return null;
            var ms = MonoScript.FromMonoBehaviour(mb);
            if (ms == null) return null;
            return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(ms, out var g, out long _) ? g : null;
        }

        static IEnumerable<(GameObject Go, RectTransform Rect, string NodeId, int Depth)> WalkUi(GameObject root, bool omitWorldBranches)
        {
            var stack = new Stack<(Transform Tr, int Depth)>();
            stack.Push((root.transform, 0));
            while (stack.Count > 0)
            {
                var (tr, depth) = stack.Pop();
                var rect = tr as RectTransform;
                if (rect == null && omitWorldBranches && depth > 0) continue;
                yield return (tr.gameObject, rect, Apply.Gid(tr.gameObject), depth);
                for (var i = tr.childCount - 1; i >= 0; i--)
                    stack.Push((tr.GetChild(i), depth + 1));
            }
        }

        static Map ReadComponentMap(Component comp, string scriptGuid)
        {
            var map = new Map(StringComparer.Ordinal);
            using (var so = new SerializedObject(comp))
            {
                var it = so.GetIterator();
                if (it.Next(true))
                {
                    do
                    {
                        if (it.depth == 0)
                            map[it.name] = Apply.Read(it);
                    } while (it.Next(false));
                }
            }
            map["m_GameObject"] = new Map { ["fileID"] = Apply.Gid(comp.gameObject) };
            if (!string.IsNullOrEmpty(scriptGuid))
                map["m_Script"] = new Map { ["guid"] = scriptGuid };
            return map;
        }

        static Map ReadCompanions(GameObject prefab, Map req)
        {
            var scripts = new Dictionary<string, string>(StringComparer.Ordinal);
            if (req.At("scripts") is System.Collections.IEnumerable scriptItems && !(req.At("scripts") is string))
                foreach (var item in scriptItems)
                {
                    if (item is string s) scripts[s] = null;
                    else if (item is Map m && m.At("script").Str() is string sg) scripts[sg] = m.At("reference").Str();
                }

            var inputs = new List<object>();
            var omitWorld = req.At("omitWorldBranches").Flag();
            foreach (var (go, rect, nodeId, _) in WalkUi(prefab, omitWorld))
            {
                foreach (var mb in go.GetComponents<MonoBehaviour>())
                {
                    var sg = ScriptGuid(mb);
                    if (sg == null || !scripts.TryGetValue(sg, out var refField)) continue;
                    var part = ReadComponentMap(mb, sg);
                    if (!string.IsNullOrEmpty(refField))
                    {
                        using var so = new SerializedObject(mb);
                        var refComp = so.FindProperty(refField)?.objectReferenceValue as Component;
                        if (refComp != null)
                        {
                            part["$reference"] = ReadComponentMap(refComp, ScriptGuid(refComp as MonoBehaviour));
                            if (rect != null) part["$rect"] = ReadComponentMap(rect, null);
                        }
                    }
                    inputs.Add(new Map { ["id"] = nodeId, ["script"] = sg, ["part"] = part });
                }
            }
            return new Map { ["ok"] = true, ["inputs"] = inputs };
        }

        static string ConstraintMode(float min, float max, float delta, float pos, bool vertical)
        {
            const float Eps = 1e-3f;
            if (Math.Abs(min - max) < Eps)
            {
                if (Math.Abs(min - 0.5f) < Eps) return "CENTER";
                if (vertical) return Math.Abs(min - 1f) < Eps ? "MIN" : "MAX";
                return Math.Abs(min) < Eps ? "MIN" : "MAX";
            }
            if (Math.Abs(min) < Eps && Math.Abs(max - 1f) < Eps) return "STRETCH";
            if (Math.Abs(delta) < Eps && Math.Abs(pos) < Eps && min < max) return "SCALE";
            return "MIN";
        }

        static Map SolidPaint(Color c) => new Map
        {
            ["type"] = "SOLID",
            ["visible"] = true,
            ["opacity"] = 1d,
            ["color"] = new Map { ["r"] = (double)c.r, ["g"] = (double)c.g, ["b"] = (double)c.b, ["a"] = (double)c.a },
        };

        static Map ExportDesign(GameObject prefab, string guid, Map req)
        {
            var assetName = req.At("assetName").Str() ?? prefab.name;
            var config = req.At("config").Obj();
            var viewport = config?.At("viewport").Obj();
            var vw = viewport?.At("x").Num() ?? 0d;
            var vh = viewport?.At("y").Num() ?? 0d;
            var figma = config?.At("figma").Obj();
            var smallSize = figma?.At("smallSize").Str() ?? "reject";
            var textChildren = figma?.At("textChildren").Str() ?? "reject";
            var pageName = figma?.At("pageName").Str() ?? "Imported Design";
            var omitWorld = req.At("omitWorldBranches").Flag();
            var companionValues = req.At("companionValues").Obj();

            var visitedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, _, nodeId, _) in WalkUi(prefab, omitWorld))
                visitedIds.Add(nodeId);
            if (companionValues != null)
            {
                foreach (var k in companionValues.Keys)
                    if (!visitedIds.Contains(k))
                        return new Map { ["ok"] = false, ["error"] = "stale companion target" };
            }

            var nextId = 0;
            string NextId() => $"1:{++nextId}";

            Map BuildNode(GameObject go, RectTransform rect, double parentW, double parentH, bool isRoot)
            {
                double w, h, left, top;
                string hConstraint = null, vConstraint = null;
                if (isRoot)
                {
                    w = vw > 0 ? vw : (rect != null ? rect.rect.width : 0d);
                    h = vh > 0 ? vh : (rect != null ? rect.rect.height : 0d);
                    left = 0d;
                    top = 0d;
                }
                else
                {
                    var min = rect.anchorMin;
                    var max = rect.anchorMax;
                    var piv = rect.pivot;
                    var sd = rect.sizeDelta;
                    var ap = rect.anchoredPosition;
                    w = (max.x - min.x) * parentW + sd.x;
                    left = min.x * parentW + ap.x - piv.x * w;
                    h = (max.y - min.y) * parentH + sd.y;
                    top = (1d - max.y) * parentH - ap.y - (1d - piv.y) * h;
                    hConstraint = ConstraintMode(min.x, max.x, sd.x, ap.x, false);
                    vConstraint = ConstraintMode(min.y, max.y, sd.y, ap.y, true);
                }
                if (smallSize == "minimum")
                {
                    w = Math.Max(w, 0.01d);
                    h = Math.Max(h, 0.01d);
                }

                MonoBehaviour tmp = null, img = null;
                foreach (var mb in go.GetComponents<MonoBehaviour>())
                {
                    var sg = ScriptGuid(mb);
                    if (sg == TmpGuid && tmp == null) tmp = mb;
                    else if (sg == ImageGuid && img == null) img = mb;
                }

                var uiChildren = new List<(GameObject Go, RectTransform Rect)>();
                var tr = go.transform;
                for (var i = 0; i < tr.childCount; i++)
                {
                    var childTr = tr.GetChild(i);
                    if (childTr is RectTransform childRect) uiChildren.Add((childTr.gameObject, childRect));
                    else if (!omitWorld) uiChildren.Add((childTr.gameObject, null));
                }

                var nodeId = Apply.Gid(go);
                Map compVals = companionValues != null && companionValues.TryGetValue(nodeId, out var cvObj) ? cvObj.Obj() : null;

                var node = new Map
                {
                    ["id"] = NextId(),
                    ["name"] = isRoot ? assetName : go.name,
                    ["visible"] = go.activeSelf,
                    ["size"] = new Map { ["x"] = w, ["y"] = h },
                    ["transform"] = new Map { ["m00"] = 1d, ["m01"] = 0d, ["m02"] = left, ["m10"] = 0d, ["m11"] = 1d, ["m12"] = top },
                };
                if (!isRoot)
                {
                    node["horizontalConstraint"] = hConstraint;
                    node["verticalConstraint"] = vConstraint;
                }

                Map BuildTextPayload(Map target, double tw, double th, double tx, double ty, bool inheritBounds)
                {
                    using var so = new SerializedObject(tmp);
                    var text = so.FindProperty("m_text")?.stringValue ?? "";
                    var fsProp = so.FindProperty("m_fontSize");
                    var colProp = so.FindProperty("m_fontColor");
                    target["type"] = "TEXT";
                    if (inheritBounds)
                    {
                        target["size"] = new Map { ["x"] = tw, ["y"] = th };
                        target["transform"] = new Map { ["m00"] = 1d, ["m01"] = 0d, ["m02"] = tx, ["m10"] = 0d, ["m11"] = 1d, ["m12"] = ty };
                        target["horizontalConstraint"] = "STRETCH";
                        target["verticalConstraint"] = "STRETCH";
                    }
                    target["textData"] = new Map { ["characters"] = text };
                    target["fontSize"] = compVals != null && compVals.TryGetValue("fontSize", out var fsVal) ? fsVal : (double)(fsProp?.floatValue ?? 14f);
                    target["textAutoResize"] = compVals != null && compVals.TryGetValue("textAutoResize", out var arVal) ? arVal : "NONE";
                    if (colProp != null) target["fillPaints"] = new List<object> { SolidPaint(colProp.colorValue) };
                    if (compVals != null)
                        foreach (var kv in compVals)
                            if (!target.ContainsKey(kv.Key))
                                target[kv.Key] = kv.Value;
                    return target;
                }

                if (tmp != null && uiChildren.Count == 0)
                {
                    BuildTextPayload(node, w, h, left, top, false);
                }
                else
                {
                    node["type"] = "FRAME";
                    if (img != null)
                    {
                        using var so = new SerializedObject(img);
                        var colProp = so.FindProperty("m_Color");
                        if (colProp != null) node["fillPaints"] = new List<object> { SolidPaint(colProp.colorValue) };
                    }
                    var childMaps = new List<object>();
                    if (tmp != null && textChildren == "wrap")
                    {
                        var textNode = new Map { ["id"] = NextId(), ["name"] = go.name, ["visible"] = true };
                        childMaps.Add(BuildTextPayload(textNode, w, h, 0d, 0d, true));
                    }
                    foreach (var (cGo, cRect) in uiChildren)
                        if (cRect != null) childMaps.Add(BuildNode(cGo, cRect, w, h, false));
                    node["children"] = childMaps;
                    if (tmp == null && compVals != null)
                        foreach (var kv in compVals)
                            if (!node.ContainsKey(kv.Key))
                                node[kv.Key] = kv.Value;
                }
                return node;
            }

            var rootNode = BuildNode(prefab, prefab.transform as RectTransform, vw, vh, true);
            var doc = new Map
            {
                ["name"] = assetName,
                ["documentId"] = guid,
                ["fileKey"] = guid,
                ["document"] = new Map
                {
                    ["id"] = "0:0",
                    ["type"] = "DOCUMENT",
                    ["name"] = "Document",
                    ["children"] = new List<object>
                    {
                        new Map
                        {
                            ["id"] = "0:1",
                            ["type"] = "CANVAS",
                            ["name"] = pageName,
                            ["children"] = new List<object> { rootNode },
                        }
                    },
                },
            };
            return new Map { ["ok"] = true, ["content"] = Json.Write(doc), ["report"] = new Map() };
        }
    }
}
