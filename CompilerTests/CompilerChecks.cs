// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

internal static class CompilerChecks
{
    public static void Test()
    {
        int schedules = 0, files = 0;
        foreach (var file in Directory.GetFiles("examples/text", "*.msf").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            string json = name == "sample" ? "sample.json" : $"examples/{name}.json";
            var original = Input.Read(json);
            var text = Input.Read(file);
            Validation.CheckTranslation(original.Source, text.Graph);
            foreach (var node in text.Graph.Nodes)
                Require(text.Locations!.ContainsKey(node.Location), $"Missing source span {node.Location}");
            foreach (var faults in Validation.FaultSets(original.Graph, original.Graph.Nodes.Length))
            {
                var expected = Reference.Evaluate(original.Source, faults);
                Require(Simulator.Visit(text.Graph, faults, 10000, run =>
                {
                    schedules++;
                    Require(Compare.Equal(expected, run.Observation), $"Text differs from JSON in {file}");
                    return true;
                }), "Truncated frontend exercise");
            }
            files++;
        }
        Require(files >= 10, "Missing paired examples");
        Console.WriteLine($"PASS {files} text/JSON pairs, {schedules} schedules");

        var broken = SyntaxTree.ParseText("/* 😄 */ fn main() { let y = ?; return {}; }\r\n// trailing");
        Require(broken.ToFullString() == broken.SourceText.Text, "Lossy recovery");
        for (int i = 0; i < broken.SourceText.Text.Length; i++)
        {
            var owner = broken.FindToken(i).FullSpan;
            Require(owner.Start <= i && i < owner.End, "Token ownership gap");
        }
        Require(broken.FindToken(broken.SourceText.Text.Length).Kind == TokenKind.EndOfFile, "Missing EOF");
        var failed = new Compilation(broken).Emit();
        Require(!failed.Success && failed.Graph == null && failed.Source == null &&
            failed.Diagnostics.Count(d => d.Code == "MS1001") == 1, "Invalid input reached binding");

        var sample = new Compilation(SyntaxTree.ParseText(File.ReadAllText("examples/text/sample.msf")));
        var once = sample.Emit();
        var reordered = once.Graph! with { Outputs = once.Graph.Outputs.Reverse().ToDictionary() };
        Validation.CheckTranslation(once.Source!, reordered);
        once.Source!.Functions[0].Returns.Clear();
        once.Graph.Outputs.Clear();
        var next = sample.Emit();
        Require(next.Success && next.Graph!.Outputs.Count == 2 && next.Source!.Functions[0].Returns.Count == 2,
            "Leaked mutable state across emissions");

        // Text permits more nesting than a standalone v0 source JSON file.
        string nested = "fn main() {" + string.Concat(Enumerable.Range(0, 60).Select(i => $"par b{i} {{"))
            + "let x = 1;" + new string('}', 60) + "return { v = x }; }";
        var deep = new Compilation(SyntaxTree.ParseText(nested)).Emit();
        Require(deep.Success, "Deep source emission failed");
        var witness = new Witness(deep.Source!, deep.Graph!, [], Simulator.Execute(deep.Graph!, []));
        Require(Format.Json(new { witness }).Contains("main/b0/", StringComparison.Ordinal),
            "Nested exploration report lost witness");
        Require(Validation.Replay(Format.Parse<Witness>(Format.Json(witness))).Matches, "Deep witness failed");

        var oversized = "fn main() { " + string.Concat(Enumerable.Range(0, 1025).Select(i => $"let n{i} = 1;"))
            + " return {}; }";
        var limit = new Compilation(SyntaxTree.ParseText(oversized)).Emit();
        Require(!limit.Success && limit.Diagnostics is [{ Code: "MS4001" }] &&
            limit.Diagnostics[0].Span.Start == oversized.IndexOf("let n1024", StringComparison.Ordinal),
            "Expansion failure must point to the step crossing the bound");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
