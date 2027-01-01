// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class Program
{
    private static int Main(string[] args)
    {
        var probes = Corpus.All();
        if (args is ["--export", var path])
        {
            // Export hand-authored expectations without consulting either compiler.
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(file, probes, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
            Console.WriteLine($"Exported {probes.Length} cases to {path}");
            return 0;
        }
        if (args is ["--filter", var prefix] && prefix.Length > 0)
            probes = probes.Where(p => p.Id.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        else if (args.Length != 0) return Usage();
        if (probes.Length == 0) return Usage();

        int passed = 0, rejected = 0, samples = 0, inferred = 0;
        foreach (var probe in probes)
        {
            try
            {
                Verify(probe);
                if (probe.Reject != null) ++rejected;
                samples += probe.Samples.Length;
                inferred += probe.Inference.Length;
                ++passed;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"FAIL {probe.Id}: {error.Message}\n{probe.Source}");
            }
        }
        Console.WriteLine($"Reference {passed}/{probes.Length} cases, {rejected} refusals, " +
            $"{inferred} inferred calls, {samples} samples checked and prepared");
        return passed == probes.Length ? 0 : 1;
    }

    private static int Usage()
    {
        Console.Error.WriteLine("Use --filter <case prefix> or --export <new file>.");
        return 2;
    }

    private static void Verify(Probe probe)
    {
        var tree = SyntaxTree.ParseGiveText(new SourceText(probe.Source, "Sample.gv"));
        if (tree.ToFullString() != probe.Source)
            throw new Exception("Source changed during parsing");
        var compilation = new GiveCompilation([tree], entries: ["Sample.main"]);
        if (probe.Reject is { } bad)
        {
            if (compilation.Package != null || compilation.Model != null ||
                compilation.Diagnostics is not [{ Document: var doc, Diagnostic: var d }] ||
                doc != tree.SourceText || d.Code != bad.Code || d.Span.Start != bad.Start || d.Span.Length != bad.Length)
                throw new Exception($"Expected {bad.Code} at [{bad.Start}..{bad.Start + bad.Length}), got " +
                    string.Join(" / ", compilation.Diagnostics.Select(i => i.Diagnostic)));
            return;
        }

        if (!compilation.Diagnostics.IsEmpty || compilation.Package == null || compilation.Model == null)
            throw new Exception("Unexpected diagnostic " +
                string.Join(" / ", compilation.Diagnostics.Select(i => i.Diagnostic)));
        var semantic = compilation.GetSemanticModel(tree);
        foreach (var expected in probe.Inference)
        {
            int at = probe.Source.IndexOf(expected.Call, StringComparison.Ordinal);
            if (at < 0 || at != probe.Source.LastIndexOf(expected.Call, StringComparison.Ordinal))
                throw new Exception("Ambiguous inference witness " + expected.Call);
            var call = tree.Root.DescendantNodes().OfType<InvocationSyntax>().Single(c => c.Name.Span.Start == at);
            var binding = semantic.GetCall(call)?.Binding;
            if (call.TypeArgument != null || binding?.Inferred != true || binding.TypeArgument != expected.Type ||
                compilation.Package.InferredArgumentAt(tree.SourceText.Path, call.Name.Span) != expected.Type)
                throw new Exception($"Expected {expected.Call} to infer {expected.Type}, got {binding}");
        }

        var bytes = compilation.Model.Write();
        var model = EntryPackage.Read(bytes);
        if (!model.Write().SequenceEqual(bytes)) throw new Exception("Model changed on reload");
        var entry = model.Link(["Sample.main"], [])["Sample.main"];
        var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host call"));
        foreach (var sample in probe.Samples)
        {
            foreach (bool prepared in new[] { false, true })
            {
                int status = 0, result = 0;
                try
                {
                    result = (int)(prepared ? runner.Run([sample.Input]) : runner.RunChecked([sample.Input]));
                }
                catch (OverflowException) { status = 1; }
                catch (DivideByZeroException) { status = 2; }
                catch (ArgumentOutOfRangeException) { status = 3; }
                if (status != sample.Status || result != sample.Expected)
                    throw new Exception($"Input {sample.Input}, prepared={prepared}, " +
                        $"expected ({sample.Status}, {sample.Expected}), got ({status}, {result})");
            }
        }
    }
}
