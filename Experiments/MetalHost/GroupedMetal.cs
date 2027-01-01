// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.MetalHost;

/// <summary>Optional Metal implementation for a proved grouped reduction.
/// The same proof drives typed components and byte-oriented Give programs.</summary>
public static class GroupedMetal
{
    [DllImport("libGiveMetal.dylib", EntryPoint = "give_grouped")]
    private static extern int Dispatch([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [In] int[] data, int inputBytes, int rows, int groups, [Out] int[] table, int cells,
        [Out] byte[]? output, int encodedBytes);

    internal static int[] Stage(GroupedRows proof, int[] columns, int rowCount, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(columns);
        token.ThrowIfCancellationRequested();
        if (rowCount < 0 || rowCount > proof.MaximumRows || checked(proof.Reads.Length * rowCount) != columns.Length)
            throw new InvalidDataException("Expected one complete column for each grouped input read.");
        // A direct call may supply its own arrays. Check the actual values
        // sent to the device even if another thread edits the original.
        var saved = (int[])columns.Clone();
        proof.ValidateColumns(saved, rowCount, token);
        return saved;
    }

    public static int[] Run(GroupedRows proof, int[] columns, int rowCount, CancellationToken token)
    {
        var saved = Stage(proof, columns, rowCount, token);
        var code = Emit(proof, false);
        var result = new int[proof.Groups * proof.Fields.Count];
        Invoke(() => Dispatch(code, saved, checked(saved.Length * sizeof(int)), rowCount, proof.Groups,
            result, result.Length, null, 0), token);
        proof.ValidateResult(result, rowCount);
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal static void Invoke(Func<int> start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS())
            throw new GroupedDeviceUnavailableException("Grouped Metal needs an Apple GPU on macOS.");
        int status;
        try { status = start(); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            token.ThrowIfCancellationRequested();
            throw new GroupedDeviceUnavailableException("Grouped Metal bridge unavailable.", error);
        }
        // The native command has drained before the buffers are released,
        // including on cancellation or a failed device.
        token.ThrowIfCancellationRequested();
        if (status == 1) throw new GroupedDeviceUnavailableException("Grouped Metal device unavailable.");
        if (status != 0) throw new InvalidDataException($"Grouped Metal command failed validation (status {status}).");
    }

    internal static string Emit(GroupedRows proof, bool bytes)
    {
        if (bytes && proof.Input != null) throw new InvalidDataException("Expected a byte program.");
        var code = new StringBuilder("""
            #include <metal_stdlib>
            using namespace metal;
            kernel void give_collect(
            """);
        string scalar = bytes ? "uint" : "int";
        code.AppendLine(bytes ? "device const uchar* input [[buffer(0)]]," : "device const int* input [[buffer(0)]],");
        code.AppendLine($"    device atomic_{scalar}* table [[buffer(1)]],");
        code.AppendLine("""
                device atomic_uint* status [[buffer(2)]],
                constant uint& count [[buffer(3)]],
                uint i [[thread_position_in_grid]]) {
                if (i == 0) atomic_store_explicit(status + 2, 1u, memory_order_relaxed);
                if (i < count) {
            """);
        var names = new Dictionary<GroupedRows.Term, string>();
        string Value(GroupedRows.Term expression)
        {
            if (names.TryGetValue(expression, out string? cached)) return cached;
            string Number(int n) => n.ToString(CultureInfo.InvariantCulture) + (bytes ? "u" : "");
            string binary = expression.Op switch
            {
                "Add" => "+", "Mul" => "*", "Div" => "/", "Mod" => "%",
                "BitAnd" => "&", "BitOr" => "|", "BitXor" => "^", _ => ""
            };
            string rhs = expression.Op switch
            {
                "Const" => Number(expression.Number),
                "Load" when bytes => $"uint(input[i * {Number(proof.Stride)} + {Number(expression.Number)}])",
                "Load" => $"input[count * {Number(proof.Reads.IndexOf(expression.Number))} + i]",
                "Result" when bytes => $"table[i * {Number(proof.Fields.Count)} + {Number(expression.Number)}]",
                _ when binary.Length > 0 => $"{Value(expression.Args[0])} {binary} {Value(expression.Args[1])}",
                _ => throw new InvalidDataException("Unknown grouped operation.")
            };
            string variable = "v" + names.Count.ToString(CultureInfo.InvariantCulture);
            code.AppendLine($"        const {scalar} {variable} = {rhs};");
            names.Add(expression, variable);
            return variable;
        }

        string index = Value(proof.Key);
        string key = bytes ? index : $"uint({index})";
        var deltas = proof.Fields.Select(field => Value(field.Value)).ToArray();
        code.AppendLine(FormattableString.Invariant($"        if ({key} < {proof.Groups}u) {{"));
        // Combine updates to the first active lane's key before contending
        // on the global table. Other keys still use one atomic per field.
        // The typed proof bounds every partial sum, even when a SIMD
        // group sees only refunds. Keep zero in the min/max reduction:
        // it is the initial value of every row. Byte minima stay zero.
        string zero = bytes ? "0u" : "0";
        code.AppendLine($"            const bool sharedKey = {key} == simd_broadcast_first({key});");
        for (int i = 0; i < proof.Fields.Count; i++)
        {
            string? reduce = proof.Fields[i].Operation switch
            {
                "sum" => "simd_sum", "max" => "simd_max", "min" => bytes ? null : "simd_min",
                _ => throw new InvalidDataException("Unknown grouped merge.")
            };
            if (reduce != null)
                code.AppendLine($"            const {scalar} part{i} = {reduce}(sharedKey ? {deltas[i]} : {zero});");
        }
        code.AppendLine("            if (!sharedKey || simd_is_first()) {");
        for (int i = 0; i < proof.Fields.Count; i++)
        {
            string op = proof.Fields[i].Operation;
            if (bytes && op == "min") continue;
            if (op == "sum") op = "add";
            code.AppendLine(FormattableString.Invariant(
                $"                atomic_fetch_{op}_explicit(table + {key} * {proof.Fields.Count}u + {i}u, sharedKey ? part{i} : {deltas[i]}, memory_order_relaxed);"));
        }
        code.AppendLine("            }");
        code.AppendLine("""
                    } else atomic_store_explicit(status + 1, 1u, memory_order_relaxed);
                }
                uint done = simd_sum(i < count ? 1u : 0u);
                if (simd_is_first()) atomic_fetch_add_explicit(status, done, memory_order_relaxed);
            }
            """);
        if (bytes)
        {
            names.Clear();
            code.AppendLine("""
                kernel void give_encode(device const uint* table [[buffer(0)]],
                    device uchar* output [[buffer(1)]], device atomic_uint* status [[buffer(2)]],
                    uint i [[thread_position_in_grid]]) {
                """);
            code.AppendLine(FormattableString.Invariant($"    if (i >= {proof.Groups}u) return;"));
            for (int i = 0; i < proof.Output.Count; i++)
            {
                string cell = Value(proof.Output[i]);
                code.AppendLine(FormattableString.Invariant($"    output[i * {proof.Output.Count}u + {i}u] = uchar({cell});"));
            }
            code.AppendLine("    atomic_fetch_add_explicit(status + 3, 1u, memory_order_relaxed);");
            code.AppendLine("}");
        }
        return code.ToString();
    }
}
