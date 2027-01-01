// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.MapExecution;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    private bool ConsoleMain => IsGive && package == null && Tree.Root is
        { Types.IsEmpty: true, Theorems.IsEmpty: true, Functions: [{ Name.Text: "main", ReturnType.Text: "int" }] };

    private static Signature? ConsoleSignature(ConsoleOperation operation, FunctionSyntax function, bool inLambda)
    {
        if (function.ConstantKeyword != null || operation.Role != ConsoleRole.Measurement &&
            (function.Name.Text != "main" || inLambda) ||
            operation.Role == ConsoleRole.Input && !function.Parameters.IsEmpty) return null;
        bool output = operation.Role == ConsoleRole.Output;
        var parameters = operation.Inputs.Select((type, i) => (output, i) switch
        {
            (true, 0) => "text | scalar value",
            (true, _) => "text style",
            (false, 0) => type + " value",
            _ => type + " index"
        }).ToArray();
        return new(operation.Member, parameters, output ? null : operation.Result);
    }

    private static string ConsoleDescription(string name) => name switch
    {
        "Console.Write" => " · Flush text, an integer, bit, char or bool without a newline.",
        "Console.WriteLine" => " · Append a newline. Call WriteLine() for a blank line.",
        "Console.WriteStyled" => " · Apply a style such as \"bold cyan\" to this write only.",
        "Console.WriteLineStyled" => " · Write styled text followed by a newline. Plain streams still check the style.",
        "Console.SupportsStyle" => " · True if this host can apply emphasis.",
        "Console.SupportsColor" => " · True if this host can apply colors.",
        "Console.IsInteractive" => " · True for a live input and output terminal. Redirected pipes return false.",
        "Console.GraphemeCount" => " · Count extended grapheme clusters without normalizing the text.",
        "Console.GraphemeAt" => " · Return the grapheme at a zero-based index. Outside the text this fails with Bounds.",
        "Console.DisplayWidth" => " · Estimate monospace cells for one line. Control characters fail with InvalidValue.",
        "Console.Read" => " · Read one Unicode scalar. Newlines become 10 and EOF returns -1.",
        "Console.ReadLine" => " · Read a line without its newline. At EOF this fails with InvalidValue.",
        "Console.HasLine" => " · Wait for input without consuming it. False at EOF, true for a blank line.",
        _ => ""
    };

    private SyntaxToken? ConsoleCall()
    {
        var tokens = Tree.Tokens;
        var call = tokens.FirstOrDefault(t => t.Text == "Console" && t.Span.Start > Tree.Root.Functions[0].Name.Span.End);
        return call != null && tokens.AsSpan()[tokens.IndexOf(call)..] is
            [_, { Kind: Dot }, { Text: var method }, { Kind: OpenParen }, ..] &&
            ConsoleOperations.Find("Console." + method) != null ? call : null;
    }

    private string DiagnosticMessage(Diagnostic diagnostic)
    {
        if (!ConsoleMain) return diagnostic.Message;
        if (diagnostic.Code == "GV2040" && ConsoleCall() != null)
            return "Every path through main must return an int. Use return 0; for a successful exit.";
        if (!ConsoleHints && diagnostic.Code is "GV2021" or "MS5105" or "GV2011" &&
            ConsoleCall() is { } call && Tree.Tokens[Tree.Tokens.IndexOf(call) + 2] is { } operation &&
            (diagnostic.Span == call.Span || diagnostic.Span == operation.Span))
            return Tree.Tokens[0].Text == "namespace"
                ? $"Add import Give.Console; after the namespace to use Console.{operation.Text}."
                : $"For Console.{operation.Text}, start with namespace Learn; then import Give.Console; and declare public int main.";
        return diagnostic.Message;
    }

    // A Quick Fix only edits the requesting buffer. Keep the user's statements,
    // comments and line endings, and never grant an import on open or on Run.
    private object? ConsoleStarter(int start, int end)
    {
        if (!ConsoleMain || !Tree.Diagnostics.IsEmpty || diagnostics.IsEmpty ||
            diagnostics.Any(d => d.Code is not ("GV2021" or "GV2040" or "MS5105" or "GV2011")) ||
            !diagnostics.Any(d => d.Span.Start <= end && start <= d.Span.End)) return null;

        var tokens = Tree.Tokens;
        if (tokens[^2].Kind != CloseBrace || tokens.Count(t => t.Kind == OpenBrace) != 1) return null;
        if (ConsoleCall() is not { } call) return null;

        string newline = Source.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var changes = new List<TextChange>();
        if (!Tree.ImportsConsole)
        {
            var first = tokens[0];
            string import = "import Give.Console;" + newline + newline;
            if (first.Text == "int")
                changes.Add(new(new(first.Span.Start, 0), "namespace Learn;" + newline + import + "public "));
            else if (first.Text == "namespace" && tokens.FirstOrDefault(t => t.Text == "public") is { } access)
                changes.Add(new(new(access.Span.Start, 0), import));
            else return null;
        }
        if (diagnostics.Any(d => d.Code == "GV2040"))
        {
            int close = tokens[^2].Span.Start;
            string Prefix(int at) => Source.Text[Source.GetOffset(Source.GetLinePosition(at).Line, 0)..at];
            var indent = Prefix(close);
            string insertion;
            if (string.IsNullOrWhiteSpace(indent))
            {
                string leading = Prefix(call.Span.Start);
                string extra = string.IsNullOrWhiteSpace(leading) && leading.Length > indent.Length &&
                    leading.StartsWith(indent, StringComparison.Ordinal) ? leading[indent.Length..] : "    ";
                insertion = extra + "return 0;" + newline + indent;
            }
            else insertion = (char.IsWhiteSpace(Source.Text[close - 1]) ? "" : " ") + "return 0; ";
            changes.Add(new(new(close, 0), insertion));
        }
        if (changes.Count == 0) return null;
        var proposed = Tree.WithChanges(changes);
        if (!proposed.ImportsConsole || !DataCompiler.BindGive(proposed).Diagnostics.IsEmpty) return null;
        var edits = changes.Select(c => new { range = Range(c.Span), newText = c.NewText });
        var document = new { textDocument = new { uri, version }, edits };
        return new { title = "Complete Give console program", kind = "quickfix",
            edit = new { documentChanges = new[] { document } } };
    }
}
