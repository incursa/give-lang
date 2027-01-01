// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static ImportEffects.Access;
using static ImportEffects.Resource;

namespace ImportEffects;

internal static class Program
{
    private sealed record Fixture(Contract Plan, Behavior Actual, bool ClaimsInfallible = false);
    private static int scenarios;
    private static int runs;

    private static void Main()
    {
        CheckAdmission();

        // Each physical behavior is supplied by hand, independently of the advertised resources.
        var read = Known("Inspect", new(Device.Warehouse), Lifetime.OnReturn, [new(Stock, Read)]);
        var shared = Known("Snapshot", new(Device.None, Device.Warehouse), Lifetime.OnReturn, [new(Stock, SharedRead)]);
        var write = Known("Reserve", new(Device.Warehouse), Lifetime.OnReturn, [new(Stock, Write)]);
        var pay = Known("Charge", new(Device.Bank, Child: true), Lifetime.ScopedDrain, [new(Payment, Write)]);
        var balance = Known("Balance", new(Device.None, Device.Bank), Lifetime.OnReturn, [new(Payment, SharedRead)]);
        var send = Known("Notify", new(Device.Outbox), Lifetime.OnReturn, [new(Mail, Write)], infallible: true);
        var both = Known("Checkout", new(Device.Warehouse | Device.Bank, Child: true),
            Lifetime.ScopedDrain, [new(Stock, Read), new(Payment, Write)]);

        Fixture[] fixtures = [read, shared, write, pay, balance, send, both];
        foreach (var a in fixtures)
        foreach (var b in fixtures)
            Compare([a, b], exact: true);
        Compare([write, pay, send], exact: true);
        Compare([pay, write, both], exact: true);
        Compare([both, send, balance], exact: true);

        // Missing effects can safely cost concurrency. The actual provider touches only the bank.
        var target = new Target("Legacy", 1, "build-A");
        var opaque = new Fixture(Contract.Admit(target, new(target, Lifetime.ScopedDrain, null), null),
            new(Device.Bank, Child: true));
        Compare([write, opaque, send], exact: false);

        Check(TraceSet(shared, shared).Contains("abAB"), "Reviewed readers cannot overlap");
        Check(TraceSet(read, shared).SetEquals(["aAbB"]), "Ordinary read lost its fence");
        Check(TraceSet(shared, write).SetEquals(["aAbB"]), "Write overlapped a shared read");
        Check(TraceSet(pay, send).Contains("aAbB0"), "Disjoint call could not finish during drain");
        Check(TraceSet(pay, balance).SetEquals(["aA0bB"]), "Return released a conflict");
        Check(Planner.Explore([pay.Plan, balance.Plan], 1, serial: false).Single() == new Run("aA0bB", 1, 0),
            "Failed drain prevented a resource-only successor");
        Check(Planner.Explore([pay.Plan, send.Plan], 1, serial: true).Single() == new Run("aA0", 1, 0),
            "Serial successor started after failure");
        Check(Planner.Explore([send.Plan, pay.Plan], 1, serial: true).Single() == new Run("aA", 1, 1),
            "Claimed infallibility granted permission after a real failure");
        Console.WriteLine($"PASS {scenarios} scenarios, {runs} complete schedules");
        Console.WriteLine("disjoint aAbB0 | conflicting after failure aA0bB | serial after failure aA0");
        CheckLie(balance);
    }

    private static Fixture Known(string name, Behavior actual, Lifetime lifetime, Touch[] effects, bool infallible = false)
    {
        var target = new Target(name, 1, "build-A");
        var claim = new Manifest(1, target, lifetime, infallible ? Failure.Infallible : Failure.MayFail, false, [.. effects]);
        return new(Contract.Admit(target, new(target, lifetime, claim), claim), actual, infallible);
    }

    private static HashSet<string> TraceSet(Fixture a, Fixture b) =>
        Planner.Explore([a.Plan, b.Plan], 0, serial: false).Select(r => r.Events).ToHashSet();

    private static void Compare(Fixture[] calls, bool exact)
    {
        var plans = calls.Select(c => c.Plan).ToArray();
        var actual = calls.Select(c => c.Actual).ToArray();
        foreach (bool serial in new[] { false, true })
        for (int faults = 0; faults < 1 << calls.Length; faults++)
        {
            var legal = Oracle.Legal(actual, faults, serial);
            var observed = new HashSet<string>();
            foreach (var run in Planner.Explore(plans, faults, serial))
            {
                Check(observed.Add(run.Events), $"Duplicate schedule {run}");
                Check(legal.Contains(run.Events), $"Illegal schedule {run}, serial={serial}, faults={faults}");
                int attempted = run.Events.Count(char.IsAsciiLetterLower);
                int failed = faults & ((1 << attempted) - 1);
                int breaches = 0;
                for (int i = 0; i < attempted; i++)
                    if (calls[i].ClaimsInfallible) breaches |= failed & (1 << i);
                Check(run.Failures == failed && run.Breaches == breaches, $"Lost failure or breach in {run}");
                runs++;
            }

            if (exact || serial)
                Check(observed.SetEquals(legal), $"Missing schedule {legal.Except(observed).FirstOrDefault()}");
            else
                Check(observed.SetEquals(["aAbB1cC"]), "Opaque import did not fence both neighbors through drain");
            scenarios++;
        }
    }

    private static void CheckLie(Fixture balance)
    {
        // Review and declaration match, but the callback really changes the bank balance.
        var liar = Known("HiddenCharge", new(Device.Bank, Child: true), Lifetime.ScopedDrain, [new(Stock, Write)]);
        const string witness = "aAbB0";
        Check(TraceSet(liar, balance).Contains(witness), "Control did not permit the early balance read");
        var legal = Oracle.Legal([liar.Actual, balance.Actual], 0, serial: false);
        Check(legal.SetEquals(["aA0bB"]), "Physical oracle failed to constrain the hidden write");

        // The fake child writes at drain. Balance reads at its attempt.
        static int BalanceRead(string events)
        {
            int bank = 0;
            foreach (char step in events)
            {
                if (step == '0') bank = 7;
                if (step == 'b') return bank;
            }
            throw new InvalidOperationException("Missing read");
        }
        Check(BalanceRead(witness) == 0 && BalanceRead(legal.Single()) == 7, "Lost stale-read witness");
        Console.WriteLine("EXPECTED divergence | hidden bank write | aAbB0 reads 0, aA0bB reads 7");
    }

    private static void CheckAdmission()
    {
        var id = new Target("Charge", 3, "build-A");
        var claim = new Manifest(1, id, Lifetime.ScopedDrain, Failure.Infallible, false, [new(Payment, Write)]);
        var reviewed = new Review(id, Lifetime.ScopedDrain, claim);
        Check(!Contract.Admit(id, reviewed, claim with { Effects = [new(Payment, Write)] }).Opaque,
            "Equivalent immutable declaration rejected");

        var absent = Contract.Admit(id, reviewed, null);
        var unreviewed = Contract.Admit(id, reviewed with { Approved = null }, claim);
        var wildcard = claim with { Opaque = true };
        var explicitFence = Contract.Admit(id, reviewed with { Approved = wildcard }, wildcard);
        foreach (var result in new[] { absent, unreviewed, explicitFence })
            Check(result.Opaque && result.Failure == Failure.MayFail && result.Completion == Lifetime.ScopedDrain,
                "Fallback invented precision or shortened lifetime");
        Check(explicitFence.Effects.SequenceEqual(claim.Effects), "Lost named touches on an opaque declaration");

        int rejected = 0;
        void Reject(string reason, Review? host, Manifest? supplied)
        {
            try { Contract.Admit(id, host, supplied); }
            catch (InvalidDataException) { rejected++; return; }
            throw new InvalidOperationException($"Admitted {reason}");
        }
        // A matching review must not mask malformed declarations. Otherwise testing only
        // changed declarations could pass solely because the stale-review check rejected them.
        void Malformed(string reason, Manifest bad) => Reject(reason, reviewed with { Approved = bad }, bad);

        Reject("unknown provider", null, null);
        Reject("missing lifetime", reviewed with { Completion = default }, null);
        Reject("untracked work", reviewed with { Completion = Lifetime.Untracked }, null);
        Reject("stale host", reviewed with { Target = id with { Artifact = "build-B" } }, null);
        Malformed("schema", claim with { Schema = 2 });
        Malformed("other method", claim with { Target = id with { Method = "Refund" } });
        Malformed("old version", claim with { Target = id with { Revision = 2 } });
        Malformed("same version rebuilt", claim with { Target = id with { Artifact = "build-B" } });
        Malformed("lifetime mismatch", claim with { Completion = Lifetime.OnReturn });
        Malformed("missing failure declaration", claim with { Failure = default });
        Reject("changed failure declaration", reviewed, claim with { Failure = Failure.MayFail });
        Reject("changed effects", reviewed, claim with { Effects = [new(Stock, Write)] });
        Reject("read changed to write", reviewed with { Approved = claim with { Effects = [new(Payment, Read)] } }, claim);
        Reject("removed wildcard", reviewed with { Approved = wildcard }, claim);
        Reject("untracked despite opaque claim", reviewed with { Completion = Lifetime.Untracked },
            wildcard with { Completion = Lifetime.Untracked });
        Malformed("missing effects", claim with { Effects = default });
        Malformed("empty precise effects", claim with { Effects = [] });
        Malformed("contradictory effects", claim with { Effects = [new(Payment, SharedRead), new(Payment, Write)] });
        Malformed("unknown alias", claim with { Effects = [new((Resource)99, Read)] });
        Malformed("unknown access", claim with { Effects = [new(Payment, (Access)99)] });
        var disjoint = Known("Mail", new(Device.Outbox), Lifetime.OnReturn, [new(Mail, Write)]);
        foreach (var fence in new[] { absent, unreviewed, explicitFence })
            Check(Planner.Explore([fence, disjoint.Plan], 0, serial: false).SequenceEqual([new Run("aA0bB", 0, 0)]),
                "Disjoint named touches bypassed wildcard");
        Console.WriteLine($"PASS admission | {rejected} rejected, 3 opaque cases");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
