// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GenericInferenceChecks
{
    private const string Helpers = "private T Id<T>(T x){return x;}" +
        "private T[] Copy<T>(T[] xs){T[] result=T[]();foreach(var item in xs){result=Append(result,item);}return result;}" +
        "private record Series<T>{T[] values;}" +
        "private T First<T>(Series<T> xs){return xs.values[0];}";
    private const string Library = "namespace Lib;" +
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
        void Refuse(Action action, string code, string label)
        {
            try { action(); }
            catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Accepted " + label);
        }
        void RunBoth(SourceText source, byte[] bytes, int expected, string label)
        {
            var bound = DataCompiler.BindGive(SyntaxTree.ParseGiveText(source)).Plan();
            var scalar = bound.Scalar ?? throw new Exception(label + ": " + string.Join("\n", bound.Diagnostics));
            var runner = new EntryRunner(EntryPackage.Read(bytes).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            var options = new IterationOptions(2);
            Check(Equals(ScalarRunner.RunChecked(scalar, 3, default, options), expected), label + " scalar checked");
            Check(Equals(ScalarRunner.Run(scalar, 3, default, options), expected), label + " scalar guided");
            Check(Equals(runner.RunChecked([3], default, options), expected), label + " retained checked");
            Check(Equals(runner.Run([3], default, options), expected), label + " retained guided");
        }
        void Local(string body, int expected, string label)
        {
            var source = new SourceText("namespace App;" + Helpers + body, label + ".gv");
            byte[] bytes = new GivePackage([source], entries: ["App.main"]).Model.Write();
            RunBoth(source, bytes, expected, label);
        }
        Local("public int main(int n){var local=n;return Id(local);}", 3, "var local");
        Local("public int main(int n){int local=n;return Id(local);}", 3, "typed local");
        Local("public int main(int n){return Id(n);}", 3, "parameter");
        Local("public int main(int n){return Id(3);}", 3, "literal");
        Local("private int Forward(int x){return Id(x);}public int main(int n){return Forward(n);}",
            3, "helper parameter");
        Local("private int Dormant(int x){return Id(x);}public int main(int n){return n;}",
            3, "dormant helper");
        Local("public int main(int n){int[] items=Append(int[](),n);var series=Series<int>(items);" +
            "var one=Id(n);var copied=Copy(items);var first=First(series);return one+copied[0]+first;}",
            9, "array and closed record formal");
        Local("private record Row{int x;}public int main(int n){" +
            "var primitive=Id(n);var record=Id<Row>(Row(n));return primitive+record.x;}",
            6, "primitive beside explicit nominal");

        var ambiguous = new SourceText("namespace App;private T[] Empty<T>(){return T[]();}" +
            "public int main(int n){return Count(Empty());}", "Ambiguous.gv");
        Refuse(() => new GivePackage([ambiguous], entries: ["App.main"]),
            "GV2084", "missing type evidence");
        var nominal = new SourceText("namespace App;" + Helpers +
            "private record Row{int x;}public int main(int n){return Id(Row(n)).x;}", "Nominal.gv");
        RunBoth(nominal, new GivePackage([nominal], entries: ["App.main"]).Model.Write(), 3,
            "projected nominal inference");
        var sameSpelling = new SourceText("namespace App;" + Helpers +
            "private record T{int x;}public int main(int n){return Id<int>(n);}", "SameSpelling.gv");
        Refuse(() => new GivePackage([sameSpelling], entries: ["App.main"]),
            "GV2085", "same-spelling local record and type parameter");
        var original = new SourceText("namespace App;" + Helpers +
            "public int main(int n){return Id(n);}", "Edit.gv");
        byte[] originalBytes = new GivePackage([original], entries: ["App.main"]).Model.Write();
        int call = original.Text.LastIndexOf("Id(n)", StringComparison.Ordinal);
        var edited = original.WithChanges([new TextChange(new TextSpan(call, 5), "Id()")]);
        Refuse(() => new GivePackage([edited], entries: ["App.main"]), "GV", "edited missing operand");
        Check(new GivePackage([original], entries: ["App.main"]).Model.Write().SequenceEqual(originalBytes),
            "prior snapshot changed after edit");

        var library = new SourceText(Library, "Lib.gv");
        byte[] image = GiveModule.Create("Lib", [library]).Write();
        var module = GiveModule.Read(image, Hash(image));
        var explicitApp = new SourceText("namespace App;import Lib;public int main(int n){" +
            "var items=Append(int[](),n);var series=Series<int>(items);" +
            "return Id<int>(n)+Copy<int>(items)[0]+First<int>(series);}", "Explicit.gv");
        byte[] direct = new GivePackage([explicitApp, library], entries: ["App.main"]).Model.Write();
        byte[] pinned = new GivePackage([explicitApp], modules: [module], entries: ["App.main"]).Model.Write();
        Check(direct.SequenceEqual(pinned), "explicit source/pin bytes changed");
        var explicitBound = GiveModule.Link(SyntaxTree.ParseGiveText(explicitApp), [module]).Plan();
        Check(explicitBound.Scalar != null && Equals(ScalarRunner.RunChecked(explicitBound.Scalar, 3), 9),
            "explicit scalar link");
        var importedImplicit = new SourceText(explicitApp.Text.Replace("Id<int>", "Id", StringComparison.Ordinal)
            .Replace("Copy<int>", "Copy", StringComparison.Ordinal).Replace("First<int>", "First", StringComparison.Ordinal),
            "ImportedImplicit.gv");
        Check(new GivePackage([importedImplicit], modules: [module], entries: ["App.main"]).Model.Write()
            .SequenceEqual(direct), "inferred imported calls changed retained plans");
        Check(GiveModule.Link(SyntaxTree.ParseGiveText(importedImplicit), [module]).Plan().Scalar?.Write() ==
            explicitBound.Scalar!.Write(), "inferred imported calls changed scalar plans");
        var conflict = new SourceText("namespace App;import Lib;private int Id(int x){return x+99;}" +
            "public int main(int n){return Id(n);}", "Conflict.gv");
        Refuse(() => new GivePackage([conflict], modules: [module], entries: ["App.main"]),
            "GV2086", "local imported-name conflict");
        Refuse(() => GiveModule.Read(image, new string('0', 64)), "", "stale module hash");

        var owner = new SourceText("namespace Data;public record Table<T>{private int[] keys;" +
            "private T[] values;}public Table<T> Pack<T>(int key,T[] values){" +
            "return Table<T>(Append(int[](),key),values);}public T ValueAt<T>(Table<T> table,int i){" +
            "return table.values[i];}", "Data.gv");
        var data = GiveModule.Create("Data", [owner]);
        var ownerCall = new SourceText("namespace App;import Data;public int main(int n){" +
            "var row=Pack<int>(n,Append(int[](),n));return ValueAt<int>(row,0);}", "OwnerCall.gv");
        var ownerPackage = new GivePackage([ownerCall], modules: [data], entries: ["App.main"]);
        var ownerRunner = new EntryRunner(ownerPackage.Model.Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        Check(Equals(ownerRunner.RunChecked([3]), 3), "explicit owner accessor");
        var implicitOwner = new SourceText(ownerCall.Text.Replace("ValueAt<int>", "ValueAt", StringComparison.Ordinal),
            "ImplicitOwner.gv");
        Check(new GivePackage([implicitOwner], modules: [data], entries: ["App.main"]).Model.Write()
            .SequenceEqual(ownerPackage.Model.Write()), "accessor changed with an inferred argument");
        var escape = new SourceText("namespace App;import Data;public int main(int n){" +
            "var row=Pack(n,Append(int[](),n));return row.values[0];}", "Escape.gv");
        Refuse(() => new GivePackage([escape], modules: [data], entries: ["App.main"]),
            "GV2090", "inference bypassed private field");
        Console.WriteLine($"PASS {checks} generic inference checks");
    }
}
