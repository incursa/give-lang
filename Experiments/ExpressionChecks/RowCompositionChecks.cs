// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// A row has a construction gate and one independently failing field. Evaluate
// the small domain directly, without interpreting any compiler instructions.
internal static class RowCompositionChecks
{
    private const string Main = "Client.main";
    private static readonly SourceText Client = new(
        "namespace Client;import Lib;public int main(int n){return Inspect(n);}", "Client.gv");

    private readonly record struct Row(int Key, int? Payload, ScalarFailure? Fault = null)
    {
        public Row At(int index) => Fault != null || index == 0 ? this : Failed(ScalarFailure.Bounds);
        public bool Complete => Fault == null && Payload != null;
    }

    private static Row Failed(ScalarFailure error) => new(0, null, error);

    private sealed record Producer(string Value, Func<int, Row> Expected, string Prelude = "", string Declarations = "");

    internal static void Run()
    {
        int cases = 0, checks = 0;
        foreach (bool keyFirst in new[] { false, true })
        foreach (bool validate in new[] { false, true })
        {
            string fields = keyFirst ? "int key;int payload;" : "int payload;int key;";
            string declarations = "private record Row{" + fields + (validate
                ? "requires Yes;}private bool Yes(" + fields[..^1].Replace(';', ',') + "){return key>0;}"
                : "}");
            string Make(string key, string payload) => keyFirst ? $"Row({key},{payload})" : $"Row({payload},{key})";
            var denied = Failed(ScalarFailure.Contract);
            var good = new Row(3, 5);
            string item = Make("n", "7/(n-1)"), safe = Make("3", "5");
            string table = $"var xs=Append(Row[](),{item});";
            string boxes = $"var ys=Append(Box[](),Box({item},1/0));";
            const string Box = "private record Box{Row row;int h;}";
            Row Value(int n) => validate && n <= 0 ? denied : new(n, n == 1 ? null : 7 / (n - 1));
            Producer[] forms =
            [
                new(item, Value),
                new($"if(n>=0){{{item}}}else{{{safe}}}", n => n < 0 ? good : Value(n)),
                new($"Pick({item})", Value, Declarations: "private Row Pick(Row p){return p;}"),
                new($"Pick<Row>({item},1/0)", Value, Declarations: "private T Pick<T>(T p,int ignored){return p;}"),
                new("Make(n)", Value, Declarations: "private Row Make(int n){return " + item + ";}"),
                new("xs[n]", n => Value(n).At(n), table),
                new("xs[^n]", n => Value(n).At(1-n), table),
                new("xs[1/n]", n => n != 0 ? Value(n).At(1/n) : validate ? denied : Failed(ScalarFailure.DivisionByZero), table),
                new("acc", n => n > 0 ? good : Value(n), $"var acc={item};for(int i=0;i<n;i++){{acc={safe};}}"),
                new("Find(n)", n => n > 0 ? Value(n) : validate ? denied : new(0, 6), Declarations:
                    "private Row Find(int n){for(int i=0;i<n;i++){return " + item + ";}return " + Make("0", "6") + ";}"),
                new("g(n)", Value, "var g=(int v)=>" + Make("v", "7/(v-1)") + ";"),
                new($"Attempt({item}).value", n => Value(n).Complete ? Value(n) : denied),
                new($"Recover({item},{safe})", n => Value(n).Complete ? Value(n) : good),
                new($"Require(n>0,{item})", n => n > 0 ? Value(n) : denied),
                new($"Box(1/0,{item}).row", Value, Declarations: "private record Box{int h;Row row;}"),
                new("ys[0].row", Value, boxes, Box),
                new("ys[n].row", n => n == 0 ? Value(n) : Failed(ScalarFailure.Bounds), boxes, Box),
                new("b.row", Value, $"var b=Box({item},1/0);for(int i=0;i<n;i++){{b=b;}}", Box)
            ];
            foreach (var row in forms)
            foreach (string? index in new string?[] { null, "0", "n" })
            {
                string write = index is null ? $"Append(Row[](),{row.Value})" :
                    $"ReplaceAt(Append(Row[](),{safe}),{index},{row.Value})";
                foreach (var (read, project) in Reads)
                {
                    string body = row.Prelude + "var a=" + write + ";" + read;
                    Check(declarations + row.Declarations, body, n =>
                    {
                        var selected = row.Expected(n).At(index == "n" ? n : 0);
                        return selected.Fault is { } error ? error : project(selected);
                    });
                    cases++;
                }
            }
        }
        if (cases != 1296 || checks != 41472) throw new Exception($"Missing row comparisons {cases}, {checks}.");
        Console.WriteLine($"PASS {cases} row compositions, {checks} checks across both field orders, scalar, local, pinned and specialized");

        void Check(string types, string body, Func<int, object> expected)
        {
            SourceText direct = new("namespace Client;" + types + "public int main(int n){" + body + "}", "Client.gv");
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(direct));
            if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
                throw new Exception(direct.Text + "\n" + string.Join("\n", analysis.Diagnostics));
            var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
            var local = Runner(new GivePackage([direct], entries: [Main]).Model.Write());
            SourceText module = new("namespace Lib;" + types + "public int Inspect(int n){" + body + "}", "Lib.gv");
            var bytes = GiveModule.Create("Lib", [module]).Write();
            var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            var source = new GivePackage([Client, module], entries: [Main]).Model.Write();
            var linked = new GivePackage([Client], modules: [pin], entries: [Main]).Model.Write();
            if (!source.SequenceEqual(linked)) throw new Exception("Pin changed " + direct.Text);
            var remote = Runner(linked);
            var specialized = Runner(GiveSpecialization.Apply(EntryPackage.Read(linked)).Write());
            foreach (int n in new[] { 0, 1, 2, -1 })
            {
                object want = expected(n);
                Verify("scalar checked", () => ScalarRunner.RunChecked(scalar, n));
                Verify("scalar", () => ScalarRunner.Run(scalar, n));
                Both("local", local);
                Both("pinned", remote);
                Both("specialized", specialized);

                void Both(string name, EntryRunner runner)
                {
                    Verify(name + " checked", () => runner.RunChecked([n]));
                    Verify(name, () => runner.Run([n]));
                }

                void Verify(string mode, Func<object> run)
                {
                    object actual;
                    try { actual = run(); }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } error) { actual = error; }
                    if (!actual.Equals(want))
                        throw new Exception($"{mode}({n}) got {actual}, expected {want}: {direct.Text}");
                    checks++;
                }
            }
        }
    }

    private static EntryRunner Runner(byte[] wire) =>
        new(EntryPackage.Read(wire).Link([Main], [])[Main], (_, _) => throw new Exception("Unexpected host"));

    private static readonly (string, Func<Row, object>)[] Reads =
    [
        ("return Count(a);", _ => 1),
        ("return a[^1].key;", r => r.Key),
        ("foreach(var row in a){return row.key;}return -1;", r => r.Key),
        ("return a[0].payload;", r => r.Payload is int n ? n : ScalarFailure.DivisionByZero),
        ("return Count(Append(Row[](),a[0]));", _ => 1),
        ("return Count(ReplaceAt(a,0,a[0]));", _ => 1)
    ];
}
