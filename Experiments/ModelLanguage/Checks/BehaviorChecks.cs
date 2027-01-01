// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private static EntryRunner Pure(CheckedModel model, string name) =>
        new(model.Package.Link([name], [])[name], (_, _) => throw new InvalidOperationException("Unexpected host call."));

    private static int CheckHelper(CheckedModel model, bool edited)
    {
        var runner = Pure(model, "Pricing.Quote");
        int count = 0;
        foreach (int n in new[] { int.MinValue, -1, 0, 100, int.MaxValue - 5, int.MaxValue - 4, int.MaxValue })
        foreach (int fee in new[] { int.MinValue, -1, 0, 9, int.MaxValue })
        {
            var expected = Quote(new(n, 1, fee), edited).Result;
            foreach (bool guided in new[] { false, true })
                Require(Execute(runner, [n, fee], guided) == expected, $"Checked helper failed at {n}, {fee}.");
            count++;
        }
        return count;
    }

    private static int CheckPeriods(CheckedModel model, bool edited)
    {
        var contains = Pure(model, "Calendar.Contains");
        var shared = Pure(model, "Calendar.SharedTicks");
        long max = DateTime.MaxValue.Ticks - (edited ? TimeSpan.TicksPerDay : 0);
        bool Valid(long a, long b) => a >= 0 && a <= b && b <= max;
        long[] ticks = [long.MinValue, -1, 0, 1, 2, max - 1, max, max + 1, long.MaxValue];
        int cases = 0;
        void Check(EntryRunner runner, object[] args, Outcome expected)
        {
            Require(Execute(runner, args, false) == expected && Execute(runner, args, true) == expected,
                $"Calendar mismatch at {string.Join(',', args)}.");
            cases++;
        }
        foreach (long a in ticks)
        foreach (long b in ticks)
        foreach (long c in ticks)
        {
            Check(contains, [a, b, c], Valid(a, b) && Valid(c, c)
                ? new(a <= c && c < b) : new(null, "contract"));
            // Pair valid, inverted, empty and disjoint periods with invalid input.
            foreach (long d in new[] { c, max, -1L })
                Check(shared, [a, b, c, d], Valid(a, b) && Valid(c, d)
                    ? new(Math.Max(0L, Math.Min(b, d) - Math.Max(a, c))) : new(null, "contract"));
        }
        return cases;
    }

    private static int CheckDirect(CheckedModel model)
    {
        ImmutableArray<HostBinding> bindings =
        [
            new(new("host.Rate", ["int"], "int", Effect.Pure)),
            new(new("host.Left", [], "int", Effect.Ordered, "ledger", ["left"]), "book"),
            new(new("host.Right", [], "int", Effect.Ordered, "ledger", ["right"]), "book"),
            new(new("host.Both", [], "int", Effect.Ordered, "ledger", ["right", "left"]), "book"),
            new(new("host.Read", [], "int", Effect.Read)),
            new(new("host.Report", [], "int", Effect.Ordered, "audit"), "log")
        ];
        var linked = model.Package.Link(model.Package.Exports, bindings);
        var calls = new List<string>();
        string? failure = null;
        object Dispatch(HostBinding binding, object[] args)
        {
            string name = binding.Contract.Name[5..];
            calls.Add(name);
            if (name == failure) throw new IOException(name);
            return name == "Rate" ? (int)args[0] : 0;
        }
        var runners = linked.ToDictionary(e => e.Key, e => new EntryRunner(e.Value, Dispatch));
        int count = 0;
        void Check(string route, object arg, Outcome expected, Func<bool> trace,
            string? fail = null, CancellationToken token = default)
        {
            failure = fail;
            foreach (bool guided in new[] { false, true })
            {
                calls.Clear();
                var result = Execute(runners["Direct." + route], [arg], guided, token);
                Require(expected == result && trace(), $"Direct.{route}({arg}): {result} ({string.Join(',', calls)})");
            }
            count++;
        }
        Check("Pair", 7, new(28), () => calls is ["Rate", "Rate"]);
        // Two distinct frames. Each uses the same Rate cell twice.
        Check("Join", 1, new(1), () => calls.Count == 3 && calls[^1] == "Both" &&
            calls.Contains("Left") && calls.Contains("Right"));
        Check("Join", 0, new(0), () => calls is ["Left", "Both"]);
        foreach (var failed in new[] { "Left", "Right" })
            Check("Join", 1, new(null, failed), () => calls.Count == 2 &&
                calls.Contains("Left") && calls.Contains("Right"), failed);
        Check("After", 1, new(1), () => calls is ["Report"], "Read");
        Check("After", 0, new(0), () => calls is ["Read", "Report"]);
        Check("After", 0, new(null, "Read"), () => calls is ["Read"], "Read");
        Check("Drain", int.MaxValue, new(null, "overflow"), () => calls is ["Report"]);
        Check("Drain", 0, new(null, "Report"), () => calls is ["Report"], "Report");
        Check("Drain", 0, new(null, "canceled"), () => calls.Count == 0, token: new(true));
        foreach (long n in new[] { long.MinValue, (long)int.MinValue, 0, int.MaxValue, long.MaxValue })
            Check("Narrow", n, n is < int.MinValue or > int.MaxValue ? new(null, "overflow") : new((int)n),
                () => calls.Count == 0);
        return count;
    }
}
