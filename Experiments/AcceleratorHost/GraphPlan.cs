// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Security.Cryptography;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using ByteRuntime = Monad.Runtime.Library;

namespace Monad.AcceleratorHost;

// The only admission path is the existing proof over the verified package.
// In particular a join is a checked host operation, never a device callback.
internal sealed class GraphPlan
{
    private delegate int Transform(byte[][] inputs, out byte[] output);
    private readonly Transform?[] cpu;
    internal ByteGraph Graph { get; }
    internal string ModelId { get; }

    internal GraphPlan(EntryPackage package)
    {
        Graph = new ByteGraph(package);
        ModelId = Convert.ToHexStringLower(SHA256.HashData(package.Write()));
        cpu = Graph.Nodes.Select(node => node.Transform == null ? null :
            Assembly.Load(node.Transform.EmitCpu()).GetType("Give.Generated.Arrays", true)!
                .GetMethod("Run")!.CreateDelegate<Transform>()).ToArray();
    }

    internal byte[] Cpu(int index, byte[][] values)
    {
        var sources = Graph.Nodes[index].Sources;
        var input = values[sources[0]];
        if (cpu[index] is not { } run) return ByteRuntime.ConcatBytes(input, values[sources[1]]);
        if (run([input], out var result) != 0 || result?.Length != input.Length)
            throw new InvalidDataException($"Invalid CPU completion at slot {Graph.InputCount + index}.");
        return result;
    }

    // Every proved pass traverses exactly its source extent. Count a shared
    // producer once, even for a repeated operand or a comparison. Reserve the
    // whole logical visit count before work starts. A retry gets no new quota.
    internal int[]? Extents(byte[][] inputs, long? maxIterations, out RejectedJoin? rejection)
    {
        rejection = null;
        if (maxIterations < 0) throw new ArgumentOutOfRangeException(nameof(maxIterations));
        if (inputs.Length != Graph.InputCount)
            throw new InvalidDataException($"Expected {Graph.InputCount} byte inputs.");
        var sizes = new int[Graph.InputCount + Graph.Nodes.Length];
        for (int i = 0; i < inputs.Length; i++)
        {
            if (inputs[i] == null || inputs[i].Length > ByteRuntime.MaxUnits)
                throw new InvalidDataException($"Expected at most {ByteRuntime.MaxUnits} bytes per input.");
            sizes[i] = inputs[i].Length;
        }
        long visits = 0;
        for (int i = 0; i < Graph.Nodes.Length; i++)
        {
            var node = Graph.Nodes[i];
            int size = sizes[node.Sources[0]];
            if (node.Transform is { } branch)
            {
                visits += (long)size * branch.Passes;
                if (maxIterations is long limit && visits > limit) throw new IterationLimitException(limit);
            }
            else
            {
                size += sizes[node.Sources[1]];
                if (size > ByteRuntime.MaxUnits)
                {
                    rejection = new(Graph.InputCount + i, size, ByteRuntime.MaxUnits);
                    return null;
                }
            }
            sizes[Graph.InputCount + i] = size;
        }
        return sizes;
    }
}
