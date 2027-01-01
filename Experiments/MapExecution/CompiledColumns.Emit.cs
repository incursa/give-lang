// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using Monad.Computation;
using Monad.Computation.Frozen;
using Bcl = Monad.Runtime.Library;
using E = System.Linq.Expressions.Expression;

namespace Monad.MapExecution;

public sealed partial class CompiledColumns
{
    private sealed partial class Body
    {
        // Each case computes one value directly in CIL. Code generation sees
        // the complete checked operation and chooses its operands, numeric
        // types and branch order here. Only a suspended demand returns a Cell.
        [RequiresDynamicCode("Compiling a column body emits CIL at run time.")]
        internal void Emit(Plan source, Dictionary<string, Body> bodies, Dictionary<string, Plan> plans)
        {
            if (source.Roots is not [var root] || root != output)
                throw Unsupported("additional roots");
            var frame = E.Parameter(typeof(Cell[]));
            var self = E.Parameter(typeof(Cell));
            var session = E.Parameter(typeof(Session));
            var finish = E.Label(typeof(object));
            var cases = new List<SwitchCase>();
            foreach (var step in source.Steps)
            {
                var a = step.Activity;
                if (a.Effect != Effect.Pure || step.Previous != null || !step.Predecessors.IsDefaultOrEmpty)
                    throw Unsupported("ordered or external operation");
                if (a.Form == Form.Argument) continue;
                var instructions = new List<E>();
                foreach (int signed in a.Guards)
                {
                    var test = E.Equal(Read(Math.Abs(signed), typeof(int)), E.Constant(0));
                    instructions.Add(E.IfThen(signed > 0 ? test : E.Not(test),
                        E.Return(finish, E.Constant(Skipped))));
                }
                if (!a.After.IsEmpty)
                {
                    var wait = E.Variable(typeof(object));
                    instructions.Add(E.Block([wait],
                        E.Assign(wait, E.Call(self, nameof(Cell.Before), null, Refs(a.After))),
                        E.IfThen(E.NotEqual(wait, E.Constant(null)), E.Return(finish, wait))));
                }
                // All strict operands are owed even if an earlier operand
                // fails. Wait in source order before the emitted expression
                // selects the first fault. Calls, lazy records and branches
                // have their own demand rules.
                if (a.Inputs.Length > 1 && a.Form == Form.Apply &&
                    a.Name is not ("Record" or "BlockState" or "Require" or "OptionalValue" or "Recover") &&
                    !a.Name.StartsWith("call.", StringComparison.Ordinal) && Iteration.StepName(a.Name) == null)
                    foreach (int input in a.Inputs)
                        instructions.Add(E.IfThen(E.Equal(E.Field(Ref(input), nameof(Cell.Value)), E.Constant(null)),
                            E.Return(finish, Ref(input))));
                instructions.Add(Box(Operation(a)));
                cases.Add(E.SwitchCase(E.Block(instructions), E.Constant(a.Id)));
            }
            if (cases.Count == 0) return; // A result can be an argument.
            var dispatch = E.Switch(E.Field(self, nameof(Cell.Id)),
                E.Throw(E.New(typeof(InvalidOperationException)), typeof(object)), cases.ToArray());
            execute = E.Lambda<Execute>(E.Label(finish, dispatch), frame, self, session).Compile();

            static E Box(E value) => value.Type == typeof(object) ? value : E.Convert(value, typeof(object));
            E Ref(int slot) => E.ArrayIndex(frame, E.Constant(slot));
            E Refs(IEnumerable<int> ids) => E.NewArrayInit(typeof(Cell), ids.Select(Ref));
            E Read(int slot, Type? type = null) => Demand(Ref(slot), type);
            E Demand(E reference, Type? type = null)
            {
                var cell = E.Variable(typeof(Cell));
                var value = E.Field(cell, nameof(Cell.Value));
                return E.Block([cell],
                    E.Assign(cell, reference),
                    E.IfThen(E.Equal(value, E.Constant(null)), E.Return(finish, cell)),
                    E.IfThen(E.OrElse(E.TypeIs(value, typeof(Fault)), E.ReferenceEqual(value, E.Constant(Skipped))),
                        E.Return(finish, value)),
                    type == null ? value : E.Convert(value, type));
            }

            E Operation(Activity a)
            {
                var ids = a.Inputs;
                string Port(int i) => source.Steps[ids[i] - 1].Activity.Type;
                E Input(int i) => Read(ids[i]);
                E Int(int i) => Read(ids[i], typeof(int));
                E Bool(int i) => Read(ids[i], typeof(bool));
                E Text(int i) => E.Call(session, nameof(Session.AsText), null, Input(i));
                E Material(int i) => Port(i) == "text" ? Text(i) : Input(i);
                if (a.Form == Form.Constant && (a.Type is "int" or "bool" or "bytes" or "text" || Integral.Extended(a.Type)))
                    return E.Constant(Integral.Constant(a), typeof(object));
                if (a.Form == Form.Select)
                    return E.Condition(E.NotEqual(Int(0), E.Constant(0)), Input(1), Input(2));
                if (a.Form != Form.Apply) throw Unsupported(a.Name);
                if (a.Name.StartsWith("call.", StringComparison.Ordinal))
                    return E.Call(self, nameof(Cell.Call), null, E.Constant(bodies[a.Name[5..]]), Refs(ids), session);
                if (Iteration.StepName(a.Name) is string step)
                {
                    E end = Iteration.IsRange(a.Name) ? E.Convert(Int(2), typeof(int?)) : E.Default(typeof(int?));
                    var reads = BlockUse.Analyze(source, a, plans[step]);
                    var proof = LoopCheckpoints.Analyze(a, plans[step], plans);
                    return E.Call(self, nameof(Cell.Loop), null, E.Constant(bodies[step]), E.Constant(step),
                        E.Constant(reads), E.Constant(proof),
                        Input(0), end, Input(1), Refs(ids), session);
                }
                if (a.Name is "BlockResult" or "IterationResult")
                    return E.New(typeof(IterationResult).GetConstructor([typeof(bool), typeof(object)])!, Bool(0), Input(1));
                if (a.Name is "Record" or "BlockState")
                    return E.New(typeof(Product).GetConstructor([typeof(Cell[])])!, Refs(ids));
                if (a.Name.StartsWith("Field.", StringComparison.Ordinal) ||
                    a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
                {
                    int index = int.Parse(a.Name.AsSpan(a.Name.IndexOf('.') + 1), CultureInfo.InvariantCulture);
                    if (a.Name.StartsWith("Field.", StringComparison.Ordinal))
                        index = RecordLayout.Ports(Port(0)).First().Layout.FieldAtOffset(index);
                    return Demand(E.Call(typeof(Product), nameof(Product.At), null, Input(0), E.Constant(index)));
                }
                if (a.Name == "RecordReady") return E.Block(Input(0), E.Constant(1));
                if (a.Name == "Copy") return Input(0);
                if (a.Name == "Require")
                    return E.Condition(E.Equal(Int(0), E.Constant(0)),
                        E.Throw(E.New(typeof(ContractException)), typeof(object)), Input(1));
                if (a.Name is "Recover" or "FailureCode" or "ValueOrDefault")
                {
                    // A failed producer stays failed on other paths. A limit,
                    // observer fault or cancellation never becomes a Fault.
                    var value = E.Field(Ref(ids[0]), nameof(Cell.Value));
                    E failed = a.Name switch
                    {
                        "FailureCode" => E.Property(E.Convert(value, typeof(Fault)), nameof(Fault.Code)),
                        "ValueOrDefault" => E.Constant(ScalarRunner.DefaultValue(a.Type), typeof(object)),
                        _ => Input(1)
                    };
                    E success = a.Name == "FailureCode" ? E.Block(Input(0), E.Constant(0)) : Input(0);
                    return E.Condition(E.TypeIs(value, typeof(Fault)), failed, success);
                }
                if (a.Name == "OptionalValue")
                    return E.Condition(E.Equal(Int(0), E.Constant(0)),
                        E.Constant(ScalarRunner.DefaultValue(a.Type), typeof(object)), Input(1));
                if (a.Name == "CountAppend" || a.Name == "CountReplace")
                    return E.Call(typeof(OwnedColumn), a.Name == "CountAppend" ? nameof(OwnedColumn.AppendLength) :
                        nameof(OwnedColumn.ReplaceLength), null, Int(0), Int(1));
                if (ColumnOperation.TryParse(a.Name, out string op, out string port) &&
                    (Integral.Integer(port) || port is "bool" or "text" or "bytes" or "char" or "bit"))
                    return E.Call(typeof(OwnedColumn), nameof(OwnedColumn.Apply), null,
                        E.Constant(port), E.Constant(op), Input(0),
                        ids.Length >= 2 ? Material(1) : E.Constant(null), ids.Length >= 3 ? Material(2) : E.Constant(null),
                        E.Property(session, nameof(IterationSession.ColumnCharge)));
                if (a.Name == "Nonzero" && Port(0) == "int")
                    return E.Condition(E.NotEqual(Int(0), E.Constant(0)), E.Constant(1), E.Constant(0));
                if (a.Name == "Truth") return E.NotEqual(Int(0), E.Constant(0));
                if (a.Name == "Flag") return E.Condition(Bool(0), E.Constant(1), E.Constant(0));
                if (a.Name == "Not") return E.Not(Bool(0));
                if (a.Name == "Byte") return E.NewArrayInit(typeof(byte), E.ConvertChecked(Int(0), typeof(byte)));
                if (a.Name == "Length") return E.Call(typeof(Session), nameof(Session.Units), null, Input(0));
                if (a.Name == "Concat") return E.Call(typeof(TextPieces), nameof(TextPieces.Join), null,
                    Input(0), Input(1), E.Constant(null, typeof(TextConstruction)));
                if (a.Name == "FormatInt") return E.Call(typeof(Bcl), nameof(Bcl.FormatInt), null, Int(0));
                if (a.Name == "FormatLong") return E.Call(typeof(Bcl), nameof(Bcl.FormatLong), null, Read(ids[0], typeof(long)));
                if (a.Name == "ParseInt") return E.Call(typeof(Bcl), nameof(Bcl.ParseInt), null, Text(0));
                if (a.Name == "Trim") return E.Call(typeof(Bcl), nameof(Bcl.Trim), null, Text(0));
                if (a.Name == "CodePoint") return E.Call(typeof(Session), nameof(Session.Symbol), null, Int(0));
                if (a.Name is "CodePointCount" or "CodePointAt" or "CodePointRange")
                {
                    var text = E.Call(session, nameof(Session.Index), null, Text(0));
                    var stop = E.Property(session, nameof(Session.Token));
                    return a.Name switch
                    {
                        "CodePointCount" => E.Call(text, nameof(TextIndex.Count), null, stop),
                        "CodePointAt" => E.Call(text, nameof(TextIndex.At), null, Int(1), stop),
                        _ => E.Call(text, nameof(TextIndex.Slice), null, Int(1), Int(2), stop)
                    };
                }
                if ((a.Name is "Same" or "Different") &&
                    (Port(0) is "int" or "long" or "bool" or "text" || Integral.Extended(Port(0))))
                {
                    var equal = E.Call(typeof(object), nameof(object.Equals), null, Material(0), Material(1));
                    return a.Name == "Same" ? equal : E.Not(equal);
                }
                if (a.Name == "Widen") return E.Convert(Int(0), typeof(long));
                if (a.Name == "Narrow") return E.ConvertChecked(Read(ids[0], typeof(long)), typeof(int));
                if (a.Name == "Nonzero" && Port(0) == "long")
                    return E.Condition(E.NotEqual(Read(ids[0], typeof(long)), E.Constant(0L)), E.Constant(1), E.Constant(0));
                if (a.Name is "Const64" or "ConstU64")
                {
                    var high = E.LeftShift(E.Convert(Int(0), typeof(long)), E.Constant(32));
                    var low = E.Convert(E.Convert(Int(1), typeof(uint)), typeof(long));
                    var pair = E.Or(high, low);
                    return a.Name == "Const64" ? pair : E.Convert(pair, typeof(ulong));
                }
                if (a.Name is "WithBit" or "WithBitEnd")
                    return E.Call(typeof(Integral), nameof(Integral.WithBit), null, E.Constant(a.Type), Input(0), Input(1),
                        Read(ids[2], typeof(Bit)), E.Constant(a.Name == "WithBitEnd"));
                if (ids.Length is < 1 or > 2 || !Integral.Valid(a.Name, a.Type,
                    ids.Select(id => source.Steps[id - 1].Activity.Type).ToArray())) throw Unsupported(a.Name);

                // Shifts reject out-of-width counts. CLR shifts mask them.
                // Use the same checked conversions, small widths, and bit
                // positions as the verifier. The wider modulus also covers
                // the signed minimum divided by -1 on either word size.
                if (Port(0) is not ("int" or "long" or "uint" or "ulong") ||
                    a.Name is "Mod" or "CastChecked" or "BitAt" or "BitAtEnd" or "FormatPrimitive" or
                        "RotateLeft" or "RotateRight" or "Shl" or "Shr" or "Ushr")
                    return E.Call(typeof(Integral), nameof(Integral.Apply), null, E.Constant(a.Name), E.Constant(a.Type),
                        Input(0), ids.Length > 1 ? Input(1) : E.Constant(null, typeof(object)));

                var type = Integral.HostType(Port(0));
                var left = Read(ids[0], type);
                if (a.Name == "BitNot") return E.OnesComplement(left);
                var right = Read(ids[1], type);
                return a.Name switch
                {
                    "Add" => E.AddChecked(left, right), "Sub" => E.SubtractChecked(left, right),
                    "Mul" => E.MultiplyChecked(left, right), "Div" => E.Divide(left, right),
                    "BitAnd" => E.And(left, right), "BitOr" => E.Or(left, right), "BitXor" => E.ExclusiveOr(left, right),
                    "Greater" => E.GreaterThan(left, right), "AtLeast" => E.GreaterThanOrEqual(left, right),
                    "Less" => E.Condition(E.LessThan(left, right), E.Constant(1), E.Constant(0)),
                    "AtMost" => E.LessThanOrEqual(left, right),
                    _ => throw Unsupported(a.Name)
                };
            }
        }
    }
}
