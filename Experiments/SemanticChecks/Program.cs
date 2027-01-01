// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
bool strict = args.Contains("--strict");
bool show = args.Contains("--show");
var filters = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    if (args[i] is "--strict" or "--show" or "--process-stack") continue;
    if (args[i] != "--filter" || ++i == args.Length ||
        string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-'))
    {
        Console.Error.WriteLine("Usage: SemanticChecks [--strict] [--show] [--process-stack] [--filter case-prefix]...");
        return 2;
    }
    filters.Add(args[i]);
}

Probe[] cases = [.. Pairs.Cases(), .. Substitutions.Cases(), .. Controls.Chains(),
    .. Controls.Demand(), .. Controls.Booleans(), .. Refusals.Cases(), .. Expressions.Cases(),
    .. Imports.Cases(), .. Products.Cases(), .. Families.Cases(), .. Families.Layouts(), .. Blocks.Cases()];
var ids = cases.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
if (ids.Count != cases.Length) throw new InvalidOperationException("Duplicate probe name.");
foreach (string prefix in filters)
    if (!ids.Any(id => id.StartsWith(prefix, StringComparison.Ordinal)))
    {
        Console.Error.WriteLine($"No cases matched '{prefix}'.");
        return 2;
    }

// Keep the depth comparisons reproducible across hosts. --process-stack
// is a separate, isolated repro for exhaustion before a diagnostic.
if (args.Contains("--process-stack")) return RunCases();
int exitCode = 1;
var worker = new Thread(() => exitCode = RunCases(), 16 * 1024 * 1024);
worker.Start();
worker.Join();
return exitCode;

int RunCases()
{
    int verified = 0, failing = 0, unsupported = 0, unexpected = 0;
    foreach (var probe in cases)
    {
        if (filters.Count != 0 && !filters.Any(p => probe.Id.StartsWith(p, StringComparison.Ordinal))) continue;
        if (show)
        {
            if (probe.Library is { } library) Console.WriteLine(library.Source);
            Console.WriteLine(probe.Source);
        }
        try
        {
            var result = probe.Check();
            if (result == null)
            {
                verified++;
                if (show || probe.Id.StartsWith("pair/", StringComparison.Ordinal))
                    Console.WriteLine($"Verified {probe.Id} {probe.Expectation}");
            }
            else if (Findings.IsUnsupported(probe.Id, result))
            {
                unsupported++;
                Console.WriteLine($"Unsupported {probe.Id} {result}");
            }
            else
            {
                failing++;
                bool known = Findings.Matches(probe.Id, result);
                if (!known) unexpected++;
                Console.WriteLine($"Failing {probe.Id} {result} (expected {probe.Expectation})" +
                    (known ? "" : " [unexpected]"));
            }
        }
        catch (Exception error)
        {
            // One broken variant must not prevent its counterpart or later cases from running.
            failing++;
            unexpected++;
            Console.Error.WriteLine($"Failing {probe.Id} [unexpected] {error}");
        }
    }
    Console.WriteLine($"Verified {verified}, Failing {failing}, Unsupported {unsupported}, unexpected {unexpected}");
    return failing > 0 || (strict && unsupported > 0) ? 1 : 0;
}

internal sealed record Sample(int Input, object Expected, int? Reads = null);

internal sealed record Import(string Owner, string Source, bool Pinned, string Entry)
{
    public GivePackage Compile(SourceText caller)
    {
        var file = new SourceText(Source, Owner + ".gv");
        if (!Pinned) return new([caller, file], entries: [Entry]);
        return new([caller], modules: [ReadPin()], entries: [Entry]);
    }

    public GiveModule ReadPin()
    {
        var file = new SourceText(Source, Owner + ".gv");
        byte[] bytes = GiveModule.Create(Owner, [file]).Write();
        var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        try { _ = GiveModule.Read(bytes, new string('0', 64)); throw new Exception("Accepted a stale pin."); }
        catch (InvalidDataException e) when (e.Message.Contains("incorrect SHA-256 pin", StringComparison.Ordinal)) { }
        return module;
    }
}

internal sealed record Issue(string Phase, string Code, int? Start = null, string Text = "")
{
    public string? Detail { get; init; }
    public override string ToString() => $"{Phase} {Code}" +
        (Start != null ? $" [{Start}..{Start + Text.Length}) '{Text}'" : "") +
        (Detail != null ? $" {Detail}" : "");
}

internal sealed record Probe(string Id, string Source, Sample[] Samples, Issue? Refusal = null,
    string? Inferred = null, Import? Library = null, int? Visits = null)
{
    public string? ExpectedNamespace { get; init; }
    public Action<SourceText, Import>? CheckPublication { get; init; }

    public string Expectation => Refusal?.ToString() ??
        string.Join(", ", Samples.Select(s => $"{s.Input} -> {s.Expected}" +
            (s.Reads is int count ? $" ({count} reads)" : ""))) +
        (ExpectedNamespace == null ? "" : $", namespace={ExpectedNamespace} imports=[{Library!.Owner}]");

    public Issue? Check()
    {
        var file = new SourceText(Source, "Demo.gv");
        var tree = SyntaxTree.ParseGiveText(file);
        if (ExpectedNamespace != null && (!tree.Diagnostics.IsEmpty || tree.Namespace != ExpectedNamespace ||
            tree.Imports is not [var owner] || owner != Library?.Owner))
            throw new Exception("Standalone parse lost the caller header.");
        string entry = Library?.Entry ?? tree.Namespace + ".main";
        if (Library == null && !tree.Diagnostics.IsEmpty)
        {
            if (Refusal is { Phase: "parse", Code: "MS2001", Start: int at })
            {
                // A missing ')' must preserve the next declaration at its original location.
                if (tree.Root.Functions is not [{ Name.Text: "main" }, { Name.Text: "Next" } next] ||
                    next.Name.Span.Start != Source.IndexOf("Next", StringComparison.Ordinal) ||
                    tree.ToFullString() != Source)
                    throw new Exception("Lost the following declaration or original text during recovery.");
                string repaired = Source.Insert(at, ")");
                var edit = tree.WithChanges([new(new(at, 0), ")")]);
                var fresh = SyntaxTree.ParseGiveText(new SourceText(repaired, file.Path));
                if (!fresh.Diagnostics.IsEmpty || !edit.Diagnostics.IsEmpty || edit.ToFullString() != repaired ||
                    !DataCompiler.BindGive(edit).Diagnostics.IsEmpty || !DataCompiler.BindGive(fresh).Diagnostics.IsEmpty ||
                    tree.ToFullString() != Source)
                    throw new Exception("Expected a clean repair and an unchanged original tree.");
            }
            return CheckDiagnostic("parse", tree.Diagnostics[0]);
        }
        GivePackage package;
        if (Library == null && !Samples.Any(s => s.Reads != null))
        {
            var binding = DataCompiler.BindGive(tree);
            if (!binding.Diagnostics.IsEmpty) return CheckDiagnostic("bind", binding.Diagnostics[0]);
            try { package = new GivePackage([file]); }
            catch (InvalidDataException e) when (e.Message.StartsWith("Retained target ", StringComparison.Ordinal))
            {
                return new("lower", e.Message);
            }
        }
        else
        {
            // Imported generic headers must be in scope before parsing angle brackets.
            try { package = Library?.Compile(file) ?? new GivePackage([file]); }
            catch (InvalidDataException e) when (e.InnerException is GiveSourceError error && error.File == file)
            {
                string phase = tree.Diagnostics.FirstOrDefault() == error.Issue ? "parse" : "package";
                return CheckDiagnostic(phase, error.Issue);
            }
            tree = package.SourceTree(file.Path) ?? throw new Exception("Missing caller tree.");
        }
        if (!tree.Diagnostics.IsEmpty || tree.ToFullString() != Source) throw new Exception("Source failed to round trip.");
        if (Refusal != null) throw new Exception($"Expected {Refusal}, but binding succeeded.");
        if (Samples.Length == 0) throw new Exception("Missing expectation.");
        if (Inferred != null)
        {
            var call = tree.Root.DescendantNodes().OfType<InvocationSyntax>()
                .Single(c => c.Name.Text is "Id" or "First");
            string? actual = package.InferredArgumentAt(file.Path, call.Name.Span);
            if (call.TypeArgument != null || actual != Inferred)
                throw new Exception($"Expected inference of {Inferred} at {call.Name.Span}, got {actual ?? "none"}.");
        }
        var bytes = package.Model.Write();
        var model = EntryPackage.Read(bytes);
        if (!bytes.SequenceEqual(model.Write())) throw new Exception("Model changed on reload.");
        Run(model, entry);
        if (CheckPublication != null)
            CheckPublication(file, Library ?? throw new InvalidOperationException("Missing publication source."));
        if (ExpectedNamespace != null && (tree.Namespace != ExpectedNamespace ||
            tree.Imports is not [var import] || import != Library?.Owner))
        {
            string header = $"namespace {ExpectedNamespace};import {Library!.Owner};";
            string actual = $"namespace={tree.Namespace ?? "null"} imports=[{string.Join(',', tree.Imports)}]";
            return new("snapshot", actual, 0, header);
        }
        return null;
    }

    private void Run(EntryPackage model, string entry)
    {
        const string poll = "host.Lights.Poll";
        bool canRead = Samples.Any(s => s.Reads != null);
        if (canRead)
        {
            try { _ = model.Link([entry], []); throw new Exception("Linked without read approval."); }
            catch (InvalidDataException e) when (e.Message.Contains(poll, StringComparison.Ordinal)) { }
        }
        var linked = model.Link([entry], canRead ? [new HostBinding(new(poll, ["int"], "int", Effect.Read))] : []);
        int input = 0, reads = 0;
        var runner = new EntryRunner(linked[entry], (binding, args) =>
        {
            if (!canRead || binding.Contract.Name != poll || args is not [int key] || key != input)
                throw new Exception("Unexpected host call.");
            reads++;
            return (key & 2) == 0 ? 0 : 1;
        });
        foreach (var sample in Samples)
        foreach (bool check in new[] { true, false })
        {
            input = sample.Input;
            reads = 0;
            string path = check ? "checked" : "prepared";
            int visits = 0;
            object Invoke(IterationOptions? budget, CancellationToken token = default) =>
                check ? runner.RunChecked([input], token, budget) : runner.Run([input], token, budget);
            if (canRead)
            {
                var canceled = new CancellationToken(true);
                try { Invoke(null, canceled); throw new Exception("Ignored pre-cancellation."); }
                catch (OperationCanceledException e) when (e.CancellationToken == canceled && reads == 0) { }
            }
            IterationOptions? options = Visits == null ? null :
                new(Visits, e => { if (e.Phase == IterationPhase.Visit) visits++; });
            Verify(sample, path, () => Invoke(options));
            if (Visits != null && visits != Visits)
                throw new Exception($"{path}({input}) expected {Visits} visits, got {visits}");
            if (Visits is > 0)
            {
                int limit = Visits.Value - 1;
                try { Invoke(new(limit)); throw new Exception("Exceeded visit budget."); }
                catch (IterationLimitException e) when (e.Limit == limit) { }
            }
            if (reads != (sample.Reads ?? 0))
                throw new Exception($"{path}({input}) expected {sample.Reads ?? 0} reads, got {reads}");
        }
    }

    private Issue? CheckDiagnostic(string phase, Diagnostic diagnostic)
    {
        var span = diagnostic.Span;
        var actual = new Issue(phase, diagnostic.Code, span.Start, Source.Substring(span.Start, span.Length));
        if (actual != Refusal) return actual with { Detail = diagnostic.Message };
        if (phase == "package") return null;

        try { _ = new GivePackage([new SourceText(Source, "Demo.gv")]); }
        catch (InvalidDataException e) when (e.InnerException is GiveSourceError error &&
            error.File.Text == Source && error.Issue.Code == actual.Code && error.Issue.Span == span) { return null; }
        throw new Exception($"Package accepted a source refused at {actual}");
    }

    private static void Verify(Sample sample, string path, Func<object> run)
    {
        object value;
        try { value = run(); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { value = fault; }
        if (!Equals(value, sample.Expected))
            throw new Exception($"{path}({sample.Input}) expected {sample.Expected}, got {value}");
    }
}

internal static class Findings
{
    public static bool IsUnsupported(string id, Issue issue) =>
        id == "layout/depth/33" && issue is ("bind", "GV2087", 1296, "Row32[]")
            { Detail: "A collection layout can contain at most 32 nested arrays." };

    // Identify a recurrence of a recorded finding in the report. Every
    // failing case still fails the run, including an exact recurrence.
    public static bool Matches(string id, Issue issue) => (id, issue) switch
    {
        ("pair/open-call/B", ("bind", "GV2082", 78, "Id")) => true,
        ("pair/unused/B", ("bind", "GV2082", 60, "n>0 && n<8")) => true,
        ("pair/count/B", ("bind", "GV2138", 80, "Count((xs))")) => true,
        ("pair/text/B", ("bind", "GV2138", 67, "Length((s))")) => true,
        ("pair/tail/B", ("bind", "MS5110", 64, "Walk")) => true,
        ("pair/paren/B", ("parse", "MS2010", 110, "")) => true,
        ("deep/add/65/direct" or "deep/add/320/direct", ("parse", "MS2010", 175, "+")) => true,
        ("deep/group/65/direct" or "deep/group/320/direct", ("parse", "MS2010", 110, "")) => true,
        ("deep/call/66/direct" or "deep/call/320/direct", ("parse", "MS2010", 405, "")) => true,
        ("deep/branch/17/direct", ("parse", "MS2012", 325, "")) => true,
        ("deep/branch/32/direct", ("parse", "MS2012", 334, "")) => true,
        ("access/32/direct", ("parse", "MS2010", 454, "")) => true,
        ("header/source" or "header/pin", ("snapshot", "namespace=null imports=[]", 0, "namespace Transit;import Kit;")) => true,
        _ => false
    };
}
