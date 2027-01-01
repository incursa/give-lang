// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

public static partial class GeneratedChecks
{
    public static void TextTest()
    {
        TextNames();
        var serial = Frontend.Parse(File.ReadAllText("examples/adversarial-serial.json"));
        TextVariants(serial, "adversarial-serial", graph => SerialExample(serial, graph));
        Console.WriteLine("PASS generated text serial regression, 4 fault sets and 10 schedules per rendering");
        TextSearch(20261211, 64);
    }

    public static void TextSearch(int seed, int count)
    {
        if (count <= 0) throw new InvalidDataException("Expected a positive generated text program count.");
        var totals = new Totals();
        for (int i = 0; i < count; i++)
        {
            string label = FormattableString.Invariant($"generated-{Version}-seed{seed}-case{i}");
            var source = Frontend.Parse(Format.Json(Generate(seed, i)));
            TextVariants(source, label, graph =>
            {
                // The oracle and permission checker see the original JSON source.
                // The simulator only sees the graph emitted from this rendering.
                foreach (var faults in Validation.FaultSets(graph, 1))
                    if (Script(source, graph, faults, totals) is { } failure)
                        throw new InvalidDataException($"{failure.Issue}\n{Format.Json(failure.Witness)}");
            });
        }
        Console.WriteLine($"PASS generated text {Version} seed={seed} programs={count} renderings={2L * count} " +
            $"scripts={totals.Scripts} schedules={totals.Schedules} complete=true nodes<=6 namedResources<=2 " +
            $"regionDepth<=2 faults=none+single limitPerScript={Limit}");
    }

    private static void TextVariants(Source source, string label, Action<Flow> check)
    {
        var canonical = Validation.Compile(source);
        Bounds(source, canonical);
        string expected = Format.Json(CanonicalArguments(source));
        foreach (bool trivia in new[] { false, true })
        {
            string path = label + (trivia ? "-trivia.msf" : "-plain.msf");
            var printer = new TextPrinter(trivia);
            string text = "";
            try
            {
                text = printer.Print(source);
                var tree = SyntaxTree.ParseText(text, path);
                var emission = new Compilation(tree).Emit();
                if (!emission.Success)
                    throw new InvalidDataException(string.Join("\n", emission.Diagnostics.Select(tree.SourceText.Format)));
                if (tree.ToFullString() != text || !tree.MissingTokens.IsEmpty)
                    throw new InvalidDataException("Lossy tokenization or unexpected syntax recovery.");
                if (Format.Json(emission.Source!) != expected)
                    throw new InvalidDataException($"Bound source changed.\n{Format.Json(emission.Source!)}");
                var graph = emission.Graph!;
                Verifier.Verify(graph);
                if (!Validation.SameGraph(canonical, graph))
                    throw new InvalidDataException($"Noncanonical text graph.\n{Format.Json(graph)}");
                CheckLocations(tree, emission, printer.Locations);
                check(graph);
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"{path} failed. {error.Message}\n{text}", error);
            }
        }
    }

    // Empty argument arrays and omitted arguments have the same v0 spelling.
    // Preserve every other distinction, especially absent versus empty else arms.
    private static Source CanonicalArguments(Source source)
    {
        static Step[] Normalize(Step[] steps) => steps.Select(s => s with
        {
            Args = s.Args is [] ? null : s.Args,
            Body = s.Body == null ? null : Normalize(s.Body),
            Else = s.Else == null ? null : Normalize(s.Else)
        }).ToArray();
        return new(source.Functions.Select(f => f with { Body = Normalize(f.Body) }).ToArray());
    }

    private static void CheckLocations(SyntaxTree tree, EmitResult result, Dictionary<string, TextSpan> expected)
    {
        foreach (var (pointer, span) in expected)
        {
            if (!result.Locations.TryGetValue(pointer, out var actual) || actual != span)
                throw new InvalidDataException($"Expected {pointer} at {span}, got {actual}.");
            if (pointer != "/functions" && tree.FindToken(span.Start).Span.Start != span.Start)
                throw new InvalidDataException($"No token starts at {pointer}.");
        }

        // Several nodes can share a statement, including expanded calls and copies.
        var text = tree.SourceText;
        foreach (var node in result.Graph!.Nodes)
        {
            if (!expected.TryGetValue(node.Location, out var site) ||
                !expected.TryGetValue(node.Location + "/id", out var identifier))
                throw new InvalidDataException($"Unmapped {node.Id} at {node.Location}.");
            int port = node.Id.IndexOf("/$port/", StringComparison.Ordinal);
            string owner = port < 0 ? node.Id : node.Id[..port];
            if (owner[(owner.LastIndexOf('/') + 1)..] != text.Text[identifier.Start..identifier.End])
                throw new InvalidDataException($"Wrong owning statement for {node.Id} at {node.Location}.");
            string[] lines = text.Text[..site.Start].Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
            if (text.GetLinePosition(site.Start) != (lines.Length - 1, lines[^1].Length))
                throw new InvalidDataException($"Wrong line or UTF-16 column for {node.Id}.");
        }
    }

    private static void TextNames()
    {
        // Keywords are legal v0 names. Even a name in an unused function must
        // produce a diagnostic here instead of silently reducing the sample size.
        foreach (var word in new[] { "fn", "let", "call", "serial", "par", "if", "else", "return" })
        {
            Source source = new([new("main", [], [], []), new("unused", [], [
                new("load", "read", Resource: word)], [])]);
            Validation.Compile(source);
            try { new TextPrinter(false).Print(source); }
            catch (InvalidDataException error) when (error.Message.Contains($"'{word}'", StringComparison.Ordinal)) { continue; }
            throw new InvalidOperationException($"Silently accepted reserved resource '{word}'.");
        }

        Source contextual = new([new("main", [], [
            new("read", "const", Value: int.MinValue),
            new("add", "add", ["read", "read"]),
            new("Fn", "write", ["add"], Resource: "read")
        ], new() { ["write"] = "add", ["_fn"] = "Fn", ["fn0"] = "read" })]);
        TextVariants(contextual, "contextual-names", graph =>
        {
            foreach (var faults in Validation.FaultSets(graph, 1))
                if (Script(contextual, graph, faults, new()) is { } failure)
                    throw new InvalidDataException($"Contextual names changed behavior. {failure.Issue}");
        });
    }

    private static void SerialExample(Source source, Flow graph)
    {
        const string load = "main/s/work/load", publish = "main/s/publish";
        // Hand-written results include the double fault. A blocked transition
        // may settle before v, but must never attempt the write or report a fault.
        foreach (string[] faults in new string[][] { [], [load], [publish], [load, publish] })
        {
            bool blocked = faults.Contains(load);
            bool failed = !blocked && faults.Contains(publish);
            Event read = new(load, "db", "read", blocked ? null : 0, blocked ? "injected" : null);
            Event write = new(publish, "audit", "write", failed ? null : 7, failed ? "injected" : null);
            Observation expected = new(
                blocked || failed ? new() { ["available"] = 7 } : new() { ["available"] = 7, ["published"] = 7 },
                blocked ? [read] : [write, read],
                blocked ? [new(load, "injected")] : failed ? [new(publish, "injected")] : [],
                blocked || failed ? [] : new() { ["audit"] = 7 });
            if (!Compare.Equal(expected, Reference.Evaluate(source, faults)))
                throw new InvalidDataException("Serial source observation changed.");
            int runs = 0;
            bool complete = Simulator.Visit(graph, faults, Limit, run =>
            {
                runs++;
                var frame = run.Trace.Single(f => f.Id == publish);
                if (frame.State != (blocked ? "blocked" : failed ? "failed" : "ok") ||
                    Diagnose(source, run, expected) != null)
                    throw new InvalidDataException($"Serial permission failure.\n{Format.Json(new Witness(source, graph, faults, run))}");
                return true;
            });
            if (!complete || runs != (blocked ? 3 : 2))
                throw new InvalidDataException($"Unexpected serial schedule coverage for [{string.Join(',', faults)}].");
        }
    }
}
