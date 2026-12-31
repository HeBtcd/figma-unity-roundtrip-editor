using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace F2U
{
    static class TypeAddrPure
    {
        static bool Digit(char c) => c is >= '0' and <= '9';
        static bool Letter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';
        static bool Number(ReadOnlySpan<char> part, out int value) =>
            int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);

        public static bool TryParse(string addr, out int cls, out string script, out string builtin, out int ordinal)
        {
            cls = ordinal = 0;
            script = builtin = null;
            if (addr == null || !addr.StartsWith("type:", StringComparison.Ordinal)) return false;
            var body = addr.AsSpan(5);
            var hash = body.IndexOf('#');
            if (hash >= 0)
            {
                if (!Number(body.Slice(hash + 1), out ordinal)) return false;
                body = body.Slice(0, hash);
            }
            var split = body.IndexOf(':');
            if (split < 0) return Number(body, out cls);
            var name = body.Slice(split + 1);
            var type = body.Slice(0, split);
            if (type.SequenceEqual("builtin".AsSpan()))
            {
                if (name.IsEmpty || !Letter(name[0])) return false;
                foreach (char c in name)
                    if (!Letter(c) && !Digit(c) && c != '.' && c != '+') return false;
                builtin = name.ToString();
            }
            else
            {
                if (name.Length != 32 || !Number(type, out cls)) return false;
                foreach (char c in name)
                    if (!Digit(c) && !(c is >= 'a' and <= 'f')) return false;
                script = name.ToString();
            }
            return true;
        }

        public static string Format(int cls, string script = null, string builtin = null, int ordinal = 0)
        {
            var name = !string.IsNullOrEmpty(builtin) ? "builtin:" + builtin
                : cls == 114 && !string.IsNullOrEmpty(script) ? "114:" + script
                : cls > 0 ? cls.ToString(CultureInfo.InvariantCulture) : null;
            if (name == null) return null;
            return "type:" + name + (ordinal > 0 ? "#" + ordinal.ToString(CultureInfo.InvariantCulture) : "");
        }
    }

    sealed class SwapKeepRule
    {
        public string propertyPath, fromTarget, fromProp, toTarget, toProp, source, field;
        public object value;

        public object ToCanonical()
        {
            if (source == null && fromTarget == null && toTarget == null && fromProp == null && toProp == null && field == null && value == null)
                return propertyPath;
            var d = new Dictionary<string, object>(StringComparer.Ordinal);
            if (propertyPath != null) d["propertyPath"] = propertyPath;
            if (fromTarget != null) d["fromTarget"] = fromTarget;
            if (fromProp != null) d["fromProp"] = fromProp;
            if (toTarget != null) d["toTarget"] = toTarget;
            if (toProp != null) d["toProp"] = toProp;
            if (source != null) d["source"] = source;
            if (field != null) d["field"] = field;
            if (value != null) d["value"] = value;
            return d;
        }
    }

    sealed class CompInfo
    {
        public string kind, key, unity;
        public List<List<object>> rows = new List<List<object>>();
    }

    sealed class PrefabConflict
    {
        public string key, label;
        public List<string> targets = new List<string>();
    }

    class SwapInfo
    {
        public string from, to, toAssetGuid;
        public bool owned;
        public int keepCount, dropCount;
        internal string changes;

        public string Selection => Json.Write(new object[] { from, to, toAssetGuid, owned, keepCount, dropCount, changes });

        public static SwapInfo Read(object v) => v as SwapInfo;
    }

    class SuppressedEntry
    {
        public string kind, source, attr, target, tattr, by, reason;
        public string rank, winnerRank;

        internal static string Priority(int first, int second) => $"match {first + 1}, table {second + 1}";

        public string Explanation
        {
            get
            {
                if (!string.IsNullOrEmpty(reason)) return reason;
                if (kind == "shadowed")
                {
                    var winner = string.IsNullOrEmpty(by) ? "Higher priority rule" : by;
                    return rank != null && winnerRank != null
                        ? $"{winner} ({winnerRank}) takes precedence over {rank}"
                        : $"{winner} takes precedence";
                }
                if (kind == "inherited") return "Inherited from the source component";
                return string.IsNullOrEmpty(by) ? kind : "by " + by;
            }
        }
    }

    sealed class FaultEntry
    {
        public string kind, source, target, field, property, reason, master;
        public string[] row;
        public List<string> targets;
        public bool templateOnly;
    }

    sealed class MemberLink
    {
        public string parent, source, target;
    }

    sealed class AddPlace
    {
        public string key, source, unity, bindingKey;
        public List<string> components;
    }

    sealed class ClearedLink
    {
        public string owner, property;
    }

    sealed class StructureRemoval
    {
        public string source, replacement;
        public Dictionary<string, string> members;
        public List<ClearedLink> cleared;
    }

    sealed class AddNode
    {
        public string id, key, name, unity, parent, parentKey, planned, template, copy, bindingKey;
        public int siblingIndex = -1;
        public bool optionalGraphic;
        public List<string> components;
        public List<AddPlace> places;
        public List<AddPlace> members;
        public List<StructureRemoval> removals;
    }

    sealed class StructurePlan
    {
        public string key, unity, template;
        public List<AddPlace> places = new List<AddPlace>();
        public List<StructureRemoval> removals = new List<StructureRemoval>();
        public List<AddNode> added = new List<AddNode>();
    }

    sealed class DesignLinkNode
    {
        public string id, parent, role, unity;
        public Dictionary<string, string> uiLinks;
    }

    sealed class MasterPlanEntry
    {
        public string key, fingerprint;
    }

    sealed class AddPlan
    {
        public bool ok;
        public string error;
        public string fingerprint;
        public List<AddNode> added = new List<AddNode>();
        public List<(string key, string unity)> records = new List<(string, string)>();
        public List<StructurePlan> structures = new List<StructurePlan>();
        public Dictionary<string, string> outcomes = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<FaultEntry> faults = new List<FaultEntry>();
        public List<SuppressedEntry> suppressed = new List<SuppressedEntry>();
    }

    class WrittenOverride
    {
        public string source, target, property;
        public List<string> ToTuple() => new List<string> { source ?? "", target ?? "", property ?? "" };
    }

    class FrameBox
    {
        public List<object> parent, self;
    }

    sealed class RenderNotice
    {
        public string layer, context, source, target, reason, root;
        public int asset;
        public string Raw => layer + " (" + target + ")  " + reason;
        public string Topic
        {
            get
            {
                var s = reason ?? "";
                bool Is(string prefix) => s.StartsWith(prefix, StringComparison.Ordinal);
                if (Is("effects[")) return "Effects";
                if (Is("stroke") || Is("dashPattern") || Is("border weights")) return "Strokes";
                if (Is("fillPaints[") || Is("Multiple image fills")) return "Fills";
                if (Is("mask geometry")) return "Masks";
                if (Is("Linear text gradient")) return "Text gradients";
                if (Is("fillGeometry") || Is("mixed windingRule") || Is("booleanOperation")) return "Vector paths";
                return "Appearance";
            }
        }
        public static string Block(IEnumerable<RenderNotice> rows)
        {
            var lines = rows.Select(r => r.Raw).Distinct().ToList();
            return lines.Count == 0 ? "" : "\n\nRendering limits (non-blocking)\n" + string.Join("\n", lines);
        }
    }

    sealed class TargetOp : Leaf
    {
        public string kind, seed, template, from, to, toAssetGuid;
        public bool composite;
        public int siblingIndex = -1;
        public List<object> components;
        public List<SwapKeepRule> keepOverrides;
        public List<string> dropOverrides;
        public WrittenOverride recordWritten, consumeWritten;
        internal List<(string source, string field)> origins;

        public string target => Unity;
        public string property => Property;
        public string SwapSelection => BuildSwapInfo(owned: true).Selection;

        public SwapInfo BuildSwapInfo(bool owned)
        {
            var keep = keepOverrides ?? new List<SwapKeepRule>();
            var drop = dropOverrides ?? new List<string>();
            return new SwapInfo
            {
                from = from, to = to, toAssetGuid = toAssetGuid, owned = owned,
                keepCount = keep.Count, dropCount = drop.Count,
                changes = keep.Count + drop.Count == 0 ? null
                    : Json.Write(new object[] { keep.Select(k => k.ToCanonical()).ToList(), drop }),
            };
        }

        internal IEnumerable<WrittenOverride> Records()
        {
            var record = clear ? consumeWritten : recordWritten;
            if (record == null || record.target != target || record.property != property) yield break;
            yield return record;
            if (origins == null) yield break;
            foreach (var source in origins.Select(o => o.source).Distinct())
                if (source != record.source) yield return new WrittenOverride { source = source, target = target, property = property };
        }

        internal IEnumerable<Leaf> Inputs()
        {
            yield return this;
            if (origins == null) yield break;
            var seen = new HashSet<(string, string)> { (at, FieldPath) };
            foreach (var (source, rawField) in origins)
            {
                var field = rawField == "@self" ? "" : rawField;
                if (!seen.Add((source, field))) continue;
                var view = (Leaf)MemberwiseClone();
                view.at = source;
                view.pair = new List<object> { source, field, target, property };
                yield return view;
            }
        }
    }

    class Sketch
    {
        public float w, h;
        public string preview;
        public List<object> items = new List<object>();
    }

    class Frame
    {
        public string id, name;
        public Sketch sketch;
    }

    class DesignPage
    {
        public string id, name;
        public List<string> roots;
    }

    class Doc
    {
        public string source, name, id, assetDir;
        public List<DesignPage> pages = new List<DesignPage>();
        public List<Frame> frames = new List<Frame>();

        public static Doc Read(object v) =>
            v is Dictionary<string, object> d && d.TryGetValue("$doc", out var ready) ? ready as Doc : null;
    }

    class TreeNode
    {
        public string id, key, name, type, parent, state, unity, frame, skip, role, characters;
        public string pass, corrKind, mismatchMaster;
        public bool validationPending;
        public SwapInfo swap;
        public bool isInternal;
        public int overrideCount, faultCount, suppressedCount;
        public List<object> pair;
        public int depth;
        public bool visible = true;
        public List<string> assetKeys = new List<string>();
        public bool inComponent;
        public bool inPairedComponent;
        public float x, y, w, h;
        public List<string> names = new List<string>();
        public List<string> scopes = new List<string>();
        public List<(string kind, string label)> scopeLabels = new List<(string, string)>();
        public List<string> reaches = new List<string>();
        public List<TreeNode> children = new List<TreeNode>();
        public string pageId;
        public Sketch localSketch;

        static List<TreeNode> FinalizeTree(List<TreeNode> all, Doc doc)
        {
            var byId = new Dictionary<string, TreeNode>(all.Count, StringComparer.Ordinal);
            var pages = new Dictionary<string, string>(StringComparer.Ordinal);
            if (doc != null)
                foreach (var page in doc.pages)
                    foreach (var root in page.roots)
                        if (!string.IsNullOrEmpty(root)) pages[root] = page.id;
            foreach (var n in all)
            {
                n.children.Clear();
                n.state = n.unity != null ? "paired" : "unpaired";
                n.inComponent = n.type == "COMPONENT" || n.type == "INSTANCE" || n.type == "COMPONENT_SET";
                byId[n.id] = n;
                if (n.parent != null && byId.TryGetValue(n.parent, out var p))
                {
                    p.children.Add(n);
                    n.visible = n.visible && p.visible;
                    n.inComponent = n.inComponent || p.inComponent;
                    if (n.skip == null && p.skip != null) n.skip = p.skip;
                    n.inPairedComponent = p.inPairedComponent || (p.inComponent && p.state == "paired");
                }
            }
            foreach (var n in all)
            {
                if (n.parent != null && byId.TryGetValue(n.parent, out var p))
                {
                    n.pageId = p.pageId;
                    n.frame = p.type == "SECTION" && n.type == "FRAME" ? n.id : p.frame;
                }
                else
                {
                    pages.TryGetValue(n.id, out n.pageId);
                    n.frame = n.id;
                }
            }
            for (var i = all.Count - 1; i >= 0; --i)
            {
                var n = all[i];
                if (n.frame == null || !byId.TryGetValue(n.frame, out var top) || top.parent == null) continue;
                top.localSketch ??= new Sketch { w = top.w, h = top.h };
                n.x -= top.x;
                n.y -= top.y;
            }
            return all;
        }

        public static List<TreeNode> Finish(List<TreeNode> nodes, Doc doc = null) => FinalizeTree(nodes, doc);

        public static List<TreeNode> ReadAll(object answer, Doc doc = null) =>
            answer is Dictionary<string, object> d && d.TryGetValue("$nodes", out var x) && x is List<TreeNode> ready
                ? FinalizeTree(ready, doc) : new List<TreeNode>();
    }

    static class TreeScope
    {
        public static bool Own(string scope) => scope == "own" || scope == "only";
        public static string At(TreeNode n, int i) => n != null && i >= 0 && i < n.scopes.Count ? n.scopes[i] : "own";
        public static bool OwnAt(TreeNode n, int i) => Own(At(n, i));
        public static bool Defines(TreeNode n, string key)
        {
            var i = n != null ? n.names.IndexOf(key) : -1;
            return i >= 0 && i < n.reaches.Count && n.reaches[i] == "spec";
        }
    }

    class Field
    {
        public string path, kind, section, label, overrideSource, displayValue;
        public int sectionOrder;
        public object value;
        public List<Leaf> pairs = new List<Leaf>();
        public List<SuppressedEntry> suppressed = new List<SuppressedEntry>();
        public List<(string key, string label, List<List<object>> rows)> refs = new List<(string, string, List<List<object>>)>();

        public static List<Field> ReadAll(object answer) =>
            answer is Dictionary<string, object> d && d.TryGetValue("$fields", out var x) && x is List<Field> ready
                ? ready : new List<Field>();
    }

    enum LeafFault { None, DeadTarget, NoPath, Domain, Value }

    class LeafResolution
    {
        public bool typeRule { get; set; }
        public bool driven { get; set; }
        public string drivenReason { get; set; }
        public bool matches { get; set; }
        public LeafFault fault { get; set; }
        public string detail { get; set; }
        public virtual bool Landed => false;
        public bool Broken => fault != LeafFault.None;
    }

    class Leaf
    {
        public List<object> pair, declared;
        public bool declarationOnly;
        public string contributors;
        public string at;
        public object value, mediated;
        public FrameBox frame;
        public List<object> box;
        public bool clear;
        public LeafResolution resolution { get; set; }
        public string Key => pair[0].Str();
        public string FieldPath => pair[1].Str();
        public string Unity => pair[2].Str();
        public string Property => pair[3].Str();

        public static string Sources(object value)
        {
            if (!(value is List<object> sources)) return value as string;
            return string.Join(", ", sources.Select(x =>
                x is List<object> p && p.Count == 2 ? $"{p[0]}.{p[1]}" : x as string ?? Json.Write(x)));
        }
    }

    class PreviewLeaf
    {
        public int index;
        public string type, field, property;
        public object value;
        public FrameBox frame;
        public List<object> box;
        public bool clear;
    }

    class PreviewAnswer
    {
        public float w, h;
        public string paired;
        public bool skipped;
        public List<object> added = new List<object>();
        public List<PreviewLeaf> leaves = new List<PreviewLeaf>();
        public List<TargetOp> ops = new List<TargetOp>();

        public static PreviewAnswer Read(Dictionary<string, object> answer) =>
            answer != null && answer.TryGetValue("$preview", out var x) ? x as PreviewAnswer : null;
    }

    static class FaultReport
    {
        static readonly Dictionary<string, string> Meaning = new Dictionary<string, string>
        {
            ["bad-row"] = "rule row refused",
            ["bad-record"] = "records row refused",
            ["underived"] = "Figma member has no counterpart in the prefab; planned as a plain object",
            ["ambiguous"] = "several Unity objects could match; nothing was paired",
            ["conflict"] = "rules of equal rank disagree; nothing was written or paired",
            ["stale"] = "a record points elsewhere than the current pairing",
            ["mismatch"] = "the instance's prefab is not the one its component is bound to",
            ["missing-part"] = "the Unity object lacks the component a rule writes",
            ["missing-target"] = "a rule or record names a Unity object that does not exist",
            ["awaits-create"] = "has no Unity object yet; Generate creates it",
            ["unplaced"] = "has no Unity object and no parent to create it under",
            ["unplaceable"] = "planned under an existing object that this generation does not write into; not created",
            ["uninstantiable"] = "its counterpart is an inner object of a prefab, which cannot be instantiated; planned as a plain object",
            ["undeclared"] = "a planned write matches no row at the property it writes; not written",
            ["unlowered-clear"] = "a value is no longer set, but its object derives from nothing to take a value from; left as it is",
            ["unpaired-ref"] = "a value refers to a Figma node that has no Unity object; not written",
            ["dead-target"] = "a rule names a Unity object that does not exist",
            ["orphan"] = "a record names a Unity object that no longer exists",
            ["cyclic-derivation"] = "objects derive from each other in a cycle; that derivation is ignored",
            ["dangling-derivation"] = "an object derives from one that is not loaded",
            ["dangling"] = "an object's parent is not loaded",
            ["unreachable"] = "an object is not under any root",
            ["duplicate"] = "two objects share one id; neither is used",
            ["malformed"] = "input that is not well-formed was ignored",
            ["unencodable"] = "the Figma value has no Unity encoding; not written",
            ["claimed"] = "the Unity property is locked/driven by a Unity component; not written",
            ["unowned"] = "a general rule targets an object not owned by this sync; not written",
            ["inherited"] = "the Figma value is inherited from the master component and matches the prefab source; left untouched",
            ["shadowed"] = "a more specific or higher-priority rule took precedence at this property",
            ["unpaired"] = "a rule matched a Figma node that has no paired Unity object; not written",
            ["non-owned-swap"] = "instance component changed, but the paired Unity object is not owned by this sync",
            ["gen-spec-only"] = "a general key rule attempted a spec-only action; ignored",
            ["missing-fact"] = "the Figma node does not carry a value for the field named by this rule",
            ["shadowed-archetype"] = "a higher-rank component type or custom prefab replaced this generic template layer",
            ["sealed"] = "inside a bound prefab; absorbed by the prefab's own implementation",
        };

        public static string Of(IReadOnlyList<FaultEntry> faults, string command)
        {
            var list = faults?.Where(f => f.kind != "unplaced" || !f.templateOnly).ToList();
            if (list == null || list.Count == 0) return null;
            var groups = list.GroupBy(x => x.kind ?? "?").OrderByDescending(g => g.Count()).ThenBy(g => g.Key);
            var lines = groups.Select(g =>
            {
                var where = g.Select(x => x.source ?? x.target ?? (x.row != null && x.row.Length > 0 ? x.row[0] : null))
                    .Where(x => x != null).Distinct().Take(3).ToList();
                var more = g.Count() > where.Count ? ", ..." : "";
                var meaning = Meaning.TryGetValue(g.Key, out var m) ? " - " + m : "";
                return "  " + g.Key + " x" + g.Count() + meaning + (where.Count > 0 ? " (" + string.Join(", ", where) + more + ")" : "");
            });
            return "Figma Unity Roundtrip " + command + ": " + list.Count + " fault(s)\n" + string.Join("\n", lines);
        }

        public static string SuppressedSummary(IReadOnlyList<SuppressedEntry> suppressed, string command)
        {
            if (suppressed == null || suppressed.Count == 0) return null;
            var groups = suppressed.GroupBy(x => x.kind ?? "?").OrderByDescending(g => g.Count()).ThenBy(g => g.Key);
            var lines = groups.Select(g =>
            {
                var where = g.Select(x => string.IsNullOrEmpty(x.tattr) ? (x.source ?? x.target) : ((x.source ?? x.target) + "->" + x.tattr))
                    .Where(x => !string.IsNullOrEmpty(x)).Distinct().Take(3).ToList();
                var more = g.Count() > where.Count ? ", ..." : "";
                var meaning = Meaning.TryGetValue(g.Key, out var m) ? " - " + m : "";
                return "  " + g.Key + " x" + g.Count() + meaning + (where.Count > 0 ? " (" + string.Join(", ", where) + more + ")" : "");
            });
            return "Figma Unity Roundtrip " + command + ": " + suppressed.Count + " suppressed\n" + string.Join("\n", lines);
        }
    }
}
