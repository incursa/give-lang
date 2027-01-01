// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;
using Monad.Runtime;
using static System.Reflection.Emit.OpCodes;
using Bcl = Monad.Runtime.Library;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>Compile a closed Console application to a deterministic CLI
    /// executable. Its only application dependency is the Give runtime BCL.</summary>
    public static byte[] EmitConsole(EntryPackage package)
    {
        var program = new ConsoleTarget.Program(package, allowText: true);
        var image = new PersistedAssemblyBuilder(new AssemblyName("GiveConsole")
            { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var type = image.DefineDynamicModule("GiveConsole.dll").DefineType("Give.Generated.Program",
            TypeAttributes.Public | TypeAttributes.Sealed, typeof(ConsoleProgram));
        var main = new ConsoleImage(type, program).Build();
        type.CreateType();
        return Serialize(image, main: main);
    }

    private sealed class ConsoleImage(TypeBuilder type, ConsoleTarget.Program program) : ConsoleTarget
    {
        private readonly FieldBuilder[] data = new FieldBuilder[program.Cells.Count + 1];
        private readonly FieldBuilder?[] saved = new FieldBuilder?[program.Cells.Count + 1];
        private readonly MethodBuilder?[] need = new MethodBuilder?[program.Cells.Count + 1];
        private ILGenerator il = null!;
        private LocalBuilder status = null!;
        private Label done;
        private FieldBuilder output = null!;
        private FieldBuilder? error;
        private bool direct, joining;
        private readonly Stack<Label> labels = [];

        private static MethodInfo Base(string name) => typeof(ConsoleProgram).GetMethod(name,
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic)!;

        internal MethodBuilder Build()
        {
            var ctor = type.DefineDefaultConstructor(MethodAttributes.Public);
            // Count possible demands, including completion, not just value uses.
            // A step in a loop can demand an outer capture on every visit.
            bool repeats = program.Cells.Any(cell => cell.Visit != null);
            var uses = new int[need.Length];
            foreach (int root in program.Roots) uses[root]++;
            foreach (var cell in program.Cells)
            {
                foreach (int id in cell.Inputs) uses[id]++;
                foreach (int id in cell.Previous) uses[id]++;
                foreach (int id in cell.Guards) uses[Math.Abs(id)]++;
                foreach (int id in cell.After) uses[id]++;
            }
            foreach (var value in program.Cells)
            {
                int id = value.Id;
                // A guarded or ordered literal still has work to settle.
                if (value is { Op.Form: Form.Argument or Form.Constant, Inputs: [], Previous: [], Guards: [], After: [] })
                    continue;
                data[id] = type.DefineField($"v{id}", value.Text ? typeof(string) : typeof(int), FieldAttributes.Private);
                if (repeats || uses[id] > 1)
                    saved[id] = type.DefineField($"s{id}", typeof(int), FieldAttributes.Private);
                need[id] = type.DefineMethod($"Compute{id}", MethodAttributes.Private, typeof(int), Type.EmptyTypes);
            }
            Emit(program);
            var body = type.DefineMethod("Evaluate", MethodAttributes.Family | MethodAttributes.Virtual,
                typeof(int), Type.EmptyTypes);
            type.DefineMethodOverride(body, Base("Evaluate"));
            il = body.GetILGenerator();
            status = il.DeclareLocal(typeof(int));
            joining = false;
            foreach (int root in program.Roots) Join(root);
            il.Emit(Ldarg_0);
            Load(program.Result);
            il.Emit(Call, Base("Exit"));
            il.Emit(Ldloc, status);
            il.Emit(Ret);
            var main = type.DefineMethod("Main", MethodAttributes.Public | MethodAttributes.Static, typeof(int), [typeof(string[])]);
            il = main.GetILGenerator();
            il.Emit(Newobj, ctor);
            il.Emit(Ldarg_0);
            if (program.TextArgument) il.Emit(Call, Base("LaunchText"));
            else
            {
                Constant(program.Argument ? 1 : 0);
                Constant(program.Reads ? 1 : 0);
                il.Emit(Call, Base("Launch"));
            }
            il.Emit(Ret);
            return main;
        }

        private void Constant(int value) => il.Emit(Ldc_I4, value);
        private void Load(int input)
        {
            if (need[input] != null)
            {
                il.Emit(Ldarg_0);
                il.Emit(Ldfld, data[input]);
                return;
            }
            LoadLeaf(program.Cells[input - 1].Op);
        }

        private void LoadLeaf(Activity op)
        {
            if (op.Form == Form.Argument)
            {
                il.Emit(Ldarg_0);
                il.Emit(Call, Base(program.TextArgument ? "TextArgument" : "Argument"));
            }
            else if (op.Text is string literal) il.Emit(Ldstr, literal);
            else Constant(op.Literal!.Value);
        }

        protected override void Begin(Cell cell)
        {
            var method = need[cell.Id];
            direct = method == null;
            if (method == null) return;
            output = data[cell.Id];
            error = saved[cell.Id];
            il = method.GetILGenerator();
            status = il.DeclareLocal(typeof(int));
            joining = false;
            done = il.DefineLabel();
            if (error != null) ReturnIfCached(error);
            // OptionalValue copies the payload only on presence. Give's absent
            // text is empty, including on a fresh visit after a loop reset.
            if (cell.Text && cell.Name == "OptionalValue")
            {
                il.Emit(Ldarg_0);
                il.Emit(Ldstr, "");
                il.Emit(Stfld, output);
            }
        }

        private void ReturnIfCached(FieldBuilder error)
        {
            var first = il.DefineLabel();
            // Zero means unvisited. Save status + 1 so success is cached.
            il.Emit(Ldarg_0);
            il.Emit(Ldfld, error);
            il.Emit(Brfalse, first);
            il.Emit(Ldarg_0);
            il.Emit(Ldfld, error);
            Constant(1);
            il.Emit(Sub);
            il.Emit(Ret);
            il.MarkLabel(first);
        }

        protected override void Finish()
        {
            if (direct) return;
            il.MarkLabel(done);
            if (error != null)
            {
                il.Emit(Ldarg_0);
                il.Emit(Ldloc, status);
                Constant(1);
                il.Emit(Add);
                il.Emit(Stfld, error);
            }
            il.Emit(Ldloc, status);
            il.Emit(Ret);
        }

        protected override void Join(int input)
        {
            if (need[input] is not { } method) return;
            // Entry and a successful Check both guarantee a zero status.
            // Only a second outstanding operand needs the fault merge.
            if (joining) il.Emit(Ldloc, status);
            il.Emit(Ldarg_0);
            il.Emit(Call, method);
            if (joining) il.Emit(Call, Base("Join"));
            il.Emit(Stloc, status);
            joining = true;
        }

        protected override void Check()
        {
            if (!joining) return;
            il.Emit(Ldloc, status);
            il.Emit(Brtrue, done);
            joining = false;
        }

        protected override void Guard(int input)
        {
            Load(Math.Abs(input));
            il.Emit(input > 0 ? Brfalse : Brtrue, done);
        }

        protected override void Observe(bool code)
        {
            var handled = il.DefineLabel();
            il.Emit(Ldloc, status);
            Constant(8);
            il.Emit(Shr_Un);
            il.Emit(Brfalse, handled);
            il.Emit(Ldloc, status);
            Constant(8);
            il.Emit(Shr_Un);
            Constant(257);
            il.Emit(Mul);
            il.Emit(Stloc, status);
            il.Emit(Br, done);
            il.MarkLabel(handled);
            if (!code) return;
            il.Emit(Ldarg_0);
            il.Emit(Ldloc, status);
            il.Emit(Stfld, output);
            Fail(0);
        }

        protected override void ChooseSuccess()
        {
            var no = il.DefineLabel();
            labels.Push(no);
            il.Emit(Ldloc, status);
            il.Emit(Brtrue, no);
        }

        protected override void Choose(int input)
        {
            Load(input);
            var no = il.DefineLabel();
            labels.Push(no);
            il.Emit(Brfalse, no);
        }

        protected override void Otherwise()
        {
            var next = il.DefineLabel();
            il.Emit(Br, next);
            il.MarkLabel(labels.Pop());
            labels.Push(next);
        }

        protected override void End() => il.MarkLabel(labels.Pop());
        protected override void Fail(int code)
        {
            Constant(code);
            il.Emit(Stloc, status);
        }

        private Label again, leave;

        private void Assign(int to, int from)
        {
            il.Emit(Ldarg_0);
            if (from == 0) Constant(0);
            else Load(from);
            il.Emit(Stfld, data[to]);
        }

        protected override void OpenLoop(Loop loop)
        {
            Assign(loop.State, loop.Seed);
            Assign(loop.Index, loop.Start);
            again = il.DefineLabel();
            leave = il.DefineLabel();
            il.MarkLabel(again);
            Load(loop.Index);
            Load(loop.End);
            il.Emit(Bge, leave);
            // Reuse the step's storage. In particular, a guard that skips
            // a record on this visit cannot see an earlier ready marker.
            for (int i = loop.Index + 1; i <= loop.Last; i++)
            {
                if (need[i] == null) continue;
                il.Emit(Ldarg_0);
                Constant(0);
                il.Emit(Stfld, saved[i]!);
                il.Emit(Ldarg_0);
                if (program.Cells[i - 1].Text) il.Emit(Ldnull);
                else Constant(0);
                il.Emit(Stfld, data[i]);
            }
        }

        protected override void CloseLoop(Loop loop)
        {
            Load(loop.Stop);
            Assign(loop.State, loop.Next);
            il.Emit(Brtrue, leave);
            // The signed exclusive end guarantees this increment fits.
            il.Emit(Ldarg_0);
            Load(loop.Index);
            Constant(1);
            il.Emit(Add);
            il.Emit(Stfld, data[loop.Index]);
            il.Emit(Br, again);
            il.MarkLabel(leave);
        }

        protected override void Present()
        {
            il.Emit(Ldarg_0);
            Constant(1);
            il.Emit(Stfld, output);
        }

        protected override void Copy(int input)
        {
            il.Emit(Ldarg_0);
            Load(input);
            il.Emit(Stfld, output);
        }

        // Both inputs have settled. Every int pair fits in a signed long for
        // these operations, including int.MinValue / -1. Keep value failures
        // on the normal status path without a handler in each arithmetic body.
        private void Arithmetic(Cell cell)
        {
            void Require(OpCode branch, int code)
            {
                var valid = il.DefineLabel();
                il.Emit(branch, valid);
                Fail(code);
                il.Emit(Br, done);
                il.MarkLabel(valid);
            }

            var op = cell.Name;
            if (op is "Div" or "Mod")
            {
                Load(cell.Inputs[1]);
                Require(Brtrue_S, 2);
            }
            Load(cell.Inputs[0]);
            il.Emit(Conv_I8);
            Load(cell.Inputs[1]);
            il.Emit(Conv_I8);
            il.Emit(op switch
            {
                "Add" => Add, "Sub" => Sub, "Mul" => Mul, "Div" => Div, "Mod" => Rem,
                _ => throw Unsupported($"operation '{op}'")
            });
            var value = il.DeclareLocal(typeof(long));
            il.Emit(Stloc, value);
            if (op != "Mod")
            {
                // Narrowing succeeds exactly when sign extension recovers
                // the full result. A signed remainder always fits.
                il.Emit(Ldloc, value);
                il.Emit(Conv_I4);
                il.Emit(Conv_I8);
                il.Emit(Ldloc, value);
                Require(Beq_S, 1);
            }
            il.Emit(Ldarg_0);
            il.Emit(Ldloc, value);
            il.Emit(Conv_I4);
            il.Emit(Stfld, output);
        }

        protected override void Operation(Cell cell)
        {
            if (direct) return;
            var a = cell.Op;
            var op = cell.Name;
            if (op is "Add" or "Sub" or "Mul" or "Div" or "Mod")
            {
                Arithmetic(cell);
                return;
            }
            bool host = a.Name.StartsWith("host.", StringComparison.Ordinal);
            bool wrap = host || op is "ParseInt" or "Concat";
            if (wrap) il.BeginExceptionBlock();
            il.Emit(Ldarg_0);
            if (host) il.Emit(Ldarg_0);
            foreach (int input in cell.Inputs) Load(input);
            if (a.Form is Form.Constant or Form.Argument) LoadLeaf(a);
            else switch (op)
            {
                case "Write": case "WriteLine":
                    Constant(op == "WriteLine" ? 1 : 0);
                    il.Emit(Call, Base("Write"));
                    break;
                case "WriteStyled": case "WriteLineStyled":
                    Constant(op == "WriteLineStyled" ? 1 : 0);
                    il.Emit(Call, Base("WriteStyled"));
                    break;
                case "SupportsStyle": case "SupportsColor": case "IsInteractive":
                case "GraphemeCount": case "GraphemeAt": case "DisplayWidth":
                case "HasLine": case "Read": case "ReadLine":
                    il.Emit(Call, Base(op));
                    break;
                case "FormatInt": case "ParseInt": case "Length": case "Concat":
                    il.Emit(Call, typeof(Bcl).GetMethod(op)!);
                    break;
                case "Flag": break;
                case "Truth": case "Nonzero": Constant(0); il.Emit(Cgt_Un); break;
                case "Not": Constant(0); il.Emit(Ceq); break;
                case "Same": case "Different":
                    if (program.Cells[cell.Inputs[0] - 1].Text)
                        il.Emit(Call, typeof(string).GetMethod("op_Equality", [typeof(string), typeof(string)])!);
                    else il.Emit(Ceq);
                    if (op == "Different") { Constant(0); il.Emit(Ceq); }
                    break;
                case "Less": il.Emit(Clt); break;
                case "Greater": il.Emit(Cgt); break;
                case "AtMost": il.Emit(Cgt); Constant(0); il.Emit(Ceq); break;
                case "AtLeast": il.Emit(Clt); Constant(0); il.Emit(Ceq); break;
                case "BitAnd": il.Emit(And); break;
                case "BitOr": il.Emit(Or); break;
                case "BitXor": il.Emit(Xor); break;
                default: throw Unsupported($"operation '{op}'");
            }
            il.Emit(Stfld, output);
            if (wrap)
            {
                Catch(typeof(InvalidDataException), 5);
                if (host)
                {
                    if (op == "GraphemeAt") Catch(typeof(ArgumentOutOfRangeException), 3);
                    int code = op is "Write" or "WriteLine" or "WriteStyled" or "WriteLineStyled" ? ConsoleProgram.WriteError : ConsoleProgram.ReadError;
                    Catch(typeof(IOException), code * 257);
                }
                il.EndExceptionBlock();
            }
        }

        private void Catch(Type kind, int code)
        {
            il.BeginCatchBlock(kind);
            il.Emit(Pop);
            Fail(code);
        }
    }
}
