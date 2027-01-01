// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace CompilerBench;

internal enum Edit { Comment, Literal, BadCharacter, DeleteDelimiter, RenameHelper }

internal readonly record struct Change(Edit Kind, int Offset, string Replacement)
{
    public string Apply(string text) =>
        string.Concat(text.AsSpan(0, Offset), Replacement.AsSpan(), text.AsSpan(Offset + 1));
}

// Each edit starts from the same clean document. Unused definitions still exercise
// whole-file validation, while the capped reachable set stays within the v0 budget.
internal sealed class Workload
{
    public string Text { get; }
    public int Calls { get; }
    public int Functions { get; }
    private readonly List<int> comments = [];
    private readonly List<int> delimiters = [];
    private readonly List<int> declarations = [];

    public Workload(int kib)
    {
        int length = kib * 1024;
        Calls = Math.Min(96, kib * 2);
        var text = new StringBuilder("fn main() {\n  let x = 1;\n");
        for (int i = 0; i < Calls; i++)
            text.Append($"  let p{i} = call h{i}(x);\n");
        text.Append("  return { value = p0.sum };\n}\n");
        for (int i = 0; ; i++)
        {
            string body = $"fn h{i}(a) {{\n  // change this local comment\n  let b = add(a,a);\n" +
                          "  let c = add(b,a);\n  let d = add(c,b);\n  return { sum = d };\n}\n";
            if (text.Length + body.Length > length) break;
            declarations.Add(text.Length + 3);
            comments.Add(text.Length + body.IndexOf("change", StringComparison.Ordinal));
            delimiters.Add(text.Length + body.IndexOf(");", StringComparison.Ordinal));
            text.Append(body);
        }
        if (declarations.Count < Calls) throw new InvalidOperationException("Insufficient helper definitions.");
        Functions = declarations.Count + 1;
        Text = text.Append(' ', length - text.Length).ToString();
    }

    public Change[] Changes(int seed, int count)
    {
        var random = new Random(seed);
        var changes = new Change[count];
        int literal = Text.IndexOf("1;", StringComparison.Ordinal);
        for (int i = 0; i < count; i++)
        {
            int helper = random.Next(declarations.Count);
            changes[i] = (Edit)(i % 5) switch
            {
                Edit.Comment => new(Edit.Comment, comments[helper], ((char)random.Next('A', 'Z' + 1)).ToString()),
                Edit.Literal => new(Edit.Literal, literal, random.Next(2, 10).ToString()),
                Edit.BadCharacter => new(Edit.BadCharacter, declarations[helper] - 1, "?"),
                Edit.DeleteDelimiter => new(Edit.DeleteDelimiter, delimiters[helper], ""),
                _ => new(Edit.RenameHelper, declarations[random.Next(Calls)], "z")
            };
        }
        random.Shuffle(changes);
        return changes;
    }
}
