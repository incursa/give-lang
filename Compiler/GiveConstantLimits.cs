// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.MapExecution;

namespace Monad.Compiler;

/// <summary>Policy for all required initializers in one source snapshot.
/// Zero forbids the corresponding kind of work. This never changes a model
/// limit, a deployed request quota or the meaning of an operation.</summary>
public sealed record GiveConstantLimits(long Slots = 16L << 20, long Iterations = 1L << 20,
    long DataBytes = 64L << 20, long OutputBytes = 16L << 20)
{
    public void Validate()
    {
        if (Slots < 0 || Iterations < 0 || DataBytes < 0 || OutputBytes < 0)
            throw new InvalidDataException("Expected nonnegative --const-slots, --const-iterations, --const-bytes and --const-output.");
    }
}

internal readonly record struct ConstantCost(CheckedWork Work, long Output, long RequiredData)
{
    public static ConstantCost operator -(ConstantCost x, ConstantCost y) =>
        new(new(x.Work.Slots - y.Work.Slots, x.Work.Iterations - y.Work.Iterations,
            x.Work.DataBytes - y.Work.DataBytes), x.Output - y.Output, x.RequiredData - y.Work.DataBytes);
}

/// <summary>Owned by one binding request. Each reused declaration is charged
/// under the same policy and in the same order as a clean build.</summary>
internal sealed class ConstantBuild
{
    internal ApplicationSites? Sites { get; init; }
    internal DataCompiler.BuildRecorder? Recorder { get; init; }
    public CheckedWorkMeter Meter { get; }
    public CancellationToken Cancellation { get; }

    public ConstantBuild(GiveConstantLimits limits, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        cancellation.ThrowIfCancellationRequested();
        Meter = new(new(limits.Slots, limits.Iterations, limits.DataBytes), limits.OutputBytes,
            Monad.Computation.TextConstants.MaxBodyBytes);
        Cancellation = cancellation;
    }

    public static Diagnostic Exhausted(string name, TextSpan span, CheckedWorkLimitException error)
    {
        if (error.Resource == "result payload byte")
            return new("GV2024", $"Constant '{name}' exceeds the inline payload limit of {error.Limit} bytes.", span);
        string option = error.Resource switch
        {
            "slot" => "--const-slots",
            "iteration" => "--const-iterations",
            "data byte" => "--const-bytes",
            "output byte" => "--const-output",
            _ => throw new ArgumentException("Unknown build charge.", nameof(error))
        };
        return new("GV2080", $"Constant '{name}' exceeds the build budget. {error.Message} Set {option} to configure it.", span);
    }

    internal ConstantCost BeginUnit()
    {
        Meter.ResetDataPeak();
        return Cost;
    }

    internal ConstantCost Cost => new(Meter.Used, Meter.OutputUsed, Meter.DataPeak);

    // If more than one resource is scarce, only an actual evaluation can
    // report the same first refusal as a clean build. Do not debit a miss.
    public bool TryReuse(ConstantCost cost)
    {
        Cancellation.ThrowIfCancellationRequested();
        var used = Meter.Used;
        if (cost.Work.Slots > Meter.Limit.Slots - used.Slots ||
            cost.Work.Iterations > Meter.Limit.Iterations - used.Iterations ||
            cost.RequiredData > Meter.Limit.DataBytes - used.DataBytes ||
            cost.Output > Meter.OutputLimit - Meter.OutputUsed)
            return false;
        // Check peak reservations, then debit only outputs actually produced.
        Meter.EnsureDataSpace(cost.RequiredData);
        Meter.Charge(cost.Work);
        Meter.Publish(cost.Output);
        return true;
    }
}
