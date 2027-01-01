// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using Monad.Computation;
using static System.Reflection.Emit.OpCodes;

namespace Monad.Library;

public static partial class Cil
{
    internal static void BuildBatch(string file, string output)
    {
        using var input = File.OpenRead(file);
        if (input.Length > EntryPackage.MaxBytes) throw new InvalidDataException("Oversize entry package.");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        var package = EntryPackage.Read(bytes);
        var plan = new BatchPlan(package);
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("GiveBatch")
            { Version = new Version(1,0,0,0) }, typeof(object).Assembly);
        var type = assembly.DefineDynamicModule("GiveBatch.dll").DefineType("Give.Generated.Batch",
            TypeAttributes.Public | TypeAttributes.Sealed);
        var emitter = new BatchEmitter(plan, type);
        var main = emitter.Build();
        type.CreateType();
        var image = Serialize(assembly, main: main);
        var api = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = plan.Split ? "give.batch-cil.v2" : "give.batch-cil.v1", entry = package.Exports.Single(), assembly = "GiveBatch",
            inputs = plan.Arity, rowBytes = plan.Stride, maxRowsPerPage = plan.MaxRows,
            maxEncodedRow = plan.Capacity, independentPages = plan.Encoded.Count,
            partition = plan.Split ? new { kind = "row-range", rowsPerTask = plan.Grain,
                maxInputRows = plan.InputRows, maxTasks = BatchPlan.MaxPartitions,
                failureOrder = "row", output = "concatenated" } : null,
            storage = plan.Split ? new {
                record = "reuse-after-decode", scratchBytesPerRange = plan.Capacity,
                capture = "only-on-output-request", column = "ordered-values",
                seedUsesEncodedLength = plan.SeedUsesSize, serialFusion = plan.StreamFold
            } : null,
            parallelThresholdBytes = BatchEmitter.Minimum, maxWorkers = BatchEmitter.Cap,
            reduction = "ordered", fragments = plan.Fragments.Select(f => new
                { operation = f.Kind.ToString(), offset = f.Offset, sizeOffset = f.SizeOffset, maximum = f.Max }),
            planSha256 = ReplayFiles.Hash(bytes), assemblySha256 = ReplayFiles.Hash(image)
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        var runtime = JsonSerializer.SerializeToUtf8Bytes(new
        {
            runtimeOptions = new { tfm = "net10.0", framework = new { name = "Microsoft.NETCore.App", version = "10.0.0" } }
        });
        Program.Publish(output, "GiveBatch", image, null, api, null, runtimeConfig: runtime);
        Console.WriteLine(plan.Split ?
            $"Built GiveBatch.dll. Automatic row ranges, stride {plan.Stride}, ordered reduction." :
            $"Built GiveBatch.dll. {plan.Arity} independent pages, ordered reduction.");
    }

    private sealed partial class BatchEmitter
    {
        private readonly BatchPlan plan;
        private readonly TypeBuilder type;
        internal const int Minimum = 131072, Cap = 4;
        private readonly FieldBuilder inputs, wires, sizes, items, encodeErrors, readErrors, starts, ends, threads;
        private readonly FieldBuilder? capture, streaming, folded;
        private readonly MethodBuilder? stream, length;
        private readonly MethodBuilder combine, reduce, page, encode, decode, calculate, run;
        private readonly ConstructorBuilder ctor;
        private ILGenerator g = null!;
        private const MethodAttributes Local = MethodAttributes.Private;
        private const MethodAttributes Shared = Local | MethodAttributes.Static;

        internal BatchEmitter(BatchPlan plan, TypeBuilder type)
        {
            this.plan = plan;
            this.type = type;
            FieldBuilder Field(string name, Type t) => type.DefineField(name,t,FieldAttributes.Private);
            inputs = Field("inputs", typeof(byte[][]));
            wires = Field("wires", typeof(byte[][]));
            sizes = Field("sizes", typeof(int[]));
            items = Field("items", typeof(ulong[][]));
            encodeErrors = Field("encodeErrors", typeof(Exception[]));
            readErrors = Field("readErrors", typeof(Exception[]));
            starts = Field("starts", typeof(long[]));
            ends = Field("ends", typeof(long[]));
            threads = Field("threads", typeof(int[]));
            if (plan.Split) capture = Field("capture", typeof(bool));
            if (plan.StreamFold)
            {
                streaming = Field("streaming", typeof(bool));
                folded = Field("folded", typeof(ulong));
                stream = type.DefineMethod("Stream", Shared, typeof(int),
                    [typeof(byte[]),typeof(byte[]),typeof(int),typeof(int),typeof(byte[]),typeof(ulong).MakeByRefType()]);
                if (plan.SeedUsesSize)
                    length = type.DefineMethod("Width", Shared, typeof(int), [typeof(byte[])]);
            }
            ctor = type.DefineDefaultConstructor(MethodAttributes.Public);
            combine = type.DefineMethod("Combine", Shared, typeof(ulong), [typeof(ulong),typeof(ulong)]);
            reduce = type.DefineMethod("Reduce", Shared, typeof(ulong), [typeof(ulong),typeof(ulong[])]);
            page = type.DefineMethod("Page", Local, typeof(void), [typeof(int)]);
            encode = type.DefineMethod("Encode", Shared, typeof(int), plan.Split ?
                [typeof(byte[]),typeof(byte[]),typeof(int),typeof(ulong[]),typeof(byte[])] :
                [typeof(byte[]),typeof(byte[]),typeof(int)]);
            decode = plan.Split ?
                type.DefineMethod("Decode", Shared, typeof(ulong), [typeof(byte[]),typeof(int),typeof(int)]) :
                type.DefineMethod("Decode", Shared, typeof(void), [typeof(byte[]),typeof(int),typeof(ulong[])]);
            calculate = type.DefineMethod("Calculate", Local, typeof(ulong), Type.EmptyTypes);
            run = type.DefineMethod("Run", Local, typeof(ulong), [typeof(byte[][]),typeof(int)]);
        }

        private void Op(OpCode op) => g.Emit(op);
        private void N(int n) => g.Emit(Ldc_I4,n);
        private void U(long n) => g.Emit(Ldc_I8,n);
        private void Get(LocalBuilder v) => g.Emit(Ldloc,v);
        private void Put(LocalBuilder v) => g.Emit(Stloc,v);
        private LocalBuilder Var<T>() => g.DeclareLocal(typeof(T));
        private void Plus(LocalBuilder v,int step = 1) { Get(v); N(step); Op(Add); Put(v); }
        private void Field(FieldBuilder f) { Op(Ldarg_0); g.Emit(Ldfld,f); }
        private void CallMethod(Type t, string name, params Type[] args) =>
            g.Emit(Call,t.GetMethod(name,args) ?? throw new InvalidOperationException(name));
        private void Check(OpCode ok, string error = "Contract")
        {
            var pass = g.DefineLabel();
            g.Emit(ok,pass);
            g.Emit(Ldstr,error);
            g.Emit(Newobj,typeof(InvalidDataException).GetConstructor([typeof(string)])!);
            Op(Throw);
            g.MarkLabel(pass);
        }

        private void Loop(Action extent, Action<LocalBuilder> body)
        {
            var i = Var<int>();
            var test = g.DefineLabel();
            var start = g.DefineLabel();
            N(0); Put(i); g.Emit(Br,test);
            g.MarkLabel(start);
            body(i);
            Plus(i);
            g.MarkLabel(test);
            Get(i); extent(); g.Emit(Blt,start);
        }

        private void Word(BatchPlan.Fragment part, LocalBuilder offset)
        {
            Op(Ldarg_0); Get(offset); N(part.Offset); Op(Add);
            var span = typeof(ReadOnlySpan<byte>);
            N(8); g.Emit(Newobj,span.GetConstructor([typeof(byte[]),typeof(int),typeof(int)])!);
            CallMethod(typeof(BinaryPrimitives), part.Kind == BatchPlan.Part.Little ?
                "ReadUInt64LittleEndian" : "ReadUInt64BigEndian",span);
        }

        // Only total, bounded reads may be hoisted. On bad lengths the
        // estimate is unused: the real loop reports the original row fault.
        private void Width()
        {
            g = KernelBody(length!);
            var sum = Var<int>();
            var offset = Var<int>();
            N(0); Put(sum);
            Loop(() => { Op(Ldarg_0); Op(Ldlen); Op(Conv_I4); N(plan.Stride); Op(Div); }, i =>
            {
                Get(i); N(plan.Stride); Op(Mul); Put(offset);
                Get(sum);
                foreach (var part in plan.Fragments)
                {
                    switch (part.Kind)
                    {
                        case BatchPlan.Part.Tag: N(1); break;
                        case BatchPlan.Part.Slice:
                            Op(Ldarg_0); Get(offset); N(part.SizeOffset); Op(Add); Op(Ldelem_U1);
                            N(part.Max); CallMethod(typeof(Math),"Min",typeof(int),typeof(int)); break;
                        case BatchPlan.Part.Number:
                            Op(Ldarg_0); Get(offset); N(part.Offset); Op(Add); Op(Ldelem_U1);
                            N(7); Op(Shr_Un); N(1); Op(Add); break;
                        default:
                            Word(part, offset);
                            U(1); Op(Or);
                            CallMethod(typeof(System.Numerics.BitOperations),"LeadingZeroCount",typeof(ulong));
                            Op(Neg); N(63); Op(Add); N(7); Op(Div_Un); N(1); Op(Add); break;
                    }
                    Op(Add);
                }
                Put(sum);
            });
            Get(sum); Op(Ret);
        }

        private void Encoder(bool fuse = false)
        {
            g = KernelBody(fuse ? stream! : encode);
            var cursor = Var<int>();
            var value = Var<ulong>();
            var count = Var<int>();
            var offset = Var<int>();
            N(0); Put(cursor);
            void Address(int delta) { Get(offset); N(delta); Op(Add); }
            void Octet(int delta) { Op(Ldarg_0); Address(delta); Op(Ldelem_U1); }
            void StartByte() { Op(Ldarg_1); Get(cursor); }
            void FinishByte() { Op(Stelem_I1); Plus(cursor); }
            var state = fuse ? Var<ulong>() : null;
            if (fuse) { g.Emit(Ldarg,5); Op(Ldind_I8); Put(state!); }
            var total = plan.Split ? Var<int>() : null;
            if (plan.Split) { N(0); Put(total!); }
            Loop(() =>
            {
                if (fuse) Op(Ldarg_3);
                else if (plan.Split) { Op(Ldarg_3); Op(Ldlen); Op(Conv_I4); }
                else Op(Ldarg_2);
            }, i =>
            {
                if (plan.Split) { N(0); Put(cursor); }
                Get(i);
                if (plan.Split) { Op(Ldarg_2); Op(Add); }
                N(plan.Stride); Op(Mul); Put(offset);
                foreach (var part in plan.Fragments)
                {
                    if (part.Kind == BatchPlan.Part.Tag)
                    {
                        StartByte(); Octet(part.Offset); FinishByte();
                    }
                    else if (part.Kind == BatchPlan.Part.Slice)
                    {
                        Octet(part.SizeOffset); Put(count);
                        Get(count); N(part.Max); Check(Ble_Un);
                        Op(Ldarg_0); Address(part.Offset); Op(Ldarg_1); Get(cursor); Get(count);
                        CallMethod(typeof(Buffer),"BlockCopy",typeof(Array),typeof(int),typeof(Array),typeof(int),typeof(int));
                        Get(cursor); Get(count); Op(Add); Put(cursor);
                    }
                    else
                    {
                        if (part.Kind == BatchPlan.Part.Number) { Octet(part.Offset); Op(Conv_U8); }
                        else Word(part,offset);
                        Put(value);
                        var more = g.DefineLabel();
                        var last = g.DefineLabel();
                        g.MarkLabel(more);
                        Get(value); U(128); g.Emit(Blt_Un,last);
                        StartByte(); Get(value); Op(Conv_I4); N(128); Op(Or); FinishByte();
                        Get(value); N(7); Op(Shr_Un); Put(value); g.Emit(Br,more);
                        g.MarkLabel(last);
                        StartByte(); Get(value); Op(Conv_I4); FinishByte();
                    }
                }
                if (plan.Split)
                {
                    // Decode the actual bytes just written. All offsets
                    // in the source decoder are relative to this record.
                    if (fuse) Get(state!);
                    else { Op(Ldarg_3); Get(i); }
                    Op(Ldarg_1); Get(cursor); N(0);
                    g.Emit(Call,decode);
                    if (fuse) { g.Emit(Call,combine); Put(state!); }
                    else Op(Stelem_I8);
                    // A caller can separately demand the diagnostic wire.
                    // Capture only the initialized prefix, before reuse.
                    var skip = g.DefineLabel();
                    g.Emit(Ldarg,4); g.Emit(Brfalse,skip);
                    Op(Ldarg_1); N(0); g.Emit(Ldarg,4); Get(total!); Get(cursor);
                    CallMethod(typeof(Buffer),"BlockCopy",typeof(Array),typeof(int),typeof(Array),typeof(int),typeof(int));
                    g.MarkLabel(skip);
                    Get(total!); Get(cursor); Op(Add); Put(total!);
                }
            });
            if (fuse) { g.Emit(Ldarg,5); Get(state!); Op(Stind_I8); }
            Get(total ?? cursor); Op(Ret);
        }

        // Each call computes both projections once, sharing the cursor only
        // where the caller actually consumes the next-offset field.
        private void ReadByte()
        {
            if (plan.Split) { Op(Ldarg_2); Op(Add); }
            Op(Ldelem_U1);
        }

        private void ReadWord(LocalBuilder value, LocalBuilder pos)
        {
            var shift = Var<int>();
            var b = Var<int>();
            var loop = g.DefineLabel();
            var valid = g.DefineLabel();
            var more = g.DefineLabel();
            var done = g.DefineLabel();
            N(0); Put(shift); U(0); Put(value);
            g.MarkLabel(loop);
            Get(pos); Op(Ldarg_1); Check(Blt_Un);
            Op(Ldarg_0); Get(pos); ReadByte(); Put(b);
            Plus(pos);
            Get(shift); N(63); g.Emit(Bne_Un,valid);
            Get(b); N(1); Check(Ble_Un);
            g.MarkLabel(valid);
            Get(value); Get(b); N(127); Op(And); Op(Conv_U8); Get(shift); Op(Shl); Op(Or); Put(value);
            Get(b); N(128); g.Emit(Bge_Un,more);
            Get(shift); g.Emit(Brfalse,done);
            Get(b); Check(Brtrue); g.Emit(Br,done);
            g.MarkLabel(more);
            Plus(shift,7); g.Emit(Br,loop);
            g.MarkLabel(done);
        }
        // Materialize a scalar only at its first demand. A conditional arm
        // inherits dominating values, but cannot publish its locals to a join.
        private sealed class Values(BatchEmitter e, Plan body, LocalBuilder? cursor = null)
        {
            private Dictionary<int, LocalBuilder> ready = [];
            private Dictionary<int, (LocalBuilder Word, LocalBuilder Next)> words = [];
            private readonly HashSet<int> active = [];
            private int remaining = 4096;
            private Activity A(int id) => body.Steps[id-1].Activity;
            private bool Main => body == e.plan.Main;
            private bool Decode => body == e.plan.Decoder;
            private void Verify(Activity a)
            {
                bool completed = a.After.IsEmpty || (Main && e.plan.Split && a.After is [8]);
                if (--remaining < 0 || !a.Guards.All(active.Contains) || !completed ||
                    !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                    throw BatchPlan.Unsupported("guard, completion or expansion limit");
            }

            private void Arm(int guard,int value)
            {
                var saved = ready;
                var reads = words;
                ready = new(saved);
                words = new(reads);
                if (!active.Add(guard)) throw BatchPlan.Unsupported("nested guard");
                Load(value);
                active.Remove(guard);
                ready = saved;
                words = reads;
            }

            internal void Bind(int id, LocalBuilder local) => ready.Add(id, local);

            internal void Load(int id)
            {
                if (ready.TryGetValue(id,out var prior)) { e.Get(prior); return; }
                var a = A(id);
                Verify(a);
                var value = a.Type switch
                {
                    "int" or "bool" => e.Var<int>(),
                    "ulong" => e.Var<ulong>(),
                    _ => throw BatchPlan.Unsupported(a.Type)
                };
                Compute(a);
                e.Put(value); ready.Add(id,value); e.Get(value);
            }

            private void Compute(Activity a)
            {
                var x = a.Inputs;
                var il = e.g;
                bool wide = a.Type == "ulong";
                if (a.Name == "Const" && a.Literal is int literal)
                {
                    if (wide) e.U(literal); else e.N(literal);
                    return;
                }
                if (a.Name == "ConstU64" && A(x[0]) is {Name:"Const",Literal:int hi} &&
                    A(x[1]) is {Name:"Const",Literal:int lo})
                {
                    Verify(A(x[0])); Verify(A(x[1]));
                    e.U(((long)hi << 32) | (uint)lo);
                    return;
                }
                if (body == e.plan.Combine && a.Form == Form.Argument && wide)
                {
                    e.Op(a.Literal == 0 ? Ldarg_0 : Ldarg_1);
                    return;
                }
                if (Main && e.plan.Split && a.Id == e.plan.SizeResult)
                {
                    var sum = e.Var<int>();
                    e.N(0); e.Put(sum);
                    e.Loop(e.TaskCount, i =>
                    {
                        e.Get(sum); e.Field(e.sizes); e.Get(i); e.Op(Ldelem_I4);
                        e.Op(Add_Ovf); e.Put(sum);
                    });
                    e.Get(sum);
                    return;
                }
                if (Main && a.Name == "ByteCount" && e.plan.Encoded.TryGetValue(x[0],out int page))
                {
                    e.Demand(e.encodeErrors,page);
                    e.Field(e.sizes); e.N(page); e.Op(Ldelem_I4);
                    return;
                }
                if (Main && e.plan.Reductions.Contains(a.Id))
                {
                    Load(x[0]);
                    if (e.plan.Split)
                    {
                        var state = e.Var<ulong>();
                        e.Put(state);
                        e.Loop(e.TaskCount, i =>
                        {
                            e.Get(state); e.Field(e.items); e.Get(i); e.Op(Ldelem_Ref);
                            il.Emit(Call,e.reduce); e.Put(state);
                        });
                        e.Get(state);
                        return;
                    }
                    int index = e.plan.Decoded[x[1]];
                    e.Demand(e.encodeErrors,index);
                    e.Demand(e.readErrors,index);
                    e.Field(e.items); e.N(index); e.Op(Ldelem_Ref);
                    il.Emit(Call,e.reduce);
                    return;
                }
                if (Main && a.Name.StartsWith("call.",StringComparison.Ordinal) && e.plan.Target(a) == e.plan.Combine)
                {
                    Load(x[0]); Load(x[1]); il.Emit(Call,e.combine); return;
                }
                int data = e.plan.Split ? 1 : 3;
                if (Decode && !e.plan.Split && a.Id == 6) { e.Get(cursor!); return; }
                if (Decode && a.Name == "ByteCount" && x.Length == 1 && x[0] == data) { e.Op(Ldarg_1); return; }
                if (Decode && a.Name == "ByteAt" && A(x[0]) is {Name:"Slice",Inputs:[var origin,var at,var count]} view && origin == data &&
                    A(count) is {Name:"Const",Literal:1} && A(x[1]) is {Name:"Const",Literal:0})
                {
                    Verify(view); Verify(A(count)); Verify(A(x[1]));
                    Load(at); e.Op(Ldarg_1); e.Check(Blt_Un,"Bounds");
                    e.Op(Ldarg_0); Load(at); e.ReadByte();
                    return;
                }
                if (Decode && a.Name is "Field.0" or "Field.1" &&
                    A(x[0]) is { Inputs: [var src,var offset] } read && src == data)
                {
                    if (!words.TryGetValue(read.Id,out var pair))
                    {
                        Verify(read);
                        e.plan.CheckWord(e.plan.Target(read));
                        pair = (e.Var<ulong>(),e.Var<int>());
                        Load(offset); e.Put(pair.Next);
                        e.ReadWord(pair.Word,pair.Next);
                        words.Add(read.Id,pair);
                    }
                    e.Get(a.Name == "Field.0" ? pair.Word : pair.Next); return;
                }
                if (a.Name == "Select")
                {
                    var no = il.DefineLabel();
                    var done = il.DefineLabel();
                    Load(x[0]); il.Emit(Brfalse,no);
                    Arm(x[0],x[1]); il.Emit(Br,done);
                    il.MarkLabel(no); Arm(-x[0],x[2]); il.MarkLabel(done);
                    return;
                }
                if (a.Name == "Require") { Load(x[0]); e.Check(Brtrue); Load(x[1]); return; }
                if (a.Name is "Flag" or "Copy") { Load(x[0]); return; }
                if (a.Name == "CastChecked")
                {
                    Load(x[0]);
                    e.Op((a.Type,A(x[0]).Type) switch {
                        ("ulong","int") => Conv_Ovf_U8, ("int","ulong") => Conv_Ovf_I4_Un,
                        _ => throw BatchPlan.Unsupported("cast")
                    });
                    return;
                }
                if (x.Length != 2) throw BatchPlan.Unsupported(a.Name);
                Load(x[0]); Load(x[1]);
                bool unsigned = A(x[0]).Type == "ulong";
                switch (a.Name)
                {
                    case "BitOr": e.Op(Or); break;
                    case "BitAnd": e.Op(And); break;
                    case "BitXor": e.Op(Xor); break;
                    case "Shl": case "Ushr":
                        if (A(x[1]).Literal is not int s || s < 0 || s >= (wide ? 64 : 32))
                            throw BatchPlan.Unsupported("shift count");
                        e.Op(a.Name == "Shl" ? Shl : Shr_Un); break;
                    case "Add": e.Op(wide ? Add_Ovf_Un : Add_Ovf); break;
                    case "Sub": e.Op(wide ? Sub_Ovf_Un : Sub_Ovf); break;
                    case "Mul": e.Op(wide ? Mul_Ovf_Un : Mul_Ovf); break;
                    case "Same": e.Op(Ceq); break;
                    case "AtMost": e.Op(unsigned ? Cgt_Un : Cgt); e.N(0); e.Op(Ceq); break;
                    case "Greater": e.Op(unsigned ? Cgt_Un : Cgt); break;
                    default: throw BatchPlan.Unsupported(a.Name);
                }
            }
        }

        private void Demand(FieldBuilder errors, int index)
        {
            var ready = g.DefineLabel();
            Field(errors); N(index); Op(Ldelem_Ref); Op(Dup); g.Emit(Brfalse,ready);
            Op(Throw);
            g.MarkLabel(ready); Op(Pop);
        }

        private void Decoder()
        {
            g = KernelBody(decode);
            if (plan.Split)
            {
                new Values(this,plan.Decoder).Load(plan.Item);
                Op(Ret);
                return;
            }
            var cursor = Var<int>();
            N(0); Put(cursor);
            Loop(() => { Op(Ldarg_2); Op(Ldlen); Op(Conv_I4); }, i =>
            {
                var values = new Values(this,plan.Decoder,cursor);
                Op(Ldarg_2); Get(i); values.Load(plan.Item); Op(Stelem_I8);
                values.Load(plan.Cursor); Put(cursor);
            });
            Get(cursor); Op(Ldarg_1); Check(Beq); Op(Ret);
        }

        private void Reduction()
        {
            g = KernelBody(combine);
            new Values(this,plan.Combine).Load(plan.Combine.Result);
            Op(Ret);
            g = KernelBody(reduce);
            var state = Var<ulong>();
            Op(Ldarg_0); Put(state);
            Loop(() => { Op(Ldarg_1); Op(Ldlen); Op(Conv_I4); }, i =>
            {
                Get(state); Op(Ldarg_1); Get(i); Op(Ldelem_I8);
                g.Emit(Call,combine); Put(state);
            });
            Get(state); Op(Ret);
            g = calculate.GetILGenerator();
            if (plan.StreamFold)
            {
                var buffered = g.DefineLabel();
                Field(streaming!); g.Emit(Brfalse,buffered);
                var output = new Values(this,plan.Main);
                var stateResult = Var<ulong>();
                Field(folded!); Put(stateResult);
                output.Bind(plan.Reductions.Single(),stateResult);
                output.Load(plan.Main.Result); Op(Ret);
                g.MarkLabel(buffered);
            }
            new Values(this,plan.Main).Load(plan.Main.Result);
            Op(Ret);
        }
        private void Clock() => CallMethod(typeof(Stopwatch),"GetTimestamp");
        private void Allocated() => CallMethod(typeof(GC),"GetTotalAllocatedBytes",typeof(bool));

        private void TaskCount()
        {
            if (plan.Split) { Field(sizes); Op(Ldlen); Op(Conv_I4); }
            else N(plan.Arity);
        }

        // Each invocation writes a disjoint slot. Keep faults with their
        // producer, then observe them in the original demand order.
        private void Page()
        {
            g = page.GetILGenerator();
            var source = Var<byte[]>();
            var result = Var<byte[]>();
            var decoded = Var<ulong[]>();
            var count = Var<int>();
            var used = Var<int>();
            var error = Var<Exception>();
            var stage = Var<Exception[]>();
            void Slot(FieldBuilder f) { Field(f); Op(Ldarg_1); }
            Slot(threads); CallMethod(typeof(Environment),"get_CurrentManagedThreadId"); Op(Stelem_I4);
            Slot(starts); Clock(); Op(Stelem_I8);
            Field(encodeErrors); Put(stage);
            g.BeginExceptionBlock();
            var first = plan.Split ? Var<int>() : null;
            if (plan.Split)
            {
                Field(inputs); N(0); Op(Ldelem_Ref); Put(source);
                // floor(N*k/P) partitions the entire input exactly once.
                // InputRows and MaxPartitions bound the Int32 product.
                void Boundary(bool next)
                {
                    Get(source); Op(Ldlen); Op(Conv_I4); N(plan.Stride); Op(Div);
                    Op(Ldarg_1);
                    if (next) { N(1); Op(Add); }
                    Op(Mul); TaskCount(); Op(Div);
                }
                Boundary(false); Put(first!);
                Boundary(true); Get(first!); Op(Sub); Put(count);
            }
            else
            {
                Slot(inputs); Op(Ldelem_Ref); Put(source);
                Get(source); Op(Ldlen); Op(Conv_I4); N(plan.Stride); Op(Rem); Check(Brfalse);
                Get(source); Op(Ldlen); Op(Conv_I4); N(plan.Stride); Op(Div); Put(count);
            }
            // No read or publication can cross the selected wire prefix.
            // Every element of the result column is assigned before use.
            void Storage(Type t)
            {
                N(0);
                g.Emit(Call, typeof(GC).GetMethod("AllocateUninitializedArray")!.MakeGenericMethod(t));
            }
            void ReserveOutput()
            {
                Get(count); N(plan.Capacity); Op(Mul); Storage(typeof(byte)); Put(result);
            }
            var encoded = g.DefineLabel();
            if (plan.Split)
            {
                var noCapture = g.DefineLabel();
                Op(Ldnull); Put(result);
                Field(capture!); g.Emit(Brfalse,noCapture);
                ReserveOutput();
                g.MarkLabel(noCapture);
                if (plan.StreamFold)
                {
                    var buffered = g.DefineLabel();
                    Field(streaming!); g.Emit(Brfalse,buffered);
                    Get(source); N(plan.Capacity); Storage(typeof(byte));
                    Get(first!); Get(count); Get(result);
                    Op(Ldarg_0); g.Emit(Ldflda,folded!);
                    g.Emit(Call,stream!); g.Emit(Br,encoded);
                    g.MarkLabel(buffered);
                }
                Get(count); Storage(typeof(ulong)); Put(decoded);
                Get(source); N(plan.Capacity); Storage(typeof(byte));
                Get(first!); Get(decoded); Get(result);
            }
            else { ReserveOutput(); Get(source); Get(result); Get(count); }
            g.Emit(Call,encode); g.MarkLabel(encoded); Put(used);
            Slot(wires); Get(result); Op(Stelem_Ref);
            Slot(sizes); Get(used); Op(Stelem_I4);
            if (!plan.Split)
            {
                Field(readErrors); Put(stage);
                Get(count); Storage(typeof(ulong)); Put(decoded);
                Get(result); Get(used); Get(decoded); g.Emit(Call,decode);
            }
            Slot(items); Get(decoded); Op(Stelem_Ref);
            g.BeginCatchBlock(typeof(Exception));
            Put(error); Get(stage); Op(Ldarg_1); Get(error); Op(Stelem_Ref);
            g.EndExceptionBlock();
            Slot(ends); Clock(); Op(Stelem_I8);
            Op(Ret);
        }

        private void Schedule()
        {
            g = run.GetILGenerator();
            var total = Var<int>();
            var workers = Var<int>();
            var options = Var<ParallelOptions>();
            var sequential = g.DefineLabel();
            var join = g.DefineLabel();
            Op(Ldarg_2); N(Cap); Check(Ble_Un,"Worker limit");
            N(0); Put(total);
            var tasks = plan.Split ? Var<int>() : null;
            void Extent() { if (tasks != null) Get(tasks); else N(plan.Arity); }
            void AllocateSlots()
            {
                foreach (var f in new[] { wires,sizes,items,encodeErrors,readErrors,threads,starts,ends })
                {
                    Op(Ldarg_0); Extent(); g.Emit(Newarr,f.FieldType.GetElementType()!); g.Emit(Stfld,f);
                }
            }
            Op(Ldarg_0); N(plan.Arity); g.Emit(Newarr,typeof(byte[])); g.Emit(Stfld,inputs);
            if (!plan.Split) AllocateSlots();
            Loop(() => N(plan.Arity), i =>
            {
                var length = Var<int>();
                Field(inputs); Get(i); Op(Ldarg_1); Get(i); Op(Ldelem_Ref); Op(Stelem_Ref);
                Field(inputs); Get(i); Op(Ldelem_Ref); Op(Ldlen); Op(Conv_I4); Put(length);
                Get(length); N(plan.InputRows * plan.Stride); Check(Ble_Un,"Input page exceeds deployment bound");
                Get(total); Get(length); Op(Add); Put(total);
            });
            if (plan.Split)
            {
                Get(total); N(plan.Stride); Op(Rem); Check(Brfalse);
                Get(total); N(plan.Stride); Op(Div); N(plan.Grain-1); Op(Add); N(plan.Grain); Op(Div);
                // Above the parallel threshold provide at least one
                // range per available lane, but never create empty tasks.
                var small = g.DefineLabel();
                Get(total); N(Minimum); g.Emit(Blt,small);
                N(Cap); CallMethod(typeof(Math),"Max",typeof(int),typeof(int));
                Get(total); N(plan.Stride); Op(Div); CallMethod(typeof(Math),"Min",typeof(int),typeof(int));
                g.MarkLabel(small);
                N(1); CallMethod(typeof(Math),"Max",typeof(int),typeof(int));
                N(BatchPlan.MaxPartitions); CallMethod(typeof(Math),"Min",typeof(int),typeof(int));
                Put(tasks!);
                AllocateSlots();
            }
            Get(total); N(Minimum); g.Emit(Blt,sequential);
            Op(Ldarg_2); Put(workers);
            var explicitLimit = g.DefineLabel();
            Get(workers); g.Emit(Brtrue,explicitLimit);
            N(Cap); Put(workers);
            g.MarkLabel(explicitLimit);
            Get(workers); Extent(); CallMethod(typeof(Math),"Min",typeof(int),typeof(int));
            CallMethod(typeof(Environment),"get_ProcessorCount");
            CallMethod(typeof(Math),"Min",typeof(int),typeof(int)); Put(workers);
            Get(workers); N(1); g.Emit(Ble,sequential);
            g.Emit(Newobj,typeof(ParallelOptions).GetConstructor(Type.EmptyTypes)!); Put(options);
            Get(options); Get(workers); CallMethod(typeof(ParallelOptions),"set_MaxDegreeOfParallelism",typeof(int));
            N(0); Extent(); Get(options);
            Op(Ldarg_0); g.Emit(Ldftn,page);
            g.Emit(Newobj,typeof(Action<int>).GetConstructor([typeof(object),typeof(IntPtr)])!);
            CallMethod(typeof(Parallel),"For",typeof(int),typeof(int),typeof(ParallelOptions),typeof(Action<int>));
            Op(Pop); g.Emit(Br,join);
            g.MarkLabel(sequential);
            if (plan.StreamFold)
            {
                Op(Ldarg_0); N(1); g.Emit(Stfld,streaming!);
                var seed = new Values(this,plan.Main);
                if (plan.SeedUsesSize)
                {
                    var width = Var<int>();
                    Field(inputs); N(0); Op(Ldelem_Ref); g.Emit(Call,length!); Put(width);
                    seed.Bind(plan.SizeResult,width);
                }
                Op(Ldarg_0); seed.Load(plan.SeedSlot); g.Emit(Stfld,folded!);
            }
            Loop(TaskCount, i => { Op(Ldarg_0); Get(i); g.Emit(Call,page); });
            g.MarkLabel(join);
            if (plan.Split)
            {
                // Within a task the first fault terminates the loop.
                // Join in input order even if a later task finished first.
                Loop(TaskCount, i =>
                {
                    var ok = g.DefineLabel();
                    Field(encodeErrors); Get(i); Op(Ldelem_Ref); Op(Dup);
                    g.Emit(Brfalse,ok); Op(Throw); g.MarkLabel(ok); Op(Pop);
                });
            }
            Op(Ldarg_0); g.Emit(Call,calculate); Op(Ret);
        }

        // File adapter emitted as CIL. The clock surrounds one complete
        // call. File I/O and diagnostic output never enter that interval.
        private MethodBuilder Launcher()
        {
            var main = type.DefineMethod("Main",MethodAttributes.Public | MethodAttributes.Static,
                typeof(int),[typeof(string[])]);
            g = main.GetILGenerator();
            var data = Var<byte[][]>();
            var workers = Var<int>();
            var folder = Var<string>();
            var instance = g.DeclareLocal(type);
            var baseline = Var<long>();
            var start = Var<long>();
            var elapsed = Var<long>();
            var allocated = Var<long>();
            var hash = Var<ulong>();
            var exit = Var<int>();
            var perSecond = Var<long>();
            void F(FieldBuilder f) { Get(instance); g.Emit(Ldfld,f); }
            void Count()
            {
                if (plan.Split) { F(sizes); Op(Ldlen); Op(Conv_I4); }
                else N(plan.Arity);
            }
            void Text(string text) { g.Emit(Ldstr,text); CallMethod(typeof(Console),"Write",typeof(string)); }
            void Value(LocalBuilder l) { Get(l); CallMethod(typeof(Console),"Write",l.LocalType); Text(","); }
            void EndLine() => CallMethod(typeof(Console),"WriteLine");
            var finish = g.BeginExceptionBlock();
            Op(Ldarg_0); Op(Ldlen); Op(Conv_I4); N(plan.Arity+2);
            Check(Beq,"Usage: GiveBatch 0..4 OUTPUT_DIRECTORY|- PAGE...");
            Op(Ldarg_0); N(0); Op(Ldelem_Ref); CallMethod(typeof(int),"Parse",typeof(string)); Put(workers);
            Op(Ldarg_0); N(1); Op(Ldelem_Ref); Put(folder);
            N(plan.Arity); g.Emit(Newarr,typeof(byte[])); Put(data);
            Loop(() => N(plan.Arity), i =>
            {
                Get(data); Get(i); Op(Ldarg_0); Get(i); N(2); Op(Add); Op(Ldelem_Ref);
                Op(Dup); g.Emit(Newobj,typeof(FileInfo).GetConstructor([typeof(string)])!);
                g.Emit(Callvirt,typeof(FileInfo).GetProperty("Length")!.GetMethod!);
                U(plan.InputRows * plan.Stride); Check(Ble_Un,"Input page exceeds deployment bound");
                CallMethod(typeof(File),"ReadAllBytes",typeof(string)); Op(Stelem_Ref);
            });
            g.Emit(Ldsfld,typeof(Stopwatch).GetField("Frequency")!); Put(perSecond);
            void Execute(bool withOutput = false)
            {
                g.Emit(Newobj,ctor); Put(instance);
                if (withOutput && plan.Split)
                {
                    Get(instance); N(1); g.Emit(Stfld,capture!);
                }
                Get(instance); Get(data); Get(workers); g.Emit(Call,run); Put(hash);
            }
            var inspect = g.DefineLabel();
            Get(folder); g.Emit(Ldstr,"-"); CallMethod(typeof(string),"op_Equality",typeof(string),typeof(string));
            g.Emit(Brfalse,inspect);
            Execute();
            Loop(() => N(5), trial =>
            {
                N(1); Allocated(); Put(baseline);
                Clock(); Put(start);
                Execute();
                Clock(); Get(start); Op(Sub); Put(elapsed);
                N(1); Allocated(); Get(baseline); Op(Sub); Put(allocated);
                Value(trial); Value(hash); Value(elapsed); Value(perSecond); Value(allocated);
                Loop(Count, i =>
                {
                    foreach (var f in new[] {threads,starts,ends,sizes})
                    {
                        F(f); Get(i);
                        bool wide = f == starts || f == ends;
                        Op(wide ? Ldelem_I8 : Ldelem_I4);
                        CallMethod(typeof(Console),"Write",wide ? typeof(long) : typeof(int)); Text(",");
                    }
                });
                EndLine();
            });
            g.Emit(Leave,finish);
            g.MarkLabel(inspect);
            if (plan.Split)
            {
                var output = g.DefineLabel();
                Get(folder); g.Emit(Ldstr,"--checksum");
                CallMethod(typeof(string),"op_Equality",typeof(string),typeof(string));
                g.Emit(Brfalse,output);
                Execute();
                Get(hash); CallMethod(typeof(Console),"WriteLine",typeof(ulong));
                g.Emit(Leave,finish);
                g.MarkLabel(output);
            }
            Execute(true);
            Loop(() => N(plan.Arity), i =>
            {
                var file = Var<FileStream>();
                Get(folder); g.Emit(Ldloca,i); CallMethod(typeof(int),"ToString");
                CallMethod(typeof(Path),"Combine",typeof(string),typeof(string));
                N((int)FileMode.CreateNew);
                g.Emit(Newobj,typeof(FileStream).GetConstructor([typeof(string),typeof(FileMode)])!);
                Put(file);
                g.BeginExceptionBlock();
                void Write(LocalBuilder index)
                {
                    Get(file); F(wires); Get(index); Op(Ldelem_Ref); N(0); F(sizes); Get(index); Op(Ldelem_I4);
                    g.Emit(Callvirt,typeof(Stream).GetMethod("Write",[typeof(byte[]),typeof(int),typeof(int)])!);
                }
                if (plan.Split) Loop(Count, Write); else Write(i);
                g.BeginFinallyBlock();
                Get(file); g.Emit(Callvirt,typeof(IDisposable).GetMethod("Dispose")!);
                g.EndExceptionBlock();
            });
            Get(hash); CallMethod(typeof(Console),"WriteLine",typeof(ulong));
            g.BeginCatchBlock(typeof(OverflowException));
            Op(Pop);
            Text("Overflow"); EndLine();
            N(1); Put(exit);
            g.BeginCatchBlock(typeof(Exception));
            g.Emit(Callvirt,typeof(Exception).GetProperty("Message")!.GetMethod!);
            CallMethod(typeof(Console),"WriteLine",typeof(string));
            N(1); Put(exit);
            g.EndExceptionBlock();
            Get(exit); Op(Ret);
            return main;
        }

        internal MethodBuilder Build()
        {
            Encoder();
            if (plan.StreamFold) Encoder(true);
            if (length != null) Width();
            Decoder();
            Reduction();
            Page();
            Schedule();
            return Launcher();
        }
    }
}
