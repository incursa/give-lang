// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Runtime;

namespace Monad.MapExecution;

/// <summary>Reference execution from a document and a binding. No compiler or emitted code.</summary>
public static class PipelineRunner
{
    public static long[] Run(PipelinePlan plan, byte[] input, RecordSource source, RangeOptions options,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(source);
        using var records = source.Open(input, options, token, plan.Range.Reset, plan.Range.Cut,
            plan.Range.Minimum, plan.Decode.Name);
        var fold = new Fold(plan);
        while (fold.Demanded && records.Read(out int value)) fold.Accept(value);
        return fold.Output;
    }

    /// <summary>The host attests the reset and cut implement the exact Lines operations.
    /// Only a full reduction can be split into independent block reductions.</summary>
    public static long[] RunLines(PipelinePlan plan, Stream input, RecordSource source,
        int workers, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        if (workers is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(workers));
        if (plan.Range is not { Reset: "Lines.NextBlock", Cut: "Lines.NextLine", Minimum: 1 } ||
            plan.Decode.Name is not ("Numbers.Int32" or "Http.Status"))
            throw new InvalidDataException("Expected a supported LF record binding.");
        if (source.ByteOrigin < 0 || source.ByteOrigin > long.MaxValue - LineReduction.MaxBytes)
            throw new InvalidDataException("Invalid stream byte origin.");
        source.Validate(plan.Range.Reset, plan.Range.Cut, plan.Range.Minimum, plan.Decode.Name);
        token.ThrowIfCancellationRequested();

        // Every nonempty line slice consumes at least one byte.
        if (plan.CanCombinePartitions(LineReduction.MaxBytes))
            return LineReduction.RunAtOffsets(input, plan.Bins, (block, offset, ct) =>
                Run(plan, block, source with { ByteOrigin = source.ByteOrigin + offset }, new RangeOptions(1, 0), ct),
                workers, token: token);

        var fold = new Fold(plan);
        if (fold.Demanded)
            LineReduction.Visit(input, (bytes, offset) =>
            {
                int value;
                try { value = source.Decode(bytes); }
                catch (InvalidDataException error)
                {
                    throw new InvalidDataException($"At byte {source.ByteOrigin + offset}: {error.Message}", error);
                }
                token.ThrowIfCancellationRequested();
                fold.Accept(value);
                return fold.Demanded;
            }, token);
        return fold.Output;
    }

    private sealed class Fold(PipelinePlan plan)
    {
        internal readonly long[] Output = new long[plan.Bins];
        private int? remaining = plan.Take;
        internal bool Demanded => remaining != 0;

        internal void Accept(int value)
        {
            foreach (var stage in plan.Stages)
            {
                int result = MapRunner.Evaluate(stage.Body.Item, value, stage.Checked);
                if (stage.Kind == "map") value = result;
                else if (result == 0) return;
            }
            if (plan.Reduction == "sum") Output[0] = checked(Output[0] + value);
            else if ((uint)value < (uint)Output.Length) Output[value] = checked(Output[value] + 1);
            else throw new InvalidDataException("Histogram index out of range.");
            if (remaining.HasValue) remaining--;
        }
    }
}
