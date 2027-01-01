// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Calls;
using static Operation;

static void Check(bool ok, string context)
{
    if (!ok) throw new Exception(context);
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file));

var policy = DataCompiler.BindGive(SyntaxTree.ParseText(Source("Fenced.gv"))).Plan();
if (!policy.Diagnostics.IsEmpty || policy.Scalar == null)
    throw new InvalidDataException(string.Join("\n", policy.Diagnostics));
var policyBytes = Encoding.UTF8.GetBytes(policy.Scalar.Write());
var sources = new[] { "Delivery.gv", "Reports.gv", "Recovery.gv" };
var bytes = new GivePackage([.. sources.Select(f => new SourceText(Source(f), f))],
    entries: [Submit, Resend]).Model.Write();
Console.WriteLine($"Fenced plan SHA-256 {Convert.ToHexStringLower(SHA256.HashData(policyBytes))}");
Console.WriteLine($"Delivery package SHA-256 {Convert.ToHexStringLower(SHA256.HashData(bytes))}");
foreach (bool strict in new[] { true, false })
{
    var package = EntryPackage.Read(bytes);
    var plan = ScalarPlan.Read(policyBytes);
    Check(bytes.SequenceEqual(package.Write()) && plan.Write() == policy.Scalar.Write(), "round trip");
    Check(package.Exports is [Resend, Submit], "route visibility");
    Throws<InvalidDataException>(() => package.Analyze("Delivery.Finish"));
    Throws<InvalidDataException>(() => package.Link([Submit], []));
    var calls = new Calls(package, plan, strict);
    Retry(calls);
    Failures(calls);
    Exhaustion(calls);
    Identity(calls);
    await ConcurrentDuplicate(calls);
    await ReportConflict.CheckAsync(calls);
    Console.WriteLine($"PASS {(strict ? "checked" : "prepared")} stale retry, retired attempt, exhausted retry, " +
        "fault, cancellation, lost reply, exact keys, simultaneous duplicate, disputed reply and recovery");
}

static void StartJob(Calls calls, string job)
{
    Check(calls.Store.Commit(new(job, "start", Start, 0, 0)) == 1, "start " + job);
}

static void Published(Calls calls, string job, string id, int count, long receipt)
{
    var row = calls.Store.Read(job);
    Check(row.State == 3 && row.Receipts.Count == count &&
        row.Receipts.Values.Where(r => r.Publication != null).ToArray() is [var only] &&
        row.Version == only.Input.Version + 1 && row.Attempt == only.Input.Attempt &&
        only.Input.Id == id && only.Publication == "rows=42" && only.Number == receipt,
        "expected exactly one committed output for " + job);
}

static void Retry(Calls calls)
{
    const string job = "weekly";
    StartJob(calls, job);
    var worker = calls.New();
    // A rejected competitor advances the journal without changing the attempt.
    worker.AfterRead = () =>
    {
        worker.AfterRead = null;
        Check(calls.Store.Commit(new(job, "late", Fail, 0, 1)) == -2, "competing receipt");
    };
    Check(worker.Run(Submit, [job, "finish", 1L, 1L, 42]) == 3, "refresh then publish");
    Check(worker.Trace is ["read 1", "write 1", "reply 0", "read 2", "write 2", "reply 3"],
        string.Join(", ", worker.Trace));
    var recovery = calls.New();
    Check(recovery.Run(Resend, [job, "finish", 1L, 1L, "rows=42"]) == 3, "replay");
    Check(recovery.Trace is ["read 3", "write 3", "reply 3"], "replay order");
    Published(calls, job, "finish", 3, 3);

    const string replaced = "reassigned";
    StartJob(calls, replaced);
    var stale = calls.New();
    stale.AfterRead = () =>
    {
        stale.AfterRead = null;
        Check(calls.Store.Commit(new(replaced, "fail", Fail, 1, 1)) == 2, "retire");
        Check(calls.Store.Commit(new(replaced, "new", Start, 2, 0)) == 3, "restart");
    };
    Check(stale.Run(Submit, [replaced, "old", 1L, 1L, 42]) == -4, "stale version");
    Check(stale.Trace is ["read 1", "write 1", "reply 0", "read 3", "write 3", "reply -4"], "stale order");
    Check(calls.New().Run(Submit, [replaced, "wrong", 3L, 1L, 42]) == -5, "retired attempt");
    Check(calls.New().Run(Submit, [replaced, "current", 3L, 2L, 42]) == 6, "new attempt");
    Check(calls.New().Run(Resend, [replaced, "old", 1L, 1L, "rows=42"]) == -4, "replay rejection");
    Published(calls, replaced, "current", 6, 6);
}

static void Failures(Calls calls)
{
    const string job = "invoice";
    StartJob(calls, job);
    var initial = calls.Store.Read(job);
    object[] args = [job, "paid", 1L, 1L, 42];
    var fault = calls.New();
    fault.BeforeCommit = () => throw new IOException("staging failed");
    Throws<IOException>(() => fault.Run(Submit, args));
    Check(fault.Trace is ["read 1", "write 1"] && calls.Store.Read(job) == initial, "failed stage");

    using var stop = new CancellationTokenSource();
    var cancelled = calls.New();
    cancelled.BeforeCommit = stop.Cancel;
    Throws<OperationCanceledException>(() => cancelled.Run(Submit, args, stop.Token));
    Check(cancelled.Trace is ["read 1", "write 1"] && calls.Store.Read(job) == initial, "cancelled stage");
    var skipped = calls.New();
    Throws<OperationCanceledException>(() => skipped.Run(Submit, args, stop.Token));
    Throws<ContractException>(() => skipped.Run(Submit, [job, "invalid", 1L, 1L, -1]));
    Check(skipped.Trace.Count == 0 && calls.Store.Read(job) == initial, "preflight admitted callbacks");
    var readFailure = calls.New();
    readFailure.AfterRead = () => throw new IOException("snapshot failed");
    Throws<IOException>(() => readFailure.Run(Submit, args));
    Check(readFailure.Trace is ["read 1"] && calls.Store.Read(job) == initial, "write after failed read");
    Throws<InvalidDataException>(() => calls.New().Run(Resend, [job, "paid", 1L, 1L, new string('é', 2049)]));
    Check(calls.Store.Read(job) == initial, "oversized output consumed request");

    var lost = calls.New();
    lost.BeforeReply = () => throw new IOException("acknowledgement lost");
    Throws<IOException>(() => lost.Run(Submit, args));
    Published(calls, job, "paid", 2, 2);
    Check(calls.New().Run(Resend, [job, "paid", 1L, 1L, "rows=42"]) == 2, "lost acknowledgement");
    Check(calls.New().Run(Submit, args) == 2, "original caller duplicate");
    Published(calls, job, "paid", 2, 2);
}

static void Exhaustion(Calls calls)
{
    const string job = "busy";
    StartJob(calls, job);
    var worker = calls.New();
    int n = 0;
    worker.AfterRead = () =>
    {
        var competitor = new Command(job, $"late-{++n}", Fail, 0, 1);
        Check(calls.Store.Commit(competitor) == -(n + 1), "competing rejection");
    };
    Check(worker.Run(Submit, [job, "work", 1L, 1L, 42]) == 0, "unexpected success");
    Check(worker.Trace is ["read 1", "write 1", "reply 0", "read 2", "write 2", "reply 0",
        "read 3", "write 3", "reply 0"], "retry bound");
    var busy = calls.Store.Read(job);
    Check(busy.State == 2 && !busy.Receipts.ContainsKey("work") &&
        busy.Receipts.Values.All(r => r.Publication == null), "conflict consumed a key");
    Check(calls.New().Run(Resend, [job, "work", 1L, 1L, "rows=42"]) == 5, "later retry");
    Published(calls, job, "work", 5, 5);
}

static void Identity(Calls calls)
{
    // A delimiter, case folding or Unicode normalization must not alias these pairs.
    foreach (var (job, id) in new[] { ("a:b", "c"), ("a", "b:c"), ("A", "b:c"),
                                     ("é", "same"), ("e\u0301", "same") })
    {
        StartJob(calls, job);
        Check(calls.New().Run(Submit, [job, id, 1L, 1L, 42]) == 2, "new exact pair");
        var saved = calls.Store.Read(job);
        Throws<ChangedRequest>(() => calls.New().Run(Resend, [job, id, 1L, 1L, "rows=43"]));
        Throws<ChangedRequest>(() => calls.New().Run(Resend, [job, id, 2L, 1L, "rows=42"]));
        Throws<ChangedRequest>(() => calls.New().Run(Resend, [job, id, 1L, 2L, "rows=42"]));
        Check(saved == calls.Store.Read(job), "changed request modified history");
        Published(calls, job, id, 2, 2);
    }
    const string key = "case";
    StartJob(calls, key);
    Check(calls.New().Run(Submit, [key, "ID", 1L, 1L, 42]) == 2, "uppercase request");
    Check(calls.New().Run(Submit, [key, "id", 1L, 1L, 42]) == -3, "distinct lowercase request");
    Check(calls.New().Run(Submit, [key, "ID", 1L, 1L, 42]) == 2, "prior receipt after newer rejection");
    Published(calls, key, "ID", 3, 2);
}

static async Task ConcurrentDuplicate(Calls calls)
{
    const string job = "parallel";
    StartJob(calls, job);
    var first = calls.New();
    var second = calls.New();
    var queue = calls.Domain.Scope("reports");
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    // Park the receiver, then queue both reads ahead of either write. The
    // watchdog only detects hangs. No assumption about the winning thread.
    using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var token = watchdog.Token;
    var gate = queue.RunAsync(["pause"], async t => { await release.Task.WaitAsync(t); return 0; }, token);
    var submit = Task.Run(() => first.Run(Submit, [job, "id", 1L, 1L, 42], token));
    var resend = Task.Run(() => second.Run(Resend, [job, "id", 1L, 1L, "rows=42"], token));
    try
    {
        var spin = new SpinWait();
        while (queue.Waiting != 2 && !submit.IsCompleted && !resend.IsCompleted)
        {
            token.ThrowIfCancellationRequested();
            spin.SpinOnce();
        }
    }
    finally { release.TrySetResult(); }
    await gate;
    var results = await Task.WhenAll(submit, resend);
    Check(results is [2, 2], "competing callers returned different receipts");
    var traces = new[] { first.Trace, second.Trace };
    Check(traces.Count(t => t is ["read 1", "write 1", "reply 2"]) == 1 &&
        traces.Count(t => t is ["read 1", "write 1", "reply 0", "read 2", "write 2", "reply 2"]) == 1,
        "expected one winner and one retry");
    Published(calls, job, "id", 2, 2);
}
