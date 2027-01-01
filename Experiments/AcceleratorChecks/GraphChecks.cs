// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.AcceleratorHost;
using Monad.Library;
using Monad.MapExecution;

internal static partial class Checks
{
    private sealed class TestDevice : IByteDevice
    {
        internal int Attempts, Drains;
        internal int FailAt = 1;
        internal Exception? Error, DrainError;
        internal bool Wrong;
        internal int Status, Missing;
        internal Action? During, DuringDrain;

        public Completion Execute(ByteBranch branch, ReadOnlySpan<byte> input, Span<byte> output,
            CancellationToken token)
        {
            Attempts++;
            During?.Invoke();
            output.Fill(0xff);
            if (Attempts == FailAt && Error != null) throw Error;
            for (int i = 0; i < input.Length; i++) output[i] = (byte)(input[i] >> branch.Passes);
            if (Wrong && Attempts == FailAt) output[0] ^= 1;
            return new(Status, output.Length - Missing);
        }

        public void Drain()
        {
            Drains++;
            DuringDrain?.Invoke();
            if (DrainError != null) throw DrainError;
        }
    }

    private static void Eligibility()
    {
        foreach (var invalid in new[]
        {
            Source.Replace("public Result Process", "public serial Result Process"),
            Source.Replace("data[i] / 2", "data[i + 1] / 2"),
            Source.Replace("data[i] / 2", "data[i] / data[i]"),
            Source.Replace("data[i] / 2", "data[i] * 255 / 256"),
            Source.Replace("var x = Half(left);", "var x = Half(left); if (ByteCount(right) == 1) { x = left; }")
        })
        {
            var package = Bind(invalid);
            Throws<InvalidDataException>(() => new GraphPlan(package), "GV3010");
        }
        foreach (var effect in new[] { "ordered port bytes Load();", "read bytes Load();" })
        {
            var package = Bind($"namespace Port; {effect} public bytes main(bytes x) {{ return ConcatBytes(x, Load()); }}",
                "Port.main", false);
            Throws<InvalidDataException>(() => new GraphPlan(package), "pure");
        }
        var chain = new GraphPlan(Bind(Source, "Samples.Chain", false));
        Check(chain.Graph.Nodes is [{ Transform.Passes: 2 }], "Lost pass boundary.");
        var test = new TestDevice();
        var runner = new GraphRunner(chain, test);
        Equal(runner.Run([[255, 8, 4]], Mode.Compare, maxIterations: 6), [63, 2, 1]);
        Throws<IterationLimitException>(() => runner.Run([[255, 8, 4]], Mode.Compare, maxIterations: 5));
        Check(test.Attempts == 1, "Exhausted quota reached a device.");

        var duplicate = new GraphPlan(Bind(Source, "Samples.Repeat", false));
        var repeated = new GraphRunner(duplicate, new TestDevice());
        Equal(repeated.Run([[9, 18]], Mode.Compare, maxIterations: 6), [2, 4, 2, 4]);
        Check(duplicate.Graph.Nodes[1].Sources is [1, 1], "Lost repeated operand.");

        // The last division would hide a flipped low bit in the shared slot.
        var corrupt = new TestDevice { Wrong = true };
        var checkedRun = new GraphRunner(duplicate, corrupt);
        Throws<InvalidDataException>(() => checkedRun.Run([[9, 18]], Mode.Compare), "disagree at slot 1");
        Check(corrupt.Attempts == 1, "A dependent consumed an incorrect intermediate.");
    }

    private static Decision Device(int slot, int length) => new(Route.Device, "exercise recovery");

    private static void Scheduling(GraphPlan plan)
    {
        var mock = new TestDevice();
        var runner = new GraphRunner(plan, mock);
        var cpu = runner.Run(Sample(), Mode.Cpu);
        Equal(cpu, Expected());
        Check(mock.Attempts == 0, "CPU requested a device.");
        var gpu = runner.Run(Sample(), Mode.Device);
        Equal(gpu, Expected());
        Order(plan.Graph, gpu);
        Check(mock.Attempts == 3 && gpu.Visits.Count(v => v.Route == Route.Device) == 3, "Wrong device partition.");
        var mixed = runner.Run(Sample(), Mode.Automatic, choose: (slot, _) =>
            slot == 3 ? new(Route.Cpu, "small") : new(Route.Device, "large"));
        Equal(mixed, Expected());
        Order(plan.Graph, mixed);
        Check(mixed.Visits.Select(v => v.Route).SequenceEqual([Route.Device, Route.Cpu, Route.Cpu, Route.Device]),
            "Mixed placement ignored a dependency.");
        var inputs = Sample();
        mock.During = () => { Array.Fill(inputs[0], (byte)0); Array.Fill(inputs[1], (byte)0); };
        Equal(runner.Run(inputs, Mode.Compare), Expected());
        mock.During = null;
        Equal(runner.Run([[], []], Mode.Automatic, choose: Device), [], [], []);
        Equal(runner.Run([[], [4]], Mode.Device), [2], [1], []);

        var original = new GraphRunner(plan);
        Equal(original.Run(Sample(), Mode.Automatic), Expected());
        Throws<DeviceUnavailableException>(() => original.Run(Sample(), Mode.Device));
        Throws<DeviceUnavailableException>(() => original.Run(Sample(), Mode.Compare));
        Throws<InvalidDataException>(() => runner.Run([[]], Mode.Device));
        Throws<InvalidDataException>(() => runner.Run([new byte[1048577], []], Mode.Device));
        int before = mock.Attempts;
        var failed = runner.Run([new byte[524288], new byte[524289]], Mode.Automatic, choose: Device);
        using var stream = new MemoryStream();
        failed.Publish(stream);
        Check(mock.Attempts == before && Encoding.ASCII.GetString(stream.ToArray()) == "5,,,\n",
            "Oversized join must fail before dispatch.");
    }

    private static void Recovery(GraphPlan plan)
    {
        foreach (var failure in Enum.GetValues<DeviceFailure>())
        foreach (int at in new[] { 1, 2, 3 })
        {
            var test = new TestDevice { Error = new DeviceUnavailableException(failure, "injected"), FailAt = at };
            var runner = new GraphRunner(plan, test);
            var run = runner.Run(Sample(), Mode.Automatic, maxIterations: 16, choose: Device);
            Equal(run, Expected());
            Order(plan.Graph, run);
            Check(test.Attempts == at && test.Drains == 1 && run.Visits.Single(v => v.Failure != null).Failure == failure
                && run.Visits.Count(v => v.Route == Route.Device) == at - 1, "Lost complete work or retried a submission.");
            Equal(runner.Run(Sample(), Mode.Automatic, choose: Device), Expected());
            Check(test.Attempts == at, "A failed device was reused.");
            Throws<DeviceUnavailableException>(() => runner.Run(Sample(), Mode.Device));
        }
        var unavailable = new DeviceUnavailableException(DeviceFailure.Reset, "lost device");
        foreach (var mode in new[] { Mode.Device, Mode.Compare })
        {
            var mock = new TestDevice { Error = unavailable };
            Throws<DeviceUnavailableException>(() => new GraphRunner(plan, mock).Run(Sample(), mode));
            Check(mock.Drains == 1 && mock.Attempts == 1, "Explicit request fell back.");
        }
        var probe = new TestDevice { Error = unavailable };
        var compared = new GraphRunner(plan, probe).Run(Sample(), Mode.Automatic, choose: (_, _) => new(Route.Compare, "probe"));
        Equal(compared, Expected());
        Check(probe.Attempts == 1 && compared.Visits[0].Failure == DeviceFailure.Reset, "Comparison retried.");
    }

    private sealed class BrokenStream : MemoryStream
    {
        internal int Writes;
        public override void Write(byte[] buffer, int offset, int count)
        {
            Writes++;
            base.Write(buffer, offset, 1);
            throw new IOException("partial write");
        }
    }

    private static void Refusals(GraphPlan plan)
    {
        foreach (var mock in new[] { new TestDevice { Status = 5 }, new TestDevice { Missing = 1 },
            new TestDevice { Missing = -1 }, new TestDevice { Status = -1 } })
        {
            Throws<InvalidDataException>(() => new GraphRunner(plan, mock).Run(Sample(), Mode.Automatic, choose: Device),
                "completion");
            Check(mock.Attempts == 1, "Invalid completion was retried.");
        }
        var wrong = new TestDevice { Wrong = true };
        var rejected = new GraphRunner(plan, wrong);
        Throws<InvalidDataException>(() => rejected.Run(Sample(), Mode.Automatic,
            choose: (_, _) => new(Route.Compare, "probe")), "disagree");
        Throws<InvalidOperationException>(() => rejected.Run(Sample(), Mode.Automatic), "Discard");
        Check(wrong.Attempts == 1, "Wrong result was masked.");
        var reset = new DeviceUnavailableException(DeviceFailure.Reset, "reset");
        foreach (var error in new Exception[] { new IOException(), new OutOfMemoryException(),
            new InvalidDataException(), new IterationLimitException(3), new OperationCanceledException() })
        {
            var mock = new TestDevice { Error = error };
            var observed = Throws<Exception>(() => new GraphRunner(plan, mock).Run(Sample(), Mode.Automatic, choose: Device));
            Check(ReferenceEquals(error, observed) && mock.Attempts == 1 && mock.Drains == 1,
                "Unexpected device exception was changed or retried.");
        }
        var broken = new TestDevice { Error = reset, DrainError = new IOException("not drained") };
        var undrained = new GraphRunner(plan, broken);
        Throws<IOException>(() => undrained.Run(Sample(), Mode.Automatic, choose: Device), "not drained");
        Throws<InvalidOperationException>(() => undrained.Run(Sample(), Mode.Automatic), "Discard");
        Check(broken.Drains == 1 && broken.Attempts == 1, "An undrained device was reused.");

        foreach (bool loseDevice in new[] { false, true })
        {
            using var cancel = new CancellationTokenSource();
            var mock = new TestDevice { During = cancel.Cancel, Error = loseDevice ? reset : null };
            var runner = new GraphRunner(plan, mock);
            var error = Throws<OperationCanceledException>(() => runner.Run(Sample(), Mode.Automatic, cancel.Token, choose: Device));
            Throws<OperationCanceledException>(() => runner.Run(Sample(), Mode.Automatic, cancel.Token, choose: Device));
            Check(error.CancellationToken == cancel.Token && mock.Attempts == 1 && mock.Drains == (loseDevice ? 1 : 0),
                "Canceled submission published, repeated or failed to drain.");
        }
        var test = new TestDevice();
        var host = new GraphRunner(plan, test);
        Throws<IterationLimitException>(() => host.Run(Sample(), Mode.Automatic, maxIterations: 15, choose: Device));
        Check(test.Attempts == 0, "A short quota allowed partial work.");
        using var sink = new BrokenStream();
        var result = host.Run(Sample(), Mode.Automatic, choose: Device);
        Throws<IOException>(() => result.Publish(sink), "partial write");
        Throws<InvalidOperationException>(() => result.Publish(sink), "publication");
        Check(sink.Length == 1 && sink.Writes == 1 && test.Attempts == 3, "Publication was retried.");
        RecoveryBoundaries(plan);
    }
}
