// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal sealed partial class InventoryChecks
{
    // Specify the observable calls and answers independently of the emitted plan.
    // In particular, two reads of the same bin can return different offers.
    private sealed record Order(int Number, object Expected, params (int Bin, object Reply)[] Calls);

    private async Task QuoteOrders(SourceText library, SourceText locations, SourceText frozen,
        ImmutableArray<GiveModule> pins)
    {
        string original = Read("supply.Order.gv");
        string serial = original.Replace("public int main", "public serial int main");
        string inline = serial[..serial.IndexOf("private int Quote", StringComparison.Ordinal)] +
            serial[serial.IndexOf("public serial", StringComparison.Ordinal)..]
                .Replace("Quote(number)", "WithDelivery(number, false, Supplier(number))")
                .Replace("Quote(8)", "WithDelivery(8, false, Supplier(8))");
        var leftError = new IOException("bin 2");
        var rightError = new IOException("bin 8");
        Order success = new(2, 2032, (2, 5), (8, 3));
        Order local = new(1, 762, (8, 3));
        Order repeat = new(2, 2032, (2, 5), (2, 3));
        GivePackage? warm = null;
        int initial = outcomes;

        async Task Verify(string label, string body, bool sequence, params Order[] rows)
        {
            var source = new SourceText(body, "Order.gv");
            var raw = new GivePackage([source, library, length, locations, frozen], warm, entries: [DeskEntry]);
            var sealedDesk = new GivePackage([source], raw, modules: pins, entries: [DeskEntry]);
            warm = sealedDesk;
            var bytes = sealedDesk.Model.Write();
            Check(raw.Model.Write().SequenceEqual(bytes), label + " differs with pinned stock.");
            var restored = EntryPackage.Read(bytes);
            foreach (var candidate in new[] { restored, GiveSpecialization.Apply(restored) })
            {
                var model = EntryPackage.Read(candidate.Write());
                Check(model.Write().SequenceEqual(candidate.Write()), label + " changed on reload.");
                Reject(() => model.Link([DeskEntry], []), Offer);
                var link = model.Link([DeskEntry], [SupplierGrant])[DeskEntry];
                foreach (bool strict in new[] { true, false })
                {
                    foreach (var row in rows)
                    {
                        // Sync and ready success controls. The suspended checks below
                        // also cover competing failures and original exception identity.
                        if (row.Expected is int) await ReadyOrder(link, row, strict);
                        await HeldOrder(label, link, row, strict, sequence);
                        if (row.Calls.Length == 2 && !sequence)
                            await HeldOrder(label, link, row, strict, sequence, reverse: true);
                    }
                    if (label is "pair" or "serial")
                    {
                        await HeldOrder(label, link, success, strict, sequence, capacity: 1);
                        await HeldOrder(label, link, success, strict, sequence, cancel: true);
                    }
                }
            }
        }

        await Verify("pair", original, false,
            success, local, new(8, 2032, (8, 5), (8, 3)),
            new(12, "Overflow", (8, 3)), new(0, "Contract", (8, 3)),
            new(4, "Contract", (4, -1), (8, 8454661)),
            new(2, "Overflow", (2, 8454661), (8, -1)),
            new(2, leftError, (2, leftError), (8, rightError)),
            new(2, rightError, (2, 5), (8, rightError)));
        // The declarations and their slots have not moved. Swapping the
        // operands changes which error is primary, in either completion order.
        await Verify("swapped", original.Replace("first + second", "second + first"), false,
            new(2, 2032, (8, 3), (2, 5)), new(4, "Overflow", (8, 8454661), (4, -1)),
            new(2, rightError, (8, rightError), (2, leftError)));
        await Verify("serial", serial, true, success, local, new(12, "Overflow"), new(0, "Contract"),
            new(4, "Contract", (4, -1)), new(2, leftError, (2, leftError)),
            new(2, rightError, (2, 5), (8, rightError)));
        await Verify("serial swapped", serial.Replace("first + second", "second + first"), true,
            success, new(2, leftError, (2, leftError)));
        // A serial function with both quotes in one statement has no
        // statement boundary between the two calls.
        string grouped = serial[..serial.IndexOf("    var first", StringComparison.Ordinal)] +
            "    return Quote(number) + Quote(8);\n}\n";
        await Verify("one serial statement", grouped, false, success,
            new(2, leftError, (2, leftError), (8, rightError)));
        await Verify("two calls", original.Replace("Quote(8)", "Quote(number)"), false, repeat, new(1, 0));
        await Verify("one call", original.Replace("Quote(8)", "first"), false, new(2, 2540, (2, 5)), new(1, 0));
        await Verify("guard", original.Replace("Quote(8)", "Quote(4)")
            .Replace("return first + second;", "return if (number == 7) { first + second } else { first };"),
            false, new(2, 1270, (2, 5)), new(1, 0), new(7, "Contract", (4, -1)));

        // Moving a supplier argument into the serial caller makes the expression
        // mandatory there, even for a bin already on the rack.
        await Verify("inline serial", inline, true, new(1, 762, (1, 5), (8, 3)), new(1, leftError, (1, leftError)));
        Console.WriteLine($"PASS {outcomes - initial} two-bin order executions");
    }

    private async Task ReadyOrder(LinkedEntry link, Order row, bool strict)
    {
        foreach (bool ready in new[] { false, true })
        {
            int count = 0;
            object Ask(HostBinding host, object[] args)
            {
                var (bin, reply) = row.Calls[count++];
                Check(host.Contract.Name == Offer && args is [int n] && n == bin, "Wrong immediate supplier.");
                return reply;
            }

            object total;
            if (ready)
            {
                var runner = new AsyncEntryRunner(link, (host, args, _) => Task.FromResult(Ask(host, args)));
                total = strict ? await runner.RunCheckedAsync([row.Number]) : await runner.RunAsync([row.Number]);
            }
            else
            {
                var runner = new EntryRunner(link, Ask);
                total = strict ? runner.RunChecked([row.Number]) : runner.Run([row.Number]);
            }
            Check(total.Equals(row.Expected) && count == row.Calls.Length, "Wrong immediate quote total or call count.");
            outcomes++;
        }
    }

    private async Task HeldOrder(string label, LinkedEntry link, Order row, bool strict, bool sequence,
        bool reverse = false, int capacity = 2, bool cancel = false)
    {
        string note = $"{label}({row.Number}), checked={strict}, reversed={reverse}, capacity={capacity}, stop={cancel}";
        using var stop = new CancellationTokenSource();
        var log = new AsyncEntryLog();
        var replies = row.Calls.Select(_ => new TaskCompletionSource<object>(
            TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var tokens = new CancellationToken[replies.Length];
        int called = 0;
        var runner = new AsyncEntryRunner(link, (host, args, token) =>
        {
            int index = Interlocked.Increment(ref called) - 1;
            if (index >= replies.Length || host.Contract.Name != Offer ||
                args is not [int number] || number != row.Calls[index].Bin)
                throw new Exception("Unexpected quote " + note);
            tokens[index] = token;
            return replies[index].Task;
        }, maxPending: capacity);

        var run = strict ? runner.RunCheckedAsync([row.Number], stop.Token, log: log) :
            runner.RunAsync([row.Number], stop.Token, log: log);
        var limit = TimeSpan.FromSeconds(10);
        async Task Observed(int occurrence, string phase)
        {
            while (true)
            {
                var view = log.Read();
                if (view.Events.Any(e => e.Occurrence == occurrence && e.Phase == phase)) return;
                if (view.Finished || view.Truncated) throw new Exception($"Missing #{occurrence} {phase} for {note}.");
                await log.WaitForChangeAsync(view.Events.Count).WaitAsync(limit);
            }
        }

        int admitted = Math.Min(replies.Length, sequence ? 1 : capacity);
        try
        {
            // RunAsync drives the ready work before yielding to the held callbacks.
            Check(called == admitted && log.Read().Events.Count(e => e.Phase == "pending") == admitted,
                "Wrong initial demand " + note);
            if (cancel)
            {
                stop.Cancel();
                Check(tokens.Take(admitted).All(t => t.IsCancellationRequested), "Missed stop " + note);
            }
            int count = cancel ? admitted : replies.Length;
            for (int turn = 0; turn < count; turn++)
            {
                int i = reverse ? count - turn - 1 : turn;
                await Observed(i + 1, "pending");
                Check(!run.IsCompleted, "Returned before a held read finished " + note);
                object reply = row.Calls[i].Reply;
                if (reply is Exception failure) replies[i].SetException(failure);
                else replies[i].SetResult(reply);
                // A second release is permitted only once the first settlement is
                // actually recorded. No timing assumption orders the callbacks.
                if (turn + 1 < count) await Observed(i + 1, reply is Exception ? "failed" : "settled");
            }

            object actual;
            try { actual = await run.WaitAsync(limit); }
            catch (OperationCanceledException error) when (cancel && error.CancellationToken == stop.Token)
            { actual = "canceled"; }
            catch (IOException error) { actual = error; }
            catch (Exception error) when (ScalarRunner.Classify(error) is { } failure) { actual = failure.ToString(); }
            var final = log.Read();
            object expected = cancel ? "canceled" : row.Expected;
            Check(expected.Equals(actual), $"Expected {expected}, got {actual} in {note}");
            string terminal = cancel ? "canceled" : expected is int ? "completed" : "failed";
            Check(called == count && final.Finished && !final.Truncated && final.Events[^1].Phase == terminal,
                "Wrong termination " + note);
            var starts = final.Events.Where(e => e.Phase == "started").ToArray();
            Check(starts.Select(e => e.Occurrence).SequenceEqual(Enumerable.Range(1, count)) &&
                starts.All(e => e.Provider == Offer && e.Slot is > 0) && starts.Select(e => e.Slot).Distinct().Count() == count,
                "Lost supplier occurrence " + note);
            outcomes++;
        }
        finally
        {
            foreach (var reply in replies) reply.TrySetCanceled();
        }
    }
}
