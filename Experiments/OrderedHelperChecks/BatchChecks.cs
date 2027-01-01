// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Exercise a real pinned library from a caller that owns a separate resource.
// The local table runner intentionally cannot supply the Save permission.
internal static class BatchChecks
{
    const string Entry = "Bookshop.Batch.Place";
    static readonly HostBinding Stock = new(new("host.Bookshop.Shelf.OnHand", ["int"], "int", Effect.Read));
    static readonly HostBinding Save = new(new("host.Bookshop.Batch.Save", ["int", "int", "int", "int"],
        "int", Effect.Ordered, "inventory"), "bookshop");
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception(detail);
    }

    static LinkedEntry Link(EntryPackage package) => package.Link([Entry], [Stock, Save])[Entry];

    internal static async Task Run(string path, string client, string module, string pin)
    {
        var bytes = File.ReadAllBytes(path);
        var package = EntryPackage.Read(bytes);
        var supplier = GiveModule.Read(File.ReadAllBytes(module), pin);
        var source = File.ReadAllText(client);
        GivePackage Build(string text, GivePackage? previous = null) =>
            new([new(text, "Batch.gv")], previous, modules: [supplier], entries: [Entry]);
        var original = Build(source);
        Check(bytes.SequenceEqual(original.Model.Write()) && bytes.SequenceEqual(package.Write()), "Batch source/pin");
        foreach (var permission in new[] { Stock, Save })
        {
            try { package.Link([Entry], [permission]); }
            catch (InvalidDataException e) when (e.Message.Contains(
                (permission == Stock ? Save : Stock).Contract.Name, StringComparison.Ordinal)) { continue; }
            throw new Exception("One permission must not grant the other.");
        }
        var link = Link(package);
        var serial = source.Replace("public int Place(", "public serial int Place(");
        var ordered = Build(serial, original);
        Check(ordered.Model.Write().SequenceEqual(Build(serial).Model.Write()), "Stale serial client");
        Check(Build(source, ordered).Model.Write().SequenceEqual(bytes), "Stale ordinary client");
        var sequential = Link(ordered.Model);
        foreach (bool check in new[] { false, true })
        {
            foreach (var target in new[] { link, sequential })
            {
                Ready(target, check, 1, 1, [], [1, 4, 1, 0]);
                Ready(target, check, 2, 2, [2], [2, 7, 2, 0]);
                Ready(target, check, 1, 2, [2], [1, 4, 2, 7]);
                Ready(target, check, 3, 4, [3, 4], []);
                Ready(target, check, 2, 4, [2, 4], [2, 7, 4, 0]);
                Ready(target, check, 2, 5, [2, 5], [], fail: true);
            }
            foreach (bool reverse in new[] { false, true })
            {
                await Held(link, check, reverse, false);
                await Held(link, check, reverse, true);
            }
            await Held(sequential, check, false, false, serial: true);
            await Held(sequential, check, false, true, serial: true);
        }
        Console.WriteLine("PASS Bookshop batch with a pinned read, guarded duplicates, ordered receipts and competing failures");
    }

    static void Ready(LinkedEntry link, bool check, int first, int second,
        int[] expectedReads, int[] expectedWrite, bool fail = false)
    {
        var reads = new List<int>();
        var writes = new List<object[]>();
        var runner = new EntryRunner(link, (binding, args) =>
        {
            if (binding == Save)
            {
                writes.Add(args);
                return 123;
            }
            Check(binding == Stock, "Unrecognized callback");
            int shelf = (int)args.Single();
            reads.Add(shelf);
            return shelf switch { 2 => 5, 3 => 12, 4 => 16, 5 => -1, _ => throw new Exception("Unexpected shelf") };
        });
        try
        {
            var result = check ? runner.RunChecked([first, second]) : runner.Run([first, second]);
            Check(!fail && result.Equals(expectedWrite.Length == 0 ? 0 : 123), "Wrong receipt");
        }
        catch (ContractException) when (fail) { }
        Check(reads.Order().SequenceEqual(expectedReads), "Missing, repeated or unselected read");
        Check(expectedWrite.Length == 0 ? writes.Count == 0 :
            writes.Count == 1 && writes[0].Cast<int>().SequenceEqual(expectedWrite), "Wrong order submitted");
    }

    static async Task Held(LinkedEntry link, bool check, bool reverse, bool fail, bool serial = false)
    {
        var events = new ConcurrentQueue<int>();
        var reads = new[] { Gate(), Gate() };
        var second = Gate();
        var fault = new IOException("first");
        var runner = new AsyncEntryRunner(link, (binding, args, _) =>
        {
            if (binding == Save)
            {
                Check(args is [2, 7, 3, 4], "Save preceded the joined quantities");
                events.Enqueue(0);
                return Task.FromResult<object>(123);
            }
            int shelf = (int)args.Single();
            Check(binding == Stock && shelf is 2 or 3, "Unknown read");
            events.Enqueue(shelf);
            if (shelf == 3) second.SetResult(true);
            return reads[shelf - 2].Task;
        });
        var pending = check ? runner.RunCheckedAsync([2, 3]) : runner.RunAsync([2, 3]);
        Check(!pending.IsCompleted && events.SequenceEqual(serial ? [2] : [2, 3]), "Initial read admission");
        void Release(int index)
        {
            if (fail) reads[index].SetException(index == 0 ? fault : new FormatException("second"));
            else reads[index].SetResult(index == 0 ? 5 : 8);
        }
        Release(reverse ? 1 : 0);
        if (!serial || !fail)
        {
            if (serial) await second.Task.WaitAsync(Timeout);
            Check(!pending.IsCompleted && !events.Contains(0), "Order before both reads settled");
            Release(reverse ? 0 : 1);
        }
        try
        {
            Check((await pending.WaitAsync(Timeout)).Equals(123) && !fail, "Expected read failure");
        }
        catch (IOException e) when (fail && ReferenceEquals(e, fault)) { }
        int[] expected = !fail ? [2, 3, 0] : serial ? [2] : [2, 3];
        Check(events.SequenceEqual(expected), "Wrong read order or unexpected publication");

        static TaskCompletionSource<object> Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
