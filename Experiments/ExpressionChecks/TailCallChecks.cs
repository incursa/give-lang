// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class CountedStartChecks
{
    private static void TailCalls()
    {
        int before = checks;
        TailCases("""
            int Total(int left, int paid) {
                if (left <= 0) { return paid; }
                return Total(left - 1, paid + left);
            }
            """, "Total(n,4)", n => n <= 0 ? 4 : 4 + n*(n+1)/2, n => Math.Max(0, n),
            int.MinValue, -1, 0, 1, 9, 47);

        TailCases("""
            int Swap(int a, int count, int b) {
                if (count > 0) { return Swap(b, count - 1, a); }
                else { return a; }
            }
            """, "Swap(42,n,17)", n => n > 0 && (n & 1) == 1 ? 17 : 42, n => Math.Max(n, 0),
            -1, 0, 1, 2, 3, 4, 19);
        TailCases("""
            int Credit(int amount) { return amount * 3; }
            int Walk(int cursor, int last, int total) {
                return if(cursor < last) { Walk(cursor + 2, last, total + Credit(cursor)) } else { total };
            }
            """, "Walk(-4,n,0)", n =>
            {
                int sum = 0;
                for (int i = -4; i < n; i += 2) sum += 3*i;
                return sum;
            }, n => Math.Max(0, (n+5)/2), -9, -4, -3, 0, 1, 8, 9, 27);
        TailCases("""
            int Down(int count, int end) {
                if (count > end) { return Down(count - 3, end); }
                return count;
            }
            """, "Down(n,-2)", n => n <= -2 ? n : n-3*((n+4)/3), n => Math.Max(0,(n+4)/3),
            -20, -3, -2, -1, 0, 4, 40);

        // A syntactically present next argument can be completely dormant.
        // Forcing the whole product just to observe progress would fail.
        TailCases("""
            int Steps(int left, int useful, int ignored) {
                if (left <= 0) { return useful; }
                return Steps(left - 1, useful + 1, 1 / (left - left));
            }
            """, "Steps(n,7,1/(n-n))", n => 7 + Math.Max(0,n), n => Math.Max(0,n), 0, 1, 3, 50);
        TailCases("""
            int Exact(int left, int ignored) {
                if (left <= 0) { return 97; }
                return Exact(left - 1, 1/(left-left));
            }
            """, "Exact(n,0)", _ => 97, n => Math.Max(n, 0), 0, 1, 15);

        TailCases("""
            int End(int cursor, int last) {
                if (cursor >= last) { return cursor; }
                return End(cursor + 2, last);
            }
            """, "End(n,2147483647)", n => n == int.MaxValue-1 ? ScalarFailure.Overflow : (object)int.MaxValue,
            null, int.MaxValue-2, int.MaxValue-1, int.MaxValue);
        TailCases("""
            int Increment(int count, int value) {
                if (count <= 0) { return value; }
                return Increment(count-1, value+1);
            }
            """, "Increment(n,2147483646)", n => n <= 0 ? 2147483646 :
                n == 1 ? (object)int.MaxValue : ScalarFailure.Overflow, null, -1, 0, 1, 2, 30);
        TailCases("""
            int Last(int cursor, int last) {
                if (cursor >= last) { return 42; }
                return Last(cursor + 1, last);
            }
            """, "Last(1/(n-n),2147483647+n)", _ => ScalarFailure.DivisionByZero, null, 1, 2);
        TailGuards();
        TailBudget();
        TailLibrary();
        TailRefusals();
        Console.WriteLine($"PASS {checks-before} bounded tail call checks");
    }

    private static IEnumerable<Invoke> TailEngines(string methods, string body)
    {
        var source = new SourceText(methods + " int main(int n) {return " + body + ";}", "Visits.gv");
        var syntax = SyntaxTree.ParseGiveText(source);
        var result = DataCompiler.AnalyzeGive(syntax);
        var plan = result.Scalar ?? throw new Exception(source.Text + "\n" + string.Join("\n", result.Diagnostics));
        Check(syntax.Root.UsesBoundedTailCalls && plan.Version == ScalarPlan.CountedRangeSchema, "tail call feature");
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        yield return (n, t, o) => ScalarRunner.RunChecked(scalar, n, t, o);
        yield return (n, t, o) => ScalarRunner.Run(scalar, n, t, o);
        var program = new GivePackage([new($"namespace Visits; {methods} public int main(int n) {{return {body};}}",
            "Visits.gv")]).Model;
        foreach (var run in Engines(program, "Visits.main")) yield return run;
    }

    private static void TailCases(string methods, string call, Func<int, object> expected, Func<int, int>? visits,
        params int[] inputs)
    {
        foreach (var run in TailEngines(methods, call))
        foreach (int input in inputs)
        {
            List<IterationEvent> events = [];
            var actual = Observe(() => run(input, default, new(128, events.Add)));
            Check(actual.Equals(expected(input)), $"{call} at {input}: {actual} vs {expected(input)}");
            if (visits != null)
                Check(events.Count(e => e.Phase == IterationPhase.Visit) == visits(input),
                    $"wrong number of transfers for {call} at {input}");
        }
    }

    private const string Countdown = """
        int Lower(int n, int result) {
            if (n <= 0) { return result; }
            return Lower(n-1, result+1);
        }
        """;

    private static void TailGuards()
    {
        TailCases("""
            int PostFee(int left, int paid) {
                if (left <= 0 || paid >= 6 || 10 / (6 - paid) < 0) { return paid; }
                return PostFee(left - 1, paid + 2);
            }
            """, "PostFee(n,0)", n => 2 * Math.Clamp(n, 0, 3), n => Math.Clamp(n, 0, 4),
            int.MinValue, 0, 1, 3, 4, 30, int.MaxValue);

        TailCases("""
            int Visit(int i, int end, int total) {
                if (i < end && i < 7 && 8 / (7 - i) > 0) {
                    return Visit(i + 2, end, total + i);
                }
                return total;
            }
            """, "Visit(1,n,0)", n => n <= 1 ? 0 : n <= 3 ? 1 : n <= 5 ? 4 : 9,
            n => n <= 1 ? 0 : n <= 3 ? 1 : n <= 5 ? 2 : n <= 7 ? 3 : 4,
            -10, 0, 1, 2, 3, 4, 5, 6, 7, 8, int.MaxValue);

        // An additional test is itself demanded. It can skip the transfer,
        // fail on a later visit or stay dormant when the range is empty.
        TailCases("""
            int ReadCap(int n, int i) {
                if (i >= n || 72 / (2 - i) < 0) { return 55; }
                return ReadCap(n, i + 1);
            }
            """, "ReadCap(n,0)", n => n <= 2 ? 55 : (object)ScalarFailure.DivisionByZero,
            null, -1, 0, 1, 2, 3, 4, int.MaxValue);

        // An ignored transfer argument must remain dormant even when a
        // different argument determines whether to take another step.
        TailCases("""
            int CapCount(int left, int count, int unused) {
                if (left > 0 && (count < 8 || count > 99)) {
                    return CapCount(left - 1, count + 1, 1 / (left - left));
                }
                return count;
            }
            """, "CapCount(n,0,1/(n-n))", n => Math.Clamp(n,0,8), n => Math.Clamp(n,0,9),
            -2, 0, 3, 8, 9, int.MaxValue);
    }

    private static void TailBudget()
    {
        foreach (var run in TailEngines(Countdown, "Lower(n, 3)"))
        {
            Check(run(0, default, new(0)).Equals(3), "base case consumed a visit");
            Check(run(52, default, new(52)).Equals(55), "exact budget");
            Check(Observe(() => run(int.MaxValue, default, new(52))).Equals(("limit",52L)), "budget not charged");
            using var cts = new CancellationTokenSource();
            int visits = 0;
            try
            {
                run(int.MaxValue, cts.Token, new(50, e =>
                {
                    if (e.Phase == IterationPhase.Visit && ++visits == 9) cts.Cancel();
                }));
                throw new Exception("missed cancellation");
            }
            catch (OperationCanceledException e)
            {
                Check(cts.Token == e.CancellationToken && visits == 9, "original cancellation token or visit count");
            }
            Check(run(13, default, new(13)).Equals(16), "state leaked after cancellation");
        }
    }

    private static void TailLibrary()
    {
        var library = new SourceText("namespace Hours; private " + Countdown +
            " public int Total(int n) { return Lower(n,7); }", "Hours.gv");
        var client = new SourceText("namespace Quote; import Hours; public int main(int n) {return Total(n);}", "Quote.gv");
        var module = GiveModule.Create("Hours", [library]).Write();
        var text = Encoding.UTF8.GetString(module);
        Check(text.Contains("""["boundedTailCalls"]"""), "source carries tail-call requirement");
        var pin = GiveModule.Read(module, Convert.ToHexStringLower(SHA256.HashData(module)));
        Check(pin.Write().SequenceEqual(module), "tail call round trip");
        var original = new GivePackage([client, library], entries: ["Quote.main"]).Model;
        var linked = new GivePackage([client], modules: [pin], entries: ["Quote.main"]).Model;
        Check(original.Write().SequenceEqual(linked.Write()), "tail call source vs pin");
        foreach (var run in Engines(linked, "Quote.main"))
            Check(run(40, default, new(40)).Equals(47), "consumer of pinned total");
        foreach (var replacement in new[] { "cursorLoops", "other", "boundedTailCalls\",\"boundedTailCalls" })
        {
            var bad = Encoding.UTF8.GetBytes(text.Replace("boundedTailCalls", replacement));
            Reject(() => GiveModule.Read(bad, Convert.ToHexStringLower(SHA256.HashData(bad))), "altered tail call feature");
        }
    }

    private static void TailRefusals()
    {
        foreach (string body in new[]
        {
            "if (n<=0) {return x;} return Walk(n,x+1);",
            "if (n<=0) {return x;} return Walk(n+1,x);",
            "if (n<=0) {return x;} return Walk(n-0,x);",
            "if (n<=0 && x<0) {return x;} return Walk(n-1,x);",
            "if (n>0 || x>0) {return Walk(n-1,x);} return x;",
            "if (x>0 && n>0) {return Walk(n-1,x);} return x;",
            "if (n<=0) {return x;} return Walk(n-x,x);",
            "if (n<=x) {return x;} return Walk(n-1,x-1);",
            "if (n<=0) {return x;} return 1+Walk(n-1,x);",
            "if (n<=0) {return x;} return Walk(n-1,Walk(n-1,x));",
            "if (n<=0) {return Walk(n-1,x);} return Walk(n-1,x);",
            "return Walk(n-1,x);"
        })
        {
            var text = "int Walk(int n,int x) {" + body + "} int main(int n) {return Walk(n,2);}";
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(text,"Refuse.gv")));
            Check(result.Scalar == null && result.Diagnostics.Any(d => d.Code == "MS5110"), "cycle admitted: " + body);
        }
        foreach (var declarations in new[]
        {
            "read int Cost(int n);",
            "read int Source(int n); private int Cost(int n) {return Source(n);}",
            "private serial int Cost(int n) {return n;}"
        })
        {
            try
            {
                _ = new GivePackage([new("namespace Visit; " + declarations +
                    " private int Walk(int n,int x) { if(n<=0){return x;} return Walk(n-1,x+Cost(n)); } " +
                    "public int main(int n){return Walk(n,0);}", "Effect.gv")]).Model;
                throw new Exception("effectful or ordered recursion admitted");
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("MS5110")) { checks++; }
        }
    }
}
