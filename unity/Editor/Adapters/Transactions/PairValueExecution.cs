using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using Map = System.Collections.Generic.Dictionary<string, object>;
using Object = UnityEngine.Object;

namespace F2U
{
    sealed class PairValueExecution
    {
        readonly Workspace workspace;
        readonly string prior;
        readonly BaselineStore state;
        internal readonly List<(string gid, SerializedProperty value)> Related = new();
        readonly Dictionary<(Object target, string path), (object expected, bool clear)> checks = new();

        public PairValueExecution(Workspace workspace)
        {
            this.workspace = workspace;
            ValueBaseline.CheckMigration(workspace);
            prior = ValueBaseline.Read(ValueBaseline.StatePath);
            state = new BaselineStore(ValueBaseline.History(prior));
        }

        void EnsureFresh()
        {
            ValueBaseline.CheckMigration(workspace);
            if (prior != ValueBaseline.Read(ValueBaseline.StatePath))
                throw new InvalidOperationException("同步基线已变化，请重新同步。");
        }

        internal sealed class BlockedChange : InvalidOperationException
        {
            public readonly Leaf source;
            public readonly bool independent;

            public BlockedChange(Leaf source, bool independent, string message) : base(message)
            {
                this.source = source;
                this.independent = independent;
            }
        }

        static Exception Problem(Leaf leaf, string reason) =>
            new BlockedChange(leaf, false, $"无法同步 {leaf.Property}，请核对配对规则。\n{reason}\n{leaf.at ?? leaf.Key}\n{leaf.FieldPath}\n{leaf.Unity}");

        static Exception IndependentChange(Leaf leaf, string path) =>
            new BlockedChange(leaf, true, $"Unity has independent changes.\nunauthorized-change {path}\n{leaf.at ?? leaf.Key}\n{leaf.FieldPath}\n{leaf.Unity}");

        static RoundtripNodeContext Context(Object target, string source, Dictionary<string, Map> facts, Dictionary<string, Object> resolved,
            ILookup<string, MemberLink> links)
        {
            return new RoundtripNodeContext(target, facts.TryGetValue(source, out var f) ? f : null, source, () =>
            {
                var members = new List<RoundtripNodeContext>();
                var parent = RoundtripNodeContext.Anchor(target);
                foreach (var link in links[source])
                {
                    if (!resolved.TryGetValue(link.target, out var child) || !child)
                        throw new InvalidOperationException("无法定位配对成员 " + link.source);
                    var anchor = RoundtripNodeContext.Anchor(child);
                    if (!parent || !anchor || anchor == parent || !anchor.IsChildOf(parent)) continue;
                    members.Add(Context(child, link.source, facts, resolved, links));
                }
                return members.AsReadOnly();
            });
        }

        public HashSet<Leaf> Plan(Land.Scratch scratch, List<Leaf> leaves, Dictionary<string, Object> resolved, Func<string, string> kindOf, InProcess.SyncPlanResult plan)
        {
            EnsureFresh();
            var facts = plan.facts;
            var claims = new RoundtripCore.WriteClaims();
            foreach (var slot in plan.suppressed)
                if (slot.kind == "claimed") claims.Reserve(slot.target, slot.tattr);

            var inputs = new List<Leaf>();
            foreach (var op in leaves.Cast<TargetOp>())
            {
                claims.Reserve(op.target, op.property);
                plan.shared.TryGetValue((op.target, op.property), out op.origins);
                inputs.AddRange(op.Inputs());
            }

            var related = new Dictionary<(string gid, string path), (Leaf owner, SerializedProperty value, List<string> keys)>();
            void Stage(Leaf owner, RoundtripWrite write, IReadOnlyDictionary<string, object> nodeFacts)
            {
                if (write?.Target == null || write.ApplyValue == null || string.IsNullOrEmpty(write.PropertyPath))
                    throw Problem(owner, "无效的关联写入");
                var gid = Apply.Gid(write.Target);
                var path = write.PropertyPath;
                var key = Json.Write(new[] { owner.at ?? owner.Key, owner.Unity, gid, path });
                var present = related.TryGetValue((gid, path), out var existing);
                if (string.IsNullOrEmpty(gid) || RoundtripCompanions.IsLocked(write.Target, path, nodeFacts) ||
                    (present ? existing.owner.Unity != owner.Unity || existing.keys.Contains(key) : !claims.TryClaim(gid, path)))
                    throw Problem(owner, "关联字段被占用 " + path);
                var property = scratch.WorkProperty(write.Target, path);
                if (property == null || !property.editable) throw Problem(owner, "关联字段不可写 " + path);
                write.ApplyValue(property);
                if (!present) related.Add((gid, path), (owner, property, new() { key }));
                else if (SerializedProperty.DataEquals(existing.value, property)) existing.keys.Add(key);
                else throw Problem(owner, "关联字段存在不同的转换结果 " + path);
            }

            var managed = new HashSet<Leaf>();
            foreach (var group in inputs.Where(l => !l.declarationOnly && RoundtripCompanions.Declared(l.FieldPath, l.Property))
                .GroupBy(l => (source: l.at ?? l.Key, l.Unity, l.FieldPath)))
            {
                var first = group.First();
                if (!resolved.TryGetValue(first.Unity, out var target) || !target)
                    throw Problem(first, "无法定位实际目标");
                var binding = RoundtripCompanions.Binding(target, first.FieldPath, first.Property);
                if (binding == null) continue;
                managed.UnionWith(group);
                if (binding.WriteGroup == null || group.All(l => l.clear)) continue;
                using var component = new SerializedObject(target);
                var values = binding.WriteGroup(component, facts.TryGetValue(group.Key.source, out var srcFacts) ? srcFacts : null);
                if (group.Any(l => l.clear) || !group.Select(l => l.Property).ToHashSet().SetEquals(binding.Properties) ||
                    !values.Keys.ToHashSet().SetEquals(binding.Properties))
                    throw Problem(first, "布局配对不完整，存在覆盖冲突");
                if (binding.RelatedWrites != null)
                    foreach (var write in binding.RelatedWrites(component, values)) Stage(first, write, null);
                foreach (var leaf in group)
                    leaf.mediated = values[leaf.Property] ?? throw Problem(leaf, "布局缺少必要值");
            }

            void Authorize(Leaf first, Object target, string gid, string path, IEnumerable<string> keys, object expected, bool same, bool clear = false)
            {
                var before = Apply.Read(scratch.ReadProperty(target, path));
                var preserve = PrefabUtility.IsPartOfPrefabInstance(target) &&
                    Apply.IsOverridden(target, path) && !workspace.HasWrittenOverride(gid, path, exact: true);
                if (!state.Accept((gid, path), keys, resolved[first.Unity].GetType().FullName, before, expected, same, clear, preserve))
                    throw IndependentChange(first, path);
                checks[(target, path)] = (expected, clear);
            }

            var factsObj = facts.ToDictionary(kv => kv.Key, kv => (object)kv.Value, StringComparer.Ordinal);
            var placed = Land.Materialize(inputs, kindOf, resolved, scratch, factsObj);
            foreach (var group in inputs.GroupBy(l => (l.Unity, l.Property)))
            {
                var first = group.First();
                var result = (Land.LandedResolution)first.resolution;
                if (group.Skip(1).Any(l => l.resolution is not Land.LandedResolution r || r.driven != result.driven ||
                    r.fault != result.fault || r.clear != result.clear || r.Landed != result.Landed ||
                    r.Landed && !r.driven && !SerializedProperty.DataEquals(r.value, result.value)))
                    throw Problem(first, "同一字段存在不同的转换结果");
                if (!group.Any(managed.Contains)) continue;
                if (result.driven && group.Any(l => l.mediated != null)) throw Problem(first, result.drivenReason ?? "布局字段被接管");
                if (result.driven) continue;
                if (result.Broken || !result.Landed) throw Problem(first, result.detail ?? "组件无法写入该属性");
                Authorize(first, result.target, first.Unity, first.Property,
                    group.Select(l => Json.Write(new object[] { l.at ?? l.Key, l.pair })),
                    result.clear ? null : Apply.Read(result.value), result.matches, result.clear);
            }
            var links = plan.members.ToLookup(m => m.parent);
            foreach (var group in inputs.Where(l => !l.clear && !l.declarationOnly && !string.IsNullOrEmpty(l.at) &&
                         l.resolution is Land.LandedResolution { Landed: true, driven: false }).GroupBy(l => (l.at, l.Unity)))
            {
                var first = group.First();
                var context = Context(resolved[first.Unity], first.at, facts, resolved, links);
                foreach (var write in RoundtripCompanions.CollectDynamicWrites(context))
                {
                    var owner = context.Owner(write.Target);
                    if (owner == null) throw Problem(first, "关联写入超出已配对成员范围");
                    Stage(first, write, owner.NodeFacts);
                }
            }
            Related.Clear();
            foreach (var ((gid, path), (owner, property, keys)) in related)
            {
                var target = resolved[gid] = property.serializedObject.targetObject;
                var same = SerializedProperty.DataEquals(scratch.ReadProperty(target, path), property);
                Authorize(owner, target, gid, path, keys, Apply.Read(property), same);
                if (!same) Related.Add((gid, property));
            }
            return placed;
        }

        internal int Execute(InProcess.SyncPlanResult plan, List<Leaf> leaves, Dictionary<string, Object> resolved,
            Func<string, string> kindOf, List<(string why, Leaf leaf)> dropped, out List<WrittenOverride> add, out List<WrittenOverride> remove)
        {
            using var scratch = new Land.Scratch();
            var placed = Plan(scratch, leaves, resolved, kindOf, plan);
            var byTarget = leaves.Where(placed.Contains).ToLookup(l => ((Land.LandedResolution)l.resolution).target);
            var order = leaves.Where(l => !placed.Contains(l)).Concat(scratch.Objects.SelectMany(t => byTarget[t]));
            var materials = leaves.Where(l => l.Property == "m_sharedMaterial").Select(l => l.Unity).ToHashSet();
            var touched = new List<(Object target, string path, object expected, TargetOp source)>();
            var overrides = new PrefabOverrides();
            using var batch = new Apply.Batch(resolved, workspace.ApplyChanges);
            add = new();
            remove = new();

            void Set(string gid, SerializedProperty value, TargetOp source)
            {
                var path = value.propertyPath;
                var target = resolved[gid];
                var p = batch.Find(gid, path);
                if (source == null && (p == null || !SerializedProperty.DataEquals(p, scratch.ReadProperty(target, path))))
                    throw new InvalidOperationException("关联字段已变化 " + path);
                if (p == null) { dropped.Add(("no writable property", source)); return; }
                workspace.Writes?.Track(target);
                if (path == "m_fontAsset" && !materials.Contains(gid))
                {
                    var material = TmpCompanion.DefaultMaterialChange(p, value, out var replacement);
                    if (material != null)
                    {
                        material.objectReferenceValue = replacement;
                        touched.Add((target, material.propertyPath, Apply.Read(material), null));
                    }
                }
                p.serializedObject.CopyFromSerializedProperty(value);
                overrides.Capture(p);
                touched.Add((target, path, Apply.Read(value), source));
            }

            Object last = null;
            foreach (var op in order.Cast<TargetOp>())
            {
                if (op.resolution is not Land.LandedResolution r || r.typeRule || r.driven) continue;
                if (r.Broken)
                {
                    if (!Land.VisibleFault(op)) continue;
                    var gradient = r.fault == LeafFault.Value && op.Property == "m_fontColor" &&
                        op.value.At("layers").Arr().Any(p => p.At("visible") as bool? != false &&
                            p.At("type").Str()?.StartsWith("GRADIENT_", StringComparison.Ordinal) == true);
                    dropped.Add((gradient ? "A text gradient cannot be written to a single font color" :
                        r.fault + (string.IsNullOrEmpty(r.detail) ? "" : ": " + r.detail), op));
                    continue;
                }
                if (!r.Landed) continue;
                if (r.matches)
                {
                    if (r.clear) remove.AddRange(op.Records());
                    else if (op.kind == "set-mod" && workspace.HasWrittenOverride(op.Unity, op.Property, exact: true))
                        add.AddRange(op.Records());
                    continue;
                }
                if (placed.Contains(op) && r.target != last)
                {
                    if (last) batch.Flush(last);
                    last = r.target;
                }
                if (r.clear)
                {
                    workspace.Writes?.Track(r.target);
                    overrides.Revert(r.target, op.Property);
                    touched.Add((r.target, op.Property, null, op));
                }
                else Set(op.Unity, r.value, op);
            }
            foreach (var (gid, value) in Related) Set(gid, value, null);
            batch.Done();
            overrides.Commit();

            using var snapshot = new Land.Scratch();
            var changed = 0;
            foreach (var (target, path, expected, source) in touched)
            {
                var clear = source?.clear == true;
                if (clear ? Apply.IsOverridden(target, path) : Matches(snapshot, target, path, expected) != true)
                {
                    if (source != null) dropped.Add((clear ? "clear did not take" : "write did not take", source));
                    continue;
                }
                changed++;
                if (source != null) (clear ? remove : add).AddRange(source.Records());
            }
            return changed;
        }

        internal static bool Assign(SerializedProperty p, object value)
        {
            if (p == null || !p.editable) return false;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer when value is double i && i >= int.MinValue && i <= int.MaxValue && i == Math.Truncate(i):
                    p.intValue = (int)i;
                    return true;
                case SerializedPropertyType.Enum when value is double e && e >= 0 && e < p.enumNames.Length && e == Math.Truncate(e):
                    p.enumValueIndex = (int)e;
                    return true;
                case SerializedPropertyType.Boolean when value is bool b: p.boolValue = b; return true;
                case SerializedPropertyType.String when value is string s: p.stringValue = s; return p.stringValue == s;
                case SerializedPropertyType.Float when value is double n:
                    p.doubleValue = n;
                    return p.doubleValue == n;
                case SerializedPropertyType.Enum when value is string name:
                    var index = Array.IndexOf(p.enumNames, name);
                    if (index < 0) return false;
                    p.enumValueIndex = index;
                    return p.enumValueIndex == index;
                default: return false;
            }
        }

        internal static bool? Matches(Land.Scratch snapshot, Object target, string path, object expected)
        {
            var property = snapshot.ReadProperty(target, path);
            return property == null ? null : Json.SameValue(Apply.Read(property), expected);
        }

        internal void Verify()
        {
            if (checks.Count == 0) return;
            EnsureFresh();
            using var snapshot = new Land.Scratch();
            foreach (var ((target, path), (expected, clear)) in checks)
                if (!target || (clear ? Apply.IsOverridden(target, path) : Matches(snapshot, target, path, expected) != true))
                    throw new InvalidOperationException("值配对读回不一致，未更新基线。\n" + path);
        }

        internal void Commit()
        {
            if (checks.Count == 0) return;
            Verify();
            var next = state.Contents;
            if (next == prior) return;
            workspace.Writes?.Track(ValueBaseline.StatePath, "Figma Unity Roundtrip Sync");
            ValueBaseline.Replace(ValueBaseline.StatePath, prior, next);
        }
    }
}
