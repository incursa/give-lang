// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class RecordTransformChecks
{
    private const string Row = "public record Row{int key;int hidden;requires ValidRow;}" +
        "bool ValidRow(int key,int hidden){return key>=0&&hidden>=0;}";
    private const string Nested = "record Inner{int value;requires ValidInner;}" +
        "record Outer{Inner child;int unused;requires ValidOuter;}" +
        "bool ValidInner(int value){return value>=0;}" +
        "bool ValidOuter(Inner child,int unused){return unused>=0;}";

    public static void Run()
    {
        int checks = 0;
        static string Helpers(int count)
        {
            var source = new StringBuilder();
            for (int i = 0; i < count; i++)
                source.Append($"private int H{i}(int x){{return {(i == 0 ? "x" : $"H{i-1}(x)")};}}");
            return source.ToString();
        }
        GiveAnalysis Compile(string source)
        {
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "App.gv")));
            if (!analysis.Diagnostics.IsEmpty)
                throw new Exception(source + "\n" + string.Join("\n", analysis.Diagnostics));
            return analysis;
        }
        object Outcome(Func<object> run)
        {
            try { return run(); }
            catch (Exception error) when (ScalarRunner.Classify(error) is { } fault) { return fault; }
        }
        static string Print(object value) => value is ScalarFailure fault
            ? JsonSerializer.Serialize(fault.ToString()) : JsonSerializer.Serialize(ScalarJson.Publish(value));
        void Compare(string definitions, string signature, string smallBody, string largeBody,
            object? input, string expected)
        {
            string baseText = "namespace App;" + definitions;
            var small = Compile(baseText + "public " + signature + "{" + smallBody + "}");
            var large = Compile(baseText + Helpers(130) + "public " + signature + "{" + largeBody + "}");
            if (small.Scalar is not { } scalar || small.Transform != null ||
                large.Scalar != null || large.Transform is not { } transform ||
                transform.Write().Length == 0)
                throw new Exception("Wrong fallback for " + signature);
            if (transform.Version != TransformPlan.RecordSchema ||
                (scalar.InputLayout == null) != (transform.RecordInput == null) ||
                transform.Input != (scalar.InputLayout == null ? scalar.Input : transform.RecordInput))
                throw new Exception("Wrong v2 transform boundary for " + signature);
            checks++;
            scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            transform = TransformPlan.Read(transform.Write());
            var linked = transform.Package.Link([transform.Name], [])[transform.Name];
            var runner = new EntryRunner(linked, (_, _) => throw new Exception("Unexpected host call"));
            for (int mode = 0; mode < 2; mode++)
            {
                object original = Outcome(() => mode == 0 ? ScalarRunner.RunChecked(scalar, input) : ScalarRunner.Run(scalar, input));
                object retained = Outcome(() => mode == 0
                    ? runner.RunChecked(TransformArguments.Bind(transform, input))
                    : runner.Run(TransformArguments.Bind(transform, input)));
                if (Print(original) != expected || Print(original) != Print(retained))
                    throw new Exception($"{signature} mode={mode}: {Print(original)} / {Print(retained)}, expected {expected}");
                checks++;
            }
        }
        static PublishedRecord Value(string type, params (string Name, object Value)[] fields) =>
            new(type, fields.ToDictionary(x => x.Name, x => x.Value, StringComparer.Ordinal));
        var row = Value("Row", ("key", 4), ("hidden", 8));
        Compare(Row, "Row main(Row x)", "return Row(x.key+1,x.hidden);",
            "return Row(H129(x.key+1),x.hidden);", row,
            Print(Value("Row", ("key", 5), ("hidden", 8))));
        Compare(Row, "int main(Row x)", "return x.key+1;", "return H129(x.key+1);", row, "\"5\"");
        Compare(Row, "Row main(int n)", "return Row(n+1,8);",
            "return Row(H129(n+1),8);", 4, Print(Value("Row", ("key", 5), ("hidden", 8))));
        Compare(Row, "int main(Row x)", "return 42;", "return H129(42);", row, "\"42\"");
        Compare(Row, "int main(Row x)", "return 42;", "return H129(42);",
            Value("Row", ("key", 4), ("hidden", -1)), "\"Contract\"");
        Compare(Row, "int main(Row x)", "return 42;", "return H129(42);",
            Value("Wrong", ("key", 4), ("hidden", 8)), "\"InvalidValue\"");
        var outer = Value("Outer", ("child", Value("Inner", ("value", 4))), ("unused", 8));
        Compare(Nested, "Outer main(Outer x)", "return x;", "return Outer(Inner(H129(x.child.value)),x.unused);",
            outer, Print(outer));
        Compare(Nested, "int main(Outer x)", "return 7;", "return H129(7);",
            Value("Outer", ("child", Value("Inner", ("value", -1))), ("unused", 8)), "\"Contract\"");
        Compare(Nested, "int main(Outer x)", "return 7;", "return H129(7);",
            Value("Outer", ("child", Value("Inner", ("value", 4))), ("unused", -1)), "\"Contract\"");
        const string faults = "record Faults{int first;int second;}";
        Compare(faults, "Faults main(int n)", "return Faults(1/n,int[]()[0]);",
            "return Faults(H129(1/n),int[]()[0]);", 0, "\"DivisionByZero\"");
        Compare(faults, "Faults main(int n)", "return Faults(1/n,int[]()[0]);",
            "return Faults(H129(1/n),int[]()[0]);", 1, "\"Bounds\"");

        // An imported pure helper keeps its pin, owner and record boundary
        // after the same source crosses the scalar expansion limit.
        var helperSource = new SourceText("namespace Helpers;public int Bump(int x){return x+1;}", "Helpers.gv");
        var moduleBytes = GiveModule.Create("Helpers", [helperSource]).Write();
        var module = GiveModule.Read(moduleBytes, Convert.ToHexStringLower(SHA256.HashData(moduleBytes)));
        string appHead = "namespace App;import Helpers;" + Row;
        var smallSource = new SourceText(appHead + "public Row main(Row x){return Row(Bump(x.key),x.hidden);}", "App.gv");
        var largeSource = new SourceText(appHead + Helpers(130) +
            "public Row main(Row x){return Row(H129(Bump(x.key)),x.hidden);}", "App.gv");
        var linkedSmall = module.Link(SyntaxTree.ParseGiveText(smallSource)).Plan();
        var linkedLarge = module.Link(SyntaxTree.ParseGiveText(largeSource)).Plan();
        if (linkedSmall.Scalar is not { } linkedScalar || linkedLarge.Transform is not { } linkedTransform)
            throw new Exception("Pinned helper did not cross into record transform: " +
                string.Join(" ", linkedLarge.Diagnostics));
        var pinnedRunner = new EntryRunner(linkedTransform.Package.Link([linkedTransform.Name], [])[linkedTransform.Name],
            (_, _) => throw new Exception("Unexpected host call"));
        var pinnedExpected = Print(ScalarRunner.RunChecked(linkedScalar, row));
        var pinnedActual = Print(pinnedRunner.RunChecked(TransformArguments.Bind(linkedTransform, row)));
        if (pinnedExpected != pinnedActual || pinnedActual != Print(Value("Row", ("key", 5), ("hidden", 8))))
            throw new Exception("Pinned record result differs");
        checks++;
        var oldTransform = Compile("namespace App;" + Helpers(130) +
            "public int main(int n){return H129(n);}").Transform;
        if (oldTransform is not { Version: TransformPlan.Schema } || oldTransform.RecordInput != null)
            throw new Exception("Existing scalar transform changed version");
        var oldWire = oldTransform.Write();
        var oldRead = TransformPlan.Read(oldWire);
        if (!oldWire.SequenceEqual(oldRead.Write())) throw new Exception("Existing transform changed bytes");
        var oldRunner = new EntryRunner(oldRead.Package.Link([oldRead.Name], [])[oldRead.Name],
            (_, _) => throw new Exception("Unexpected host call"));
        if (!Equals(oldRunner.RunChecked(TransformArguments.Bind(oldRead, 9)), 9))
            throw new Exception("Existing scalar transform changed result");
        checks += 2;

        // A package cannot leak a private record through a public signature.
        var privateEscape = new SourceText("namespace App;private record Secret{int n;}" +
            "public Secret main(Secret x){return x;}", "Escape.gv");
        bool rejected = false;
        try { _ = new GivePackage([privateEscape], entries: ["App.main"]); }
        catch (InvalidDataException error) when (error.Message.Contains("GV4011", StringComparison.Ordinal))
        { rejected = true; }
        if (!rejected) throw new Exception("Private record escaped through package");
        checks++;
        var read = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(
            "namespace App;read int Fetch();public int main(){return Fetch();}", "Effect.gv")));
        if (read.Scalar != null || read.Transform != null || !read.Diagnostics.Any(d => d.Code == "GV4012"))
            throw new Exception("Standalone host effect admitted");
        checks++;
        Console.WriteLine($"PASS {checks} record transform checks");
    }
}
