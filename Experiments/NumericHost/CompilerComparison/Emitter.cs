// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using Monad.Computation;
using static System.Reflection.Emit.OpCodes;

namespace CompilerComparison;

// An experiment for the trusted browser compiler fixture. The two exports
// and the private value representations below are local to this comparison.
// Product target selection and the Console ABI stay independent.
internal sealed class Emitter
{
    private readonly PersistedAssemblyBuilder image =
        new(new AssemblyName("CompilerImage"), typeof(object).Assembly);
    private readonly TypeBuilder type;
    private readonly Dictionary<string, MethodBuilder> bodies = new(StringComparer.Ordinal);

    internal Emitter()
    {
        type = image.DefineDynamicModule("CompilerImage.dll").DefineType("Give.Generated.BrowserCompiler",
            TypeAttributes.Public | TypeAttributes.Sealed, typeof(Compiler));
        type.DefineDefaultConstructor(MethodAttributes.Public);
    }

    private MethodBuilder Method(string name, Type result) =>
        type.DefineMethod(name, MethodAttributes.Private | MethodAttributes.Static, result, [typeof(object[])]);

    internal EntryPackage Emit(ReadOnlySpan<byte> model, Stream destination)
    {
        var package = EntryPackage.Read(model);
        if (package.Library != null || package.RecordResults.Count != 0 ||
            package.Exports is not ["Browser.main", "Playground.ErrorOffset"])
            throw new InvalidDataException("Expected the two closed browser compiler entries.");
        var links = package.Link(package.Exports, []);
        foreach (var (name, link) in links)
            if (link.Entry.Inputs is not ["text"] ||
                link.Entry.Output != (name == "Browser.main" ? "bytes" : "int"))
                throw new InvalidDataException($"Unexpected compiler signature for {name}.");

        foreach (var body in package.Definitions)
        {
            string output = body.Plan.Steps[body.Plan.Result - 1].Activity.Type;
            bodies.Add(body.Name, Method("Body" + bodies.Count,
                output.StartsWith("iteration.", StringComparison.Ordinal) ? typeof(object[]) : typeof(object)));
        }
        foreach (var body in package.Definitions)
            new Body(this, body).Write();

        var hash = type.DefineMethod(nameof(Compiler.ModelHash), MethodAttributes.Public |
            MethodAttributes.Virtual | MethodAttributes.HideBySig, typeof(string), Type.EmptyTypes);
        var digest = hash.GetILGenerator();
        digest.Emit(Ldstr, Convert.ToHexStringLower(SHA256.HashData(model)));
        digest.Emit(Ret);
        Export(nameof(Compiler.Compile), "Browser.main", typeof(byte[]));
        Export(nameof(Compiler.ErrorOffset), "Playground.ErrorOffset", typeof(int));
        type.CreateType();
        image.Save(destination);
        return package;
    }

    private void Export(string method, string entry, Type result)
    {
        var wrapper = type.DefineMethod(method, MethodAttributes.Public | MethodAttributes.Virtual |
            MethodAttributes.HideBySig, result, [typeof(string)]);
        var il = wrapper.GetILGenerator();
        il.Emit(Ldc_I4_1);
        il.Emit(Newarr, typeof(object));
        il.Emit(Dup);
        il.Emit(Ldc_I4_0);
        il.Emit(Ldarg_1);
        il.Emit(Stelem_Ref);
        il.Emit(Call, bodies[entry]);
        il.Emit(result.IsValueType ? Unbox_Any : Castclass, result);
        il.Emit(Ret);
    }

    private sealed class Body(Emitter owner, NamedPlan body)
    {
        private readonly Plan plan = body.Plan;
        private readonly Dictionary<int, MethodBuilder> getters = [];
        private ILGenerator il = null!;

        private Activity Op(int id) => plan.Steps[id - 1].Activity;
        private InvalidDataException Unsupported(Activity op) =>
            new($"Compiler comparison cannot emit {op.Name} ({op.Type}) at {body.Name}.{op.Id}.");

        internal void Write()
        {
            // Count every demand, including control and completion edges.
            // Share repeated calculations within one invocation. Single-use
            // producers are emitted at their only use, including branch arms.
            int[] uses = new int[plan.Steps.Length + 1];
            var captured = new bool[uses.Length];
            foreach (var step in plan.Steps)
            {
                var op = step.Activity;
                if (op.Effect != Effect.Pure || op.Resource != null || step.Previous != null ||
                    !step.Predecessors.IsDefaultOrEmpty || !op.Groups.IsDefaultOrEmpty)
                    throw Unsupported(op);
                foreach (int id in op.Inputs) uses[id]++;
                foreach (int id in op.Inputs.Skip(CaptureFrom(op))) captured[id] = true;
                foreach (int id in op.Guards) uses[Math.Abs(id)]++;
                foreach (int id in op.After) uses[id]++;
            }
            foreach (int root in plan.Roots) uses[root]++;
            uses[plan.Result]++;

            foreach (var step in plan.Steps)
            {
                var op = step.Activity;
                if (!op.Guards.IsEmpty || !op.After.IsEmpty ||
                    ((uses[op.Id] > 1 || captured[op.Id]) && op.Form is not (Form.Argument or Form.Constant)))
                    getters.Add(op.Id, owner.Method(owner.bodies[body.Name].Name + "_" + op.Id, typeof(object)));
            }

            foreach (var (id, getter) in getters)
            {
                il = getter.GetILGenerator();
                Getter(Op(id));
            }

            // Slot zero contains the arguments. The other slots hold cached
            // results. Each call and each loop iteration has a fresh frame.
            var method = owner.bodies[body.Name];
            il = method.GetILGenerator();
            il.Emit(Ldc_I4, uses.Length);
            il.Emit(Newarr, typeof(object));
            il.Emit(Dup);
            il.Emit(Ldc_I4_0);
            il.Emit(Ldarg_0);
            il.Emit(Stelem_Ref);
            il.Emit(Starg_S, (byte)0);
            foreach (int root in plan.Roots)
            {
                Load(root);
                il.Emit(Pop);
            }
            Load(plan.Result);
            if (method.ReturnType == typeof(object[])) il.Emit(Castclass, typeof(object[]));
            il.Emit(Ret);
        }

        private void Getter(Activity op)
        {
            var miss = il.DefineLabel();
            il.Emit(Ldarg_0);
            il.Emit(Ldc_I4, op.Id);
            il.Emit(Ldelem_Ref);
            il.Emit(Dup);
            il.Emit(Brfalse, miss);
            il.Emit(Ret);
            il.MarkLabel(miss);
            il.Emit(Pop);
            foreach (int guard in op.Guards)
            {
                var take = il.DefineLabel();
                Integer(Math.Abs(guard));
                il.Emit(guard > 0 ? Brtrue : Brfalse, take);
                il.Emit(Ldnull);
                il.Emit(Ret);
                il.MarkLabel(take);
            }
            foreach (int prior in op.After)
            {
                Load(prior);
                Helper(nameof(Operations.Complete));
            }
            il.Emit(Ldarg_0);
            il.Emit(Ldc_I4, op.Id);
            Value(op);
            il.Emit(Stelem_Ref);
            il.Emit(Ldarg_0);
            il.Emit(Ldc_I4, op.Id);
            il.Emit(Ldelem_Ref);
            il.Emit(Ret);
        }

        private void Load(int id)
        {
            if (!getters.TryGetValue(id, out var method)) Value(Op(id));
            else
            {
                il.Emit(Ldarg_0);
                il.Emit(Call, method);
            }
        }

        private void Integer(int id)
        {
            Load(id);
            il.Emit(Unbox_Any, typeof(int));
        }

        // Arguments and fields can be dormant. An iteration needs its bounds
        // and seed immediately. The remaining values are loop captures.
        private static int CaptureFrom(Activity op)
        {
            if (op.Name is "Record" or "BlockState" || op.Name.StartsWith("call.", StringComparison.Ordinal))
                return 0;
            if (op.Name.StartsWith("IterateRange.", StringComparison.Ordinal)) return 3;
            return Iteration.StepName(op.Name) != null ? 2 : op.Inputs.Length;
        }

        private void Parameter(Activity op)
        {
            il.Emit(Ldarg_0);
            il.Emit(Ldc_I4_0);
            il.Emit(Ldelem_Ref);
            il.Emit(Castclass, typeof(object[]));
            il.Emit(Ldc_I4, op.Literal!.Value);
            il.Emit(Ldelem_Ref);
        }

        private void Bind(int id)
        {
            if (getters.TryGetValue(id, out var getter))
            {
                il.Emit(Ldarg_0);
                il.Emit(Ldnull);
                il.Emit(Ldftn, getter);
                il.Emit(Newobj, typeof(Func<object[], object>).GetConstructor([typeof(object), typeof(IntPtr)])!);
                Helper(nameof(Operations.Defer));
            }
            else if (Op(id).Form == Form.Argument) Parameter(Op(id));
            else Load(id);
        }

        private void Vector(Activity op)
        {
            il.Emit(Ldc_I4, op.Inputs.Length);
            il.Emit(Newarr, typeof(object));
            int delayed = CaptureFrom(op);
            for (int i = 0; i < op.Inputs.Length; i++)
            {
                il.Emit(Dup);
                il.Emit(Ldc_I4, i);
                if (i < delayed) Load(op.Inputs[i]);
                else Bind(op.Inputs[i]);
                il.Emit(Stelem_Ref);
            }
        }

        private void Helper(string name) => il.Emit(Call, typeof(Operations).GetMethod(name,
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            ?? throw new InvalidDataException($"Missing compiler primitive {name}."));

        private void Value(Activity op)
        {
            var inputs = op.Inputs;
            int dot = op.Name.IndexOf('.');
            string name = dot < 0 ? op.Name : op.Name[..dot];
            string target = dot < 0 ? "" : op.Name[(dot + 1)..];
            switch (name)
            {
                case "Parameter":
                    Parameter(op);
                    Helper(nameof(Operations.Force));
                    return;
                case "Const" when op.Type is "int" or "char":
                    il.Emit(Ldc_I4, op.Literal!.Value);
                    il.Emit(Box, typeof(int));
                    return;
                case "Text":
                    il.Emit(Ldstr, op.Text!);
                    return;
                case "Bytes":
                    // Only the private empty columns of the trusted fixture
                    // use byte literals. Output octets are built by Give.
                    var bytes = op.Bytes!.ToArray().AsSpan();
                    if (bytes.Length != 44 || !bytes.StartsWith("GIVECOL1"u8) ||
                        BitConverter.ToInt32(bytes[^4..]) != 0) throw Unsupported(op);
                    il.Emit(Ldc_I4_0);
                    il.Emit(Newarr, typeof(object));
                    return;
                case "Select":
                    var no = il.DefineLabel();
                    var done = il.DefineLabel();
                    Integer(inputs[0]);
                    il.Emit(Brfalse, no);
                    Load(inputs[1]);
                    il.Emit(Br, done);
                    il.MarkLabel(no);
                    Load(inputs[2]);
                    il.MarkLabel(done);
                    return;
                case "call":
                    Vector(op);
                    il.Emit(Call, owner.bodies[target]);
                    return;
                case "Require":
                    Load(inputs[0]);
                    Helper(nameof(Operations.Require));
                    Load(inputs[1]);
                    return;
                case "BlockState" or "Record":
                    Vector(op);
                    Helper(nameof(Operations.ProductOf));
                    return;
                case "BlockResult" or "IterationResult":
                    Vector(op);
                    return;
                case "BlockField" or "Field":
                    int index = int.Parse(target, CultureInfo.InvariantCulture);
                    if (name == "Field")
                    {
                        // Wire offsets count leaves. The array stores direct fields.
                        var fields = RecordLayout.Ports(Op(inputs[0]).Type).First().Layout.Fields;
                        index = fields.IndexOf(fields.Single(f => f.Offset == index));
                    }
                    Load(inputs[0]);
                    il.Emit(Ldc_I4, index);
                    Helper(nameof(Operations.Project));
                    return;
                case "RecordReady":
                    Load(inputs[0]);
                    il.Emit(Pop);
                    il.Emit(Ldc_I4_1);
                    il.Emit(Box, typeof(int));
                    return;
                case "Iterate" or "IterateRange" or "IterateText":
                    Vector(op);
                    il.Emit(Ldnull);
                    il.Emit(Ldftn, owner.bodies[target]);
                    il.Emit(Newobj, typeof(Func<object[], object[]>).GetConstructor([typeof(object), typeof(IntPtr)])!);
                    Helper(name);
                    return;
                case "Copy" or "Flag" or "CastChecked":
                    Load(inputs[0]);
                    if (op.Name == "CastChecked" && op.Type == "char") Helper(nameof(Operations.Character));
                    return;
                case "Truth" or "Not":
                    Integer(inputs[0]);
                    il.Emit(Ldc_I4_0);
                    il.Emit(name == "Truth" ? Cgt_Un : Ceq);
                    il.Emit(Box, typeof(int));
                    return;
                case "Add" or "Sub" or "Mul" or "BitAnd" or "BitOr"
                    or "Less" or "Greater" or "AtMost" or "AtLeast":
                    Integer(inputs[0]);
                    Integer(inputs[1]);
                    il.Emit(name switch
                    {
                        "Add" => Add_Ovf, "Sub" => Sub_Ovf, "Mul" => Mul_Ovf,
                        "BitAnd" => And, "BitOr" => Or,
                        "Less" or "AtLeast" => Clt, _ => Cgt
                    });
                    if (name is "AtMost" or "AtLeast")
                    {
                        il.Emit(Ldc_I4_0);
                        il.Emit(Ceq);
                    }
                    il.Emit(Box, typeof(int));
                    return;
                case "CodePoint":
                    Load(inputs[0]);
                    Helper(nameof(Operations.FormatPrimitive));
                    return;
                case "ColumnAppend" or "ColumnCount" or "ColumnGet" or "ColumnSet"
                    when target is "int" or "char" or "text" or "bytes" or "bool":
                case "CountAppend" or "CountReplace" or "Mod" or "Shr" or "Same" or "Different"
                    or "Concat" or "Length" or "FormatInt" or "FormatPrimitive" or "CodePointCount"
                    or "CodePointAt" or "CodePointRange" or "Byte" or "ByteCount" or "Utf8" or "Unhex"
                    or "ConcatBytes":
                    foreach (int id in inputs) Load(id);
                    Helper(name);
                    return;
                default:
                    throw Unsupported(op);
            }
        }
    }
}
