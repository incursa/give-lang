// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.Library;

public static partial class Cil
{
    // An active sequence has immutable, single-assignment integer slots.
    // Loads of arguments and constants emit nothing until a use. Group only
    // consecutive instructions with the exact same ordered, signed guards.
    private readonly record struct SequenceRun(ImmutableArray<int> Steps, int Join = 0, int Taken = 0, int Skipped = 0);

    private static ImmutableArray<SequenceRun> SequenceRuns(Plan plan, ImmutableArray<int> live)
    {
        Activity At(int id) => plan.Steps[id - 1].Activity;
        ImmutableArray<int> code = [.. live.Where(id => At(id).Form is not (Form.Argument or Form.Constant))];
        var runs = ImmutableArray.CreateBuilder<SequenceRun>();
        int cursor = 0;
        while (cursor < code.Length)
        {
            int start = cursor++;
            var guards = At(code[start]).Guards;
            while (cursor < code.Length && guards.AsSpan().SequenceEqual(At(code[cursor]).Guards.AsSpan()))
                cursor++;
            var steps = code.Slice(start, cursor - start);

            // A single guard already selects the arm of an immediately
            // following, unconditional join on the same slot. Its skipped
            // value must be available before the run, or be a literal.
            // Plan.Create has already checked both arms' scopes. Even a
            // literal is loaded only on its selected path here.
            if (guards is [int guard] && cursor < code.Length &&
                At(code[cursor]) is { Form: Form.Select, Guards.IsEmpty: true, Effect: Effect.Pure } join &&
                join.Inputs[0] == Math.Abs(guard))
            {
                int skipped = join.Inputs[guard > 0 ? 2 : 1];
                if (skipped < steps[0] || At(skipped).Form == Form.Constant)
                {
                    runs.Add(new(steps, join.Id, join.Inputs[guard > 0 ? 1 : 2], skipped));
                    cursor++;
                    continue;
                }
            }
            runs.Add(new(steps));
        }
        return runs.ToImmutable();
    }

    // Account for reads exactly where the emitter places them. A skipped
    // arm crosses no suspension inside its run. Every later use still counts.
    private static ImmutableArray<int> SequenceFields(Plan plan, ImmutableArray<int> live,
        ImmutableArray<SequenceRun> runs = default)
    {
        int lastCall = 0;
        var saved = new bool[plan.Steps.Length + 1];
        foreach (int id in live)
            if (plan.Steps[id - 1].Activity.Form == Form.Argument) saved[id] = true;
        if (runs.IsDefault) runs = SequenceRuns(plan, live);
        foreach (var run in runs)
        {
            foreach (int g in plan.Steps[run.Steps[0] - 1].Activity.Guards) Use(Math.Abs(g));
            if (run.Join != 0) Use(run.Skipped);
            foreach (int id in run.Steps)
            {
                var a = plan.Steps[id - 1].Activity;
                foreach (int input in a.Inputs) Use(input);
                if (a.Effect != Effect.Pure) lastCall = id;
            }
            if (run.Join != 0) Use(run.Taken);
        }
        Use(plan.Result);
        return [.. live.Where(id => saved[id])];

        void Use(int id)
        {
            if (id < lastCall && plan.Steps[id - 1].Activity.Form != Form.Constant) saved[id] = true;
        }
    }

    private static void ExportSequence(TypeBuilder api, LibraryFunction function, Plan plan, ImmutableArray<int> live,
        UnobservedCore? unobserved = null)
    {
        if (unobserved != null && !ReferenceEquals(api, unobserved.Target))
            throw new InvalidOperationException("The trace decision belongs to another sequence.");
        var method = AsyncEntry(api, function);
        var frame = api.DefineNestedType($"<{function.Name}>Sequence",
            TypeAttributes.NestedPrivate | TypeAttributes.SequentialLayout | TypeAttributes.Sealed, typeof(ValueType));
        if (unobserved == null) frame.AddInterfaceImplementation(typeof(IAsyncSequence));
        frame.AddInterfaceImplementation(typeof(IUntracedSequence));
        var resume = frame.DefineField("Resume", typeof(int), FieldAttributes.Private);
        var fields = new FieldBuilder?[plan.Steps.Length + 1];
        var runs = SequenceRuns(plan, live);
        foreach (int id in SequenceFields(plan, live, runs))
            fields[id] = frame.DefineField($"Value{id}", typeof(int), FieldAttributes.Assembly);

        var entry = method.GetILGenerator();
        method.InitLocals = true;
        var state = entry.DeclareLocal(frame);
        void Bind(int argument, FieldBuilder field)
        {
            entry.Emit(OpCodes.Ldloca, state);
            entry.Emit(OpCodes.Ldarg, (short)argument);
            entry.Emit(OpCodes.Stfld, field);
        }
        int parameters = function.ParameterKinds.Length;
        for (int i = 0; i < parameters; i++)
            if (fields[i + 1] is { } field) Bind(i, field);

        Activity At(int id) => plan.Steps[id - 1].Activity;
        int[] calls = [.. live.Where(id => At(id).Effect != Effect.Pure)];
        var providers = new Dictionary<string, FieldBuilder>(StringComparer.Ordinal);
        for (int i = 0; i < function.ClrImports.Length; i++)
        {
            var import = function.ClrImports[i];
            if (!calls.Any(id => At(id).Name == "host." + import.Name)) continue;
            var field = frame.DefineField($"Provider{i}", CallbackRuntimeType(import), FieldAttributes.Assembly);
            providers.Add(import.Name, field);
            Bind(parameters + i, field);
        }

        short token = (short)(parameters + function.ClrImports.Length);
        void RunUntraced()
        {
            entry.Emit(OpCodes.Ldloc, state);
            entry.Emit(OpCodes.Ldarg, token);
            entry.Emit(OpCodes.Call, typeof(AsyncSequence).GetMethod(nameof(AsyncSequence.RunUntraced))!.MakeGenericMethod(frame));
            entry.Emit(OpCodes.Ret);
        }

        // Ordinary entries capture the recorder once after synchronous null
        // checks. The private bound entry already excluded a recorder.
        if (unobserved != null) RunUntraced();
        else
        {
            var capture = typeof(AsyncSequence).GetProperty(nameof(AsyncSequence.CurrentTrace))!;
            var trace = entry.DeclareLocal(capture.PropertyType);
            var debug = entry.DefineLabel();
            entry.Emit(OpCodes.Call, capture.GetMethod!);
            entry.Emit(OpCodes.Stloc, trace);
            entry.Emit(OpCodes.Ldloca, trace);
            entry.Emit(OpCodes.Call, capture.PropertyType.GetProperty(nameof(AsyncSequence.Observation.IsEnabled))!.GetMethod!);
            entry.Emit(OpCodes.Brtrue, debug);
            RunUntraced();
            entry.MarkLabel(debug);
            entry.Emit(OpCodes.Ldloc, state);
            entry.Emit(OpCodes.Ldstr, function.Name);
            entry.Emit(OpCodes.Ldarg, token);
            entry.Emit(OpCodes.Ldloc, trace);
            entry.Emit(OpCodes.Call, typeof(AsyncSequence).GetMethod(nameof(AsyncSequence.RunTraced))!.MakeGenericMethod(frame));
            entry.Emit(OpCodes.Ret);

            EmitSequenceAdvance(frame, plan, runs, resume, fields, providers, calls.Length, traced: true);
        }
        EmitSequenceAdvance(frame, plan, runs, resume, fields, providers, calls.Length, traced: false);
        frame.CreateType();
    }

    private static void EmitSequenceAdvance(TypeBuilder frame, Plan plan, ImmutableArray<SequenceRun> runs,
        FieldBuilder resume, FieldBuilder?[] fields, Dictionary<string, FieldBuilder> providers, int sites, bool traced)
    {
        Activity At(int id) => plan.Steps[id - 1].Activity;
        var advance = frame.DefineMethod(traced ? nameof(IAsyncSequence.Advance) : nameof(IUntracedSequence.AdvanceUntraced),
            MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.Virtual | MethodAttributes.NewSlot,
            typeof(bool), [traced ? typeof(AsyncSequence) : typeof(CancellationToken),
                typeof(int).MakeByRefType(), typeof(ValueTask<int>).MakeByRefType()]);
        var il = advance.GetILGenerator();
        var locals = new LocalBuilder?[fields.Length];
        var pendingLocal = il.DeclareLocal(typeof(ValueTask<int>));
        var completed = typeof(ValueTask<int>).GetProperty(nameof(ValueTask<int>.IsCompletedSuccessfully))!.GetMethod!;
        var answer = typeof(ValueTask<int>).GetProperty(nameof(ValueTask<int>.Result))!.GetMethod!;
        var labels = Enumerable.Range(0, sites).Select(_ => il.DefineLabel()).ToArray();
        if (labels.Length != 0)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, resume);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Switch, labels);
        }

        int next = 0;
        foreach (var run in runs)
        {
            var skip = il.DefineLabel();
            foreach (int g in At(run.Steps[0]).Guards)
            {
                Load(Math.Abs(g));
                il.Emit(g > 0 ? OpCodes.Brfalse : OpCodes.Brtrue, skip);
            }
            foreach (int id in run.Steps) EmitStep(id);
            if (run.Join == 0)
            {
                il.MarkLabel(skip);
                continue;
            }

            // A resumed call lands inside the taken path. The same join
            // destination must be initialized on either path.
            var done = il.DefineLabel();
            BeginStore(run.Join);
            Load(run.Taken);
            il.Emit(OpCodes.Br, done);
            il.MarkLabel(skip);
            BeginStore(run.Join);
            Load(run.Skipped);
            il.MarkLabel(done);
            EndStore(run.Join);
        }
        il.Emit(OpCodes.Ldarg_2);
        Load(plan.Result);
        il.Emit(OpCodes.Stind_I4);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Initobj, typeof(ValueTask<int>));
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        void EmitStep(int id)
        {
            var a = At(id);
            if (a.Effect != Effect.Pure)
            {
                string name = a.Name["host.".Length..];
                if (traced) il.Emit(OpCodes.Ldarga_S, (byte)1);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, providers[name]);
                foreach (int arg in a.Inputs) Load(arg);
                bool unary = a.Inputs.Length == 1;
                if (traced)
                {
                    il.Emit(OpCodes.Ldc_I4, id);
                    il.Emit(OpCodes.Ldstr, name);
                    il.Emit(OpCodes.Call, typeof(AsyncSequence).GetMethod(unary
                        ? nameof(AsyncSequence.ReadOne) : nameof(AsyncSequence.ReadTwo))!);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Call, typeof(AsyncSequence).GetMethod(unary
                        ? nameof(AsyncSequence.InvokeOneUntraced) : nameof(AsyncSequence.InvokeTwoUntraced))!);
                }
                il.Emit(OpCodes.Stloc, pendingLocal);
                il.Emit(OpCodes.Ldloca, pendingLocal);
                il.Emit(OpCodes.Call, completed);
                var suspended = il.DefineLabel();
                il.Emit(OpCodes.Brfalse, suspended);
                // A completed provider can resume in this same Advance call.
                // Both boundaries isolate the callback's context and settle
                // before returning success. Consume the ValueTask once.
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldloca, pendingLocal);
                il.Emit(OpCodes.Call, answer);
                il.Emit(OpCodes.Stind_I4);
                il.Emit(OpCodes.Br, labels[next]);
                il.MarkLabel(suspended);
                // Only the driver can resume this private frame. Publish the
                // next target before handing it an unsuccessful or pending
                // result, overwriting any earlier suspension in the same run.
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, next + 1);
                il.Emit(OpCodes.Stfld, resume);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Ldloc, pendingLocal);
                il.Emit(OpCodes.Stobj, typeof(ValueTask<int>));
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
                il.MarkLabel(labels[next++]);
            }

            BeginStore(id);
            if (a.Effect != Effect.Pure)
            {
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldind_I4);
            }
            else if (a.Form == Form.Select)
            {
                var no = il.DefineLabel();
                var end = il.DefineLabel();
                Load(a.Inputs[0]);
                il.Emit(OpCodes.Brfalse, no);
                Load(a.Inputs[1]);
                il.Emit(OpCodes.Br, end);
                il.MarkLabel(no);
                Load(a.Inputs[2]);
                il.MarkLabel(end);
            }
            else
            {
                if (a.Name is "Div" or "Mod")
                {
                    il.Emit(OpCodes.Ldarga_S, (byte)1);
                    il.Emit(OpCodes.Call, traced ? typeof(AsyncSequence).GetMethod(nameof(AsyncSequence.Check))!
                        : typeof(CancellationToken).GetMethod(nameof(CancellationToken.ThrowIfCancellationRequested))!);
                }
                foreach (int arg in a.Inputs) Load(arg);
                switch (a.Name)
                {
                    case "Copy": break;
                    case "Add": il.Emit(OpCodes.Add); break;
                    case "Sub": il.Emit(OpCodes.Sub); break;
                    case "Mul": il.Emit(OpCodes.Mul); break;
                    case "Less": il.Emit(OpCodes.Clt); break;
                    case "Div": case "Mod":
                        il.Emit(OpCodes.Call, Runtime(a.Name, typeof(int), typeof(int)));
                        break;
                    default: throw new InvalidDataException($"Unexpected sequential operation {a.Name}.");
                }
            }
            EndStore(id);
        }

        void BeginStore(int id)
        {
            if (fields[id] != null) il.Emit(OpCodes.Ldarg_0);
            else locals[id] ??= il.DeclareLocal(typeof(int));
        }

        void EndStore(int id)
        {
            if (fields[id] is { } saved) il.Emit(OpCodes.Stfld, saved);
            else il.Emit(OpCodes.Stloc, locals[id]!);
        }

        void Load(int id)
        {
            if (At(id).Form == Form.Constant) il.Emit(OpCodes.Ldc_I4, At(id).Literal!.Value);
            else if (fields[id] is { } field)
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, field);
            }
            else il.Emit(OpCodes.Ldloc, locals[id]!);
        }
    }
}
