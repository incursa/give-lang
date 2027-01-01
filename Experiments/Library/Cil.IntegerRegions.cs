// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.Library;

public static partial class Cil
{
    // Each arm is a distinct demand region. The predicate runs in its
    // consumer's region. If two regions can ask for the same calculation,
    // compile it once in a private method and start a new region there.
    // Every other non-leaf has exactly one owner. No tree expansion.
    private static ImmutableArray<int> SharedAcrossBranches(Plan plan)
    {
        const int shared = -1;
        Span<int> owner = stackalloc int[plan.Steps.Length + 1];
        owner.Clear();
        int next = 1;
        owner[plan.Result] = next;
        for (int id = plan.Result; id > 0; id--)
        {
            if (owner[id] == 0) continue;
            var a = plan.Steps[id - 1].Activity;
            if (a.Inputs.IsEmpty) continue;
            int region = owner[id] == shared ? ++next : owner[id];
            for (int i = 0; i < a.Inputs.Length; i++)
            {
                int input = a.Inputs[i];
                int consumer = a.Form == Form.Select && i != 0 ? ++next : region;
                if (owner[input] == 0) owner[input] = consumer;
                else if (owner[input] != consumer) owner[input] = shared;
            }
        }

        var slots = ImmutableArray.CreateBuilder<int>();
        for (int id = 1; id < plan.Result; id++)
            if (owner[id] == shared && !plan.Steps[id - 1].Activity.Inputs.IsEmpty) slots.Add(id);
        return slots.DrainToImmutable();
    }

    private sealed record IntegerRegion(int Root, IntegerGraph Graph, FieldBuilder[] Arguments, MethodBuilder?[] Getters)
    {
        public bool UsesGetter(int id) => id != Root && Getters[id] != null;
    }

    // Only shared producers have memo cells. A call enters on demand, so
    // splitting never speculates work in the unselected arm. Helpers read
    // the same stack local through their value-type 'this' pointer.
    private static void ExportRegions(TypeBuilder api, LibraryFunction function, Plan plan,
        ImmutableArray<int> reachable, ImmutableArray<int> shared)
    {
        var frame = api.DefineNestedType($"<{function.Name}>Regions",
            TypeAttributes.NestedPrivate | TypeAttributes.SequentialLayout | TypeAttributes.Sealed,
            typeof(ValueType));
        var arguments = new FieldBuilder[function.ParameterKinds.Length + 1];
        foreach (int id in reachable)
            if (id < arguments.Length)
                arguments[id] = frame.DefineField($"Arg{id}", typeof(int), FieldAttributes.Assembly);
        var graph = new IntegerGraph(plan);
        var getters = new MethodBuilder?[plan.Steps.Length + 1];
        foreach (int id in shared)
        {
            var value = frame.DefineField($"Value{id}", typeof(int), FieldAttributes.Private);
            var done = frame.DefineField($"Done{id}", typeof(bool), FieldAttributes.Private);
            var method = frame.DefineMethod($"Get{id}", MethodAttributes.Private, typeof(int), Type.EmptyTypes);
            getters[id] = method;
            var body = method.GetILGenerator();
            var cached = body.DefineLabel();
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Ldfld, done);
            body.Emit(OpCodes.Brtrue, cached);
            body.Emit(OpCodes.Ldarg_0);
            EmitInteger(method, plan, region: new(id, graph, arguments, getters));
            body.Emit(OpCodes.Stfld, value);
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Ldc_I4_1);
            body.Emit(OpCodes.Stfld, done);
            body.MarkLabel(cached);
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Ldfld, value);
            body.Emit(OpCodes.Ret);
        }
        var run = frame.DefineMethod("Run", MethodAttributes.Assembly, typeof(int), Type.EmptyTypes);
        EmitInteger(run, plan, region: new(plan.Result, graph, arguments, getters));

        var entry = DefineScalar(api, function);
        entry.InitLocals = true;
        var il = entry.GetILGenerator();
        var local = il.DeclareLocal(frame);
        BindInputs(entry, function, local, arguments);
        il.Emit(OpCodes.Ldloca, local);
        il.Emit(OpCodes.Call, run);
        il.Emit(OpCodes.Ret);
        frame.CreateType();
    }
}
