// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Monad.MapExecution;
using static Operation;

if (args is ["receipts", var directory])
{
    await FencedChecks.Serve(directory);
    return;
}
if (args is ["disputed-receipts"])
{
    await DisputedReceipts.Test();
    return;
}
if (args.Length != 0) throw new ArgumentException("Expected receipts DIRECTORY, disputed-receipts or no arguments.");
var policy = new LeasePolicy();
CheckReference();
await Idempotency.CheckAsync().WaitAsync(TimeSpan.FromSeconds(10));
await CheckLifecycle().WaitAsync(TimeSpan.FromSeconds(10));
await CheckFailures().WaitAsync(TimeSpan.FromSeconds(10));
await CheckContention().WaitAsync(TimeSpan.FromSeconds(10));
await FencedChecks.Test().WaitAsync(TimeSpan.FromSeconds(45));

static void Equal<T>(T expected, T actual, string step)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"{step} expected {expected}, got {actual}");
}

static async Task Fails<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

void CheckReference()
{
    var coverage = new HashSet<(Operation, int, int, int)>();
    var count = 0;
    foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Reference.csv")).Skip(1))
    {
        var f = line.Split(',').Select(s => long.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        Equal(11, f.Length, line);
        var input = new Request((Operation)f[0], (int)f[1], (int)f[2], f[3], f[4], f[5], f[6]);
        var expected = new Decision(f[7] == 1, f[8] == 1, f[9], f[10]);
        coverage.Add((input.Operation, input.Present, input.SameOwner,
            input.Present == 0 ? 0 : input.Expires.CompareTo(input.Now)));
        Equal(expected, policy.Decide(input), line);
        Equal(expected, policy.Decide(input, allChecks: true), line);
        count++;
    }
    Equal(21, coverage.Count, "factory transition categories");
    Console.WriteLine($"PASS {count} recorded factory transitions, 21 categories, both Give modes");
}

async Task CheckLifecycle()
{
    var store = new LeaseStore(policy);
    const string key = "batch/42";
    var first = new Lease("A", 110, 1);
    var takeover = new Lease("B", 120, 2);
    var renewed = new Lease("B", 129, 3);
    Equal(new(true, first), await store.ApplyAsync(key, "A", Acquire, 100, 10), "first grant");
    Equal(new(false, first), await store.ApplyAsync(key, "A", Acquire, 109, 10), "same owner retry");
    Equal(new(true, takeover), await store.ApplyAsync(key, "B", Acquire, 110, 10), "at expiry");
    Equal(new(false, takeover), await store.ApplyAsync(key, "A", Renew, 111, 10), "stale renewal");
    Equal(new(false, takeover), await store.ApplyAsync(key, "A", Release, 111), "stale release");
    Equal(new(true, renewed), await store.ApplyAsync(key, "B", Renew, 119, 10), "renew from now");
    Equal(new(false, renewed), await store.ApplyAsync(key, "A", Renew, 129, 10), "stale at expiry");
    Equal(new(false, null), await store.ApplyAsync(key, "B", Renew, 129, 10), "expired renewal");
    Equal(new(true, new("A", 140, 1)), await store.ApplyAsync(key, "A", Acquire, 130, 10), "reset fence");
    Equal(new(true, null), await store.ApplyAsync(key, "A", Release, 131), "release");
    Equal(new(false, null), await store.ApplyAsync(key, "A", Release, 131), "repeat release");
    Equal(new(false, null), await store.ApplyAsync(key, "A", Renew, 132, 10), "missing renewal");
    Console.WriteLine("PASS acquire, expiry, takeover, stale owner, renew, removal, fence reset and release");
}

async Task CheckFailures()
{
    bool failWrite = false;
    var store = new LeaseStore(policy, _ => failWrite ? Task.FromException(new IOException()) : Task.CompletedTask);
    const string key = "failure";
    var original = await store.ApplyAsync(key, "A", Acquire, 0, 10);
    Equal(new(true, new("A", 10, 1)), original, "seed failure tests");
    await Fails<ArgumentException>(() => store.ApplyAsync(" ", "A", Acquire, 0, 10));
    await Fails<ArgumentException>(() => store.ApplyAsync(key, "", Renew, 1, 10));
    await Fails<ContractException>(() => store.ApplyAsync(key, "A", (Operation)3, 1, 10));
    await Fails<ContractException>(() => store.ApplyAsync(key, "A", Renew, -1, 10));
    await Fails<ContractException>(() => store.ApplyAsync(key, "A", Renew, 1, 0));
    await Fails<ContractException>(() => store.ApplyAsync(key, "B", Acquire, 10, -1));
    await Fails<OverflowException>(() => store.ApplyAsync(key, "A", Renew, 1, long.MaxValue));
    // Even a denied matching renewal can request a delete. Fail that write
    // and prove the next caller still inherits the expired row's fence.
    await store.ApplyAsync("expired", "A", Acquire, 0, 1);
    failWrite = true;
    await Fails<IOException>(() => store.ApplyAsync("expired", "A", Renew, 1, 10));
    await Fails<IOException>(() => store.ApplyAsync(key, "A", Release, 2));
    failWrite = false;
    Equal(new(true, new("B", 11, 2)),
        await store.ApplyAsync("expired", "B", Acquire, 1, 10), "failed removal rolled back");
    Equal(new(false, original.Current), await store.ApplyAsync(key, "B", Acquire, 3, 10), "unchanged");
    Equal(new(true, new("A", 14, 2)), await store.ApplyAsync(key, "A", Renew, 4, 10), "claim reused");
    Console.WriteLine("PASS invalid inputs, checked overflow and pre-publication failure preserve state");
}

async Task CheckContention()
{
    const string key = "jobs/import";
    const int callers = 128;
    var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    bool hold = false;
    var store = new LeaseStore(policy, resource =>
    {
        if (!hold || resource != key) return Task.CompletedTask;
        paused.TrySetResult();
        return resume.Task;
    });
    var seed = await store.ApplyAsync(key, "old", Acquire, 0, 1);
    var stale = new[] { "one", "two" }.Select(owner =>
        policy.Decide(LeaseStore.Input(seed.Current, owner, Acquire, 1, 10))).ToArray();
    Equal(2, stale.Count(d => d == new Decision(true, true, 11, 2)), "stale grants");

    // Park the first caller between decision and publication. Every competitor
    // queues before it resumes, regardless of thread count or scheduler timing.
    hold = true;
    Task<Outcome> TryAcquire(int i) => store.ApplyAsync(key, $"actor-{i}", Acquire, 1, 10);
    var first = TryAcquire(0);
    await paused.Task;
    Task<Outcome>[] rest;
    try
    {
        rest = Enumerable.Range(1, callers - 1).Select(TryAcquire).ToArray();
        Equal(callers - 1, store.Waiting(key), "queued independent callers");
        using var cancellation = new CancellationTokenSource();
        var cancelled = store.ApplyAsync(key, "cancelled", Acquire, 1, 10, cancellation.Token);
        Equal(callers, store.Waiting(key), "extra waiter");
        cancellation.Cancel();
        await Fails<OperationCanceledException>(() => cancelled);
        Equal(callers - 1, store.Waiting(key), "cancelled waiter removed");
        Equal(new(true, new("other", 21, 1)),
            await store.ApplyAsync("jobs/Import", "other", Acquire, 1, 20), "distinct key proceeds");
    }
    finally { resume.TrySetResult(); }

    var results = await Task.WhenAll(rest.Prepend(first));
    Equal(1, results.Count(r => r.Accepted), "controlled grants");
    Equal(true, results[0].Accepted, "first caller wins");
    foreach (var result in results)
        Equal(new Lease("actor-0", 11, 2), result.Current, "published owner, expiry and fence");
    Equal(0, store.Waiting(key), "queue drained");
    Equal(new(true, new("actor-0", 12, 3)),
        await store.ApplyAsync(key, "actor-0", Renew, 2, 10), "winner persisted");
    Console.WriteLine($"PASS stale grants 2/2, controlled grants 1/{callers}, queued cancellation and distinct keys");
}
