// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>Emit a synchronous writer to caller-owned Span&lt;byte&gt;.
    /// Status 6 means insufficient capacity. A failure writes zero bytes.
    /// A payload field becomes a separate read-only span. Status 7 means
    /// overlap with the selected output prefix. Keep the out count separate
    /// from both spans and the input stable throughout the call.</summary>
    public static byte[] EmitWriter(ScalarPlan plan)
    {
        NumericTarget.Validate(plan, writer: true);
        var core = new RecordCore();
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("GiveWriter") { Version = new Version(1, 0, 0, 0) }, core);
        var module = assembly.DefineDynamicModule("GiveWriter.dll");
        var records = new RecordApi(module, plan, core.ValueBase);
        var api = module.DefineType("Give.Generated.Writer",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, Contract(typeof(object)));
        var span = Contract(typeof(Span<byte>));
        var count = typeof(int).MakeByRefType();
        var run = api.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static, typeof(int),
            records.Payload != null ? [records.Input!, Contract(typeof(ReadOnlySpan<byte>)), span, count] :
            records.Input is { } input ? [input, span, count] : [span, count]);
        if (records.Payload != null) run.DefineParameter(2, ParameterAttributes.In, "payload");
        if (records.Input != null) run.DefineParameter(1, ParameterAttributes.In, "input");
        run.DefineParameter(records.Destination + 1, ParameterAttributes.None, "destination");
        run.DefineParameter(records.Destination + 2, ParameterAttributes.Out, "written");
        var target = new NumericCil(api, run.GetILGenerator(), records);
        if (VarIntLowering.Writer(plan) is { } pieces)
        {
            NumericTarget.CheckWriterBudget(plan);
            target.EmitEncoder(plan, pieces);
            api.CreateType();
            return Serialize(assembly);
        }
        target.Build(plan, null);
        api.CreateType();
        return Serialize(assembly, target);
    }

    private sealed partial class NumericCil
    {
        private LocalBuilder? cursor, octet, size;

        private void EmitWriterOp(Op op)
        {
            if (op == Op.DestinationLength)
            {
                cursor = il.DeclareLocal(typeof(int));
                octet = il.DeclareLocal(typeof(byte));
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, cursor);
                il.Emit(OpCodes.Ldarga_S, records!.Destination);
                il.Emit(OpCodes.Call, typeof(Span<byte>).GetProperty("Length")!.GetMethod!);
                il.Emit(OpCodes.Conv_I8);
                return;
            }
            if (op is Op.PayloadOverlap or Op.CopyPayload)
            {
                EmitPayload(op);
                return;
            }
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Stloc, octet!);
            il.Emit(OpCodes.Ldarga_S, records!.Destination);
            il.Emit(OpCodes.Ldloc, cursor!);
            il.Emit(OpCodes.Call, typeof(Span<byte>).GetProperty("Item")!.GetMethod!);
            il.Emit(OpCodes.Ldloc, octet!);
            il.Emit(OpCodes.Stind_I1);
            il.Emit(OpCodes.Ldloc, cursor!);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, cursor!);
        }

        private void EmitPayload(Op op)
        {
            var span = typeof(Span<byte>);
            var source = typeof(ReadOnlySpan<byte>);
            size ??= il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Stloc, size);
            if (op == Op.PayloadOverlap)
            {
                // Capacity has passed. Only the prefix we will write must
                // be disjoint from the complete borrowed input window.
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarga_S, records!.Destination);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldloc, size);
                il.Emit(OpCodes.Call, span.GetMethod("Slice", [typeof(int), typeof(int)])!);
                il.Emit(OpCodes.Call, span.GetMethod("op_Implicit", [span])!);
                var overlaps = typeof(MemoryExtensions).GetMethods().Single(m =>
                    m.Name == "Overlaps" && m.GetParameters() is [var first, _] &&
                    first.ParameterType.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>));
                il.Emit(OpCodes.Call, overlaps.MakeGenericMethod(typeof(byte)));
                il.Emit(OpCodes.Conv_I8);
                return;
            }
            // One bulk transfer per selected occurrence. All lengths and
            // cursor increments are bounded by the checked total.
            il.Emit(OpCodes.Ldarga_S, (byte)1);
            il.Emit(OpCodes.Ldarga_S, records!.Destination);
            il.Emit(OpCodes.Ldloc, cursor!);
            il.Emit(OpCodes.Call, span.GetMethod("Slice", [typeof(int)])!);
            il.Emit(OpCodes.Call, source.GetMethod("CopyTo", [span])!);
            il.Emit(OpCodes.Ldloc, cursor!);
            il.Emit(OpCodes.Ldloc, size);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, cursor!);
        }
    }
}
