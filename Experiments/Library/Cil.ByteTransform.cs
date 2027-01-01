// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Intrinsics;
using System.Text.Json;
using Monad.Computation;
using Expr = Monad.Library.ByteTransform.Expr;
using static System.Reflection.Emit.OpCodes;

namespace Monad.Library;

public static partial class Cil
{
    internal static byte[] EmitByteTransform(ByteTransform plan)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("GiveArrays")
            { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var api = assembly.DefineDynamicModule("GiveArrays.dll").DefineType("Give.Generated.Arrays",
            TypeAttributes.Public | TypeAttributes.Sealed, Contract(typeof(object)));
        ArrayEmitter.Transform(api,plan);
        api.CreateType();
        return Serialize(assembly);
    }

    private static void PublishByteTransform(EntryPackage package, byte[] bytes, string output)
    {
        var plan = new ByteTransform(package);
        var image = EmitByteTransform(plan);
        var fusion = StencilFusion.Plan(plan.Passes);
        var api = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "give.byte-transform.v1", assembly = "GiveArrays", type = "Give.Generated.Arrays",
            method = "Run", entry = package.Exports.Single(), inputs = 1, input = "byte[][]", output = "bytes",
            maxBytes = Monad.Runtime.Library.MaxUnits, keys = plan.Passes.Count == 0 ? ByteTransform.Keys : 0, scans = plan.Scans.Count,
            indexedReduction = plan.Regroup is { } fold ? new {
                strategy = "count-then-regroup", maximumGroups = ByteTransform.Keys,
                maximumContribution = fold.MaxWeight } : null,
            cpuFusion = fusion == null ? null : new {
                logicalPasses = plan.Passes.Count, stages = fusion.Stages.Count,
                tileBytes = fusion.Tile, minimumWorkers = fusion.Buffers == 0 ? 1 : 2,
                scratchBytesPerWorker = fusion.Scratch * fusion.Buffers,
                traceUsesSeparatePasses = true },
            partition = new { method = "RunScheduled", maximumWorkers = ArrayEmitter.MaxWorkers,
                phases = plan.Passes.Count == 0 ? new[] {"private-counts", "merge", "scalar-scans", "lookup", "disjoint-output"}
                    : plan.Passes.Select(_ => "independent-neighborhood").ToArray(),
                triggerBytes = ArrayEmitter.Floor, order = "first-failing-input" },
            planSha256 = ReplayFiles.Hash(bytes), assemblySha256 = ReplayFiles.Hash(image)
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        Program.Publish(output,"GiveArrays",image,null,api,null);
    }

    private sealed partial class ArrayEmitter
    {
        private const int Keys = ByteTransform.Keys;
        // Independent lanes avoid a dependency chain when adjacent keys
        // repeatedly update the same bin. Each range owns all of its lanes.
        private const int Lanes = 8, SliceSize = Keys * Lanes;
        private sealed class StreamFields(TypeBuilder api, bool grouped=false)
        {
            internal readonly FieldBuilder Source = api.DefineField("source",typeof(byte[]),FieldAttributes.Private);
            internal readonly FieldBuilder Buffer = api.DefineField("buffer",grouped ? typeof(int[][]) : typeof(int[]),FieldAttributes.Private);
            internal readonly FieldBuilder Output = api.DefineField("output",typeof(byte[]),FieldAttributes.Private);
            internal readonly FieldBuilder Trace = api.DefineField("trace",typeof(long[]),FieldAttributes.Private);
        }

        internal static void Transform(TypeBuilder api, ByteTransform plan)
        {
            var run = api.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static, typeof(int),
                [typeof(byte[][]),typeof(byte[]).MakeByRefType()]);
            var scheduled = api.DefineMethod("RunScheduled", MethodAttributes.Public | MethodAttributes.Static, typeof(int),
                [typeof(byte[][]),typeof(byte[]).MakeByRefType(),typeof(int),typeof(long[])]);
            foreach (var fn in new[]{run,scheduled}) fn.DefineParameter(2,ParameterAttributes.Out,"result");
            var g = run.GetILGenerator();
            g.Emit(Ldarg_0); g.Emit(Ldarg_1); g.Emit(Ldc_I4_0); g.Emit(Ldnull);
            g.Emit(OpCodes.Call,scheduled); g.Emit(Ret);

            var fields = new StreamFields(api);
            var ctor = api.DefineDefaultConstructor(MethodAttributes.Private);
            var job = api.DefineMethod("Process",MethodAttributes.Private,typeof(void),[typeof(int)]);
            var join = BuildQueue(api,job,[],out var degree,fields.Source,fields.Buffer,fields.Trace,fields.Output);
            if (plan.Passes.Count > 0)
            {
                var phase = api.DefineField("phase",typeof(int),FieldAttributes.Private);
                var fusion = StencilFusion.Plan(plan.Passes);
                MethodBuilder? fused = null;
                if (fusion != null)
                {
                    fused = api.DefineMethod("ProcessFused",MethodAttributes.Private,typeof(void),[typeof(int)]);
                    new ArrayEmitter(KernelBody(fused),[]).FusedWorker(fields,degree,fusion);
                }
                // Use the fusion planner's size bound. Very large stencils
                // keep normal tiering to limit first-call compilation cost.
                var body = fusion == null ? job.GetILGenerator() : KernelBody(job);
                new ArrayEmitter(body,[]).NeighborhoodWorker(fields,degree,phase,plan.Passes,fused);
                new ArrayEmitter(scheduled.GetILGenerator(),[]).StreamRun(History(api),ctor,job,join,null,fields,degree,phase,plan.Passes.Count,fusion);
                return;
            }
            new ArrayEmitter(KernelBody(job),[]).StreamWorker(fields,degree);
            var lookup = api.DefineMethod("BuildTable",LocalMethod,typeof(int[]),[typeof(int[]),typeof(int)]);
            // The worker is fixed-size. The table expression is user code,
            // so cap the first-use optimization hint by actual emitted IL.
            var tableBody = lookup.GetILGenerator();
            new ArrayEmitter(tableBody,[]).BuildTable(plan);
            if (tableBody.ILOffset <= 512) MarkKernel(lookup);
            new ArrayEmitter(scheduled.GetILGenerator(),[]).StreamRun(History(api),ctor,job,join,lookup,fields,degree);
        }

        private void StreamWorker(StreamFields fields, FieldInfo degree)
        {
            var source = il.DeclareLocal(typeof(byte[]));
            var output = il.DeclareLocal(typeof(byte[]));
            var buffer = il.DeclareLocal(typeof(int[]));
            var stop = il.DeclareLocal(typeof(int));
            var start = il.DeclareLocal(typeof(int));
            var offset = il.DeclareLocal(typeof(int));
            void Field(FieldInfo f) { il.Emit(Ldarg_0); il.Emit(Ldfld,f); }
            void Part() => il.Emit(Ldarg_1);
            void Trace() => Field(fields.Trace);
            void Slot() { Part(); Get(offset); il.Emit(OpCodes.Add); }
            Field(fields.Source); Set(source); Field(fields.Output); Set(output); Field(fields.Buffer); Set(buffer);
            Get(output); il.Emit(Ldnull); il.Emit(Cgt_Un); Number(MaxWorkers); il.Emit(Mul); Set(offset);
            void Boundary(bool end)
            {
                Get(source); il.Emit(Ldlen); il.Emit(Conv_I4); Part();
                if (end) { Number(1); il.Emit(OpCodes.Add); }
                il.Emit(Mul); Field(degree); il.Emit(Div);
            }
            Boundary(false); Set(start); Boundary(true); Set(stop);
            Stamp(Trace,Slot,0); Stamp(Trace,Slot,1);
            var map = il.DefineLabel(); var done = il.DefineLabel();
            Get(start); Set(index);
            // Validate the last permissible address before using managed
            // interior references. Range endpoints come solely from the
            // checked length and the generated work queue. A range may
            // contain one byte, and always contains at least one.
            LocalBuilder Start(Type element, LocalBuilder array, Action last)
            {
                Get(array); last(); il.Emit(Ldelema,element); il.Emit(Pop);
                var origin = il.DeclareLocal(element.MakeByRefType());
                Get(array); Number(0); il.Emit(Ldelema,element); Set(origin);
                return origin;
            }
            static MethodInfo Advance(Type element, Type offsetType) =>
                typeof(System.Runtime.CompilerServices.Unsafe).GetMethods().Single(m =>
                    m.Name=="Add" && m.IsGenericMethodDefinition &&
                    m.ReturnType.IsByRef && m.GetParameters() is [_,var n] && n.ParameterType==offsetType).MakeGenericMethod(element);
            var addByte = Advance(typeof(byte),typeof(int)); var addInt = Advance(typeof(int),typeof(nuint));
            void Last() { Get(stop); Number(1); il.Emit(Sub); }
            // Only full groups enter the unrolled loop. The tail accesses
            // exactly [index,stop), so every byte offset is in [0,stop).
            var inputBase = Start(typeof(byte),source,Last);
            var read = il.DeclareLocal(typeof(byte).MakeByRefType());
            var write = il.DeclareLocal(typeof(byte).MakeByRefType());
            void Address(LocalBuilder cursor, int lane)
            {
                Get(cursor);
                if (lane!=0) { Number(lane); il.Emit(OpCodes.Call,addByte); }
            }
            void Groups(Action<int> emit, LocalBuilder? destination = null)
            {
                void Begin()
                {
                    Get(inputBase); Get(index); il.Emit(OpCodes.Call,addByte); Set(read);
                    if (destination != null)
                    {
                        Get(destination); Get(index); il.Emit(OpCodes.Call,addByte); Set(write);
                    }
                }
                var end = il.DeclareLocal(typeof(int));
                Get(stop); Number(Lanes-1); il.Emit(Sub); Set(end);
                var test = il.DefineLabel(); var again = il.DefineLabel();
                il.Emit(Br,test); il.MarkLabel(again); Begin();
                for (int lane=0; lane<Lanes; ++lane) emit(lane);
                Get(index); Number(Lanes); il.Emit(OpCodes.Add); Set(index);
                il.MarkLabel(test); Get(index); Get(end); il.Emit(Blt,again);
                Loop(stop,()=>{ Begin(); emit(0); },true);
            }
            void Key(int lane)
            {
                Address(read,lane); il.Emit(Ldind_U1);
            }
            Get(output); il.Emit(Brtrue,map);
            // Keep the hot read-modify-write counters local to this range.
            // Only the compact subtotal is published to the shared buffer.
            var counts = il.DeclareLocal(typeof(int[]));
            Number(SliceSize); il.Emit(Newarr,typeof(int)); Set(counts);
            var lanes = new LocalBuilder[Lanes];
            for (int lane=0; lane<Lanes; ++lane)
            {
                lanes[lane] = il.DeclareLocal(typeof(int).MakeByRefType());
                Get(counts); Number(lane*Keys); il.Emit(Ldelema,typeof(int)); Set(lanes[lane]);
            }
            // Widen the byte once, unsigned. Expose the same indexed
            // address to both the load and store so the target JIT can
            // fold the scale into each instruction. Never reload input.
            var key = il.DeclareLocal(typeof(nuint));
            Groups(lane =>
            {
                Key(lane); il.Emit(Conv_U); Set(key);
                void Counter() { Get(lanes[lane]); Get(key); il.Emit(OpCodes.Call,addInt); }
                Counter(); Counter();
                il.Emit(Ldind_I4); Number(1);
                il.Emit(OpCodes.Add); il.Emit(Stind_I4);
            });
            // Each block spans four consecutive keys in each 256-key lane.
            // Sums cannot exceed the range length. The last store ends at
            // (part+1)*Keys, so concurrent ranges never publish the same bin.
            Part(); Number(Keys); il.Emit(Mul); Set(item);
            var block = il.DefineLabel();
            Number(0); Set(index); il.MarkLabel(block);
            for (int lane=0; lane<Lanes; ++lane)
            {
                Get(lanes[lane]); Get(index); il.Emit(Conv_U);
                Vector<int>(nameof(Vector128.LoadUnsafe),typeof(int).MakeByRefType(),typeof(nuint));
                if (lane!=0) Binary<int>("Add");
            }
            Get(buffer); Get(item); Get(index); il.Emit(OpCodes.Add); il.Emit(Ldelema,typeof(int));
            Vector<int>(nameof(Vector128.StoreUnsafe),typeof(Vector128<int>),typeof(int).MakeByRefType());
            Get(index); Number(Vector128<int>.Count); il.Emit(OpCodes.Add); Set(index);
            Get(index); Number(Keys); il.Emit(Blt,block);
            il.Emit(Br,done);
            il.MarkLabel(map);
            var destination = Start(typeof(byte),output,Last);
            var table = Start(typeof(int),buffer,()=>Number(Keys-1));
            Groups(lane =>
            {
                Address(write,lane);
                Get(table); Key(lane); il.Emit(Conv_U); il.Emit(OpCodes.Call,addInt); il.Emit(Ldind_I4); il.Emit(Stind_I1);
            },destination);
            il.MarkLabel(done); Stamp(Trace,Slot,2); il.Emit(Ret);
        }

        // Compile scalar expressions as written. The scan runs once per
        // bucket, the byte expression once per distinct present input.
        private void BuildTable(ByteTransform plan)
        {
            var saved = new List<LocalBuilder>();
            var totals = plan.Regroup == null ? null : il.DeclareLocal(typeof(int[]));
            void Bins() { if (totals == null) il.Emit(Ldarg_0); else Get(totals); }
            var a = il.DeclareLocal(typeof(int)); var b = il.DeclareLocal(typeof(int));
            void Emit(Expr e)
            {
                switch (e.Op)
                {
                    case "Const": Number(e.Value); return;
                    case "Index": case "Pixel": Get(index); return;
                    case "Length": il.Emit(Ldarg_1); return;
                    case "A": Get(a); return;
                    case "B": Get(b); return;
                    case "Saved": Get(saved[e.Value]); return;
                    case "Frequency": case "Popularity":
                        Bins(); Get(index); il.Emit(Ldelem_I4); return;
                    case "Lookup":
                        Bins(); Emit(e.Args[0]); il.Emit(Ldelem_I4); return;
                    case "Select":
                        var no = il.DefineLabel(); var done = il.DefineLabel();
                        Emit(e.Args[0]); il.Emit(Brfalse,no); Emit(e.Args[1]); il.Emit(Br,done);
                        il.MarkLabel(no); Emit(e.Args[2]); il.MarkLabel(done); return;
                }
                Emit(e.Args[0]); Emit(e.Args[1]);
                il.Emit(e.Op switch
                {
                    "Add"=>Add_Ovf, "Sub"=>Sub_Ovf, "Mul"=>Mul_Ovf, "Div"=>Div,
                    "BitAnd"=>And, "BitOr"=>Or, "BitXor"=>Xor,
                    "Less" or "AtLeast"=>Clt, "Greater" or "AtMost"=>Cgt,
                    "Same" or "Different"=>Ceq, _=>throw new InvalidDataException(e.Op)
                });
                if (e.Op is "AtLeast" or "AtMost" or "Different") { Number(0); il.Emit(Ceq); }
            }
            var count = il.DeclareLocal(typeof(int)); Number(Keys); Set(count);
            // Histogram raw bytes first. Regroup only present values, once
            // each, even for a many-to-one index. Nonnegative contributions
            // bounded by MaxInt/MaxUnits make every partial sum exact.
            // Keep the raw histogram for output demand, including zero weights.
            if (plan.Regroup is { } fold)
            {
                Get(count); il.Emit(Newarr,typeof(int)); Set(totals!);
                Loop(count,() =>
                {
                    var absent = il.DefineLabel();
                    il.Emit(Ldarg_0); Get(index); il.Emit(Ldelem_I4); Set(item);
                    Get(item); il.Emit(Brfalse,absent);
                    Bins(); Emit(fold.Key); il.Emit(Ldelema,typeof(int));
                    il.Emit(Dup); il.Emit(Ldind_I4); Get(item); Emit(fold.Weight);
                    il.Emit(Mul_Ovf); il.Emit(Add_Ovf); il.Emit(Stind_I4);
                    il.MarkLabel(absent);
                });
            }
            foreach (var scan in plan.Scans)
            {
                Emit(scan.Args[0]); Emit(scan.Args[1]); Set(b); Set(a);
                Loop(count,() => { Emit(scan.Args[2]); Emit(scan.Args[3]); Set(b); Set(a); });
                foreach (var state in new[]{a,b})
                {
                    var result = il.DeclareLocal(typeof(int)); Get(state); Set(result); saved.Add(result);
                }
            }
            // A failed key remembers its status. Resolve competing failures by
            // input position after table construction, never by bucket number.
            var table = il.DeclareLocal(typeof(int[]));
            Get(count); il.Emit(Newarr,typeof(int)); Set(table);
            Loop(count,() =>
            {
                var absent = il.DefineLabel();
                il.Emit(Ldarg_0); Get(index); il.Emit(Ldelem_I4); il.Emit(Brfalse,absent);
                il.BeginExceptionBlock();
                Emit(plan.Map); il.Emit(Conv_Ovf_U1); Set(item);
                il.BeginCatchBlock(typeof(OverflowException)); il.Emit(Pop); Number(-1); Set(item);
                il.BeginCatchBlock(typeof(DivideByZeroException)); il.Emit(Pop); Number(-2); Set(item);
                il.EndExceptionBlock();
                Get(table); Get(index); Get(item); il.Emit(Stelem_I4);
                il.MarkLabel(absent);
            });
            Get(table); il.Emit(Ret);
        }

        private void StreamRun(FieldBuilder history, ConstructorBuilder ctor, MethodBuilder job,
            MethodBuilder join, MethodBuilder? lookup, StreamFields fields, FieldInfo degree, FieldInfo? phase = null, int passes = 0, StencilFusion? fusion = null,
            GroupedRows? groups = null)
        {
            var source = il.DeclareLocal(typeof(byte[]));
            var output = il.DeclareLocal(typeof(byte[]));
            var buffer = il.DeclareLocal(fields.Buffer.FieldType);
            var length = il.DeclareLocal(typeof(int)); var workers = il.DeclareLocal(typeof(int));
            var sample = il.DeclareLocal(typeof(int)); var started = il.DeclareLocal(typeof(long));
            var context = il.DeclareLocal(join.DeclaringType!);
            var bad = il.DefineLabel(); var single = il.DefineLabel(); var ready = il.DefineLabel();
            var valid = il.DefineLabel(); var empty = il.DefineLabel();
            il.Emit(Ldarg_1); il.Emit(Ldnull); il.Emit(Stind_Ref);
            il.Emit(Ldarg_3); il.Emit(Brfalse,valid);
            il.Emit(Ldarg_3); il.Emit(Ldlen); il.Emit(Conv_I4); Number(3*MaxWorkers*Math.Max(2,passes)); il.Emit(Bne_Un,bad);
            il.Emit(Ldarg_3); Call(typeof(Array),nameof(Array.Clear),typeof(Array));
            il.MarkLabel(valid);
            il.Emit(Ldarg_0); il.Emit(Brfalse,bad);
            il.Emit(Ldarg_0); il.Emit(Ldlen); il.Emit(Conv_I4); Number(1); il.Emit(Bne_Un,bad);
            il.Emit(Ldarg_0); Number(0); il.Emit(Ldelem_Ref); Set(source);
            Get(source); il.Emit(Brfalse,bad);
            Get(source); il.Emit(Ldlen); il.Emit(Conv_I4); Set(length);
            Get(length); Number(Monad.Runtime.Library.MaxUnits); il.Emit(Bgt,bad);
            il.Emit(Ldarg_2); Number(MaxWorkers); il.Emit(Bgt_Un,bad);
            if (groups == null) { Get(length); il.Emit(Brfalse,empty); }
            else
            {
                var whole = il.DefineLabel();
                Get(length); Number(groups.Stride); il.Emit(Rem); il.Emit(Brfalse,whole);
                Number(4); il.Emit(Ret);
                il.MarkLabel(whole);
            }
            il.Emit(Ldarg_2); Set(workers); Get(workers); il.Emit(Brtrue,ready);
            Choose(history,length,workers,sample,started,single,ready);
            il.MarkLabel(single); Number(1); Set(workers);
            il.MarkLabel(ready);
            Get(workers); Call(typeof(Environment),"get_ProcessorCount");
            Call(typeof(Math),nameof(Math.Min),typeof(int),typeof(int));
            Get(length);
            if (groups != null)
            {
                // An empty stream still publishes the zero seed for every key.
                Number(groups.Stride); il.Emit(Div); Number(1);
                Call(typeof(Math),nameof(Math.Max),typeof(int),typeof(int));
            }
            Call(typeof(Math),nameof(Math.Min),typeof(int),typeof(int)); Set(workers);

            void Phase(bool apply, int number = 0)
            {
                il.Emit(Newobj,ctor); Set(context);
                void Assign(FieldInfo f,Action load) { Get(context); load(); il.Emit(Stfld,f); }
                Assign(fields.Source,()=>Get(source)); Assign(fields.Buffer,()=>Get(buffer));
                Assign(fields.Trace,()=>il.Emit(Ldarg_3));
                if (apply) Assign(fields.Output,()=>Get(output));
                if (phase != null) Assign(phase,()=>Number(number));
                var parallel = il.DefineLabel(); var done = il.DefineLabel();
                Get(workers); Number(1); il.Emit(Bgt,parallel);
                Assign(degree,()=>Number(1));
                Get(context); Number(0); il.Emit(OpCodes.Call,job); il.Emit(Br,done);
                il.MarkLabel(parallel); Get(context); Get(workers); il.Emit(OpCodes.Call,join);
                il.MarkLabel(done);
            }
            if (groups != null)
            {
                Get(workers); il.Emit(Newarr,typeof(int[])); Set(buffer);
                Phase(false);
                void Trace() => il.Emit(Ldarg_3);
                void Part() => Number(MaxWorkers);
                Stamp(Trace,Part,0); Stamp(Trace,Part,1);
                Get(buffer); il.Emit(OpCodes.Call,lookup!); Set(output);
                Stamp(Trace,Part,2);
            }
            else if (lookup == null)
            {
                var complete = il.DefineLabel();
                if (fusion != null)
                {
                    // A requested phase trace must still time real passes.
                    // Avoid tiling when private scratch would cost at least
                    // as much as the one full intermediate it replaces.
                    var separate = il.DefineLabel();
                    il.Emit(Ldarg_3); il.Emit(Brtrue,separate);
                    if (fusion.Buffers != 0)
                    {
                        // With a single range there are no cross-worker
                        // barriers to remove. Keep the simple scan then.
                        Get(workers); Number(1); il.Emit(Ble,separate);
                        Get(length); Get(workers); Number(fusion.Scratch*fusion.Buffers); il.Emit(Mul);
                        il.Emit(Ble,separate);
                    }
                    Get(length); il.Emit(Newarr,typeof(byte)); Set(output);
                    Phase(true,-1);
                    il.Emit(Br,complete);
                    il.MarkLabel(separate);
                }
                // After a complete join the previous input is dead. Keep
                // the caller's input immutable and alternate two owned arrays.
                var spare = passes > 2 ? il.DeclareLocal(typeof(byte[])) : null;
                for (int pass = 0; pass < passes; ++pass)
                {
                    if (pass < 2)
                    {
                        Get(length); il.Emit(Newarr,typeof(byte)); Set(output);
                    }
                    else
                    {
                        // The next pass can have wider zero borders.
                        Get(spare!); Set(output);
                        Get(output); Call(typeof(Array),nameof(Array.Clear),typeof(Array));
                    }
                    Phase(true,pass);
                    if (pass > 0 && pass+1 < passes) { Get(source); Set(spare!); }
                    Get(output); Set(source);
                }
                il.MarkLabel(complete);
            }
            else
            {
                Get(workers); Number(Keys); il.Emit(Mul); il.Emit(Newarr,typeof(int)); Set(buffer);
                Phase(false);
                // Merge private slices in range order. Total additions across
                // all bins equal the byte length, which fits a signed integer.
                var limit = il.DeclareLocal(typeof(int));
                Get(workers); Number(Keys); il.Emit(Mul); Set(limit); Number(Keys); Set(index);
                Loop(limit,() =>
                {
                    Get(buffer); Get(index); Number(Keys-1); il.Emit(And);
                    il.Emit(Ldelema,typeof(int)); il.Emit(Dup); il.Emit(Ldind_I4);
                    Get(buffer); Get(index); il.Emit(Ldelem_I4); il.Emit(OpCodes.Add); il.Emit(Stind_I4);
                },true);
                Get(buffer); Get(length); il.Emit(OpCodes.Call,lookup); Set(buffer);
                Number(Keys); Set(limit);
                Loop(limit,() => { Get(item); Get(buffer); Get(index); il.Emit(Ldelem_I4); il.Emit(Or); Set(item); });
                var success = il.DefineLabel();
                Get(item); Number(0); il.Emit(Bge,success);
                Loop(length,() =>
                {
                    var ok = il.DefineLabel();
                    Get(buffer); Get(source); Get(index); il.Emit(Ldelem_U1); il.Emit(Ldelem_I4); Set(item);
                    Get(item); Number(0); il.Emit(Bge,ok); Get(item); il.Emit(Neg); il.Emit(Ret);
                    il.MarkLabel(ok);
                });
                il.MarkLabel(success);
                // All fallible lookups have completed. The joined disjoint
                // ranges overwrite every byte before the result escapes.
                Get(length); Number(0);
                il.Emit(OpCodes.Call,typeof(GC).GetMethod(nameof(GC.AllocateUninitializedArray))!
                    .MakeGenericMethod(typeof(byte)));
                Set(output); Phase(true);
            }
            Observe(history,length,sample,started);
            il.Emit(Ldarg_1); Get(output); il.Emit(Stind_Ref); Number(0); il.Emit(Ret);
            il.MarkLabel(empty);
            il.Emit(Ldarg_1); Number(0); il.Emit(Newarr,typeof(byte)); il.Emit(Stind_Ref); Number(0); il.Emit(Ret);
            il.MarkLabel(bad); Number(5); il.Emit(Ret);
        }
    }
}
