// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using System.Runtime.Intrinsics;
using Block = System.Runtime.Intrinsics.Vector128<int>;
using Monad.Computation;
using Term = Monad.Computation.GroupedRows.Term;
using static System.Reflection.Emit.OpCodes;

namespace Monad.Library;

public static partial class Cil
{
    private const int ProbeRows = 64, MinimumHits = 8;

    private static byte[] EmitGroups(GroupedRows plan)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("GiveArrays")
            { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var api = assembly.DefineDynamicModule("GiveArrays.dll").DefineType("Give.Generated.Arrays",
            TypeAttributes.Public | TypeAttributes.Sealed, Contract(typeof(object)));
        ArrayEmitter.Groups(api,plan);
        api.CreateType();
        return Serialize(assembly);
    }

    private static void PublishGroups(EntryPackage package, byte[] bytes, string output)
    {
        var plan = new GroupedRows(package);
        var image = EmitGroups(plan);
        var api = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "give.byte-transform.v1", assembly = "GiveArrays", type = "Give.Generated.Arrays",
            method = "Run", entry = package.Exports.Single(), inputs = 1, input = "byte[][]", output = "bytes",
            maxBytes = Monad.Runtime.Library.MaxUnits, keys = plan.Groups, scans = 0,
            groupedReduction = new {
                keyReuseProbeRows = ProbeRows, minimumHits = MinimumHits, vectorBlocks = plan.Fields.Count/Block.Count,
                packedLittleEndian = plan.Packed, rowBytes = plan.Stride, resultBytesPerKey = plan.Output.Count,
                privateBytesPerWorker = plan.Groups*plan.Fields.Count*sizeof(int),
                aggregates = plan.Fields.Select(f=>new {operation=f.Operation, maximum=f.Maximum})
            },
            partition = new { method = "RunScheduled", maximumWorkers = ArrayEmitter.MaxWorkers,
                phases = new[] {"private-groups","merge-and-encode"},
                triggerBytes = ArrayEmitter.Floor, order = "ascending-key" },
            planSha256 = ReplayFiles.Hash(bytes), assemblySha256 = ReplayFiles.Hash(image)
        });
        Program.Publish(output,"GiveArrays",image,null,api,null);
    }

    private sealed partial class ArrayEmitter
    {
        internal static void Groups(TypeBuilder api, GroupedRows plan)
        {
            var run = api.DefineMethod("Run",MethodAttributes.Public | MethodAttributes.Static,typeof(int),
                [typeof(byte[][]),typeof(byte[]).MakeByRefType()]);
            var scheduled = api.DefineMethod("RunScheduled",MethodAttributes.Public | MethodAttributes.Static,
                typeof(int),[typeof(byte[][]),typeof(byte[]).MakeByRefType(),typeof(int),typeof(long[])]);
            foreach (var fn in new[]{run,scheduled}) fn.DefineParameter(2,ParameterAttributes.Out,"result");
            var g = run.GetILGenerator();
            g.Emit(Ldarg_0); g.Emit(Ldarg_1); g.Emit(Ldc_I4_0); g.Emit(Ldnull);
            g.Emit(OpCodes.Call,scheduled); g.Emit(Ret);

            var fields = new StreamFields(api,true);
            var ctor = api.DefineDefaultConstructor(MethodAttributes.Private);
            var job = api.DefineMethod("Process",MethodAttributes.Private,typeof(void),[typeof(int)]);
            var join = BuildQueue(api,job,[],out var degree,fields.Source,fields.Buffer,fields.Trace);
            var finish = api.DefineMethod("Finish",LocalMethod,typeof(byte[]),[typeof(int[][])]);
            var workerBody=job.GetILGenerator();
            var finishBody=finish.GetILGenerator();
            new ArrayEmitter(workerBody,[]).GroupWorker(fields,degree,plan);
            new ArrayEmitter(finishBody,[]).FinishGroups(plan);
            if (workerBody.ILOffset<=2048) MarkKernel(job);
            if (finishBody.ILOffset<=2048) MarkKernel(finish);
            new ArrayEmitter(scheduled.GetILGenerator(),[]).StreamRun(History(api),ctor,job,join,finish,
                fields,degree,groups:plan);
        }

        // One cache per straight-line row body. Identical expressions across
        // fields share a local. Every iteration assigns it before the first use.
        private Action<Term> GroupExpression(LocalBuilder data, LocalBuilder origin, LocalBuilder? row = null)
        {
            var saved = new Dictionary<Term,LocalBuilder>();
            void Emit(Term expr)
            {
                if (expr.Op=="Const") { Number(expr.Number); return; }
                if (saved.TryGetValue(expr,out var cached)) { Get(cached); return; }
                if (expr.Op=="Load" && row!=null)
                {
                    Get(row); AdvanceField(typeof(byte), expr.Number); il.Emit(Ldind_U1);
                }
                else if (expr.Op=="Result")
                {
                    Get(data); Get(origin);
                    if (expr.Number!=0) { Number(expr.Number); il.Emit(OpCodes.Add); }
                    il.Emit(Ldelem_I4);
                }
                else
                {
                    Emit(expr.Args[0]); Emit(expr.Args[1]);
                    il.Emit(expr.Op switch {
                        "Add"=>OpCodes.Add, "Mul"=>Mul, "BitAnd"=>And, "BitOr"=>Or, "BitXor"=>Xor,
                        "Div"=>Div, "Mod"=>Rem, _=>throw new InvalidDataException(expr.Op)
                    });
                }
                var value=il.DeclareLocal(typeof(int));
                saved.Add(expr,value); il.Emit(Dup); Set(value);
            }
            return Emit;
        }

        private void AdvanceField(Type element, int offset)
        {
            if (offset==0) return;
            Number(offset);
            il.Emit(OpCodes.Call,typeof(System.Runtime.CompilerServices.Unsafe).GetMethods().Single(m =>
                m.Name=="Add" && m.IsGenericMethodDefinition && m.ReturnType.IsByRef &&
                m.GetParameters() is [_,var n] && n.ParameterType==typeof(int)).MakeGenericMethod(element));
        }

        private void CombineField(string operation)
        {
            if (operation=="sum") { il.Emit(OpCodes.Add); return; }
            // Both operands are nonnegative signed ints. Their difference
            // fits even when one is zero and the other is Int32.MaxValue.
            var next=il.DeclareLocal(typeof(int));
            Set(next); il.Emit(Dup); Get(next); il.Emit(Sub);
            il.Emit(Dup); Number(31); il.Emit(Shr);
            if (operation=="min") il.Emit(Not);
            il.Emit(And); il.Emit(Sub);
        }

        // Consecutive independent fields form a vector even for unrelated
        // reductions. Select the matching result per lane. Unused lanes of
        // wrapping vector adds are discarded, never observed.
        private void MergeBlock(GroupedRows plan, int first)
        {
            var a=il.DeclareLocal(typeof(Block));
            var b=il.DeclareLocal(typeof(Block));
            Set(b); Set(a);
            var operators=plan.Fields.GetRange(first,4).Select(f=>f.Operation).ToArray();
            var ops=operators.Distinct().ToArray();
            void Apply(string op)
            {
                Get(a); Get(b);
                Vector<int>(op switch { "sum"=>"Add", "max"=>"Max", _=>"Min" },typeof(Block),typeof(Block));
            }
            Apply(ops[0]);
            foreach (string op in ops.Skip(1))
            {
                var prior=il.DeclareLocal(typeof(Block)); Set(prior);
                foreach (string flag in operators) Number(flag==op ? -1 : 0);
                Call(typeof(Vector128),"Create",typeof(int),typeof(int),typeof(int),typeof(int));
                Apply(op); Get(prior);
                Vector<int>("ConditionalSelect",typeof(Block),typeof(Block),typeof(Block));
            }
        }

        private void GroupWorker(StreamFields fields, FieldInfo degree, GroupedRows plan)
        {
            void Field(FieldInfo f) { il.Emit(Ldarg_0); il.Emit(Ldfld,f); }
            void Trace() => Field(fields.Trace);
            void Part() => il.Emit(Ldarg_1);
            Stamp(Trace,Part,0); Stamp(Trace,Part,1);
            int width=plan.Fields.Count;
            var src=il.DeclareLocal(typeof(byte[]));
            var sums=il.DeclareLocal(typeof(int[]));
            var stop=il.DeclareLocal(typeof(int));
            Field(fields.Source); Set(src);
            Number(plan.Groups*width); il.Emit(Newarr,typeof(int)); Set(sums);
            void Offset(bool end)
            {
                Get(src); il.Emit(Ldlen); il.Emit(Conv_I4); Number(plan.Stride); il.Emit(Div);
                Part(); if (end) { Number(1); il.Emit(OpCodes.Add); }
                il.Emit(Mul); Field(degree); il.Emit(Div); Number(plan.Stride); il.Emit(Mul);
            }
            Offset(false); Set(index); Offset(true); Set(stop);
            var row=il.DeclareLocal(typeof(byte).MakeByRefType());
            var group=il.DeclareLocal(typeof(int).MakeByRefType());
            // Split each record into independent vector blocks and a scalar
            // tail. Keep the current record in locals across repeated keys.
            var sets=new List<(int Offset,bool Wide,LocalBuilder Value)>();
            for (int i=0; i<width;)
            {
                bool wide=width-i>=Block.Count;
                sets.Add((i,wide,il.DeclareLocal(wide ? typeof(Block) : typeof(int))));
                i+=wide ? Block.Count : 1;
            }
            var key=il.DeclareLocal(typeof(int));
            var misses=il.DeclareLocal(typeof(int));
            var cutoff=il.DeclareLocal(typeof(int));
            Number(-1); Set(key);
            Number(0); Set(misses);
            Get(index); Number(plan.Stride*ProbeRows); il.Emit(OpCodes.Add); Set(cutoff);
            void Address(int field) { Get(group); AdvanceField(typeof(int),field); }
            void Load(int field,bool wide)
            {
                Address(field);
                if (wide) Vector<int>("LoadUnsafe",typeof(int).MakeByRefType());
                else il.Emit(Ldind_I4);
            }
            void Store(int field,bool wide,LocalBuilder value)
            {
                if (wide)
                {
                    Get(value); Address(field);
                    Vector<int>("StoreUnsafe",typeof(Block),typeof(int).MakeByRefType());
                }
                else { Address(field); Get(value); il.Emit(Stind_I4); }
            }
            void Flush()
            {
                var empty=il.DefineLabel();
                Get(key); Number(0); il.Emit(Blt,empty);
                foreach (var (i,wide,value) in sets) Store(i,wide,value);
                il.MarkLabel(empty);
            }
            void Position()
            {
                Get(sums); Get(item); il.Emit(Ldelema,typeof(int)); Set(group);
            }
            var direct=il.DefineLabel(); var done=il.DefineLabel();
            void Traverse(bool keep)
            {
                var emit=GroupExpression(src,index,row);
                var test=il.DefineLabel(); var again=il.DefineLabel();
                il.Emit(Br,test); il.MarkLabel(again);
                // The stride proof bounds all byte loads. The key proof
                // covers the complete record, including vector loads/stores.
                Get(src); Get(index); il.Emit(Ldelema,typeof(byte)); Set(row);
                emit(plan.Key); Number(width); il.Emit(Mul); Set(item);
                if (keep)
                {
                    var hit=il.DefineLabel();
                    Get(item); Get(key); il.Emit(Beq,hit);
                    Get(misses); Number(1); il.Emit(OpCodes.Add); Set(misses);
                    Flush(); Position(); Get(item); Set(key);
                    foreach (var (i,wide,value) in sets) { Load(i,wide); Set(value); }
                    il.MarkLabel(hit);
                }
                else Position();
                foreach (var (i,wide,value) in sets)
                {
                    if (keep) Get(value); else Load(i,wide);
                    if (wide)
                    {
                        for (int j=0;j<Block.Count;j++) emit(plan.Fields[i+j].Value);
                        Call(typeof(Vector128),"Create",typeof(int),typeof(int),typeof(int),typeof(int));
                        MergeBlock(plan,i);
                    }
                    else { emit(plan.Fields[i].Value); CombineField(plan.Fields[i].Operation); }
                    Set(value);
                    if (!keep) Store(i,wide,value);
                }
                Get(index); Number(plan.Stride); il.Emit(OpCodes.Add); Set(index);
                if (keep)
                {
                    // Use the first 64 real rows. With fewer than eight hits
                    // flush once and continue directly at the next row. No
                    // rescan, re-execution or speculative access to later rows.
                    Get(index); Get(cutoff); il.Emit(Bne_Un,test);
                    Get(misses); Number(ProbeRows-MinimumHits); il.Emit(Bgt,direct);
                }
                il.MarkLabel(test); Get(index); Get(stop); il.Emit(Blt,again);
            }
            Traverse(true); Flush(); il.Emit(Br,done);
            il.MarkLabel(direct); Flush(); Traverse(false);
            il.MarkLabel(done);
            Field(fields.Buffer); Part(); Get(sums); il.Emit(Stelem_Ref);
            Stamp(Trace,Part,2); il.Emit(Ret);
        }

        private void FinishGroups(GroupedRows plan)
        {
            int width=plan.Fields.Count;
            var total=il.DeclareLocal(typeof(int[]));
            var part=il.DeclareLocal(typeof(int[]));
            var worker=il.DeclareLocal(typeof(int));
            var limit=il.DeclareLocal(typeof(int));
            var output=il.DeclareLocal(typeof(byte[]));
            il.Emit(Ldarg_0); Number(0); il.Emit(Ldelem_Ref); Set(total);
            Number(plan.Groups); Set(limit); Number(1); Set(worker);
            var test=il.DefineLabel(); var merge=il.DefineLabel();
            il.Emit(Br,test); il.MarkLabel(merge);
            il.Emit(Ldarg_0); Get(worker); il.Emit(Ldelem_Ref); Set(part);
            Loop(limit,() =>
            {
                Get(index); Number(width); il.Emit(Mul); Set(item);
                for (int i=0;i<width;i++)
                {
                    if (width-i>=4)
                    {
                        void Address(LocalBuilder array)
                        {
                            Get(array); Get(item); Number(i); il.Emit(OpCodes.Add); il.Emit(Ldelema,typeof(int));
                        }
                        Address(total); Vector<int>("LoadUnsafe",typeof(int).MakeByRefType());
                        Address(part); Vector<int>("LoadUnsafe",typeof(int).MakeByRefType());
                        MergeBlock(plan,i);
                        Address(total); Vector<int>("StoreUnsafe",typeof(Block),typeof(int).MakeByRefType());
                        i+=3;
                        continue;
                    }
                    Get(total); Get(item); Number(i); il.Emit(OpCodes.Add); il.Emit(Ldelema,typeof(int));
                    il.Emit(Dup); il.Emit(Ldind_I4);
                    Get(part); Get(item); Number(i); il.Emit(OpCodes.Add); il.Emit(Ldelem_I4);
                    CombineField(plan.Fields[i].Operation); il.Emit(Stind_I4);
                }
            });
            Get(worker); Number(1); il.Emit(OpCodes.Add); Set(worker);
            il.MarkLabel(test); Get(worker); il.Emit(Ldarg_0); il.Emit(Ldlen); il.Emit(Conv_I4); il.Emit(Blt,merge);
            Number(plan.Groups*plan.Output.Count); il.Emit(Newarr,typeof(byte)); Set(output);
            if (plan.Packed)
            {
                // A matching little-endian projection is already contiguous.
                // Keep the original expression on other byte orders.
                var general=il.DefineLabel();
                il.Emit(Ldsfld,typeof(BitConverter).GetField(nameof(BitConverter.IsLittleEndian))!);
                il.Emit(Brfalse,general);
                Get(total); Number(0); Get(output); Number(0); Number(plan.Groups*plan.Output.Count);
                Call(typeof(Buffer),nameof(Buffer.BlockCopy),typeof(Array),typeof(int),typeof(Array),typeof(int),typeof(int));
                Get(output); il.Emit(Ret); il.MarkLabel(general);
            }
            var emit=GroupExpression(total,item);
            Loop(limit,() =>
            {
                Get(index); Number(width); il.Emit(Mul); Set(item);
                for (int i=0;i<plan.Output.Count;i++)
                {
                    Get(output); Get(index); Number(plan.Output.Count); il.Emit(Mul); Number(i); il.Emit(OpCodes.Add);
                    emit(plan.Output[i]); il.Emit(Stelem_I1);
                }
            });
            Get(output); il.Emit(Ret);
        }
    }
}
