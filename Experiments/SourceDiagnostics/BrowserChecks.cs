// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class BrowserChecks
{
    internal const string OrderedOffset = "Playground.SourceErrorOffset";

    // The compiler under test is supplied as source. It doesn't receive the reference diagnostics.
    private static readonly string[] Units =
    [
        "examples/collections/Stack.gv",
        "Experiments/TypesBcl/ScalarText/Positions.gv",
        "Experiments/SelfHosting/Lexer.gv",
        "Experiments/SelfHosting/Assemble.gv",
        "Experiments/SelfHosting/Parser.gv",
        "Experiments/SelfHosting/WasmCompiler/Digit.gv",
        "Experiments/SelfHosting/WasmCompiler/Wasm.gv",
        "Experiments/SelfHosting/WasmCompiler/Compiler.gv",
        "Experiments/SelfHosting/WasmCompiler/Browser.gv"
    ];

    internal static EntryPackage Build(string root)
    {
        var package = new GivePackage([.. Units.Select(path =>
            new SourceText(File.ReadAllText(Path.Combine(root, path)), path)),
            new SourceText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SourceOrder.gv")), "SourceOrder.gv")],
            entries: ["Browser.main", "Playground.ErrorOffset", OrderedOffset]);
        return EntryPackage.Read(package.Model.Write());
    }

    internal static void Run(string root, Example[] examples)
    {
        var links = Build(root).Link(["Browser.main", "Playground.ErrorOffset", OrderedOffset], []);
        EntryRunner Entry(string name) => new(links[name], (_, _) => throw new InvalidOperationException("Unexpected host call."));
        var compile = Entry("Browser.main");
        var original = Entry("Playground.ErrorOffset");
        var diagnose = Entry(OrderedOffset);

        var mismatches = new List<string>();
        foreach (var example in examples)
        {
            string text = example.Source.Text;
            var raw = (int)original.Run([text]);
            var offset = (int)diagnose.Run([text]);
            var image = (byte[])compile.Run([text]);
            Check.That(raw == (int)original.RunChecked([text]) &&
                (image.Length > 0 ? raw == -1 && offset == -1 : offset >= 0 && offset <= raw && raw <= text.Length),
                $"{example.Name}: inconsistent compiler offset {raw} and source offset {offset}.");
            if (raw != offset)
            {
                var diagnostics = SourceProfile.Analyze(SyntaxTree.ParseGiveText(example.Source), "give").Diagnostics;
                Check.That(Example.Ordering.Contains(example) && diagnostics.Any(d => d.Span.Start == raw) &&
                    diagnostics[0].Span.Start == offset,
                    $"{example.Name}: selection must use the earliest reported source issue.");
            }
            if (offset != example.Start)
                mismatches.Add($"{example.Name}: expected offset {example.Start}, got {offset} ({image.Length} bytes).");
            if (example.Code == null ? !image.AsSpan().StartsWith("\0asm\x01\0\0\0"u8) : image.Length != 0)
                mismatches.Add($"{example.Name}: unexpected compiler output ({image.Length} bytes).");
            Check.That((int)diagnose.RunChecked([text]) == offset &&
                image.AsSpan().SequenceEqual((byte[])compile.RunChecked([text])),
                $"{example.Name}: checked and prepared execution disagreed.");
        }
        Check.That(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        Console.WriteLine($"Passed {examples.Length} browser compiler cases on checked and prepared entries.");
    }
}
