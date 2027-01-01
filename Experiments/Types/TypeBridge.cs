// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Monad.Compiler;

namespace Monad.Types;

internal sealed record Product(string Primitive, ImmutableArray<LibraryFunction> Functions);

internal static class TypeBridge
{
    private static readonly FunctionSyntax Entry = SyntaxTree.ParseText("int main() { return 0; }").Root.Functions.Single();

    public static Product Compile(string domain, string batch, ImmutableArray<string> exports,
        string domainPath = "Pricing.msf", string batchPath = "Batch.msf")
    {
        var tree = SyntaxTree.ParseText(domain, domainPath);
        Check(tree.SourceText, tree.Diagnostics);
        if (tree.Tokens.Any(t => t.Text == "main"))
            throw new InvalidDataException($"{domainPath} reserves main for the entry-point binder.");

        // The existing nominal binder requires an executable entry. Only add it to
        // its private syntax snapshot. No user reference can bind to that name.
        var bound = Binder.Bind(tree.Root with { Functions = tree.Root.Functions.Add(Entry) });
        Check(tree.SourceText, bound.Diagnostics);

        var hidden = tree.Root.Functions
            .Where(f => f.ReturnType?.Text != "int" || f.ParameterTypes.Any(t => t.Text != "int"))
            .Select(f => f.Name.Text).ToHashSet(StringComparer.Ordinal);
        foreach (string name in exports)
            if (hidden.Contains(name))
                throw new InvalidDataException($"Cannot export typed helper '{name}' after erasure.");

        var output = new StringBuilder().AppendLine(Specialize(new SourceText(batch, batchPath), hidden));
        foreach (var function in bound.Source!.Functions)
        {
            if (function.Name == "main") continue;
            if (function.Serial) output.Append("serial ");
            var parameters = string.Join(", ", function.Parameters.Select(p => "int " + p));
            output.AppendLine($"int {function.Name}({parameters}) {{");
            WriteBody(output, function.Body, "    ");
            output.AppendLine($"    return {Scalar(function.Returns["result"])};");
            output.AppendLine("}");
        }

        var lowered = SyntaxTree.ParseText(output.ToString(), "Primitive.msf");
        var analysis = DataCompiler.AnalyzeLibrary(lowered, exports);
        Check(lowered.SourceText, analysis.Diagnostics);
        foreach (var function in analysis.Functions) DataVerifier.VerifyLibrary(function);
        return new(lowered.SourceText.Text, analysis.Functions);
    }

    private static void Check(SourceText source, ImmutableArray<Diagnostic> errors)
    {
        if (!errors.IsEmpty)
            throw new InvalidDataException(string.Join(Environment.NewLine, errors.Select(source.Format)));
    }

    // Bound calls have exactly one result. Preserve region boundaries, including
    // the parallel field copies that constitute one statement inside serial.
    private static string Scalar(string reference) =>
        reference.EndsWith(".result", StringComparison.Ordinal) ? reference[..^7] : reference;

    private static void WriteBody(StringBuilder output, Step[] steps, string indent)
    {
        foreach (var step in steps)
        {
            if (step.Op is "par" or "serial")
            {
                output.AppendLine($"{indent}{step.Op} {step.Id} {{");
                WriteBody(output, step.Body!, indent + "    ");
                output.AppendLine(indent + "}");
                continue;
            }
            string[] args = Array.ConvertAll(step.Args ?? [], Scalar);
            string expression = step.Op switch
            {
                "copy" => args[0],
                "const" => step.Value!.Value.ToString(CultureInfo.InvariantCulture),
                "call" => $"{step.Function}({string.Join(", ", args)})",
                "add" => $"{args[0]} + {args[1]}",
                "sub" => $"{args[0]} - {args[1]}",
                "mul" => $"{args[0]} * {args[1]}",
                "div" => $"{args[0]} / {args[1]}",
                "mod" => $"{args[0]} % {args[1]}",
                _ => throw new InvalidDataException($"Unsupported domain operation '{step.Op}' at '{step.Id}'.")
            };
            output.AppendLine($"{indent}var {step.Id} = {expression};");
        }
    }

    // The stock lexer treats '>' as unexpected. Collapse just the two closed
    // list forms for the parser, retaining source offsets and all other errors.
    private static string Specialize(SourceText source, HashSet<string> hidden)
    {
        InvalidDataException Error(TextSpan span, string message) =>
            new(source.Format(new("TYPE01", message, span)));

        var lexed = Lexer.Lex(source.Text);
        var tokens = lexed.Tokens;
        var normalized = ImmutableArray.CreateBuilder<SyntaxToken>();
        var lists = new Dictionary<int, int>();
        var closers = new HashSet<TextSpan>();
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            normalized.Add(token);
            if (token.Text != "List" || i + 2 >= tokens.Length || tokens[i + 1].Text != "<" ||
                tokens[i + 2].Kind == TokenKind.Number) continue;
            if (i + 3 >= tokens.Length || tokens[i + 3].Text != ">" || tokens[i + 2].Text is not ("text" or "byte"))
                throw Error(token.Span, "Expected only List<text> or List<byte> parameters.");
            lists.Add(token.Span.Start, i);
            closers.Add(tokens[i + 3].Span);
            i += 3;
        }
        Check(source, [.. lexed.Diagnostics.Where(d => !closers.Contains(d.Span))]);
        var parsed = Parser.Parse(new(normalized.DrainToImmutable(), []));
        Check(source, parsed.Diagnostics);

        var edits = new List<TextChange>();
        foreach (var function in parsed.Root.Functions)
        {
            if (function.Name.Text == "Size")
                throw Error(function.Name.Span, "Size is reserved for list parameters.");
            var sizes = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < function.ParameterTypes.Length; i++)
            {
                var type = function.ParameterTypes[i];
                if (!lists.Remove(type.Span.Start, out int at)) continue;
                bool text = tokens[at + 2].Text == "text";
                sizes[function.Parameters[i].Text] = text ? "Count" : "ByteCount";
                edits.Add(new(type.Span, text ? "lines" : "bytes"));
                // Delete the angle brackets and element, preserving interior trivia.
                for (int j = 1; j <= 3; j++)
                    edits.Add(new(tokens[at + j].Span, j == 3 && tokens[at + 4].LeadingTrivia.IsEmpty ? " " : ""));
            }
            foreach (var call in function.DescendantNodes().OfType<InvocationSyntax>())
            {
                if (hidden.Contains(call.Name.Text))
                    throw Error(call.Name.Span, $"Facade cannot call typed helper '{call.Name.Text}' after erasure.");
                if (call.Name.Text != "Size") continue;
                if (call.Arguments is not [{ Port: null } arg] || !sizes.TryGetValue(arg.Name.Text, out string? op))
                    throw Error(call.Span, $"Size needs a list parameter in '{function.Name.Text}'.");
                edits.Add(new(call.Name.Span, op));
            }
        }
        if (lists.Count != 0)
            throw Error(tokens[lists.Values.First()].Span, "List types are supported only on parameters.");
        return source.WithChanges(edits).Text;
    }
}
