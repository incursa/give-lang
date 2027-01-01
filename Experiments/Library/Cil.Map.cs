// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>Persist one sequential, ordered map of a closed integer body.
    /// The generated loop owns its output and reads the caller's stable input.</summary>
    public static byte[] EmitMap(MapPlan map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("IntegerMap") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var api = assembly.DefineDynamicModule("IntegerMap.dll").DefineType("Monad.Generated.IntegerMap",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, Contract(typeof(object)));
        var item = MapRule(api, "Item", map);
        var run = api.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static,
            typeof(int[]), [typeof(int[]), Contract(typeof(CancellationToken))]);
        run.DefineParameter(1, ParameterAttributes.None, "items");
        run.DefineParameter(2, ParameterAttributes.None, "token");
        var il = run.GetILGenerator();
        var output = il.DeclareLocal(typeof(int[]));
        var cursor = il.DeclareLocal(typeof(int));
        var begin = il.DefineLabel();
        var test = il.DefineLabel();
        var nonnull = il.DefineLabel();
        void Check()
        {
            il.Emit(OpCodes.Ldarga_S, (byte)1);
            il.Emit(OpCodes.Call, typeof(CancellationToken).GetMethod(nameof(CancellationToken.ThrowIfCancellationRequested))!);
        }

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brtrue_S, nonnull);
        il.Emit(OpCodes.Ldstr, "items");
        il.Emit(OpCodes.Newobj, typeof(ArgumentNullException).GetConstructor([typeof(string)])!);
        il.Emit(OpCodes.Throw);
        il.MarkLabel(nonnull);
        Check();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Newarr, typeof(int));
        il.Emit(OpCodes.Stloc, output);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, cursor);
        il.Emit(OpCodes.Br_S, test);
        il.MarkLabel(begin);
        il.Emit(OpCodes.Ldloc, output);
        il.Emit(OpCodes.Ldloc, cursor);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, cursor);
        il.Emit(OpCodes.Ldelem_I4);
        il.Emit(OpCodes.Call, item);
        il.Emit(OpCodes.Stelem_I4);
        il.Emit(OpCodes.Ldloc, cursor);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, cursor);
        il.MarkLabel(test);
        Check();
        il.Emit(OpCodes.Ldloc, cursor);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Blt_S, begin);
        il.Emit(OpCodes.Ldloc, output);
        il.Emit(OpCodes.Ret);
        api.CreateType();
        return Serialize(assembly);
    }

    private static MethodBuilder MapRule(TypeBuilder api, string name, MapPlan map,
        bool checkOverflow = false, bool allowDivision = false)
    {
        if (map.Operation != null || map.Item.Steps.Any(s => !s.Activity.After.IsEmpty))
            throw new InvalidDataException("Map CIL requires a closed integer expression without barriers.");
        if (!allowDivision && map.Item.Steps.Any(s => s.Activity.Name is "Div" or "Mod"))
            throw new InvalidDataException("Division and remainder require a pipeline with explicit arithmetic.");

        // Shared values dominate every use in straight-line code. Across a
        // selection the stack emitter may need to emit a producer in both arms.
        bool compact = FitsInteger(map.Item);
        if (!compact && map.Item.Steps.Any(s => s.Activity.Form == Form.Select || !s.Activity.Guards.IsEmpty))
            throw new InvalidDataException("Conditional map CIL supports up to 32 slots and 64 expanded occurrences.");

        var item = api.DefineMethod(name, MethodAttributes.Private | MethodAttributes.Static,
            typeof(int), [typeof(int)]);
        if (compact) item.SetImplementationFlags(MethodImplAttributes.AggressiveInlining);
        EmitInteger(item, map.Item, checkOverflow);
        return item;
    }
}
