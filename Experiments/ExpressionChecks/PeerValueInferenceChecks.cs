// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PeerValueInferenceChecks
{
    public static void Run()
    {
        int checks = 0;
        static SourceText File(string path, string text) => new(text, path);
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }
        var app = File("App.gv", "namespace App;import Lib;public int main(int n){return Read(n);}");
        var cases = new (string Label, string A, string B, string Explicit, Func<int, int> Expected)[]
        {
            ("peer array", "namespace Lib;private T First<T>(T[] xs){return xs[0];}" +
                "public int Read(int n){return First(Make());}",
                "namespace Lib;private int[] Make(){return Append(int[](),7);}",
                "First(Make())", _ => 7),
            ("peer scalar field", "namespace Lib;private T Id<T>(T x){return x;}" +
                "public int Read(int n){return Id(Make(n).value);}",
                "namespace Lib;private record Row{int value;}" +
                "private Row Make(int n){return Row(n+2);}",
                "Id(Make(n).value)", n => n+2),
            ("peer constructor", "namespace Lib;private T Id<T>(T x){return x;}" +
                "public int Read(int n){return Id(Row(n)).value;}",
                "namespace Lib;private record Row{int value;}",
                "Id(Row(n))", n => n),
            ("peer nominal result", "namespace Lib;private T Id<T>(T x){return x;}" +
                "public int Read(int n){return Id(Make(n)).value;}",
                "namespace Lib;private record Row{int value;}" +
                "private Row Make(int n){return Row(n+2);}",
                "Id(Make(n))", n => n+2)
        };
        int RunValue(byte[] image, int n, bool checkedMode)
        {
            var runner = new EntryRunner(EntryPackage.Read(image).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            return (int)(checkedMode ? runner.RunChecked([n]) : runner.Run([n]));
        }
        GiveModule? firstModule = null;
        GivePackage? firstPackage = null;
        foreach (var item in cases)
        {
            var a = File("LibA.gv", item.A);
            var b = File("LibB.gv", item.B);
            string actual = item.Label is "peer constructor" or "peer nominal result" ? "Row" : "int";
            var explicitA = File(a.Path, a.Text.Replace(item.Explicit,
                item.Explicit.Replace("Id(", "Id<" + actual + ">(", StringComparison.Ordinal)
                    .Replace("First(", "First<int>(", StringComparison.Ordinal), StringComparison.Ordinal));
            var module = GiveModule.Create("Lib", [a, b]);
            var explicitModule = GiveModule.Create("Lib", [explicitA, b]);
            byte[] moduleBytes = module.Write();
            Check(JsonDocument.Parse(moduleBytes).RootElement.GetProperty("schema").GetString() == "give.module.v31",
                item.Label + " missing inference schema");
            module = GiveModule.Read(moduleBytes, Hash(moduleBytes));
            byte[] direct = new GivePackage([app, a, b], entries: ["App.main"]).Model.Write();
            var pinnedPackage = new GivePackage([app], modules: [module], entries: ["App.main"]);
            byte[] pinned = pinnedPackage.Model.Write();
            byte[] explicitWire = new GivePackage([app], modules: [explicitModule], entries: ["App.main"]).Model.Write();
            Check(direct.SequenceEqual(pinned), item.Label + " source/pin wire mismatch");
            Check(pinned.SequenceEqual(explicitWire), item.Label + " omitted/explicit wire mismatch");
            var plan = GiveModule.Link(SyntaxTree.ParseGiveText(app), [module]).Plan().Scalar;
            var explicitPlan = GiveModule.Link(SyntaxTree.ParseGiveText(app), [explicitModule]).Plan().Scalar;
            Check(plan != null && explicitPlan != null && plan.Write() == explicitPlan.Write(),
                item.Label + " omitted/explicit scalar plan mismatch");
            var bound = plan ?? throw new Exception(item.Label + " missing scalar plan");
            foreach (int n in new[] { 0, 3 })
            {
                int expected = item.Expected(n);
                Check(Equals(ScalarRunner.RunChecked(bound, n), expected), item.Label + " scalar checked");
                Check(Equals(ScalarRunner.Run(bound, n), expected), item.Label + " scalar ordinary");
                Check(RunValue(pinned, n, true) == expected, item.Label + " retained checked");
                Check(RunValue(pinned, n, false) == expected, item.Label + " retained ordinary");
            }
            var movedA = File("MovedA.gv", a.Text);
            var movedB = File("MovedB.gv", b.Text);
            var movedModule = GiveModule.Create("Lib", [movedB, movedA]);
            byte[] movedDirect = new GivePackage([app, movedA, movedB], entries: ["App.main"]).Model.Write();
            byte[] movedPin = new GivePackage([app], modules: [movedModule], entries: ["App.main"]).Model.Write();
            Check(movedDirect.SequenceEqual(movedPin) && RunValue(movedPin, 3, true) == item.Expected(3),
                item.Label + " moved file changed binding");
            if (item.Label == "peer array") { firstModule = module; firstPackage = pinnedPackage; }
        }
        var old = firstModule ?? throw new Exception("missing peer array module");
        var before = firstPackage ?? throw new Exception("missing peer array package");
        var editedA = File("LibA.gv", cases[0].A);
        var editedB = File("LibB.gv", cases[0].B.Replace("Append(int[](),7)",
            "Append(int[](),9)", StringComparison.Ordinal));
        var changed = GiveModule.Create("Lib", [editedA, editedB]);
        byte[] cold = new GivePackage([app], modules: [changed], entries: ["App.main"]).Model.Write();
        byte[] warm = new GivePackage([app], previous: before,
            modules: [changed], entries: ["App.main"]).Model.Write();
        Check(cold.SequenceEqual(warm) && RunValue(warm, 3, true) == 9,
            "peer result edit reused old inferred actual or value");
        var editedApp = File(app.Path, app.Text.Replace("return Read(n);", "return Read(n)+1;",
            StringComparison.Ordinal));
        byte[] sourceCold = new GivePackage([editedApp], modules: [changed], entries: ["App.main"]).Model.Write();
        byte[] sourceWarm = new GivePackage([editedApp], previous: before,
            modules: [changed], entries: ["App.main"]).Model.Write();
        Check(sourceCold.SequenceEqual(sourceWarm) && RunValue(sourceWarm, 3, false) == 10,
            "peer source edit reused old package");
        Check(before.Model.Write().SequenceEqual(new GivePackage([app], modules: [old],
            entries: ["App.main"]).Model.Write()), "old peer package mutated after edits");

        var rowA = File("LibA.gv", cases[3].A);
        var rowB = File("LibB.gv", cases[3].B);
        var rowModule = GiveModule.Create("Lib", [rowA, rowB]);
        var shadow = File("App.gv", "namespace App;import Lib;" +
            "private record Row{int x;}private int[] Make(){return Append(int[](),100);}" +
            "public int main(int n){return Read(n)+Count(Make())+Row(n).x;}");
        byte[] shadowDirect = new GivePackage([shadow, rowA, rowB], entries: ["App.main"]).Model.Write();
        byte[] shadowPin = new GivePackage([shadow], modules: [rowModule], entries: ["App.main"]).Model.Write();
        Check(shadowDirect.SequenceEqual(shadowPin) && RunValue(shadowPin, 3, true) == 9 &&
            RunValue(shadowPin, 0, false) == 3, "client names captured peer Make or Row");
        foreach (string expression in new[] { "Make(n).value", "Row(n).value" })
        {
            var invisible = File("App.gv", "namespace App;import Lib;" +
                "public int main(int n){return " + expression + ";}");
            try { _ = new GivePackage([invisible], modules: [rowModule], entries: ["App.main"]); }
            catch (InvalidDataException error) when (error.Message.Contains("MS5106", StringComparison.Ordinal))
            { checks++; continue; }
            throw new Exception("Peer-private declaration leaked to client: " + expression);
        }
        string archived = Encoding.UTF8.GetString(firstModule.Write());
        string marker = "\"schema\":\"give.module.v31\"";
        Check(archived.Contains(marker, StringComparison.Ordinal), "inference marker missing from module");
        byte[] downgraded = Encoding.UTF8.GetBytes(archived.Replace(marker,
            "\"schema\":\"give.module.v27\"", StringComparison.Ordinal));
        try { _ = GiveModule.Read(downgraded, Hash(downgraded)); }
        catch (InvalidDataException error) when (error.Message.Contains("GV2127", StringComparison.Ordinal))
        { checks++; Console.WriteLine($"PASS {checks} peer value inference checks"); return; }
        throw new Exception("Old peer marker accepted new inferred calls");
    }
}
