using System;
using System.Collections.Generic;
using System.Linq;

namespace F2U
{
    static class DesignBindings
    {
        static string LinkProperty(string field)
        {
            switch (field)
            {
                case "targetGraphic": return "m_TargetGraphic";
                case "selectOnUp":
                case "selectOnDown":
                case "selectOnLeft":
                case "selectOnRight": return "m_Navigation.m_S" + field.Substring(1);
                default: return null;
            }
        }

        internal static IEnumerable<(string owner, string path, string target)> Resolve(IReadOnlyList<DesignLinkNode> nodes)
        {
            if (nodes == null || nodes.Count == 0) yield break;
            var children = nodes.ToLookup(n => (n.parent, n.role));
            DesignLinkNode Walk(DesignLinkNode scope, string path, out bool missing)
            {
                missing = false;
                foreach (var role in path.Split('/'))
                {
                    var parent = scope?.id;
                    if (string.IsNullOrEmpty(parent) || role.Length == 0) return null;
                    var matches = children[(parent, role)];
                    scope = matches.FirstOrDefault();
                    if (scope == null) { missing = true; return null; }
                    if (matches.Skip(1).Any()) return null;
                }
                return scope;
            }

            foreach (var scope in nodes)
            {
                var fields = scope?.uiLinks;
                if (fields == null) continue;
                foreach (var pair in fields)
                {
                    var dot = pair.Key.LastIndexOf('.');
                    var path = LinkProperty(pair.Key.Substring(dot + 1));
                    var value = pair.Value;
                    if (path == null || string.IsNullOrEmpty(value)) continue;
                    var owner = dot < 0 ? scope : Walk(scope, pair.Key.Substring(0, dot), out _);
                    var gid = owner?.unity;
                    if (string.IsNullOrEmpty(gid)) continue;
                    var optional = value.EndsWith("?", StringComparison.Ordinal);
                    var target = Walk(scope, optional ? value.Substring(0, value.Length - 1) : value, out var missing);
                    var dest = target?.unity;
                    if (!string.IsNullOrEmpty(dest)) yield return (gid, path, dest);
                    else if (optional && missing) yield return (gid, path, null);
                }
            }
        }
    }
}
