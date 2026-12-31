using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using RoundtripCore;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace F2U
{
    sealed class BaselineStore
    {
        readonly ManagedBaseline inner = new ManagedBaseline();

        internal BaselineStore(Map previous)
        {
            var groups = new Dictionary<(string target, string path), (List<string> keys, string component, CoreValue right)>();
            foreach (var kv in previous)
            {
                var key = kv.Key;
                var tuple = key.StartsWith("[", StringComparison.Ordinal) ? Json.Parse(key).Arr() : null;
                var fields = tuple?.Count == 2 ? tuple[1].Arr() : tuple;
                var slot = fields?.Count == 4 ? (fields[2].Str(), fields[3].Str()) : (key, (string)null);
                var component = kv.Value.At("rule").At("component").Str() ?? "";
                var right = Json.ToCore(kv.Value.At("checkpoint").At("right"));
                if (!groups.TryGetValue(slot, out var group))
                    groups[slot] = group = (new List<string>(), component, right);
                group.keys.Add(key);
            }
            foreach (var kv in groups)
                inner.ReconcileBaseline(kv.Key.target, kv.Key.path, kv.Value.keys, kv.Value.component, kv.Value.right, kv.Value.right, satisfied: true);
        }

        internal string Contents
        {
            get
            {
                var map = new Map(inner.History.Count, StringComparer.Ordinal);
                foreach (var kv in inner.History)
                {
                    map[kv.Key] = new Map
                    {
                        ["rule"] = new Map { ["component"] = kv.Value.Component },
                        ["checkpoint"] = new Map { ["right"] = Json.FromCore(kv.Value.Right) }
                    };
                }
                return Json.Write(map);
            }
        }

        internal bool Accept((string target, string path) slot, IEnumerable<string> sources, string component,
            object current, object desired, bool satisfied, bool clear = false, bool protectedOverride = false) =>
            inner.ReconcileBaseline(slot.target, slot.path, sources, component,
                Json.ToCore(current), Json.ToCore(desired), satisfied, clear, protectedOverride).Accepted;
    }

    static class ValueBaseline
    {
        internal static string StatePath => Kernel.ProjectRoot + "/ProjectSettings/F2U.ValueState.json";
        internal static string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

        internal static void CheckMigration(Workspace workspace)
        {
            foreach (var file in new[] { "F2U.ValuePairs.json", "F2U.ValueContext.json" })
            {
                var text = Read(Kernel.ProjectRoot + "/ProjectSettings/" + file);
                if (text == null) continue;
                var data = Json.Parse(text).Obj();
                var key = file == "F2U.ValuePairs.json" ? "rules" : "rates";
                if (data == null || data.ContainsKey(key) && !(data[key] is List<object> { Count: 0 }))
                    throw new InvalidDataException(file + " 包含旧值配置，请由程序迁移后再同步。");
            }
            foreach (var table in workspace.Tables())
                if (workspace.TableAt(table)?.TryGetValue("operators", out var options) == true &&
                    !(options is List<object> { Count: 0 }))
                    throw new InvalidDataException(table + " 包含旧算子，请由程序迁移后再同步。");
        }

        internal static Map History(string text)
        {
            if (text == null) return new Map();
            var map = Json.Parse(text).Obj();
            if (map == null || map.Values.Any(v => v.At("checkpoint").Obj()?.ContainsKey("right") != true))
                throw new InvalidDataException("F2U.ValueState.json 同步基线损坏。");
            return map;
        }

        internal static void Replace(string path, string previous, string next)
        {
            if (Read(path) != previous) throw new InvalidOperationException("配置已变化，请重新核对 " + path);
            if (previous == next) return;
            if (next == null)
            {
                File.Delete(path);
                return;
            }
            for (var attempt = 0; ; attempt++)
            {
                var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(tmp,next);
                    if (Read(path) != previous) throw new InvalidOperationException("写入前配置已变更 " + path);
                    if (previous == null) File.Move(tmp,path);
                    else File.Replace(tmp,path,null);
                    return;
                }
                catch (IOException) when (attempt < 4 && Read(path) == previous)
                {
                    System.Threading.Thread.Yield();
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
        }
    }
}
