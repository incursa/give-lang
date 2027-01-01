// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.Library;

public static partial class Cil
{
    internal static StreamPlan SelectStream(ImmutableArray<LibraryFunction> functions, string stream)
    {
        var item = functions.SingleOrDefault(f => f.Name == stream)
            ?? throw new InvalidDataException("Stream item must be an exported function.");
        if (functions.Any(f => f.Name == stream + "Stream" || f.Name == stream + "Decisions" ||
            f.Name == stream + "Owned"))
            throw new InvalidDataException("Generated stream name conflicts with an export.");
        return StreamPlan.Create(LibraryPlanning.Create(item));
    }

    // StreamPlan proves the complete item shape before this lowering. Binding
    // order is logical stage order, independent of names or manifest order.
    private static void ExportStream(TypeBuilder api, string name, StreamPlan plan)
    {
        var classify = api.DefineMethod($"<{name}>Tag", MethodAttributes.Private | MethodAttributes.Static,
            typeof(int), [typeof(int)]);
        var body = classify.GetILGenerator();
        body.Emit(OpCodes.Ldarg_0);
        body.Emit(OpCodes.Ldc_I4_0);
        body.Emit(plan.Invert ? OpCodes.Ceq : OpCodes.Cgt_Un);
        body.Emit(OpCodes.Ret);

        EmitDriver(false);
        EmitDriver(true);
        EmitDriver(false, owned: true);

        void EmitDriver(bool prefix, bool owned = false)
        {
            var driver = typeof(OrderedStream).GetMethod(prefix ? nameof(OrderedStream.Decisions)
                : owned ? nameof(OrderedStream.ExecuteOwned) : nameof(OrderedStream.Execute))!;
            string[] names = prefix
                ? ["input", "options", "project", "decide", "cancellationToken"]
                : ["input", "options", "project", "decide", "transform", "commit", "cancellationToken"];
            Type[] args = [.. driver.GetParameters().Where(p => p.ParameterType != typeof(Func<int, int>))
                .Select(p => Contract(p.ParameterType))];
            var method = api.DefineMethod(name + (prefix ? "Decisions" : owned ? "Owned" : "Stream"),
                MethodAttributes.Public | MethodAttributes.Static, typeof(StreamReport), args);
            var il = method.GetILGenerator();
            for (int i = 0; i < args.Length; i++)
            {
                method.DefineParameter(i + 1, ParameterAttributes.None, names[i]);
                if (i == args.Length - 1)
                {
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Ldftn, classify);
                    il.Emit(OpCodes.Newobj, typeof(Func<int, int>).GetConstructor([typeof(object), typeof(IntPtr)])!);
                }
                il.Emit(OpCodes.Ldarg, (short)i);
            }
            il.Emit(OpCodes.Call, driver);
            il.Emit(OpCodes.Ret);
        }
    }
}
