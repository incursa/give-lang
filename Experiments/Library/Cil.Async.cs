// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.Library;

public static partial class Cil
{
    // All async paths validate every declared callback synchronously,
    // including dormant operations and already-cancelled invocations.
    private static MethodBuilder AsyncEntry(TypeBuilder api, LibraryFunction function)
    {
        var parameters = function.ParameterKinds.Select(Clr).ToArray();
        var result = Clr(function.ReturnKind);
        var imports = function.ClrImports;
        int token = parameters.Length + imports.Length;
        var method = api.DefineMethod(function.Name, MethodAttributes.Public | MethodAttributes.Static |
            MethodAttributes.HideBySig, Contract(typeof(Task<>).MakeGenericType(result)),
            [.. parameters, .. imports.Select(CallbackType), Contract(typeof(CancellationToken))]);
        var entry = method.GetILGenerator();
        for (int i = 0; i < parameters.Length; i++)
            method.DefineParameter(i + 1, ParameterAttributes.None, function.ParameterNames[i]);
        for (int i = 0; i < imports.Length; i++)
        {
            var import = imports[i];
            int argument = parameters.Length + i;
            method.DefineParameter(argument + 1, ParameterAttributes.None, import.Name);
            entry.Emit(OpCodes.Ldarg, (short)argument);
            entry.Emit(OpCodes.Ldstr, import.Name);
            entry.Emit(OpCodes.Call, typeof(ArgumentNullException).GetMethod("ThrowIfNull", [typeof(object), typeof(string)])!);
        }
        method.DefineParameter(token + 1, ParameterAttributes.None, "cancellationToken");
        return method;
    }

    // The CLR initializes a private plan once per export. Never put caller
    // arguments, provider delegates, cancellation or memoized results in it.
    private static void ExportAsync(TypeBuilder api, LibraryFunction function, Plan computation)
    {
        // LibraryFunction supplies only the public ABI after lowering. The
        // operation stream, roots and all dependency edges come from the plan.
        static Type MachineType(string name) => name switch
        {
            "int" => typeof(int), "text" => typeof(string),
            "bytes" => typeof(byte[]), "lines" => typeof(string[]),
            _ => throw new InvalidDataException($"Unsupported plan type '{name}'.")
        };
        var parameters = function.ParameterKinds.Select(Clr).ToArray();
        var result = Clr(function.ReturnKind);
        var imports = function.ClrImports;
        int token = parameters.Length + imports.Length;
        var entry = AsyncEntry(api, function).GetILGenerator();
        var holder = api.DefineNestedType($"<{function.Name}>Plan",
            TypeAttributes.NestedPrivate | TypeAttributes.Abstract | TypeAttributes.Sealed, typeof(object));
        var plan = holder.DefineField("Plan", typeof(AsyncFrame),
            FieldAttributes.Static | FieldAttributes.Assembly | FieldAttributes.InitOnly);
        var il = holder.DefineTypeInitializer().GetILGenerator();
        var frame = il.DeclareLocal(typeof(AsyncFrame));
        var callbacks = new Dictionary<string, (ClrImport Import, int Argument)>(StringComparer.Ordinal);
        for (int i = 0; i < imports.Length; i++)
            callbacks.Add(imports[i].Name, (imports[i], parameters.Length + i));
        var values = entry.DeclareLocal(typeof(object[]));
        entry.Emit(OpCodes.Ldc_I4, token);
        entry.Emit(OpCodes.Newarr, typeof(object));
        entry.Emit(OpCodes.Stloc, values);
        for (int i = 0; i < token; i++)
        {
            entry.Emit(OpCodes.Ldloc, values);
            entry.Emit(OpCodes.Ldc_I4, i);
            entry.Emit(OpCodes.Ldarg, (short)i);
            if (i < parameters.Length)
            {
                var type = parameters[i];
                entry.Emit(OpCodes.Call, Runtime("Validate", type));
                if (type.IsValueType) entry.Emit(OpCodes.Box, type);
            }
            entry.Emit(OpCodes.Stelem_Ref);
        }
        entry.Emit(OpCodes.Ldsfld, plan);
        entry.Emit(OpCodes.Ldc_I4, computation.Result);
        entry.Emit(OpCodes.Ldloc, values);
        entry.Emit(OpCodes.Ldarg, (short)token);
        entry.Emit(OpCodes.Callvirt, typeof(AsyncFrame).GetMethod(nameof(AsyncFrame.Invoke))!.MakeGenericMethod(result));
        entry.Emit(OpCodes.Ret);

        il.Emit(OpCodes.Ldc_I4, computation.Steps.Length);
        il.Emit(OpCodes.Newobj, typeof(AsyncFrame).GetConstructor([typeof(int)])!);
        il.Emit(OpCodes.Stloc, frame);

        foreach (var (import, argument) in callbacks.Values)
        {
            if (import.Groups.IsDefault) continue;
            LoadFrame(argument);
            il.Emit(OpCodes.Ldstr, import.Resource!);
            il.Emit(OpCodes.Ldc_I4, import.Groups.Length);
            il.Emit(OpCodes.Newarr, typeof(string));
            for (int i = 0; i < import.Groups.Length; i++)
            {
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldstr, import.Groups[i]);
                il.Emit(OpCodes.Stelem_Ref);
            }
            Call(nameof(AsyncFrame.BindResource));
        }

        foreach (var step in computation.Steps)
        {
            var node = step.Activity;
            LoadFrame(node.Id);
            foreach (int input in node.Inputs) il.Emit(OpCodes.Ldc_I4, input);
            switch (node.Form)
            {
                case Form.Argument:
                    il.Emit(OpCodes.Ldc_I4, node.Literal!.Value);
                    Call(nameof(AsyncFrame.Argument));
                    break;
                case Form.Constant:
                    il.Emit(OpCodes.Ldc_I4, node.Literal!.Value);
                    il.Emit(OpCodes.Box, typeof(int));
                    Call(nameof(AsyncFrame.Value));
                    break;
                case Form.Select: Call(nameof(AsyncFrame.Select)); break;
                case Form.Apply when node.Name == "Copy": Call(nameof(AsyncFrame.Copy)); break;
                case Form.Apply when node.Name.StartsWith("host.", StringComparison.Ordinal):
                    var (import, argument) = callbacks[node.Name["host.".Length..]];
                    il.Emit(OpCodes.Ldc_I4, argument);
                    il.Emit(OpCodes.Ldstr, function.Name);
                    il.Emit(OpCodes.Ldstr, import.Name);
                    if (import.SecondInput is { } second)
                        Call(!import.Groups.IsDefault ? nameof(AsyncFrame.BindGroupedTwo) :
                            import.Effect != ClrEffect.Pure ? nameof(AsyncFrame.BindReadTwo) : nameof(AsyncFrame.BindPureTwo),
                            Clr(import.Input), Clr(second), Clr(import.Output));
                    else
                        Call(!import.Groups.IsDefault ? nameof(AsyncFrame.BindGroupedOne) :
                            import.Effect != ClrEffect.Pure ? nameof(AsyncFrame.BindReadOne) : nameof(AsyncFrame.BindPureOne),
                            Clr(import.Input), Clr(import.Output));
                    break;
                default:
                    var inputs = node.Inputs.Select(id => MachineType(computation.Steps[id - 1].Activity.Type)).ToArray();
                    var implementation = node.Name is "Add" or "Sub" or "Mul" or "Less"
                        ? typeof(AsyncFrame).GetMethod(node.Name, inputs)! : Runtime(node.Name, inputs);
                    Type[] signature = [.. inputs, MachineType(node.Type)];
                    var callback = (inputs.Length == 1 ? typeof(Func<,>) : typeof(Func<,,>)).MakeGenericType(signature);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Ldftn, implementation);
                    il.Emit(OpCodes.Newobj, callback.GetConstructor([typeof(object), typeof(IntPtr)])!);
                    Call(inputs.Length == 1 ? nameof(AsyncFrame.Unary) : nameof(AsyncFrame.Binary), signature);
                    break;
            }

            if (!node.Guards.IsEmpty || !node.After.IsEmpty)
            {
                LoadFrame(node.Id);
                EmitIds(node.Guards.AsSpan());
                EmitIds(node.After.AsSpan());
                Call(nameof(AsyncFrame.Gate));
            }
            // Wrap the guard itself so skipping this occurrence cannot drop
            // an earlier obligation or hide a failure on the same resource.
            if (!step.Predecessors.IsDefaultOrEmpty)
            {
                LoadFrame(node.Id);
                EmitIds(step.Predecessors.AsSpan());
                Call(nameof(AsyncFrame.OrderAll));
            }
            else if (step.Previous is int previous)
            {
                LoadFrame(node.Id);
                il.Emit(OpCodes.Ldc_I4, previous);
                Call(nameof(AsyncFrame.Order));
            }
        }
        if (computation.Roots.Length > 1)
        {
            il.Emit(OpCodes.Ldloc, frame);
            EmitIds(computation.Roots.AsSpan());
            Call(nameof(AsyncFrame.Completions));
        }
        il.Emit(OpCodes.Ldloc, frame);
        il.Emit(OpCodes.Stsfld, plan);
        il.Emit(OpCodes.Ret);
        holder.CreateType();

        void LoadFrame(int id)
        {
            il.Emit(OpCodes.Ldloc, frame);
            il.Emit(OpCodes.Ldc_I4, id);
        }

        void Call(string name, params Type[] arguments)
        {
            var target = typeof(AsyncFrame).GetMethod(name)!;
            il.Emit(OpCodes.Callvirt, arguments.Length == 0 ? target : target.MakeGenericMethod(arguments));
        }

        void EmitIds(ReadOnlySpan<int> ids)
        {
            il.Emit(OpCodes.Ldc_I4, ids.Length);
            il.Emit(OpCodes.Newarr, typeof(int));
            for (int i = 0; i < ids.Length; i++)
            {
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldc_I4, ids[i]);
                il.Emit(OpCodes.Stelem_I4);
            }
        }
    }
}
