namespace Access;

internal static class Checks
{
    internal static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task Canceled(Task<int> action, CancellationToken token)
    {
        try { await action; }
        catch (OperationCanceledException e) when (e.CancellationToken == token) { return; }
        throw new InvalidDataException("Expected cancellation with original token.");
    }

    public static async Task Run(string dir)
    {
        await Fairness();
        await Cleanup();
        await CancelRace();
        await Ownership(dir);
        await Atomic(dir);
        await Ordinal();
    }

    private static async Task Fairness()
    {
        var gate = new AccessGate();
        var release = Gate();
        var writing = Gate();
        var finish = Gate();
        Task<int> Read() => gate.Run(Claim.Shared, async _ => { await release.Task; return 1; });
        Task<int> a = Read(), b = Read();
        Require(gate.PeakReaders == 2, "readers did not overlap");
        var writer = gate.Run(Claim.Exclusive, async _ =>
        {
            writing.SetResult();
            await finish.Task;
            return 1;
        });
        var later = Enumerable.Range(0, 32).Select(_ => Read()).ToArray();
        Require(gate.Grants == 2 && gate.Queued == 33, "readers bypassed waiting writer");
        release.SetResult();
        await writing.Task;
        Require(gate.Grants == 3 && later.All(t => !t.IsCompleted), "reader crossed active writer");
        finish.SetResult();
        await Task.WhenAll([a, b, writer, .. later]);

        // Cancel a queued writer. A compatible reader may then join the holder.
        using var stop = new CancellationTokenSource();
        var done = Gate();
        var held = gate.Run(Claim.Shared, async _ => { await done.Task; return 1; });
        var pending = gate.Run<int>(Claim.Exclusive, _ => throw new Exception("entered canceled body"), stop.Token);
        var blocked = Read();
        Require(!blocked.IsCompleted, "pending writer lost priority");
        stop.Cancel();
        await Canceled(pending, stop.Token);
        await blocked;
        done.SetResult();
        await held;
    }

    private static async Task Cleanup()
    {
        var gate = new AccessGate();
        using var stop = new CancellationTokenSource();
        var cleaning = Gate();
        var finish = Gate();
        var held = gate.Run(Claim.Shared, async ct =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); return 1; }
            finally { cleaning.SetResult(); await finish.Task; }
        }, stop.Token);
        stop.Cancel();
        await cleaning.Task;
        var writer = gate.Run(Claim.Exclusive, _ => Task.FromResult(2));
        Require(!writer.IsCompleted && gate.Grants == 1, "released during asynchronous cleanup");
        finish.SetResult();
        await Canceled(held, stop.Token);
        Require(await writer == 2, "writer blocked after cleanup");

        try
        {
            await gate.Run(Claim.Exclusive, _ => gate.Run(Claim.Shared, _ => Task.FromResult(0)));
            throw new InvalidDataException("allowed reentry");
        }
        catch (InvalidOperationException) { }
        try { await gate.Run<int>(Claim.Exclusive, _ => throw new FormatException()); }
        catch (FormatException) { }
        Require(await gate.Run(Claim.Shared, _ => Task.FromResult(1)) == 1, "fault leaked reservation");
    }

    private static async Task CancelRace()
    {
        var gate = new AccessGate();
        for (int i = 0; i < 64; ++i)
        {
            using var stop = new CancellationTokenSource();
            var go = Gate();
            var held = gate.Run(Claim.Shared, async _ => { await go.Task; return 0; });
            var contender = gate.Run(Claim.Exclusive, _ => Task.FromResult(1), stop.Token);
            await Task.WhenAll(Task.Run(stop.Cancel), Task.Run(go.SetResult), held);
            try { Require(await contender == 1, "invalid grant"); }
            catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { }
            Require(await gate.Run(Claim.Exclusive, _ => Task.FromResult(2)) == 2, "race leaked a claim");
        }
    }

    private static async Task Ownership(string dir)
    {
        string path = Path.Combine(dir, "cursor");
        File.WriteAllBytes(path, [1, 2, 3]);
        using var cursor = File.OpenRead(path);
        using var other = File.OpenRead(path);
        var owner = new AccessGate();
        var separate = new AccessGate();
        var pause = Gate();
        // Structural match alone accepts Next and a positional read. Next
        // consumes the cursor and must not be exposed as a skippable lookup.
        async Task<int> Next(int _, CancellationToken token)
        {
            await pause.Task.WaitAsync(token);
            return cursor.ReadByte();
        }
        var method = new Operation<int>(owner, Claim.Exclusive, Promise.Settles, Next);
        void Reject(AccessGate identity, Claim claim, Promise promises)
        {
            try { method.Bind(identity, claim, promises); }
            catch (ArgumentException) { return; }
            throw new InvalidDataException("accepted unsatisfied access contract");
        }
        Reject(separate, Claim.Exclusive, 0);
        Reject(owner, Claim.Shared, 0);
        Reject(owner, Claim.Exclusive, Promise.Omissible);
        Reject(owner, Claim.Exclusive, Promise.WholeUpdate);
        var first = method.Bind(owner, Claim.Exclusive, 0)(0, default);
        var second = method.Bind(owner, Claim.Exclusive, 0)(0, default);
        Require(owner.Grants == 1 && owner.Queued == 1, "cursor aliases overlapped");
        Require(await separate.Run(Claim.Exclusive, _ => Task.FromResult(other.ReadByte())) == 1,
            "separate stream blocked");
        pause.SetResult();
        Require(await first == 1 && await second == 2, "cursor order lost");
        // A lying provider can still pass structural and declared checks.
        var lie = new Operation<int>(owner, Claim.Shared, Promise.Settles | Promise.Omissible, Next)
            .Bind(owner, Claim.Shared, Promise.Omissible);
        Require(await lie(0, default) == 3 && cursor.Position == 3, "expected dishonest consuming read");
    }

    private static async Task Atomic(string dir)
    {
        var ledger = new Ledger(Path.Combine(dir, "atomic"));
        using var a = ledger.Open();
        using var b = ledger.Open();
        var left = await a.Read();
        var right = await b.Read();
        await a.Set(left + 1);
        await b.Set(right + 1);
        Require(await a.Read() == 1, "split read/set control should lose an update");
        await a.Set(0);
        var updates = Enumerable.Range(0, 64).Select(i => (i % 2 == 0 ? a : b).Increment());
        Require((await Task.WhenAll(updates)).SequenceEqual(Enumerable.Range(1, 64)) && await b.Read() == 64,
            "atomic update did not span the complete operation across handles");
    }

    private static async Task Ordinal()
    {
        // A later producer reports a duplicate first. Exclusion alone orders
        // arrivals. Resolve the earlier ordinal before emitting a reference.
        var gate = new AccessGate();
        var release = Gate();
        var arrivals = new List<int>();
        var firstSeen = new Dictionary<string, int>();
        var earliest = new Dictionary<string, int>();
        const string digest = "same-key";
        async Task Announce(int ordinal)
        {
            if (ordinal == 0) await release.Task;
            await gate.Run(Claim.Exclusive, _ =>
            {
                arrivals.Add(ordinal);
                firstSeen.TryAdd(digest, ordinal);
                earliest[digest] = Math.Min(ordinal, earliest.GetValueOrDefault(digest, int.MaxValue));
                return Task.FromResult(0);
            });
        }
        var first = Announce(0);
        await Announce(1);
        release.SetResult();
        await first;
        Require(arrivals.SequenceEqual([1, 0]) && firstSeen[digest] == 1 && earliest[digest] == 0, "arrival vs logical order");
    }
}
