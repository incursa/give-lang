// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.MapExecution;

// COMP-04. Vary syntax depth without changing the input type or the
// evaluation tree. Each split is a pure binding in the same scope.
internal static class Expressions
{
    private const int Seed = 37;
    private const string Head = "namespace Depth;";
    private const string Main = "public int main(int n){";

    private static IEnumerable<Probe> Chain(string name, int depth, Func<int, string, string> next,
        Sample[] samples, string helper = "", string start = "n")
    {
        string expression = start;
        var named = new StringBuilder($"var p0={start};");
        for (int i = 0; i < depth; i++)
        {
            expression = next(i, expression);
            named.Append($"var p{i+1}={next(i, "p" + i)};");
        }
        string prefix = Head + helper + Main;
        yield return new($"deep/{name}/{depth}/direct", prefix + $"return {expression};}}", samples);
        yield return new($"deep/{name}/{depth}/locals", prefix + $"{named}return p{depth};}}", samples);
    }

    public static IEnumerable<Probe> Cases()
    {
        foreach (int depth in new[] { 1, 63, 64 })
        {
            string incomplete = new string('(', depth) + "n" + new string(')', depth - 1);
            yield return Refusals.Reject($"reject/delimiter/{depth}", Head + Main +
                $"return {incomplete}@@;}}private int Next(int x){{return x;}}", "MS2001", "parse");
        }

        // The seven-term cycle 3, 6, 2, 5, 1, 4, 7 totals 28. Keep the
        // boundary sums independent of the expression construction.
        foreach (var (n, total) in new[] { (1, 3), (63, 252), (64, 255), (65, 261), (320, 1277) })
        {
            int last = int.MaxValue - total;
            Sample[] sums = [new(0, total), new(int.MinValue, int.MinValue + total),
                new(last, int.MaxValue), new(last + 1, ScalarFailure.Overflow)];
            foreach (var test in Chain("add", n, (i, x) => $"{x}+{1 + (Seed + 3*i) % 7}", sums))
                yield return test;
            foreach (var test in Chain("group", n, (_, x) => $"({x})",
                [new(int.MinValue, int.MinValue), new(0, 0), new(int.MaxValue, int.MaxValue)]))
                yield return test;
        }

        foreach (int depth in new[] { 1, 31, 32, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 66, 320 })
        foreach (var test in Chain("call", depth, (_, x) => $"Pass({x})",
            [new(-17, -17), new(0, 0), new(23, 23)], "private int Pass(int x){return x;}"))
            yield return test;

        foreach (int count in new[] { 1, 16, 17, 32 })
        foreach (var test in Chain("branch", count, (i, x) => $"if(n=={i}){{{Seed+i}}}else{{{x}}}",
            [new(0, Seed), new(count-1, Seed+count-1), new(count, 0), new(-1, ScalarFailure.DivisionByZero)],
            start: "1/(n+1)"))
            yield return test;

        foreach (int count in new[] { 2, 31, 32, 33, 64, 192, 255 })
        {
            var parameters = string.Join(',', Enumerable.Range(0, count).Select(i => "int p" + i));
            var arguments = string.Join(',', Enumerable.Range(1, count-1));
            string prefix = Head + $"private int Diff({parameters}){{return p0-p{count-1};}}" + Main;
            yield return new($"deep/arity/{count}", prefix + $"return Diff(n,{arguments});}}",
                [new(count, 1), new(0, 1-count), new(int.MinValue, ScalarFailure.Overflow)]);
            yield return Refusals.Reject($"reject/arity/{count}", prefix +
                $"return Diff(@false@,{arguments});}}", "MS5108");
        }

        string wide = string.Join(',', Enumerable.Range(0, 512).Select(i => "int p" + i));
        yield return new("deep/arity/unused", Head + $"private int Last({wide}){{return p511;}}" +
            Main + "return n;}", [new(17, 17)]);
        foreach (string access in new[] { "public", "internal" })
            yield return Refusals.Reject($"reject/arity/{access}", Head +
                $"{access} int Last({wide.Replace("int p32,", "int @p32@,")}){{return p511;}}" +
                Main + "return n;}", "MS5201");

        string fields = string.Join(',', Enumerable.Range(0, 33).Select(i => "Ticket t" + i));
        string tickets = string.Join(',', Enumerable.Repeat("Ticket(1)", 32));
        string kit = "namespace Kit;private record Ticket{int seat;}" +
            $"private int Total({fields}){{return t0.seat+t32.seat;}}" +
            $"public int Book(int n){{return Total({tickets},Ticket(n));}}";
        foreach (bool pin in new[] { false, true })
            yield return new("deep/arity/" + (pin ? "pin" : "source"),
                "namespace Travel;import Kit;" + Main + "return Book(n);}",
                [new(7, 8), new(int.MaxValue, ScalarFailure.Overflow)],
                Library: new("Kit", kit, pin, "Travel.main"));
    }
}
