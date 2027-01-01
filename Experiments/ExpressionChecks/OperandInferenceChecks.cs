// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class OperandInferenceChecks
{
    private const string PrivateId = "private T Id<T>(T x){return x;}";
    private const string Kit = "namespace Kit;public T Id<T>(T x){return x;}";
    private const string Data = "namespace Data;public int Get(int n){return n+1;}" +
        "public record Row{int value;}public Row Make(int n){return Row(n+2);}";

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }
        var kit = new SourceText(Kit, "Kit.gv");
        var data = new SourceText(Data, "Data.gv");
        var kitModule = GiveModule.Create("Kit", [kit]);
        var dataModule = GiveModule.Create("Data", [data]);
        var cases = new (string Label, string Decls, string Body, bool Imported, string Type,
            (object Input, int Result, int Visits)[] Values)[]
        {
            ("binary", PrivateId, "public int main(int n){return Id(n+1);}", false, "int",
                [(0, 1, 0), (3, 4, 0)]),
            ("local ordinary", PrivateId + "private int Get(int n){return n+1;}",
                "public int main(int n){return Id(Get(n));}", false, "int",
                [(0, 1, 0), (3, 4, 0)]),
            ("imported ordinary", "import Kit;import Data;",
                "public int main(int n){return Id(Get(n));}", true, "int",
                [(0, 1, 0), (3, 4, 0)]),
            ("imported public field", "import Kit;import Data;",
                "public int main(int n){return Id(Make(n).value);}", true, "int",
                [(0, 2, 0), (3, 5, 0)]),
            ("length", PrivateId, "public int main(text s){return Id(Length(s));}", false, "int",
                [("A", 1, 0), ("AB", 2, 0)]),
            ("utf8 index", PrivateId, "public int main(text s){return Id(Utf8(s)[0]);}", false, "int",
                [("A", 65, 0), ("AB", 65, 0)]),
            ("utf8 foreach", PrivateId,
                "public int main(text s){var sum=0;foreach(var x in Utf8(s)){sum+=Id(x);}return sum;}",
                false, "int", [("A", 65, 1), ("AB", 131, 2)]),
            ("text foreach", PrivateId,
                "public int main(text s){var sum=0;foreach(var x in s){sum+=(int)Id(x);}return sum;}",
                false, "char", [("A", 65, 1), ("AB", 131, 2)])
        };
        void Observe(Func<IterationOptions, object> run, int expected, int visits, string label)
        {
            int seen = 0;
            var options = new IterationOptions(8, e => { if (e.Phase == IterationPhase.Visit) seen++; });
            object result = run(options);
            Check(Equals(result, expected) && seen == visits,
                $"{label}: got {result}/{seen}, expected {expected}/{visits}");
        }
        foreach (var item in cases)
        {
            string source = "namespace App;" + item.Decls + item.Body;
            var app = new SourceText(source, item.Label + ".gv");
            var explicitApp = new SourceText(source.Replace("Id(", "Id<" + item.Type + ">(",
                StringComparison.Ordinal), app.Path);
            var tree = SyntaxTree.ParseGiveText(app);
            Check(tree.ToFullString() == app.Text && tree.Root.DescendantNodes().OfType<InvocationSyntax>()
                .Any(c => c.Name.Text == "Id" && c.TypeArgument == null), item.Label + " source syntax changed");
            byte[] omitted = item.Imported
                ? new GivePackage([app], modules: [kitModule, dataModule], entries: ["App.main"]).Model.Write()
                : new GivePackage([app], entries: ["App.main"]).Model.Write();
            byte[] explicitWire = item.Imported
                ? new GivePackage([explicitApp], modules: [kitModule, dataModule], entries: ["App.main"]).Model.Write()
                : new GivePackage([explicitApp], entries: ["App.main"]).Model.Write();
            Check(omitted.SequenceEqual(explicitWire), item.Label + " explicit/omitted wire mismatch");
            if (item.Imported)
                Check(omitted.SequenceEqual(new GivePackage([app, kit, data],
                    entries: ["App.main"]).Model.Write()), item.Label + " source/pin mismatch");
            var plan = item.Imported ? GiveModule.Link(tree, [kitModule, dataModule]).Plan().Scalar
                : DataCompiler.BindGive(tree).Plan().Scalar;
            var explicitPlan = item.Imported
                ? GiveModule.Link(SyntaxTree.ParseGiveText(explicitApp), [kitModule, dataModule]).Plan().Scalar
                : DataCompiler.BindGive(SyntaxTree.ParseGiveText(explicitApp)).Plan().Scalar;
            Check(plan != null && explicitPlan != null && plan.Write() == explicitPlan.Write(),
                item.Label + " scalar plan mismatch");
            var bound = plan ?? throw new Exception(item.Label + " missing scalar plan");
            var runner = new EntryRunner(EntryPackage.Read(omitted).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            foreach (var (input, result, visits) in item.Values)
            {
                Observe(o => ScalarRunner.RunChecked(bound, input, default, o), result, visits,
                    item.Label + " scalar checked");
                Observe(o => ScalarRunner.Run(bound, input, default, o), result, visits,
                    item.Label + " scalar ordinary");
                Observe(o => runner.RunChecked([input], default, o), result, visits,
                    item.Label + " package checked");
                Observe(o => runner.Run([input], default, o), result, visits,
                    item.Label + " package ordinary");
            }
        }
        var oldApp = new SourceText("namespace App;import Kit;import Data;" +
            "public int main(int n){return Id(Get(n));}", "Edit.gv");
        var before = new GivePackage([oldApp], modules: [kitModule, dataModule], entries: ["App.main"]);
        var edited = new SourceText(oldApp.Text.Replace("Get(n)", "Get(n+1)", StringComparison.Ordinal), oldApp.Path);
        var cold = new GivePackage([edited], modules: [kitModule, dataModule], entries: ["App.main"]);
        var warm = new GivePackage([edited], previous: before,
            modules: [kitModule, dataModule], entries: ["App.main"]);
        Check(cold.Model.Write().SequenceEqual(warm.Model.Write()), "edited operand reused stale plan");
        var editedRunner = new EntryRunner(EntryPackage.Read(warm.Model.Write()).Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        Check(Equals(editedRunner.RunChecked([3]), 5), "edited operand value");
        var changedData = GiveModule.Create("Data", [new SourceText(Data.Replace("return n+1", "return n+2",
            StringComparison.Ordinal), "Data.gv")]);
        var changedCold = new GivePackage([oldApp], modules: [kitModule, changedData], entries: ["App.main"]);
        var changedWarm = new GivePackage([oldApp], previous: before,
            modules: [kitModule, changedData], entries: ["App.main"]);
        Check(changedCold.Model.Write().SequenceEqual(changedWarm.Model.Write()), "edited module reused stale result");
        var changedRunner = new EntryRunner(EntryPackage.Read(changedWarm.Model.Write()).Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        Check(Equals(changedRunner.Run([3]), 5), "edited module value");
        Check(before.Model.Write().SequenceEqual(new GivePackage([oldApp],
            modules: [kitModule, dataModule], entries: ["App.main"]).Model.Write()), "prior snapshot changed");
        var textData = GiveModule.Create("Data", [new SourceText(Data.Replace(
            "public int Get(int n){return n+1;}",
            "public text Get(int n){return FormatInt(n+1);}", StringComparison.Ordinal), "Data.gv")]);
        string ChangedError(GivePackage? prior)
        {
            try { _ = new GivePackage([oldApp], previous: prior,
                modules: [kitModule, textData], entries: ["App.main"]); }
            catch (InvalidDataException error)
            {
                string head = error.Message.Split('\n')[0];
                Check(head.Contains("MS5109", StringComparison.Ordinal), "changed Get type: " + head);
                return head;
            }
            throw new Exception("Changed Get return type was accepted as int");
        }
        Check(ChangedError(null) == ChangedError(before), "changed Get diagnostic moved on warm rebind");
        var textApp = new SourceText(oldApp.Text.Replace("return Id(Get(n));",
            "return Length(Id(Get(n)));", StringComparison.Ordinal), oldApp.Path);
        byte[] textCold = new GivePackage([textApp], modules: [kitModule, textData],
            entries: ["App.main"]).Model.Write();
        byte[] textWarm = new GivePackage([textApp], previous: before,
            modules: [kitModule, textData], entries: ["App.main"]).Model.Write();
        Check(textCold.SequenceEqual(textWarm), "changed Get type reused stale inferred actual");
        var textRunner = new EntryRunner(EntryPackage.Read(textWarm).Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        Check(Equals(textRunner.RunChecked([3]), 1), "changed Get text result");
        void Refuse(string body, string code, string label)
        {
            var app = new SourceText("namespace App;import Kit;import Data;" + body, label + ".gv");
            try { _ = new GivePackage([app], modules: [kitModule, dataModule], entries: ["App.main"]); }
            catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Accepted " + label);
        }
        Refuse("public int main(int n){var Get=1;return Id(Get(n));}",
            "MS5104", "shadowed ordinary Get");
        Refuse("public int main(int n){var Id=1;return Id(Get(n));}",
            "MS5104", "shadowed generic Id");
        byte[]? inferredRow = null;
        foreach (string id in new[] { "Id", "Id<Row>" })
        {
            string body = "public int main(int n){var row=" + id + "(Make(n));return row.value;}";
            var app = new SourceText("namespace App;import Kit;import Data;" + body, "Row.gv");
            var wire = new GivePackage([app], modules: [kitModule, dataModule], entries: ["App.main"]).Model.Write();
            inferredRow ??= wire;
            Check(wire.SequenceEqual(inferredRow), "Foreign constructor inference changed the model.");
            var receiver = new EntryRunner(EntryPackage.Read(wire).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            Check(Equals(receiver.RunChecked([3]), 5) && Equals(receiver.Run([3]), 5), "Wrong foreign operand.");
            Refuse("read int Rate(int n);" + body, "GV2084", "whole Row in read package via " + id);
        }
        void Reject(Func<GivePackage> build, string? code, string label)
        {
            try { _ = build(); }
            catch (InvalidDataException error) when (code == null ||
                error.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Accepted " + label);
        }
        var duplicateId = GiveModule.Create("Data", [new SourceText(Data +
            "public int Id(int n){return n+10;}", "Data.gv")]);
        var duplicateApp = new SourceText("namespace App;import Kit;import Data;" +
            "public int main(int n){return Id(n+1);}", "DuplicateId.gv");
        Reject(() => new GivePackage([duplicateApp], modules: [kitModule, duplicateId],
            entries: ["App.main"]), "GV2085", "duplicate unqualified Id");
        var other = GiveModule.Create("Other", [new SourceText("namespace Other;" +
            "public int Get(int n){return n+7;}", "Other.gv")]);
        var duplicateGet = new SourceText("namespace App;import Kit;import Data;import Other;" +
            "public int main(int n){return Id(Get(n));}", "DuplicateGet.gv");
        Reject(() => new GivePackage([duplicateGet], modules: [kitModule, dataModule, other],
            entries: ["App.main"]), null, "duplicate unqualified Get operand");
        Console.WriteLine($"PASS {checks} operand inference checks");
    }
}
