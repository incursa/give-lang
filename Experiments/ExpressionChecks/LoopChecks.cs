// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class LoopChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Loop: " + message);
    }

    private static void Invalid(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted a malformed iteration.");
    }

    private static SyntaxTree Parse(string code) => SyntaxTree.ParseGiveText(new SourceText(code, "Walk.gv"));

    private static ScalarPlan Scalar(string code)
    {
        var analysis = DataCompiler.AnalyzeGive(Parse(code));
        if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
            throw new Exception(code + "\n" + string.Join("\n", analysis.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
        Check(plan.Write() == analysis.Scalar.Write(), "unstable scalar");
        return plan;
    }

    private static EntryPackage Package(string code)
    {
        var bytes = new GivePackage([new(code, "Walk.gv")]).Model.Write();
        var package = EntryPackage.Read(bytes);
        Check(bytes.SequenceEqual(package.Write()), "unstable retained definition");
        Check(package.Version == EntryPackage.IterationSchema, "missing entry schema");
        Invalid(() => EntryPackage.Read(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes)
            .Replace(EntryPackage.IterationSchema, EntryPackage.ViewSchema))));
        return package;
    }

    public static void Run()
    {
        Effects();
        Counting();
        Substitution();
        States();
        Link();
        Rejections();
        Recovery();
    }

    private static void Effects()
    {
        const string code = """
            namespace Walk;
            read bytes Load();
            read int Rate();
            ordered log int Write(int n);
            public int main() {
                var before = Write(-1);
                var rate = Rate();
                var sum = 0;
                foreach (var n in Load()) {
                    if (n == 0) { continue; }
                    if (n == 255) { break; }
                    var logged = Write(n);
                    sum = sum + Require(n != 254, n * rate);
                }
                var after = Write(-2);
                return sum;
            }
            """;
        var package = Package(code);
        var model = package.Analyze("Walk.main");
        var step = model.Dependencies.Single();
        var activity = model.Plan.Steps.Single(s => Iteration.StepName(s.Activity.Name) != null).Activity;
        Check(activity is { Effect: Effect.Ordered, Resource: "log" } &&
            step.Output == "iteration.int" && step.Plan.Roots.Length == 2, "missing loop obligation");
        Invalid(() => new EntryPackage(package.Definitions, [step.Name]));
        Invalid(() => package.Link(["Walk.main"], []));
        Invalid(() => new EntryPackage([new("Walk.main", Plan.Create(
            [.. model.Plan.Steps.Select(s => s.Activity == activity ? activity with { Effect = Effect.Pure, Resource = null }
                : s.Activity)], model.Plan.Result)), new(step.Name, step.Plan)], ["Walk.main"]));
        Invalid(() => new EntryPackage([new("Walk.main", Plan.Create(
            [.. model.Plan.Steps.Select(s => s.Activity == activity ? activity with { Resource = "other" }
                : s.Activity)], model.Plan.Result)), new(step.Name, step.Plan)], ["Walk.main"]));
        var route = package.Link(["Walk.main"], [
            new HostBinding(new("host.Walk.Load", [], "bytes", Effect.Read)),
            new HostBinding(new("host.Walk.Rate", [], "int", Effect.Read)),
            new HostBinding(new("host.Walk.Write", ["int"], "int", Effect.Ordered, "log"), "log")
        ])["Walk.main"];

        foreach (bool guided in new[] { false, true })
        foreach (var (data, quota, expected, visits, rates, writes) in new (byte[], long?, object, int, int, int[])[] {
            ([], 0, 0, 0, 0, [-1,-2]),
            ([0,0,255,2], null, 0, 3, 0, [-1,-2]),
            ([2,0,3,255,254], 4, 35, 4, 1, [-1,2,3,-2]),
            ([254,3], null, typeof(ContractException), 1, 0, [-1,254]),
            ([2,3,4], 2, typeof(IterationLimitException), 2, 1, [-1,2,3]),
            ([2], 0, typeof(IterationLimitException), 0, 0, [-1]),
            ([2,6,4], null, typeof(OperationCanceledException), 2, 1, [-1,2,6]),
            ([2,7,4], null, typeof(IOException), 2, 1, [-1,2,7])
        })
        {
            int loads = 0, reads = 0;
            var log = new List<int>();
            var trace = new List<IterationEvent>();
            using var cancellation = new CancellationTokenSource();
            var runner = new EntryRunner(route, (binding, args) => {
                if (binding.Contract.Name == "host.Walk.Load") { loads++; return data; }
                if (binding.Contract.Name == "host.Walk.Rate") { reads++; return 7; }
                var n = (int)args[0];
                log.Add(n);
                if (n == 6) cancellation.Cancel();
                if (n == 7) throw new IOException("stopped");
                return n;
            });
            var options = new IterationOptions(quota, trace.Add);
            object result;
            try
            {
                result = guided ? runner.Run([], cancellation.Token, options)
                    : runner.RunChecked([], cancellation.Token, options);
            }
            catch (Exception e) when (expected is Type) { result = e.GetType(); }
            Check(result.Equals(expected) && loads == 1 && reads == rates && log.SequenceEqual(writes)
                && trace.Count == visits + 2 && trace[0].Phase == IterationPhase.Open
                && trace[^1].Phase == IterationPhase.Close && trace[^1].Visits == visits,
                $"{Convert.ToHexString(data)} {guided}: {result} loads {loads} rates {reads} visits {trace.Count - 2} writes {string.Join(',', log)}");
        }
        Console.WriteLine("PASS loop authority, lazy rate, one source, break, continue, ordered root drain, cancellation, quota prefix and fault release");
    }

    private static void Counting()
    {
        const string code = """
            namespace Walk;
            public int main(int n) {
                var sum = 0;
                for (int i = 0; i < n; i++) {
                    sum = sum + 5;
                }
                return sum;
            }
            """;
        var scalar = Scalar(code);
        var fold = Scalar("int main(int n) { return Fold(n,0,AddFive); } int AddFive(int sum,int i) { return sum+5; }");
        var route = Package(code).Link(["Walk.main"], [])["Walk.main"];
        var runner = new EntryRunner(route, (_, _) => throw new Exception("unexpected host"));
        foreach (bool guided in new[] { false, true })
        foreach (int count in new[] { int.MinValue, -1, 0, 1, 100, 65536, 65537, 1_000_000 })
        {
            int expected = Math.Max(0, count) * 5;
            Check(expected.Equals(guided ? ScalarRunner.Run(scalar, count) : ScalarRunner.RunChecked(scalar, count)), "scalar sum");
            Check(expected.Equals(guided ? runner.Run([count]) : runner.RunChecked([count])), "entry sum");
            if (count is >= 0 and <= 65536)
                Check(expected.Equals(guided ? ScalarRunner.Run(fold, count) : ScalarRunner.RunChecked(fold, count)), "fold sum");
            else Check(ScalarRunner.TryRun<int>(fold, count) is ScalarResult<int>.Failure { Kind: ScalarFailure.Bounds }, "legacy fold");
        }
        var doubled = code.Replace("return sum;", "for (var j=0;j<2;j++){sum=sum+j;} return sum;");
        var repeated = Package(doubled).Link(["Walk.main"], [])["Walk.main"];
        var twice = new EntryRunner(repeated, (_, _) => throw new Exception());
        var two = Scalar(doubled);
        foreach (bool guided in new[] { false, true })
        foreach (bool retained in new[] { false, true })
        {
            var options = new IterationOptions(3);
            object Run(int count) => retained
                ? guided ? twice.Run([count], default, options) : twice.RunChecked([count], default, options)
                : guided ? ScalarRunner.Run(two, count, default, options) : ScalarRunner.RunChecked(two, count, default, options);
            Check(Run(1).Equals(6) && Run(1).Equals(6), "quota renewal");
            try { Run(2); throw new Exception("quota not shared"); }
            catch (IterationLimitException) { }
        }
        Console.WriteLine("PASS source count loops on four paths, legacy fold limits and shared invocation quotas");
    }

    private static void Substitution()
    {
        int cases = 0;
        foreach (string src in new[] { "data", "(data)", "SameData(data)", "data[..]", "data[0..^0]" })
        foreach (string test in new[] { "b==0", "Skip(b)", "(Skip(b))" })
        foreach (string update in new[] { "sum+b", "(sum+b)", "Next(sum, b)" })
        {
            string code = $$"""
                namespace Walk;
                private bytes SameData(bytes xs) { return xs; }
                private bool Skip(int n) { return n == 0; }
                private int Next(int sum, int n) { return sum+n; }
                public int main(bytes data) {
                    var sum = 0;
                    foreach(var b in {{src}}) {
                        if ({{test}}) continue;
                        if (b == 255) break;
                        sum = {{update}};
                    }
                    return sum;
                }
                """;
            var scalar = Scalar(code);
            var runner = new EntryRunner(Package(code).Link(["Walk.main"], [])["Walk.main"], (_, _) => throw new Exception());
            byte[] data = [2,0,3,255,4];
            foreach (bool guided in new[] { false, true })
            {
                Check((guided ? ScalarRunner.Run(scalar, data) : ScalarRunner.RunChecked(scalar, data)).Equals(5), "scalar substitution");
                Check((guided ? runner.Run([data]) : runner.RunChecked([data])).Equals(5), "retained substitution");
            }
            cases++;
        }
        Console.WriteLine($"PASS {cases} loop substitutions across four paths");
    }

    private static void States()
    {
        foreach (var (type, seed, update, finish, expected) in new (string, string, string, string, object)[] {
            ("long", "2147483648", "state+i", "state", 2147483651L),
            ("bool", "false", "state || i==1", "state", true),
            ("string", "\"📦\"", "state + $\"{i}\"", "state", "📦012"),
            ("string", "Byte(65)", "ConcatBytes(state,Byte(i+66))", "DecodeUtf8(state)", "ABCD"),
            ("int", "SplitLines(\"a\")", "AppendLines(state,SplitLines(\"b\"))", "Count(state)", 4)
        })
        {
            var program = $$"""
                namespace Walk;
                public {{type}} main(int n) {
                    var state = {{seed}};
                    for (var i=0; i<(n+0); i++) { state = {{update}}; }
                    return {{finish}};
                }
                """;
            var pure = Scalar(program);
            var entry = new EntryRunner(Package(program).Link(["Walk.main"], [])["Walk.main"], (_, _) => throw new Exception());
            Check(new[] { entry.Run([3]), entry.RunChecked([3]), ScalarRunner.Run(pure, 3), ScalarRunner.RunChecked(pure, 3) }
                .All(v => v.Equals(expected)), update);
        }
        string Steps(int count) => "int main(int n){var x=0;" +
            string.Concat(Enumerable.Repeat("for(var i=0;i<n;i++){x=x+1;}", count)) + "return x;}";
        var many = Scalar(Steps(63));
        Check(many.Functions.Count == 63 && ScalarRunner.Run(many, 1).Equals(63), "loop step document boundary");
        Check(DataCompiler.AnalyzeGive(Parse(Steps(64))).Diagnostics.Any(d => d.Message.Contains("63 step functions")),
            "expected scalar document capacity");
        Console.WriteLine("PASS six owned state types, repeated loop index and scalar step document limits");
    }

    private static void Link()
    {
        foreach (bool scoped in new[] { false, true })
        {
            string source = (scoped ? "namespace Miles; public " : "") +
                "int Add(int n){var x=0;for(var i=0;i<n;i++){x=x+Unit();}return x;} int Unit(){return 5;}";
            var packed = GiveModule.Create("Miles", Parse(source)).Write();
            var pin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(packed));
            var module = GiveModule.Read(packed, pin);
            Check(packed.SequenceEqual(module.Write()), "module bytes changed");
            Invalid(() => GiveModule.Read(packed, new string('0', 64)));
            var consumer = Parse((scoped ? "namespace Walk; import Miles; public " : "") +
                "int main(int n){return Add(n);}" + (scoped ? "int Unit(){return 88;} int Loop0(){return 44;}" : ""));
            var result = module.Link(consumer).Plan();
            var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            Check(ScalarRunner.Run(plan, 2).Equals(10), "imported loop helper shadow");
            if (!scoped) continue;
            var package = new GivePackage([consumer.SourceText], modules: [module]).Model;
            var runner = new EntryRunner(package.Link(["Walk.main"], [])["Walk.main"], (_, _) => throw new Exception());
            Check(runner.Run([3]).Equals(15) && runner.RunChecked([3]).Equals(15), "scoped module step");
            var composition = ScalarComposition.Create([new("Miles.Stage", plan)], [new("Walk.Twice", ["Miles.Stage","Miles.Stage"])]);
            var json = composition.Write();
            Check(composition.Version == ScalarComposition.IterationSchema, "linked schema");
            var restored = ScalarComposition.Read(Encoding.UTF8.GetBytes(json));
            Invalid(() => ScalarComposition.Read(Encoding.UTF8.GetBytes(json.Replace(
                ScalarComposition.IterationSchema, ScalarComposition.FormatSchema))));
            foreach (bool guided in new[] { false, true })
            {
                object Run(long limit) => guided
                    ? CompositionRunner.Run(restored, "Walk.Twice", 2, default, new(limit))
                    : CompositionRunner.RunChecked(restored, "Walk.Twice", 2, default, new(limit));
                Check(Run(12).Equals(50), "composition result");
                try { Run(11); throw new Exception("ignored cross-part quota"); }
                catch (IterationLimitException) { }
            }
        }
        Console.WriteLine("PASS flat and scoped pinned loop modules, private helper identities and shared composition quota");
    }

    private static void Recovery()
    {
        const string source = "namespace Walk; public int main(bytes xs) {var sum=0; for(var i=0;i<3;i++){sum=sum+i;} " +
            "foreach(var b in xs[..]){if(b==0){continue;}if(b==255)break;var value=b*2;sum=sum+value;}return sum;}";
        var tree = Parse(source);
        int edits = 0;
        foreach (var inserted in new[] { "", "(", "{", "}", ";", " ", "\r\n", "if", "/*", "for(", "=>", "\ud800" })
        for (int i = 0; i < source.Length; i++)
        {
            var code = source[..i] + inserted + source[(i + 1)..];
            var edited = tree.WithChanges([new(new(i, 1), inserted)]);
            Check(edited.ToFullString() == code && edited.Root.DescendantNodes().All(n =>
                n.Span.Start >= 0 && n.Span.Length >= 0 && n.Span.End <= code.Length)
                && edited.Diagnostics.All(d => d.Span.End <= code.Length), $"invalid span in {code}");
            _ = EditorModel.Create(edited).GetVisibleSymbols(i);
            _ = DataCompiler.AnalyzeGive(edited);
            edits++;
        }
        var repeat = "int main(int n){var a=0;for(var i=0;i<n;i++){a=a+i;}for(var i=0;i<n;i++){a=a+i;}return a;}";
        var model = EditorModel.Create(Parse(repeat));
        Check(model.GetSymbolInfo(repeat.IndexOf("i;", StringComparison.Ordinal))?.Definition.Start == repeat.IndexOf("i=", StringComparison.Ordinal)
            && model.GetSymbolInfo(repeat.LastIndexOf("i;", StringComparison.Ordinal))?.Definition.Start == repeat.LastIndexOf("i=", StringComparison.Ordinal),
            "reused name resolved to wrong loop");
        Console.WriteLine($"PASS {edits} partial loop edits and separate scopes for repeated index names");
    }

    private static void Rejections()
    {
        const string code = "int main(int n){var total=0;for(var i=0;i<n;i++){total=total+i;}return total;}";
        foreach (var (from, to, expected) in new[] {
            ("i=0", "i=", "GV2033"), ("i=0", "i=false", "GV2034"), ("i++", "n++", "GV2033"), ("i<n", "i<true", "GV2034"),
            ("i<n", "i<total", "GV2034"), ("total=total", "n=total", "GV2035"),
            ("total+i", "true", "MS5109"), ("return total", "return i", "MS5105"),
            ("for(var i=0;i<n;i++)", "foreach(var i in n)", "GV2034"),
            ("total=total", "i=total", "GV2035")
        })
        {
            var negative = DataCompiler.AnalyzeGive(Parse(code.Replace(from, to)));
            Check(negative.Scalar == null && negative.Diagnostics.Any(d => d.Code == expected),
                $"wrong neighbor {to}: {string.Join(", ", negative.Diagnostics)}");
        }
        Console.WriteLine("PASS wrong loop source, state, update, index, scope and invariant negatives");
    }
}
