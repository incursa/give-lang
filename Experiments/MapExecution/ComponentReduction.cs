// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.Intrinsics;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Only an explicit device outage can select the CPU after
/// admission. Cancellation, invalid output and disagreement are terminal.</summary>
public sealed class GroupedDeviceUnavailableException(string message, Exception? inner = null)
    : NotSupportedException(message, inner);

/// <summary>Receives a detached column per read, in proof.Reads order.
/// Return a fresh table in key order, with fields in declaration order.</summary>
public delegate int[] GroupedDevice(GroupedRows proof, int[] columns, int rowCount, CancellationToken token);
public enum GroupedDeviceMode { Automatic, Required, Compare }

/// <summary>One completed invocation. Ranges use private tables. PeakWorkers
/// counts concurrent range lifetimes, not a measurement of elapsed time.</summary>
public readonly record struct ComponentRun(string Path, int Ranges, int PeakWorkers, int VectorBlocks)
{
    public GroupedRows? Reduction { get; init; }
    public string? Reason { get; init; }
    public string? Placement { get; init; }
}

internal sealed class ComponentReduction
{
    private enum Merge { Sum, Max, Min }
    private readonly record struct Block(Vector128<int> Sum, Vector128<int> Max, Vector128<int> Min);

    internal GroupedRows.Analysis Analysis { get; }
    private readonly ImmutableArray<GroupedRows.Instruction> instructions;
    private readonly int key;
    private readonly ImmutableArray<int> values;
    private readonly Merge[] merges;
    private readonly Block[] blocks;

    internal ComponentReduction(GroupedRows.Analysis proof)
    {
        Analysis = proof;
        instructions = proof.Program.Steps;
        key = proof.Program.Key;
        values = proof.Program.Values;
        merges = [.. proof.Fields.Select(f => Enum.Parse<Merge>(f.Operation, true))];
        blocks = new Block[Vector128.IsHardwareAccelerated ? values.Length / Vector128<int>.Count : 0];
        for (int i = 0; i < blocks.Length; i++)
        {
            int start = i * Vector128<int>.Count;
            int Lane(int j, Merge op) => merges[start + j] == op ? -1 : 0;
            Vector128<int> Mask(Merge op) => Vector128.Create(Lane(0, op), Lane(1, op), Lane(2, op), Lane(3, op));
            blocks[i] = new(Mask(Merge.Sum), Mask(Merge.Max), Mask(Merge.Min));
        }
    }

    // The proof visits the key expression first. Evaluate a bounded sample
    // of adjacent pairs on the detached input using the same instructions.
    // This describes contention only. Every row still needs the full proof.
    private GroupedPlacement.Pattern Pattern(ComponentType.Rows input, CancellationToken token)
    {
        if (input.Count < 256) return GroupedPlacement.Pattern.Small;
        Span<int> keys = stackalloc int[64];
        var registers = new int[key + 1];
        int adjacent = 0, distinct = 0;
        for (int j = 0; j < keys.Length; j++)
        {
            token.ThrowIfCancellationRequested();
            int index = (j / 2) * (input.Count - 2) / 31 + (j & 1);
            int value = Analysis.Program.KeyAt(input.Columns, index, registers);
            if (!keys[..j].Contains(value)) distinct++;
            if ((j & 1) != 0 && keys[j - 1] == value) adjacent++;
            keys[j] = value;
        }
        if (distinct == 1) return GroupedPlacement.Pattern.Single;
        if (adjacent >= 24) return GroupedPlacement.Pattern.Clustered;
        return distinct <= 8 ? GroupedPlacement.Pattern.Few : GroupedPlacement.Pattern.Spread;
    }

    // No callbacks, quota or fallible arithmetic reach this path. The
    // evaluator can load a shared term once even across different fields.
    private void Accumulate(int[][] inputs, int index, int[] table, int[] registers)
    {
        for (int i = 0; i < instructions.Length; i++)
        {
            var step = instructions[i];
            registers[i] = step.Operation == GroupedRows.Op.Load ? inputs[step.Number][index]
                : step.Evaluate(registers[step.Left], registers[step.Right]);
        }
        int offset = registers[key] * values.Length;
        int j = 0;
        foreach (var block in blocks)
        {
            var prior = Vector128.LoadUnsafe(ref table[offset + j]);
            var delta = Vector128.Create(registers[values[j]], registers[values[j + 1]],
                registers[values[j + 2]], registers[values[j + 3]]);
            // Add only the lanes whose sums the proof bounded. Min and
            // max lanes can contain values too large to add together.
            var merged = prior + (delta & block.Sum);
            if (block.Max != Vector128<int>.Zero)
                merged = Vector128.ConditionalSelect(block.Max, Vector128.Max(prior, delta), merged);
            if (block.Min != Vector128<int>.Zero)
                merged = Vector128.ConditionalSelect(block.Min, Vector128.Min(prior, delta), merged);
            merged.StoreUnsafe(ref table[offset + j]);
            j += Vector128<int>.Count;
        }
        for (; j < values.Length; j++) Combine(ref table[offset + j], registers[values[j]], merges[j]);
    }

    private static void Combine(ref int prior, int value, Merge op) =>
        prior = op switch
        {
            Merge.Sum => prior + value, Merge.Max => Math.Max(prior, value),
            Merge.Min => Math.Min(prior, value), _ => throw new InvalidOperationException()
        };

    internal ComponentRow Run(GroupedRows proof, ComponentType.Rows input, ComponentType output, int maxWorkers,
        CancellationToken token, GroupedDevice? device, GroupedDeviceMode mode, out ComponentRun report,
        GroupedPlacement? policy = null)
    {
        var shape = policy?.Enabled == true ? Pattern(input, token) : GroupedPlacement.Pattern.Small;
        var choice = policy?.Select(new(input.Count, shape)) ??
            (device == null ? GroupedPlacement.Choice.Cpu :
                mode == GroupedDeviceMode.Compare ? GroupedPlacement.Choice.Compare : GroupedPlacement.Choice.Device);
        int[]? reference = null, actual = null;
        long cpuTicks = 0, deviceTicks = 0;
        report = new("device", 0, 0, 0);
        if (choice == GroupedPlacement.Choice.Cpu || policy != null && choice == GroupedPlacement.Choice.Compare)
        {
            long start = policy?.Start() ?? 0;
            reference = Cpu(proof, input, maxWorkers, token, out report);
            cpuTicks = policy?.Elapsed(start) ?? 0;
        }
        if (choice != GroupedPlacement.Choice.Cpu)
        {
            token.ThrowIfCancellationRequested();
            long start = policy?.Start() ?? 0;
            try
            {
                actual = Dispatch(proof, input, device!, token);
                deviceTicks = policy?.Elapsed(start) ?? 0;
                if (choice == GroupedPlacement.Choice.Compare)
                {
                    reference ??= Cpu(proof, input, maxWorkers, token, out report);
                    Compare(reference, actual);
                    report = report with { Path = "compare" };
                }
            }
            catch (GroupedDeviceUnavailableException) when (mode == GroupedDeviceMode.Automatic)
            {
                policy?.Offline();
                token.ThrowIfCancellationRequested();
                // A comparison already has the complete private CPU table.
                reference ??= Cpu(proof, input, maxWorkers, token, out report);
                report = report with { Path = "cpu-fallback" };
            }
            catch (OperationCanceledException e) when (e.CancellationToken == token && token.IsCancellationRequested) { throw; }
            catch
            {
                // Never conceal a disagreement or an invalid execution by
                // quietly preferring a different processor on the next call.
                policy?.Retire();
                throw;
            }
        }
        token.ThrowIfCancellationRequested();
        report = report with
        {
            Placement = policy == null ? null : policy.Enabled ? shape.ToString() : "Offline",
            Reduction = proof
        };
        var product = output.BuildIntegers(proof.Groups, actual ?? reference!, token);
        policy?.Record(choice, cpuTicks, deviceTicks);
        return product;
    }

    private static void Compare(int[] expected, int[] actual)
    {
        if (!expected.AsSpan().SequenceEqual(actual))
            throw new InvalidDataException("Grouped CPU and device results disagree.");
    }

    private int[] Dispatch(GroupedRows proof, ComponentType.Rows input, GroupedDevice device, CancellationToken token)
    {
        var staging = new int[checked(proof.Reads.Length * input.Count)];
        int start = 0;
        foreach (int column in proof.Reads)
        {
            input.Columns[column].CopyIntegers(staging.AsSpan(start, input.Count), token);
            start += input.Count;
        }
        token.ThrowIfCancellationRequested();
        var result = device(proof, staging, input.Count, token) ??
            throw new InvalidDataException("Missing grouped device output.");
        token.ThrowIfCancellationRequested();
        if (result.Length != proof.Groups * values.Length)
            throw new InvalidDataException("Wrong grouped device output size.");
        var copy = (int[])result.Clone();
        proof.ValidateResult(copy, input.Count);
        return copy;
    }

    private int[] Cpu(GroupedRows proof, ComponentType.Rows input, int maxWorkers, CancellationToken token, out ComponentRun report)
    {
        if (input.Count > proof.MaximumRows) throw new InvalidDataException("Input exceeds the proved row bound.");
        int width = values.Length;
        var columns = new int[input.Columns.Length][];
        foreach (int i in proof.Reads) columns[i] = input.Columns[i].Integers(token);
        // A range needs its own private table. Pay for an additional one
        // only if it has at least a full table's worth of work.
        int parts = Math.Min(Math.Min(maxWorkers, Environment.ProcessorCount),
            Math.Max(1, input.Count / Math.Max(256, proof.Groups)));
        var tables = new int[parts][];
        int active = 0, peak = 0;
        void Range(int range)
        {
            int start = range * input.Count / parts;
            int end = (range + 1) * input.Count / parts;
            var table = new int[proof.Groups * width];
            var registers = new int[instructions.Length];
            int now = Interlocked.Increment(ref active);
            try
            {
                int prior;
                while ((prior = Volatile.Read(ref peak)) < now &&
                    Interlocked.CompareExchange(ref peak, now, prior) != prior) { }
                for (int i = start; i < end; i++)
                {
                    if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                    Accumulate(columns, i, table, registers);
                }
                tables[range] = table;
            }
            finally { Interlocked.Decrement(ref active); }
        }

        token.ThrowIfCancellationRequested();
        if (parts == 1) Range(0);
        else Parallel.For(0, parts, new ParallelOptions
        {
            CancellationToken = token, MaxDegreeOfParallelism = parts
        }, Range);

        var merged = tables[0];
        for (int part = 1; part < parts; part++)
        {
            token.ThrowIfCancellationRequested();
            var next = tables[part];
            for (int i = 0; i < merged.Length; i++) Combine(ref merged[i], next[i], merges[i % width]);
        }
        report = new("grouped", input.Count == 0 ? 0 : parts, input.Count == 0 ? 0 : peak,
            input.Count == 0 ? 0 : blocks.Length);
        token.ThrowIfCancellationRequested();
        return merged;
    }
}
