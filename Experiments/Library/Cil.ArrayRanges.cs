// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;
using LoopValue = Monad.Library.ArrayLoops.Node;
using MemoryOrder = System.Threading.Volatile;
using static System.Reflection.Emit.OpCodes;

namespace Monad.Library;

public static partial class Cil
{
    private sealed partial class ArrayEmitter
    {
        internal const int MaxWorkers = 4;
        private const MethodAttributes LocalMethod = MethodAttributes.Static | MethodAttributes.Private;

        // Keep the single-call ABI. The extra entry is for forced comparisons
        // and optional per-range observations, never user-provided offsets.
        internal static void BuildSchedule(TypeBuilder api, MethodBuilder run, LoopValue sum, LoopValue last,
            Dictionary<LoopValue, ArrayVectorization.Decision> plans)
        {
            MethodBuilder Kernel(bool count)
            {
                var fn = api.DefineMethod(count ? "CountedRange" : "Range", LocalMethod, typeof(long),
                    [typeof(byte[]), typeof(int), typeof(int)]);
                new ArrayEmitter(KernelBody(fn), plans).BuildRange(sum, last, count);
                return fn;
            }
            var range = Kernel(false);
            var counted = last.Direct || last.Stages()[0].Filter == null ? null : Kernel(true);
            var scheduled = api.DefineMethod("RunScheduled", MethodAttributes.Public | MethodAttributes.Static,
                typeof(int), [typeof(byte[][]), typeof(int).MakeByRefType(), typeof(int), typeof(long[])]);
            scheduled.DefineParameter(2, ParameterAttributes.Out, "result");
            var entry = run.GetILGenerator();
            entry.Emit(Ldarg_0); entry.Emit(Ldarg_1); entry.Emit(Ldc_I4_0); entry.Emit(Ldnull);
            entry.Emit(OpCodes.Call, scheduled); entry.Emit(Ret);

            // One context per parallel invocation. Nothing references input
            // after the bounded join. Workers never modify a common subtotal.
            var ctor = api.DefineDefaultConstructor(MethodAttributes.Private);
            var data = api.DefineField("data", typeof(byte[]), FieldAttributes.Private);
            var parts = api.DefineField("parts", typeof(long[]), FieldAttributes.Private);
            var observations = api.DefineField("observations", typeof(long[]), FieldAttributes.Private);
            var job = api.DefineMethod("Process", MethodAttributes.Private, typeof(void), [typeof(int)]);
            var join = BuildQueue(api, job, plans, out _, data, parts, observations);
            var worker = new ArrayEmitter(job.GetILGenerator(), plans);
            worker.Worker(range, counted, data, parts, observations);
            new ArrayEmitter(scheduled.GetILGenerator(), plans).Dispatch(History(api), sum.Args[1].Number, last.Capacity,
                range, counted, ctor, data, parts, observations, join);
        }

        // A bounded number of the runtime pool's threads can join the caller.
        // A late callback sees all ranges claimed and touches no caller memory.
        private static MethodBuilder BuildQueue(TypeBuilder api, MethodBuilder job,
            Dictionary<LoopValue, ArrayVectorization.Decision> plans, out FieldBuilder degree, params FieldBuilder[] release)
        {
            api.AddInterfaceImplementation(typeof(IThreadPoolWorkItem));
            degree = api.DefineField("degree", typeof(int), FieldAttributes.Private);
            var next = api.DefineField("next", typeof(int), FieldAttributes.Private);
            var complete = api.DefineField("complete", typeof(int), FieldAttributes.Private);
            var parked = api.DefineField("parked", typeof(int), FieldAttributes.Private);
            var error = api.DefineField("failure", typeof(Exception), FieldAttributes.Private);
            var pending = api.DefineField("pending", typeof(int), FieldAttributes.Private | FieldAttributes.Static);
            var take = api.DefineMethod("Drain", MethodAttributes.Private, typeof(void), Type.EmptyTypes);
            var execute = api.DefineMethod("Execute", MethodAttributes.Private | MethodAttributes.Virtual |
                MethodAttributes.Final | MethodAttributes.NewSlot, typeof(void), Type.EmptyTypes);
            api.DefineMethodOverride(execute, typeof(IThreadPoolWorkItem).GetMethod("Execute")!);
            var join = api.DefineMethod("Join", MethodAttributes.Private, typeof(void), [typeof(int)]);
            new ArrayEmitter(take.GetILGenerator(), plans).Drain(job, degree, next, complete, parked, error);
            new ArrayEmitter(join.GetILGenerator(), plans).Queue(take, degree, pending, complete, parked, error, release);
            var g = execute.GetILGenerator();
            g.Emit(Ldarg_0); g.Emit(OpCodes.Call, take);
            g.Emit(Ldsflda, pending);
            g.Emit(OpCodes.Call, typeof(Interlocked).GetMethod(nameof(Interlocked.Decrement), [typeof(int).MakeByRefType()])!);
            g.Emit(Pop); g.Emit(Ret);
            return join;
        }

        private void Drain(MethodBuilder job, FieldBuilder degree, FieldBuilder next,
            FieldBuilder complete, FieldBuilder parked, FieldBuilder error)
        {
            var byRef = typeof(int).MakeByRefType();
            var fault = il.DeclareLocal(typeof(Exception));
            var claim = il.DefineLabel(); var done = il.DefineLabel();
            il.MarkLabel(claim);
            il.Emit(Ldarg_0); il.Emit(Ldflda, next); Call(typeof(Interlocked), nameof(Interlocked.Increment), byRef);
            Set(index); Get(index); il.Emit(Ldarg_0); il.Emit(Ldfld, degree); il.Emit(Bgt, done);
            il.BeginExceptionBlock();
            il.Emit(Ldarg_0); Get(index); Number(1); il.Emit(Sub); il.Emit(OpCodes.Call, job);
            il.BeginCatchBlock(typeof(Exception));
            Set(fault); il.Emit(Ldarg_0); Get(fault); il.Emit(Stfld, error);
            il.EndExceptionBlock();
            il.Emit(Ldarg_0); il.Emit(Ldflda, complete); Call(typeof(Interlocked), nameof(Interlocked.Increment), byRef);
            il.Emit(Ldarg_0); il.Emit(Ldfld, degree); il.Emit(Bne_Un, claim);
            il.Emit(Ldarg_0); il.Emit(Ldflda, parked); Call(typeof(MemoryOrder), nameof(MemoryOrder.Read), byRef);
            il.Emit(Brfalse, done);
            // Wake only a parked caller. Entering the same monitor closes
            // the gap between the final check and Monitor.Wait.
            il.Emit(Ldarg_0); Call(typeof(Monitor), nameof(Monitor.Enter), typeof(object));
            il.Emit(Ldarg_0); Call(typeof(Monitor), nameof(Monitor.Pulse), typeof(object));
            il.Emit(Ldarg_0); Call(typeof(Monitor), nameof(Monitor.Exit), typeof(object));
            il.MarkLabel(done); il.Emit(Ret);
        }

        private void Queue(MethodBuilder take, FieldBuilder degree, FieldBuilder pending, FieldBuilder complete,
            FieldBuilder parked, FieldBuilder error, params FieldBuilder[] release)
        {
            var byRef = typeof(int).MakeByRefType();
            var wait = il.DeclareLocal(typeof(SpinWait));
            var queued = il.DeclareLocal(typeof(bool));
            var fault = il.DeclareLocal(typeof(Exception));
            var locked = il.DeclareLocal(typeof(bool));
            void RememberFailure()
            {
                Set(fault); il.Emit(Ldarg_0); Get(fault); il.Emit(Stfld, error);
            }
            var issue = il.DefineLabel(); var stop = il.DefineLabel(); var undo = il.DefineLabel();
            var check = il.DefineLabel(); var joined = il.DefineLabel(); var done = il.DefineLabel();
            il.Emit(Ldarg_0); il.Emit(Ldarg_1); il.Emit(Stfld, degree);
            Number(1); Set(index);
            il.MarkLabel(issue);
            il.Emit(Ldsflda, pending); Call(typeof(Interlocked), nameof(Interlocked.Increment), byRef);
            Number(MaxWorkers-1); il.Emit(Bgt, undo);
            // No ambient ExecutionContext or user callback participates in
            // a pure kernel. If admission throws, still drain previous claims.
            il.BeginExceptionBlock();
            il.Emit(Ldarg_0); Number(0);
            Call(typeof(ThreadPool), nameof(ThreadPool.UnsafeQueueUserWorkItem), typeof(IThreadPoolWorkItem), typeof(bool));
            Set(queued);
            il.BeginCatchBlock(typeof(Exception));
            RememberFailure(); Number(0); Set(queued);
            il.EndExceptionBlock();
            Get(queued); il.Emit(Brfalse, undo);
            Get(index); Number(1); il.Emit(OpCodes.Add); Set(index);
            Get(index); il.Emit(Ldarg_1); il.Emit(Blt, issue); il.Emit(Br, stop);
            il.MarkLabel(undo);
            il.Emit(Ldsflda, pending); Call(typeof(Interlocked), nameof(Interlocked.Decrement), byRef); il.Emit(Pop);
            il.MarkLabel(stop);
            il.Emit(Ldarg_0); il.Emit(OpCodes.Call, take);
            // Spin only briefly. A millisecond sleep can cost more than
            // hundreds of ranges. Park until the last worker signals instead.
            var park = il.DefineLabel();
            void Completed(Label target)
            {
                il.Emit(Ldarg_0); il.Emit(Ldflda, complete);
                Call(typeof(MemoryOrder), nameof(MemoryOrder.Read), byRef);
                il.Emit(Ldarg_1); il.Emit(Beq, target);
            }
            il.MarkLabel(check);
            Completed(joined);
            il.BeginExceptionBlock();
            il.Emit(Ldloca, wait); Call(typeof(SpinWait), "get_Count"); Number(192); il.Emit(Bge, park);
            il.Emit(Ldloca, wait); Number(-1); Call(typeof(SpinWait), nameof(SpinWait.SpinOnce), typeof(int));
            il.Emit(Leave, check);
            il.MarkLabel(park);
            Number(0); Set(locked);
            il.BeginExceptionBlock();
            il.Emit(Ldarg_0); il.Emit(Ldloca, locked);
            Call(typeof(Monitor), nameof(Monitor.Enter), typeof(object), typeof(bool).MakeByRefType());
            // Publish intent before rechecking completion. The interlocked
            // update pairs with the worker's final completion increment.
            il.Emit(Ldarg_0); il.Emit(Ldflda, parked); Number(1);
            Call(typeof(Interlocked), nameof(Interlocked.Exchange), byRef, typeof(int)); il.Emit(Pop);
            var unlock = il.DefineLabel();
            Completed(unlock);
            il.Emit(Ldarg_0); Call(typeof(Monitor), nameof(Monitor.Wait), typeof(object)); il.Emit(Pop);
            il.MarkLabel(unlock);
            il.BeginFinallyBlock();
            var released = il.DefineLabel();
            Get(locked); il.Emit(Brfalse, released);
            il.Emit(Ldarg_0); Call(typeof(Monitor), nameof(Monitor.Exit), typeof(object));
            il.MarkLabel(released);
            il.EndExceptionBlock();
            il.BeginCatchBlock(typeof(ThreadInterruptedException));
            RememberFailure();
            il.EndExceptionBlock();
            il.Emit(Br, check);
            il.MarkLabel(joined);
            foreach (var field in release) { il.Emit(Ldarg_0); il.Emit(Ldnull); il.Emit(Stfld, field); }
            il.Emit(Ldarg_0); il.Emit(Ldfld, error); il.Emit(Brfalse, done);
            il.Emit(Ldarg_0); il.Emit(Ldfld, error); il.Emit(Throw);
            il.MarkLabel(done); il.Emit(Ret);
        }


        // Pack a uint subtotal and the first filter's cardinality separately.
        // On an over-capacity input even a wrapped subtotal is discarded.
        // For every successful input the existing lane and sum bounds apply.
        private void BuildRange(LoopValue sum, LoopValue last, bool count)
        {
            var end = il.DeclareLocal(typeof(int));
            var total = il.DeclareLocal(typeof(int));
            var accepted = count ? il.DeclareLocal(typeof(int)) : null;
            buffers.Add(il.DeclareLocal(typeof(byte[])));
            il.Emit(Ldarg_0); Set(buffers[0]);
            il.Emit(Ldarg_1); Set(index);
            il.Emit(Ldarg_2); Set(end);
            Number(0); Set(total);
            if (accepted != null) { Number(0); Set(accepted); }
            VectorPrefix(last, sum.Args[2], end, total, range: true, accepted);
            StreamTail(last.Stages(), end, total, accepted, true, false);
            Get(total); il.Emit(Conv_U8);
            if (accepted != null)
            {
                Get(accepted); il.Emit(Conv_U8); Number(32); il.Emit(Shl); il.Emit(Or);
            }
            il.Emit(Ret);
        }

        private void Stamp(Action trace, Action part, int field)
        {
            var skip = il.DefineLabel();
            trace(); il.Emit(Brfalse, skip);
            trace(); part(); Number(3); il.Emit(Mul); Number(field); il.Emit(OpCodes.Add);
            if (field == 0)
            {
                Call(typeof(Environment), "get_CurrentManagedThreadId"); il.Emit(Conv_I8);
            }
            else Call(typeof(Stopwatch), nameof(Stopwatch.GetTimestamp));
            il.Emit(Stelem_I8);
            il.MarkLabel(skip);
        }

        private void InvokeRange(MethodBuilder range, MethodBuilder? counted, Action length, Action args)
        {
            if (counted == null) { args(); il.Emit(OpCodes.Call, range); return; }
            var small = il.DefineLabel(); var done = il.DefineLabel();
            length(); Number(ColumnOperation.Capacity("int")); il.Emit(Ble, small);
            args(); il.Emit(OpCodes.Call, counted); il.Emit(Br, done);
            il.MarkLabel(small); args(); il.Emit(OpCodes.Call, range);
            il.MarkLabel(done);
        }

        private void Worker(MethodBuilder range, MethodBuilder? counted, FieldBuilder data,
            FieldBuilder parts, FieldBuilder observations)
        {
            void Field(FieldInfo f) { il.Emit(Ldarg_0); il.Emit(Ldfld, f); }
            void Size() { Field(data); il.Emit(Ldlen); il.Emit(Conv_I4); }
            void Trace() => Field(observations);
            void Part() => il.Emit(Ldarg_1);
            var length = il.DeclareLocal(typeof(int));
            Size(); Set(length);
            // Split whole vector blocks proportionally. Only the final
            // range owns the scalar tail. The byte input limit bounds i*n.
            void Boundary(bool end)
            {
                Get(length); Part();
                if (end) { Number(1); il.Emit(OpCodes.Add); }
                il.Emit(Mul); Field(parts); il.Emit(Ldlen); il.Emit(Conv_I4); il.Emit(Div);
                Number(-16); il.Emit(And);
            }
            Stamp(Trace, Part, 0); Stamp(Trace, Part, 1);
            Field(parts); Part();
            InvokeRange(range, counted, () => Get(length), () =>
            {
                Field(data); Boundary(false);
                var tail = il.DefineLabel(); var done = il.DefineLabel();
                Part(); Number(1); il.Emit(OpCodes.Add); Field(parts); il.Emit(Ldlen); il.Emit(Conv_I4);
                il.Emit(Beq, tail); Boundary(true); il.Emit(Br, done);
                il.MarkLabel(tail); Get(length); il.MarkLabel(done);
            });
            il.Emit(Stelem_I8);
            Stamp(Trace, Part, 2); il.Emit(Ret);
        }

        // Each band holds one decision, an atomic sequence number and costs
        // grouped by worker count. No caller data survives the join. A caller
        // racing an unfinished sample stays single-threaded without waiting.
        internal const int Floor = 32768, Trials = 3, Warm = 2, Prime = 6, Margin = 10, MinimumMicros = 6;
        internal static readonly int[] Bands = [Floor, 65536, 131072, ColumnOperation.Capacity("int") + 1, 524288];
        // A gap suppresses dispatch for this invocation only. Preserve the
        // measured choice for the next burst. A cheap stream earns a trial
        // after more calls. Neither policy changes eligibility or results.
        internal const int IdleMillis = 10, Defer = 24, HintPrime = 2;
        private const int LastStart = 2 + MaxWorkers * Trials, Policy = LastStart + 1, Slots = Policy + 1;
        private const int Full = -2, Delayed = -1; // Positive policy = candidate degree.
        private const int Hints = 2; // Uncounted and capacity-counting loops have different costs.

        private static FieldBuilder History(TypeBuilder api)
        {
            var history = api.DefineField("costs", typeof(long[]),
                FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly);
            var init = api.DefineTypeInitializer().GetILGenerator();
            init.Emit(Ldc_I4, Slots * Bands.Length + Hints);
            init.Emit(Newarr, typeof(long)); init.Emit(Stsfld, history); init.Emit(Ret);
            return history;
        }

        private void Choose(FieldBuilder history, LocalBuilder length, LocalBuilder workers,
            LocalBuilder sample, LocalBuilder started, Label single, Label ready)
        {
            var band = il.DeclareLocal(typeof(int));
            var ticket = il.DeclareLocal(typeof(long));
            var limit = il.DeclareLocal(typeof(int));
            var round = il.DeclareLocal(typeof(int));
            var best = il.DeclareLocal(typeof(long));
            var byRef = typeof(long).MakeByRefType();
            void Cell(int delta)
            {
                il.Emit(Ldsfld, history); Get(band); Number(delta); il.Emit(OpCodes.Add);
                il.Emit(Ldelema, typeof(long));
            }
            void HintCell()
            {
                il.Emit(Ldsfld, history); Number(Slots * Bands.Length);
                Get(length); Number(ColumnOperation.Capacity("int")); il.Emit(Cgt); il.Emit(OpCodes.Add);
                il.Emit(Ldelema, typeof(long));
            }
            Get(length); Number(Floor); il.Emit(Blt, single);
            Call(typeof(Environment), "get_ProcessorCount"); Number(MaxWorkers);
            Call(typeof(Math), nameof(Math.Min), typeof(int), typeof(int)); Set(limit);
            Get(limit); Number(1); il.Emit(Ble, single);
            Number(0);
            foreach (int boundary in Bands.Skip(1))
            {
                Get(length); Number(boundary - 1); il.Emit(Cgt); il.Emit(OpCodes.Add);
            }
            Number(Slots); il.Emit(Mul); Set(band);
            // Use one timestamp per band. Concurrent starts can race, so
            // a negative gap is harmless and counts as nearby work.
            var now = il.DeclareLocal(typeof(long));
            var recent = il.DefineLabel();
            Call(typeof(Stopwatch), nameof(Stopwatch.GetTimestamp)); Set(now);
            Cell(LastStart); Get(now); Call(typeof(Interlocked), nameof(Interlocked.Exchange), byRef, typeof(long));
            Set(ticket); Get(ticket); il.Emit(Brfalse, recent);
            Get(now); Get(ticket); il.Emit(Sub);
            il.Emit(Ldsfld, typeof(Stopwatch).GetField(nameof(Stopwatch.Frequency))!);
            il.Emit(Ldc_I8, (long)(1000 / IdleMillis)); il.Emit(Div); il.Emit(Bgt, single);
            il.MarkLabel(recent);
            Cell(0); Call(typeof(MemoryOrder), nameof(MemoryOrder.Read), byRef);
            il.Emit(Conv_I4); Set(workers);
            Get(workers); il.Emit(Brtrue, ready);
            Cell(1); Call(typeof(Interlocked), nameof(Interlocked.Increment), byRef); Set(ticket);
            Get(ticket); il.Emit(Ldc_I8, (long)Warm); il.Emit(Ble, single);
            var record = il.DefineLabel();
            var screen = il.DefineLabel();
            Get(ticket); il.Emit(Ldc_I8, (long)(Warm + Trials)); il.Emit(Bgt, screen);
            Get(band); Get(ticket); il.Emit(Conv_I4); il.Emit(OpCodes.Add);
            Number(Warm - 1); il.Emit(Sub); Set(sample);
            Number(1); Set(workers); il.Emit(Br, record);

            // Inline a median of three. Avoid sorting, temporary arrays and
            // the JIT startup cost of a generic comparison on this path.
            var a = il.DeclareLocal(typeof(long));
            var b = il.DeclareLocal(typeof(long));
            var c = il.DeclareLocal(typeof(long));
            void Median(LocalBuilder output, Label missing)
            {
                void Read(int i, LocalBuilder dst)
                {
                    il.Emit(Ldsfld, history); Get(band); Number(i + 2); il.Emit(OpCodes.Add);
                    Get(index); Number(Trials); il.Emit(Mul); il.Emit(OpCodes.Add);
                    il.Emit(Ldelema, typeof(long)); Call(typeof(MemoryOrder), nameof(MemoryOrder.Read), byRef);
                    Set(dst); Get(dst); il.Emit(Brfalse, missing);
                }
                void Min() => Call(typeof(Math), nameof(Math.Min), typeof(long), typeof(long));
                void Max() => Call(typeof(Math), nameof(Math.Max), typeof(long), typeof(long));
                Read(0, a); Read(1, b); Read(2, c);
                Get(a); Get(b); Max(); Get(a); Get(b); Min(); Get(c); Max(); Min(); Set(output);
            }

            // Freeze one trial plan for the band. Only reuse a positive
            // degree from the same generated kernel and capacity regime.
            // Competing calls must agree about the purpose of each slot.
            il.MarkLabel(screen);
            var policy = il.DeclareLocal(typeof(int));
            var chosen = il.DefineLabel(); var install = il.DefineLabel();
            var regular = il.DefineLabel(); var normal = il.DefineLabel();
            Cell(Policy); Call(typeof(MemoryOrder), nameof(MemoryOrder.Read), byRef);
            il.Emit(Conv_I4); Set(policy); Get(policy); il.Emit(Brtrue, chosen);
            HintCell(); Call(typeof(MemoryOrder), nameof(MemoryOrder.Read), byRef);
            il.Emit(Conv_I4); Set(policy); Get(policy); Number(1); il.Emit(Bgt, install);
            Number(0); Set(index); Median(best, regular);
            Get(best); il.Emit(Conv_R8); Get(length); il.Emit(Conv_R8); il.Emit(Mul);
            il.Emit(Ldsfld, typeof(Stopwatch).GetField(nameof(Stopwatch.Frequency))!);
            il.Emit(Conv_R8); il.Emit(Ldc_R8, MinimumMicros * 1048576.0 / 1e6); il.Emit(Mul);
            il.Emit(Bge, regular);
            Number(Delayed); Set(policy); il.Emit(Br, install);
            il.MarkLabel(regular); Number(Full); Set(policy);
            il.MarkLabel(install);
            Cell(Policy); Get(policy); il.Emit(Conv_I8); il.Emit(Ldc_I8, 0L);
            Call(typeof(Interlocked), nameof(Interlocked.CompareExchange), byRef, typeof(long), typeof(long));
            Set(best); Get(best); il.Emit(Brfalse, chosen);
            Get(best); il.Emit(Conv_I4); Set(policy);

            il.MarkLabel(chosen);
            var decide = il.DefineLabel();
            Get(policy); Number(0); il.Emit(Blt, normal);
            // Validate the proposed degree against this band's own serial
            // median. A wrong prediction falls back to one worker.
            Get(ticket); il.Emit(Ldc_I8, (long)(Warm + Trials + HintPrime + Trials)); il.Emit(Bgt, decide);
            Get(policy); Set(workers);
            Get(ticket); il.Emit(Ldc_I8, (long)(Warm + Trials + HintPrime)); il.Emit(Ble, ready);
            Get(band); Number(2); il.Emit(OpCodes.Add); Get(policy); Number(1); il.Emit(Sub);
            Number(Trials); il.Emit(Mul); il.Emit(OpCodes.Add);
            Get(ticket); il.Emit(Conv_I4); Number(Warm + Trials + HintPrime + 1); il.Emit(Sub);
            il.Emit(OpCodes.Add); Set(sample); il.Emit(Br, record);

            il.MarkLabel(normal);
            var prime = il.DefineLabel(); var measure = il.DefineLabel();
            Get(policy); Number(Delayed); il.Emit(Bne_Un, prime);
            Get(ticket); il.Emit(Ldc_I8, (long)Defer); il.Emit(Sub); Set(ticket);
            Get(ticket); il.Emit(Ldc_I8, (long)(Warm + Trials)); il.Emit(Ble, single);
            il.MarkLabel(prime);
            Get(ticket); il.Emit(Ldc_I8, (long)(Warm + Trials + Prime)); il.Emit(Bgt, measure);
            Get(limit); Set(workers); il.Emit(Br, ready);

            // Rotate only the remaining degrees. Each ticket corresponds
            // to one real invocation and contributes at most one sample.
            il.MarkLabel(measure);
            Get(ticket); Get(limit); Number(Trials); il.Emit(Mul); Number(Warm + Prime);
            il.Emit(OpCodes.Add); il.Emit(Conv_I8); il.Emit(Bgt, decide);
            Get(limit); Number(1); il.Emit(Sub); Set(limit);
            Get(ticket); il.Emit(Conv_I4); Number(Warm + Trials + Prime + 1); il.Emit(Sub); Set(index);
            Get(index); Get(limit); il.Emit(Div); Set(round);
            Get(index); Get(round); il.Emit(OpCodes.Add); Get(limit); il.Emit(Rem); Set(workers);
            Get(band); Number(2 + Trials); il.Emit(OpCodes.Add); Get(workers); Number(Trials); il.Emit(Mul);
            il.Emit(OpCodes.Add); Get(round); il.Emit(OpCodes.Add); Set(sample);
            Get(workers); Number(2); il.Emit(OpCodes.Add); Set(workers);
            il.MarkLabel(record);
            Call(typeof(Stopwatch), nameof(Stopwatch.GetTimestamp)); Set(started);
            il.Emit(Br, ready);

            il.MarkLabel(decide);
            il.Emit(Ldc_I8, long.MaxValue); Set(best);
            Number(1); Set(workers);
            Loop(limit, () =>
            {
                var keep = il.DefineLabel(); var compare = il.DefineLabel();
                Get(index); il.Emit(Brfalse, compare);
                Get(policy); Number(0); il.Emit(Blt, compare);
                Get(index); Number(1); il.Emit(OpCodes.Add); Get(policy); il.Emit(Bne_Un, keep);
                il.MarkLabel(compare); Median(ticket, single);
                Get(ticket); il.Emit(Conv_R8); Get(best); il.Emit(Conv_R8);
                il.Emit(Ldc_R8, 1.0 - Margin / 100.0); il.Emit(Mul); il.Emit(Bge, keep);
                Get(ticket); Set(best);
                Get(index); Number(1); il.Emit(OpCodes.Add); Set(workers);
                il.MarkLabel(keep);
            });
            Cell(0); Get(workers); il.Emit(Conv_I8); il.Emit(Ldc_I8, 0L);
            Call(typeof(Interlocked), nameof(Interlocked.CompareExchange), byRef, typeof(long), typeof(long));
            il.Emit(Brtrue, ready);
            Get(workers); Number(1); il.Emit(Ble, ready);
            HintCell(); Get(workers); il.Emit(Conv_I8);
            Call(typeof(MemoryOrder), nameof(MemoryOrder.Write), byRef, typeof(long));
            il.Emit(Br, ready);
        }

        private void Observe(FieldBuilder history, LocalBuilder length, LocalBuilder sample, LocalBuilder started)
        {
            var done = il.DefineLabel();
            Get(sample); il.Emit(Brfalse, done);
            il.Emit(Ldsfld, history); Get(sample); il.Emit(Ldelema, typeof(long));
            Call(typeof(Stopwatch), nameof(Stopwatch.GetTimestamp)); Get(started); il.Emit(Sub);
            // Ticks per MiB. Inputs in the same band can have different lengths.
            il.Emit(Conv_R8); il.Emit(Ldc_R8, 1048576.0); il.Emit(Mul);
            Get(length); il.Emit(Conv_R8); il.Emit(Div); il.Emit(Conv_I8);
            il.Emit(Ldc_I8, 1L); il.Emit(OpCodes.Add);
            Call(typeof(MemoryOrder), nameof(MemoryOrder.Write), typeof(long).MakeByRefType(), typeof(long));
            il.MarkLabel(done);
        }

        private void Dispatch(FieldBuilder history, int seed, int capacity, MethodBuilder range, MethodBuilder? counted, ConstructorBuilder ctor,
            FieldBuilder data, FieldBuilder parts, FieldBuilder observations, MethodBuilder join)
        {
            var input = il.DeclareLocal(typeof(byte[]));
            var length = il.DeclareLocal(typeof(int));
            var workers = il.DeclareLocal(typeof(int));
            var ctx = il.DeclareLocal(join.DeclaringType!);
            var results = il.DeclareLocal(typeof(long[]));
            var subtotal = il.DeclareLocal(typeof(int));
            var kept = il.DeclareLocal(typeof(int));
            var packed = il.DeclareLocal(typeof(long));
            var sample = il.DeclareLocal(typeof(int));
            var started = il.DeclareLocal(typeof(long));
            var bad = il.DefineLabel(); var ready = il.DefineLabel();
            var single = il.DefineLabel(); var finish = il.DefineLabel();
            void Trace() => il.Emit(Ldarg_3);
            void First() => Number(0);
            void Min() => Call(typeof(Math), nameof(Math.Min), typeof(int), typeof(int));
            il.Emit(Ldarg_1); Number(0); il.Emit(Stind_I4);
            var noTrace = il.DefineLabel();
            Trace(); il.Emit(Brfalse, noTrace);
            Trace(); il.Emit(Ldlen); il.Emit(Conv_I4); Number(3 * MaxWorkers); il.Emit(Bne_Un, bad);
            Trace(); Call(typeof(Array), nameof(Array.Clear), typeof(Array));
            il.MarkLabel(noTrace);
            il.Emit(Ldarg_0); il.Emit(Brfalse, bad);
            il.Emit(Ldarg_0); il.Emit(Ldlen); il.Emit(Conv_I4); Number(1); il.Emit(Bne_Un, bad);
            il.Emit(Ldarg_0); Number(0); il.Emit(Ldelem_Ref); Set(input);
            Get(input); il.Emit(Brfalse, bad);
            Get(input); il.Emit(Ldlen); il.Emit(Conv_I4); Set(length);
            Get(length); Number(counted == null ? capacity : Monad.Runtime.Library.MaxUnits); il.Emit(Bgt, bad);
            il.Emit(Ldarg_2); Number(MaxWorkers); il.Emit(Bgt_Un, bad);
            il.Emit(Ldarg_2); Set(workers);
            Get(workers); il.Emit(Brtrue, ready);
            Choose(history, length, workers, sample, started, single, ready);
            il.MarkLabel(ready);
            Get(workers); Number(1); il.Emit(Ble, single);
            Get(workers); Call(typeof(Environment), "get_ProcessorCount"); Min();
            Get(length); Number(16); il.Emit(Div); Min(); Set(workers);
            Get(workers); Number(1); il.Emit(Ble, single);

            Get(workers); il.Emit(Newarr, typeof(long)); Set(results);
            il.Emit(Newobj, ctor); Set(ctx);
            Get(ctx); Get(input); il.Emit(Stfld, data);
            Get(ctx); Get(results); il.Emit(Stfld, parts);
            Get(ctx); Trace(); il.Emit(Stfld, observations);
            Get(ctx); Get(workers); il.Emit(OpCodes.Call, join);
            Number(seed); Set(subtotal); Number(0); Set(kept);
            Loop(workers, () =>
            {
                Get(results); Get(index); il.Emit(Ldelem_I8); Set(packed);
                Get(kept); Get(packed); Number(32); il.Emit(Shr_Un); il.Emit(Conv_I4); il.Emit(OpCodes.Add); Set(kept);
                Get(subtotal); Get(packed); il.Emit(Conv_I4); il.Emit(OpCodes.Add); Set(subtotal);
            });
            il.Emit(Br, finish);

            il.MarkLabel(single);
            Stamp(Trace, First, 0); Stamp(Trace, First, 1);
            InvokeRange(range, counted, () => Get(length), () =>
            {
                Get(input); Number(0); Get(length);
            });
            Set(packed); Stamp(Trace, First, 2);
            Get(packed); Number(32); il.Emit(Shr_Un); il.Emit(Conv_I4); Set(kept);
            Get(packed); il.Emit(Conv_I4); Number(seed); il.Emit(OpCodes.Add); Set(subtotal);
            il.MarkLabel(finish);
            Observe(history, length, sample, started);
            Get(kept); Number(capacity); il.Emit(Bgt, bad);
            il.Emit(Ldarg_1); Get(subtotal); il.Emit(Stind_I4); Number(0); il.Emit(Ret);
            il.MarkLabel(bad); Number(5); il.Emit(Ret);
        }
    }
}
