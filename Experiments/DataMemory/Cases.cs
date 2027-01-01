// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.TextKind;

namespace Monad.DataMemory;

internal sealed record Example(string Name, DataGraph Graph, string Source, string? Result)
{
    public Dictionary<int, bool> Truth { get; init; } = [];
    public int[] Skipped { get; init; } = [];
    public int? FailedPrerequisite { get; init; }
    public string? ProviderEnd { get; init; }

    private static DataNode N(int id, string op, TextKind kind, params int[] inputs) =>
        new(id, op, kind, [.. inputs], new TextSpan(id, 1));

    private static DataNode Read() => N(1, "ReadText", TextKind.Text) with { Resource = "rate" };

    public static IEnumerable<Example> All()
    {
        yield return new("identity", new([], 0), "", "");
        yield return new("unused", new([
            Read(), N(2, "ParseInt", Int, 0), N(3, "Trim", TextKind.Text, 0)
        ], 3), " abc ", "abc") { Skipped = [1, 2] };
        yield return new("fanout", new([
            N(1, "SplitLines", Lines, 0), N(2, "Reverse", Lines, 1), N(3, "JoinLines", TextKind.Text, 2),
            N(4, "Sort", Lines, 1), N(5, "JoinLines", TextKind.Text, 4), N(6, "Concat", TextKind.Text, 3, 5)
        ], 6), "b\na\nc", "c\na\nba\nb\nc");
        yield return new("duplicate-edge", new([
            N(1, "Utf8", Bytes, 0), N(2, "ConcatBytes", Bytes, 1, 1), N(3, "Hex", TextKind.Text, 2)
        ], 3), "Å", "c385c385");
        yield return Wide(64);
        yield return new("after", new([
            N(1, "Trim", TextKind.Text, 0), N(2, "Utf8", Bytes, 0), N(3, "Copy", TextKind.Text, 1) with { After = [2] }
        ], 3), " abc ", "abc");
        yield return new("after-failure", new([
            N(1, "Trim", TextKind.Text, 0), N(2, "ParseInt", Int, 0), N(3, "Copy", TextKind.Text, 1) with { After = [2] }
        ], 3), " abc ", null) { FailedPrerequisite = 2 };

        // Total operations may finish before the decision. Slot 2 already
        // exists when the choice resolves. If true, lose it immediately while
        // slot 4 still needs the original source.
        foreach (bool chosen in new[] { true, false })
            yield return new(chosen ? "collapse" : "keep", new([
                N(1, "Length", Int, 0), N(2, "FormatInt", TextKind.Text, 1),
                N(3, "Const", Int) with { Literal = chosen ? -1 : 0 },
                N(4, "Trim", TextKind.Text, 0) with { Guards = [3] }, N(5, "Select", TextKind.Text, 3, 4, 2)
            ], 5), " a ", chosen ? "a" : "3")
            {
                Truth = { [3] = chosen }, Skipped = chosen ? [] : [4]
            };

        // Encoding may hit a size limit. Keep its input available, but do not
        // start either conversion while its only possible user is undecided.
        foreach (bool chosen in new[] { true, false })
            yield return new(chosen ? "defer-drop" : "defer-use", new([
                N(1, "Utf8", Bytes, 0), N(2, "Hex", TextKind.Text, 1),
                N(3, "Const", Int) with { Literal = chosen ? -1 : 0 },
                N(4, "Trim", TextKind.Text, 0) with { Guards = [3] }, N(5, "Select", TextKind.Text, 3, 4, 2)
            ], 5), " a ", chosen ? "a" : "206120")
            {
                Truth = { [3] = chosen }, Skipped = chosen ? [1, 2] : [4]
            };

        // Choosing 4 drops one edge to 2. The final concatenation still needs 2.
        yield return new("collapse-shared", new([
            N(1, "Utf8", Bytes, 0), N(2, "Hex", TextKind.Text, 1),
            N(3, "Const", Int) with { Literal = 1 },
            N(4, "Trim", TextKind.Text, 0) with { Guards = [3] }, N(5, "Select", TextKind.Text, 3, 4, 2),
            N(6, "Concat", TextKind.Text, 5, 2)
        ], 6), " a ", "a206120") { Truth = { [3] = true } };

        // Only a negative guard keeps the predicate live after its creation.
        yield return new("negative-guard", new([
            N(1, "Const", Int) with { Literal = 0 }, N(2, "Trim", TextKind.Text, 0) with { Guards = [-1] },
            N(3, "Copy", TextKind.Text, 0) with { After = [2] }
        ], 3), " x ", " x ") { Truth = { [1] = false } };

        yield return new("guarded-skip", new([
            N(1, "Const", Int) with { Literal = 1 }, N(2, "ParseInt", Int, 0) with { Guards = [-1] },
            N(3, "Copy", TextKind.Text, 0) with { After = [2] }
        ], 3), " x ", " x ") { Truth = { [1] = true }, Skipped = [2] };

        foreach (string end in new[] { "canceled", "ok", "failed" })
            yield return new($"late-{end}", new([
                Read(), N(2, "Trim", TextKind.Text, 0), N(3, "Length", Int, 0), N(4, "Select", TextKind.Text, 3, 2, 1)
            ], 4), " beta ", "beta") { Truth = { [3] = true }, ProviderEnd = end };

        foreach (int steps in new[] { 8, 64, 256 }) yield return Repeat(steps, "abcd");
        yield return Repeat(64, new string('x', 65536));
    }

    private static Example Wide(int width)
    {
        var nodes = new List<DataNode>();
        for (int i = 1; i <= width; i++) nodes.Add(N(i, "Copy", TextKind.Text, 0));
        int accumulator = 1;
        for (int i = 2; i <= width; i++)
        {
            nodes.Add(N(nodes.Count + 1, "Concat", TextKind.Text, accumulator, i));
            accumulator = nodes.Count;
        }
        return new($"wide-{width}", new([.. nodes], accumulator), "x", new string('x', width));
    }

    private static Example Repeat(int count, string source)
    {
        var nodes = Enumerable.Range(1, count).Select(i => i % 2 == 1
            ? N(i, "Utf8", Bytes, i - 1) : N(i, "DecodeUtf8", TextKind.Text, i - 1));
        return new($"repeat-{count}", new([.. nodes], count), source, source);
    }
}
