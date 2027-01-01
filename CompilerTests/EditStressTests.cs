// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;

namespace Monad.Compiler;

/// <summary>Compare full analysis of edited snapshots with independently reconstructed text.</summary>
public static class EditStressTests
{
    private const string Path = "edits/seed.msf";
    private const string Sample =
        "/*🙂*/\r\nfn main(){let x=1;let a=call split(x);let b=call split(a.early);return{v=b.late};}\n" +
        "fn split(y){let k=add(y,y);return{early=k,late=y};}\r// tail";

    public static void Test()
    {
        Run(20261211, 96);
        ExpansionBoundary();
    }

    private static void ExpansionBoundary()
    {
        // Nine levels of double calls cost 1,022 steps in f0. A second call from
        // main exceeds v0's budget without invalidating either symbol reference.
        const string prefix = "fn main(){let a=call f0();";
        const string extra = "let b=call f0();";
        string text = prefix + "return{};}" + string.Concat(Enumerable.Range(0, 9).Select(i =>
            $"fn f{i}(){{let a=call f{i + 1}();let b=call f{i + 1}();return{{}};}}")) + "fn f9(){return{};}";
        var original = SyntaxTree.ParseText(text, Path);
        var over = original.WithChanges([new(new(prefix.Length, 0), extra)]);
        var limited = Analyze(over);
        string edited = text.Insert(prefix.Length, extra);
        Compare(limited, Analyze(SyntaxTree.ParseText(edited, Path)), edited);
        Require(limited.Emit.Diagnostics is [{ Code: "MS4001" } error] &&
            error.Span == new TextSpan(prefix.Length, extra.Length), "expansion diagnostic missed inserted call");
        int use = prefix.Length + extra.IndexOf("f0", StringComparison.Ordinal);
        Require(limited.Model.GetSymbolInfo(use) is { Kind: SymbolKind.Function, Name: "f0" },
            "lowering failure suppressed binding");
        var restored = Analyze(over.WithChanges([new(new(prefix.Length, extra.Length), "")]));
        Compare(restored, Analyze(original), text);
        Require(restored.Emit.Success, "removing over-budget call did not restore emission");
    }

    public static void Run(int seed, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var random = new Random(seed);
        string text = Sample;
        var current = Analyze(SyntaxTree.ParseText(text, Path));
        var reference = Analyze(SyntaxTree.ParseText(text, Path));
        for (int i = 0; i < count; i++)
        {
            try
            {
                var (changes, expected) = Batch(i % 24, text, random);
                string edited = text;
                // All spans refer to the same original text. Working backwards also preserves
                // the supplied order of multiple insertions at a single offset.
                foreach (var change in changes.Reverse())
                    edited = edited.Remove(change.Span.Start, change.Span.Length)
                        .Insert(change.Span.Start, change.NewText);

                var prior = current.Model.SyntaxTree;
                var source = prior.SourceText.WithChanges(changes);
                Require(source.Text == edited && source.Path == Path, "source edit");
                var next = Analyze(prior.WithChanges(changes));
                var fresh = Analyze(SyntaxTree.ParseText(edited, Path));
                Compare(next, fresh, edited);
                Compare(current, reference, text);
                if (expected == "clean") CheckCalls(next.Model, next.Emit, edited);
                else if (expected != null)
                    Require(!next.Emit.Success && next.Emit.Diagnostics.Any(d => d.Code.StartsWith(expected,
                        StringComparison.Ordinal)), $"expected {expected} diagnostic");

                text = edited;
                current = next;
                reference = fresh;
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Edit stress failed at seed {seed}, edit {i + 1}. {error.Message}", error);
            }
        }
    }

    // Walk through broken and repaired states, then keep several consecutive arbitrary edits
    // before restoring the document. This exercises valid bindings throughout long runs.
    private static (TextChange[] Changes, string? Expected) Batch(int step, string text, Random random)
    {
        int At(string value) => text.IndexOf(value, StringComparison.Ordinal);
        TextChange Replace(string value, string replacement) => new(new(At(value), value.Length), replacement);
        TextChange Insert(int at, string value) => new(new(at, 0), value);
        switch (step)
        {
            case 0:
                int literal = At("1");
                return ([Insert(literal, "/*"), Insert(literal, "*/"),
                    Replace("1", random.Next(2, 100000).ToString(CultureInfo.InvariantCulture))], "clean");
            case 1: return ([Replace("main()", "main(")], "MS2");
            case 2: return ([Insert(At("{"), ")")], "clean");
            case 3: return ([Insert(At("\n"), "\t")], "clean");
            case 4: return ([Replace("\t", "")], "clean");
            case 5: return ([Replace("*/", "*")], "MS2");
            case 6: return ([Insert(At("\r"), "/")], "clean");
            case 7: return ([Replace("fn split", "fn forward")], "MS3");
            case 8: return ([Replace("split", "forward"),
                new(new(text.LastIndexOf("split", StringComparison.Ordinal), 5), "forward")], "clean");
            case 9: return ([Replace("late=y", "other=y")], "MS3");
            case 10: return ([Replace(".late", random.Next(2) == 0 ? ".other" : ".early")], "clean");
            case 11: return ([Insert(At("🙂") + 1, "\0")], "clean");
            case 12: return ([Insert(text.Length, "\r\n"), Insert(text.Length, "\ud800")], "MS1");
            case 13: return ([new(new(0, text.Length), "")], "MS2");
            case 14: return ([Insert(0, Sample)], "clean");
            case 23: return ([new(new(0, text.Length), Sample)], "clean");
            default: return (Scatter(text.Length, random), null);
        }
    }

    private static TextChange[] Scatter(int length, Random random)
    {
        string[] fragments = ["", "(", "}", ";", "/*", "*/", "//", "\r", "\n", "\r\n", "fn ", "let ", "x", ".", "\0"];
        var changes = new TextChange[random.Next(1, 5)];
        int end = 0;
        for (int i = 0; i < changes.Length; i++)
        {
            int start = random.Next(end, length + 1);
            end = random.Next(start, Math.Min(start + 8, length) + 1);
            string insert = random.Next(5) == 0 ? ((char)random.Next(65536)).ToString()
                : fragments[random.Next(fragments.Length)];
            changes[i] = new(TextSpan.FromBounds(start, end), insert);
        }
        return changes;
    }

    // The scripted valid states have known definitions and producer IDs independent of reanalysis.
    private static void CheckCalls(SemanticModel model, EmitResult result, string text)
    {
        Require(result.Success && model.Diagnostics.IsEmpty, "valid edit failed");
        int declaration = text.LastIndexOf("fn ", StringComparison.Ordinal) + 3;
        int first = text.IndexOf("call ", StringComparison.Ordinal);
        int last = text.LastIndexOf("call ", StringComparison.Ordinal);
        foreach (int call in new[] { first, last })
            Require(model.GetSymbolInfo(call + 5) is { Kind: SymbolKind.Function } function &&
                function.Definition.Start == declaration, "forward call target");

        int use = text.IndexOf("v=b.", StringComparison.Ordinal) + 4;
        string port = text[use..text.IndexOf('}', use)];
        int definition = text.IndexOf(port + "=", StringComparison.Ordinal);
        Require(model.GetSymbolInfo(use) == new SymbolInfo(port, SymbolKind.ResultPort, new(definition, port.Length)),
            "result port target");
        var literal = model.SyntaxTree.Tokens.Single(t => t.Kind == TokenKind.Number);
        Require(result.Graph!.Nodes[0].Value == int.Parse(literal.Text, CultureInfo.InvariantCulture),
            "stale constant after replacement");
        Require(result.Graph.Outputs["v"] == (port == "early" ? "main/b/k" : "main/a/k"), "wrong output producer");
    }

    private static (SemanticModel Model, EmitResult Emit) Analyze(SyntaxTree tree) =>
        (SemanticModel.Create(tree), new Compilation(tree).Emit());

    private static void Compare((SemanticModel Model, EmitResult Emit) actual,
        (SemanticModel Model, EmitResult Emit) fresh, string text)
    {
        var tree = actual.Model.SyntaxTree;
        var other = fresh.Model.SyntaxTree;
        var source = tree.SourceText;
        Require(source.Text == text && source.Path == Path && tree.ToFullString() == text, "snapshot text or path");
        Tokens(tree.Tokens, other.Tokens);
        Tokens(tree.MissingTokens, other.MissingTokens);
        Require(tree.Root.Span == other.Root.Span && tree.Root.DescendantNodes().Select(Shape)
            .SequenceEqual(other.Root.DescendantNodes().Select(Shape)), "syntax structure");

        Diagnostics(tree.Diagnostics, other.Diagnostics);
        Diagnostics(actual.Model.Diagnostics, fresh.Model.Diagnostics);
        Diagnostics(actual.Emit.Diagnostics, fresh.Emit.Diagnostics);
        Positions(actual.Model, fresh.Model, text);

        var result = actual.Emit;
        var expected = fresh.Emit;
        Require(result.Locations.Count == expected.Locations.Count &&
            result.Locations.All(p => p.Value.End <= text.Length && expected.Locations.TryGetValue(p.Key, out var span)
                && span == p.Value), "binding locations");
        Require(result.Success == expected.Success, "emission status");
        if (result.Success)
        {
            Require(Format.Json(result.Source) == Format.Json(expected.Source), "bound source");
            Verifier.Verify(result.Graph!);
            Require(Validation.SameGraph(result.Graph!, expected.Graph!), "emitted graph");
        }
        else Require(result.Source == null && result.Graph == null && !result.Diagnostics.IsEmpty,
            "failed compilation leaked output");

        static (Type, TextSpan) Shape(SyntaxNode node) => (node.GetType(), node.Span);

        void Diagnostics(ImmutableArray<Diagnostic> left, ImmutableArray<Diagnostic> right)
        {
            Require(left.Length == right.Length, "diagnostic count");
            for (int i = 0; i < left.Length; i++)
            {
                var d = left[i];
                Require(d.Code == right[i].Code && d.Span == right[i].Span && d.Span.End <= text.Length,
                    "diagnostic code or span");
                Require(source.Format(d) == other.SourceText.Format(right[i]), "diagnostic rendering");
            }
        }
    }

    private static void Tokens(ImmutableArray<SyntaxToken> left, ImmutableArray<SyntaxToken> right)
    {
        Require(left.Length == right.Length, "token count");
        for (int i = 0; i < left.Length; i++)
        {
            var a = left[i];
            var b = right[i];
            Require(a.Kind == b.Kind && a.IsMissing == b.IsMissing && a.Span == b.Span && a.Text == b.Text &&
                a.LeadingTrivia.SequenceEqual(b.LeadingTrivia), "token or leading trivia");
        }
    }

    private static void Positions(SemanticModel model, SemanticModel fresh, string text)
    {
        var tree = model.SyntaxTree;
        var source = tree.SourceText;
        // Paint child spans in preorder so deeper nodes replace their parents. This also
        // independently checks navigation on skipped text, zero-width repairs and EOF.
        var owners = new SyntaxNode[text.Length + 1];
        Array.Fill(owners, fresh.SyntaxTree.Root);
        foreach (var child in fresh.SyntaxTree.Root.DescendantNodes())
            Array.Fill(owners, child, child.Span.Start, child.Span.Length);

        int line = 0, column = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            Require(source.GetLinePosition(i) == (line, column) && source.GetOffset(line, column) == i,
                "UTF-16 line map");
            var token = tree.FindToken(i);
            Require(i == text.Length ? token.Kind == TokenKind.EndOfFile :
                token.FullSpan.Start <= i && i < token.FullSpan.End, "token ownership");
            var node = tree.FindNode(i);
            var expected = owners[i];
            Require(node.GetType() == expected.GetType() && node.Span == expected.Span, "node lookup");
            var symbol = model.GetSymbolInfo(i);
            Require(symbol == fresh.GetSymbolInfo(i), "symbol lookup");
            if (symbol != null)
                Require(model.Diagnostics.IsEmpty && i >= token.Span.Start && token.Text == symbol.Name &&
                    text.AsSpan(symbol.Definition.Start, symbol.Definition.Length).SequenceEqual(symbol.Name),
                    "stale symbol definition");

            if (i == text.Length) break;
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                line++;
                column = 0;
            }
            else column++;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
