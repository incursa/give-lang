// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;

internal static partial class Checks
{
    private static void QueueBoundaries()
    {
        int drains = 0;
        int Finish(nint queue)
        {
            if (queue != 7) throw new InvalidOperationException("Wrong queue.");
            drains++;
            return 0;
        }

        var queue = new OpenClSubmission();
        Throws<DeviceUnavailableException>(() => queue.Enqueued(Cl.Resources, 123));
        queue.RequireIdle();
        queue.Drain(7, Finish);
        Check(drains == 0, "An unsuccessful first enqueue produced a pending command.");

        Check(queue.Enqueued(0, 1) == 1 && queue.Enqueued(0, 2) == 2, "Lost a confirmed event.");
        Throws<InvalidOperationException>(queue.RequireIdle, "pending");
        queue.Waited(0);
        queue.RequireIdle();
        queue.Drain(7, Finish);
        Check(drains == 0, "A verified wait needed a second synchronization.");

        queue.Enqueued(0, 1);
        Throws<DeviceUnavailableException>(() => queue.Enqueued(Cl.Resources, 999));
        queue.Drain(7, Finish);
        queue.RequireIdle();
        Check(drains == 1, "A rejected second launch abandoned the first one.");

        Throws<InvalidDataException>(() => queue.Enqueued(0, 0), "completion event");
        queue.Drain(7, Finish);
        Check(drains == 2, "A missing event left a successful enqueue undrained.");

        queue.Enqueued(0, 3);
        var lost = Throws<DeviceUnavailableException>(() => queue.Waited(Cl.FailedEvent));
        Check(lost.Stage == DeviceStage.Wait && lost.Failure == DeviceFailure.Reset, "Lost wait classification.");
        queue.Drain(7, Finish);
        queue.Drain(7, Finish);
        Check(drains == 3, "Failed wait did not drain exactly once.");

        foreach (int code in new[] { Cl.Unavailable, Cl.Resources, Cl.FailedEvent, -30 })
        {
            var bad = new OpenClSubmission();
            bad.Enqueued(0, 42);
            int calls = 0;
            var first = Throws<InvalidDataException>(() => bad.Drain(7, _ => { calls++; return code; }),
                $"({code})");
            var second = Throws<InvalidDataException>(() => bad.Drain(7, Finish));
            Check(ReferenceEquals(first, second) && bad.DrainFailed && calls == 1 && drains == 3,
                "Retried or hid an unconfirmed drain.");
            Throws<InvalidDataException>(bad.RequireIdle);
            Throws<InvalidDataException>(() => bad.Enqueued(0, 1));
            Throws<InvalidDataException>(() => bad.Waited(0));
        }
        var missing = new OpenClSubmission();
        missing.Enqueued(0, 1);
        Throws<EntryPointNotFoundException>(() => missing.Drain(7, _ => throw new EntryPointNotFoundException()));
        Throws<EntryPointNotFoundException>(missing.RequireIdle);
    }

    private static void CompetingFaults(GraphPlan plan)
    {
        // Both parents must start. Regardless of which lane acquires the
        // gate first, the caller must learn that the queue did not drain.
        using var active = new Barrier(2);
        var failure = new IOException("undrained queue");
        byte[][] values = [.. Sample(), null!, null!, null!, null!];
        Decision[] choices = [new(Route.Device, ""), new(Route.Cpu, ""), new(Route.Cpu, ""), new(Route.Device, "")];
        byte[]? Fail(int index, bool gpu)
        {
            if (index > 1 || !active.SignalAndWait(TimeSpan.FromSeconds(30)))
                throw new InvalidOperationException("Expected only the independent parents.");
            if (gpu) throw failure;
            throw new OperationCanceledException();
        }
        Check(ReferenceEquals(failure, Throws<IOException>(() =>
            GraphRunner.Schedule(plan.Graph, values, choices, Fail, default))), "Cancellation hid a drain failure.");
        Check(values.Skip(2).All(x => x == null), "Published a parent after a competing failure.");
    }
}
