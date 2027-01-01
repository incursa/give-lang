// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.CompilerServices;
using Acme;

CheckAbi();
await CheckSelection();
await CheckAdmission();
await CheckIsolation();
await CheckCancellation();
await CheckFailures();
await CheckSnapshots();
await CheckPairs();
await CheckBounds();
await Matrix.Run();
Console.WriteLine("PASS exports=13 admission, isolation, cancellation, failures and array bounds");

static void Require(bool ok, [CallerArgumentExpression(nameof(ok))] string? condition = null)
{
    if (!ok) throw new Exception($"Failed: {condition}");
}

static async Task<T> Throws<T>(Func<Task> call, [CallerArgumentExpression(nameof(call))] string? source = null)
    where T : Exception
{
    try { await call().WaitAsync(TimeSpan.FromSeconds(5)); }
    catch (T error) { return error; }
    throw new Exception($"Expected {typeof(T).Name}: {source}");
}

static TaskCompletionSource<T> Gate<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

static void CheckAbi()
{
    // Direct calls below exercise argument types. Also check metadata names,
    // declaration order, return types and mandatory cancellation tokens.
    var methods = typeof(Calls).GetMethods(BindingFlags.Public | BindingFlags.Static |
        BindingFlags.DeclaredOnly).ToDictionary(m => m.Name);
    Require(methods.Count == 13);
    Check<int>("Plain", "n");
    Check<string>("Show", "n Print Mirror Stamp");
    Check<Task<int>>("Conditional", "flag n Lift Left cancellationToken");
    Check<Task<int>>("Pending", "n Probe Lift Left cancellationToken");
    Check<Task<int>>("Together", "n key Right Lift Left cancellationToken");
    Check<Task<int>>("Ordered", "n key Right Lift Left cancellationToken");
    foreach (var name in new[] { "Shared", "Repeated", "Dead" })
        Check<Task<int>>(name, "n Probe cancellationToken");
    Check<Task<string>>("Echoed", "message Echo cancellationToken");

    Check<byte[]>("Freeze", "data rows Inspect Blend");
    Check<Task<string[]>>("FreezeRows", "rows data InspectRows Collect cancellationToken");
    Check<Task<string[]>>("Paired", "flag n key Collect GetData GetRows cancellationToken");

    void Check<T>(string name, string names)
    {
        var method = methods[name];
        var args = method.GetParameters();
        Require(method.ReturnType == typeof(T));
        Require(args.Select(p => p.Name).SequenceEqual(names.Split(' ')));
        foreach (var p in args)
        {
            var type = p.Name switch
            {
                "n" or "flag" => typeof(int),
                "key" or "message" => typeof(string),
                "data" => typeof(byte[]),
                "rows" => typeof(string[]),
                "Blend" => typeof(Func<byte[], string[], byte[]>),
                "Inspect" => typeof(Func<byte[], byte[], int>),
                "Collect" => typeof(Func<string[], byte[], CancellationToken, Task<string[]>>),
                "InspectRows" => typeof(Func<string[], string[], CancellationToken, Task<int>>),
                "GetData" => typeof(Func<int, CancellationToken, Task<byte[]>>),
                "GetRows" => typeof(Func<string, CancellationToken, Task<string[]>>),
                "Print" => typeof(Func<int, string>),
                "Mirror" => typeof(Func<string, string>),
                "Stamp" => typeof(Func<int, int>),
                "Lift" => typeof(Func<string, int>),
                "Probe" => typeof(Func<int, CancellationToken, Task<int>>),
                "Echo" => typeof(Func<string, CancellationToken, Task<string>>),
                "Right" => typeof(Func<string, CancellationToken, Task<int>>),
                "Left" => typeof(Func<int, CancellationToken, Task<string>>),
                "cancellationToken" => typeof(CancellationToken),
                _ => throw new Exception($"Unknown parameter {name}.{p.Name}")
            };
            Require(p.ParameterType == type && !p.IsOptional);
        }
    }
}

static async Task CheckSelection()
{
    Require(Calls.Plain(4) == 5);
    Require(Calls.Show(4, Stamp: n => n + 2, Print: n => $"[{n}]", Mirror: s => s + "!") == "[6]!");
    Require(await Calls.Conditional(0, 7, _ => throw new Exception("unused pure"),
        (_, _) => throw new Exception("unused read"), default) == 23);
    Require(await Calls.Conditional(-1, 7, s => s.Length, (n, _) => Task.FromResult($"k{n}"), default) == 2);
    var decision = Gate<int>();
    var entered = Gate<bool>();
    int reads = 0;
    var pending = Calls.Pending(8, (_, _) => { entered.SetResult(true); return decision.Task; },
        s => s.Length, (_, _) => { Interlocked.Increment(ref reads); return Task.FromResult("ignored"); }, default);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Require(Volatile.Read(ref reads) == 0 && !pending.IsCompleted);
    decision.SetResult(0);
    Require(await pending == 23 && reads == 0);
    Require(await Calls.Dead(8, (_, _) => throw new Exception("dead read"), default) == 8);
    var missing = await Throws<ArgumentNullException>(() => Calls.Dead(8, null!, default));
    Require(missing.ParamName == "Probe");
    var absent = await Throws<ArgumentNullException>(() =>
        Task.FromResult(Calls.Show(1, n => $"{n}", null!, n => n)));
    Require(absent.ParamName == "Mirror");
}

static async Task CheckAdmission()
{
    var left = Gate<string>();
    var right = Gate<int>();
    var both = Gate<bool>();
    int started = 0;
    void Admit()
    {
        if (Interlocked.Increment(ref started) == 2) both.SetResult(true);
    }

    var together = Calls.Together(7, "key",
        (s, _) => { Require(s == "key"); Admit(); return right.Task; },
        s => s.Length,
        (n, _) => { Require(n == 7); Admit(); return left.Task; }, default);
    // Both callbacks must enter without either result.
    await both.Task.WaitAsync(TimeSpan.FromSeconds(5));
    right.SetResult(2);
    Require(!together.IsCompleted);
    left.SetResult("seven");
    Require(await together == 3 && started == 2);

    var predecessor = Gate<string>();
    var entered = Gate<bool>();
    int successors = 0;
    var serial = Calls.Ordered(7, "key",
        (_, _) => { Interlocked.Increment(ref successors); return Task.FromResult(2); },
        s => s.Length,
        (_, _) => { entered.SetResult(true); return predecessor.Task; }, default);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Require(!serial.IsCompleted && Volatile.Read(ref successors) == 0);
    predecessor.SetResult("seven");
    Require(await serial == 3 && successors == 1);

    var failure = new IOException("predecessor");
    var observed = await Throws<IOException>(() => Calls.Ordered(7, "key",
        (_, _) => { Interlocked.Increment(ref successors); return Task.FromResult(2); },
        s => s.Length, (_, _) => Task.FromException<string>(failure), default));
    Require(ReferenceEquals(failure, observed) && successors == 1);

    // A sibling already admitted must settle before an independent fault escapes.
    var peer = Gate<int>();
    var admitted = Gate<bool>();
    var flaky = Gate<string>();
    var inFlight = Gate<bool>();
    var faulted = Calls.Together(7, "key",
        (_, _) => { admitted.SetResult(true); return peer.Task; },
        s => s.Length, (_, _) => { inFlight.SetResult(true); return flaky.Task; }, default);
    await Task.WhenAll(admitted.Task, inFlight.Task).WaitAsync(TimeSpan.FromSeconds(5));
    flaky.SetException(failure);
    Require(!faulted.IsCompleted);
    peer.SetResult(2);
    Require(ReferenceEquals(failure, await Throws<IOException>(() => faulted)));
}

static async Task CheckIsolation()
{
    int hits = 0;
    Task<int> Count(int key, CancellationToken token)
    {
        Interlocked.Increment(ref hits);
        return Task.FromResult(key);
    }
    Require(await Calls.Shared(7, Count, default) == 21 && hits == 1);
    Require(await Calls.Shared(7, Count, default) == 21 && hits == 2);
    Require(await Calls.Repeated(7, Count, default) == 14 && hits == 4);

    // All calls share the same input. Each pending callback belongs to just one invocation.
    var release = Gate<bool>();
    var allStarted = Gate<bool>();
    int active = 0;
    var calls = Enumerable.Range(0, 32).Select(i => Calls.Shared(7, async (_, _) =>
    {
        if (Interlocked.Increment(ref active) == 32) allStarted.SetResult(true);
        await release.Task;
        return i;
    }, default)).ToArray();
    await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Require(calls.All(t => !t.IsCompleted));
    release.SetResult(true);
    Require((await Task.WhenAll(calls)).SequenceEqual(Enumerable.Range(0, 32).Select(i => 3 * i)));
    Require(active == 32);
    var nested = await Calls.Shared(2, (n, ct) =>
        Calls.Shared(n, (m, _) => Task.FromResult(m + 1), ct), default);
    Require(nested == 27);
}

static async Task CheckCancellation()
{
    using var stop = new CancellationTokenSource();
    var started = Gate<bool>();
    var cleaning = Gate<bool>();
    var release = Gate<bool>();
    var pending = Calls.Shared(1, async (_, token) =>
    {
        Require(token == stop.Token);
        started.SetResult(true);
        try { await Task.Delay(Timeout.Infinite, token); }
        finally
        {
            cleaning.SetResult(true);
            await release.Task;
        }
        return 1;
    }, stop.Token);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    stop.Cancel();
    await cleaning.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Require(!pending.IsCompleted);
    release.SetResult(true);
    await Throws<OperationCanceledException>(() => pending);
    Require(pending.IsCanceled);

    int starts = 0;
    var canceled = Calls.Shared(1, (_, _) => { starts++; return Task.FromResult(1); }, stop.Token);
    await Throws<OperationCanceledException>(() => canceled);
    Require(canceled.IsCanceled && starts == 0);
}

static async Task CheckFailures()
{
    var failure = new FormatException("from callback");
    Require(ReferenceEquals(failure, await Throws<FormatException>(() =>
        Task.FromResult(Calls.Show(0, _ => throw failure, s => s, n => n)))));
    Require(ReferenceEquals(failure, await Throws<FormatException>(() =>
        Calls.Shared(0, (_, _) => throw failure, default))));
    await Throws<InvalidDataException>(() => Calls.Shared(1, (_, _) => null!, default));
    foreach (var invalid in new[] { null!, "\ud800", new string('x', 1048577) })
    {
        await Throws<InvalidDataException>(() =>
            Task.FromResult(Calls.Show(0, _ => invalid, _ => "masked", n => n)));
        await Throws<InvalidDataException>(() =>
            Calls.Conditional(1, 7, _ => 4, (_, _) => Task.FromResult(invalid), default));
    }
    await Throws<InvalidDataException>(() =>
        Calls.Echoed("\udfff", (_, _) => throw new Exception("invalid input reached provider"), default));
    Require(await Calls.Echoed("😀", (s, _) => Task.FromResult(s + "!"), default) == "😀!");
}

static async Task CheckSnapshots()
{
    // Mutate the producer's retained buffer only after its callback returned.
    // Mutate each inspector argument as well. The graph must still retain the original.
    byte[] bytes = [7];
    string[] rows = ["before"];
    byte[] produced = [8];
    var frozen = Calls.Freeze(bytes, rows, (first, second) =>
    {
        Require(first != second && first != produced && second != produced);
        produced[0] = 0;
        first[0] = 1;
        Require(second[0] == 8);
        second[0] = 2;
        return 0;
    }, (data, lines) =>
    {
        Require(data != bytes && lines != rows);
        data[0] = 0;
        lines[0] = "mutated";
        return produced;
    });
    Require(produced[0] == 0 && frozen.SequenceEqual(new byte[] { 7, 8 }));

    string[] supplied = ["after"];
    var held = await Calls.FreezeRows(rows, bytes, (first, second, _) =>
    {
        Require(first != second && first != supplied && second != supplied);
        supplied[0] = "changed";
        first[0] = "mutated";
        Require(second[0] == "after");
        second[0] = "mutated too";
        return Task.FromResult(0);
    }, (lines, data, _) =>
    {
        Require(lines != rows && data != bytes);
        lines[0] = "rewritten";
        data[0] = 0;
        return Task.FromResult(supplied);
    }, default);
    Require(supplied[0] == "changed" && held.SequenceEqual(["before", "after"]));
    Require(rows[0] == "before" && bytes[0] == 7);
}

static async Task CheckPairs()
{
    var skipped = await Calls.Paired(0, 1, "local",
        (_, _, _) => throw new Exception("unused join"),
        (_, _) => throw new Exception("unused bytes"),
        (_, _) => throw new Exception("unused lines"), default);
    Require(skipped.SequenceEqual(["local"]));

    using var stop = new CancellationTokenSource();
    var data = Gate<byte[]>();
    var rows = Gate<string[]>();
    var both = Gate<bool>();
    int starts = 0, joins = 0;
    void Enter()
    {
        if (Interlocked.Increment(ref starts) == 2) both.SetResult(true);
    }
    var pair = Calls.Paired(1, 4, "remote", (lines, bytes, token) =>
    {
        Interlocked.Increment(ref joins);
        Require(token == stop.Token && lines[0] == "remote" && bytes[0] == 4);
        return Task.FromResult(lines);
    }, (n, _) => { Require(n == 4); Enter(); return data.Task; },
       (key, _) => { Require(key == "remote"); Enter(); return rows.Task; }, stop.Token);
    await both.Task.WaitAsync(TimeSpan.FromSeconds(5));
    rows.SetResult(["remote"]);
    Require(Volatile.Read(ref joins) == 0 && !pair.IsCompleted);
    data.SetResult([4]);
    Require((await pair).SequenceEqual(["remote"]) && starts == 2 && joins == 1);

    var error = new IOException("binary input");
    var failure = await Throws<IOException>(() => Calls.Paired(1, 4, "remote",
        (_, _, _) => throw new Exception("joined failed operands"),
        (_, _) => Task.FromException<byte[]>(error), (_, _) => Task.FromResult(Array.Empty<string>()), default));
    Require(ReferenceEquals(error, failure));
    var binary = await Throws<IOException>(() => Calls.Paired(1, 4, "remote",
        (_, _, _) => Task.FromException<string[]>(error), (_, _) => Task.FromResult(Array.Empty<byte>()),
        (_, _) => Task.FromResult(Array.Empty<string>()), default));
    Require(ReferenceEquals(error, binary));
}

static async Task CheckBounds()
{
    const int max = 1 << 20;
    Require(Calls.Freeze([], [], (a, b) => a.Length + b.Length, (_, _) => new byte[max]).Length == max);
    foreach (var invalid in new[] { null!, new byte[max + 1] })
        await Throws<InvalidDataException>(() => Task.FromResult(Calls.Freeze([], [],
            (_, _) => throw new Exception("invalid bytes reached inspector"), (_, _) => invalid)));

    var limit = Enumerable.Repeat("", 65536).ToArray();
    limit[0] = new string('x', max);
    var held = await Calls.FreezeRows([], [], (a, b, _) => Task.FromResult(a.Length + b.Length),
        (_, _, _) => Task.FromResult(limit), default);
    Require(held.Length == 65536 && held[0].Length == max);
    foreach (var invalid in new string[][] { null!, [null!], ["\udfff"], [limit[0], "x"],
             Enumerable.Repeat("", 65537).ToArray() })
        await Throws<InvalidDataException>(() => Calls.FreezeRows([], [],
            (_, _, _) => throw new Exception("invalid lines reached inspector"),
            (_, _, _) => Task.FromResult(invalid), default));
}
