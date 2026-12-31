using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace F2U
{
    static class Program
    {
        static int failures;

        static void Check(bool ok, string what)
        {
            if (ok) return;
            failures++;
            Console.Error.WriteLine("FAIL " + what);
        }

        static void CheckManagedState()
        {
            var claims = new RoundtripCore.WriteClaims();
            claims.Reserve("A", "layout.x");
            Check(!claims.TryClaim("A", "layout") && !claims.TryClaim("A", "layout.x.y"), "exclusive subtree");
            Check(claims.TryClaim("A", "layout.xy") && claims.TryClaim("B", "layout.x"), "separate slots");
            var state = new RoundtripCore.ManagedBaseline();
            var v1 = RoundtripCore.CoreValue.FromNumber(1d);
            var v2 = RoundtripCore.CoreValue.FromNumber(2d);
            var v3 = RoundtripCore.CoreValue.FromNumber(3d);
            var v4 = RoundtripCore.CoreValue.FromNumber(4d);
            Check(!state.ReconcileBaseline("p", null, new[] { "p" }, "C", v1, v2, false, protectedOverride: true).Accepted, "preserve inherited overrides");
            Check(state.ReconcileBaseline("p", null, new[] { "p" }, "C", v1, v2, false).Accepted && state.History.Count == 1, "stage a local write");
            Check(!state.ReconcileBaseline("p", null, new[] { "p" }, "C", v3, v4, false).Accepted && state.History.Count == 1, "reject independent changes");
            Check(state.ReconcileBaseline("p", null, new[] { "p" }, "C", v3, v3, true).Accepted, "converged edits are safe");
            Check(state.ReconcileBaseline("p", null, new[] { "p" }, "C", v3, RoundtripCore.CoreValue.Null, false, clear: true).Accepted && state.History.Count == 0, "release ownership");
            var rows = new[] { new RoundtripCore.OverrideRecord("a|b", "c", "d"), new RoundtripCore.OverrideRecord("a", "b|c", "d") };
            var empty = Array.Empty<RoundtripCore.OverrideRecord>();
            var left = RoundtripCore.ManagedBaseline.UpdateOverrides(rows, empty, empty, new HashSet<string> { "c" });
            Check(left.Count == 1 && left[0].Source == "a" && left[0].Target == "b|c", "invalidate only the addressed target");
        }

        static int Main(string[] args)
        {
            MirrorLaws.Run(Check);
            PureFixLaws.Run(Check);
            WireModelLaws.Run(Check);
            CheckManagedState();
            CheckRuleTables();
            CheckCompanions();
            string firstLeaves = null;
            foreach (var file in args)
            {
                var finalLeaves = Replay(file);
                if (firstLeaves == null) firstLeaves = finalLeaves;
                else Check(finalLeaves == firstLeaves, $"{file}: final leaves differ from {args[0]}: {finalLeaves} vs {firstLeaves}");
            }
            Console.WriteLine($"F2UCheck: {args.Length} transcript(s), {failures} failures");
            return failures == 0 ? 0 : 1;
        }

        static void CheckCompanions()
        {
            var text = new Dictionary<string, object> { ["m_fontSize"] = 27d, ["m_fontSizeBase"] = 34d };
            Check(TextRules.ReadSize(text).Num() == 27, "fixed text reads actual size");
            text["m_enableAutoSizing"] = 1d;
            Check(TextRules.ReadSize(text).Num() == 34, "auto-sized text preserves its authored size");
            var item = new Dictionary<string, object> { ["x"] = 336d, ["y"] = 0d, ["width"] = 302d, ["height"] = 302d };
            var grid = new Dictionary<string, object>
            {
                ["layoutMode"] = "HORIZONTAL", ["layoutWrap"] = "WRAP", ["itemSpacing"] = 30d, ["counterAxisSpacing"] = 24d,
                ["size.x"] = 642d, ["paddingLeft"] = 4d, ["paddingRight"] = 4d, ["paddingTop"] = 0d, ["paddingBottom"] = 0d,
                ["$items"] = new List<object> { new Dictionary<string, object>(item) { ["x"] = 4d }, item }
            };
            var snapshot = Json.Write(grid);
            var loop = LayoutRules.WriteGrid(grid, true, 0, 0);
            var standard = LayoutRules.WriteGrid(grid, false, 0, 0, 0, 7);
            Check(loop["mFixedRowOrColumnCount"].Num() == 2 && loop["mItemPadding.y"].Num() == 24, "virtual grid derives columns");
            Check(standard["m_ConstraintCount"].Num() == 7 && standard["m_Spacing.x"].Num() == 30, "flexible grid retains latent count");
            Check(snapshot == Json.Write(grid), "calculating layout preserves all evidence");
            item["x"] = 337d;
            try { LayoutRules.WriteGrid(grid, true, 0, 0); Check(false, "irregular grid must fail"); }
            catch (InvalidOperationException e) { Check(e.Message.Contains("不规则网格"), "reject inconsistent cell origins"); }
        }

        static void CheckRuleTables()
        {
            var row = new List<object> { "panel", "name", "asset-a", "label" };
            var sibling = new List<object> { "panel", "name", "asset-b", "label" };
            var inputs = new List<List<object>> { row, sibling, row.ToList() };
            var removed = new List<List<object>> { row.ToList(), new List<object> { "bad" } };
            var filtered = new RuleTable(inputs, removed);
            Check(filtered.Effective.SequenceEqual(new[] { sibling }), "only exact rows in this source are excluded");
            var other = new RuleTable(inputs, Array.Empty<List<object>>());
            Check(other.Effective.SequenceEqual(inputs), "another table retains its declarations");
            Check(new RuleTable(new List<List<object>> { sibling }, removed).Effective.SequenceEqual(new[] { sibling }), "stale exclusions are inert");
        }

        static string Replay(string file)
        {
            var transcript = Json.Parse(File.ReadAllText(file)).Arr();
            Check(transcript.Count >= 2, "transcript must hold a needs round and an objects round");
            int leaves = 0, needs = 0;
            string last = null;
            foreach (var step in transcript)
            {
                var line = step.At("answer").Str();
                var answer = Json.Parse(line);
                var once = Json.Write(answer);
                Check(Json.Write(Json.Parse(once)) == once, "Json.Write is not canonical on: " + line);
                Check(answer.At("ok").Flag(), "kernel answer not ok: " + line);
                foreach (var need in answer.At("needs").Arr()) { needs++; Check(need is string, "a need is not a string"); }
                foreach (var raw in answer.At("leaves").Arr())
                {
                    var leaf = new Leaf
                    {
                        pair = raw.At("pair").Arr(),
                        declared = raw.At("declared") as List<object>,
                        at = raw.At("at").Str(),
                        value = raw.At("value"),
                    };
                    leaves++;
                    Check(leaf.pair != null && leaf.pair.Count == 4 && leaf.pair.All(x => x is string), "leaf pair is not four strings: " + Json.Write(raw));
                    Check(!string.IsNullOrEmpty(leaf.Unity), "leaf has no target: " + Json.Write(raw));
                    Check(leaf.declared == null || leaf.declared.Count == 4, "declared row is not four entries: " + Json.Write(raw));
                }
                last = Json.Write(answer.At("leaves"));
            }
            Check(leaves > 0 && needs > 0, $"{file}: vacuous transcript: {leaves} leaves, {needs} needs");
            Console.WriteLine($"F2UCheck {file}: {transcript.Count} answers, {leaves} leaves, {needs} needs");
            return last;
        }
    }

    static class MirrorLaws
    {
        sealed class Slot : IMirrorSlot
        {
            public MirrorShape Shape { get; set; }
            public List<string> N = new List<string>();
            public IReadOnlyList<string> Names => N;
            public Dictionary<string, Slot> F = new Dictionary<string, Slot>();
            public List<Slot> E = new List<Slot>();
            public Func<Slot> Proto;
            public object V;
            public IMirrorSlot Field(string n) => F[n];
            public IMirrorSlot Element(int i) => E[i];
            public void Resize(int c) { while (E.Count > c) E.RemoveAt(E.Count - 1); while (E.Count < c) E.Add(Proto()); }
            public void SetNumber(double v) => V = v;
            public void SetBool(bool v) => V = v;
            public void SetString(string v) => V = v;
            public bool SetReference(object v) { V = v; return v == null || v is Dictionary<string, object>; }
            public void SetMember(int i) => V = N[i];
            public void SetColor(double r, double g, double b, double a) => V = new Dictionary<string, object> { ["r"] = r, ["g"] = g, ["b"] = b, ["a"] = a };
            public void SetVector(double[] c) { var d = new Dictionary<string, object>(); for (var i = 0; i < c.Length; i++) d[N[i]] = c[i]; V = d; }
            public object Read() =>
                Shape == MirrorShape.Struct ? N.ToDictionary(k => k, k => F[k].Read())
                : Shape == MirrorShape.List ? (object)E.Select(e => e.Read()).ToList() : V;
        }

        static Func<Slot> TypeOf(Random r, int depth)
        {
            var pick = depth >= 2 ? r.Next(7) : r.Next(9);
            switch (pick)
            {
                case 0: return () => new Slot { Shape = MirrorShape.Number };
                case 1: return () => new Slot { Shape = MirrorShape.Integer };
                case 2: return () => new Slot { Shape = MirrorShape.Bool };
                case 3: return () => new Slot { Shape = MirrorShape.String };
                case 4: { var names = new List<string> { "A", "B_C", "D" }; return () => new Slot { Shape = MirrorShape.Enum, N = new List<string>(names) }; }
                case 5: return () => new Slot { Shape = MirrorShape.Color };
                case 6: return () => new Slot { Shape = MirrorShape.Vector, N = new List<string> { "x", "y" } };
                case 7: { var el = TypeOf(r, depth + 1); return () => new Slot { Shape = MirrorShape.List, Proto = el }; }
                default:
                {
                    var fields = Enumerable.Range(0, 1 + r.Next(3)).Select(i => ("f" + i, TypeOf(r, depth + 1))).ToList();
                    return () => { var s = new Slot { Shape = MirrorShape.Struct }; foreach (var (k, t) in fields) { s.N.Add(k); s.F[k] = t(); } return s; };
                }
            }
        }

        static object ValueOf(Random r, Slot t)
        {
            switch (t.Shape)
            {
                case MirrorShape.Number: return Math.Round(r.NextDouble() * 100, 3);
                case MirrorShape.Integer: return (double)r.Next(-5, 50);
                case MirrorShape.Bool: return r.Next(2) == 1;
                case MirrorShape.String: return "s" + r.Next(100);
                case MirrorShape.Enum: return t.N[r.Next(t.N.Count)];
                case MirrorShape.Color: return new Dictionary<string, object> { ["r"] = r.NextDouble(), ["g"] = r.NextDouble(), ["b"] = r.NextDouble(), ["a"] = r.NextDouble() };
                case MirrorShape.Vector: return new Dictionary<string, object> { ["x"] = r.NextDouble(), ["y"] = r.NextDouble() };
                case MirrorShape.List: return Enumerable.Range(0, r.Next(3)).Select(_ => ValueOf(r, t.Proto())).ToList();
                default: return t.N.ToDictionary(k => k, k => ValueOf(r, t.F[k]));
            }
        }

        static IEnumerable<(Dictionary<string, object> owner, string key, string path)> Fields(object v, string at)
        {
            if (v is Dictionary<string, object> d && !(d.ContainsKey("r") && d.Count == 4) && !(d.ContainsKey("x") && d.Count == 2))
                foreach (var k in d.Keys.ToList())
                {
                    yield return (d, k, at + "." + k);
                    foreach (var x in Fields(d[k], at + "." + k)) yield return x;
                }
            else if (v is List<object> l)
                for (var i = 0; i < l.Count; i++) foreach (var x in Fields(l[i], at + "[" + i + "]")) yield return x;
        }

        public static void Run(Action<bool, string> check)
        {
            int roundTrips = 0, absences = 0, located = 0;
            for (var seed = 1; seed <= 300; seed++)
            {
                var r = new Random(seed);
                Func<Slot> type; do type = TypeOf(r, 0); while (type().Shape != MirrorShape.Struct);
                var value = ValueOf(r, type());
                var slot = type();
                var errors = Mirror.Write(slot, value, "v");
                check(errors.Count == 0, $"mirror seed {seed}: a value of the slot's shape did not land: {string.Join("; ", errors)}");
                check(Json.Write(slot.Read()) == Json.Write(value), $"mirror seed {seed}: read back {Json.Write(slot.Read())}, wrote {Json.Write(value)}");
                roundTrips++;

                var fields = Fields(value, "v").ToList();
                if (fields.Count > 0)
                {
                    var (owner, key, path) = fields[r.Next(fields.Count)];
                    owner.Remove(key);
                    var e = Mirror.Write(type(), value, "v");
                    check(e.Count == 1 && e[0] == path + ": absent", $"mirror seed {seed}: removing {path} gave [{string.Join("; ", e)}], not one absence");
                    absences++;
                    owner[key] = null;
                    var w = Mirror.Write(type(), value, "v");
                    check(w.Any(x => x.StartsWith(path + ":") || x.StartsWith(path + "[") || x.StartsWith(path + ".")), $"mirror seed {seed}: a wrong shape at {path} was not located: [{string.Join("; ", w)}]");
                    located++;
                }
            }
            check(roundTrips > 0 && absences > 50 && located > 50, $"mirror laws vacuous: {roundTrips} round trips, {absences} absences, {located} located");
            var intSlot = new Slot { Shape = MirrorShape.Integer };
            intSlot.V = 42L;
            var overflowErr = Mirror.Write(intSlot, 1e30, "big");
            check(overflowErr.Count == 1 && overflowErr[0].Contains("whole number") && Equals(intSlot.V, 42L),
                $"Mirror.Write(1e30 -> Integer) must fail without mutating slot: [{string.Join("; ", overflowErr)}]");
            Console.WriteLine($"MirrorLaws: {roundTrips} round trips, {absences} absences, {located} wrong shapes");
        }
    }

    static class PureFixLaws
    {
        public static void Run(Action<bool, string> check)
        {
            CheckJson(check);
            CheckVectorAndEffects(check);
            CheckGradientSplit(check);
            CheckOverlappingFill(check);
            CheckSurfaceImage(check);
            CheckTmpAndArgs(check);
            CheckGidsAndFold(check);
            CheckGeneratedPrefab(check);
            CheckRoundtripCoreBugs(check);
            Console.WriteLine("PureFixLaws: Json, VectorMath, EffectMath, GradientMesh, TmpRichText, KernelArgs, Gids, EditorFold, RoundtripCoreBugs verified");
        }

        static void CheckGeneratedPrefab(Action<bool, string> check)
        {
            var file = GeneratedPrefab.ComponentFile(" State/Active ", "set;1:1");
            check(file.StartsWith("State_Active_") && file == GeneratedPrefab.ComponentFile(" State/Active ", "set;1:1")
                && file != GeneratedPrefab.ComponentFile(" State/Active ", "set;1:2"), "stable component filenames distinguish equal variant names");
            var warnings = new List<string>();
            var members = new[] { "card", "card/1", "card/1;2", "card/3;2", "card/1;2" };
            var fields = new List<object> {
                new List<object> { "1;2", "textData.characters", "type:114", "m_text" },
                new List<object> { "", "visible", "type:1", "m_IsActive" },
                new List<object> { "3;2", "opacity", "type:225", "m_Alpha" },
            };
            string Part(string key, string addr) => addr == "type:225" ? null : key + "@" + addr;
            var rows = GeneratedPrefab.Bindings("card", members, fields, k => members.Contains(k), Part, warnings.Add).Select(row => row.Arr()).ToList();
            check(rows.Count == 6 && warnings.Count == 1 && warnings[0].Contains("card/3;2"), "an unavailable inferred field is reported without breaking member bindings");
            check(rows.Count(r => r[1].Str() == "" && r[0].Str() == "card/1;2") == 1
                && rows.Any(r => r[2].Str() == "card/3;2@type:1")
                && rows.Any(r => r[2].Str() == "card/1;2@type:114" && r[3].Str() == "m_text")
                && rows.Any(r => r[2].Str() == "card@type:1" && r[3].Str() == "m_IsActive"), "nested members are bound once to their host and field overrides retain targets");
            var rejected = false;
            try { GeneratedPrefab.Bindings("card", members, fields, k => members.Contains(k), Part, null); }
            catch (InvalidOperationException) { rejected = true; }
            check(rejected, "explicit component fields remain strict");
            string msgA = "", msgB = "", msgC = "";
            try { GeneratedPrefab.Bindings("card", Array.Empty<string>(), new List<object> { new List<object> { "1;2", "textData.characters", "type:114", "m_text" } }, k => k == "card", Part, null, "missed place detail"); }
            catch (InvalidOperationException ex) { msgA = ex.Message; }
            check(msgA.Contains("not in plan or missed template") && msgA.Contains("missed place detail"), "Bindings reports missing member with addProblems");
            try { GeneratedPrefab.Bindings("card", new[] { "card/1;2" }, new List<object> { new List<object> { "1;2", "opacity", "type:225", "m_Alpha" } }, k => k == "card" || k == "card/1;2", Part, null); }
            catch (InvalidOperationException ex) { msgB = ex.Message; }
            check(msgB.Contains("missing component type:225"), "Bindings reports missing component addr");
            try { GeneratedPrefab.Bindings("card", Array.Empty<string>(), new List<object> { new List<object> { "bad" } }, k => true, Part, null); }
            catch (InvalidOperationException ex) { msgC = ex.Message; }
            check(msgC.Contains("Invalid prefab component field"), "Bindings reports invalid rule");
        }

        static void CheckRoundtripCoreBugs(Action<bool, string> check)
        {
            var nodes = new List<RoundtripCore.PlacementNode> {
                new RoundtripCore.PlacementNode("DOuter", null, "SYMBOL", "outer", null, null, true, false, false, false, new[] { new RoundtripCore.PlacementName("outer", "outer", "") }, new[] { "OCard" }),
                new RoundtripCore.PlacementNode("OCard", "DOuter", "INSTANCE", "card", null, null, true, false, false, false, new[] { new RoundtripCore.PlacementName("outer", "outer/c", "c"), new RoundtripCore.PlacementName("card", "card", "") }, new[] { "OImg" }),
                new RoundtripCore.PlacementNode("OImg", "OCard", "INSTANCE", "v1", null, null, true, false, false, false, new[] { new RoundtripCore.PlacementName("outer", "outer/c;img", "c;img"), new RoundtripCore.PlacementName("card", "card/img", "img") }, Array.Empty<string>()),
                new RoundtripCore.PlacementNode("DCard", null, "SYMBOL", "card", null, null, true, false, false, false, new[] { new RoundtripCore.PlacementName("card", "card", "") }, new[] { "DImg" }),
                new RoundtripCore.PlacementNode("DImg", "DCard", "INSTANCE", "v6", null, null, true, false, false, false, new[] { new RoundtripCore.PlacementName("card", "card/img", "img") }, Array.Empty<string>()),
                new RoundtripCore.PlacementNode("DShell", null, "SYMBOL", "shell", null, null, true, false, false, false, new[] { new RoundtripCore.PlacementName("shell", "shell", "") }, new[] { "DSlot" }),
                new RoundtripCore.PlacementNode("DSlot", "DShell", "SLOT", null, null, null, false, true, false, false, new[] { new RoundtripCore.PlacementName("shell", "shell/slot", "slot") }, Array.Empty<string>()),
                new RoundtripCore.PlacementNode("IShell", null, "INSTANCE", "shell", null, null, true, false, false, false, new[] { new RoundtripCore.PlacementName("shell", "shell", "") }, new[] { "ISlot" }),
                new RoundtripCore.PlacementNode("ISlot", "IShell", "SLOT", null, null, null, true, true, false, false, new[] { new RoundtripCore.PlacementName("shell", "shell/slot", "slot") }, new[] { "IPage" }),
                new RoundtripCore.PlacementNode("IPage", "ISlot", "FRAME", null, null, null, true, false, false, false, new[] { new RoundtripCore.PlacementName("shell", "shell/page", "page") }, Array.Empty<string>()),
            };
            var pr = RoundtripCore.Placement.ResolvePlacement(new RoundtripCore.PlacementInput(
                nodes, new[] { "DOuter", "IShell" },
                new Dictionary<string, string> { ["outer"] = "DOuter", ["card"] = "DCard", ["shell"] = "DShell" },
                new[] { "outer", "card", "shell" }));
            check(pr.DetachedTokens.TryGetValue("OImg", out var dt) && dt.Contains("card") && !dt.Contains("outer"), "Bug1: nested mount detaches only direct host key");
            check(pr.Hosts.TryGetValue("IShell", out var sh) && sh.Complete && sh.Additions.Contains("IPage"), "Bug2: empty SLOT master stays complete");

            var depRes = RoundtripCore.Dependencies.OrderComponents(new RoundtripCore.DependencyInput(
                new[] {
                    new RoundtripCore.DependencyNode("P", false, null, null, false, false, false, false, false, new[] { "IA", "IC" }),
                    new RoundtripCore.DependencyNode("IA", true, "A", null, false, false, false, false, false, Array.Empty<string>()),
                    new RoundtripCore.DependencyNode("IC", true, "C", null, false, false, false, false, false, Array.Empty<string>()),
                    new RoundtripCore.DependencyNode("MA", false, null, null, false, false, false, false, false, new[] { "AB" }),
                    new RoundtripCore.DependencyNode("AB", true, "B", null, false, false, false, false, false, Array.Empty<string>()),
                    new RoundtripCore.DependencyNode("MB", false, null, null, false, false, false, false, false, new[] { "BA" }),
                    new RoundtripCore.DependencyNode("BA", true, "A", null, false, false, false, false, false, Array.Empty<string>()),
                    new RoundtripCore.DependencyNode("MC", false, null, null, false, false, false, false, false, Array.Empty<string>()),
                },
                new[] { "P" },
                new Dictionary<string, string> { ["A"] = "MA", ["B"] = "MB", ["C"] = "MC" },
                new[] { "MA", "MB", "MC" },
                Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()));
            check(depRes.Ordered.Count == 1 && depRes.Ordered[0] == "C" && depRes.Warnings.Count == 1, "Dependencies: cycle excluded with warning while non-cyclic orders cleanly");

            var topo = RoundtripCore.Slots.Reconcile(
                new RoundtripCore.TopologyInput(new[] {
                    new RoundtripCore.SourceNodeInput("S1", names: new[] {
                        new RoundtripCore.SourceName("S1", "spec"),
                        new RoundtripCore.SourceName("compA", "comp", "root"),
                        new RoundtripCore.SourceName("FRAME", "gen")
                    }, facts: new Dictionary<string, RoundtripCore.SourceFact> { ["opacity"] = RoundtripCore.SourceFact.Set(RoundtripCore.CoreValue.FromNumber(0.5)) })
                }),
                new RoundtripCore.TopologyTargetInput(new[] {
                    new RoundtripCore.TargetNodeInput("Tmpl", instantiable: true),
                    new RoundtripCore.TargetNodeInput("U1", from: "Tmpl")
                }, complete: true),
                new[] { (IReadOnlyList<string[]>)new[] {
                    new[] { "compA", "", "=Tmpl", "" },
                    new[] { "FRAME", "", "./type:114:surf", "" },
                    new[] { "FRAME", "opacity", "./type:114:surf", "m_Alpha" },
                    new[] { "S1", "", "=U1", "" }
                } },
                new RoundtripCore.TopologyOwnership(records: new[] { ("S1", "U1") }));
            check(topo.Faults.Count == 0 && topo.Suppressed.Any(s => s.Get("kind")?.StringValue == "shadowed-archetype"), "Topology: shadowed-archetype suppressed in RoundtripCore");
        }

        static void CheckJson(Action<bool, string> check)
        {
            const string original = "{\n  \"pairs\": [[\"a\",\"\",\"b\",\"\"]], \"other\": 9007199254740993\n}";
            var inserted = Json.WithMember(original, "excludedRules", new List<object> { "test" });
            check(Json.Parse(inserted).At("excludedRules").Arr().Single().Str() == "test", "insert document exceptions");
            check(inserted.Contains("9007199254740993"), "adding exceptions must preserve unrelated integers");
            foreach (var input in new[] { "{\"x\":1}", "{\"x\":1,\"z\":2}", "{\"z\":2,\"x\":1}", "{\"z\":2,\"x\":1,\"a\":[2]}" })
            {
                var updated = Json.WithMember(input, "x", new List<object> { "}" });
                var removed = Json.WithMember(updated, "x", null);
                var expected = (Dictionary<string, object>)Json.Parse(input);
                expected.Remove("x");
                check(Json.Write(Json.Parse(removed)) == Json.Write(expected), "remove one member from " + input);
            }
            var a1 = Json.Arr(null);
            a1.Add("mutated");
            check(Json.Arr(null).Count == 0, "Json.Arr(null) must not share mutable static Empty list");

            foreach (var bad in new[] { "", "[", "{", "\"abc", "\"\\u12\"", "[1x2]", "{\"a\"X1}", "[1,]", "{\"a\":1,}", "1..2", "--1" })
            {
                var threw = false;
                try { Json.Parse(bad); }
                catch (FormatException) { threw = true; }
                check(threw, $"Json.Parse should reject invalid input '{bad}' with FormatException");
            }

            var threwNan = false;
            try { Json.Write(double.NaN); }
            catch (ArgumentException) { threwNan = true; }
            check(threwNan, "Json.Write(NaN) must throw ArgumentException");

            var left = Json.Write(Json.Parse("{\"b\":1,\"a\":\"plain text\"}"));
            var right = Json.Write(Json.Parse("{\"a\":\"plain text\",\"b\":1}"));
            check(left == "{\"a\":\"plain text\",\"b\":1}" && left == right,
                $"Json.Write canonical key order unexpected: {left} vs {right}");

            var threwDepth = false;
            try { Json.Parse(new string('[', 200) + new string(']', 200)); }
            catch (FormatException) { threwDepth = true; }
            check(threwDepth, "Json.Parse must reject depth > 128");

            var threwCtrl = false;
            try { Json.Parse("\"a\nb\""); }
            catch (FormatException) { threwCtrl = true; }
            check(threwCtrl, "Json.Parse must reject unescaped control chars");

            var skipSample = "{\"keep\":1,\"dropObj\":{\"a\":[1,2,{\"b\":\"x\\\"y\"}],\"c\":true},\"dropArr\":[{\"d\":-3.5e+2},null,false],\"tail\":\"ok\"}";
            var parsedSkipped = Json.Parse(skipSample, k => k == "dropObj" || k == "dropArr").Obj();
            check(parsedSkipped != null && parsedSkipped.Count == 2 && parsedSkipped["keep"].Num() == 1 && parsedSkipped["tail"].Str() == "ok",
                "Json.Parse with skipKey must omit skipped fields and keep siblings");
        }

        static void CheckSurfaceImage(Action<bool, string> check)
        {
            var image = Json.Parse("{\"type\":\"IMAGE\",\"image\":{\"hash\":\"a\"},\"sprite\":{\"guid\":\"asset\",\"$ref\":\"21300000\"}}");
            var hidden = Json.Parse("{\"type\":\"IMAGE\",\"image\":{\"hash\":\"b\"},\"visible\":false}");
            var gradient = Json.Parse("{\"type\":\"GRADIENT_LINEAR\"}");
            var layers = new List<object> { gradient, hidden, image };
            var paints = new Dictionary<string, object> { ["layers"] = layers };
            check(PaintExtractPure.TryGetSurfaceImage(paints, out var hash, out var sprite) &&
                hash == "a" && sprite == image.At("sprite"), "Surface must use the visible image reference alongside other paints");
            layers.Remove(image);
            check(PaintExtractPure.TryGetSurfaceImage(paints, out hash, out sprite) && hash == null && sprite == null,
                "Replacing an image with a gradient and a hidden image must clear the texture");
            layers.Clear();
            check(PaintExtractPure.TryGetSurfaceImage(paints, out hash, out sprite) && hash == null && sprite == null,
                "An empty fill must clear the texture");
            layers.Add(Json.Parse("{\"type\":\"IMAGE\",\"imageHash\":\"b\"}"));
            check(PaintExtractPure.TryGetSurfaceImage(paints, out hash, out sprite) && hash == "b" && sprite == null,
                "A missing sprite must retain its image identity for diagnostics");
            layers.Add(image);
            check(!PaintExtractPure.TryGetSurfaceImage(paints, out _, out _),
                "A single surface cannot select a texture from two different visible images");
            check(!PaintExtractPure.TryGetSurfaceImage(null, out _, out _),
                "A malformed paint payload must not clear the sprite");
        }

        static void CheckVectorAndEffects(Action<bool, string> check)
        {
            var ml4 = FigmaVectorMath.MiterLimitFromAngle(2.0 * Math.Asin(0.25) * 180.0 / Math.PI);
            check(Math.Abs(ml4 - 4.0) < 1e-6, $"MiterLimitFromAngle expected 4.0, got {ml4}");
            check(FigmaVectorMath.MiterLimitFromAngle(0) == 1.0, "MiterLimitFromAngle(0) == 1.0");
            check(FigmaVectorMath.MiterLimitFromAngle(180) == 1.0, "MiterLimitFromAngle(180) == 1.0");
            check(FigmaVectorMath.MiterLimitFromAngle(360) == 1.0, "MiterLimitFromAngle(360) == 1.0");
            check(FigmaVectorMath.MiterLimitFromAngle(double.NaN) == 1.0, "MiterLimitFromAngle(NaN) == 1.0");

            FigmaEffectMath.ComputeInnerShadowBands(0, 0, 100, 50, 250, -120, out var xL, out var xR, out var yB, out var yT);
            check(xL >= 0 && xL <= 100 && xR >= 0 && xR <= 100 && yB >= 0 && yB <= 50 && yT >= 0 && yT <= 50,
                $"InnerShadowBands must clamp to rect: ({xL},{xR},{yB},{yT})");
            check(!FigmaEffectMath.TrySpreadRect(0, 0, 10, 10, -6, out _, out _, out _, out _),
                "TrySpreadRect must reject negative spread larger than half-extent");
            check(FigmaEffectMath.TrySpreadRect(0, 0, 10, 10, -2, out var sx0, out var sy0, out var sx1, out var sy1)
                && sx0 == 2 && sy0 == 2 && sx1 == 8 && sy1 == 8,
                "TrySpreadRect must shrink rect cleanly");
        }

        static void CheckOverlappingFill(Action<bool, string> check)
        {
            double Area(bool evenOdd, params double[][] paths)
            {
                if (!FigmaVectorMath.TryOverlappingFill(new List<double[]>(paths), evenOdd, out var v, out var t)) return -1;
                var sum = 0.0;
                for (int i = 0; i < t.Length; i += 3)
                {
                    int a = 2*t[i], b = 2*t[i+1], c = 2*t[i+2];
                    sum += Math.Abs((v[b]-v[a])*(v[c+1]-v[a+1]) - (v[b+1]-v[a+1])*(v[c]-v[a])) / 2;
                }
                return sum;
            }
            var a = new double[]{ 0,0, 8,0, 8,8, 0,8 };
            var b = new double[]{ 4,0, 12,0, 12,8, 4,8 };
            check(Area(false, a,b) == 96 && Area(true, a,b) == 64, "overlapping rectangles honor winding");
            check(Area(false, new double[]{0,0,12,0,12,3,0,3}, new double[]{0,62,12,62,12,65,0,65},
                new double[]{4,63,4,1,12,1,12,63}) == 544, "joined bracket fill");
            check(Area(true, new double[]{0,0,8,8,0,8,8,0}) == 32, "interior crossing splits a band");
        }

        static void CheckGradientSplit(Action<bool, string> check)
        {
            var verts = new List<GradientVertex>
            {
                new GradientVertex { X = 0, Y = 0, U0x = 0, U0y = 0 },
                new GradientVertex { X = 100, Y = 0, U0x = 1, U0y = 0 },
                new GradientVertex { X = 100, Y = 100, U0x = 1, U0y = 1 },
                new GradientVertex { X = 0, Y = 100, U0x = 0, U0y = 1 },
            };
            var tris = new List<int> { 0, 1, 2, 0, 2, 3 };
            FigmaGradientMesh.SplitTriangles(verts, tris, new[] { 0.25f, 0.5f, 0.75f }, gv => gv.X / 100f);
            check(tris.Count >= 8 * 3, $"SplitTriangles 3 interior stops expected >= 8 tris, got {tris.Count / 3}");
            var hasMid = false;
            foreach (var v in verts) if (Math.Abs(v.X - 50f) < 1e-4f) { hasMid = true; break; }
            check(hasMid, "SplitTriangles must emit interior vertices at stop position 0.5");
        }

        static void CheckTmpAndArgs(Action<bool, string> check)
        {
            var deps = new List<FaultEntry> { new FaultEntry { kind = "unplaced", templateOnly = true, source = "master:icon" } };
            check(FaultReport.Of(deps, "sync") == null, "unplaced definition needs no placement");
            deps.Add(new FaultEntry { kind = "unplaced", source = "master:real" });
            check(FaultReport.Of(deps, "sync")?.Contains("master:real") == true, "real unplaced objects still warn regardless of name");
            var covered = Json.Parse("{\"layers\":[{\"type\":\"SOLID\"},{\"type\":\"GRADIENT_LINEAR\",\"gradientStops\":[{\"position\":0,\"color\":{\"g\":1,\"a\":1}}]}]}");
            check(PaintExtractPure.TryTextGradient(covered, out _, out var green, out _, out _)
                && green == 1, "opaque top gradient hides lower fills");
            var translucent = Json.Parse("{\"layers\":[{\"type\":\"SOLID\"},{\"type\":\"GRADIENT_LINEAR\",\"gradientStops\":[{\"position\":0,\"color\":{\"a\":0.6}}]}]}");
            check(!PaintExtractPure.TryTextGradient(translucent, out _, out _, out _, out _),
                "transparent top gradient must not erase lower fills");
            var ramp = Json.Parse("{\"layers\":[{\"type\":\"GRADIENT_LINEAR\",\"opacity\":0.6,\"gradientStops\":[{\"position\":0.2,\"color\":{\"r\":1}},{\"position\":0.8,\"color\":{\"b\":1}}]}]}");
            check(PaintExtractPure.TryTextGradient(ramp, out var red, out _, out var blue, out var alpha)
                && Math.Abs(red-0.5) < 1e-6 && Math.Abs(blue-0.5) < 1e-6 && Math.Abs(alpha-0.6) < 1e-6,
                "text ramp integral includes both clamped ends");
            var styleRef = Json.Parse("{\"textStyleId\":\"S:1\",\"fillStyleId\":\"S:2\",\"fontSize\":24}");
            check(TmpRichText.TryBuildTags(styleRef, out var opening, out _) && opening == "<size=24>",
                "style references do not suppress resolved text runs");
            var payload = Json.Parse("{\"characters\":\"a<b c d\",\"runs\":[{\"start\":4,\"end\":5,\"style\":{\"fontSize\":24.0}},{\"start\":6,\"end\":7,\"style\":{\"fontWeight\":700.0}}]}");
            var formatted = TmpRichText.Format("text.figma", payload, out var unsupported);
            check(!unsupported && formatted == "a<noparse><</noparse>b <size=24>c</size> <b>d</b>",
                $"TmpRichText gap/escape failed: {formatted}");

            var badPayload = Json.Parse("{\"characters\":\"a<b\",\"runs\":[{\"start\":0,\"end\":3,\"style\":{\"unknownKey\":1}}]}");
            var safeFallback = TmpRichText.Format("text.figma", badPayload, out var badFlag);
            check(badFlag && safeFallback == "a<noparse><</noparse>b",
                $"TmpRichText unsupported style must flag unsupported and escape '<': {safeFallback}");

            var joined = KernelArgs.Join("node", "tools/dir with space/cli.mjs", "a\"b");
            check(joined == "node \"tools/dir with space/cli.mjs\" \"a\\\"b\"",
                $"KernelArgs.Join unexpected: {joined}");
        }

        static void CheckGidsAndFold(Action<bool, string> check)
        {
            var guid = "0123456789abcdef0123456789abcdef";
            var srcA = 4UL;
            var srcB = 7UL;
            var oldA = Gids.Asset(guid, srcA, 1UL);
            var oldB = Gids.Asset(guid, srcB, 2UL);
            var expectA = Gids.Asset(guid, srcA, 2UL);
            var expectB = Gids.Asset(guid, srcB, 1UL);
            var slots = new Dictionary<string,string> { [oldA]=expectA, [oldB]=expectB, [expectA]=oldA };
            check(oldA == oldB && expectA == expectB && oldA != expectA &&
                Gids.FileId(srcA, 1UL) == 5 && Gids.FileId(srcB, 1UL) == 6,
                "asset and instance identity must follow file IDs");
            string Rows(string x, string y, string z, string owner) =>
                $"{{\"pairs\":[[\"first\",\"\",\"{x}\",\"\"],[\"second\",\"\",\"{y}\",\"\"],[\"third\",\"\",\"{z}\",\"\"]],\n" +
                $"\"writtenOverrides\":[[\"first\",\"{owner}\",\"x\"]],\"note\":\"{oldA}\",\"stamp\":9007199254740993}}";
            string Move(string id) => slots.TryGetValue(id, out var target) ? target : null;
            var old = Rows(oldA,oldB,expectA,oldA);
            var moved = Gids.Rebind(old, Move, true);
            check(moved == Rows(expectA,expectB,oldA,expectA) && Gids.Rebind(moved, Move, true) == old,
                $"Simultaneous target-address exchange failed: {moved}");
            check(Gids.Rebind(old, Move, false) == Rows(expectA,expectB,oldA,oldA),
                "a replacement cannot inherit authorship of applied overrides");

            var s = EditorFold.Init;
            check(s.FigmaKindOf("componentProperties.Caption#1:2.fillPaints") == "paints", "component property paint type");
            check(s.FigmaKindOf("componentProperties.Caption#1:2.value") == "string", "component property text type");
            s = EditorFold.Step(s, EditorCmd.OpenDoc("doc.zip"));
            check(s.CurrentDoc == "doc.zip" && s.Tick == 1, "EditorFold OpenDoc");
            s = EditorFold.Step(s, EditorCmd.SelectNode("1:2", false));
            check(s.SelectedNodeId == "1:2" && s.Tick == 2, "EditorFold SelectNode");
            s = EditorFold.Step(s, EditorCmd.ReportError("boom"));
            check(s.LastError == "boom", "EditorFold ErrorReported");
            s = EditorFold.Step(s, EditorCmd.ClearError());
            check(s.LastError == null, "EditorFold ErrorCleared");
        }
    }

    static class WireModelLaws
    {
        public static void Run(Action<bool, string> check)
        {
            CheckTypeAddr(check);
            CheckTreeAndFields(check);
            CheckTargetOpsAndDiagnostics(check);
            Console.WriteLine("WireModelLaws: TypeAddrPure, TreeNode, Field, TargetOp, SuppressedEntry, SwapPlan, WrittenOverride, FaultReport verified");
        }

        static void CheckTypeAddr(Action<bool, string> check)
        {
            check(TypeAddrPure.TryParse("type:1", out var cls, out var script, out var builtin, out var ord)
                && cls == 1 && script == null && builtin == null && ord == 0, "parse type:1");
            check(TypeAddrPure.TryParse("type:224#2", out cls, out script, out builtin, out ord)
                && cls == 224 && script == null && builtin == null && ord == 2, "parse type:224#2");
            var guid = "0123456789abcdef0123456789abcdef";
            check(TypeAddrPure.TryParse("type:114:" + guid + "#1", out cls, out script, out builtin, out ord)
                && cls == 114 && script == guid && builtin == null && ord == 1, "parse type:114:<guid>#1");
            check(TypeAddrPure.TryParse("type:builtin:UnityEngine.Animator", out cls, out script, out builtin, out ord)
                && cls == 0 && script == null && builtin == "UnityEngine.Animator" && ord == 0, "parse type:builtin:UnityEngine.Animator");
            check(TypeAddrPure.TryParse("type:builtin:UnityEngine.AudioSource#3", out cls, out script, out builtin, out ord)
                && cls == 0 && script == null && builtin == "UnityEngine.AudioSource" && ord == 3, "parse type:builtin:UnityEngine.AudioSource#3");

            foreach (var bad in new[] { "", "224", "type:", "type:114:short", "type:114:GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG", "type:builtin:", "type:builtin:123bad", "type:224#", "type:224#-1", "type:abc" })
                check(!TypeAddrPure.TryParse(bad, out _, out _, out _, out _), $"reject invalid type addr '{bad}'");

            check(TypeAddrPure.Format(224) == "type:224", "format type:224");
            check(TypeAddrPure.Format(114, script: guid, ordinal: 1) == "type:114:" + guid + "#1", "format type:114:<guid>#1");
            check(TypeAddrPure.Format(0, builtin: "UnityEngine.SpriteRenderer", ordinal: 0) == "type:builtin:UnityEngine.SpriteRenderer", "format type:builtin");
            check(TypeAddrPure.Format(0, builtin: "UnityEngine.SpriteRenderer", ordinal: 2) == "type:builtin:UnityEngine.SpriteRenderer#2", "format type:builtin#2");
        }

        static void CheckTreeAndFields(Action<bool, string> check)
        {
            var pages = new Doc { pages = new List<DesignPage> { new DesignPage { id = "p", name = "Work", roots = new List<string> { "s" } } } };
            var preview = TreeNode.ReadAll(new Dictionary<string, object> { ["$nodes"] = new List<TreeNode> {
                new TreeNode { id = "s", type = "SECTION", x = 0, y = 0, w = 900, h = 600 },
                new TreeNode { id = "t", parent = "s", type = "SECTION", x = 10, y = 12, w = 700, h = 400 },
                new TreeNode { id = "f", parent = "t", type = "FRAME", x = 45, y = 80, w = 300, h = 250 },
                new TreeNode { id = "g", parent = "f", type = "FRAME", x = 49, y = 88, w = 250, h = 200 },
                new TreeNode { id = "l", parent = "g", type = "TEXT", x = 51, y = 92, w = 9, h = 10 },
            }}, pages);
            check(preview[4].pageId == "p" && preview[4].frame == "f", "nested layer inherits page and screen");
            check(preview[2].x == 0 && preview[2].localSketch.w == 300 && preview[4].x == 6 && preview[4].y == 12,
                "screen and hit rectangles share the same local origin");
            check(preview[2].parent == "t" && preview[1].children[0] == preview[2], "framing leaves structure intact");
            var nodes = TreeNode.ReadAll(new Dictionary<string, object> { ["$nodes"] = new List<TreeNode> {
                new TreeNode {
                    id = "1:0", key = "D;1:0", name = "Root", type = "FRAME", unity = "GlobalObjectId_V1-2-a-1-0",
                    pass = "D;1:0", corrKind = "rule", isInternal = true, overrideCount = 4, faultCount = 2, suppressedCount = 5,
                    depth = 0, visible = true, w = 100, h = 50,
                    swap = new SwapInfo { from = "compA", to = "compB", toAssetGuid = "0123456789abcdef0123456789abcdef", owned = true, keepCount = 3, dropCount = 1 },
                }
            }});
            check(nodes.Count == 1, "tree node count");
            var n = nodes[0];
            check(n.pass == "D;1:0" && n.corrKind == "rule" && n.isInternal, "tree pass/corrKind/internal");
            check(n.overrideCount == 4 && n.faultCount == 2 && n.suppressedCount == 5, "tree badge counts");
            check(n.swap != null && n.swap.from == "compA" && n.swap.to == "compB" && n.swap.owned && n.swap.keepCount == 3 && n.swap.dropCount == 1, "tree swap info");

            var fields = Field.ReadAll(new Dictionary<string, object> { ["$fields"] = new List<Field> {
                new Field {
                    path = "size.x", kind = "px.width", section = "Layout", label = "Width", overrideSource = "overridden",
                    sectionOrder = 1, value = 120.0,
                    pairs = new List<Leaf> { new Leaf { pair = new List<object> { "D;1:0", "size.x", "GlobalObjectId_V1-2-a-2-0", "m_SizeDelta.x" }, value = 120.0, clear = true } },
                    suppressed = new List<SuppressedEntry> { new SuppressedEntry { kind = "claimed", source = "D;1:0", attr = "size.x", target = "GlobalObjectId_V1-2-a-2-0", tattr = "m_SizeDelta.x", reason = "HorizontalLayoutGroup" } },
                }
            }});
            check(fields.Count == 1 && fields[0].overrideSource == "overridden", "field overrideSource");
            check(fields[0].pairs.Count == 1 && fields[0].pairs[0].clear, "field pair clear");
            check(fields[0].suppressed.Count == 1 && fields[0].suppressed[0].kind == "claimed" && fields[0].suppressed[0].reason == "HorizontalLayoutGroup", "field suppressed");
        }

        static void CheckTargetOpsAndDiagnostics(Action<bool, string> check)
        {
            var effects = new RenderNotice { layer = "Icon", target = "G1", reason = "effects[0].radius 3" };
            var second = new RenderNotice { layer = "Icon", target = "G2", reason = "effects[1].radius 2" };
            var stroke = new RenderNotice { layer = "Icon", target = "G1", reason = "strokeAlign INSIDE" };
            var report = RenderNotice.Block(new[] { effects, second, stroke, effects });
            check(effects.Topic == second.Topic && effects.Topic != stroke.Topic &&
                report.Contains(effects.Raw) && report.Contains(second.Raw) && report.Contains(stroke.Raw) &&
                report.IndexOf(effects.Raw, StringComparison.Ordinal) == report.LastIndexOf(effects.Raw, StringComparison.Ordinal),
                "render report groups repeated properties and retains distinct layer IDs");
            check(RenderNotice.Block(Array.Empty<RenderNotice>()) == "", "no render notices");
            var ops = new List<TargetOp>
            {
                new TargetOp { kind = "create-go", seed = "D;1:1", components = new List<object> { "type:builtin:UnityEngine.Animator" } },
                new TargetOp { kind = "instantiate-prefab", seed = "D;1:2", template = "0123456789abcdef0123456789abcdef" },
                new TargetOp { kind = "swap-prefab", seed = "D;1:3", pair = new List<object> { "D;1:3", "", "G1", "" }, from = "C1", to = "C2", toAssetGuid = "fedcba9876543210fedcba9876543210", keepOverrides = new List<SwapKeepRule> { new SwapKeepRule { propertyPath = "m_text" } }, dropOverrides = new List<string> { "m_Old" } },
                new TargetOp { kind = "remove-go", pair = new List<object> { "D;1:4", "", "G2", "" } },
                new TargetOp { kind = "reorder", siblingIndex = 2, pair = new List<object> { "", "", "G3", "" } },
                new TargetOp { kind = "set-prop", pair = new List<object> { "D;1:5", "name", "G4", "m_Name" }, value = "Hi" },
                new TargetOp { kind = "set-mod", pair = new List<object> { "D;1:6", "characters", "G5", "m_text" }, value = "Go", recordWritten = new WrittenOverride { source = "D;1:6", target = "G5", property = "m_text" } },
                new TargetOp { kind = "revert-mod", pair = new List<object> { "D;1:7", "fills", "G6", "m_Color" }, clear = true, consumeWritten = new WrittenOverride { source = "D;1:7", target = "G6", property = "m_Color" } },
            };
            check(ops.Count == 8, $"expected 8 TargetOps, got {ops.Count}");
            check(ops[0].kind == "create-go" && ops[0].components.Count == 1, "create-go op");
            check(ops[0].siblingIndex == -1 && ops[1].siblingIndex == -1 && ops[4].siblingIndex == 2,
                "only an explicit sibling index inserts a placed prefab ahead of inherited children");
            check(ops[1].kind == "instantiate-prefab" && ops[1].template == "0123456789abcdef0123456789abcdef", "instantiate-prefab op");
            check(ops[2].kind == "swap-prefab" && ops[2].keepOverrides.Count == 1 && ops[2].dropOverrides.Count == 1, "swap-prefab op");
            check(ops[3].kind == "remove-go" && ops[3].target == "G2", "remove-go op");
            check(ops[4].kind == "reorder" && ops[4].siblingIndex == 2, "reorder op");
            check(ops[5].kind == "set-prop" && ops[5].property == "m_Name", "set-prop op");
            check(ops[6].kind == "set-mod" && ops[6].recordWritten != null && ops[6].recordWritten.ToTuple()[2] == "m_text", "set-mod recordWritten");
            check(ops[7].kind == "revert-mod" && ops[7].consumeWritten != null && ops[7].consumeWritten.ToTuple()[2] == "m_Color", "revert-mod consumeWritten");

            var swapInfo = ops[2].BuildSwapInfo(owned: true);
            check(swapInfo.owned && swapInfo.to == "C2" && swapInfo.keepCount == 1 && swapInfo.dropCount == 1, "BuildSwapInfo");

            var suppressed = new List<SuppressedEntry> { new SuppressedEntry { kind = "inherited", source = "D;1:8", attr = "fills", target = "G7", tattr = "m_Color" } };
            var supSummary = FaultReport.SuppressedSummary(suppressed, "sync");
            check(supSummary != null && supSummary.Contains("inherited x1"), "FaultReport.SuppressedSummary");

            var faultSummary = FaultReport.Of(new List<FaultEntry> { new FaultEntry { kind = "mismatch", source = "D;1:9" } }, "sync");
            check(faultSummary != null && faultSummary.Contains("mismatch x1"), "FaultReport.Of");
        }
    }
}
