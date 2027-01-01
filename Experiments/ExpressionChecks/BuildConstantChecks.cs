// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class BuildConstantChecks
{
    private const string Loop = """
        private int Counted(int count) {
            var value = 0;
            for (var i=0; i<count; i++) {
                if (i==3) { break; }
                value=value+5;
            }
            return value;
        }
        """;

    private static GiveBinding Bind(string code, GiveConstantLimits? limits = null,
        CancellationToken cancellation = default) =>
        DataCompiler.BindGive(SyntaxTree.ParseGiveText(new SourceText(code, "Test.gv")),
            GiveTextMode.Inline, false, limits ?? new(), cancellation);

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Build constant check failed. " + reason);
    }

    private static object Run(EntryPackage model, string name, bool guided, params object[] args)
    {
        var restored = EntryPackage.Read(model.Write());
        var runner = new EntryRunner(restored.Link([name], [])[name], (_,_) => throw new Exception("Unexpected host"));
        return guided ? runner.Run(args) : runner.RunChecked(args);
    }

    private static void Expect(string declarations, string expression, object expected, GiveConstantLimits? limits = null)
    {
        string type = expected switch { string => "string", bool => "bool", _ => "int" };
        var code = $"namespace Test; {declarations} public {type} main(){{return {expression};}}";
        var binding = Bind(code, limits);
        var result = binding.Plan();
        var raw = result.Scalar ?? throw new Exception(code + " " + string.Join(" ", result.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(raw.Write()));
        var app = new GivePackage([new(code)], budget: new() { Constants = limits ?? new() }).Model;
        Check(!app.UsesRetainedFolds && !plan.HasFoldSteps &&
            app.Definitions.All(d => d.Plan.Steps.All(s => !Iteration.IsOperation(s.Activity.Name))),
            "a builder loop survived in the program");
        foreach (bool guided in new[] { false, true })
        {
            var scalar = guided ? ScalarRunner.Run(plan) : ScalarRunner.RunChecked(plan);
            Check(scalar.Equals(expected), code + " scalar " + scalar);
            Check(Run(app, "Test.main", guided).Equals(expected), code + " package");
        }
    }

    private static void Reject(Action action, params string[] parts)
    {
        try { action(); }
        catch (InvalidDataException error)
        {
            Check(parts.All(p => error.Message.Contains(p, StringComparison.Ordinal)), error.Message);
            return;
        }
        throw new Exception("Expected rejection " + string.Join(" ", parts));
    }

    // Include an unused declaration. A build error cannot be hidden by
    // pruning or by never exporting the initializer from a package.
    private static void Refuse(string decl, string reason, GiveConstantLimits? limits = null)
    {
        string code = $"namespace Test; {decl} public int main(){{return 0;}}";
        string id = limits == null ? "GV2015" : "GV2080";
        var diagnostics = Bind(code, limits).Diagnostics;
        Check(diagnostics.Any(d => d.Code == id && d.Message.Contains(reason) && d.Span.Length > 0),
            code + " " + string.Join(" ", diagnostics));
        Reject(() => _ = new GivePackage([new(code, "Dormant.gv")],
            budget: new() { Constants = limits ?? new() }), id, reason, "Dormant.gv");
    }

    public static void Run()
    {
        BuildFolds();
        const string saved = "private const int Saved=Recover(Counted(1000000),99);";
        Expect(Loop + saved, "Saved", 15, new(Iterations:4));
        Refuse(Loop + saved, "--const-iterations", new(Iterations:3));
        Expect(Loop + "private const int Empty=Counted(0);", "Empty", 0, new(Iterations:0));
        Expect(Loop + "private const int Lazy=if(false){Counted(7)}else{9};", "Lazy", 9, new(Iterations:0));
        Expect("private const int Limit=Recover(10/0,17);", "Limit", 17);
        Expect("private const bool Changed=\"Å\"!=\"A\\u030a\";", "Changed", true);
        Expect("private const int X=9;", "X", 9, new(Slots:1, OutputBytes:4));
        Refuse("private const int X=9;", "--const-slots", new(Slots:0));
        Refuse("private const int X=9;", "--const-output", new(OutputBytes:3));
        Expect("private const string S=\"💡\";", "S", "💡", new(DataBytes:4, OutputBytes:4));
        Refuse("private const string S=\"💡\";", "--const-bytes", new(DataBytes:3));
        Refuse("private const string S=\"💡\";", "--const-output", new(OutputBytes:3));
        const string lines = """
            private int Measure() {
                var v=SplitLines("");
                for(var i=0;i<8;i++){v=AppendLines(v,v);}
                return Count(v);
            }
            private const int Total=Measure();
            """;
        Expect(lines, "Total", 256);
        Refuse(lines, "--const-bytes", new(DataBytes:0));
        // No output is reserved for an invalid decoder. A caught value
        // failure still pays for scanning the input, including padding.
        const string recover = """
            private int TryDecode(string input){return Recover(ByteCount(Unbase64(input)),99);}
            private const int Value=TryDecode("AB==");
            """;
        Expect(recover, "Value", 99, new(DataBytes:8));
        Refuse(recover, "--const-bytes", new(DataBytes:7));
        Expect(recover.Replace("AB==", "AA=="), "Value", 1, new(DataBytes:9));
        Refuse(recover.Replace("AB==", "AA=="), "--const-bytes", new(DataBytes:8));
        const string parts = """private const int Size=Count(SplitLines("A\r\n💡\r"));""";
        // Input (8) + scan (8) + three endpoints and five data bytes
        // on production (17) and during the Count validation (17).
        Expect(parts, "Size", 3, new(DataBytes:50));
        Refuse(parts, "--const-bytes", new(DataBytes:49));
        Refuse("private const int X=Require(false,7);", "Contract");
        Refuse("private const int X=Require(true,2147483647+1);", "Overflow");
        Refuse("private const int X=Require(true,7/0);", "DivisionByZero");

        const string pair = "private record Pair { int first; int other; }";
        const string whole = "private const Pair All=Pair(4,1/0);";
        Expect(pair + "private const int One=Pair(4,1/0).first;", "One", 4);
        Refuse(pair + whole, "DivisionByZero");
        Refuse(pair + "private const Pair All=Pair(4,2);", "--const-output", new(OutputBytes:7));
        const string protectedPair = """
            private record Pair { int first; int other; requires Positive; }
            private bool Positive(int first, int other) {return first>0;}
            """;
        Refuse(protectedPair + "private const int X=Pair(0,5).other;", "Contract");
        Expect(protectedPair + "private const int X=Pair(2,1/0).first;", "X", 2);
        ImportedRecords();
        Incremental();
        Effects();
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        try { Bind(Loop + saved, cancellation:stopped.Token); throw new Exception("Cancelled build ran"); }
        catch (OperationCanceledException error) when (error.CancellationToken == stopped.Token) { }
        Console.WriteLine("PASS required constants, checked publication, quotas, pure closures, cancellation and cache replay");
    }

    private static void ImportedRecords()
    {
        const string owner = """
            namespace Library.Parts;
            public record Cell { int value; requires Valid; }
            private bool Valid(int n) { return n > 0; }
            public record Pair { Cell first; Cell last; requires Ordered; }
            private bool Ordered(Cell a, Cell b) { return a.value < b.value; }
            private int Codes() { return 8; }
            private int _() { return Codes(); }
            public Cell Make() { return Cell(_()); }
            """;
        const string client = """
            namespace App.Client;
            import Library.Parts;
            private const Pair Codes = Pair(Cell(7), Make());
            public int main() { return Codes.first.value; }
            """;
        const string route = "App.Client.main", constant = "App.Client.Codes";
        static SourceText Consumer(string text = client) => new(text, "Client.gv");
        static SourceText Library(string text = owner) => new(text, "Parts.gv");
        static GivePackage BindSource(string text, GivePackage? prior = null) =>
            new([Consumer(), Library(text)], prior, entries:[route]);
        static byte[] Pack(string text) => GiveModule.Create("Library.Parts", [Library(text)]).Write();
        static string Pin(byte[] data) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data));
        static GivePackage BindPinned(byte[] data, GivePackage? prior = null) =>
            new([Consumer()], prior, modules:[GiveModule.Read(data, Pin(data))], entries:[route]);

        var source = BindSource(owner);
        var bytes = Pack(owner);
        var pinned = BindPinned(bytes);
        var model = source.Model;
        Check(model.Write().SequenceEqual(pinned.Model.Write()), "source and pinned record constants differ");
        Check(model.Exports is [route] && model.RecordResults.IsEmpty &&
            model.Definitions.Select(d => d.Name).ToHashSet().SetEquals([constant, route]), "leaked build entry");
        var plan = model.Definitions.Single(d => d.Name == constant).Plan;
        var ports = plan.Steps.Select(s => s.Activity).Where(a => a.Name == "Record").Select(a => a.Type).ToArray();
        Check(ports.Length == 3 && ports.All(p => p.EndsWith("@unit.Library.Parts", StringComparison.Ordinal)),
            "lost nested record owner");
        foreach (bool guided in new[] { false, true })
            Check(Run(model, route, guided) is 7, "foreign constant projection");

        // The consumer reads only first. Build still validates the complete result,
        // including imported private code after a source or approved module edit.
        foreach (string changed in new[] { owner.Replace("n > 0", "n > 7"), owner.Replace("return 8", "return 6") })
        {
            Reject(() => BindSource(changed, source), "GV2015", "Codes", "Contract");
            var edited = Pack(changed);
            Reject(() => GiveModule.Read(edited, Pin(bytes)), "pin");
            Reject(() => BindPinned(edited, pinned), "GV2015", "Codes", "Contract");
        }
        Reject(() => _ = new GivePackage([Consumer(client.Replace("Make()", "Cell(1/0)")), Library()]),
            "GV2015", "Codes", "DivisionByZero");
        Reject(() => _ = new GivePackage([Consumer(), Library()], budget:new() { Constants = new(OutputBytes:7) }),
            "--const-output");
        Check(Run(source.Model, route, false) is 7, "edited validator mutated prior snapshot");

        // Neither the build-only return nor a forged result contract is a route.
        Reject(() => new EntryPackage(model.Definitions, [constant], null, null,
            [new(constant, [], plan.Steps[plan.Result - 1].Activity.Type)]), "invalid public record result");
        Reject(() => _ = new GivePackage([Consumer(), Library()], recordEntries:[constant]), "inaccessible");
        Reject(() => _ = new GivePackage([Consumer()], modules:[GiveModule.Read(bytes, Pin(bytes))],
            recordEntries:["Library.Parts.Make"]), "inaccessible");
        Reject(() => _ = new GivePackage([Consumer(client + " public Pair Escape(){return Codes;}"), Library()]),
            "GV4011");
        Reject(() => _ = new GivePackage([Consumer(client + " private bool Peek(){return Valid(7);}"), Library()]),
            "MS5106", "Valid");
        Reject(() => _ = new GivePackage([Library()], entries:["Library.Parts.Make"]), "--record-entry");
        Check(new GivePackage([Library()], recordEntries:["Library.Parts.Make"]).Model.Exports is ["Library.Parts.Make"],
            "explicit owner record route");

        // The temporary forwarding call reserves one slot, only for an import.
        const string cell = "public record Cell { int value; }";
        const string read = "private const Cell Codes=Cell(7); public int main(){return Codes.value;}";
        var local = new SourceText($"namespace Client; {cell} {read}");
        var foreign = new SourceText($"namespace Ordinary; {cell}");
        var useCell = new SourceText($"namespace Client; import Ordinary; {read}");
        var two = new GiveBuildBudget { Constants = new(Slots:2) };
        Check(Run(new GivePackage([local], budget:two).Model, "Client.main", false) is 7, "local slot count");
        Reject(() => _ = new GivePackage([foreign, useCell], budget:two), "GV2080", "--const-slots");
        Check(Run(new GivePackage([foreign, useCell], budget:new() { Constants = new(Slots:3) }).Model,
            "Client.main", true) is 7, "imported slot count");

        // Old record names remain nominal even when a spelling has another use.
        foreach (string name in new[] { "Cell", "byte", "string", "FrozenBytes" })
        {
            string ns = name == "Cell" ? new string('A', 98) + "." + new string('B', 99) : "Ordinary";
            var type = new SourceText($"namespace {ns}; public record {name} {{ int value; }}");
            var use = new SourceText($"namespace Client; import {ns}; private const {name} Codes={name}(7);" +
                " public int main(){return Codes.value;}");
            Check(Run(new GivePackage([type, use]).Model, "Client.main", false) is 7, name);
        }
        Console.WriteLine("PASS imported record constants, nested validators, pins, owner and visibility");
    }

    private static void Incremental()
    {
        const string costs = "namespace Costs; private int Hidden(int x){return x*2;} public int Price(int x){return Hidden(x);}";
        const string totals = "namespace Totals; import Costs; public int Total(int x){return Price(x)+1;}";
        const string use = "namespace Shop; import Totals; private const int Saved=Total(4); public int Sell(){return Saved;}";
        const string other = "namespace Other; public int Id(int n){return n;}";
        GivePackage Compile(string source, GivePackage? previous = null, GiveConstantLimits? limits = null) =>
            new([new(use,"Shop.gv"),new(source,"Costs.gv"),new(totals,"Totals.gv"),new(other,"Other.gv")],
                previous, entries:["Shop.Sell"], budget:new() { Constants = limits ?? new() });

        var original = Compile(costs);
        var same = Compile(costs, original);
        Check(same.Rebound.IsEmpty, "unchanged build recompiled");
        var edited = Compile(costs.Replace("*2","*3"), same);
        Check(edited.Rebound.ToHashSet().SetEquals(["Costs", "Shop"]), "invalidated " + string.Join(",",edited.Rebound));
        Check(edited.Model.Write().SequenceEqual(Compile(costs.Replace("*2","*3")).Model.Write()),
            "warm build differs after a transitive private edit");
        Check(edited.Model.Definitions.Select(d => d.Name).ToHashSet().SetEquals(["Shop.Sell","Shop.Saved"]),
            "build-only imports survived");
        foreach (bool guided in new[] { false, true })
        {
            Check(Run(original.Model, "Shop.Sell", guided) is 9, "prior snapshot was changed");
            Check(Run(edited.Model, "Shop.Sell", guided) is 13, "stale captured value");
        }
        Reject(() => Compile(costs.Replace("*2","/0"), edited), "Shop.gv", "Saved", "DivisionByZero");
        foreach (var previous in new GivePackage?[]{null, same})
            Reject(() => Compile(costs, previous, new(OutputBytes:3)), "Shop.gv", "Saved", "GV2080", "--const-output");
        Check(Compile(costs, same, new(OutputBytes:4)).Model.Write().SequenceEqual(original.Model.Write()),
            "policy changed the artifact");

        const string refusedWrite = """
            namespace Audit;
            private const bytes Data=Recover(ReplaceByte(Utf8("abcd"), 8, 65), Byte(1));
            public int Read(){return ByteCount(Data);}
            """;
        var audit = new SourceText(refusedWrite, "Audit.gv");
        GivePackage Cached(int allowance, GivePackage? old = null, string prefix = "") => new(
            [new($"namespace Earlier; private const string Prefix=\"{prefix}\"; public int Id(int x){{return x;}}", "Earlier.gv"), audit],
            old, entries:["Audit.Read"], budget:new() { Constants = new(DataBytes: allowance) });
        // The failed replacement needs room for four bytes. Only the
        // successful one-byte fallback is charged. Reuse must check both.
        var saved = Cached(20);
        Check(Run(saved.Model, "Audit.Read", false) is 1, "recovered value");
        foreach (int cap in new[] {17,18,19})
        {
            Reject(() => Cached(cap), "Audit.gv", "--const-bytes");
            Reject(() => Cached(cap, saved), "Audit.gv", "--const-bytes");
        }
        Reject(() => Cached(20, saved, "a"), "Audit.gv", "--const-bytes");
        Check(Cached(21, saved, "a").Rebound.SequenceEqual(["Earlier"]), "exact cumulative admission");
        Check(Cached(20, saved).Rebound.IsEmpty, "successful cache miss");

        var left = new SourceText("namespace Left; public const int X=1;", "Left.gv");
        var right = new SourceText("namespace Right; public const int Y=2;", "Right.gv");
        var first = new GivePackage([left,right]);
        // The cached snapshot must report the first failure of a fresh
        // build even when both its iterations and its slots exceed policy.
        var counted = new SourceText($"namespace Compute; {Loop} public const int X=Counted(7);", "Count.gv");
        var warm = new GivePackage([counted]);
        foreach (var prior in new GivePackage?[] { null, warm })
            Reject(() => _ = new GivePackage([counted], prior,
                budget:new() { Constants = new(Slots:10, Iterations:0) }), "Count.gv", "--const-iterations");

        (ReadOnlyMemory<byte>, string) Pinned(string name, SourceText text)
        {
            var bytes = GiveModule.Create(name, [text]).Write();
            return (bytes, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        }
        var modules = new[] { Pinned("Left", left), Pinned("Right", right) };
        Check(GiveModule.ReadMany(modules, new(OutputBytes:8)).Length == 2, "pinned batch");
        Reject(() => GiveModule.ReadMany(modules, new(OutputBytes:7)), "Right", "Y", "--const-output");
        Reject(() => _ = new GivePackage([left,right], first,
            budget:new() { Constants = new(OutputBytes:7) }), "Right.gv", "Y", "--const-output");
    }

    private static void BuildFolds()
    {
        const string step = "private int Add(int s,int i){return s+i;}";
        const string amount = "private const int Amount=Fold(4,7,Add);";
        Expect(step + amount, "Amount", 13, new(Iterations:4));
        Refuse(step + amount, "--const-iterations", new(Iterations:3));
        Expect(step + "private const int Saved=FoldBytes(Unhex(\"80ff\"),7,Add);", "Saved", 390, new(Iterations:2));
        Expect(step + "private const int Saved=Fold(0,11,Add);", "Saved", 11, new(Iterations:0));
        Refuse(step + "private const int Saved=Fold(0,1/0,Add);", "DivisionByZero");
        Refuse(step + "private const int Saved=Fold(65537,1/0,Add);", "Bounds");
        const string row = "private record Pair{int x;int y;}" +
            "private Pair Next(Pair s,int i){return Pair(s.x+1,s.y+i);}";
        Expect(row + "private const int X=Fold(3,Pair(20,4),Next).x;", "X", 23, new(Iterations:3));
        Refuse(row + "private const int X=Fold(0,Pair(20,1/0),Next).x;", "DivisionByZero");

        // Changing a private imported implementation must refold its consumer
        // even when neither the public type nor the source of the use changed.
        var client = new SourceText("namespace App;import Lib;" + amount + "public int main(){return Amount;}", "App.gv");
        SourceText Library(int extra) => new("namespace Lib;public int Add(int s,int i){return Combine(s,i);}" +
            $"private int Combine(int s,int i){{return s+i+{extra};}}", "Lib.gv");
        GivePackage Bind(int extra, GivePackage? previous, bool pinned)
        {
            var lib = Library(extra);
            if (!pinned) return new([lib, client], previous, entries:["App.main"]);
            var bytes = GiveModule.Create("Lib", [lib]).Write();
            string key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            return new([client], previous, modules:[GiveModule.Read(bytes, key)], entries:["App.main"]);
        }
        foreach (var pinned in new[] { false, true })
        {
            var first = Bind(0, null, pinned);
            var second = Bind(1, first, pinned);
            Check(!second.Model.UsesRetainedFolds && second.Model.Definitions.All(d => d.Name is "App.main" or "App.Amount"),
                "the constant imported its builder into the executable");
            Check(second.Model.Write().SequenceEqual(Bind(1, null, !pinned).Model.Write()), "stale imported step");
            foreach (bool guided in new[] { false, true })
            {
                Check(Run(first.Model, "App.main", guided) is 13, "old folded import");
                Check(Run(second.Model, "App.main", guided) is 17, "updated folded import");
            }
        }
    }

    private static void Effects()
    {
        foreach (string value in new[] { "Fetch()", "if(false){Fetch()}else{1}", "Ignore(Fetch())" })
        {
            string source = "namespace Test; read int Fetch(); private int Ignore(int x){return 4;}" +
                $"private const int Saved={value}; public int main(){{return 0;}}";
            Reject(() => _ = new GivePackage([new(source, "Input.gv")]), "GV2015", "Saved");
        }
        const string inputs = "namespace Remote; read int Fetch(); public int Via(){return Fetch();}";
        const string use = "namespace Test; import Remote; const int Value=if(false){Via()}else{2}; public int main(){return Value;}";
        Reject(() => _ = new GivePackage([new(inputs), new(use)]), "GV2015", "Value");
    }
}
