// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Renewals.Generated;

namespace Renewals;

internal static class Checks
{
    internal static async Task RunAsync()
    {
        var today = new DateOnly(2028, 3, 1);
        var request = new RenewalRequest(new MembershipId(801), new AccountId(42), today, today.AddDays(-1));
        int reads = 0;
        Task<int> Policy(MembershipId member, AccountId account, CancellationToken token)
        {
            Require(member == request.Membership && account == request.Account, "typed policy keys");
            token.ThrowIfCancellationRequested();
            reads++;
            return Task.FromResult(7);
        }

        async Task Case(RenewalRequest input, Review expected, int expectedReads = 0)
        {
            int before = reads;
            var review = await Renewal.AssessAsync(input, Policy);
            Require(review == expected && reads - before == expectedReads, $"{input} returned {review}");
        }

        await Case(request, new(null, 1, 7), 1);
        await Case(request with { GraceOverrideDays = 0 }, new(Rejection.GraceElapsed, 1, 0));
        await Case(request with { ExpiresOn = null }, new(Rejection.NoExpiry, null, null));
        await Case(request with { ExpiresOn = today }, new(null, 0, null));
        await Case(request with { ExpiresOn = today.AddDays(30) }, new(null, 0, null));
        await Case(request with { ExpiresOn = today.AddDays(31) }, new(Rejection.TooEarly, 0, null));
        await Case(request with { ExpiresOn = today.AddDays(-7) }, new(null, 7, 7), 1);
        await Case(request with { ExpiresOn = today.AddDays(-8) }, new(Rejection.GraceElapsed, 8, 7), 1);
        await Case(request with { ExpiresOn = new DateOnly(2028, 2, 28), GraceOverrideDays = 2 }, new(null, 2, 2));
        await Case(request with { AsOf = DateOnly.MinValue, ExpiresOn = null }, new(Rejection.NoExpiry, null, null));
        await Case(request with { AsOf = DateOnly.MinValue, ExpiresOn = DateOnly.MinValue }, new(null, 0, null));
        await Case(request with { AsOf = DateOnly.MaxValue, ExpiresOn = DateOnly.MaxValue }, new(null, 0, null));
        await Case(request with { AsOf = DateOnly.MaxValue, ExpiresOn = DateOnly.MinValue, GraceOverrideDays = 365 },
            new(Rejection.GraceElapsed, 3_652_058, 365));

        foreach (var invalid in new[]
        {
            request with { Membership = default }, request with { Account = new AccountId(-1) },
            request with { GraceOverrideDays = -1 }, request with { GraceOverrideDays = 366, ExpiresOn = null }
        })
            await Throws<ArgumentOutOfRangeException>(() => Renewal.AssessAsync(invalid, Policy));
        Require(reads == 3, "invalid inputs reached provider");

        foreach (var invalid in new[] { -1, 366 })
            await Throws<InvalidDataException>(() => Renewal.AssessAsync(request, (_, _, _) => Task.FromResult(invalid)));
        await Throws<IOException>(() => Renewal.AssessAsync(request,
            (_, _, _) => Task.FromException<int>(new IOException("Snapshot unavailable"))));
        await Isolation(request);
        await Receipts();
        Console.WriteLine("PASS calendar bounds, nullable inputs, policy demand, receipt checks, failure and cancellation isolation");
    }

    private static async Task Isolation(RenewalRequest request)
    {
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = Renewal.AssessAsync(request, async (_, _, token) =>
        {
            started.SetResult();
            Require(token == stop.Token, "provider token");
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }, stop.Token);
        await started.Task;
        try
        {
            var other = await Renewal.AssessAsync(request, (_, _, _) => Task.FromResult(1));
            Require(other.Approved && other.AppliedGraceDays == 1 && !canceled.IsCompleted, "per-call policy");
        }
        finally { stop.Cancel(); }
        await Throws<OperationCanceledException>(() => canceled);
        Require(canceled.IsCanceled, "task status");
        await Throws<OperationCanceledException>(() => Renewal.AssessAsync(request,
            (_, _, _) => throw new InvalidOperationException("pre-canceled read"), stop.Token));
    }

    private static async Task Receipts()
    {
        var input = new Application(new MembershipId(801), new AccountId(42), 1, 0, 0);
        string[] valid = ["1", "3", "801", "42", "1", "1", "0", "1", "0", "1", "0"];
        Require(Assessment.Decode(input, valid) is Decision.Rejected { Reason: Rejection.GraceElapsed },
            "day zero and grace zero");
        foreach (var (slot, value) in new[] { (0, "2"), (1, "4"), (2, "42"), (5, "0"), (7, "0"), (9, "01") })
        {
            var bad = valid.ToArray();
            bad[slot] = value;
            await Throws<InvalidDataException>(() => Task.FromResult(Assessment.Decode(input, bad)));
        }
        await Throws<InvalidDataException>(() => Task.FromResult(Renewal.Read(new Receipt(input, 1, 0), Rejection.NoExpiry)));
        foreach (var bad in new[] { new Receipt(input, 0, 0), new Receipt(input, 1, 2) })
            await Throws<InvalidDataException>(() => Task.FromResult(Renewal.Read(bad, Rejection.GraceElapsed)));
    }

    private static void Require(bool condition, string test)
    {
        if (!condition) throw new InvalidOperationException(test);
    }

    private static async Task Throws<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
