// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.MapExecution;

internal static class ConstantInferenceChecks
{
    private const string Id = "private T Id<T>(T x){return x;}";
    private const string Number = "private const int C=7;";
    private const string First = "private T First<T>(T[] a){return a[0];}";
    private const string ArrayDeclaration = "private const int[] C=Append(int[](),7);";
    private const string Box = "private record Box{int value;}private const Box C=Box(7);";

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            ++checks;
        }
        void Reject(Action action, string? code = null)
        {
            try { action(); }
            catch (InvalidDataException e) when (code == null || e.Message.Contains(code, StringComparison.Ordinal))
            {
                ++checks;
                return;
            }
            throw new Exception("Expected rejection " + code);
        }
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText App(string declarations, string expression) =>
            new("namespace App;" + declarations + "public int main(){return " + expression + ";}", "App.gv");
        static SourceText Kit(string body) => new("namespace Kit;" + body, "Kit.gv");
        static TextSpan At(SourceText file, string name = "Id") =>
            new(file.Text.LastIndexOf(name + "(", StringComparison.Ordinal), name.Length);
        static byte[] Retag(byte[] bytes, string from, string to) => Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(bytes).Replace("give.module." + from, "give.module." + to, StringComparison.Ordinal));
        void Retained(GivePackage package, int expected)
        {
            var entry = package.Model.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Host call in constant test."));
            Check(runner.RunChecked([]).Equals(expected) && runner.Run([]).Equals(expected), "Wrong retained result.");
        }
        string Scalar(GiveBinding binding, int expected)
        {
            var result = binding.Plan();
            var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            Check(ScalarRunner.RunChecked(plan).Equals(expected) && ScalarRunner.Run(plan).Equals(expected),
                "Wrong scalar result.");
            return plan.Write();
        }

        void Compare(string declarations, string expression, string type, int expected, string name = "Id")
        {
            var file = App(declarations, expression);
            var typed = App(declarations, expression.Replace(name + "(", name + "<" + type + ">(", StringComparison.Ordinal));
            var tree = SyntaxTree.ParseGiveText(file);
            var explicitTree = SyntaxTree.ParseGiveText(typed);
            var binding = DataCompiler.BindGive(tree);
            var original = DataCompiler.BindGive(explicitTree);
            Check(Scalar(binding, expected) == Scalar(original, expected), "Scalar specialization changed.");
            var old = new GivePackage([typed]);
            var package = new GivePackage([file], old);
            Check(old.Model.Write().SequenceEqual(package.Model.Write()), "Retained specialization changed.");
            Retained(package, expected);
            Check(binding.InferredArguments.GetValueOrDefault(At(file, name)) == type &&
                package.InferredArgumentAt(file.Path, At(file, name)) == type &&
                package.SourceTree(file.Path)!.ToFullString() == file.Text, "Missing evidence for " + expression);
            Check(DataCompiler.UsesInferredCalls(tree.Root) && !DataCompiler.UsesInferredCalls(explicitTree.Root) &&
                DataCompiler.BindGive(tree, GiveTextMode.Inline, true).Diagnostics.Any(d => d.Code == "GV2127"),
                "Incorrect archived syntax gate.");
        }
        Compare(Number + Id, "Id(C)", "int", 7);
        Compare("private const long C=7;" + Id, "(int)Id(C)", "long", 7);
        Compare("private const byte C=7;" + Id, "(int)Id(C)", "byte", 7);
        Compare("private const string C=\"wow\";" + Id, "Length(Id(C))", "text", 3);
        Compare(ArrayDeclaration + First, "First(C)", "int", 7, "First");
        Compare(Box + Id, "Id(C).value", "Box", 7);
        Compare(Box + Id, "Id(C.value)", "int", 7);

        Compare(ArrayDeclaration + First, "First(Require(true,C))", "int", 7, "First");
        Compare(Box + Id, "Id(Require(true,C)).value", "Box", 7);
        Reject(() => new GivePackage([App(Number + Id, "Id(Require(\"bad\",C))")]), "MS5108");

        // A false guard must fail before evaluating an overflowing payload. Bypassing the
        // whole call must not evaluate either operand, even in the checked runners.
        var guarded = new SourceText("namespace App;" + Id + Number +
            "public int main(int n){return if(n==0){9}else{Id(Require(n>0,C+2147483647))};}", "App.gv");
        var guardedTree = SyntaxTree.ParseGiveText(guarded);
        var guardedBinding = DataCompiler.BindGive(guardedTree);
        var checkedBody = guardedBinding.Plan();
        var guardedPlan = checkedBody.Scalar ?? throw new Exception(string.Join("\n", checkedBody.Diagnostics));
        var guardedPackage = new GivePackage([guarded]);
        var runner = new EntryRunner(guardedPackage.Model.Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call."));
        Check(guardedBinding.InferredArguments.GetValueOrDefault(At(guarded)) == "int" &&
            guardedPackage.InferredArgumentAt(guarded.Path, At(guarded)) == "int", "Lost Require evidence.");
        void Outcomes(Func<int, object> run)
        {
            Check(run(0).Equals(9), "Unselected Require was evaluated.");
            try { run(-1); throw new Exception("Dropped Require guard."); }
            catch (ContractException) { ++checks; }
            try { run(1); throw new Exception("Dropped Require payload."); }
            catch (OverflowException) { ++checks; }
        }
        Outcomes(n => ScalarRunner.Run(guardedPlan, n));
        Outcomes(n => ScalarRunner.RunChecked(guardedPlan, n));
        Outcomes(n => runner.Run([n]));
        Outcomes(n => runner.RunChecked([n]));

        // Either the helper or the array constant can come from a sibling file.
        var arrayOwner = App(ArrayDeclaration, "First(C)");
        var peerHelper = new SourceText("namespace App;" + First, "Peer.gv");
        Retained(new GivePackage([arrayOwner, peerHelper]), 7);
        var peerArray = new SourceText("namespace App;" + ArrayDeclaration, "Peer.gv");
        foreach (var call in new[] { "First<int>(C)", "First(C)" })
            Retained(new GivePackage([App(First, call), peerArray]), 7);

        // Declaration order is irrelevant. An edited constant changes the type at the very same call.
        var use = App(Id, "(int)Id(C)");
        var imported = App("import Kit;" + Id, "(int)Id(C)");
        GivePackage? prior = null, priorPin = null;
        foreach (var (type, value) in new[] { ("int", 7), ("byte", 8), ("uint", 9), ("int", 3) })
        {
            string declaration = $"const {type} C=({type}){value};";
            var peer = new SourceText("namespace App;private " + declaration, "Peer.gv");
            prior = new GivePackage([use, peer], prior);
            Check(prior.Model.Write().SequenceEqual(new GivePackage([peer, use]).Model.Write()) &&
                prior.InferredArgumentAt(use.Path, At(use)) == type, "Stale peer declaration.");
            Retained(prior, value);
            var source = Kit("public " + declaration);
            var wire = GiveModule.Create("Kit", [source]).Write();
            var pin = GiveModule.Read(wire, Hash(wire));
            priorPin = new GivePackage([imported], priorPin, modules: [pin]);
            var direct = new GivePackage([imported, source], entries: ["App.main"]);
            Check(priorPin.Model.Write().SequenceEqual(direct.Model.Write()) &&
                priorPin.InferredArgumentAt(imported.Path, At(imported)) == type &&
                direct.InferredArgumentAt(imported.Path, At(imported)) == type, "Stale exported declaration.");
            Retained(priorPin, value);
            Scalar(pin.Link(SyntaxTree.ParseGiveText(imported)), value);
        }
        Reject(() => new GivePackage([use], prior), "MS5105");
        Reject(() => new GivePackage([use, new SourceText("namespace App;private int C(){return 7;}", "Peer.gv")], prior));

        var pairs = new SourceText("namespace Pairs;public V Pick<K,V>(K k,V v){return v;}", "Pairs.gv");
        var pair = GiveModule.Create("Pairs", [pairs]);
        const string inputs = "import Pairs;private const string K=\"key\";private const int V=7;";
        var pairUse = App(inputs, "Pick(K,V)");
        var inferred = new GivePackage([pairUse], modules: [pair]);
        var explicitPair = new GivePackage([App(inputs, "Pick<text,int>(K,V)")], modules: [pair]);
        Check(inferred.InferredArgumentAt(pairUse.Path, At(pairUse, "Pick")) == "text,int" &&
            inferred.Model.Write().SequenceEqual(explicitPair.Model.Write()) &&
            inferred.Model.Write().SequenceEqual(new GivePackage([pairUse, pairs]).Model.Write()), "Wrong imported pair.");
        Retained(inferred, 7);
        Scalar(pair.Link(inferred.SourceTree(pairUse.Path)!), 7);

        // Capture explicit archive bytes from stage38b. A private constant and a caller's
        // unrelated local may have exactly the same spelling and different types.
        void Library(string declarations, string expression, string typed, string schema, string digest)
        {
            byte[] Pack(string call) => GiveModule.Create("Kit",
                [Kit(declarations + "public int Read(){return " + call + ";}")]).Write();
            var old = Pack(typed);
            Check(Hash(old) == digest, "Changed explicit " + schema + " constant module.");
            var explicitPin = GiveModule.Read(old, Hash(old));
            Check(!explicitPin.UsesInferredCalls && explicitPin.Write().SequenceEqual(old), "Changed old pin.");
            var wire = Pack(expression);
            var pin = GiveModule.Read(wire, Hash(wire));
            Check(pin.UsesInferredCalls && pin.Write().SequenceEqual(wire), "Constant marker lost.");
            var stale = Retag(wire, "v31", schema);
            Reject(() => GiveModule.Read(stale, Hash(stale)), "GV2127");
            var consumer = new SourceText("namespace App;import Kit;private record Box{int x;}" + Id +
                "public int main(){var C=\"abc\";return Read()+Length(Id(C));}", "App.gv");
            var linked = new GivePackage([consumer], modules: [pin]);
            Check(linked.InferredArgumentAt(consumer.Path, At(consumer)) == "text", "Private constant captured local.");
            Retained(linked, 10);
            Scalar(pin.Link(SyntaxTree.ParseGiveText(consumer)), 10);
            Reject(() => new GivePackage([imported], modules: [pin]));
        }
        Library(Number + Id, "Id(C)", "Id<int>(C)", "v11",
            "d34927bbfad89c9f607267e2538dc1f9b5b4a095de3e4c8788a17d5f51f4e19e");
        Library(ArrayDeclaration + First, "First(C)", "First<int>(C)", "v14",
            "b1012a6a35cbec6ecc0f4d451ee03e302b12ab75ec2eb867a424c055dee462f0");
        Library(Box + Id, "Id(C).value", "Id<Box>(C).value", "v11",
            "0e9501ab34a4df16a7fb118f20830a403289f1b4f1770098f910fa3d600b5240");

        var kit = GiveModule.Create("Kit", [Kit("public const int C=7;")]);
        byte[] Wrapper(string call) => GiveModule.CreateWithImports("Wrap",
            [new SourceText("namespace Wrap;import Kit;" + Id + "public int Read(){return " + call + ";}", "Wrap.gv")],
            [kit], new()).Write();
        Check(Hash(Wrapper("Id<int>(C)")) == "c9b299c04531e2a147f7c910361119b48fa393bb7790ebad6e78152e1f3f5e0c",
            "Explicit v22 dependency changed.");
        var wrapper = Wrapper("Id(C)");
        var dependency = kit.Write();
        var pins = GiveModule.ReadMany([(wrapper, Hash(wrapper)), (dependency, Hash(dependency))], new());
        var relabeled = Retag(wrapper, "v32", "v22");
        Reject(() => GiveModule.ReadMany([(relabeled, Hash(relabeled)), (dependency, Hash(dependency))], new()), "GV2127");
        var client = App("import Wrap;private const int C=3;", "C+Read()");
        Retained(new GivePackage([client], modules: pins), 10);
        Scalar(GiveModule.Link(SyntaxTree.ParseGiveText(client), pins), 10);

        var owner = GiveModule.Create("Kit", [Kit("public record Cost{int amount;}public const Cost C=Cost(7);")]);
        var field = App("import Kit;" + Id, "Id(C.amount)");
        Retained(new GivePackage([field], modules: [owner]), 7);
        Scalar(owner.Link(SyntaxTree.ParseGiveText(field)), 7);
        var whole = App("import Kit;" + Id, "Id(C).amount");
        Retained(new GivePackage([whole], modules: [owner]), 7);
        Check(owner.Link(SyntaxTree.ParseGiveText(whole)).Diagnostics.Any(d => d.Code == "GV2084"),
            "Scalar link lost the constant's owner.");
        Reject(() => GiveModule.Create("Kit", [Kit("public const int[] C=Append(int[](),7);")]), "GV4011");

        // A signature is type evidence only. Neither failed initialization nor budget exhaustion can disappear.
        void Invalid(string declaration, string code)
        {
            var file = App(declaration + Id, "Id(C)");
            Reject(() => new GivePackage([file]), code);
            Check(DataCompiler.BindGive(SyntaxTree.ParseGiveText(file)).Diagnostics.Any(d => d.Code == code),
                "Missing " + code + " for " + declaration);
        }
        Invalid("private const int C=D;private const int D=C;", "MS5110");
        Invalid("private const int C=false;", "MS5109");
        Invalid("private const int C=1/0;", "GV2015");
        Invalid("private const int C=Require(false,7);", "GV2015");
        Invalid("private const int C=Require(true,2147483647+1);", "GV2015");
        Compare("private const int C=if(false){Require(false,2147483647+1)}else{7};" + Id, "Id(C)", "int", 7);
        Invalid("private const int C=Missing;", "MS5105");
        Invalid(Number + Number, "MS5103");
        Invalid(Number + "private int Bad(int C){return Id(C);}", "MS5104");
        Reject(() => new GivePackage([App(Number + Id, "Id(C())")]), "GV2015");
        var effect = App("read int Fetch();private const int C=if(false){Fetch()}else{7};" + Id, "Id(C)");
        Reject(() => new GivePackage([effect]), "GV2015");
        var other = new SourceText("namespace Other;public const int C=8;", "Other.gv");
        var ambiguous = App("import Kit;import Other;" + Id, "Id(C)");
        Reject(() => new GivePackage([ambiguous, other], modules: [kit]));
        var forward = new SourceText(App(Id, "Id(C)").Text + Number, "App.gv");
        Retained(new GivePackage([forward]), 7);
        var exact = App(Number + Id, "Id(C)");
        var bounded = new GivePackage([exact], budget: new() { Constants = new(Slots: 1, OutputBytes: 4) });
        Retained(bounded, 7);
        foreach (var limit in new[] { new GiveConstantLimits(Slots: 0), new GiveConstantLimits(OutputBytes: 3) })
        {
            Reject(() => new GivePackage([exact], bounded, budget: new() { Constants = limit }), "GV2080");
            var limited = DataCompiler.BindGive(SyntaxTree.ParseGiveText(exact), GiveTextMode.Inline, false, limit);
            Check(limited.Diagnostics.Any(d => d.Code == "GV2080"), "Constant admission bypassed.");
        }
        Console.WriteLine($"Constant inference passed {checks} checks.");
    }
}
