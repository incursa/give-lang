// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>Pin the verified service and provider plans, including their export names
    /// and the service callback order.
    /// This revision detects stale inputs. Eligibility is checked separately at emission.</summary>
    public static string ReadRevision(LibraryFunction service, LibraryFunction provider) =>
        ReadRevision(service, LibraryPlanning.Create(service), provider.Name, LibraryPlanning.Create(provider));

    private static string ReadRevision(LibraryFunction service, Plan call, string provider, Plan implementation)
    {
        var document = PlanDocument.Write([new("service." + service.Name, call), new("provider." + provider, implementation)]);
        // The plan records call order, not the order of delegates in the CLR ABI.
        if (service.ClrImports.Length > 1)
            document += "\nimports:" + string.Join(",", service.ClrImports.Select(i => i.Name));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(document.ReplaceLineEndings("\n"))));
    }

    /// <summary>Emit the ordinary delegate export. For an explicitly matched read,
    /// also emit the same method on a companion type suffixed Bound, without that delegate.
    /// Unsupported bindings leave the ordinary image unchanged.</summary>
    public static byte[] EmitWithBoundRead(string assemblyName, string typeName, LibraryFunction service,
        int slot, string import, LibraryFunction provider, string expectedRevision)
    {
        // Retain all ordinary ABI/identity checks and the exact fallback image.
        byte[] ordinary = Emit(assemblyName, typeName, [service]);
        var call = LibraryPlanning.Create(service);
        var implementation = LibraryPlanning.Create(provider);
        var contract = service.ClrImports.SingleOrDefault(i => i.Name == import);
        if (!QualifiedName(typeName + "Bound") || service.ParameterKinds is not [TextKind.Int] ||
            service.ReturnKind != TextKind.Int || slot <= 1 || slot > call.Steps.Length ||
            contract is not { Input: TextKind.Int, Output: TextKind.Int, SecondInput: null, Effect: ClrEffect.Read } ||
            call.Steps[slot - 1].Activity is not { Form: Form.Apply, Effect: Effect.Read, Type: "int",
                Inputs: [1], After.IsEmpty: true } read || read.Name != "host." + import ||
            call.Steps.Count(s => s.Activity.Effect == Effect.Read) != 1 ||
            !call.ReachableSlots().Contains(slot) || ChooseBody(call).Strategy != Body.AsyncSequence ||
            provider.ParameterKinds is not [TextKind.Int] || provider.ReturnKind != TextKind.Int ||
            !provider.ClrImports.IsEmpty || !FitsInteger(implementation) ||
            implementation.Steps.Any(s => s.Activity is not { Type: "int", Effect: Effect.Pure,
                Guards.IsEmpty: true, After.IsEmpty: true,
                Name: "Parameter" or "Const" or "Copy" or "Add" or "Sub" or "Mul" or "Less" }) ||
            expectedRevision != ReadRevision(service, call, provider.Name, implementation))
            return ordinary;

        (LibraryFunction Function, Plan Plan)? sequence = null;
        if (service.ClrImports.Length == 1)
        {
            if (call.Steps.Length != 2 || call.Result != slot || !read.Guards.IsEmpty) return ordinary;
        }
        else
        {
            if (service.ClrImports.Any(i => i != contract && i.Effect != ClrEffect.Ordered) ||
                call.Steps.Length + implementation.Steps.Length - 1 > 256) return ordinary;
            var reduced = InlineClosedRead(service, slot, contract, provider.Graph);
            var plan = LibraryPlanning.Create(reduced);
            if (ChooseBody(plan).Strategy != Body.AsyncSequence) return ordinary;
            sequence = (reduced, plan);
        }

        var identity = new AssemblyName { Name = assemblyName, Version = new Version(1, 0, 0, 0) };
        var assembly = new PersistedAssemblyBuilder(identity, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule(assemblyName + ".dll");
        const TypeAttributes attributes = TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed;
        var api = module.DefineType(typeName, attributes, Contract(typeof(object)));
        ExportSequence(api, service, call, call.ReachableSlots());
        var fallback = api.CreateType()!.GetMethod(service.Name,
            BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Static)!;
        var bound = module.DefineType(typeName + "Bound", attributes, Contract(typeof(object)));
        ExportBoundRead(bound, service, implementation, contract, fallback, sequence);
        bound.CreateType();
        return Serialize(assembly);
    }

    private static void ExportBoundRead(TypeBuilder bound, LibraryFunction service, Plan implementation,
        ClrImport contract, MethodInfo fallback, (LibraryFunction Function, Plan Plan)? sequence)
    {
        // Only the selected provider is closed. Its entire computation
        // is a verified closed expression over int32 values in this same image.
        const MethodAttributes local = MethodAttributes.Private | MethodAttributes.Static;
        var compute = bound.DefineMethod("<Compute>", local, typeof(int), [typeof(int)]);
        EmitInteger(compute, implementation);
        Type[] signature = [typeof(int), Contract(typeof(CancellationToken))];
        var task = Contract(typeof(Task<int>));
        var provider = bound.DefineMethod("<Read>", local, task, signature);
        var body = provider.GetILGenerator();
        body.Emit(OpCodes.Ldarg_0);
        body.Emit(OpCodes.Call, compute);
        body.Emit(OpCodes.Call, typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(typeof(int)));
        body.Emit(OpCodes.Ret);

        var remaining = service.ClrImports.Remove(contract);
        int token = remaining.Length + 1;
        var method = bound.DefineMethod(service.Name, MethodAttributes.Public | MethodAttributes.Static |
            MethodAttributes.HideBySig, task,
            [typeof(int), .. remaining.Select(CallbackType), Contract(typeof(CancellationToken))]);
        method.DefineParameter(1, ParameterAttributes.None, service.ParameterNames[0]);
        for (int i = 0; i < remaining.Length; i++)
            method.DefineParameter(i + 2, ParameterAttributes.None, remaining[i].Name);
        method.DefineParameter(token + 1, ParameterAttributes.None, "cancellationToken");
        var il = method.GetILGenerator();
        var observed = il.DefineLabel();
        var fast = UnobservedCore.EmitGate(bound, il, (byte)token, observed, provider, sequence);
        for (int i = 0; i <= token; i++) Load(i);
        il.Emit(OpCodes.Call, fast);
        il.Emit(OpCodes.Ret);

        // The checked path gets exactly the same implementation. Keep trace,
        // admission and publication cancellation semantics in a single place.
        il.MarkLabel(observed);
        Load(0);
        int argument = 1;
        foreach (var callback in service.ClrImports)
        {
            if (callback != contract) Load(argument++);
            else
            {
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ldftn, provider);
                il.Emit(OpCodes.Newobj, CallbackRuntimeType(contract).GetConstructor([typeof(object), typeof(IntPtr)])!);
            }
        }
        Load(token);
        il.Emit(OpCodes.Call, fallback);
        il.Emit(OpCodes.Ret);

        void Load(int index)
        {
            if (index == 0) il.Emit(OpCodes.Ldarg_0);
            else if (index == 1) il.Emit(OpCodes.Ldarg_1);
            else il.Emit(OpCodes.Ldarg_S, (byte)index);
        }
    }

    // Emission-only proof. The sole construction site creates a private nested
    // target for the fallthrough of both checks. No provider or user code runs
    // between that decision and the sequence entry's validated frame setup.
    private sealed class UnobservedCore
    {
        private UnobservedCore(TypeBuilder target) => Target = target;
        internal TypeBuilder Target { get; }

        internal static MethodInfo EmitGate(TypeBuilder bound, ILGenerator il, byte token, Label observed,
            MethodInfo provider, (LibraryFunction Function, Plan Plan)? sequence)
        {
            il.Emit(OpCodes.Ldarga_S, token);
            il.Emit(OpCodes.Call, typeof(CancellationToken).GetProperty(nameof(CancellationToken.CanBeCanceled))!.GetMethod!);
            il.Emit(OpCodes.Brtrue, observed);
            il.Emit(OpCodes.Call, typeof(ProviderObservation).GetProperty(nameof(ProviderObservation.IsEnabled))!.GetMethod!);
            il.Emit(OpCodes.Brtrue, observed);
            if (sequence is not { } closed) return provider;

            var core = bound.DefineNestedType("<ClosedSequence>",
                TypeAttributes.NestedPrivate | TypeAttributes.Abstract | TypeAttributes.Sealed, Contract(typeof(object)));
            ExportSequence(core, closed.Function, closed.Plan, closed.Plan.ReachableSlots(), new UnobservedCore(core));
            return core.CreateType()!.GetMethod(closed.Function.Name,
                BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Static)!;
        }
    }
}
