// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

// A test-only comparison. The browser bundle never loads .NET code.
internal static class Reference
{
    private sealed record Edit(string Source, string? File, int Offset);
    private sealed record Call(string File, int[] Arguments, int Status, int Expected);
    private sealed record Point(int Offset, int Line, int Column, int Caret, int? Index);
    private sealed record Document(string Source, Point[] Points);
    private delegate int Kernel(long[] input, out long value);

    private static int Main(string[] args)
    {
        try
        {
            CompareReferences(args);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Reference comparison failed. " + error.Message);
            return 1;
        }
    }

    private static void CompareReferences(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Expected a compiler check directory and source points.");
        var camel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var documents = JsonSerializer.Deserialize<Document[]>(File.ReadAllBytes(args[1]), camel)!;
        var edits = JsonSerializer.Deserialize<Edit[]>(File.ReadAllBytes(Path.Combine(args[0], "sources.json")), camel)!;
        var rows = JsonSerializer.Deserialize<Call[]>(File.ReadAllBytes(Path.Combine(args[0], "cases.json")))!;
        int positions = CheckPoints(documents, edits);
        int programs = CheckPrograms(edits, rows);
        if (positions != 0 || programs != 0)
            throw new InvalidDataException($"{positions} source position differences and {programs} program differences.");
        Console.WriteLine("PASS checked and prepared entries, checked scalar execution and every emitted CIL program.");
    }

    private static int CheckPoints(Document[] documents, Edit[] edits)
    {
        int count = 0, refusals = 0, headers = 0, unsupported = 0, differences = 0;
        var originals = new HashSet<int>();
        var decisions = new Dictionary<int, Decision>();
        foreach (var (text, points) in documents)
        {
            var source = new SourceText(text, "Sample.gv");
            var textarea = new SourceText(text.Replace("\r\n", "\n").Replace('\r', '\n'));
            foreach (var (offset, line, column, caret, index) in points)
            {
                if (offset < 0 || offset > text.Length || (offset > 0 && offset < text.Length &&
                    (char.IsSurrogatePair(text, offset - 1) || text[offset - 1] == '\r' && text[offset] == '\n')))
                    throw new InvalidDataException($"Invalid UTF-16 boundary at {offset}.");
                var position = source.GetLinePosition(offset);
                if ((line - 1, column - 1) != position || source.GetOffset(line - 1, column - 1) != offset ||
                    textarea.GetOffset(line - 1, column - 1) != caret || textarea.GetLinePosition(caret) != position)
                    throw new InvalidDataException($"Source point mismatch at offset {offset}, line {line}, column {column}.");
                count++;
                if (index is not int i) continue;
                if ((uint)i >= edits.Length || edits[i].File != null ||
                    !text.EndsWith(edits[i].Source, StringComparison.Ordinal) ||
                    offset - edits[i].Offset != text.Length - edits[i].Source.Length)
                    throw new InvalidDataException($"Point does not match compiler edit {i}.");
                if (text == edits[i].Source) originals.Add(i);
                Decision decision;
                try { decision = CheckDecision(source, offset, line, column); }
                catch (InvalidDataException error)
                {
                    Console.Error.WriteLine($"Edit {i}, offset {offset}. {error.Message}");
                    differences++;
                    continue;
                }
                if (decisions.TryGetValue(i, out var previous) && previous != decision)
                    throw new InvalidDataException($"Trivia changed the reference decision on edit {i}.");
                decisions[i] = decision;
                if (decision == Decision.Accepted) unsupported++;
                else if (decision == Decision.Diagnostic) refusals++;
                else headers++;
            }
        }
        if (count == 0) throw new InvalidDataException("Missing source positions.");
        if (originals.Count != edits.Count(edit => edit.File == null))
            throw new InvalidDataException("Missing original compiler refusal points.");
        Console.WriteLine($"PASS {count} original and textarea positions against SourceText in both directions.");
        Console.WriteLine($"Matched {refusals} first package diagnostics and {headers} package errors by token. " +
            $"{unsupported} edits accepted by the package compiler are unsupported in the browser.");
        return differences;
    }

    private enum Decision { Accepted, Diagnostic, MissingImport, InaccessibleEntry }

    private static Decision CheckDecision(SourceText source, int offset, int line, int column)
    {
        var tree = SyntaxTree.ParseGiveText(source);
        // A malformed header fails before entry selection.
        string entry = (tree.Namespace ?? "Sample") + ".main";
        try
        {
            _ = new GivePackage([source], entries: [entry]).Model;
            return Decision.Accepted;
        }
        catch (InvalidDataException error)
        {
            string expected = $"Sample.gv({line},{column}): error ";
            if (error.Message.StartsWith(expected, StringComparison.Ordinal)) return Decision.Diagnostic;

            // These two package errors carry no coordinates. Require the exact
            // message and independently locate the rejected token in the tree.
            if (tree.Diagnostics.IsEmpty && tree.Namespace != null)
            {
                if (tree.Imports is [var import] && error.Message == $"Missing import '{import}'." &&
                    tree.Tokens.Single(t => t.Text == "import").Span.Start == offset)
                    return Decision.MissingImport;
                if (tree.Root.Functions is [{ Name.Text: "main" } main] && main.Name.Span.Start == offset &&
                    !tree.Tokens.Any(t => t.Text == "public") &&
                    error.Message == $"Unknown or inaccessible application entry '{entry}'.")
                    return Decision.InaccessibleEntry;
            }
            throw new InvalidDataException($"Expected the first package diagnostic at {line},{column}. " +
                error.Message.Split('\n')[0]);
        }
    }

    private static int CheckPrograms(Edit[] edits, Call[] calls)
    {
        var rows = calls.ToLookup(row => row.File, StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exclusions = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int total = 0, faults = 0, numeric = 0, console = 0, covered = 0, differences = 0;
        int numericFaults = 0, consoleFaults = 0, entryCalls = 0;
        foreach (var (source, file, _) in edits)
        {
            if (file == null) continue;
            if (!names.Add(file) || !rows.Contains(file))
                throw new InvalidDataException($"Duplicate program or missing checked calls for {file}.");
            var cases = rows[file];
            int arity = cases.First().Arguments.Length;
            if (cases.Any(row => row.Arguments.Length != arity))
                throw new InvalidDataException($"Inconsistent input counts for {file}.");
            var tree = SyntaxTree.ParseGiveText(new SourceText(source, "Sample.gv"));
            string name = tree.Namespace ?? throw new InvalidDataException($"{file} requires a namespace.");
            string entry = name + ".main";
            var package = new GivePackage([tree.SourceText], entries: [entry]).Model;
            var reopened = EntryPackage.Read(package.Write());
            var runner = new EntryRunner(reopened.Link([entry], [])[entry],
                (_, _) => throw new InvalidOperationException("Unexpected host call."));

            ScalarPlan? plan = null;
            Kernel? kernel = null;
            Type? program = null;
            if (arity == 1)
            {
                // Keep each failure, then exercise the other target and the
                // reopened entry even when the scalar model is unavailable.
                try
                {
                    var analysis = DataCompiler.AnalyzeGive(tree);
                    if (analysis.Scalar is not { } original || !analysis.Diagnostics.IsEmpty)
                        throw new InvalidDataException("Expected a scalar model. " + string.Join(", ", analysis.Diagnostics));
                    plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(original.Write()));
                    kernel = Numeric(plan, out var numericLimit);
                    if (kernel == null) Exclude(numericLimit);
                }
                catch (InvalidDataException error)
                {
                    string stage = plan == null ? "scalar model" : "numeric CIL emission";
                    Console.Error.WriteLine($"{file} {stage} failed. {error.Message}");
                    differences++;
                }
                try
                {
                    program = ConsoleType(reopened, out var consoleLimit);
                    if (program == null) Exclude(consoleLimit);
                }
                catch (InvalidDataException error)
                {
                    Console.Error.WriteLine($"{file} Console CIL emission failed. {error.Message}");
                    differences++;
                }
            }
            foreach (var row in cases)
            {
                var expected = (row.Status, row.Expected);
                bool Compare(string path, Func<(int, long)> invoke)
                {
                    string problem;
                    try
                    {
                        var actual = invoke();
                        if (actual == expected) return true;
                        problem = $"returned {actual}";
                    }
                    catch (Exception e) { problem = $"threw {e.GetType().Name}. {e.Message.TrimEnd('.')}"; }
                    Console.Error.WriteLine($"{file}({string.Join(",", row.Arguments)}) expected {expected}, but {path} {problem}.");
                    differences++;
                    return false;
                }

                object[] inputs = [.. row.Arguments.Cast<object>()];
                Compare("checked entry", () => Evaluate(() => runner.RunChecked(inputs)));
                Compare("prepared entry", () => Evaluate(() => runner.Run(inputs)));
                entryCalls++;
                if (arity != 1) continue;

                int n = row.Arguments[0];
                if (plan != null)
                {
                    total++;
                    if (row.Status != 0) faults++;
                    Compare("checked scalar", () => Evaluate(() => ScalarRunner.RunChecked(plan, n)));
                }
                bool matched = false;
                if (kernel != null && Compare("Numeric CIL", () => (kernel([n], out long value), value)))
                {
                    numeric++;
                    if (row.Status != 0) numericFaults++;
                    matched = true;
                }
                if (program != null && Compare("Console CIL", () => RunConsole(program, n)))
                {
                    console++;
                    if (row.Status != 0) consoleFaults++;
                    matched = true;
                }
                if (matched) covered++;
            }
        }
        Console.WriteLine($"Compared {entryCalls} calls in both checked and prepared entries across {names.Count} programs.");
        Console.WriteLine($"Compared {total} checked scalar calls including {faults} faults. " +
            $"Numeric CIL {numeric} calls ({numericFaults} faults), Console CIL {console} calls ({consoleFaults} faults). " +
            $"At least one CIL path matched {covered} calls.");
        foreach (var (reason, count) in exclusions) Console.WriteLine($"Excluded {count} {(count == 1 ? "program" : "programs")}. {reason}");
        if (names.Count != rows.Count || entryCalls != calls.Length || numericFaults == 0 || consoleFaults == 0)
            throw new InvalidDataException("Incomplete checked or CIL coverage.");
        return differences;
        void Exclude(string reason) => exclusions[reason] = exclusions.GetValueOrDefault(reason) + 1;
    }

    private static (int, long) Evaluate(Func<object> invoke)
    {
        try { return (0, (int)invoke()); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { return ((int)fault + 1, 0); }
    }

    private static Kernel? Numeric(ScalarPlan plan, out string reason)
    {
        reason = "";
        byte[] image;
        try { image = Cil.EmitNumeric(plan); }
        catch (InvalidDataException e) when (NumericLimit(plan, e.Message))
        {
            reason = e.Message;
            return null;
        }
        return Assembly.Load(image).GetType("Give.Generated.Numeric", true)!.GetMethod("Run")!.CreateDelegate<Kernel>();
    }

    // Require the refusal to name the actual operation, type and slot.
    private static bool NumericLimit(ScalarPlan plan, string message)
    {
        string version = plan.UsesPrimitives ? "give.numeric.v2" : "give.numeric.v1";
        foreach (var step in plan.Body.Steps)
        {
            var op = step.Activity;
            if (op.Name is not ("Text" or "Pack" or "OptionalValue" or "FailureCode" or "Recover")) continue;
            if (message == $"GV3010: {version} cannot lower {op.Name} ({op.Type}) at main slot {op.Id}.") return true;
        }
        return false;
    }

    private static (int, long) RunConsole(Type program, int input)
    {
        var instance = (ConsoleProgram)Activator.CreateInstance(program)!;
        using var output = new MemoryStream();
        int status = instance.Run(null, output, input, out int value);
        if (output.Length != 0) throw new InvalidDataException("Unexpected console output");
        return (status, value);
    }

    private static Type? ConsoleType(EntryPackage package, out string reason)
    {
        reason = "";
        byte[] image;
        try { image = Cil.EmitConsole(package); }
        catch (InvalidDataException e) when (
            e.Message.StartsWith("Compiled Console does not support ", StringComparison.Ordinal) &&
            e.Message.EndsWith(". No image was published.", StringComparison.Ordinal))
        {
            reason = e.Message;
            return null;
        }
        return Assembly.Load(image).GetType("Give.Generated.Program", true)!;
    }
}
