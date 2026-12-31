using System.Collections.Generic;
using System.Linq;

namespace F2U
{
    static class Gids
    {
        public static ulong Fold(ulong a, ulong b) => (a ^ b) & 0x7fffffffffffffffUL;

        public static ulong FileId(ulong objectId, ulong prefabId) => prefabId != 0 ? Fold(prefabId, objectId) : objectId;

        public static string Asset(string guid, ulong objectId, ulong prefabId) => $"GlobalObjectId_V1-1-{guid}-{FileId(objectId, prefabId)}-0";

        public static string Rebind(string text, System.Func<string, string> address, bool saving)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains("GlobalObjectId")) return text;
            IEnumerable<object> Columns(object table)
            {
                foreach (var row in table.At("pairs").Arr())
                    if (row.Arr().Count == 4) yield return row.Arr()[2];
                if (saving)
                    foreach (var row in table.At("writtenOverrides").Arr())
                        if (row.Arr().Count == 3) yield return row.Arr()[1];
                if (table.At("prefabOverrides").Obj() is not { } structures) yield break;
                foreach (var plan in structures.Values)
                    foreach (var entry in plan.At("added").Arr().Append(plan))
                    {
                        yield return entry.At("unity");
                        foreach (var removal in entry.At("removals").Arr()) yield return removal.At("replacement");
                    }
            }
            return Json.RewriteStrings(text, Columns, address);
        }
    }
}
