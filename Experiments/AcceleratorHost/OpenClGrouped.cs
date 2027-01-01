// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.AcceleratorHost;

internal sealed partial class OpenClDevice
{
    private string? groupedSource;
    private nint[] grouped = [];

    // Implements the existing typed component delegate. The component
    // establishes demand, proof and budgets before it hands off a batch.
    internal int[] Group(GroupedRows proof, int[] columns, int rows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (proof.Input == null || proof.Result == null || rows < 0 || rows > proof.MaximumRows ||
            columns.Length != checked(proof.Reads.Length * rows))
            throw new InvalidDataException("Expected a complete typed grouped batch.");
        var saved = (int[])columns.Clone();
        proof.ValidateColumns(saved, rows, token);
        int cells = checked(proof.Groups * proof.Fields.Count);
        // Two final words count completed rows and flag invalid destinations.
        // Clear them together with the accumulator, including on queue reuse.
        var table = new int[cells + 2];
        lock (gate)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                OpenCore();
                if (rows > 0)
                {
                    var source = GroupKernel(proof);
                    if (source != groupedSource)
                    {
                        if ((BitConverter.ToUInt32(Info(device, Cl.LittleEndian)) != 0) != BitConverter.IsLittleEndian)
                            throw new DeviceUnavailableException(DeviceFailure.Unavailable, "Incompatible integer byte order.",
                                stage: DeviceStage.Discovery);
                        var replacement = Build(source, 1);
                        foreach (var kernel in grouped) Cl.clReleaseKernel(kernel);
                        grouped = replacement;
                        groupedSource = source;
                    }
                    var data = MemoryMarshal.AsBytes(saved.AsSpan());
                    var result = MemoryMarshal.AsBytes(table.AsSpan());
                    Reserve(0, Math.Max(sizeof(int), data.Length));
                    Reserve(1, result.Length);
                    token.ThrowIfCancellationRequested();
                    Upload(0, data);
                    Upload(1, result);
                    Dispatch(grouped, rows, token);
                    token.ThrowIfCancellationRequested();
                    Download(1, result);
                }
            }
            catch (DeviceUnavailableException error)
            {
                token.ThrowIfCancellationRequested();
                throw new GroupedDeviceUnavailableException(error.Message, error);
            }
            finally { Drain(); }
        }
        token.ThrowIfCancellationRequested();
        if (table[cells] != rows || table[cells + 1] != 0)
            throw new InvalidDataException("Incomplete or invalid grouped device result.");
        proof.ValidateResult(table.AsSpan(0, cells), rows);
        return table[..cells];
    }

    // Only total, independent terms from the signed row proof reach this
    // emitter. Each destination field combines with its own zero seed.
    private static string GroupKernel(GroupedRows proof)
    {
        static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
        static string Name(GroupedRows.Term term) => "v" + Number(term.Id);
        static string Operator(string op) => op switch
        {
            "Add" => "+", "Mul" => "*", "Div" => "/", "Mod" => "%",
            "BitAnd" => "&", "BitOr" => "|", "BitXor" => "^",
            _ => throw new InvalidDataException("Unknown grouped expression.")
        };
        var source = new StringBuilder("""
            __kernel void step0(__global const int *input, volatile __global int *table) {
                const int i = (int)get_global_id(0);
                const int n = (int)get_global_size(0);
            """).AppendLine();
        foreach (var term in proof.Expressions)
        {
            string expression = term.Op switch
            {
                "Const" => Number(term.Number),
                "Load" => $"input[n * {Number(proof.Reads.IndexOf(term.Number))} + i]",
                _ => $"{Name(term.Args[0])} {Operator(term.Op)} {Name(term.Args[1])}"
            };
            source.AppendLine($"    const int {Name(term)} = {expression};");
        }
        int cells = proof.Groups * proof.Fields.Count;
        source.AppendLine($"    const int key = {Name(proof.Key)};");
        source.AppendLine($"    if ((uint)key >= {Number(proof.Groups)}u) {{ atomic_or(table + {Number(cells + 1)}, 1); return; }}");
        source.AppendLine($"    const int baseIndex = key * {Number(proof.Fields.Count)};");
        for (int i = 0; i < proof.Fields.Count; i++)
        {
            var field = proof.Fields[i];
            string op = field.Operation switch
            {
                "sum" => "add", "min" => "min", "max" => "max",
                _ => throw new InvalidDataException("Unknown grouped operation.")
            };
            source.AppendLine($"    atomic_{op}(table + baseIndex + {Number(i)}, {Name(field.Value)});");
        }
        source.AppendLine($"    atomic_inc(table + {Number(cells)});");
        return source.AppendLine("}").ToString();
    }
}
