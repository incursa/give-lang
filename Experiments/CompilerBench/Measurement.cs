// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics;
using Monad;
using Monad.Compiler;

namespace CompilerBench;

internal readonly record struct Cost(long Ticks, long Bytes)
{
    public static Cost Start() => new(Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());
    public Cost Elapsed() => new(Stopwatch.GetTimestamp() - Ticks, GC.GetAllocatedBytesForCurrentThread() - Bytes);
    public static Cost operator +(Cost a, Cost b) => new(a.Ticks + b.Ticks, a.Bytes + b.Bytes);
    public double Milliseconds => Ticks * 1000.0 / Stopwatch.Frequency;
}

internal readonly record struct Measurement(Cost Index, Cost Lex, Cost Parse, Cost? Bind, Cost? Lower,
    ImmutableArray<Diagnostic> Diagnostics)
{
    public Cost Syntax => Lex + Parse;
    public Cost Analysis => Index + Syntax + Bind!.Value;

    public static Measurement Run(string text)
    {
        var start = Cost.Start();
        var source = new SourceText(text);
        var index = start.Elapsed();

        start = Cost.Start();
        var tokens = Lexer.Lex(source.Text);
        var lex = start.Elapsed();

        start = Cost.Start();
        var parsed = Parser.Parse(tokens);
        var parse = start.Elapsed();
        if (!tokens.Diagnostics.IsEmpty || !parsed.Diagnostics.IsEmpty)
            return new(index, lex, parse, null, null,
                [.. tokens.Diagnostics.Concat(parsed.Diagnostics).OrderBy(d => d.Span.Start)]);

        start = Cost.Start();
        var bound = Binder.Bind(parsed.Root);
        var bind = start.Elapsed();
        if (bound.Source is null || !bound.Diagnostics.IsEmpty)
            return new(index, lex, parse, bind, null, bound.Diagnostics);

        start = Cost.Start();
        var graph = Frontend.Lower(bound.Source);
        var lower = start.Elapsed();
        if (!graph.Outputs.ContainsKey("value")) throw new InvalidOperationException("Missing result.");
        return new(index, lex, parse, bind, lower, bound.Diagnostics);
    }

    public void Validate(string text, Edit edit)
    {
        // Use the public snapshot facade for an independent replay outside the measured series.
        var tree = SyntaxTree.ParseText(text);
        if (tree.ToFullString() != text) throw new InvalidOperationException($"Lossy round trip for {edit}.");
        var diagnostics = tree.Diagnostics.IsEmpty ? Binder.Bind(tree.Root).Diagnostics : tree.Diagnostics;
        bool expected = edit switch
        {
            Edit.Comment or Edit.Literal => Lower.HasValue && Bind.HasValue && Diagnostics.IsEmpty,
            Edit.BadCharacter => Bind is null && Diagnostics is [{ Code: "MS1001" }],
            Edit.DeleteDelimiter => Bind is null && Diagnostics is [{ Code: "MS2001" }],
            Edit.RenameHelper => Bind.HasValue && Lower is null && Diagnostics is [{ Code: "MS3010" }],
            _ => false
        };
        if (!expected || !diagnostics.SequenceEqual(Diagnostics))
            throw new InvalidOperationException($"Unexpected phase or unstable diagnostics for {edit}: {string.Join(", ", Diagnostics)}");
    }
}
