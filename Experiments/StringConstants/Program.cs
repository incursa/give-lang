// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Give source adapter and execution control for the isolated literal experiment.
// No trial opcodes, providers or schema versions enter a production reader.
internal static class Program
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record Use(SyntaxToken Token, string Value);
    private sealed record Observation(int Input, int? Exit, string? Failure, List<string> Writes, List<int> Reads);

    private static string Source(string path, out int bytes)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 1 << 20) throw new InvalidDataException("Source exceeds 1048576 UTF-8 bytes.");
        byte[] data = new byte[bytes = (int)file.Length];
        file.ReadExactly(data);
        if (file.ReadByte() >= 0) throw new InvalidDataException("Source changed while reading.");
        string text;
        try { text = Utf8.GetString(data); }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException($"Invalid UTF-8 at source byte {error.Index}.", error);
        }
        return text.StartsWith('\uFEFF') ? text[1..] : text;
    }

    private static InvalidDataException Error(SourceText source, Diagnostic diagnostic)
    {
        var (line, column) = source.GetLinePosition(diagnostic.Span.Start);
        return new($"{source.Path}({line + 1},{column + 1}) {diagnostic.Code} {diagnostic.Message}");
    }

    // Use one fresh retained, zero-argument text call per quoted token. Only
    // the typed call sites survive. The helper bodies never supply the values.
    private static (NamedPlan Body, Dictionary<int, Use> Uses, string ConsoleName)
        Bind(SyntaxTree tree)
    {
        var source = tree.SourceText;
        if (!tree.Diagnostics.IsEmpty) throw Error(source, tree.Diagnostics[0]);
        if (!tree.ImportsConsole || tree.Root.Functions is not [{ Name.Text: "main" }])
            throw new InvalidDataException("Expected a single Give.Console main with one int argument.");

        var identifiers = tree.Tokens.Where(t => t.Kind == TokenKind.Identifier)
            .Select(t => t.Text).ToHashSet(StringComparer.Ordinal);
        var helpers = new StringBuilder();
        var changes = new List<TextChange>();
        var tokens = new Dictionary<string, Use>(StringComparer.Ordinal);
        int suffix = 0;
        foreach (var token in tree.Tokens.Where(t => t.Kind == TokenKind.QuotedText))
        {
            string value;
            try { value = JsonSerializer.Deserialize<string>(token.Text)!; }
            catch (JsonException)
            {
                throw Error(source, new("GV2020", "Invalid text literal. Use JSON escapes and valid Unicode.", token.Span));
            }
            if (changes.Count >= 256)
                throw Error(source, new("Trial", "More than 256 literal occurrences in one body.", token.Span));
            string label;
            do { label = FormattableString.Invariant($"StringTrial{suffix++}"); } while (identifiers.Contains(label));
            tokens.Add(label, new(token, value));
            changes.Add(new(token.Span, label + "()"));
            helpers.Append("\ntext ").Append(label).Append("() { return \"\"; }\n");
        }
        // Append after a newline so a trailing comment cannot hide the declarations.
        var rewritten = new SourceText(source.WithChanges(changes).Text + helpers, source.Path);
        // This historical trial needs the exact slots of every source site,
        // including the ones the executable can now omit.
        var analysis = DataCompiler.BindGive(SyntaxTree.ParseGiveText(rewritten),
            GiveTextMode.Inline, replay: true).Plan();
        if (analysis.Entries is not { } package)
        {
            if (analysis.Diagnostics.IsEmpty) throw new InvalidDataException("Expected a console package.");
            var issue = analysis.Diagnostics[0];
            int start = issue.Span.Start;
            foreach (var change in changes)
            {
                if (start < change.Span.Start) break;
                if (start < change.Span.Start + change.NewText.Length) { start = change.Span.Start; break; }
                start += change.Span.Length - change.NewText.Length;
            }
            throw Error(source, issue with { Span = new(Math.Min(start, source.Text.Length), 0) });
        }
        if (package.Exports is not [var entry] || !entry.EndsWith(".main", StringComparison.Ordinal) ||
            package.Definitions.Length != tokens.Count + 1 || package.Analyze(entry).Inputs is not ["int"])
            throw new InvalidDataException("Expected only main(int) and the generated private literal sites.");
        var body = package.Definitions.Single(p => p.Name == entry);
        string prefix = "call." + entry[..^4];
        string console = "host." + entry[..^4] + "Console.WriteLine";
        var uses = new Dictionary<int, Use>();
        foreach (var step in body.Plan.Steps)
        {
            var a = step.Activity;
            if (!a.Groups.IsDefault || !step.Predecessors.IsDefault ||
                (a.Name == console ? a.Effect != Effect.Ordered || a.Resource != "stdout" :
                    a.Effect != Effect.Pure || a.Resource != null))
                throw new InvalidDataException("Unexpected effect or resource.");
            if (!a.Name.StartsWith("call.", StringComparison.Ordinal)) continue;
            if (!a.Name.StartsWith(prefix, StringComparison.Ordinal) || !a.Inputs.IsEmpty ||
                a.Type != "text" || !tokens.Remove(a.Name[prefix.Length..], out var use))
                throw new InvalidDataException("Only fresh zero-argument literal sites are allowed.");
            uses.Add(a.Id, use);
        }
        if (tokens.Count != 0) throw new InvalidDataException("Missing literal occurrence.");
        return (body, uses, console);
    }

    private static object Build(SourceText source, int size, int[] inputs)
    {
        var tree = SyntaxTree.ParseGiveText(source);
        var (body, uses, console) = Bind(tree);
        var preview = DataCompiler.BindGive(tree, GiveTextMode.LegacyExpansion).Plan();
        var diagnostics = preview.Diagnostics.Select(issue =>
        {
            var (line, column) = source.GetLinePosition(issue.Span.Start);
            return new { issue.Code, issue.Message, line, column, width = issue.Span.Length };
        });
        var plan = body.Plan;
        static int[]? List(ImmutableArray<int> items) => items.IsEmpty ? null : [.. items];
        var steps = plan.Steps.Select(step =>
        {
            var a = step.Activity;
            bool literal = uses.TryGetValue(a.Id, out var use);
            return new
            {
                a.Id, a.Type, op = literal ? "Text" : a.Name == console ? "WriteLine" : a.Name,
                value = literal ? (object)use!.Value : a.Literal,
                inputs = List(a.Inputs), guards = List(a.Guards), after = List(a.After), step.Previous
            };
        });
        var sites = uses.Select(pair =>
        {
            var token = pair.Value.Token;
            var value = pair.Value.Value;
            var (line, column) = source.GetLinePosition(token.Span.Start);
            return new
            {
                id = pair.Key, line, column, width = token.Span.Length,
                spellingBytes = Utf8.GetByteCount(token.Text), payloadBytes = Utf8.GetByteCount(value),
                scalars = value.EnumerateRunes().Count(), utf16 = value.Length
            };
        });
        var program = new { profile = "literal.lab.0", entry = body.Name, steps, plan.Result, complete = plan.Roots.Skip(1) };
        var observations = inputs.Length == 0 ? null : Control(body, uses, console, inputs);
        // Independently replace the trial's zero-argument sites with direct
        // constants, then compare every edge and root with the real compiler.
        var typed = DataCompiler.BindGive(tree, GiveTextMode.Inline, replay: true).Plan();
        var actual = typed.Entries ?? throw new InvalidDataException(string.Join(" ", typed.Diagnostics));
        var direct = Plan.Create([.. plan.Steps.Select(s => uses.TryGetValue(s.Activity.Id, out var use) ?
            s.Activity with { Form = Form.Constant, Name = "Text", Text = use.Value } : s.Activity)], plan.Result);
        var expected = new EntryPackage([new(body.Name, direct)], [body.Name]);
        if (!expected.Write().SequenceEqual(actual.Write()))
            throw new InvalidDataException("Compiled text constants differ from the independently constructed package.");
        if (observations != null)
        {
            var binding = new HostBinding(new(console, ["text"], "int", Effect.Ordered, "stdout"), "stdout");
            var current = DataCompiler.AnalyzeGive(tree);
            var emitted = current.Entries ?? throw new InvalidDataException(string.Join(" ", current.Diagnostics));
            var linked = EntryPackage.Read(emitted.Write()).Link([body.Name], [binding])[body.Name];
            var writes = new List<string>();
            var runner = new EntryRunner(linked, (_, args) => { writes.Add((string)args[0]); return 0; });
            foreach (var row in observations)
            foreach (bool guided in new[] { false, true })
            {
                writes.Clear();
                int? exit = null;
                string? failure = null;
                try { exit = (int)(guided ? runner.Run([row.Input]) : runner.RunChecked([row.Input])); }
                catch (Exception error) when (ScalarRunner.Classify(error) is { } kind) { failure = kind.ToString(); }
                if (row.Exit != exit || row.Failure != failure || !row.Writes.SequenceEqual(writes))
                    throw new InvalidDataException($"Production and trial disagree on {row.Input}.");
            }
        }
        var previewSlots = preview.Entries?.Analyze(body.Name).Plan.Steps.Length;
        return new { sourceBytes = size, sites, diagnostics, previewSlots, program, observations };
    }

    // Test instrumentation only. The two existing runners see one private pure
    // probe per use. This lets us compare forced occurrences even when values
    // coincide. The independent model executes Text directly with no probes.
    private static List<Observation> Control(NamedPlan body, Dictionary<int, Use> uses,
        string console, int[] inputs)
    {
        var names = uses.Keys.ToDictionary(id => FormattableString.Invariant($"host.Trial.S{id}"));
        var bindings = names.Keys.Select(key =>
            new HostBinding(new(key, [], "text", Effect.Pure))).ToList();
        bindings.Add(new(new(console, ["text"], "int", Effect.Ordered, "stdout"), "stdout"));
        var projection = Plan.Create([.. body.Plan.Steps.Select(s => uses.ContainsKey(s.Activity.Id) ?
            s.Activity with { Name = FormattableString.Invariant($"host.Trial.S{s.Activity.Id}") } : s.Activity)], body.Plan.Result);
        var app = new EntryPackage([new(body.Name, projection)], [body.Name]);
        var linked = app.Link([body.Name], [.. bindings])[body.Name];
        var results = new List<Observation>();
        var writes = new List<string>();
        var reads = new List<int>();
        var runner = new EntryRunner(linked, (binding, args) =>
        {
            if (binding.Contract.Name == console) { writes.Add((string)args[0]); return 0; }
            int slot = names[binding.Contract.Name];
            reads.Add(slot);
            return uses[slot].Value;
        });
        foreach (int input in inputs)
        {
            foreach (bool guided in new[] { false, true })
            {
                writes.Clear();
                reads.Clear();
                int? exit = null;
                string? failure = null;
                try { exit = (int)(guided ? runner.Run([input]) : runner.RunChecked([input])); }
                catch (Exception error) when (ScalarRunner.Classify(error) is { } kind) { failure = kind.ToString(); }
                reads.Sort();
                var row = new Observation(input, exit, failure, [.. writes], [.. reads]);
                if (!guided) results.Add(row);
                else if (JsonSerializer.Serialize(results[^1]) != JsonSerializer.Serialize(row))
                    throw new InvalidDataException($"Execution controls disagree on {input}.");
            }
        }
        return results;
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length is < 1 or > 257)
                throw new InvalidDataException("Usage: StringConstants SOURCE.gv [INTEGER ...]");
            var source = new SourceText(Source(args[0], out int size), Path.GetFileName(args[0]));
            var inputs = args.Skip(1).Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            var report = Build(source, size, inputs);
            Console.WriteLine(JsonSerializer.Serialize(report, Json));
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or
            DecoderFallbackException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
