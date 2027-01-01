// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static class Program
{
    private const string Entry = "Browser.main";
    private const string Offset = "Playground.ErrorOffset";
    private const string ReferenceEntry = "Trial.main";
    private const string Folder = "Experiments/SelfHosting/WasmCompiler/";
    private const string FileName = "Trial.gv";
    private sealed record Module(string Name, string Source, string Image, Call[] Calls);
    private sealed record Refusal(string Name, string Source, string? Code, int? ReferenceAt, int At, int? KnownAt,
        string? Repair = null);

    private static readonly string[] Files =
    [
        "examples/collections/Stack.gv",
        "Experiments/TypesBcl/ScalarText/Positions.gv",
        "Experiments/SelfHosting/Lexer.gv",
        "Experiments/SelfHosting/Assemble.gv",
        "Experiments/SelfHosting/Parser.gv",
        Folder + "Digit.gv", Folder + "Wasm.gv", Folder + "Compiler.gv", Folder + "Browser.gv"
    ];

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    private static EntryRunner Runner(EntryPackage model, string entry) =>
        new(model.Link([entry], [])[entry], (_, _) => throw new InvalidOperationException("Unexpected host call"));

    private static EntryPackage Reference(string text) =>
        new GivePackage([new SourceText(text, FileName)], entries: [ReferenceEntry]).Model;

    private static (int Status, int Value) Observe(EntryRunner runner, int[] args, bool prepared)
    {
        object[] input = [.. args.Cast<object>()];
        try { return (0, (int)(prepared ? runner.Run(input) : runner.RunChecked(input))); }
        catch (OverflowException) { return (1, 0); }
        catch (DivideByZeroException) { return (2, 0); }
        catch (ArgumentOutOfRangeException) { return (3, 0); }
        catch (ContractException) { return (4, 0); }
        catch (InvalidDataException) { return (5, 0); }
    }

    private static void CompareReference(Sample sample, string source)
    {
        var reference = Runner(Reference(source), ReferenceEntry);
        foreach (var row in sample.Calls)
        foreach (bool prepared in new[] { false, true })
        {
            var actual = Observe(reference, row.Args, prepared);
            Check(actual == (row.Status, row.Value),
                $"Reference (prepared={prepared}) [{string.Join(",", row.Args)}] expected " +
                $"({row.Status}, {row.Value}), got {actual}");
        }
    }

    private sealed class Compiler(EntryPackage application)
    {
        private readonly EntryRunner emit = Runner(application, Entry);
        private readonly EntryRunner diagnose = Runner(application, Offset);

        // Pass original source only. Reopen the application once and reuse it
        // across valid, invalid and repaired inputs to expose stale state.
        public (byte[] Bytes, int At) Compile(string text)
        {
            var bytes = (byte[])emit.Run([text]);
            int at = (int)diagnose.Run([text]);
            Check(bytes.SequenceEqual((byte[])emit.RunChecked([text])), "Nondeterministic compiler output");
            Check(at == (int)diagnose.RunChecked([text]), "Nondeterministic compiler location");
            Check(bytes.Length == 0 ? at >= 0 && at <= text.Length : at == -1,
                $"Inconsistent output: {bytes.Length} bytes, offset {at}");
            return (bytes, at);
        }
    }

    private static Module? Compare(Compiler compiler, Sample sample, List<Refusal> refusals)
    {
        string marked = Corpus.Header + sample.Body;
        int known = marked.IndexOf('#');
        Check(known == marked.LastIndexOf('#'), "Expected at most one unsupported token");
        string source = marked.Replace("#", "");
        CompareReference(sample, source);
        var (bytes, at) = compiler.Compile(source);
        if (bytes.Length == 0)
        {
            // Keep the case in the browser run even for an unexpected refusal.
            refusals.Add(new(sample.Name, source, null, null, at, known < 0 ? null : known));
            Check(at == known, $"Unexpected refusal at {at}, known offset {known}");
            Console.WriteLine($"UNSUPPORTED {sample.Name} at {at}, valid in the reference");
            return null;
        }
        return new(sample.Name, source, Convert.ToBase64String(bytes), sample.Calls);
    }

    private static bool Reject(Compiler compiler, Rejection test, List<Refusal> refusals, string? repair)
    {
        string marked = Corpus.Header + test.Marked;
        Check(marked.Count(c => c == '#') == 1 && marked.Count(c => c == '^') <= 1,
            "Expected one reference marker and at most one separate Give marker");
        int Mark(char marker) => marked[..marked.IndexOf(marker)].Count(c => c != '#' && c != '^');
        int reference = Mark('#');
        int? known = marked.Contains('^') ? Mark('^') : null;
        string source = marked.Replace("#", "").Replace("^", "");
        var (bytes, at) = compiler.Compile(source);

        // A formatted reference diagnostic identifies the file, one-based
        // line, UTF-16 column and code. The Give API exposes one offset only.
        var (line, column) = new SourceText(source).GetLinePosition(reference);
        string location = $"{FileName}({line + 1},{column + 1})";
        string message;
        try
        {
            Reference(source);
            throw new Exception("Reference accepted malformed input");
        }
        catch (InvalidDataException error) { message = error.Message; }
        string first = message.Split('\n')[0].TrimEnd();
        Check(first.StartsWith($"{location}: error {test.Code}:", StringComparison.Ordinal),
            $"Expected {location} {test.Code}. Got {first}");
        refusals.Add(new(test.Name, source, test.Code, reference, at, known, repair));
        Check(bytes.Length == 0 && (at == reference || at == known),
            $"Expected Give refusal at {reference}. Got offset {at}, {bytes.Length} bytes. Reference: {first}");
        if (reference != at)
            Console.WriteLine($"MISMATCH {test.Name}: {test.Code} at {reference}, Give at {at}");
        return reference == at;
    }

    private static void ProbeDeployment(SourceText[] sources, string output)
    {
        // Only the actual compiler entry is exposed here. The diagnostic
        // export of the comparison fixture must not cause this refusal.
        var single = new GivePackage([.. sources], entries: [Entry]).Model;
        string package = Path.Combine(output, "compiler.json");
        File.WriteAllBytes(package, single.Write());
        try
        {
            ConsoleWasm.Emit(single);
            throw new Exception("Direct compiler emission succeeded. Qualify that artifact before updating this probe.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("Invalid console entry signature.", StringComparison.Ordinal))
        {
            Console.WriteLine($"UNSUPPORTED ConsoleWasm {Entry}(string) -> bytes: {error.Message}");
        }
        string directory = Path.Combine(output, "standalone");
        string errorText = RunTool("Monad.Library", 1, "compile-plan", "--target", "wasm", package, directory);
        Check(errorText.Contains("MS5299 Entry packages require a host.", StringComparison.Ordinal)
            && errorText.Contains("Invalid console entry signature.", StringComparison.Ordinal)
            && !Path.Exists(directory), $"Unexpected standalone output: {errorText}");
        Console.WriteLine($"UNSUPPORTED {errorText}");
    }

    private static string RunTool(string tool, int expected, params string[] args)
    {
        var info = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("exec");
        info.ArgumentList.Add("--runtimeconfig");
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "BrowserCompilerVerification.runtimeconfig.json"));
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, tool + ".dll"));
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var child = System.Diagnostics.Process.Start(info) ?? throw new IOException($"Cannot run {tool}");
        string error = child.StandardError.ReadToEnd().Trim();
        child.WaitForExit();
        Check(child.ExitCode == expected, $"{tool} exited {child.ExitCode}: {error}");
        return error;
    }

    private static void BrowserAssets(string checkout, string output, EntryPackage model, bool kernelsRequired)
    {
        File.WriteAllBytes(Path.Combine(output, "browser.json"), model.Write());
        if (!kernelsRequired) return;

        SourceText Source(string file) => new(File.ReadAllText(Path.Combine(checkout, Folder, file)), Folder + file);
        var digit = new GivePackage([Source("Digit.gv"), Source("DigitProbe.gv")], entries: ["DigitProbe.main"]).Model;
        File.WriteAllBytes(Path.Combine(output, "digit.wasm"), ConsoleWasm.Emit(digit));

        // The worker calls one PlanWasm export per operation, at activity 3.
        string[] operations = ["Add", "Sub", "Mul", "Mod", "Less"];
        var kernels = operations.Select(op => new NamedPlan(op, Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Argument, "Parameter", "int", [], [], [], Literal: 1),
            new(3, Form.Apply, op, "int", [1, 2], [], [])
        ], 3)));
        string plans = Path.Combine(output, "kernels.json");
        File.WriteAllText(plans, PlanDocument.Write([.. kernels]));
        RunTool("Monad.PlanWasm", 0, "build", plans, Path.Combine(output, "integers.wasm"));
    }

    internal static int Main(string[] args)
    {
        bool strict = args is [_, _, _, _, "strict"];
        if (strict) args = args[..^1];
        if (args is not [var checkout, var output, var filter, var engine] || engine is not ("package" or "wasm"))
            throw new ArgumentException("Expected a compiler snapshot, an empty results directory, a filter and an engine.");
        if (filter is not ("all" or "shared" or "execution" or "diagnostics" or "reserved" or "deployment" or "offsets" or "language" or
            "parity" or "edits" or "forwarding" or "optionals" or "wrappers" or "composition" or "layouts")
            && !Corpus.Language.Any(s => s.Name == filter))
            throw new ArgumentException("Unknown filter");
        SourceText[] sources = [.. Files.Select(path => new SourceText(
            File.ReadAllText(Path.Combine(checkout, path)), path))];
        List<Module> modules = [];
        List<Refusal> refusals = [];
        int failures = 0, refused = 0, aligned = 0;
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        void Verify(string name, Action check)
        {
            Check(names.Add(name), $"Duplicate test name {name}");
            try { check(); }
            catch (Exception error)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {error.GetType().Name} {error.Message}");
            }
        }

        if (filter != "deployment")
        {
            Console.WriteLine("Building the Give compiler application from the snapshot.");
            var built = new GivePackage([.. sources], entries: [Entry, Offset]).Model;
            var reopened = EntryPackage.Read(built.Write());
            BrowserAssets(checkout, output, reopened, engine == "package");
            var compiler = new Compiler(reopened);
            bool core = filter is "all" or "shared" or "execution" or "parity";
            bool diagnostics = filter is "all" or "shared" or "diagnostics" or "parity";
            Edit[] edits = filter switch
            {
                "edits" => [.. Corpus.Edits()],
                "forwarding" => [.. Corpus.Forwarding()],
                "optionals" => [.. Corpus.Optionals()],
                "wrappers" => [.. Corpus.Wrappers()],
                "composition" => [.. Corpus.Composition()],
                "layouts" => [.. Corpus.Layouts()],
                _ => []
            };
            bool parity = filter == "parity" || edits.Length != 0;
            IEnumerable<Sample> programs = core ? Corpus.Programs() : [];
            // The language suite exercises the same nested record at four inputs.
            if (filter == "parity") programs = programs.Concat(Corpus.Outside);
            if (filter == "parity") programs = programs.Concat(Corpus.ParityPrograms());
            if (edits.Length != 0) programs = edits.Select(e => e.Repair);
            foreach (var sample in programs)
                Verify(sample.Name, () =>
                {
                    if (Compare(compiler, sample, refusals) is { } module) modules.Add(module);
                });
            if (filter is "all" or "shared" or "diagnostics" or "offsets" or "language" || Corpus.Language.Any(s => s.Name == filter))
            {
                int blockedCount = 0;
                void CheckInvalid(Rejection test)
                {
                    Verify(test.Name, () =>
                    {
                        if (Reject(compiler, test, refusals, test.Repair?.Name)) aligned++;
                        refused++;
                    });
                    if (test.Repair is { } repair)
                        Verify(repair.Name, () => { if (Compare(compiler, repair, refusals) is { } module) modules.Add(module); });
                }
                if (diagnostics || filter == "offsets") foreach (var test in Corpus.OffsetCases()) CheckInvalid(test);

                foreach (var suite in Corpus.Language.Where(s => diagnostics || filter == "language" || s.Name == filter))
                {
                    int positive = modules.Count, blocked = blockedCount, negatives = refused, same = aligned;
                    int referenceCalls = 0;
                    foreach (var example in suite.Valid)
                        Verify(example.Name, () =>
                        {
                            var sample = example.Source;
                            string text = Corpus.Header + sample.Body;
                            CompareReference(sample, text);
                            referenceCalls += sample.Calls.Length;
                            var (bytes, at) = compiler.Compile(text);
                            if (bytes.Length > 0)
                            {
                                modules.Add(new(sample.Name, text, Convert.ToBase64String(bytes), sample.Calls));
                                return;
                            }
                            int? known = example.SubsetOffset;
                            refusals.Add(new(sample.Name, text, null, null, at, known));
                            Check(known == at, $"Unexpected refusal at {at}. Expected " +
                                (known == null ? "an executable program" : $"output or a refusal at {known}"));
                            Console.WriteLine($"UNSUPPORTED {sample.Name} at {at}, valid in the reference");
                            blockedCount++;
                        });
                    foreach (var test in suite.Invalid) CheckInvalid(test);
                    Console.WriteLine($"{suite.Name}: {referenceCalls} reference calls, {modules.Count - positive} emitted, " +
                        $"{blockedCount - blocked} unsupported, {refused - negatives} invalid, {aligned - same} identical locations");
                }
            }
            var calls = modules.SelectMany(m => m.Calls).ToArray();
            if (filter == "optionals")
                Verify("optional-outcomes", () => Check(calls.Select(c => c.Status).Distinct().Order()
                    .SequenceEqual(Enumerable.Range(0, 6)), "Expected success and five failure categories"));
            Console.WriteLine($"Reference and emission: {modules.Count} modules, {calls.Length} calls, " +
                $"{calls.Count(c => c.Status != 0)} faults");
            if (diagnostics || filter == "reserved" || edits.Length != 0)
            {
                IEnumerable<Rejection> invalid = diagnostics ? Corpus.Invalid : [];
                if (filter is "all" or "reserved" or "parity") invalid = invalid.Append(Corpus.Reserved);
                if (filter == "parity") invalid = invalid.Concat(Corpus.ParityDiagnostics());
                void CheckRefusal(Rejection test, string? repair) =>
                    Verify(test.Name, () =>
                    {
                        if (Reject(compiler, test, refusals, repair)) aligned++;
                        refused++;
                    });
                foreach (var test in invalid) CheckRefusal(test, null);
                foreach (var edit in edits)
                foreach (var test in edit.Invalid) CheckRefusal(test, edit.Repair.Name);

                Console.WriteLine($"Invalid: {refused} refused, {aligned} identical UTF-16 locations, " +
                    $"{refused - aligned} distinct anchors. Unsupported: {refusals.Count(r => r.Code == null)}");
            }
            if (filter is "all" or "shared" or "parity")
            {
                var first = Corpus.Programs().First();
                Verify("replay-after-refusals", () =>
                    Check(Compare(compiler, first, refusals)?.Image == modules.Single(m => m.Name == first.Name).Image,
                        "Earlier program changed after subsequent edits"));
            }
            // Preserve independent browser evidence even if a reference check fails.
            File.WriteAllText(Path.Combine(output, "cases.json"), JsonSerializer.Serialize(new { core, parity, modules, refusals }));
        }
        if (filter is "all" or "shared" or "deployment")
            Verify("deployment", () => ProbeDeployment(sources, output));
        if (failures != 0)
        {
            Console.Error.WriteLine($"{failures} verification failure(s).");
            return 1;
        }
        int unsupported = refusals.Count(r => r.Code == null);
        if (strict && (refused != aligned || unsupported != 0))
        {
            Console.Error.WriteLine($"Parity required. {refused - aligned} mismatched offsets, {unsupported} unsupported sources.");
            return 2;
        }
        return 0;
    }
}
