// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>Fuse filtering, mapping and checked reduction into a single ordered loop.
    /// The runtime owns speculation, leasing and cancellation at record boundaries.</summary>
    public static byte[] EmitPipeline(PipelinePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("RecordPipeline") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var api = assembly.DefineDynamicModule("RecordPipeline.dll").DefineType("Monad.Generated.RecordPipeline",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, Contract(typeof(object)));
        var methods = plan.Stages.Select((stage, index) =>
            MapRule(api, $"Stage{index}", stage.Body, stage.Checked, allowDivision: plan.ExplicitArithmetic)).ToArray();
        var run = api.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static,
            typeof(long[]), [typeof(byte[]), typeof(RecordSource), typeof(RangeOptions), Contract(typeof(CancellationToken))]);
        var il = run.GetILGenerator();
        var output = il.DeclareLocal(typeof(long[]));
        var reader = il.DeclareLocal(typeof(RecordCursor));
        var item = il.DeclareLocal(typeof(int));
        var remaining = plan.Take.HasValue ? il.DeclareLocal(typeof(int)) : null;
        if (remaining != null)
        {
            il.Emit(OpCodes.Ldc_I4, plan.Take!.Value);
            il.Emit(OpCodes.Stloc, remaining);
        }
        var next = il.DefineLabel();
        var done = il.DefineLabel();
        il.Emit(OpCodes.Ldc_I4, plan.Bins);
        il.Emit(OpCodes.Newarr, typeof(long));
        il.Emit(OpCodes.Stloc, output);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldstr, "source");
        il.Emit(OpCodes.Call, typeof(ArgumentNullException).GetMethod("ThrowIfNull", [typeof(object), typeof(string)])!);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldstr, plan.Range.Reset);
        il.Emit(OpCodes.Ldstr, plan.Range.Cut);
        il.Emit(OpCodes.Ldc_I4, plan.Range.Minimum);
        il.Emit(OpCodes.Ldstr, plan.Decode.Name);
        il.Emit(OpCodes.Callvirt, typeof(RecordSource).GetMethod(nameof(RecordSource.Open))!);
        il.Emit(OpCodes.Stloc, reader);

        il.BeginExceptionBlock();
        il.MarkLabel(next);
        if (remaining != null)
        {
            il.Emit(OpCodes.Ldloc, remaining);
            il.Emit(OpCodes.Brfalse, done);
        }
        il.Emit(OpCodes.Ldloc, reader);
        il.Emit(OpCodes.Ldloca, item);
        il.Emit(OpCodes.Callvirt, typeof(RecordCursor).GetMethod(nameof(RecordCursor.Read))!);
        il.Emit(OpCodes.Brfalse, done);
        for (int i = 0; i < methods.Length; i++)
        {
            il.Emit(OpCodes.Ldloc, item);
            il.Emit(OpCodes.Call, methods[i]);
            if (plan.Stages[i].Kind == "filter") il.Emit(OpCodes.Brfalse, next);
            else il.Emit(OpCodes.Stloc, item);
        }
        if (remaining != null)
        {
            il.Emit(OpCodes.Ldloc, remaining);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Stloc, remaining);
        }
        bool sum = plan.Reduction == "sum";
        if (!sum)
        {
            var valid = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, item);
            il.Emit(OpCodes.Ldc_I4, plan.Bins);
            il.Emit(OpCodes.Blt_Un, valid);
            il.Emit(OpCodes.Ldstr, "Histogram index out of range.");
            il.Emit(OpCodes.Newobj, typeof(InvalidDataException).GetConstructor([typeof(string)])!);
            il.Emit(OpCodes.Throw);
            il.MarkLabel(valid);
        }
        il.Emit(OpCodes.Ldloc, output);
        if (sum) il.Emit(OpCodes.Ldc_I4_0);
        else il.Emit(OpCodes.Ldloc, item);
        il.Emit(OpCodes.Ldelema, typeof(long));
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldind_I8);
        if (sum) il.Emit(OpCodes.Ldloc, item);
        else il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Add_Ovf);
        il.Emit(OpCodes.Stind_I8);
        il.Emit(OpCodes.Br, next);
        il.MarkLabel(done);
        il.BeginFinallyBlock();
        il.Emit(OpCodes.Ldloc, reader);
        il.Emit(OpCodes.Callvirt, typeof(RecordCursor).GetMethod(nameof(RecordCursor.Dispose))!);
        il.EndExceptionBlock();
        il.Emit(OpCodes.Ldloc, output);
        il.Emit(OpCodes.Ret);
        api.CreateType();
        return Serialize(assembly);
    }
}
