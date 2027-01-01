// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private readonly record struct Outcome(object? Value, string? Fault = null);
    private static Outcome Execute(EntryRunner runner, object[] args, bool guided, CancellationToken token = default)
    {
        try { return new(guided ? runner.Run(args, token) : runner.RunChecked(args, token)); }
        catch (OverflowException) { return new(null, "overflow"); }
        catch (ContractException) { return new(null, "contract"); }
        catch (OperationCanceledException) { return new(null, "canceled"); }
        catch (IOException e) { return new(null, e.Message); }
    }

    private readonly record struct Request(int Amount, int Approval, int Fee, string? Failure = null);
    private sealed record Expected(Outcome Result, bool Header, int? Attempt, int? Published);

    // Independent oracle. Use wider arithmetic and explicit range tests. No graph,
    // Give compiler, proof decisions, runtime arithmetic or scheduler assumptions.
    private static Expected Quote(Request r, bool useHeader)
    {
        if (r.Failure == "Authorize") return new(new(null, "Authorize"), false, null, null);
        if (r.Approval == 0) return new(new(-1), false, null, null);
        if (useHeader && r.Failure == "Header") return new(new(null, "Header"), true, null, null);
        long sum = (long)r.Amount + (useHeader ? r.Fee : 5);
        if (sum is < int.MinValue or > int.MaxValue)
            return new(new(null, "overflow"), useHeader, null, null);
        int value = (int)sum;
        return r.Failure == "Publish"
            ? new(new(null, "Publish"), useHeader, value, null)
            : new(new(value), useHeader, value, value);
    }

    private static ImmutableArray<HostBinding> QuoteBindings(string prefix = "host.") =>
    [
        new(new(prefix + "Authorize", [], "int", Effect.Ordered, "ledger"), "book"),
        new(new(prefix + "Header", [], "int", Effect.Read)),
        new(new(prefix + "Publish", ["int"], "int", Effect.Ordered, "ledger"), "book")
    ];

    private sealed class QuoteHost(string prefix)
    {
        private readonly List<string> calls = [];
        private int? attempt, published;
        private Request request;
        public object Dispatch(HostBinding binding, object[] args)
        {
            string name = binding.Contract.Name[prefix.Length..];
            calls.Add(name);
            if (name == "Publish") attempt = (int)args[0];
            if (name == request.Failure) throw new IOException(name);
            switch (name)
            {
                case "Authorize": return request.Approval;
                case "Header": return request.Fee;
                case "Publish":
                    published = attempt;
                    return 777; // an acknowledgement must not replace the result
                default: throw new InvalidOperationException($"Unexpected host call '{name}'.");
            }
        }

        public object Observe(LinkedEntry entry, Request next, object[] args, bool guided)
        {
            request = next;
            var runner = new EntryRunner(entry, Dispatch);
            var result = Execute(runner, args, guided);
            return new { result, calls, attempt, published };
        }

        public void Check(EntryRunner runner, bool fixedAmount, bool useHeader, Request next, bool guided)
        {
            request = next;
            calls.Clear();
            attempt = published = null;
            var expected = Quote(next, useHeader);
            var result = Execute(runner, fixedAmount ? [] : [next.Amount], guided);
            bool publish = expected.Attempt.HasValue;
            Require(result == expected.Result && attempt == expected.Attempt && published == expected.Published &&
                calls.Count == 1 + (expected.Header ? 1 : 0) + (publish ? 1 : 0) &&
                calls[0] == "Authorize" && (!expected.Header || calls[1] == "Header") &&
                (!publish || calls[^1] == "Publish"),
                $"Quote mismatch for {next}, guided={guided}: {result}, {string.Join(',', calls)}");
        }
    }

    // A deliberately small simulated host. Never bind a capability just
    // because an artifact requested it. Show inferred and observed facts apart.
    private static void Replay(string file, string route, string approval, string amount, string header)
    {
        static int Number(string text) => int.TryParse(text, NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out int n) ? n : throw new InvalidDataException($"Expected i32, got '{text}'.");
        var model = Load(file);
        string prefix = model.Imports.Any(i => i.Name == "host.Api.Authorize") ? "host.Api." : "host.";
        var entry = model.Package.Link([route], QuoteBindings(prefix))[route];
        var summary = entry.Entry;
        object[] args = amount == "-" ? [] : [Number(amount)];
        var request = new Request(args.Length == 0 ? 100 : (int)args[0], Number(approval),
            header == "fail" ? 0 : Number(header), header == "fail" ? "Header" : null);
        var proof = model.Package.Prove(route);
        var analysis = new
        {
            summary.Plan.Result, completion = summary.Plan.Roots.Skip(1), possibleSlots = summary.Slots,
            host = summary.Plan.Steps.Where(s => s.Activity.Name.StartsWith("host.", StringComparison.Ordinal))
                .Select(s => new { s.Activity.Id, s.Activity.Name, s.Activity.Guards, s.Previous,
                    possible = summary.Slots.Contains(s.Activity.Id) }),
            directCalls = proof.Calls.OrderBy(c => c.Key).Select(c =>
            {
                string name = summary.Plan.Steps[c.Key - 1].Activity.Name[5..];
                var dependency = summary.Dependencies.Single(d => d.Name == name);
                return new { slot = c.Key, name, dependency.RequiredArguments, c.Value.Local.Checks };
            }),
            proof.Truncated
        };
        var observed = new
        {
            checkedRun = new QuoteHost(prefix).Observe(entry, request, args, false),
            proofGuided = new QuoteHost(prefix).Observe(entry, request, args, true)
        };
        Console.WriteLine(JsonSerializer.Serialize(new { route, analysis, observed },
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
    }

    private static IEnumerable<Request> Cases(bool fixedAmount)
    {
        int[] edges = [int.MinValue, int.MinValue + 1, -1, 0, 1, 100, int.MaxValue - 9,
            int.MaxValue - 5, int.MaxValue - 4, int.MaxValue];
        foreach (int n in fixedAmount ? [100] : edges)
        foreach (int approval in new[] { 1, 0, -7 })
        foreach (int fee in new[] { 9, -1, int.MinValue, 0, int.MaxValue })
        foreach (string? failure in new string?[] { null, "Header", "Authorize", "Publish" })
            yield return new(n, approval, fee, failure);
        var random = new Random(8462);
        int Next() => (int)random.NextInt64(int.MinValue, 1L + int.MaxValue);
        for (int i = 0; i < 100; i++) yield return new(fixedAmount ? 100 : Next(), 1, Next());
    }

    private static int CheckQuote(CheckedModel model, bool useHeader, bool fromGive, List<object>? facts)
    {
        string prefix = fromGive ? "host.Api." : "host.";
        var linked = model.Package.Link(model.Package.Exports, QuoteBindings(prefix));
        int cases = 0;
        foreach (string route in model.Package.Exports)
        {
            bool fixedAmount = route == "Api.Fixed";
            var summary = model.Package.Analyze(route);
            var proof = model.Package.Prove(route).Calls[4].Local.Checks.Single(d => d.Operation == "Add");
            var callee = summary.Dependencies.Single();
            Require(proof.Proven == (fixedAmount && !useHeader) && (!proof.Proven || proof.Result == new ScalarProof.Interval(105, 105))
                && summary.Slots.Contains(3) == useHeader && summary.Plan.Roots is [7, 5]
                && summary.Requirements.Length == 3 && (useHeader ? callee.RequiredArguments is [0, 1] : callee.RequiredArguments is [0]),
                $"Incorrect demand or proof at {route}.");
            facts?.Add(new
            {
                route, useHeader, summary.Slots, summary.Plan.Roots, requiredArguments = callee.RequiredArguments,
                add = proof, headerPossible = summary.Slots.Contains(3), guard = summary.Plan.Steps[3].Activity.Guards,
                publicationPrevious = summary.Plan.Steps[4].Previous
            });
            var host = new QuoteHost(prefix);
            var runner = new EntryRunner(linked[route], host.Dispatch);
            foreach (var request in Cases(fixedAmount))
            {
                host.Check(runner, fixedAmount, useHeader, request, false);
                host.Check(runner, fixedAmount, useHeader, request, true);
                cases++;
            }
        }
        return cases;
    }

    private static int CheckShared(CheckedModel model, bool edited)
    {
        var entries = model.Package.Exports;
        Require(entries.Length == 100 && model.Package.Definitions.Length == 102, "Missing shared definitions.");
        var links = model.Package.Link(entries, QuoteBindings());
        Parallel.For(0, entries.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            bool fixedAmount = i % 2 == 0, useHeader = edited && i < 50;
            var host = new QuoteHost("host.");
            var runner = new EntryRunner(links[entries[i]], host.Dispatch);
            Require(runner.Proof.Calls[4].Local.Checks.Single().Proven == (fixedAmount && !useHeader),
                "Call-specific proof leaked.");
            foreach (bool guided in new[] { false, true })
            {
                host.Check(runner, fixedAmount, useHeader, new(fixedAmount ? 100 : i, 1, 9), guided);
                host.Check(runner, fixedAmount, useHeader, new(fixedAmount ? 100 : int.MaxValue, 0, 9), guided);
                host.Check(runner, fixedAmount, useHeader, new(fixedAmount ? 100 : i, -7, 9, "Header"), guided);
            }
        });
        return 3 * entries.Length;
    }
}
