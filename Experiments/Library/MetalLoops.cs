// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using LoopValue = Monad.Library.ArrayLoops.Node;
using Expr = Monad.Library.ByteTransform.Expr;

namespace Monad.Library;

/// <summary>Prove a split on the expanded package, before device selection.
/// The input is a single immutable byte buffer. All stages use the same
/// argument layout. A dispatch boundary joins the prior stage.</summary>
public sealed record MetalLoops(string Source, string Decision, bool ByteOutput)
{
    public int NeighborhoodPasses { get; private init; }

    public static MetalLoops Emit(EntryPackage package)
    {
        if (ByteTransform.Candidate(package)) return Transform(new ByteTransform(package));
        var loops = new ArrayLoops(package);
        var last = ArrayVectorization.IndependentReduction(loops);
        if (last == null)
        {
            var reason = loops.Columns.FirstOrDefault(c => c.Materialize != null)?.Materialize;
            throw new NotSupportedException("Cannot split this reduction on Metal: " +
                (reason ?? "requires a single independent byte stream and a total sum") + ".");
        }
        return Reduce(loops.Result.Args[1].Number, last.Stages());
    }

    private const string Header = """
        #include <metal_stdlib>
        using namespace metal;
        #define PARAMETERS device const uchar* input [[buffer(0)]], device uint* scratch [[buffer(1)]], device uchar* output [[buffer(2)]], device uint* control [[buffer(3)]], constant uint2& shape [[buffer(4)]], uint lane [[thread_index_in_threadgroup]], uint group [[threadgroup_position_in_grid]]
        """;

    private static string Operator(string op) => op switch
    {
        "Add" => "+", "Sub" => "-", "Mul" => "*", "Div" => "/",
        "BitAnd" => "&", "BitOr" => "|", "BitXor" => "^",
        "Less" => "<", "Greater" => ">", "AtMost" => "<=", "AtLeast" => ">=",
        "Same" => "==", "Different" => "!=",
        _ => throw new InvalidDataException($"Unknown loop expression {op}.")
    };

    private static MetalLoops Reduce(int seed, LoopValue[] stages)
    {
        int capacity = stages[0].Capacity;
        if (stages[^1].Mask * (ulong)capacity > uint.MaxValue)
            throw new NotSupportedException("Cannot bound regrouped Metal partial sums.");
        string Value(LoopValue n) => n.Op switch
        {
            "Const" => $"{n.Number}u", "Item" or "Byte" => "item",
            _ => $"({Value(n.Args[0])} {Operator(n.Op)} {Value(n.Args[1])})"
        };
        var code = new StringBuilder().AppendLine(Header).AppendLine("""
            kernel void give_partition(PARAMETERS) {
                uint kept = 0, sum = 0;
                for (uint i = group * 256u + lane; i < shape.x; i += 256u * shape.y) {
                    uint item = input[i];
            """);
        foreach (var stage in stages)
        {
            if (stage.Filter != null) code.AppendLine($"        if (!{Value(stage.Filter)}) continue;");
            // Only the first append can exceed capacity. Subsequent filters
            // may drop that element but can't undo a failed earlier append.
            if (stage == stages[0]) code.AppendLine("        ++kept;");
            code.AppendLine($"        item = {Value(stage.Args[2])};");
        }
        code.AppendLine("""
                    sum += item;
                }
                threadgroup uint2 partial[256];
                partial[lane] = uint2(kept, sum);
                for (uint d = 128; d > 0; d >>= 1) {
                    threadgroup_barrier(mem_flags::mem_threadgroup);
                    if (lane < d) partial[lane] += partial[lane + d];
                }
                if (lane == 0) {
                    scratch[2*group] = partial[0].x;
                    scratch[2*group+1] = partial[0].y;
                }
            }
            kernel void give_join(PARAMETERS) {
                uint2 total = 0;
                for (uint g = lane; g < shape.y; g += 256)
                    total += uint2(scratch[2*g], scratch[2*g+1]);
                threadgroup uint2 partial[256];
                partial[lane] = total;
                for (uint d = 128; d > 0; d >>= 1) {
                    threadgroup_barrier(mem_flags::mem_threadgroup);
                    if (lane < d) partial[lane] += partial[lane + d];
                }
                if (lane == 0) {
            """);
        // Over-capacity sums can wrap in unsigned arithmetic. Discard those
        // lanes at the join before exposing a value. Add the seed only once.
        code.AppendLine($"        bool bad = partial[0].x > {capacity}u;");
        code.AppendLine("        control[0] = bad ? 5u : 0u;");
        code.AppendLine($"        control[1] = bad ? 0u : partial[0].y + {unchecked((uint)seed)}u;");
        code.AppendLine("    }\n}");
        string action = stages[0].Direct ? "split one direct sum" : $"split {stages.Length} map/filter loop(s) and one sum";
        return new(code.ToString(), action + ", " +
            $"single consumer, no ordered edges, bounded terms <= {stages[^1].Mask}, seed {seed} once", false);
    }

    internal static MetalLoops Transform(ByteTransform plan)
    {
        if (plan.Passes.Count != 0) return Neighborhood(plan.Passes);
        if (plan.Regroup != null || plan.IndexedLookup)
            throw new NotSupportedException("Indexed reductions require the CPU table builder.");
        var code = new StringBuilder().AppendLine(Header);
        // All scan intermediates are proven int32 by ByteTransform. Results
        // of either carried variable must read the previous pair.
        string Scan(Expr e) => e.Op switch
        {
            "Const" => $"int({e.Value}L)", "Length" => "int(shape.x)", "Index" => "i",
            "Frequency" => "int(bins[i])", "A" => "a", "B" => "b", "Saved" => $"saved[{e.Value}]",
            "Select" => $"({Scan(e.Args[0])} ? {Scan(e.Args[1])} : {Scan(e.Args[2])})",
            _ => $"({Scan(e.Args[0])} {Operator(e.Op)} {Scan(e.Args[1])})"
        };
        code.AppendLine("""
            kernel void give_partition(PARAMETERS) {
                threadgroup atomic_uint localBins[256];
                atomic_store_explicit(&localBins[lane], 0u, memory_order_relaxed);
                threadgroup_barrier(mem_flags::mem_threadgroup);
                for (uint i = group * 256u + lane; i < shape.x; i += shape.y * 256u)
                    atomic_fetch_add_explicit(&localBins[input[i]], 1u, memory_order_relaxed);
                threadgroup_barrier(mem_flags::mem_threadgroup);
                scratch[group * 256u + lane] = atomic_load_explicit(&localBins[lane], memory_order_relaxed);
            }
            inline int map_key(int key, int frequency, int length, threadgroup const int* saved) {
            """);
        int temp = 0;
        string Map(Expr e)
        {
            switch (e.Op)
            {
                case "Pixel": return "key";
                case "Length": return "length";
                case "Popularity": return "frequency";
                case "Const": return $"int({e.Value}L)";
                case "Saved": return $"saved[{e.Value}]";
            }
            var left = Map(e.Args[0]);
            string v = $"v{temp++}";
            if (e.Op == "Select")
            {
                code.AppendLine($"int {v}; if ({left}) {{");
                var yes = Map(e.Args[1]);
                code.AppendLine($"{v} = {yes};");
                code.AppendLine("} else {");
                var no = Map(e.Args[2]);
                code.AppendLine($"{v} = {no};");
                code.AppendLine("}");
                return v;
            }
            var right = Map(e.Args[1]);
            if (e.Op == "Div")
            {
                code.AppendLine($"if ({right} == 0) return -2;");
                code.AppendLine($"if ({left} == int(-2147483648L) && {right} == -1) return -1;");
            }
            if (e.Op is "Add" or "Sub" or "Mul")
            {
                code.AppendLine($"long wide{v} = long({left}) {Operator(e.Op)} long({right});");
                code.AppendLine($"if (wide{v} < -2147483648L || wide{v} > 2147483647L) return -1;");
                code.AppendLine($"int {v} = int(wide{v});");
            }
            else code.AppendLine($"int {v} = {left} {Operator(e.Op)} {right};");
            return v;
        }
        string result = Map(plan.Map);
        code.AppendLine($"return uint({result}) <= 255u ? {result} : -1;");
        code.AppendLine("""
            }
            kernel void give_join(PARAMETERS) {
                threadgroup uint bins[256];
                threadgroup int saved[16];
                uint count = 0;
                for (uint g = 0; g < shape.y; ++g) count += scratch[256u*g + lane];
                bins[lane] = count;
                threadgroup_barrier(mem_flags::mem_threadgroup | mem_flags::mem_device);
                if (lane == 0) {
            """);
        int slot = 0;
        foreach (var scan in plan.Scans)
        {
            var x = scan.Args;
            code.AppendLine($"{{ int a = {Scan(x[0])}, b = {Scan(x[1])};");
            code.AppendLine("for (int i = 0; i < 256; ++i) {");
            code.AppendLine($"int na = {Scan(x[2])}; int nb = {Scan(x[3])}; a = na; b = nb; }}");
            code.AppendLine($"saved[{slot++}] = a; saved[{slot++}] = b; }}");
        }
        code.AppendLine("""
                }
                threadgroup_barrier(mem_flags::mem_threadgroup);
                int value = count ? map_key(int(lane), int(count), int(shape.x), saved) : 0;
                scratch[lane] = as_type<uint>(value);
            }
            kernel void give_map(PARAMETERS) {
                for (uint i = group * 256u + lane; i < shape.x; i += shape.y * 256u) {
                    int value = as_type<int>(scratch[input[i]]);
                    if (value < 0) {
                        // Earlier positions outrank all later failures regardless of code.
                        uint rank = ((shape.x - i) << 2) | uint(-value);
                        atomic_fetch_max_explicit((device atomic_uint*)control, rank, memory_order_relaxed);
                    } else output[i] = uchar(value);
                }
            }
            """);
        return new(code.ToString(), $"split histogram, merge 256 bins, keep {plan.Scans.Count} dependent scan(s) serial, " +
            "split pointwise output, earliest failure by input position", true);
    }

    private static MetalLoops Neighborhood(List<Stencil> passes)
    {
        var code = new StringBuilder().AppendLine(Header);
        string Pixel(Expr e) => e.Op switch
        {
            "Tap" => $"int(input[i + ({e.Value})])",
            "Const" => $"({e.Value})",
            "Abs" => $"int(abs({Pixel(e.Args[0])}))",
            "Min" => $"min({Pixel(e.Args[0])}, {Pixel(e.Args[1])})",
            _ => $"({Pixel(e.Args[0])} {Operator(e.Op)} {Pixel(e.Args[1])})"
        };
        for (int pass = 0; pass < passes.Count; ++pass)
        {
            var p = passes[pass];
            code.AppendLine($"kernel void give_step{pass}(PARAMETERS) {{");
            code.AppendLine("    for (int i = int(group*256u + lane); i < int(shape.x); i += int(shape.y*256u)) {");
            var border = $"i < {p.Prefix} || i >= int(shape.x) - {p.Suffix}";
            if (p.Width != 0) border += $" || i % {p.Width} == 0 || i % {p.Width} == {p.Width-1}";
            code.AppendLine($"        if ({border}) output[i] = 0;");
            code.AppendLine($"        else output[i] = uchar({Pixel(p.Expression)});");
            code.AppendLine("    }").AppendLine("}");
        }
        var details = string.Join(", ",passes.Select(p => $"{p.Offsets.Length} samples, offsets [{p.Offsets[0]}, {p.Offsets[^1]}]"));
        return new(code.ToString(), $"split {passes.Count} ordered neighborhood pass(es) ({details}), " +
            $"{Math.Min(2,passes.Count-1)} private intermediate buffer(s), one final readback", true) { NeighborhoodPasses = passes.Count };
    }
}
