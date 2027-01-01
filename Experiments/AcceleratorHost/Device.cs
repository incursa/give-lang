// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Library;

namespace Monad.AcceleratorHost;

internal enum DeviceFailure { Unavailable, Allocation, Upload, Launch, Reset, Readback }

internal enum DeviceStage { Discovery, Build, Allocation, Upload, Launch, Wait, Readback }

internal sealed record DeviceOutage(int Slot, DeviceFailure Failure, DeviceStage? Stage, int? NativeStatus);

internal sealed class DeviceUnavailableException(DeviceFailure failure, string detail, Exception? inner = null,
    DeviceStage? stage = null, int? nativeStatus = null)
    : Exception(detail, inner)
{
    internal DeviceFailure Failure { get; } = Enum.IsDefined(failure) ? failure :
        throw new InvalidDataException("Unknown device failure code.");
    internal DeviceStage? Stage { get; } = stage == null || Enum.IsDefined(stage.Value) ? stage :
        throw new InvalidDataException("Unknown device failure stage.");
    internal int? NativeStatus { get; } = nativeStatus;
}

// Execute owns no host output beyond this call. On failure, Drain must
// settle all submitted work before this device can be abandoned. A failed
// drain, invalid completion or arbitrary exception is never a retry signal.
internal interface IByteDevice
{
    Completion Execute(ByteBranch branch, ReadOnlySpan<byte> input, Span<byte> output, CancellationToken token);
    void Drain();
}

internal readonly record struct Completion(int Status, int Produced, TimeSpan Upload = default,
    TimeSpan Compute = default, TimeSpan Readback = default);

internal enum Route { Cpu, Device, Compare }

internal sealed record CostReview(long CpuTicks, long? DeviceTicks, int? Wins, int Uses, decimal? ProbeTicks,
    decimal? SavingsTicks);

internal readonly record struct Decision(Route Route, string Reason, CostReview? Cost = null, int? ReviewIn = null);

internal sealed record Visit(int Slot, Route Route, string Reason, int Bytes, TimeSpan Start, TimeSpan End,
    TimeSpan Cpu, TimeSpan Device, Completion? Transfer, DeviceFailure? Failure)
{
    internal Decision Planned { get; init; } = new(Route, Reason);
    internal string? Recovery => Failure != null
        ? Planned.Route == Route.Compare ? "UseReference" : "Recompute"
        : Planned.Route != Route ? "Bypass" : null;
    internal int Uploaded => Transfer == null ? 0 : Bytes;
    internal int Downloaded => Transfer?.Produced ?? 0;
}

internal sealed record RejectedJoin(int Slot, int Bytes, int Limit);

internal sealed class GraphResult(int status, byte[][] outputs, Visit[] visits, TimeSpan planning, TimeSpan elapsed)
{
    internal int Status { get; } = status;
    internal byte[][] Outputs { get; } = outputs;
    internal Visit[] Visits { get; } = visits;
    internal TimeSpan Planning { get; } = planning;
    internal TimeSpan Elapsed { get; } = elapsed;
    internal DeviceOutage? Outage { get; init; }
    internal RejectedJoin? Rejection { get; init; }

    private int published;

    internal void Publish(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        // A failed write can have exposed a prefix. Never offer the same
        // result to this stream or another one after the first attempt.
        if (Interlocked.Exchange(ref published, 1) != 0)
            throw new InvalidOperationException("Graph publication was already attempted.");
        string fields = string.Join(',', Outputs.Select(bytes => Convert.ToBase64String(bytes)));
        output.Write(System.Text.Encoding.ASCII.GetBytes($"{Status},{fields}\n"));
    }
}
