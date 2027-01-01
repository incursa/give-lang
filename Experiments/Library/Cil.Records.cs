// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>One checked invocation with a typed, all-or-nothing record result.
    /// Status codes match EmitNumeric. No Give runtime is needed by the caller.</summary>
    /// <remarks>A sole bytes parameter becomes a ReadOnlySpan&lt;byte&gt;.
    /// Keep its contents stable for the synchronous call. No reference to
    /// the input survives the call.</remarks>
    public static byte[] EmitRecord(ScalarPlan plan)
    {
        var decoder = VarIntLowering.Reader(plan);
        if (decoder == null) NumericTarget.Validate(plan, record: true);
        var core = new RecordCore();
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("GiveRecords") { Version = new Version(1, 0, 0, 0) }, core);
        var module = assembly.DefineDynamicModule("GiveRecords.dll");
        var records = new RecordApi(module, plan, core.ValueBase);
        var api = module.DefineType("Give.Generated.Records",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, Contract(typeof(object)));
        var result = records.Output.MakeByRefType();
        var run = api.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static, typeof(int),
            records.Input is { } input ? [input, result] : [result]);
        if (records.Input != null) run.DefineParameter(1, ParameterAttributes.In, "input");
        run.DefineParameter(records.Input == null ? 1 : 2, ParameterAttributes.Out, "value");
        if (decoder != null)
        {
            EmitDecoder(run.GetILGenerator(), records, decoder);
            api.CreateType();
            return Serialize(assembly);
        }
        var target = new NumericCil(api, run.GetILGenerator(), records);
        target.Build(plan, null);
        api.CreateType();
        return Serialize(assembly, target);
    }

    // PersistedAssemblyBuilder identifies structs by comparing their base
    // against the core assembly's System.ValueType. Use the same reference
    // for that comparison and the public base, so signatures encode VALUETYPE
    // and ordinary C# callers need only the System.Runtime reference assembly.
    private sealed class RecordCore : Assembly
    {
        internal readonly Type ValueBase = new RuntimeContract(typeof(ValueType));

        public override Type? GetType(string name, bool throwOnError, bool ignoreCase) =>
            name.Equals("System.ValueType", ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                ? ValueBase : typeof(object).Assembly.GetType(name, throwOnError, ignoreCase);
    }

    // Keep the nominal shape at the CLR boundary. Only the internal numeric
    // schedule sees the plan's depth-first, canonical 64-bit cells.
    private sealed class RecordApi
    {
        private sealed record Product(RecordLayout Layout, TypeBuilder Type,
            FieldBuilder[] Fields, ConstructorBuilder Constructor);

        private readonly Dictionary<string, Product> products = new(StringComparer.Ordinal);
        private readonly Type valueBase;
        private readonly ModuleBuilder module;
        private readonly ScalarPlan plan;
        public Type? Input { get; }
        public Type Output { get; }
        public bool Writer => plan.Output == "bytes";
        public RecordLayout.Field? Payload { get; }
        public byte Destination => (byte)(Payload != null ? 2 : Input == null ? 0 : 1);
        public OpCode OutputAddress => Input == null ? OpCodes.Ldarg_0 : OpCodes.Ldarg_1;

        internal RecordApi(ModuleBuilder module, ScalarPlan plan, Type valueBase)
        {
            this.valueBase = valueBase;
            this.module = module;
            this.plan = plan;
            if (Writer) Payload = NumericTarget.Payload(plan);
            if (plan.Input == "bytes") Input = Contract(typeof(ReadOnlySpan<byte>));
            else if (plan.Input != null) Input = Port(plan.Input, plan.InputLayout);
            Output = Writer ? typeof(int) : ProductType(plan.OutputLayout!);
        }

        private Type Port(string type, RecordLayout? layout) => layout != null ? ProductType(layout) : type switch
        {
            "bool" => typeof(bool), "sbyte" => typeof(sbyte), "byte" => typeof(byte),
            "short" => typeof(short), "ushort" => typeof(ushort), "int" => typeof(int),
            "uint" => typeof(uint), "long" => typeof(long), "ulong" => typeof(ulong),
            _ => throw new InvalidDataException($"GV3010: Expected a fixed-width integer or bool field, got {type}.")
        };

        private Type ProductType(RecordLayout layout)
        {
            if (products.TryGetValue(layout.Name, out var existing))
            {
                if (existing.Layout.Descriptor != layout.Descriptor)
                    throw new InvalidDataException($"GV3010: Conflicting layouts for {layout.Name}.");
                return existing.Type;
            }
            // A borrowed top-level field is a separate span argument.
            // Keep the generated metadata type free of references.
            var members = layout.Fields.Where(f => !ReferenceEquals(f, Payload)).ToArray();
            var types = members.Select(f => Port(f.Type, f.Child)).ToArray();
            string prefix = Writer ? "Give.Generated.WriterValues." : "Give.Generated.Values.";
            var type = module.DefineType(prefix + layout.Name,
                TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout, valueBase);
            var init = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, types);
            var fields = new FieldBuilder[types.Length];
            var il = init.GetILGenerator();
            for (int i = 0; i < types.Length; i++)
            {
                string name = members[i].Name;
                if (name == layout.Name)
                    throw new InvalidDataException("GV3010: A C# field must have a different name from its record.");
                fields[i] = type.DefineField(name, types[i], FieldAttributes.Public | FieldAttributes.InitOnly);
                init.DefineParameter(i + 1, ParameterAttributes.None, name);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg, (short)(i + 1));
                il.Emit(OpCodes.Stfld, fields[i]);
            }
            il.Emit(OpCodes.Ret);
            type.CreateType();
            products.Add(layout.Name, new(layout, type, fields, init));
            return type;
        }

        internal void LoadInputs(ILGenerator il, LocalBuilder[] locals)
        {
            if (Input == null) return;
            if (plan.Input == "bytes")
            {
                il.Emit(OpCodes.Ldarga_S, (byte)0);
                il.Emit(OpCodes.Call, typeof(ReadOnlySpan<byte>).GetProperty("Length")!.GetMethod!);
                il.Emit(OpCodes.Conv_I8);
                il.Emit(OpCodes.Stloc, locals[0]);
                return;
            }
            int index = 0;
            var path = new List<FieldBuilder>();
            Read(plan.Input!, plan.InputLayout);

            void Read(string type, RecordLayout? layout)
            {
                if (layout != null)
                {
                    var fields = products[layout.Name].Fields;
                    int fieldIndex = 0;
                    foreach (var member in layout.Fields)
                    {
                        if (ReferenceEquals(member, Payload))
                        {
                            il.Emit(OpCodes.Ldarga_S, (byte)1);
                            il.Emit(OpCodes.Call, typeof(ReadOnlySpan<byte>).GetProperty("Length")!.GetMethod!);
                            il.Emit(OpCodes.Conv_I8);
                            il.Emit(OpCodes.Stloc, locals[index++]);
                            continue;
                        }
                        path.Add(fields[fieldIndex++]);
                        Read(member.Type, member.Child);
                        path.RemoveAt(path.Count - 1);
                    }
                    return;
                }
                if (path.Count == 0) il.Emit(OpCodes.Ldarg_0);
                else
                {
                    il.Emit(OpCodes.Ldarga_S, (byte)0);
                    for (int i = 0; i < path.Count; i++)
                        il.Emit(i == path.Count - 1 ? OpCodes.Ldfld : OpCodes.Ldflda, path[i]);
                }
                il.Emit(type is "uint" or "ulong" ? OpCodes.Conv_U8 : OpCodes.Conv_I8);
                il.Emit(OpCodes.Stloc, locals[index++]);
            }
        }

        internal void Publish(ILGenerator il, LocalBuilder[] locals, int[] fields)
        {
            int index = 0;
            il.Emit(OutputAddress);
            Construct(plan.OutputLayout!);
            il.Emit(OpCodes.Stobj, Output);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);

            void Construct(RecordLayout layout)
            {
                foreach (var field in layout.Fields)
                {
                    if (field.Child != null) Construct(field.Child);
                    else
                    {
                        il.Emit(OpCodes.Ldloc, locals[fields[index++]]);
                        if (field.Type is not ("long" or "ulong")) il.Emit(OpCodes.Conv_I4);
                    }
                }
                il.Emit(OpCodes.Newobj, products[layout.Name].Constructor);
            }
        }
    }
}
