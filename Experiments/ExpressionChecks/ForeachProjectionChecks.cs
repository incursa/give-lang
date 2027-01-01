// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ForeachProjectionChecks
{
    private const string Ordinary = "namespace Lib;public int Offset(int n){return n+3;}";
    private const string Local =
        "private int[] MakePair(int a,int b){return Append(Append(int[](),Offset(a)-3),b);}" +
        "private int TakeFirst(int[] xs){foreach(var x in xs){return x;}return -1;}" +
        "private int TakeLast(int[] xs){var last=-1;foreach(var x in xs){last=x;}return last;}" +
        "private int[] CloneValues(int[] xs){var copy=int[]();foreach(var x in xs){copy=Append(copy,x);}return copy;}";
    private const string Generic = "namespace Lists;" +
        "public record Series<T>{T[] values;}" +
        "public T First<T>(Series<T> xs,T seed){foreach(var item in xs.values){return item;}return seed;}" +
        "public T Last<T>(Series<T> xs,T seed){T result=seed;T[] alias=xs.values;" +
        "foreach(var item in alias){result=item;}return result;}";

    public static void Run()
    {
        int checks = 0;
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }
        void RefuseVersion(Action read, string label)
        {
            try { read(); }
            catch (InvalidDataException error) when (error.Message.Contains("GV2124", StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Old module version accepted " + label);
        }
        static object Outcome(Func<object> run)
        {
            try { return run(); }
            catch (Exception error) when (ScalarRunner.Classify(error) is { } fault) { return fault; }
        }
        void Observe(Func<IterationOptions, object> run, object expected, int visits, string label)
        {
            int seen = 0;
            var options = new IterationOptions(visits, step =>
            { if (step.Phase == IterationPhase.Visit) seen++; });
            object value = Outcome(() => run(options));
            Check(Equals(value, expected) && seen == visits,
                $"{label}: expected {expected}/{visits}, got {value}/{seen}");
        }
        void Compare(SourceText library, GiveModule module, string imports, string body,
            (int Input, object Result, int Visits)[] cases)
        {
            var app = new SourceText("namespace App;import " + imports + ";" + body, "App.gv");
            byte[] sourceBytes = new GivePackage([app, library], entries: ["App.main"]).Model.Write();
            byte[] pinnedBytes = new GivePackage([app], modules: [module], entries: ["App.main"]).Model.Write();
            Check(sourceBytes.SequenceEqual(pinnedBytes), "Source and pinned package differ: " + body);
            var binding = GiveModule.Link(SyntaxTree.ParseGiveText(app), [module]).Plan();
            var scalar = binding.Scalar ?? throw new Exception(body + "\n" + string.Join("\n", binding.Diagnostics));
            var direct = new EntryRunner(EntryPackage.Read(sourceBytes).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            var pinned = new EntryRunner(EntryPackage.Read(pinnedBytes).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            foreach (var (input, result, visits) in cases)
            {
                Observe(options => ScalarRunner.RunChecked(scalar, input, default, options),
                    result, visits, "scalar checked");
                Observe(options => ScalarRunner.Run(scalar, input, default, options),
                    result, visits, "scalar guided");
                foreach (var (runner, path) in new[] { (direct, "direct"), (pinned, "pinned") })
                {
                    Observe(options => runner.RunChecked([input], default, options),
                        result, visits, path + " checked");
                    Observe(options => runner.Run([input], default, options),
                        result, visits, path + " guided");
                }
            }
        }
        var ordinarySource = new SourceText(Ordinary, "Lib.gv");
        var ordinaryImage = GiveModule.Create("Lib", [ordinarySource]).Write();
        var ordinary = GiveModule.Read(ordinaryImage, Hash(ordinaryImage));
        void CompareOrdinary(string body, (int Input, object Result, int Visits)[] cases) =>
            Compare(ordinarySource, ordinary, "Lib", Local + body, cases);
        const string records = "private record Inner{int[] values;}private record Box{Inner inner;}";
        CompareOrdinary(
            "public int main(int n){return TakeFirst(MakePair(n,n+2));}",
            [(0, 0, 1), (7, 7, 1)]);
        CompareOrdinary(
            "public int main(int n){return TakeLast(MakePair(n+2,n));}",
            [(0, 0, 2), (7, 7, 2)]);
        CompareOrdinary(
            "public int main(int n){return TakeFirst(CloneValues(MakePair(n,n+2)));}",
            [(0, 0, 3), (7, 7, 3)]);
        CompareOrdinary(records +
            "public int main(int n){var box=Box(Inner(MakePair(n,n+2)));var z=0;" +
            "foreach(var item in box.inner.values){z=z+item;}return z;}",
            [(0, 2, 2), (7, 16, 2)]);
        CompareOrdinary(records +
            "public int main(int n){var box=Box(Inner(MakePair(n,n+2)));var saved=box.inner.values;" +
            "box=Box(Inner(MakePair(99,100)));return TakeLast(saved);}",
            [(0, 2, 2), (7, 9, 2)]);
        CompareOrdinary(records +
            "public int main(int n){var box=Box(Inner(MakePair(n,n+2)));var saved=box.inner.values;" +
            "box=Box(Inner(MakePair(99,100)));return TakeFirst(CloneValues(saved));}",
            [(0, 0, 3), (7, 7, 3)]);
        CompareOrdinary(
            "public int main(int n){if(n>0){return TakeFirst(MakePair(n,n+2));}return 31;}",
            [(0, 31, 0), (7, 7, 1)]);
        CompareOrdinary(
            "public int main(int n){var a=MakePair(n,n+2);var b=MakePair(n+3,n+4);" +
            "return TakeFirst(b)+TakeLast(a);}",
            [(0, 5, 3), (7, 19, 3)]);
        CompareOrdinary(
            "public int main(int n){if(n>0){return TakeLast(MakePair(1/(n-1),5));}return 31;}",
            [(0, 31, 0), (1, ScalarFailure.DivisionByZero, 0), (2, 5, 2)]);

        var genericSource = new SourceText(Generic, "Lists.gv");
        var genericImage = GiveModule.Create("Lists", [genericSource]).Write();
        Check(JsonDocument.Parse(genericImage).RootElement.GetProperty("schema").GetString() == "give.module.v25",
            "Projected generic source version");
        var generic = GiveModule.Read(genericImage, Hash(genericImage));
        byte[] oldProjection = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(genericImage)
            .Replace("give.module.v25", "give.module.v23", StringComparison.Ordinal));
        RefuseVersion(() => GiveModule.Read(oldProjection, Hash(oldProjection)), "projected foreach");
        Compare(genericSource, generic, "Lists",
            "public int main(int n){var xs=Series<int>(Append(Append(int[](),n),n+2));" +
            "return First<int>(xs,0);}", [(0, 0, 1), (7, 7, 1)]);
        Compare(genericSource, generic, "Lists",
            "public int main(int n){var xs=Series<int>(Append(Append(int[](),n),n+2));" +
            "return Last<int>(xs,0);}", [(0, 2, 2), (7, 9, 2)]);

        var bridgeSource = new SourceText("namespace Bridge;import Lib;" +
            "private record Series<T>{T[] values;}" +
            "private T First<T>(Series<T> xs,T seed){foreach(var item in xs.values){return item;}return seed;}" +
            "public int Run(int n){var xs=Series<int>(Append(int[](),Offset(n)-3));return First<int>(xs,0);}",
            "Bridge.gv");
        var bridge = GiveModule.CreateWithImports("Bridge", [bridgeSource], [ordinary], new());
        byte[] bridgeImage = bridge.Write();
        Check(JsonDocument.Parse(bridgeImage).RootElement.GetProperty("schema").GetString() == "give.module.v26",
            "Projected generic dependency version");
        Check(bridge.Dependencies.Length == 1 && bridge.Dependencies[0].Sha256 == Hash(ordinaryImage),
            "Projected dependency pin");
        byte[] oldBridge = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bridgeImage)
            .Replace("give.module.v26", "give.module.v24", StringComparison.Ordinal));
        RefuseVersion(() => GiveModule.ReadMany([(oldBridge, Hash(oldBridge)),
            (ordinaryImage, Hash(ordinaryImage))], new()), "projected dependency");
        var bridgeApp = new SourceText("namespace App;import Bridge;public int main(int n){return Run(n);}",
            "BridgeApp.gv");
        byte[] bridgeSourcePackage = new GivePackage([bridgeApp, bridgeSource, ordinarySource],
            entries: ["App.main"]).Model.Write();
        byte[] bridgePinnedPackage = new GivePackage([bridgeApp], modules: [bridge, ordinary],
            entries: ["App.main"]).Model.Write();
        Check(bridgeSourcePackage.SequenceEqual(bridgePinnedPackage), "Projected dependency changed when pinned");
        var bridgeLink = bridge.LinkWithImports(SyntaxTree.ParseGiveText(bridgeApp), [ordinary], new()).Plan();
        var bridgeScalar = bridgeLink.Scalar ?? throw new Exception(string.Join("\n", bridgeLink.Diagnostics));
        var bridgeRunner = new EntryRunner(EntryPackage.Read(bridgePinnedPackage).Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        foreach (int n in new[] { 0, 7 })
        {
            Observe(options => ScalarRunner.RunChecked(bridgeScalar, n, default, options),
                n, 1, "v26 scalar checked");
            Observe(options => ScalarRunner.Run(bridgeScalar, n, default, options),
                n, 1, "v26 scalar guided");
            Observe(options => bridgeRunner.RunChecked([n], default, options),
                n, 1, "v26 pinned checked");
            Observe(options => bridgeRunner.Run([n], default, options),
                n, 1, "v26 pinned guided");
        }
        void Invalid(string body, string code)
        {
            var source = new SourceText("namespace App;" + records + "public int main(int n){" + body + "}", "Bad.gv");
            var binding = DataCompiler.BindGive(SyntaxTree.ParseGiveText(source)).Plan();
            Check(binding.Scalar == null && binding.Diagnostics.Any(d => d.Code == code),
                "Expected " + code + ": " + body);
            try { _ = new GivePackage([source], entries: ["App.main"]); }
            catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Malformed foreach packaged: " + body);
        }
        Invalid("var box=Box(Inner(Append(int[](),n)));var z=0;" +
            "foreach(char item in box.inner.values){z=z+1;}return z;", "GV2034");
        Invalid("var box=Box(Inner(Append(int[](),n)));var z=0;" +
            "foreach(var item in box.inner.values){z=z+item;}return item;", "MS5105");
        Console.WriteLine($"PASS {checks} foreach projection checks");
    }
}
