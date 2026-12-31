using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using RoundtripCore;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace F2U.InProcess
{
    readonly struct JsonSlice
    {
        public readonly int Start, End;
        public JsonSlice(int start, int end) { Start = start; End = end; }
        public bool Valid => End > Start;
    }

    sealed class DesignPageInfo
    {
        public string Id, Name;
        public bool InternalOnly;
        public List<string> Roots = new List<string>();
    }

    sealed class DesignFrameInfo { public string Id, Name; public double W, H; }
    sealed class SourceNameEntry { public string Key, At, Token, ScopeKind; }

    sealed class DesignEntry
    {
        public string Id = "", Type = "", Name = "", Address, Component, ComponentSet, ComponentId, ComponentKey, OwnKey, WasComponent, WasComponentId, OverrideKey, Role, Characters, FrameId;
        public bool IsStateGroup, HasChildrenKey, ChildrenExpanded, HasVisible, Visible = true, HasSize, HasAbsBounds, Internal, HasProvenance, Swapped;
        public double SizeX, SizeY, AbsX, AbsY, AbsW, AbsH;
        public JsonSlice NodeSlice;
        public int PropStart, PropCount, ChildIndex, Depth;
        public DesignEntry Parent;
        public List<DesignEntry> Children = new List<DesignEntry>();
        public List<SourceNameEntry> Names = new List<SourceNameEntry>();
        public HashSet<string> OverriddenFields, DerivedFields, PropFields;
        Dictionary<string, DesignEntry> scopeByAddr;

        internal DesignEntry FindInScope(string address)
        {
            if (scopeByAddr == null)
            {
                scopeByAddr = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
                void Walk(DesignEntry n)
                {
                    if (!string.IsNullOrEmpty(n.Address) && !scopeByAddr.ContainsKey(n.Address)) scopeByAddr[n.Address] = n;
                    for (var i = 0; i < n.Children.Count; i++) Walk(n.Children[i]);
                }
                Walk(this);
            }
            return address != null && scopeByAddr.TryGetValue(address, out var found) ? found : null;
        }
    }

    sealed class DesignDocument
    {
        internal const string CanonicalSchema = "f2u-design/2";
        internal static int ImportNormalizations => 0;

        public string SourcePath, SourceJson, AssetDir, FileKey, DocumentId, Name, SchemaVersion;
        public bool NoIdentity, Expanded;
        public long StampTicks, FileSize;
        public List<DesignPageInfo> Pages = new List<DesignPageInfo>();
        public List<DesignFrameInfo> Frames = new List<DesignFrameInfo>();
        public List<DesignEntry> All = new List<DesignEntry>();
        public Dictionary<string, DesignEntry> ById = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
        public Dictionary<string, DesignEntry> Authoritative = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
        public Dictionary<string, DesignEntry> InternalMasters = new Dictionary<string, DesignEntry>(StringComparer.Ordinal);
        public Dictionary<string, string> CompKey = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> CompName = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> CompSetName = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> CompSetKey = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> OverrideKey = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> Addressed = new Dictionary<string, string>(StringComparer.Ordinal);
        internal List<(string Key, JsonSlice Slice)> Props = new List<(string, JsonSlice)>(16384);
        readonly Dictionary<string, string> fpCache = new Dictionary<string, string>(StringComparer.Ordinal);

        internal DesignEntry FindMaster(string token, bool preferInternal = false)
        {
            if (string.IsNullOrEmpty(token)) return null;
            return preferInternal
                ? (InternalMasters.TryGetValue(token, out var dep) ? dep : Authoritative.TryGetValue(token, out var auth) ? auth : null)
                : (Authoritative.TryGetValue(token, out var a) ? a : InternalMasters.TryGetValue(token, out var d) ? d : null);
        }

        static readonly Dictionary<string, (string Kind, string Section, string Label)> FieldSpecs =
            new Dictionary<string, (string, string, string)>(StringComparer.Ordinal)
            {
                ["name"] = ("string", "Identity", "Name"), ["soleLabel"] = ("string", "Content", "Characters"),
                ["soleLabelPaints"] = ("paints", "Content", "Text fill"), ["visible"] = ("bool", "Appearance", "Visible"),
                ["opacity"] = ("unit01", "Appearance", "Opacity"), ["blendMode"] = ("any", "Appearance", null),
                ["clipsContent"] = ("bool", "Other", null), ["isMask"] = ("bool", "Other", null),
                ["rotation"] = ("unit", "Other", null), ["uniformScaleFactor"] = ("unit", "Other", null),
                ["transform.m00"] = ("rotation", "Position", "Rotation"), ["transform.m01"] = ("unit", "Position", "Skew Y"),
                ["transform.m02"] = ("px.left", "Position", "X"), ["transform.m10"] = ("unit", "Position", "Skew X"),
                ["transform.m11"] = ("unit", "Position", "Scale Y"), ["transform.m12"] = ("px.top", "Position", "Y"),
                ["size.x"] = ("px.width", "Layout", "W"), ["size.y"] = ("px.height", "Layout", "H"),
                ["fillPaints"] = ("paints", "Fill", "Fill"), ["sprite"] = ("paints", "Other", null),
                ["strokePaints"] = ("any", "Stroke", "Stroke"), ["strokeWeight"] = ("px.width", "Stroke", null),
                ["strokeAlign"] = ("any", "Stroke", null), ["strokeCap"] = ("any", "Other", null),
                ["strokeJoin"] = ("any", "Other", null), ["dashPattern"] = ("any", "Other", null),
                ["effects"] = ("any", "Effect", "Effects"), ["fontSize"] = ("px.font", "Typography", "Size"),
                ["textAutoResize"] = ("autoresize", "Layout", "Resizing"), ["textAlignHorizontal"] = ("align.h", "Typography", "Align H"),
                ["textAlignVertical"] = ("align.v", "Typography", "Align V"), ["fontName"] = ("font.name", "Typography", "Font"),
                ["lineHeight"] = ("any", "Typography", null), ["letterSpacing"] = ("any", "Typography", null),
                ["textCase"] = ("any", "Other", null), ["textDecoration"] = ("any", "Other", null),
                ["paragraphIndent"] = ("px.left", "Other", null), ["paragraphSpacing"] = ("px.top", "Other", null),
                ["maxLines"] = ("unit", "Other", null), ["textTruncation"] = ("any", "Other", null),
                ["componentId"] = ("ref.component", "Identity", "Component"), ["componentPreview"] = ("ref.component", "Fill", "Component Preview"),
                ["textData.characters"] = ("text.figma", "Content", "Characters"), ["textData.characterStyleIDs"] = ("styleids", "Content", "Style IDs"),
                ["textData.styleOverrideTable"] = ("styletable", "Content", "Style Overrides"), ["styledTextSegments"] = ("text.runs", "Content", "Text Runs"),
                ["layoutMode"] = ("any", "Layout", null), ["primaryAxisSizingMode"] = ("any", "Layout", null),
                ["counterAxisSizingMode"] = ("any", "Layout", null), ["primaryAxisAlignItems"] = ("any", "Layout", null),
                ["counterAxisAlignItems"] = ("any", "Layout", null), ["layoutWrap"] = ("any", "Layout", null),
                ["itemSpacing"] = ("px.width", "Layout", null), ["counterAxisSpacing"] = ("px.top", "Layout", null),
                ["paddingLeft"] = ("px.left", "Layout", null), ["paddingRight"] = ("px.left", "Layout", null),
                ["paddingTop"] = ("px.top", "Layout", null), ["paddingBottom"] = ("px.top", "Layout", null),
                ["layoutAlign"] = ("any", "Layout", null), ["layoutGrow"] = ("unit", "Layout", null),
                ["layoutPositioning"] = ("any", "Layout", null), ["constraints"] = ("any", "Other", null),
                ["cornerRadius"] = ("px.width", "Appearance", null), ["rectangleCornerRadii"] = ("any", "Appearance", null),
                ["drawn"] = ("bool", "Other", null),
            };

        static readonly Map DeclarationMap = FieldSpecs.ToDictionary(kv => kv.Key, kv => (object)kv.Value.Kind, StringComparer.Ordinal);
        static readonly Dictionary<string, int> SectionOrder = new Dictionary<string, int>(StringComparer.Ordinal)
        { ["Identity"] = 0, ["Content"] = 1, ["Position"] = 2, ["Layout"] = 3, ["Appearance"] = 4, ["Typography"] = 5, ["Fill"] = 6, ["Stroke"] = 7, ["Effect"] = 8 };
        static readonly HashSet<string> StructuralKeys = new HashSet<string>(StringComparer.Ordinal)
        { "id", "type", "children", "_childrenExpanded", "transform", "size", "textData" };
        static readonly HashSet<string> IgnoredNodeKeys = new HashSet<string>(StringComparer.Ordinal)
        { "fillGeometry", "pluginData", "sharedPluginData", "booleanOperation", "handleMirroring", "strokeWeights" };

        static readonly Dictionary<string, string[]> FieldAliases = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["fillPaints"] = new[] { "fillPaints", "fills" }, ["sprite"] = new[] { "fillPaints", "fills" },
            ["strokePaints"] = new[] { "strokePaints", "strokes" },
            ["textData.characters"] = new[] { "textData.characters", "characters", "textData" },
            ["textData.characterStyleIDs"] = new[] { "textData.characterStyleIDs", "characterStyleIDs", "textData" },
            ["textData.styleOverrideTable"] = new[] { "textData.styleOverrideTable", "styleOverrideTable", "textData" },
            ["styledTextSegments"] = new[] { "styledTextSegments", "characters", "textData" },
            ["size.x"] = new[] { "size.x", "size", "width" }, ["size.y"] = new[] { "size.y", "size", "height" },
            ["fontName"] = new[] { "fontName", "fontFamily", "fontStyle" },
            ["cornerRadius"] = new[] { "cornerRadius", "rectangleCornerRadii" },
            ["drawn"] = new[] { "drawn", "fills", "fillPaints", "strokes", "strokePaints", "effects", "strokeWeight" },
        };

        static readonly string[] StandardCellPaths =
        {
            "name", "visible", "opacity", "clipsContent",
            "transform.m00", "transform.m01", "transform.m02", "transform.m10", "transform.m11", "transform.m12",
            "size.x", "size.y", "layoutMode", "primaryAxisSizingMode", "counterAxisSizingMode",
            "primaryAxisAlignItems", "counterAxisAlignItems", "itemSpacing", "layoutWrap", "counterAxisSpacing",
            "layoutGrow", "layoutAlign", "layoutPositioning", "paddingLeft", "paddingRight", "paddingTop", "paddingBottom",
            "cornerRadius", "rectangleCornerRadii", "fillPaints", "strokePaints", "effects", "sprite"
        };
        static readonly string[] TextCellPaths = { "fontSize", "textAutoResize", "textAlignHorizontal", "textAlignVertical" };
        static readonly string[] TextDataCellPaths = { "textData.characters", "textData.characterStyleIDs", "textData.styleOverrideTable", "styledTextSegments" };
        static readonly Dictionary<string, string> KnownKeys = FieldSpecs.Keys.Concat(StructuralKeys).Concat(new[]
        {
            "transform", "size", "textData", "fontName", "lineHeight", "letterSpacing", "componentProperties",
            "componentPropertyReferences", "componentPropertyDefinitions", "styledTextSegments", "rectangleCornerRadii",
            "constraints", "dashPattern", "borderStrokeWeightsIndependent", "borderTopWeight", "borderRightWeight",
            "borderBottomWeight", "borderLeftWeight", "uiLinks", "role", "characters", "isStateGroup", "overrideKey",
            "componentId", "componentKey", "key", "wasComponent", "wasComponentId", "absoluteBoundingBox", "overrides", "overriddenFields", "name"
        }).Distinct(StringComparer.Ordinal).ToDictionary(k => k, k => k, StringComparer.Ordinal);

        public static Map Declarations() => DeclarationMap;
        static string InternKey(string k) => KnownKeys.TryGetValue(k, out var interned) ? interned : k;
        public static string StripI(string s) => s.Length > 1 && s[0] == 'I' && s[1] != ':' ? s.Substring(1) : s;
        public static bool IsMasterType(string type) => type == "SYMBOL" || type == "COMPONENT";
        public static string RelOf(SourceNameEntry n) =>
            n.Key == n.Token ? "" : n.Token != null && n.Key.StartsWith(n.Token + "/", StringComparison.Ordinal) ? n.Key.Substring(n.Token.Length + 1) : null;

        public static string KindOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return "any";
            if (path.StartsWith("componentProperties.", StringComparison.Ordinal))
                return path.EndsWith(".value", StringComparison.Ordinal) ? "string" : path.EndsWith(".fillPaints", StringComparison.Ordinal) ? "paints" : "any";
            if (FieldSpecs.TryGetValue(path, out var spec)) return spec.Kind;
            if (IsIndexedPrefix(path, "fillPaints.") || IsIndexedPrefix(path, "strokePaints.")) return "paints";
            return IsIndexedPrefix(path, "effects.") ? "effects" : "any";
        }

        static bool IsIndexedPrefix(string path, string prefix) =>
            path.StartsWith(prefix, StringComparison.Ordinal) && path.Length > prefix.Length && path.Skip(prefix.Length).All(char.IsDigit);

        public static (string Section, string Label, int Order) DisplayOf(string path)
        {
            if (path.StartsWith("componentProperties.", StringComparison.Ordinal))
            {
                var rest = path.Substring(20);
                var isVal = rest.EndsWith(".value", StringComparison.Ordinal);
                var isFill = rest.EndsWith(".fillPaints", StringComparison.Ordinal);
                if (isVal || isFill)
                {
                    var name = rest.Substring(0, rest.Length - (isVal ? 6 : 11));
                    var hash = name.IndexOf('#');
                    if (hash > 0) name = name.Substring(0, hash);
                    return ("Content", isVal ? name : name + " fill", SectionOrder["Content"]);
                }
            }
            if (path.StartsWith("fillPaints.", StringComparison.Ordinal)) return ("Fill", "Fill #" + path.Substring(11), SectionOrder["Fill"]);
            if (path.StartsWith("strokePaints.", StringComparison.Ordinal)) return ("Stroke", "Stroke #" + path.Substring(13), SectionOrder["Stroke"]);
            if (path.StartsWith("effects.", StringComparison.Ordinal)) return ("Effect", "Effect #" + path.Substring(8), SectionOrder["Effect"]);
            return FieldSpecs.TryGetValue(path, out var spec)
                ? (spec.Section, spec.Label ?? path, SectionOrder.TryGetValue(spec.Section, out var o) ? o : 99)
                : ("Other", path, 99);
        }

        internal bool TryGetPropSlice(DesignEntry e, string key, out JsonSlice slice)
        {
            if (e != null)
                for (var i = e.PropStart; i < e.PropStart + e.PropCount; i++)
                    if (string.Equals(Props[i].Key, key, StringComparison.Ordinal))
                    { slice = Props[i].Slice; return slice.Valid; }
            slice = default; return false;
        }

        internal static string StrAt(Dictionary<string, object> m, string k) =>
            m != null && m.TryGetValue(k, out var v) && v is string s ? s : null;
        internal static Dictionary<string, object> ObjAt(Dictionary<string, object> m, string k) =>
            m != null && m.TryGetValue(k, out var v) ? v as Dictionary<string, object> : null;
        internal static string PaintImageHash(object raw)
        {
            if (raw is not Dictionary<string, object> pm) return null;
            var h = StrAt(ObjAt(pm, "image"), "hash") ?? StrAt(pm, "imageHash");
            return string.IsNullOrEmpty(h) ? null : h;
        }
        static double NumVal(Dictionary<string, object> m, string k) =>
            m != null && m.TryGetValue(k, out var v) && v is double d ? d : 0d;

        internal string ReadSlotContentId(DesignEntry e) =>
            TryGetPropSlice(e, "componentPropertyReferences", out var sl) && ParseSlice(sl) is Map m ? StrAt(m, "slotContentId") : null;

        internal Dictionary<string, string> ReadCompPropRefs(DesignEntry e) => ReadStringMapProp(e, "componentPropertyReferences");
        internal Dictionary<string, string> ReadUiLinks(DesignEntry e) => ReadStringMapProp(e, "uiLinks");

        Dictionary<string, string> ReadStringMapProp(DesignEntry e, string prop)
        {
            if (!TryGetPropSlice(e, prop, out var sl) || ParseSlice(sl) is not Map m) return null;
            var res = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in m) if (kv.Value is string s && s.Length > 0) res[kv.Key] = s;
            return res.Count > 0 ? res : null;
        }

        internal bool ReadTransform(DesignEntry e, out double m00, out double m01, out double m02, out double m10, out double m11, out double m12)
        {
            double l00 = 1d, l01 = 0d, l02 = 0d, l10 = 0d, l11 = 1d, l12 = 0d;
            if (!TryGetPropSlice(e, "transform", out var sl))
            { m00 = l00; m01 = l01; m02 = l02; m10 = l10; m11 = l11; m12 = l12; return false; }
            var p = sl.Start;
            ReadObject(SourceJson, ref p, (k, vp) =>
            {
                switch (k)
                {
                    case "m00": TryReadNumVal(SourceJson, ref vp, out l00); break;
                    case "m01": TryReadNumVal(SourceJson, ref vp, out l01); break;
                    case "m02": TryReadNumVal(SourceJson, ref vp, out l02); break;
                    case "m10": TryReadNumVal(SourceJson, ref vp, out l10); break;
                    case "m11": TryReadNumVal(SourceJson, ref vp, out l11); break;
                    case "m12": TryReadNumVal(SourceJson, ref vp, out l12); break;
                    default: CanonicalJson.TrySkipValue(SourceJson, ref vp); break;
                }
                return vp;
            });
            m00 = l00; m01 = l01; m02 = l02; m10 = l10; m11 = l11; m12 = l12;
            return true;
        }

        internal string MasterFingerprint(DesignEntry master)
        {
            if (master == null || !master.NodeSlice.Valid) return "";
            var key = master.Component ?? master.Id;
            if (fpCache.TryGetValue(key, out var cached)) return cached;
            var raw = SourceJson.Substring(master.NodeSlice.Start, master.NodeSlice.End - master.NodeSlice.Start);
            using var sha = SHA256.Create();
            return fpCache[key] = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(raw))).Replace("-", "").ToLowerInvariant();
        }

        internal static string ResolveJsonPath(string sourcePath, string workDir)
        {
            var abs = Path.GetFullPath(sourcePath).Replace('\\', '/');
            var info = new FileInfo(abs);
            if (!info.Exists) throw new FileNotFoundException("missing file: " + Path.GetFileName(abs), abs);
            if (!abs.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return abs;
            var dir = ExtractZip(abs, workDir, info);
            var sel = Path.Combine(dir, "selection.design.json");
            return File.Exists(sel) ? sel : Path.Combine(dir, "design.json");
        }

        public static DesignDocument Load(string sourcePath, string workDir)
        {
            var abs = Path.GetFullPath(sourcePath).Replace('\\', '/');
            var info = new FileInfo(abs);
            if (!info.Exists) throw new FileNotFoundException("missing file: " + Path.GetFileName(abs), abs);
            string assetDir, designFile;
            if (abs.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                assetDir = ExtractZip(abs, workDir, info);
                designFile = Path.Combine(assetDir, "selection.design.json");
                if (!File.Exists(designFile)) designFile = Path.Combine(assetDir, "design.json");
                if (!File.Exists(designFile)) throw new InvalidDataException(abs + " has no design.json");
            }
            else { designFile = abs; assetDir = Path.GetDirectoryName(abs)?.Replace('\\', '/'); }

            var doc = ParseStream(abs, assetDir, info.LastWriteTimeUtc.Ticks, info.Length, File.ReadAllText(designFile));
            if (doc.SchemaVersion != CanonicalSchema || !doc.Expanded)
                throw new InvalidOperationException(
                    $"Unsupported design schema in '{abs}': expected schemaVersion='{CanonicalSchema}' and _origin.expanded=true, " +
                    $"got schemaVersion='{doc.SchemaVersion ?? "(missing)"}' and expanded={doc.Expanded}. " +
                    $"Re-export using the updated Figma Plugin or run 'node translator/resolve.mjs --canonical'.");
            VerifyFullyExpanded(doc);
            return doc;
        }

        static void VerifyFullyExpanded(DesignDocument doc)
        {
            List<DesignEntry> remaining = null;
            foreach (var e in doc.All)
            {
                if (e.Type != "INSTANCE" || string.IsNullOrEmpty(e.ComponentId) || e.ChildrenExpanded || e.Children.Count > 0) continue;
                if (!doc.ById.TryGetValue(e.ComponentId, out var master) || master.Children.Count == 0) continue;
                (remaining ??= new List<DesignEntry>()).Add(e);
            }
            if (remaining == null) return;
            var sample = string.Join(", ", remaining.Take(5).Select(e => $"{e.Id} (componentId={e.ComponentId}, internal={e.Internal})"));
            throw new InvalidOperationException($"Design document '{doc.SourcePath}' still has {remaining.Count} unexpanded INSTANCE node(s): {sample}");
        }

        static string HashPath(string s)
        {
            uint hash = 2166136261u;
            foreach (var c in s) { hash ^= c; hash *= 16777619u; }
            return hash.ToString("x8");
        }

        static string ExtractZip(string absZip, string workDir, FileInfo info)
        {
            var folder = Path.Combine(workDir, Path.GetFileNameWithoutExtension(absZip) + "-" + HashPath(absZip), "doc");
            var stampFile = Path.Combine(Path.GetDirectoryName(folder), "doc.stamp");
            var stamp = $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
            if (File.Exists(Path.Combine(folder, "design.json")) && File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp)
                return folder.Replace('\\', '/');
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            using (var zip = ZipFile.OpenRead(absZip))
            {
                var fullRoot = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var dest = Path.GetFullPath(Path.Combine(folder, entry.FullName));
                    if (!dest.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("zip entry escapes folder: " + entry.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    entry.ExtractToFile(dest, overwrite: true);
                }
            }
            File.WriteAllText(stampFile, stamp);
            return folder.Replace('\\', '/');
        }

        static bool TryReadStringVal(string s, ref int i, out string val)
        {
            CanonicalJson.SkipWs(s, ref i);
            if (i < s.Length && s[i] == '"') return CanonicalJson.TryReadString(s, ref i, out val);
            val = null; CanonicalJson.TrySkipValue(s, ref i); return false;
        }

        static bool TryReadBoolVal(string s, ref int i, out bool val)
        {
            CanonicalJson.SkipWs(s, ref i);
            if (CanonicalJson.TryLiteral(s, ref i, "true")) { val = true; return true; }
            if (CanonicalJson.TryLiteral(s, ref i, "false")) { val = false; return true; }
            val = false; CanonicalJson.TrySkipValue(s, ref i); return false;
        }

        static bool TryReadNumVal(string s, ref int i, out double val)
        {
            CanonicalJson.SkipWs(s, ref i);
            if (CanonicalJson.TryReadNumber(s, ref i, out val)) return true;
            val = 0; CanonicalJson.TrySkipValue(s, ref i); return false;
        }

        static JsonSlice ReadSlice(string s, ref int i)
        {
            CanonicalJson.SkipWs(s, ref i);
            var start = i;
            if (!CanonicalJson.TrySkipValue(s, ref i)) throw new FormatException("design json: invalid value at " + start);
            return new JsonSlice(start, i);
        }

        static void ReadObject(string s, ref int i, Func<string, int, int> onProperty)
        {
            CanonicalJson.SkipWs(s, ref i);
            if (i >= s.Length || s[i] != '{') { CanonicalJson.TrySkipValue(s, ref i); return; }
            i++; CanonicalJson.SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return; }
            while (i < s.Length)
            {
                CanonicalJson.SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"' || !CanonicalJson.TryReadString(s, ref i, out var key)) throw new FormatException("design json: expected key at " + i);
                CanonicalJson.SkipWs(s, ref i);
                if (i >= s.Length || s[i++] != ':') throw new FormatException("design json: expected ':' at " + i);
                CanonicalJson.SkipWs(s, ref i);
                i = onProperty(key, i);
                CanonicalJson.SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("design json: unterminated object");
                if (s[i] == '}') { i++; return; }
                if (s[i++] != ',') throw new FormatException("design json: expected ',' or '}' at " + i);
            }
        }

        static void ReadArray(string s, ref int i, Func<int, int> onItem)
        {
            CanonicalJson.SkipWs(s, ref i);
            if (i >= s.Length || s[i] != '[') { CanonicalJson.TrySkipValue(s, ref i); return; }
            i++; CanonicalJson.SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return; }
            while (i < s.Length)
            {
                CanonicalJson.SkipWs(s, ref i);
                i = onItem(i);
                CanonicalJson.SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("design json: unterminated array");
                if (s[i] == ']') { i++; return; }
                if (s[i++] != ',') throw new FormatException("design json: expected ',' or ']' at " + i);
            }
        }

        static List<string> ReadStringList(string s, ref int i)
        {
            var list = new List<string>();
            ReadArray(s, ref i, p => { if (TryReadStringVal(s, ref p, out var str) && !string.IsNullOrEmpty(str)) list.Add(str); return p; });
            return list;
        }

        static void MergeFieldsMap(Dictionary<string, string[]> target, string s, ref int i) =>
            ReadObject(s, ref i, (id, vp) =>
            {
                List<string> fields = null;
                ReadObject(s, ref vp, (fk, fvp) => { if (fk == "fields") fields = ReadStringList(s, ref fvp); else CanonicalJson.TrySkipValue(s, ref fvp); return fvp; });
                if (fields != null && fields.Count > 0) target[id] = fields.ToArray();
                return vp;
            });

        static void AddInlineOverride(Dictionary<string, HashSet<string>> target, string id, IEnumerable<string> fields)
        {
            if (string.IsNullOrEmpty(id)) return;
            foreach (var f in fields)
            {
                if (string.IsNullOrEmpty(f)) continue;
                if (!target.TryGetValue(id, out var set)) target[id] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(f);
            }
        }

        static DesignEntry ReadNode(string s, ref int i, DesignDocument doc, DesignEntry parent, int depth, bool isInternal,
            List<(string Key, JsonSlice Slice)> propStack, Dictionary<string, HashSet<string>> inlineOvs)
        {
            CanonicalJson.SkipWs(s, ref i);
            var nodeStart = i;
            var e = new DesignEntry { Parent = parent, Depth = depth, Internal = isInternal };
            var mark = propStack.Count;
            ReadObject(s, ref i, (k, vp) =>
            {
                switch (k)
                {
                    case "id": if (TryReadStringVal(s, ref vp, out var id)) e.Id = id ?? ""; break;
                    case "type": if (TryReadStringVal(s, ref vp, out var t)) e.Type = t ?? ""; break;
                    case "name": if (TryReadStringVal(s, ref vp, out var nm)) e.Name = nm ?? ""; break;
                    case "role": if (TryReadStringVal(s, ref vp, out var rl)) e.Role = rl; break;
                    case "componentId": if (TryReadStringVal(s, ref vp, out var cid)) e.ComponentId = cid; break;
                    case "componentKey": if (TryReadStringVal(s, ref vp, out var ck)) e.ComponentKey = ck; break;
                    case "key": if (TryReadStringVal(s, ref vp, out var ok)) e.OwnKey = ok; break;
                    case "wasComponentId": if (TryReadStringVal(s, ref vp, out var wcid)) e.WasComponentId = wcid; break;
                    case "wasComponent": if (TryReadStringVal(s, ref vp, out var wc)) e.WasComponent = wc; break;
                    case "isStateGroup": if (TryReadBoolVal(s, ref vp, out var sg)) e.IsStateGroup = sg; break;
                    case "overrideKey":
                        CanonicalJson.SkipWs(s, ref vp);
                        if (vp < s.Length && s[vp] == '{')
                        {
                            var sl = ReadSlice(s, ref vp);
                            if (Json.ParseSlice(s, sl.Start, sl.End) is Map g &&
                                g.TryGetValue("sessionID", out var so) && so is double sid && sid != 0xffffffffd &&
                                g.TryGetValue("localID", out var lo) && lo is double lid)
                                e.OverrideKey = $"{(long)sid}:{(long)lid}";
                        }
                        else if (TryReadStringVal(s, ref vp, out var ovk)) e.OverrideKey = ovk;
                        break;
                    case "visible": if (TryReadBoolVal(s, ref vp, out var vis)) { e.HasVisible = true; e.Visible = vis; } break;
                    case "characters": if (TryReadStringVal(s, ref vp, out var ch)) e.Characters = ch; break;
                    case "size":
                        ReadObject(s, ref vp, (sk, svp) =>
                        {
                            if (sk == "x" && TryReadNumVal(s, ref svp, out var sx)) { e.HasSize = true; e.SizeX = sx; }
                            else if (sk == "y" && TryReadNumVal(s, ref svp, out var sy)) { e.HasSize = true; e.SizeY = sy; }
                            else CanonicalJson.TrySkipValue(s, ref svp);
                            return svp;
                        });
                        break;
                    case "absoluteBoundingBox":
                        ReadObject(s, ref vp, (bk, bvp) =>
                        {
                            if (bk == "x" && TryReadNumVal(s, ref bvp, out var ax)) { e.HasAbsBounds = true; e.AbsX = ax; }
                            else if (bk == "y" && TryReadNumVal(s, ref bvp, out var ay)) { e.HasAbsBounds = true; e.AbsY = ay; }
                            else if (bk == "width" && TryReadNumVal(s, ref bvp, out var aw)) { e.HasAbsBounds = true; e.AbsW = aw; }
                            else if (bk == "height" && TryReadNumVal(s, ref bvp, out var ah)) { e.HasAbsBounds = true; e.AbsH = ah; }
                            else CanonicalJson.TrySkipValue(s, ref bvp);
                            return bvp;
                        });
                        break;
                    case "textData":
                    {
                        var sl = ReadSlice(s, ref vp);
                        propStack.Add(("textData", sl));
                        if (e.Characters == null && sl.Valid)
                        {
                            var tp = sl.Start;
                            ReadObject(s, ref tp, (tk, tvp) => { if (tk == "characters" && TryReadStringVal(s, ref tvp, out var tch)) e.Characters = tch; else CanonicalJson.TrySkipValue(s, ref tvp); return tvp; });
                        }
                        break;
                    }
                    case "overrides":
                        ReadArray(s, ref vp, itemPos =>
                        {
                            string ovId = null; List<string> ovFields = null;
                            ReadObject(s, ref itemPos, (ok2, ovp) => { if (ok2 == "id") TryReadStringVal(s, ref ovp, out ovId); else if (ok2 == "overriddenFields") ovFields = ReadStringList(s, ref ovp); else CanonicalJson.TrySkipValue(s, ref ovp); return ovp; });
                            if (ovId != null && ovFields != null) AddInlineOverride(inlineOvs, ovId, ovFields);
                            return itemPos;
                        });
                        break;
                    case "overriddenFields":
                        var selfFields = ReadStringList(s, ref vp);
                        if (selfFields.Count > 0) AddInlineOverride(inlineOvs, e.Id, selfFields);
                        break;
                    case "children":
                        e.HasChildrenKey = true;
                        if (vp < s.Length && s[vp] == '[')
                            ReadArray(s, ref vp, itemPos => { var c = ReadNode(s, ref itemPos, doc, e, depth + 1, isInternal, propStack, inlineOvs); c.ChildIndex = e.Children.Count; e.Children.Add(c); return itemPos; });
                        else CanonicalJson.TrySkipValue(s, ref vp);
                        break;
                    case "_childrenExpanded": TryReadBoolVal(s, ref vp, out e.ChildrenExpanded); break;
                    default:
                        if (IgnoredNodeKeys.Contains(k)) CanonicalJson.TrySkipValue(s, ref vp);
                        else propStack.Add((InternKey(k), ReadSlice(s, ref vp)));
                        break;
                }
                return vp;
            });

            e.NodeSlice = new JsonSlice(nodeStart, i);
            e.PropStart = doc.Props.Count;
            e.PropCount = propStack.Count - mark;
            for (var j = mark; j < propStack.Count; j++) doc.Props.Add(propStack[j]);
            if (e.PropCount > 0) propStack.RemoveRange(mark, e.PropCount);
            if (e.Type == "COMPONENT_SET" || e.IsStateGroup)
            {
                var setKey = e.ComponentKey ?? e.OwnKey ?? e.Id;
                foreach (var c in e.Children)
                {
                    if (!string.IsNullOrEmpty(e.Name)) doc.CompSetName[c.Id] = e.Name;
                    if (!string.IsNullOrEmpty(setKey)) doc.CompSetKey[c.Id] = setKey;
                }
            }
            if (e.Children.Count > 0 && (parent == null || (parent.Type == "SECTION" && e.Type == "FRAME"))) AssignFrameId(e, e.Id);
            return e;
        }

        static void AssignFrameId(DesignEntry e, string frameId)
        { e.FrameId = frameId; for (var i = 0; i < e.Children.Count; i++) AssignFrameId(e.Children[i], frameId); }

        static DesignDocument ParseStream(string abs, string assetDir, long stamp, long size, string text)
        {
            var i = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
            var doc = new DesignDocument { SourcePath = abs, SourceJson = text, AssetDir = assetDir, StampTicks = stamp, FileSize = size };
            string docId = null, originFileKey = null, topName = null, rootName = null;
            var hasProv = false;
            var ovByAddr = new Dictionary<string, string[]>(StringComparer.Ordinal);
            var derivedOf = new Dictionary<string, string[]>(StringComparer.Ordinal);
            var cpaMap = new Dictionary<string, string[]>(StringComparer.Ordinal);
            var swapMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var inlineOvs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var compSetNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var compSetIds = new Dictionary<string, string>(StringComparer.Ordinal);
            var propStack = new List<(string, JsonSlice)>(64);
            var roots = new List<DesignEntry>();

            ReadObject(text, ref i, (k, vp) =>
            {
                switch (k)
                {
                    case "schemaVersion": TryReadStringVal(text, ref vp, out doc.SchemaVersion); break;
                    case "documentId": TryReadStringVal(text, ref vp, out docId); break;
                    case "name": TryReadStringVal(text, ref vp, out topName); break;
                    case "_origin":
                        ReadObject(text, ref vp, (ok, ovp) =>
                        {
                            if (ok == "fileKey") TryReadStringVal(text, ref ovp, out originFileKey);
                            else if (ok == "expanded") TryReadBoolVal(text, ref ovp, out doc.Expanded);
                            else CanonicalJson.TrySkipValue(text, ref ovp);
                            return ovp;
                        });
                        break;
                    case "componentSets":
                    {
                        var sl = ReadSlice(text, ref vp);
                        if (sl.Valid && Json.ParseSlice(text, sl.Start, sl.End) is Map map)
                            foreach (var kv in map) if (StrAt(kv.Value as Map, "name") is string nm) compSetNames[kv.Key] = nm;
                        break;
                    }
                    case "components":
                    {
                        var sl = ReadSlice(text, ref vp);
                        if (sl.Valid && Json.ParseSlice(text, sl.Start, sl.End) is Map map)
                            foreach (var kv in map)
                            {
                                var cm = kv.Value as Map;
                                if (StrAt(cm, "key") is string ck && !doc.CompKey.ContainsKey(kv.Key)) doc.CompKey[kv.Key] = ck;
                                if (StrAt(cm, "name") is string cn && !doc.CompName.ContainsKey(kv.Key)) doc.CompName[kv.Key] = cn;
                                if (StrAt(cm, "componentSetId") is string cs) compSetIds[kv.Key] = cs;
                            }
                        break;
                    }
                    case "_resolve":
                        ReadObject(text, ref vp, (rk, rvp) =>
                        {
                            if (rk == "provenance")
                            {
                                hasProv = true;
                                ReadObject(text, ref rvp, (pk, pvp) =>
                                {
                                    if (pk == "ovByAddr") MergeFieldsMap(ovByAddr, text, ref pvp);
                                    else if (pk == "derivedOf") MergeFieldsMap(derivedOf, text, ref pvp);
                                    else if (pk == "componentPropAssignments") MergeFieldsMap(cpaMap, text, ref pvp);
                                    else if (pk == "swappedTo")
                                    {
                                        var sl = ReadSlice(text, ref pvp);
                                        if (sl.Valid && Json.ParseSlice(text, sl.Start, sl.End) is Map sm)
                                            foreach (var kv in sm) swapMap[kv.Key] = StrAt(kv.Value as Map, "wasComp");
                                    }
                                    else CanonicalJson.TrySkipValue(text, ref pvp);
                                    return pvp;
                                });
                            }
                            else CanonicalJson.TrySkipValue(text, ref rvp);
                            return rvp;
                        });
                        break;
                    case "document":
                        ReadObject(text, ref vp, (dk, dvp) =>
                        {
                            if (dk == "name") TryReadStringVal(text, ref dvp, out rootName);
                            else if (dk == "children")
                                ReadArray(text, ref dvp, pgPos =>
                                {
                                    var pageInfo = new DesignPageInfo();
                                    var pageEntries = new List<DesignEntry>();
                                    ReadObject(text, ref pgPos, (pk, pvp) =>
                                    {
                                        if (pk == "id" && TryReadStringVal(text, ref pvp, out var pid)) pageInfo.Id = pid;
                                        else if (pk == "name" && TryReadStringVal(text, ref pvp, out var pn)) pageInfo.Name = pn;
                                        else if (pk == "internalOnly" && TryReadBoolVal(text, ref pvp, out var io)) pageInfo.InternalOnly = io;
                                        else if (pk == "children")
                                        {
                                            var isIntPage = pageInfo.InternalOnly || pageInfo.Id == "0:dependencies";
                                            ReadArray(text, ref pvp, rPos =>
                                            {
                                                var child = ReadNode(text, ref rPos, doc, null, 0, isIntPage, propStack, inlineOvs);
                                                pageEntries.Add(child);
                                                if (!string.IsNullOrEmpty(child.Id)) pageInfo.Roots.Add(child.Id);
                                                return rPos;
                                            });
                                        }
                                        else CanonicalJson.TrySkipValue(text, ref pvp);
                                        return pvp;
                                    });
                                    var isInt = pageInfo.InternalOnly || pageInfo.Id == "0:dependencies";
                                    pageInfo.InternalOnly = isInt;
                                    if (isInt) foreach (var pe in pageEntries) MarkInternal(pe);
                                    doc.Pages.Add(pageInfo);
                                    foreach (var pe in pageEntries)
                                    {
                                        roots.Add(pe);
                                        if (!isInt) doc.Frames.Add(new DesignFrameInfo { Id = pe.Id, Name = pe.Name, W = pe.SizeX, H = pe.SizeY });
                                    }
                                    return pgPos;
                                });
                            else CanonicalJson.TrySkipValue(text, ref dvp);
                            return dvp;
                        });
                        break;
                    default: CanonicalJson.TrySkipValue(text, ref vp); break;
                }
                return vp;
            });

            if (roots.Count == 0 && doc.Pages.Count == 0) throw new InvalidDataException("design JSON missing document");
            doc.DocumentId = docId ?? originFileKey ?? Path.GetFileNameWithoutExtension(abs);
            doc.Name = rootName ?? topName ?? Path.GetFileNameWithoutExtension(abs);
            doc.FileKey = !string.IsNullOrEmpty(originFileKey) ? originFileKey : doc.DocumentId;
            doc.NoIdentity = string.IsNullOrEmpty(originFileKey);
            foreach (var kv in compSetIds)
            {
                if (compSetNames.TryGetValue(kv.Value, out var sn) && !doc.CompSetName.ContainsKey(kv.Key)) doc.CompSetName[kv.Key] = sn;
                if (!doc.CompSetKey.ContainsKey(kv.Key)) doc.CompSetKey[kv.Key] = kv.Value;
            }
            foreach (var root in roots) IndexEntryMeta(doc, root);
            var scopeBuf = new List<(string Token, string Addr, DesignEntry Node)>();
            foreach (var root in roots) FinalizeEntry(doc, root, scopeBuf, hasProv, ovByAddr, derivedOf, cpaMap, swapMap, inlineOvs);
            return doc;
        }

        static void MarkInternal(DesignEntry e)
        { e.Internal = true; for (var i = 0; i < e.Children.Count; i++) MarkInternal(e.Children[i]); }

        static void IndexEntryMeta(DesignDocument doc, DesignEntry e)
        {
            if (!string.IsNullOrEmpty(e.Id))
            {
                if (!string.IsNullOrEmpty(e.OverrideKey) || !doc.OverrideKey.ContainsKey(e.Id)) doc.OverrideKey[e.Id] = e.OverrideKey ?? e.Id;
                if (!string.IsNullOrEmpty(e.ComponentKey)) doc.CompKey[e.Id] = e.ComponentKey;
                else if (IsMasterType(e.Type) && !string.IsNullOrEmpty(e.OwnKey)) doc.CompKey[e.Id] = e.OwnKey;
                if (IsMasterType(e.Type) && !string.IsNullOrEmpty(e.Name)) doc.CompName[e.Id] = e.Name;
            }
            for (var i = 0; i < e.Children.Count; i++) IndexEntryMeta(doc, e.Children[i]);
        }

        static void FinalizeEntry(DesignDocument doc, DesignEntry e, List<(string Token, string Addr, DesignEntry Node)> outer,
            bool hasProv, Dictionary<string, string[]> ovByAddr, Dictionary<string, string[]> derivedOf,
            Dictionary<string, string[]> cpaMap, Dictionary<string, string> swapMap, Dictionary<string, HashSet<string>> inlineOvs)
        {
            e.Address = doc.AddressOf(e.Id);
            if (e.FrameId == null) e.FrameId = e.Parent == null ? e.Id : e.Parent.FrameId;
            if (IsMasterType(e.Type) || e.Type == "INSTANCE")
            {
                var refId = e.Type == "INSTANCE" ? e.ComponentId : e.Id;
                e.Component = doc.ResolveToken(refId);
                if (e.Component != null && refId != null && doc.CompSetKey.TryGetValue(refId, out var sk)) e.ComponentSet = sk;
            }
            ovByAddr.TryGetValue(e.Id, out var ovFields);
            derivedOf.TryGetValue(e.Id, out var derFields);
            cpaMap.TryGetValue(e.Id, out var cpaFields);
            inlineOvs.TryGetValue(e.Id, out var inlineSet);
            e.HasProvenance = hasProv || inlineSet != null;
            if (ovFields != null || inlineSet != null) e.OverriddenFields = CollectStrSet(ovFields, inlineSet);
            if (derFields != null) e.DerivedFields = CollectStrSet(derFields);
            if (cpaFields != null) e.PropFields = CollectStrSet(cpaFields);
            if (swapMap.TryGetValue(e.Id, out var swapWas)) { e.Swapped = true; if (swapWas != null) e.WasComponent = doc.ResolveToken(swapWas); }
            if (e.WasComponent == null && e.WasComponentId != null) e.WasComponent = doc.ResolveToken(e.WasComponentId);

            var pushed = false;
            if ((IsMasterType(e.Type) || e.Type == "INSTANCE") && e.Component != null) { outer.Add((e.Component, e.Address, e)); pushed = true; }
            if (outer.Count == 0) e.Names.Add(new SourceNameEntry { Key = e.Address, At = "only" });
            else
            {
                e.Names.Add(new SourceNameEntry { Key = e.Address, At = "own" });
                for (var i = outer.Count - 1; i >= 0; i--)
                {
                    var sc = outer[i];
                    var rel = RelKey(e.Address, sc.Addr);
                    e.Names.Add(new SourceNameEntry { Key = rel.Length == 0 ? sc.Token : sc.Token + "/" + rel, At = "component", Token = sc.Token, ScopeKind = sc.Node.ComponentSet != null ? "variant" : "component" });
                    if (sc.Node.ComponentSet != null)
                        e.Names.Add(new SourceNameEntry { Key = rel.Length == 0 ? sc.Node.ComponentSet : sc.Node.ComponentSet + "/" + rel, At = "component", Token = sc.Node.ComponentSet, ScopeKind = "set" });
                }
            }
            e.Names.Add(new SourceNameEntry { Key = e.Type, At = "type" });
            doc.All.Add(e);
            if (!string.IsNullOrEmpty(e.Id)) doc.ById[e.Id] = e;
            if (IsMasterType(e.Type) && e.Component != null)
            {
                var table = e.Internal ? doc.InternalMasters : doc.Authoritative;
                if (!table.ContainsKey(e.Component)) table[e.Component] = e;
            }
            for (var i = 0; i < e.Children.Count; i++) FinalizeEntry(doc, e.Children[i], outer, hasProv, ovByAddr, derivedOf, cpaMap, swapMap, inlineOvs);
            if (pushed) outer.RemoveAt(outer.Count - 1);
        }

        static HashSet<string> CollectStrSet(params IEnumerable<string>[] lists)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var l in lists) if (l != null) foreach (var s in l) if (!string.IsNullOrEmpty(s)) set.Add(s);
            return set;
        }

        public string AddressOf(string id)
        {
            if (Addressed.TryGetValue(id, out var cached)) return cached;
            var parts = id.Split(';');
            for (var i = 0; i < parts.Length; i++) { var s = StripI(parts[i]); parts[i] = OverrideKey.TryGetValue(s, out var ok) ? ok : s; }
            return Addressed[id] = (FileKey ?? "") + ";" + string.Join(";", parts);
        }

        string ResolveToken(string id) => string.IsNullOrEmpty(id) ? null : CompKey.TryGetValue(id, out var k) ? k : $"~{DocumentId}/{id}";

        static string RelKey(string address, string instAddress)
        {
            if (address == instAddress) return "";
            var local = address.Split(';').Skip(1).Select(StripI).ToArray();
            var head = instAddress.Split(';').Skip(1).Select(StripI).ToArray();
            return local.Length > head.Length && head.Select((h, i) => h == local[i]).All(b => b)
                ? string.Join(";", local.Skip(head.Length)) : string.Join(";", local);
        }

        public string ComponentLabelOf(DesignEntry e)
        {
            if (string.IsNullOrEmpty(e?.ComponentId)) return null;
            CompSetName.TryGetValue(e.ComponentId, out var set);
            CompName.TryGetValue(e.ComponentId, out var raw);
            var clean = raw != null && raw.StartsWith("name=", StringComparison.Ordinal) ? raw.Substring(5) : raw;
            return !string.IsNullOrEmpty(set) && !string.IsNullOrEmpty(clean) && clean != set ? $"{set} ({clean})" : !string.IsNullOrEmpty(clean) ? clean : set;
        }

        public object ParseSlice(JsonSlice slice) => slice.Valid ? Json.ParseSlice(SourceJson, slice.Start, slice.End) : null;

        public List<string> SourceAssetKeys(DesignEntry e)
        {
            List<string> list = null;
            if (e.Type == "TEXT" && TryGetPropSlice(e, "fontName", out var fnSl) && ParseSlice(fnSl) is Map font && StrAt(font, "family") is string fam && !string.IsNullOrEmpty(fam))
                (list ??= new List<string>(2)).Add($"font:{fam}/{StrAt(font, "style") ?? ""}");
            foreach (var pk in new[] { "fillPaints", "strokePaints" })
            {
                if (!TryGetPropSlice(e, pk, out var slice) || SourceJson.IndexOf("\"IMAGE\"", slice.Start, slice.End - slice.Start, StringComparison.Ordinal) < 0) continue;
                if (ParseSlice(slice) is List<object> arr)
                    foreach (var p in arr)
                        if (PaintImageHash(p) is string h)
                        { var key = "image:" + h; list ??= new List<string>(2); if (!list.Contains(key)) list.Add(key); }
            }
            if (list == null) return new List<string>(0);
            if (list.Count > 1) list.Sort(StringComparer.Ordinal);
            return list;
        }

        public static bool FieldMatches(HashSet<string> fields, string path)
        {
            if (fields == null || fields.Count == 0) return false;
            if (fields.Contains(path)) return true;
            if (path.StartsWith("fillPaints.", StringComparison.Ordinal)) return fields.Contains("fillPaints") || fields.Contains("fills");
            if (path.StartsWith("strokePaints.", StringComparison.Ordinal)) return fields.Contains("strokePaints") || fields.Contains("strokes");
            if (path.StartsWith("effects.", StringComparison.Ordinal)) return fields.Contains("effects");
            if (path.StartsWith("transform.", StringComparison.Ordinal)) return fields.Contains("transform") || fields.Contains("relativeTransform") || fields.Contains("x") || fields.Contains("y") || fields.Contains("rotation");
            if (path.StartsWith("textData.", StringComparison.Ordinal)) return fields.Contains("textData") || fields.Contains(path.Substring(9));
            return FieldAliases.TryGetValue(path, out var aliases) && aliases.Any(fields.Contains);
        }

        public static string OriginOf(DesignDocument doc, DesignEntry e, DesignEntry baseEntry, HashSet<string> reflow, string path, bool synthetic)
        {
            if (baseEntry == null) return synthetic ? "synthetic" : "own";
            var inherited = reflow != null && reflow.Contains(path) ? "derived-layout" : "inherited";
            if (synthetic) return inherited;
            if (e.HasProvenance)
            {
                if (e.Swapped && KindOf(path) == "ref.component") return "swapped";
                if (FieldMatches(e.PropFields, path)) return "component-prop";
                if (FieldMatches(e.OverriddenFields, path)) return "overridden";
                return FieldMatches(e.DerivedFields, path) ? "derived-layout" : inherited;
            }
            if (TryReadField(doc, baseEntry, path, out var bv, out var bSyn) && !bSyn)
            { TryReadField(doc, e, path, out var cv, out _); return Json.SameValue(cv, bv) ? inherited : "overridden"; }
            return "overridden";
        }

        public static bool TryReadField(DesignDocument doc, DesignEntry e, string field, out object value) => TryReadField(doc, e, field, out value, out _);

        public static bool TryReadField(DesignDocument doc, DesignEntry e, string field, out object value, out bool synthetic)
        {
            value = null; synthetic = false;
            if (e == null || string.IsNullOrEmpty(field)) return false;
            switch (field)
            {
                case "address": value = e.Address; return true;
                case "name": value = e.Name; return true;
                case "visible": if (e.HasVisible) { value = e.Visible; return true; } return false;
                case "size.x": if (e.HasSize) { value = e.SizeX; return true; } return false;
                case "size.y": if (e.HasSize) { value = e.SizeY; return true; } return false;
                case "characters": if (e.Characters != null) { value = e.Characters; return true; } return false;
                case "componentId":
                case "componentPreview": if (e.ComponentId != null) { value = e.ComponentId; return true; } return false;
                case "uniformScaleFactor": if (e.Type == "INSTANCE") { value = 1d; return true; } return false;
                case "fillPaints":
                    if (!doc.TryGetPropSlice(e, "fillPaints", out var fps)) return false;
                    value = NormalizePaints(doc.ParseSlice(fps)); return true;
                case "sprite":
                    if (!doc.TryGetPropSlice(e, "fillPaints", out var sps) || doc.ParseSlice(sps) is not List<object> sList) return false;
                    value = NormalizePaints(sList); return true;
                case "strokePaints":
                    if (!doc.TryGetPropSlice(e, "strokePaints", out var stps)) return false;
                    value = NormalizePaints(doc.ParseSlice(stps)); return true;
                case "effects":
                    if (!doc.TryGetPropSlice(e, "effects", out var efs)) return false;
                    value = NormalizeEffects(doc.ParseSlice(efs)); return true;
                case "drawn":
                {
                    var fp = doc.TryGetPropSlice(e, "fillPaints", out var d1) ? doc.ParseSlice(d1) : null;
                    var sp = doc.TryGetPropSlice(e, "strokePaints", out var d2) ? doc.ParseSlice(d2) : null;
                    if (fp is not List<object> && sp is not List<object>) return false;
                    var indep = doc.TryGetPropSlice(e, "borderStrokeWeightsIndependent", out var bs) && doc.ParseSlice(bs) is true;
                    var w = indep
                        ? new[] { "borderTopWeight", "borderRightWeight", "borderBottomWeight", "borderLeftWeight" }.Any(k => doc.TryGetPropSlice(e, k, out var ws) && doc.ParseSlice(ws).Num() > 0)
                        : doc.TryGetPropSlice(e, "strokeWeight", out var sws) && doc.ParseSlice(sws).Num() > 0;
                    var ef = doc.TryGetPropSlice(e, "effects", out var d3) ? doc.ParseSlice(d3) : null;
                    value = ShowsPaints(fp) || ShowsPaints(ef) || (ShowsPaints(sp) && w);
                    return true;
                }
                case "soleLabel":
                case "soleLabelPaints":
                    return TryReadSoleLabel(doc, e, field == "soleLabel", out value, out synthetic);
            }
            if (field.StartsWith("transform.", StringComparison.Ordinal))
            {
                if (!doc.ReadTransform(e, out var m00, out var m01, out var m02, out var m10, out var m11, out var m12)) return false;
                value = field.Substring(10) switch { "m00" => m00, "m01" => m01, "m02" => m02, "m10" => m10, "m11" => m11, "m12" => m12, _ => null };
                return value != null;
            }
            if (field.StartsWith("textData.", StringComparison.Ordinal))
            {
                var sub = field.Substring(9);
                if (sub == "characters" && e.Characters != null) { value = e.Characters; return true; }
                return doc.TryGetPropSlice(e, "textData", out var tds) && doc.ParseSlice(tds) is Map td && td.TryGetValue(sub, out value);
            }
            if (TryReadIndexed(doc, e, field, "fillPaints.", "fillPaints", out value) || TryReadIndexed(doc, e, field, "strokePaints.", "strokePaints", out value)) return true;
            if (field.StartsWith("effects.", StringComparison.Ordinal) && int.TryParse(field.Substring(8), out var ei))
                return doc.TryGetPropSlice(e, "effects", out var efs) && doc.ParseSlice(efs) is List<object> earr && ei >= 0 && ei < earr.Count && (value = NormalizeEffect(earr[ei])) != null;
            if (field.StartsWith("componentProperties.", StringComparison.Ordinal)) return TryReadComponentProp(doc, e, field, out value, out synthetic);
            if (doc.TryGetPropSlice(e, field, out var sl)) { value = doc.ParseSlice(sl); return value != null; }
            return false;
        }

        static bool TryReadIndexed(DesignDocument doc, DesignEntry e, string field, string prefix, string prop, out object value)
        {
            value = null;
            if (!field.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(field.Substring(prefix.Length), out var idx)) return false;
            if (!doc.TryGetPropSlice(e, prop, out var sl) || doc.ParseSlice(sl) is not List<object> arr || idx < 0 || idx >= arr.Count) return false;
            value = new List<object> { NormalizePaint(arr[idx]) }; return true;
        }

        static bool TryReadSoleLabel(DesignDocument doc, DesignEntry e, bool wantText, out object value, out bool synthetic)
        {
            value = null; synthetic = true;
            var props = doc.TryGetPropSlice(e, "componentProperties", out var cp) ? doc.ParseSlice(cp).Obj() : null;
            var textKeys = props == null ? new List<string>() : props.Where(kv => StrAt(kv.Value as Map, "type") == "TEXT").Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (textKeys.Count == 1)
            {
                if (!wantText) return TryReadComponentProp(doc, e, "componentProperties." + textKeys[0] + ".fillPaints", out value, out synthetic);
                if (StrAt(props[textKeys[0]] as Map, "value") is string s) { value = s; return true; }
                return false;
            }
            if (textKeys.Count == 0 && e.Type == "INSTANCE")
            {
                var visible = new List<DesignEntry>();
                void Walk(DesignEntry n, bool shown) { shown &= n.Visible; if (n.Type == "TEXT") { if (shown) visible.Add(n); } else for (var i = 0; i < n.Children.Count; i++) Walk(n.Children[i], shown); }
                for (var i = 0; i < e.Children.Count; i++) Walk(e.Children[i], true);
                if (visible.Count == 1)
                {
                    if (wantText) { if (visible[0].Characters != null) { value = visible[0].Characters; return true; } }
                    else if (doc.TryGetPropSlice(visible[0], "fillPaints", out var fps) && doc.ParseSlice(fps) is List<object> fp && fp.Count > 0)
                    { value = NormalizePaints(fp); return true; }
                }
            }
            return false;
        }

        static bool TryReadComponentProp(DesignDocument doc, DesignEntry e, string field, out object value, out bool synthetic)
        {
            value = null; synthetic = false;
            var rest = field.Substring(20);
            var isVal = rest.EndsWith(".value", StringComparison.Ordinal);
            if (!isVal && !rest.EndsWith(".fillPaints", StringComparison.Ordinal)) return false;
            var key = rest.Substring(0, rest.Length - (isVal ? 6 : 11));
            var prop = doc.TryGetPropSlice(e, "componentProperties", out var cp) ? ObjAt(doc.ParseSlice(cp) as Map, key) : null;
            if (prop == null || StrAt(prop, "type") != "TEXT") return false;
            if (isVal) { if (StrAt(prop, "value") is string s) { value = s; return true; } return false; }
            synthetic = true;
            var matches = new List<DesignEntry>();
            void Walk(DesignEntry n) { if (n.Type == "TEXT" && doc.TryGetPropSlice(n, "componentPropertyReferences", out var rs) && StrAt(doc.ParseSlice(rs) as Map, "characters") == key) matches.Add(n); else for (var i = 0; i < n.Children.Count; i++) Walk(n.Children[i]); }
            for (var i = 0; i < e.Children.Count; i++) Walk(e.Children[i]);
            if (matches.Count == 1 && doc.TryGetPropSlice(matches[0], "fillPaints", out var fps) && doc.ParseSlice(fps) is List<object> fp && fp.Count > 0)
            { value = NormalizePaints(fp); return true; }
            return false;
        }

        static bool ShowsPaints(object raw) => raw is List<object> list && list.Any(p => p is Map pm && (!pm.TryGetValue("visible", out var v) || v is not false));
        static object NormalizePaints(object raw) => raw is List<object> list ? list.Select(NormalizePaint).ToList() : raw;
        static object NormalizePaint(object raw)
        {
            if (raw.Obj() is not Map p) return raw;
            var copy = new Map(p, StringComparer.Ordinal);
            copy.TryAdd("visible", true); copy.TryAdd("opacity", 1d); copy.TryAdd("blendMode", "NORMAL");
            copy.TryAdd("color", new Map { ["r"] = 0d, ["g"] = 0d, ["b"] = 0d, ["a"] = 0d });
            if (!copy.ContainsKey("gradientStops")) copy["gradientStops"] = copy.TryGetValue("stops", out var s) ? s : new List<object>();
            if (!copy.ContainsKey("gradientTransform")) copy["gradientTransform"] = copy.TryGetValue("transform", out var t) ? t : new Map { ["m00"] = 1d, ["m01"] = 0d, ["m02"] = 0d, ["m10"] = 0d, ["m11"] = 1d, ["m12"] = 0d };
            return copy;
        }
        static object NormalizeEffects(object raw) => raw is List<object> list ? list.Select(NormalizeEffect).ToList() : raw;
        static object NormalizeEffect(object raw)
        {
            if (raw.Obj() is not Map e) return raw;
            var copy = new Map(e, StringComparer.Ordinal);
            copy.TryAdd("visible", true); copy.TryAdd("blendMode", "NORMAL");
            copy.TryAdd("color", new Map { ["r"] = 0d, ["g"] = 0d, ["b"] = 0d, ["a"] = 0d });
            copy.TryAdd("offset", new Map { ["x"] = 0d, ["y"] = 0d });
            copy.TryAdd("radius", 0d); copy.TryAdd("spread", 0d); copy.TryAdd("showShadowBehindNode", false);
            return copy;
        }

        public static List<(string Path, object Value, string Kind, bool Synthetic)> CellsOf(DesignDocument doc, DesignEntry e)
        {
            var cells = new List<(string, object, string, bool)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Put(string path, bool syn = false) { if (seen.Add(path) && TryReadField(doc, e, path, out var v, out var s)) cells.Add((path, v, KindOf(path), syn || s)); }
            Put("address");
            if (e.Type == "INSTANCE" && doc.TryGetPropSlice(e, "componentProperties", out var cps) && doc.ParseSlice(cps).Obj() is Map props)
                foreach (var k in props.Where(kv => StrAt(kv.Value as Map, "type") == "TEXT").Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal))
                { Put($"componentProperties.{k}.value"); Put($"componentProperties.{k}.fillPaints", true); }
            if (e.Type == "INSTANCE") { Put("soleLabel", true); Put("soleLabelPaints", true); Put("uniformScaleFactor"); }
            foreach (var k in StandardCellPaths) Put(k);
            if (doc.TryGetPropSlice(e, "fillPaints", out var fps) && doc.ParseSlice(fps) is List<object> fp) for (var i = 0; i < fp.Count; i++) Put($"fillPaints.{i}");
            if (doc.TryGetPropSlice(e, "strokePaints", out var sps) && doc.ParseSlice(sps) is List<object> sp) for (var i = 0; i < sp.Count; i++) Put($"strokePaints.{i}");
            if (doc.TryGetPropSlice(e, "effects", out var efs) && doc.ParseSlice(efs) is List<object> ef) for (var i = 0; i < ef.Count; i++) Put($"effects.{i}");
            foreach (var k in TextCellPaths) Put(k);
            if (e.Type == "TEXT") Put("fontName");
            Put("componentId"); Put("componentPreview");
            if (e.Type == "TEXT" || doc.TryGetPropSlice(e, "textData", out _)) foreach (var k in TextDataCellPaths) Put(k);
            Put("drawn");
            var extras = new List<(string Key, JsonSlice Slice)>();
            for (var i = e.PropStart; i < e.PropStart + e.PropCount; i++)
                if (!StructuralKeys.Contains(doc.Props[i].Key) && !seen.Contains(doc.Props[i].Key)) extras.Add(doc.Props[i]);
            extras.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            foreach (var p in extras) if (seen.Add(p.Key)) cells.Add((p.Key, doc.ParseSlice(p.Slice), KindOf(p.Key), false));
            return cells;
        }

        public static Map CompanionFacts(DesignDocument doc, DesignEntry e)
        {
            var facts = new Map(StringComparer.Ordinal);
            foreach (var c in CellsOf(doc, e)) facts[c.Path] = c.Value;
            if (doc.TryGetPropSlice(e, "layoutWrap", out _) && e.Children.Count > 0)
            {
                var items = new List<object>(e.Children.Count);
                foreach (var c in e.Children)
                {
                    if (!c.Visible) continue;
                    var hasT = doc.ReadTransform(c, out _, out _, out var x, out _, out _, out var y);
                    var pos = doc.TryGetPropSlice(c, "layoutPositioning", out var lps) ? doc.ParseSlice(lps) : null;
                    items.Add(new Map { ["positioning"] = pos, ["width"] = c.HasSize ? (object)c.SizeX : null, ["height"] = c.HasSize ? (object)c.SizeY : null, ["x"] = hasT ? (object)x : null, ["y"] = hasT ? (object)y : null });
                }
                facts["$items"] = items;
            }
            return facts;
        }
    }
}
