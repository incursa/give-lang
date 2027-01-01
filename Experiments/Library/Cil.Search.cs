// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>Persist a closed prefix search. No source parser, delegate
    /// predicates or interpretation of instructions at execution time.</summary>
    public static byte[] EmitSearch(PrefixSearchPlan search)
    {
        if (!FitsInteger(search.Pair) || !FitsInteger(search.Decide))
            throw new InvalidDataException("Search CIL supports up to 32 slots and 64 expanded occurrences per rule.");
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("PrefixSearch") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("PrefixSearch.dll");
        var api = module.DefineType("Monad.Generated.PrefixSearch",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, Contract(typeof(object)));
        const MethodAttributes local = MethodAttributes.Private | MethodAttributes.Static;

        MethodBuilder Rule(string name, Plan plan, int arity)
        {
            var method = api.DefineMethod(name, local, typeof(int), Enumerable.Repeat(typeof(int), arity).ToArray());
            method.SetImplementationFlags(MethodImplAttributes.AggressiveInlining);
            EmitInteger(method, plan);
            return method;
        }

        var pair = Rule("Pair", search.Pair, 3);
        var decide = Rule("Decide", search.Decide, 4);
        var visit = api.DefineMethod("Visit", local, typeof(void),
            [typeof(byte[]), typeof(int), typeof(int), typeof(int), typeof(PrefixState)]);
        EmitVisit(visit, pair, decide);
        var run = api.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static,
            typeof(PrefixReport), [typeof(int), typeof(int), typeof(int), typeof(int), Contract(typeof(CancellationToken))]);
        var il = run.GetILGenerator();
        string[] names = ["alphabet", "depth", "split", "workers", "token"];
        for (int i = 0; i < names.Length; i++)
        {
            run.DefineParameter(i + 1, ParameterAttributes.None, names[i]);
            il.Emit(OpCodes.Ldarg_S, (byte)i);
        }
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ldftn, visit);
        il.Emit(OpCodes.Newobj, typeof(PrefixVisit).GetConstructor([typeof(object), typeof(IntPtr)])!);
        il.Emit(OpCodes.Call, typeof(PrefixExecution).GetMethod(nameof(PrefixExecution.Run))!);
        il.Emit(OpCodes.Ret);
        api.CreateType();
        return Serialize(assembly);
    }

    // Visit(buffer, row, alphabet, split, state). The buffer is private to
    // this subtree. Recursion overwrites only the suffix of the current prefix.
    private static void EmitVisit(MethodBuilder visit, MethodBuilder pair, MethodBuilder decide)
    {
        var il = visit.GetILGenerator();
        LocalBuilder Int() => il.DeclareLocal(typeof(int));
        var value = Int();
        var i = Int();
        var j = Int();
        var tested = Int();
        var candidate = il.DefineLabel();
        var outer = il.DefineLabel();
        var inner = il.DefineLabel();
        var next = il.DefineLabel();
        var choose = il.DefineLabel();
        var matched = il.DefineLabel();
        var invalid = il.DefineLabel();
        var actions = Enumerable.Range(0, 4).Select(_ => il.DefineLabel()).ToArray();
        void State() => il.Emit(OpCodes.Ldarg_S, (byte)4);
        void Depth()
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
        }
        void Placed()
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
        }
        void Increment(LocalBuilder index)
        {
            il.Emit(OpCodes.Ldloc, index);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, index);
        }
        void Count(string name, LocalBuilder? amount = null)
        {
            var field = typeof(PrefixState).GetField(name)!;
            State();
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldfld, field);
            if (amount == null) il.Emit(OpCodes.Ldc_I4_1);
            else il.Emit(OpCodes.Ldloc, amount);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Add_Ovf);
            il.Emit(OpCodes.Stfld, field);
        }
        // Count one row at a time. j is the first untested pair on an
        // exhausted row and the matching pair on early exit.
        void ChargeRow(bool match)
        {
            il.Emit(OpCodes.Ldloc, tested);
            il.Emit(OpCodes.Ldloc, j);
            il.Emit(OpCodes.Ldloc, i);
            il.Emit(OpCodes.Sub);
            if (!match)
            {
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Sub);
            }
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, tested);
        }
        void Load(LocalBuilder index)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, index);
            il.Emit(OpCodes.Ldelem_U1);
        }

        State();
        il.Emit(OpCodes.Callvirt, typeof(PrefixState).GetMethod(nameof(PrefixState.Check))!);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, value);
        il.MarkLabel(candidate);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloc, value);
        il.Emit(OpCodes.Stelem_I1);
        Count(nameof(PrefixState.Candidates));

        // any i < j <= row. Count actual tests locally, including the
        // successful one, then update the 64-bit total once per candidate.
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, tested);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, i);
        var checkOuter = il.DefineLabel();
        il.Emit(OpCodes.Br, checkOuter);
        il.MarkLabel(outer);
        il.Emit(OpCodes.Ldloc, i);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, j);
        var exhausted = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, j);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Bgt, exhausted);
        // Keep the two indexed loads together. An explicit invariant local
        // prevented the ARM64 JIT from cloning a check-free inner loop.
        il.MarkLabel(inner);
        Load(i);
        Load(j);
        il.Emit(OpCodes.Ldloc, j);
        il.Emit(OpCodes.Ldloc, i);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Call, pair);
        il.Emit(OpCodes.Brtrue, matched);
        Increment(j);
        il.Emit(OpCodes.Ldloc, j);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ble, inner);
        il.MarkLabel(exhausted);
        ChargeRow(false);
        Increment(i);
        il.MarkLabel(checkOuter);
        il.Emit(OpCodes.Ldloc, i);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Blt, outer);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Br, choose);
        il.MarkLabel(matched);
        ChargeRow(true);
        il.Emit(OpCodes.Ldc_I4_1);

        il.MarkLabel(choose);
        Count(nameof(PrefixState.Pairs), tested);
        Placed();
        Depth();
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Call, decide);
        il.Emit(OpCodes.Switch, actions);
        il.MarkLabel(invalid);
        il.Emit(OpCodes.Call, typeof(PrefixState).GetMethod(nameof(PrefixState.Invalid))!);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(actions[0]);
        Count(nameof(PrefixState.Rejected));
        il.Emit(OpCodes.Br, next);
        il.MarkLabel(actions[1]);
        Count(nameof(PrefixState.Solutions));
        il.Emit(OpCodes.Br, next);
        il.MarkLabel(actions[2]);
        State();
        il.Emit(OpCodes.Ldarg_0);
        Placed();
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Callvirt, typeof(PrefixState).GetMethod(nameof(PrefixState.Enqueue))!);
        il.Emit(OpCodes.Br, next);

        il.MarkLabel(actions[3]);
        Placed();
        Depth();
        il.Emit(OpCodes.Bge, invalid);
        // A successful handoff transfers exactly this descendant. The local
        // visitor can immediately reuse its own buffer for the next symbol.
        State();
        il.Emit(OpCodes.Ldarg_0);
        Placed();
        il.Emit(OpCodes.Callvirt, typeof(PrefixState).GetMethod(nameof(PrefixState.Offer))!);
        il.Emit(OpCodes.Brtrue, next);
        il.Emit(OpCodes.Ldarg_0);
        Placed();
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_3);
        State();
        il.Emit(OpCodes.Call, visit);

        il.MarkLabel(next);
        Increment(value);
        il.Emit(OpCodes.Ldloc, value);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Blt, candidate);
        il.Emit(OpCodes.Ret);
    }
}
