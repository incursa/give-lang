// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using RuntimeLibrary = Monad.Runtime.Library;

namespace Monad.Library;

/// <summary>Persist verified library graphs as ordinary static CLR methods.</summary>
public static partial class Cil
{
    /// <summary>Emit a .NET library whose exports take source parameters followed by
    /// their required CLR delegates in manifest order. Exports with reads or ordered calls also take
    /// a final cancellation token and return a task.</summary>
    /// <remarks>Each invocation supplies its own callbacks. A pure callback runs
    /// once per demanded call slot, even if multiple consumers share that slot.
    /// A delegate takes one or two source arguments in order. A read delegate
    /// also receives the invocation token last and returns a typed task.
    /// Each array argument and result crosses the callback boundary as a separate
    /// snapshot, including two arguments that refer to the same source value.
    /// An optional stream export adds a synchronous borrowed-buffer entry and
    /// a decision-only entry after verifying the entire item graph.
    /// Purity is a caller guarantee. Callback failures propagate to the caller.</remarks>
    public static byte[] Emit(string assemblyName, string typeName, ImmutableArray<LibraryFunction> functions,
        string? stream = null)
    {
        if (!QualifiedName(assemblyName) || assemblyName.Equals("Monad.Runtime", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid or reserved library assembly name.");
        if (!QualifiedName(typeName)) throw new InvalidDataException("Invalid library type name.");
        if (functions.IsDefaultOrEmpty || functions.Length > 64)
            throw new InvalidDataException("Expected 1 to 64 library exports.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var plans = new Plan[functions.Length];
        for (int i = 0; i < functions.Length; i++)
        {
            var function = functions[i];
            plans[i] = LibraryPlanning.Create(function);
            if (!names.Add(function.Name)) throw new InvalidDataException($"Duplicate export '{function.Name}'.");
        }

        // Direct callers can combine verified graphs from unrelated projects.
        // Check their joint namespace and reject inconsistent signatures.
        // ImmutableArray equality is storage identity. Separate compilations
        // of the same declaration need structural group comparison here.
        var imports = functions.SelectMany(f => f.ClrImports)
            .DistinctBy(i => (Contract: i with { Groups = default },
                Groups: i.Groups.IsDefault ? null : string.Join(",", i.Groups.Order(StringComparer.Ordinal))))
            .ToImmutableArray();
        ClrImport.ValidateAll(imports);
        foreach (var import in imports)
            if (names.Contains(import.Name) || functions.Any(f => f.ParameterNames.Contains(import.Name)))
                throw new InvalidDataException($"CLR import '{import.Name}' conflicts with an export or parameter.");

        var identity = new AssemblyName { Name = assemblyName, Version = new Version(1, 0, 0, 0) };
        var assembly = new PersistedAssemblyBuilder(identity, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule(assemblyName + ".dll");
        var api = module.DefineType(typeName, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed,
            Contract(typeof(object)));
        foreach (var (function, plan) in functions.Zip(plans))
        {
            var reachable = plan.ReachableSlots();
            var choice = ChooseBody(plan, reachable);
            switch (choice.Strategy)
            {
                case Body.AsyncSequence: ExportSequence(api, function, plan, reachable); break;
                case Body.AsyncIndependent: ExportIndependent(api, function, plan); break;
                case Body.AsyncFrame: ExportAsync(api, function, plan); break;
                case Body.IntegerStack: ExportInteger(api, function, plan, choice.InlineHint); break;
                case Body.IntegerRegions: ExportRegions(api, function, plan, reachable, choice.SharedSlots); break;
                case Body.GetterFrame: Export(api, function, reachable); break;
                default: throw new InvalidOperationException("Unknown scalar lowering.");
            }
        }
        if (stream != null)
        {
            ExportStream(api, stream, SelectStream(functions, stream));
        }
        api.CreateType();
        return Serialize(assembly);
    }

    // A single call can traverse a whole input. OSR can optimize the loop
    // while leaving its per-item callees at Tier 0. Select both by their
    // role in an already lowered kernel. Keep dispatch, I/O and arbitrary
    // user code eligible for normal tiering and dynamic PGO.
    private static void MarkKernel(MethodBuilder method) =>
        method.SetImplementationFlags(method.GetMethodImplementationFlags() |
            MethodImplAttributes.AggressiveOptimization);

    private static ILGenerator KernelBody(MethodBuilder method)
    {
        MarkKernel(method);
        return method.GetILGenerator();
    }

    private static byte[] Serialize(PersistedAssemblyBuilder assembly, NumericCil? numeric = null, MethodBuilder? main = null)
    {
        // Set the COFF timestamp to zero. PersistedAssemblyBuilder also generates
        // a fresh MVID, so derive its replacement from the image with that GUID cleared.
        var metadata = assembly.GenerateMetadata(out var il, out var fields);
        var pe = new ManagedPEBuilder(main == null ? PEHeaderBuilder.CreateLibraryHeader() :
            PEHeaderBuilder.CreateExecutableHeader(), new MetadataRootBuilder(metadata),
            il, fields, entryPoint: main == null ? default : (MethodDefinitionHandle)MetadataTokens.Handle(main.MetadataToken),
            deterministicIdProvider: _ => new BlobContentId(Guid.Empty, 0));
        var content = new BlobBuilder();
        pe.Serialize(content);
        var image = content.ToArray();
        using var reader = new PEReader(new MemoryStream(image, writable: false));
        var tables = reader.GetMetadataReader();
        if (numeric != null)
            HideDataTypes(image, reader.PEHeaders.MetadataStartOffset, tables, assembly, numeric);
        var handle = tables.GetModuleDefinition().Mvid;
        // GUID heap handles are one-based indices into an array of 16-byte values.
        int offset = checked(reader.PEHeaders.MetadataStartOffset + tables.GetHeapMetadataOffset(HeapIndex.Guid)
            + (MetadataTokens.GetHeapOffset(handle) - 1) * 16);
        var mvid = image.AsSpan(offset, 16);
        if (handle.IsNil || new Guid(mvid) != tables.GetGuid(handle))
            throw new InvalidDataException("Expected an encoded module identifier.");
        mvid.Clear();
        BlobContentId.FromHash(SHA256.HashData(image)).Guid.TryWriteBytes(mvid);
        return image;
    }

    // Public signatures reference System.Runtime, including nested Task<T> arguments.
    // Keep the actual runtime types for method lookup and private implementation fields.
    private static Type Contract(Type type) =>
        type.IsGenericType || type == typeof(CancellationToken) || type == typeof(object)
            ? new RuntimeContract(type) : type;

    private sealed class RuntimeContract(Type type) : TypeDelegator(type)
    {
        public override Type UnderlyingSystemType => this;
        public override Assembly Assembly { get; } = type.Assembly == typeof(RuntimeLibrary).Assembly
            ? type.Assembly : Assembly.Load("System.Runtime");
        public override Module Module => Assembly.ManifestModule;
        public override bool IsGenericType => typeImpl.IsGenericType;
        public override bool IsGenericTypeDefinition => typeImpl.IsGenericTypeDefinition;
        public override Type GetGenericTypeDefinition() => Contract(typeImpl.GetGenericTypeDefinition());
        public override Type[] GetGenericArguments() => typeImpl.GetGenericArguments().Select(Contract).ToArray();
    }

    private static Type CallbackRuntimeType(ClrImport import)
    {
        var first = Clr(import.Input);
        var result = Clr(import.Output);
        return (import.Effect, import.SecondInput) switch
        {
            (ClrEffect.Pure, null) => typeof(Func<,>).MakeGenericType(first, result),
            (ClrEffect.Pure, { } second) => typeof(Func<,,>).MakeGenericType(first, Clr(second), result),
            (ClrEffect.Read or ClrEffect.Ordered, null) => typeof(Func<,,>).MakeGenericType(first, typeof(CancellationToken),
                typeof(Task<>).MakeGenericType(result)),
            (ClrEffect.Read or ClrEffect.Ordered, { } second) => typeof(Func<,,,>).MakeGenericType(first, Clr(second),
                typeof(CancellationToken), typeof(Task<>).MakeGenericType(result)),
            _ => throw new InvalidDataException("Unknown CLR callback effect.")
        };
    }

    private static Type CallbackType(ClrImport import)
    {
        var type = CallbackRuntimeType(import);
        return Contract(import.Groups.IsDefault ? type : typeof(Monad.Runtime.ResourceMethod<>).MakeGenericType(type));
    }

    private static bool QualifiedName(string name) => name is { Length: > 0 and <= 200 } &&
        name.Split('.').All(part => part.Length != 0 && SyntaxFacts.IsIdentifierStartCharacter(part[0]) &&
            part.All(SyntaxFacts.IsIdentifierPartCharacter));

    private static Type Clr(TextKind kind) => kind switch
    {
        TextKind.Int => typeof(int),
        TextKind.Text => typeof(string),
        TextKind.Bytes => typeof(byte[]),
        TextKind.Lines => typeof(string[]),
        _ => throw new InvalidDataException("Unknown library value kind.")
    };

    private static MethodInfo Runtime(string name, params Type[] args) =>
        typeof(RuntimeLibrary).GetMethod(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.ExactBinding, args)
        ?? throw new InvalidDataException($"Missing runtime operation '{name}'.");

    private static MethodBuilder DefineScalar(TypeBuilder api, LibraryFunction function) =>
        api.DefineMethod(function.Name, MethodAttributes.Public | MethodAttributes.Static |
            MethodAttributes.HideBySig, Clr(function.ReturnKind),
            [.. function.ParameterKinds.Select(Clr), .. function.ClrImports.Select(CallbackType)]);

    // The body can omit unreachable work. The public call must still validate
    // every argument (including arrays) and every delegate, in signature order.
    private static void BindInputs(MethodBuilder method, LibraryFunction function,
        LocalBuilder? frame = null, FieldBuilder?[]? values = null, Dictionary<string, FieldBuilder>? callbacks = null)
    {
        var il = method.GetILGenerator();
        for (int i = 0; i < function.ParameterKinds.Length; i++)
        {
            method.DefineParameter(i + 1, ParameterAttributes.None, function.ParameterNames[i]);
            var field = values?[i + 1];
            var type = Clr(function.ParameterKinds[i]);
            if (field == null && type == typeof(int)) continue;
            if (field != null) il.Emit(OpCodes.Ldloca, frame!);
            il.Emit(OpCodes.Ldarg, (short)i);
            il.Emit(OpCodes.Call, Runtime(nameof(RuntimeLibrary.Validate), type));
            if (field != null) il.Emit(OpCodes.Stfld, field);
            else il.Emit(OpCodes.Pop);
        }
        for (int i = 0; i < function.ClrImports.Length; i++)
        {
            var import = function.ClrImports[i];
            int index = function.ParameterKinds.Length + i;
            method.DefineParameter(index + 1, ParameterAttributes.None, import.Name);
            il.Emit(OpCodes.Ldarg, (short)index);
            il.Emit(OpCodes.Ldstr, import.Name);
            il.Emit(OpCodes.Call, typeof(ArgumentNullException).GetMethod(nameof(ArgumentNullException.ThrowIfNull),
                [typeof(object), typeof(string)])!);
            if (callbacks != null && callbacks.TryGetValue(import.Name, out var field))
            {
                il.Emit(OpCodes.Ldloca, frame!);
                il.Emit(OpCodes.Ldarg, (short)index);
                il.Emit(OpCodes.Stfld, field);
            }
        }
    }

    private static void Export(TypeBuilder api, LibraryFunction function, ImmutableArray<int> reachable)
    {
        // Both inline and adaptive sites use typed stack frames. Only
        // scheduled siblings need their own snapshot.
        var graph = function.Graph;
        bool adaptive = Decide(function).Left.HasValue;
        var frame = api.DefineNestedType($"<{function.Name}>Frame",
            TypeAttributes.NestedPrivate | TypeAttributes.SequentialLayout | TypeAttributes.Sealed,
            typeof(ValueType));
        var site = adaptive ? Site(frame, function.Name, graph.Nodes[graph.Result - 1]) : null;
        var callbacks = new Dictionary<string, FieldBuilder>(StringComparer.Ordinal);
        foreach (var import in function.ClrImports)
            if (reachable.Any(id => graph.Nodes[id - 1].Resource == import.Name))
                callbacks.Add(import.Name, frame.DefineField($"Callback{callbacks.Count}",
                    CallbackRuntimeType(import), FieldAttributes.Assembly));
        var values = new FieldBuilder[graph.Nodes.Length + 1];
        var getters = new MethodBuilder[graph.Nodes.Length + 1];
        foreach (int id in reachable)
        {
            var node = graph.Nodes[id - 1];
            var type = Clr(node.Kind);
            values[node.Id] = frame.DefineField($"Value{node.Id}", type, FieldAttributes.Assembly);
            getters[node.Id] = frame.DefineMethod($"Get{node.Id}", MethodAttributes.Assembly, type, Type.EmptyTypes);
            // Verified inputs, guards and ordering edges refer only to earlier methods.
            Getter(frame, graph, node, values[node.Id], getters, callbacks, node.Id == graph.Result ? site : null);
        }

        var result = Clr(function.ReturnKind);
        var method = DefineScalar(api, function);
        method.InitLocals = true;
        var il = method.GetILGenerator();
        var local = il.DeclareLocal(frame);
        BindInputs(method, function, local, values, callbacks);
        il.Emit(OpCodes.Ldloca, local);
        il.Emit(OpCodes.Call, getters[graph.Result]);
        il.Emit(OpCodes.Call, Runtime(nameof(RuntimeLibrary.Validate), result));
        il.Emit(OpCodes.Ret);
        frame.CreateType();
    }

    private static void Getter(TypeBuilder frame, DataGraph graph, DataNode node, FieldBuilder value,
        MethodBuilder[] getters, Dictionary<string, FieldBuilder> callbacks, FieldBuilder? site)
    {
        var il = getters[node.Id].GetILGenerator();
        var cached = il.DefineLabel();
        void Load(int id)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, getters[id]);
        }

        if (node.Op != "Parameter")
        {
            var done = frame.DefineField($"Done{node.Id}", typeof(bool), FieldAttributes.Private);
            var settled = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, done);
            il.Emit(OpCodes.Brtrue, cached);

            // Guards run before prerequisites. Only After can reach a skipped node,
            // and it discards the value. A thrown prerequisite aborts this call.
            foreach (int guard in node.Guards)
            {
                Load(Math.Abs(guard));
                il.Emit(guard > 0 ? OpCodes.Brfalse : OpCodes.Brtrue, settled);
            }
            foreach (int id in node.After)
            {
                Load(id);
                il.Emit(OpCodes.Pop);
            }

            il.Emit(OpCodes.Ldarg_0);
            if (node.Op == "Const")
                il.Emit(OpCodes.Ldc_I4, node.Literal!.Value);
            else if (node.Op == "ClrCall")
            {
                // Invoke a typed delegate directly, preserving the caller's exception.
                // Reject invalid output before caching, even for a serial prerequisite.
                var callback = callbacks[node.Resource!];
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, callback);
                foreach (int input in node.Inputs)
                {
                    Load(input);
                    // Copy each occurrence independently, even for repeated slot IDs.
                    var kind = graph.Nodes[input - 1].Kind;
                    if (kind is TextKind.Bytes or TextKind.Lines)
                        il.Emit(OpCodes.Call, Runtime(nameof(RuntimeLibrary.Validate), Clr(kind)));
                }
                il.Emit(OpCodes.Callvirt, callback.FieldType.GetMethod("Invoke")!);
                il.Emit(OpCodes.Call, Runtime(nameof(RuntimeLibrary.Validate), Clr(node.Kind)));
            }
            else if (node.Op == "Select")
            {
                var otherwise = il.DefineLabel();
                var selected = il.DefineLabel();
                Load(node.Inputs[0]);
                il.Emit(OpCodes.Brfalse, otherwise);
                Load(node.Inputs[1]);
                il.Emit(OpCodes.Br, selected);
                il.MarkLabel(otherwise);
                Load(node.Inputs[2]);
                il.MarkLabel(selected);
            }
            else
            {
                if (site != null) Pair(frame, il, site, node, getters);
                else foreach (int input in node.Inputs) Load(input);
                switch (node.Op)
                {
                    case "Copy": break;
                    case "Add": il.Emit(OpCodes.Add); break;
                    case "Sub": il.Emit(OpCodes.Sub); break;
                    case "Mul": il.Emit(OpCodes.Mul); break;
                    case "Less": il.Emit(OpCodes.Clt); break;
                    default:
                        var args = node.Inputs.Select(id => Clr(graph.Nodes[id - 1].Kind)).ToArray();
                        il.Emit(OpCodes.Call, Runtime(node.Op, args));
                        break;
                }
            }
            il.Emit(OpCodes.Stfld, value);
            il.MarkLabel(settled);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Stfld, done);
        }
        il.MarkLabel(cached);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, value);
        il.Emit(OpCodes.Ret);
    }
}
