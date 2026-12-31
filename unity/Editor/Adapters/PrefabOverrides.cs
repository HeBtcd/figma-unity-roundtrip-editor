using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace F2U
{
    sealed class PrefabOverrides
    {
        readonly List<(Object target, List<(string key, string val, Object obj)> entries, List<string> arrays, string clear)> edits = new();

        public int ClearCount { get; private set; }
        public void Revert(Object target, string path)
        {
            edits.Add((target, null, null, path));
            ClearCount++;
        }

        public void Capture(SerializedProperty property)
        {
            var target = property.serializedObject.targetObject;
            if (!target || !EditorUtility.IsPersistent(target) || !PrefabUtility.IsPartOfPrefabInstance(target)) return;
            var entries = new List<(string, string, Object)>();
            var arrays = new List<string>();
            CollectOverrideEntries(property, entries, arrays);
            if (entries.Count != 0) edits.Add((target, entries, arrays, null));
        }

        public void Commit()
        {
            foreach (var group in edits.Where(e => e.target).GroupBy(e => PrefabUtility.GetPrefabInstanceHandle(e.target)))
            {
                if (!group.Key) continue;
                var slots = group.Select(e => (source: PrefabUtility.GetCorrespondingObjectFromSource(e.target), e.entries, e.arrays, e.clear))
                    .Where(e => e.source).ToList();
                var list = (PrefabUtility.GetPropertyModifications(group.Key) ?? Array.Empty<PropertyModification>()).ToList();
                var arrays = slots.Where(e => e.arrays?.Count > 0).ToLookup(e => e.source);
                var removed = list.RemoveAll(m => m.propertyPath != null &&
                    arrays[m.target].Any(e => e.arrays.Any(p => m.propertyPath.StartsWith(p, StringComparison.Ordinal))));
                var index = new Dictionary<(Object, string), PropertyModification>(list.Count);
                foreach (var mod in list) index[(mod.target, mod.propertyPath)] = mod;
                var written = false;
                foreach (var edit in slots.Where(e => e.entries != null))
                {
                    foreach (var (key, val, obj) in edit.entries)
                    {
                        if (!index.TryGetValue((edit.source, key), out var mod))
                        {
                            mod = new PropertyModification { target = edit.source, propertyPath = key };
                            list.Add(mod);
                            index[(edit.source, key)] = mod;
                        }
                        mod.value = val;
                        mod.objectReference = obj;
                        written = true;
                    }
                }
                var drop = slots.Where(e => e.clear != null).ToLookup(e => e.source, e => e.clear);
                removed += list.RemoveAll(m => drop[m.target].Any(path => Apply.Under(m.propertyPath, path)));
                if (!written && removed == 0) continue;
                PrefabUtility.SetPropertyModifications(group.Key, list.ToArray());
                if (written) EditorUtility.SetDirty(group.Key);
            }
        }

        static void CollectOverrideEntries(SerializedProperty p, List<(string key, string val, Object obj)> entries, List<string> arrayPrefixes)
        {
            if (p == null) return;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var path = p.propertyPath;
            void AddD(string suffix, double val) => entries.Add((path + suffix, val.ToString("R", inv), null));
            void AddI(string suffix, int val) => entries.Add((path + suffix, val.ToString(inv), null));
            void AddV3(string pre, Vector3 v) { AddD(pre + ".x", v.x); AddD(pre + ".y", v.y); AddD(pre + ".z", v.z); }
            void AddV3i(string pre, Vector3Int v) { AddI(pre + ".x", v.x); AddI(pre + ".y", v.y); AddI(pre + ".z", v.z); }

            switch (p.propertyType)
            {
                case SerializedPropertyType.String: entries.Add((path, p.stringValue ?? "", null)); return;
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask: entries.Add((path, p.longValue.ToString(inv), null)); return;
                case SerializedPropertyType.Enum:
                case SerializedPropertyType.Character: AddI("", p.intValue); return;
                case SerializedPropertyType.Boolean: entries.Add((path, p.boolValue ? "1" : "0", null)); return;
                case SerializedPropertyType.Float: AddD("", p.doubleValue); return;
                case SerializedPropertyType.Color: var c = p.colorValue; AddD(".r", c.r); AddD(".g", c.g); AddD(".b", c.b); AddD(".a", c.a); return;
                case SerializedPropertyType.Vector2: var v2 = p.vector2Value; AddD(".x", v2.x); AddD(".y", v2.y); return;
                case SerializedPropertyType.Vector3: AddV3("", p.vector3Value); return;
                case SerializedPropertyType.Vector4: var v4 = p.vector4Value; AddD(".x", v4.x); AddD(".y", v4.y); AddD(".z", v4.z); AddD(".w", v4.w); return;
                case SerializedPropertyType.Quaternion: var q = p.quaternionValue; AddD(".x", q.x); AddD(".y", q.y); AddD(".z", q.z); AddD(".w", q.w); return;
                case SerializedPropertyType.Rect: var r = p.rectValue; AddD(".x", r.x); AddD(".y", r.y); AddD(".width", r.width); AddD(".height", r.height); return;
                case SerializedPropertyType.Bounds: var b = p.boundsValue; AddV3(".m_Center", b.center); AddV3(".m_Extent", b.extents); return;
                case SerializedPropertyType.Vector2Int: var v2i = p.vector2IntValue; AddI(".x", v2i.x); AddI(".y", v2i.y); return;
                case SerializedPropertyType.Vector3Int: AddV3i("", p.vector3IntValue); return;
                case SerializedPropertyType.RectInt: var ri = p.rectIntValue; AddI(".x", ri.x); AddI(".y", ri.y); AddI(".width", ri.width); AddI(".height", ri.height); return;
                case SerializedPropertyType.BoundsInt: var bi = p.boundsIntValue; AddV3i(".m_Position", bi.position); AddV3i(".m_Size", bi.size); return;
                case SerializedPropertyType.ObjectReference: entries.Add((path, "", p.objectReferenceValue)); return;
            }
            if (p.isArray)
            {
                arrayPrefixes.Add(path + ".Array.data[");
                AddI(".Array.size", p.arraySize);
                for (var i = 0; i < p.arraySize; i++)
                    CollectOverrideEntries(p.GetArrayElementAtIndex(i), entries, arrayPrefixes);
                return;
            }
            if (!p.hasChildren) return;
            var depth = p.depth;
            var it = p.Copy();
            var end = p.GetEndProperty();
            if (it.Next(true))
                while (!SerializedProperty.EqualContents(it, end))
                {
                    if (it.depth == depth + 1) CollectOverrideEntries(it, entries, arrayPrefixes);
                    if (!it.Next(false)) break;
                }
        }
    }
}
