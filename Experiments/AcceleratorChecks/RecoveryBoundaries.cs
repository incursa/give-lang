// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;

internal static partial class Checks
{
    private static void RecoveryBoundaries(GraphPlan plan)
    {
        QueueBoundaries();
        CompetingFaults(plan);

        var reset = new DeviceUnavailableException(DeviceFailure.Reset, "lost queue");
        var unavailable = new TestDevice { Error = reset };
        var runner = new GraphRunner(plan, unavailable);
        using var cancel = new CancellationTokenSource();
        unavailable.DuringDrain = cancel.Cancel;
        var cancellation = Throws<OperationCanceledException>(() =>
            runner.Run(Sample(), Mode.Automatic, cancel.Token, choose: Device));
        Check(cancellation.CancellationToken == cancel.Token, "Cancellation during drain lost its token.");
        Equal(runner.Run(Sample(), Mode.Automatic, choose: Device), Expected());
        Check(unavailable.Attempts == 1 && unavailable.Drains == 1, "Cancellation revived a lost queue.");

        // Cancellation still wins, but an invalid completion cannot make
        // this queue safe to reuse on the next invocation.
        foreach (bool wrong in new[] { false, true })
        {
            using var stopped = new CancellationTokenSource();
            var corrupt = new TestDevice { During = stopped.Cancel, Wrong = wrong, Status = wrong ? 0 : -1 };
            var rejected = new GraphRunner(plan, corrupt);
            Throws<OperationCanceledException>(() => rejected.Run(Sample(), Mode.Compare, stopped.Token));
            Throws<InvalidOperationException>(() => rejected.Run(Sample(), Mode.Automatic), "Discard");
            Check(corrupt.Attempts == 1, "Reused a canceled, invalid completion.");
        }

        var badRoute = new TestDevice();
        Throws<InvalidDataException>(() => new GraphRunner(plan, badRoute).Run(Sample(), Mode.Automatic,
            choose: (slot, _) => slot == 5 ? new((Route)99, "unknown") : Device(slot, 0)), "slot 5");
        Check(badRoute.Attempts == 0, "An invalid plan started device work.");
        var unknown = new TestDevice
        {
            During = () => throw new DeviceUnavailableException((DeviceFailure)99, "unknown")
        };
        var invalid = new GraphRunner(plan, unknown);
        Throws<InvalidDataException>(() => invalid.Run(Sample(), Mode.Automatic, choose: Device), "failure");
        Throws<InvalidOperationException>(() => invalid.Run(Sample(), Mode.Automatic), "Discard");
        Check(unknown.Attempts == 1 && unknown.Drains == 1, "An unknown error triggered recovery.");

        // A familiar driver status does not establish what failed if the
        // adapter reports an operation outside the device contract.
        var badStage = new TestDevice { During = () => OpenClDevice.Check(Cl.Unavailable, (DeviceStage)99) };
        var malformed = new GraphRunner(plan, badStage);
        Throws<InvalidDataException>(() => malformed.Run(Sample(), Mode.Automatic, choose: Device), "stage");
        Throws<InvalidOperationException>(() => malformed.Run(Sample(), Mode.Automatic), "Discard");
        Check(badStage.Attempts == 1 && badStage.Drains == 1, "Recovered from an unknown device stage.");

        // A device cannot make an unrelated cancellation look like a
        // request from the caller and keep an untrusted queue in service.
        var foreign = new TestDevice { Error = new OperationCanceledException(new CancellationToken(true)) };
        var stoppedQueue = new GraphRunner(plan, foreign);
        Throws<OperationCanceledException>(() => stoppedQueue.Run(Sample(), Mode.Automatic, choose: Device));
        Throws<InvalidOperationException>(() => stoppedQueue.Run(Sample(), Mode.Automatic), "Discard");
        Check(foreign.Drains == 1 && foreign.Attempts == 1, "An unrelated cancellation allowed another submission.");

        var drained = new TestDevice { Error = reset, FailAt = 2 };
        var recovered = new GraphRunner(plan, drained).Run(Sample(), Mode.Automatic, maxIterations: 16, choose: Device);
        Equal(recovered, Expected());
        using var sink = new MemoryStream();
        recovered.Publish(sink);
        long written = sink.Length;
        Throws<InvalidOperationException>(() => recovered.Publish(sink), "publication");
        Check(written > 0 && sink.Length == written, "Republished a recovered result.");
    }
}
