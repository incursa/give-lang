// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Compiler;

namespace Monad;

internal sealed record Input(Source Source, Flow Graph, SourceText? Text = null,
    IReadOnlyDictionary<string, TextSpan>? Locations = null)
{
    private static bool IsText(string file) => GiveProject.IsSourcePath(file);

    // Inspect declarations even when expanding the entry point would exceed the graph budget.
    public static Source ReadSource(string file)
    {
        if (!IsText(file)) return Frontend.Parse(File.ReadAllText(file));
        var tree = SyntaxTree.ParseText(ReadText(file));
        ThrowOnErrors(tree, tree.Diagnostics);
        var binding = Binder.Bind(tree.Root);
        ThrowOnErrors(tree, binding.Diagnostics);
        return binding.Source!;
    }

    private static void ThrowOnErrors(SyntaxTree tree, ImmutableArray<Diagnostic> errors)
    {
        if (errors.IsEmpty) return;
        const int maximum = 25;
        var messages = errors.Take(maximum).Select(tree.SourceText.Format);
        string summary = errors.Length > maximum ? $"\n{errors.Length - maximum} further errors." : "";
        throw new InvalidDataException(string.Join("\n", messages) + summary);
    }

    public static Input Read(string file)
    {
        if (!IsText(file))
        {
            var source = Frontend.Parse(File.ReadAllText(file));
            return new(source, Validation.Compile(source));
        }

        var tree = SyntaxTree.ParseText(ReadText(file));
        var result = new Compilation(tree).Emit();
        ThrowOnErrors(tree, result.Diagnostics);
        Verifier.Verify(result.Graph!);
        return new(result.Source!, result.Graph!, tree.SourceText, result.Locations);
    }

    public string ExplainTrace(Run run)
    {
        var trace = Explain.Render(Graph, run);
        if (Text == null || Locations == null) return trace;
        var output = new StringBuilder(trace).Append("\n\nSource locations\n");
        foreach (var node in Graph.Nodes)
        {
            var span = Locations[node.Location];
            var (line, column) = Text.GetLinePosition(span.Start);
            output.AppendLine($"  {node.Id}  {Text.Path}({line + 1},{column + 1})");
        }
        return output.ToString().TrimEnd();
    }

    internal static SourceText ReadText(string file) =>
        new(File.ReadAllText(file, new UTF8Encoding(false, true)), file);

    public static int Inspect(string file, bool tokensOnly)
    {
        var text = ReadText(file);
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true, MaxDepth = 512,
            Converters = { new JsonStringEnumConverter() }
        };
        if (tokensOnly)
        {
            var lexed = Lexer.Lex(text.Text);
            Console.WriteLine(JsonSerializer.Serialize(lexed, options));
            return lexed.Diagnostics.IsEmpty ? 0 : 1;
        }
        var tree = SyntaxTree.ParseText(text);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            tree.Root, tree.MissingTokens, tree.Tokens, tree.Diagnostics
        }, options));
        return tree.Diagnostics.IsEmpty ? 0 : 1;
    }
}
