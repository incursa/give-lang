// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Give offsets and .NET string indices both count UTF-16 code units.
internal sealed record Sample(int Input, int Expected, int Status = 0);
internal sealed record Refusal(string Positive, string Code, int Start, int Length);
internal sealed record Substitution(string Call, string Type);
internal sealed record Probe(string Id, string Source, Sample[] Samples, Refusal? Reject,
    Substitution[] Inference);

internal static partial class Corpus
{
    private const string Header = "namespace Sample; ";
    private const string Main = "public int main(int n)";
    private const string Id = "private T Id<T>(T x){return x;} ";
    private static string Body(string statements) => Main + "{" + statements + "}";
    private static string Return(string value) => Body("return " + value + ";");

    private static Probe Good(string id, string body, Sample[] samples, params Substitution[] inference) =>
        new(id, Header + body, samples, null, inference);

    // Mutate one part of a working program. Mark the exact diagnostic span in
    // the replacement, independently of the parser and the emitter under test.
    private static Probe Bad(Probe positive, string name, string before, string replacement, string code)
    {
        int at = positive.Source.IndexOf(before, StringComparison.Ordinal);
        int first = replacement.IndexOf('@'), last = replacement.LastIndexOf('@');
        if (positive.Reject != null || at < 0 || at != positive.Source.LastIndexOf(before, StringComparison.Ordinal) ||
            first < 0 || last <= first || replacement.Count(c => c == '@') != 2)
            throw new InvalidOperationException("Ambiguous mutation " + positive.Id + "/" + name);
        string source = positive.Source.Replace(before, replacement.Replace("@", ""), StringComparison.Ordinal);
        if (source == positive.Source) throw new InvalidOperationException("Empty mutation " + name);
        return new(positive.Id + "/" + name, source, [],
            new(positive.Id, code, at + first, last - first - 1), []);
    }

    internal static Probe[] All()
    {
        var probes = Controls().Concat(Generics()).Concat(Loops()).Concat(Lambdas()).Concat(Predicates())
            .Concat(Recursion()).Concat(NestedRecords()).Concat(Optionals()).Concat(Collections()).ToArray();
        var names = probes.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var probe in probes)
        {
            if ((probe.Reject == null) != (probe.Samples.Length > 0) ||
                probe.Samples.Any(s => s.Status is < 0 or > 3 || (s.Status != 0 && s.Expected != 0)) ||
                (probe.Reject is { } bad && names[bad.Positive].Reject != null))
                throw new InvalidOperationException("Invalid case " + probe.Id);
        }
        return probes;
    }

    private static IEnumerable<Probe> Controls()
    {
        var span = Good("control/offset", "/*📐*/\r\n" + Return("n + 2"),
            [new(-5, -3), new(0, 2), new(int.MaxValue, 0, 1)]);
        yield return span;
        yield return Bad(span, "unknown", "n + 2", "n + @missing@", "MS5105");

        var forward = Good("control/forward", Return("Width(n, 3)") +
            " int Width(int stop,int start){return stop-start;}",
            [new(8, 5), new(0, -3), new(int.MinValue, 0, 1)]);
        yield return forward;
        yield return Bad(forward, "argument", "Width(n, 3)", "Width(n, @true@)", "MS5108");

        var token = Good("control/token", "record Span{int start;int end;} " +
            "int Width(Span s){return s.end-s.start;} " + Return("Width(Span(3,n))"),
            [new(8, 5), new(3, 0), new(-3, -6)]);
        yield return token;
        yield return Bad(token, "member", "s.end", "s.@limit@", "MS5100");

        yield return Good("control/demand", Return("if(n<0){5}else{63/n}"),
            [new(-1, 5), new(0, 0, 2), new(7, 9)]);
    }
}
