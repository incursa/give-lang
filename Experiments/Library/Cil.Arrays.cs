// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using Monad.Computation;
using LoopValue = Monad.Library.ArrayLoops.Node;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>Compile a pure byte-input map and reduction to a standalone
    /// Run(byte[][] inputs, out int result) or a byte transform returning out byte[]. Keep inputs stable until return.</summary>
    public static byte[] EmitArrays(EntryPackage package) => EmitArrays(package, null);

    /// <summary>Select candidate implementations from a compiler-side CPU
    /// catalog. Passing null selects the catalog beside the application.</summary>
    public static byte[] EmitArrays(EntryPackage package, string? catalogFile)
    {
        if (ByteTransform.Candidate(package))
        {
            if (catalogFile != null) throw new InvalidDataException("Byte transforms have no CPU catalog override.");
            if (GroupedRows.Candidate(package)) return EmitGroups(new GroupedRows(package));
            return EmitByteTransform(new ByteTransform(package));
        }
        var loops = new ArrayLoops(package);
        return EmitArrays(loops, Decisions(loops, CpuCatalog.Read(catalogFile).Value));
    }

    private static Dictionary<LoopValue, ArrayVectorization.Decision> Decisions(ArrayLoops loops, CpuCatalog catalog) =>
        loops.Columns.ToDictionary(c => c, c => ArrayVectorization.Plan(c, catalog));

    internal static void BuildArrays(string file, string output, string? catalogFile)
    {
        using var input = File.OpenRead(file);
        if (input.Length > EntryPackage.MaxBytes) throw new InvalidDataException("Oversize entry package.");
        byte[] bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        var package = EntryPackage.Read(bytes);
        if (ByteTransform.Candidate(package))
        {
            if (catalogFile != null) throw new InvalidDataException("Byte transforms have no CPU catalog override.");
            if (GroupedRows.Candidate(package)) PublishGroups(package,bytes,output);
            else PublishByteTransform(package,bytes,output);
            return;
        }
        var loops = new ArrayLoops(package);
        var (catalog, hash) = CpuCatalog.Read(catalogFile);
        var plans = Decisions(loops, catalog);
        var split = ArrayVectorization.Partition(loops, plans);
        var image = EmitArrays(loops, plans);
        var report = JsonSerializer.SerializeToNode(new
        {
            schema = "give.array-cil.v1", assembly = "GiveArrays", type = "Give.Generated.Arrays", method = "Run",
            entry = package.Exports[0], inputs = loops.Arity, input = "byte[][]", output = "int",
            cpuCatalogSha256 = hash,
            columns = loops.Columns.Select(c => new { width = c.Number, consumers = c.Readers,
                fused = c.Materialize == null, reason = c.Materialize,
                scalarReason = plans[c].ScalarReason,
                vectorPaths = plans[c].Strategies.Select(s => new
                {
                    architecture = s.Target.Architecture, features = s.Target.Features, vectorBytes = 16,
                    minimumBytes = s.Target.MinimumBytes, itemsPerBlock = s.ItemsPerBlock, reduction = s.Reduction
                }) }),
            planSha256 = ReplayFiles.Hash(bytes), assemblySha256 = ReplayFiles.Hash(image)
        })!;
        if (split != null)
            report["scheduling"] = JsonSerializer.SerializeToNode(new
            {
                kind = "vector-ranges", maximumWorkers = ArrayEmitter.MaxWorkers,
                sizeBands = ArrayEmitter.Bands, alignment = 16,
                singleWarmups = ArrayEmitter.Warm, parallelWarmups = ArrayEmitter.Prime, trialsPerDegree = ArrayEmitter.Trials,
                idleMillis = ArrayEmitter.IdleMillis, deferredCalls = ArrayEmitter.Defer,
                hintWarmups = ArrayEmitter.HintPrime, minimumSerialMicros = ArrayEmitter.MinimumMicros, marginPercent = ArrayEmitter.Margin,
                checkedCapacity = split.Capacity, method = "RunScheduled"
            });
        var api = JsonSerializer.SerializeToUtf8Bytes(report);
        Program.Publish(output, "GiveArrays", image, null, api, null);
        Console.WriteLine($"Built GiveArrays.dll. Fused {loops.Columns.Count(c => c.Materialize == null)} of {loops.Columns.Count} columns.");
    }

    private static byte[] EmitArrays(ArrayLoops loops, Dictionary<LoopValue, ArrayVectorization.Decision> plans)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("GiveArrays")
            { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var split = ArrayVectorization.Partition(loops, plans);
        var api = assembly.DefineDynamicModule("GiveArrays.dll").DefineType("Give.Generated.Arrays",
            TypeAttributes.Public | (split == null ? TypeAttributes.Abstract : 0) | TypeAttributes.Sealed, Contract(typeof(object)));
        var run = api.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static, typeof(int),
            [typeof(byte[][]), typeof(int).MakeByRefType()]);
        run.DefineParameter(1, ParameterAttributes.In, "inputs");
        run.DefineParameter(2, ParameterAttributes.Out, "result");
        if (split is { } column)
            ArrayEmitter.BuildSchedule(api, run, loops.Result, column, plans);
        else
        {
            var body = plans.Values.Any(p => p.Strategies.Length != 0)
                ? KernelBody(run) : run.GetILGenerator();
            new ArrayEmitter(body, plans).Build(loops);
        }
        api.CreateType();
        return Serialize(assembly);
    }

    private sealed partial class ArrayEmitter(ILGenerator il, Dictionary<LoopValue, ArrayVectorization.Decision> plans)
    {
        private readonly Dictionary<LoopValue, LocalBuilder> values = [];
        private readonly Dictionary<LoopValue, LocalBuilder> storage = [];
        private readonly Dictionary<int, Label> failures = [];
        private readonly LocalBuilder index = il.DeclareLocal(typeof(int));
        private readonly LocalBuilder item = il.DeclareLocal(typeof(int));

        private void Get(LocalBuilder v) => il.Emit(OpCodes.Ldloc, v);
        private void Set(LocalBuilder v) => il.Emit(OpCodes.Stloc, v);
        private void Number(int n) => il.Emit(OpCodes.Ldc_I4, n);
        private void Fail(OpCode branch, int status)
        {
            if (!failures.TryGetValue(status, out var label)) failures[status] = label = il.DefineLabel();
            il.Emit(branch, label);
        }

        private void Input(int i)
        {
            Get(buffers[i]);
        }
        private void Length(LoopValue input)
        {
            Input(input.Number); il.Emit(OpCodes.Ldlen); il.Emit(OpCodes.Conv_I4);
        }

        internal void Build(ArrayLoops loops)
        {
            il.Emit(OpCodes.Ldarg_0); Fail(OpCodes.Brfalse, 5);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldlen); il.Emit(OpCodes.Conv_I4);
            Number(loops.Arity); Fail(OpCodes.Bne_Un, 5);
            // Take each reference once so the vector loads always use the
            // same array object whose length was checked.
            for (int i = 0; i < loops.Arity; i++)
            {
                buffers.Add(il.DeclareLocal(typeof(byte[])));
                il.Emit(OpCodes.Ldarg_0); Number(i); il.Emit(OpCodes.Ldelem_Ref); Set(buffers[i]);
                Input(i); Fail(OpCodes.Brfalse, 5);
                Input(i); il.Emit(OpCodes.Ldlen); il.Emit(OpCodes.Conv_I4);
                Number(Monad.Runtime.Library.MaxUnits); Fail(OpCodes.Bgt, 5);
            }
            var result = Demand(loops.Result);
            il.Emit(OpCodes.Ldarg_1); Get(result); il.Emit(OpCodes.Stind_I4);
            Number(0); il.Emit(OpCodes.Ret);
            foreach (var (status, label) in failures)
            {
                il.MarkLabel(label);
                il.Emit(OpCodes.Ldarg_1); Number(0); il.Emit(OpCodes.Stind_I4);
                Number(status); il.Emit(OpCodes.Ret);
            }
        }

        // The map's scalar cell stores its length. Materialized maps also
        // have a private buffer. All branches that fail exit the invocation.
        private LocalBuilder Demand(LoopValue n)
        {
            if (values.TryGetValue(n, out var value)) return value;
            var x = n.Args;
            value = il.DeclareLocal(typeof(int));
            switch (n.Op)
            {
                case "Then":
                    foreach (var dep in x) value = Demand(dep);
                    break;
                case "Input": case "Empty": break;
                case "Pair":
                    Length(x[0]); Length(x[1]); Fail(OpCodes.Bne_Un, 4);
                    Length(x[0]); Number(7); il.Emit(OpCodes.And); Fail(OpCodes.Brtrue, 4);
                    break;
                case "Const": Number(n.Number); Set(value); break;
                case "Length": Length(x[0]); Set(value); break;
                case "Words": Get(Demand(x[0])); Number(3); il.Emit(OpCodes.Shr_Un); Set(value); break;
                case "Add":
                    var left = Demand(x[0]); var right = Demand(x[1]);
                    Add(left, right, value, true);
                    break;
                case "Map" when n.Pipeline:
                    if (n.Materialize == null) throw new InvalidDataException("GV3010: unexpected pipeline reader.");
                    Stream(n, value, null);
                    break;
                case "Map":
                    value = Demand(x[0]); Demand(x[1]);
                    Get(value); Number(ColumnOperation.Capacity(n.Number == 8 ? "ulong" : "int"));
                    Fail(OpCodes.Bgt, 5);
                    if (n.Materialize != null)
                    {
                        var type = n.Number == 8 ? typeof(ulong) : typeof(int);
                        var buffer = storage[n] = il.DeclareLocal(type.MakeArrayType());
                        Get(value); il.Emit(OpCodes.Newarr, type); Set(buffer);
                        Loop(value, () =>
                        {
                            Get(buffer); Get(index); Element(x[2]);
                            il.Emit(n.Number == 8 ? OpCodes.Stelem_I8 : OpCodes.Stelem_I4);
                        });
                    }
                    break;
                case "Size": value = Demand(x[0]); break;
                case "Sum":
                    var column = x[0].Value.Args[0].Value;
                    if (column.Pipeline && column.Materialize == null)
                    {
                        Stream(column, value, n);
                        break;
                    }
                    var count = Demand(x[0]); var seed = Demand(x[1]);
                    Get(seed); Set(value);
                    Number(0); Set(index);
                    VectorPrefix(column, x[2], count, value);
                    Loop(count, () =>
                    {
                        if (storage.TryGetValue(column, out var buf))
                        {
                            Get(buf); Get(index);
                            il.Emit(column.Number == 8 ? OpCodes.Ldelem_I8 : OpCodes.Ldelem_I4);
                        }
                        else Element(column.Args[2]);

                        if (x[2].Op == "Bits")
                        {
                            if (x[2].Mask != ulong.MaxValue)
                            {
                                il.Emit(OpCodes.Ldc_I8, unchecked((long)x[2].Mask)); il.Emit(OpCodes.And);
                            }
                            il.Emit(OpCodes.Call, typeof(System.Numerics.BitOperations).GetMethod("PopCount", [typeof(ulong)])!);
                        }
                        Set(item);
                        if (x[2].Op == "Div")
                        {
                            Get(item); Fail(OpCodes.Brfalse, 2);
                            Number(x[2].Args[0].Number); Get(item); il.Emit(OpCodes.Div); Set(item);
                        }
                        Add(value, item, value, n.CheckSum);
                    }, resume: true);
                    break;
                default: throw new InvalidDataException($"GV3010: unexpected array operation {n.Op}.");
            }
            return values[n] = value;
        }

        // Stream a chain of single-use int columns into a sum or into the
        // next mandatory buffer. Index refers to the segment's source only.
        private void Stream(LoopValue last, LocalBuilder result, LoopValue? sum)
        {
            var stages = last.Stages();
            var first = stages[0];
            var count = Demand(first.Args[0]);
            Demand(first.Args[1]);
            int capacity = first.Capacity;
            LocalBuilder? accepted = null;
            if (!first.Direct && first.Parent == null && first.Filter != null)
            {
                // A sparse filter can accept input larger than an int column.
                // Count its successes even if a later filter drops every item.
                accepted = il.DeclareLocal(typeof(int));
                Number(0); Set(accepted);
            }
            else
            {
                Get(count); Number(capacity); Fail(OpCodes.Bgt, 5);
            }
            Number(0); Set(index);
            if (sum == null)
            {
                var buffer = storage[last] = il.DeclareLocal(typeof(int[]));
                Get(count); Number(capacity); Call(typeof(Math), nameof(Math.Min), typeof(int), typeof(int));
                il.Emit(OpCodes.Newarr, typeof(int)); Set(buffer);
                Number(0); Set(result);
            }
            else
            {
                Get(Demand(sum.Args[1])); Set(result);
                // A vector mask drops rejected lanes without compacting them.
                // Only do this when even a full first column would fit.
                var scalar = il.DefineLabel();
                if (accepted != null) { Get(count); Number(capacity); il.Emit(OpCodes.Bgt, scalar); }
                VectorPrefix(last, sum.Args[2], count, result);
                il.MarkLabel(scalar);
            }
            StreamTail(stages, count, result, accepted, sum != null, true);
        }

        private void StreamTail(LoopValue[] stages, LocalBuilder count, LocalBuilder result,
            LocalBuilder? accepted, bool reduce, bool checkCapacity)
        {
            var first = stages[0];
            Loop(count, () =>
            {
                var skip = il.DefineLabel();
                if (first.Parent != null)
                {
                    Get(storage[first.Parent]); Get(index); il.Emit(OpCodes.Ldelem_I4); Set(item);
                }
                foreach (var stage in stages)
                {
                    if (stage.Filter is { } test)
                    {
                        Element(test.Args[0]); Element(test.Args[1]);
                        il.Emit(test.Op switch
                        {
                            "Less" => OpCodes.Bge, "AtMost" => OpCodes.Bgt,
                            "Greater" => OpCodes.Ble, "AtLeast" => OpCodes.Blt,
                            "Same" => OpCodes.Bne_Un, "Different" => OpCodes.Beq,
                            _ => throw new InvalidDataException("GV3010: unknown filter.")
                        }, skip);
                    }
                    if (stage == first && accepted != null)
                    {
                        if (checkCapacity)
                        {
                            Get(accepted); Number(ColumnOperation.Capacity("int")); Fail(OpCodes.Bge, 5);
                        }
                        Get(accepted); Number(1); il.Emit(OpCodes.Add); Set(accepted);
                    }
                    Element(stage.Args[2]); Set(item);
                }
                if (reduce) Add(result, item, result, false);
                else
                {
                    Get(storage[stages[^1]]); Get(result); Get(item); il.Emit(OpCodes.Stelem_I4);
                    Get(result); Number(1); il.Emit(OpCodes.Add); Set(result);
                }
                il.MarkLabel(skip);
            }, resume: true);
        }

        private void Add(LocalBuilder a, LocalBuilder b, LocalBuilder result, bool check)
        {
            Get(a);
            if (check) il.Emit(OpCodes.Conv_I8);
            Get(b);
            if (check) il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Add);
            if (check)
            {
                // The operands are int. Check the exact sum before narrowing.
                var wide = il.DeclareLocal(typeof(long));
                Set(wide); Get(wide); Get(wide); il.Emit(OpCodes.Conv_I4); il.Emit(OpCodes.Conv_I8);
                Fail(OpCodes.Bne_Un, 1); Get(wide); il.Emit(OpCodes.Conv_I4);
            }
            Set(result);
        }

        private void Loop(LocalBuilder count, Action body, bool resume = false)
        {
            var begin = il.DefineLabel(); var test = il.DefineLabel();
            if (!resume) { Number(0); Set(index); }
            il.Emit(OpCodes.Br, test);
            il.MarkLabel(begin); body();
            Get(index); Number(1); il.Emit(OpCodes.Add); Set(index);
            il.MarkLabel(test); Get(index); Get(count); il.Emit(OpCodes.Blt, begin);
        }

        private void Element(LoopValue n)
        {
            switch (n.Op)
            {
                case "Const": Number(n.Number); break;
                case "Item": Get(item); break;
                case "Byte": Input(n.Args[0].Number); Get(index); il.Emit(OpCodes.Ldelem_U1); break;
                case "Little": case "Big":
                    Input(n.Args[0].Number); Get(index); Number(3); il.Emit(OpCodes.Shl); Number(8);
                    il.Emit(OpCodes.Newobj, typeof(ReadOnlySpan<byte>).GetConstructor([typeof(byte[]), typeof(int), typeof(int)])!);
                    il.Emit(OpCodes.Call, typeof(BinaryPrimitives).GetMethod(n.Op == "Little" ?
                        nameof(BinaryPrimitives.ReadUInt64LittleEndian) : nameof(BinaryPrimitives.ReadUInt64BigEndian),
                        [typeof(ReadOnlySpan<byte>)])!);
                    break;
                default:
                    Element(n.Args[0]); Element(n.Args[1]);
                    il.Emit(n.Op switch
                    {
                        "Add" => OpCodes.Add, "Mul" => OpCodes.Mul, "BitAnd" => OpCodes.And,
                        "BitOr" => OpCodes.Or, "BitXor" => OpCodes.Xor,
                        _ => throw new InvalidDataException("GV3010: unexpected array element.")
                    });
                    break;
            }
        }
    }
}
