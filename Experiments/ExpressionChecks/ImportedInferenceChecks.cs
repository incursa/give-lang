// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ImportedInferenceChecks
{
    private const string Library = "namespace Kit;" +
        "public T Id<T>(T x){return x;}" +
        "public T[] Copy<T>(T[] xs){T[] result=T[]();foreach(var item in xs){result=Append(result,item);}return result;}" +
        "public record Series<T>{T[] values;}" +
        "public T First<T>(Series<T> xs){return xs.values[0];}";

    public static void Run()
    {
        int checks = 0;
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }
        void Refuse(Action action, string label, string? code = null)
        {
            try { action(); }
            catch (InvalidDataException error) when (code == null ||
                error.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Accepted " + label);
        }
        var library = new SourceText(Library, "Kit.gv");
        byte[] image = GiveModule.Create("Kit", [library]).Write();
        var module = GiveModule.Read(image, Hash(image));
        SourceText App(string body, string label) =>
            new("namespace App;import Kit;" + body, label + ".gv");
        void Compare(string body, Func<int, int> expected, string label)
        {
            var app = App(body, label);
            byte[] direct = new GivePackage([app, library], entries: ["App.main"]).Model.Write();
            byte[] pinned = new GivePackage([app], modules: [module], entries: ["App.main"]).Model.Write();
            Check(direct.SequenceEqual(pinned), label + " source/pin bytes");
            var bound = GiveModule.Link(SyntaxTree.ParseGiveText(app), [module]).Plan();
            var scalar = bound.Scalar ?? throw new Exception(label + ": " + string.Join("\n", bound.Diagnostics));
            var retained = EntryPackage.Read(pinned).Link(["App.main"], [])["App.main"];
            var warm = new EntryRunner(retained, (_, _) => throw new Exception("Unexpected host call"));
            foreach (int n in new[] { 0, 3 })
            {
                int answer = expected(n);
                var options = new IterationOptions(2);
                Check(Equals(ScalarRunner.RunChecked(scalar, n, default, options), answer), label + " scalar checked");
                Check(Equals(ScalarRunner.Run(scalar, n, default, options), answer), label + " scalar guided");
                var cold = new EntryRunner(retained, (_, _) => throw new Exception("Unexpected host call"));
                Check(Equals(cold.RunChecked([n], default, options), answer), label + " cold checked");
                Check(Equals(cold.Run([n], default, options), answer), label + " cold guided");
                Check(Equals(warm.RunChecked([n], default, options), answer), label + " warm checked");
                Check(Equals(warm.Run([n], default, options), answer), label + " warm guided");
            }
        }
        void Equivalent(string implicitBody, string explicitBody, string label)
        {
            var inferred = App(implicitBody, label);
            var explicitSource = App(explicitBody, label);
            var inferredBytes = new GivePackage([inferred], modules: [module], entries: ["App.main"]).Model.Write();
            var explicitBytes = new GivePackage([explicitSource], modules: [module], entries: ["App.main"]).Model.Write();
            Check(inferredBytes.SequenceEqual(explicitBytes), label + " explicit/inferred retained bytes");
            var inferredPlan = GiveModule.Link(SyntaxTree.ParseGiveText(inferred), [module]).Plan().Scalar;
            var explicitPlan = GiveModule.Link(SyntaxTree.ParseGiveText(explicitSource), [module]).Plan().Scalar;
            Check(inferredPlan != null && explicitPlan != null &&
                inferredPlan.Write() == explicitPlan.Write(), label + " explicit/inferred scalar plan");
        }
        Compare("public int main(int n){return Id<int>(n);}", n => n, "explicit unary");
        Compare("public int main(int n){return Id(n);}", n => n, "inferred unary");
        Compare("public int main(int n){int[] items=Append(int[](),n);" +
            "var series=Series<int>(items);" +
            "return Id(n)+Copy(items)[0]+First(series);}", n => 3*n, "inferred expression and closed formals");
        Compare("private record Row{int value;}public int main(int n){" +
            "var rows=Append(Row[](),Row(n));var series=Series<Row>(rows);" +
            "var first=First(series);return first.value;}", n => n, "client-owned nominal");
        Compare("private record Row{int value;}public int main(int n){" +
            "var item=Id(Row(n));return item.value;}", n => n, "erased client record result");
        Compare("private record Row{int value;}public int main(int n){" +
            "Row[] rows=Append(Row[](),Row(n));var copied=Copy(rows);return copied[0].value;}",
            n => n, "client-owned nominal array");
        Equivalent("public int main(int n){return Id(n);}",
            "public int main(int n){return Id<int>(n);}", "unary equivalence");
        Equivalent("private record Row{int value;}public int main(int n){" +
            "var item=Id(Row(n));return item.value;}",
            "private record Row{int value;}public int main(int n){" +
            "var item=Id<Row>(Row(n));return item.value;}", "record equivalence");
        Equivalent("public int main(int n){int[] xs=Append(int[](),n);var result=Copy(xs);return result[0];}",
            "public int main(int n){int[] xs=Append(int[](),n);var result=Copy<int>(xs);return result[0];}",
            "array equivalence");

        var hidden = new SourceText("namespace Spare;private T Hidden<T>(T x){return x;}" +
            "public int Touch(int n){return Hidden<int>(n);}", "Spare.gv");
        var spare = GiveModule.Create("Spare", [hidden]);
        var hiddenCall = new SourceText("namespace App;import Spare;" +
            "public int main(int n){return Hidden(n);}", "Hidden.gv");
        Refuse(() => new GivePackage([hiddenCall], modules: [spare], entries: ["App.main"]),
            "hidden-only ordinary import", "MS5106");
        var wrongShape = App("private record Other<T>{T[] values;}" +
            "public int main(int n){var item=Other<int>(Append(int[](),n));return First(item);}",
            "WrongShape");
        Refuse(() => new GivePackage([wrongShape, library], entries: ["App.main"]),
            "conflicting generic record evidence", "GV2084");
        var competing = new SourceText("namespace Other;public T Id<T>(T x){return x;}", "Other.gv");
        var ambiguity = new SourceText("namespace App;import Kit;import Other;" +
            "public int main(int n){return Id(n);}", "AmbiguousImport.gv");
        Refuse(() => new GivePackage([ambiguity, library, competing], entries: ["App.main"]),
            "ambiguous direct templates", "GV2086");
        var noEvidence = App("private T[] Empty<T>(){return T[]();}" +
            "public int main(int n){return Count(Empty());}", "NoEvidence");
        Refuse(() => new GivePackage([noEvidence], modules: [module], entries: ["App.main"]),
            "no type evidence", "GV2084");
        Refuse(() => GiveModule.Read(image, new string('0', 64)), "stale module pin");
        var revised = new SourceText("namespace Kit;public T Id<T>(T[] xs){return xs[0];}", "Kit.gv");
        var changed = GiveModule.Create("Kit", [revised]);
        var changedApp = App("public int main(int n){return Id(n);}", "Changed");
        var oldPackage = new GivePackage([changedApp], modules: [module], entries: ["App.main"]);
        Refuse(() => new GivePackage([changedApp],
            modules: [changed], entries: ["App.main"]),
            "changed public name with incompatible formal", "GV2084");
        Refuse(() => new GivePackage([changedApp], previous: oldPackage,
            modules: [changed], entries: ["App.main"]),
            "warm package reused stale inferred signature", "GV2084");
        Console.WriteLine($"PASS {checks} imported inference checks");
    }
}
