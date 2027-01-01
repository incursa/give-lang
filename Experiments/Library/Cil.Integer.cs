// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.Library;

public static partial class Cil
{
    private const int CompactSlots = 32;
    private const int CompactOccurrences = 64;

    // The same bounds control inlining hints and the separate map/search paths.
    private static bool FitsInteger(Plan plan, int? reachableSlots = null)
    {
        if ((reachableSlots ?? plan.Steps.Length) > CompactSlots) return false;
        Span<int> cost = stackalloc int[plan.Steps.Length + 1];
        foreach (var step in plan.Steps)
        {
            int size = 1;
            foreach (int input in step.Activity.Inputs) size += cost[input];
            cost[step.Activity.Id] = Math.Min(size, CompactOccurrences + 1);
        }
        return cost[plan.Result] <= CompactOccurrences;
    }

    private static void ExportInteger(TypeBuilder api, LibraryFunction function, Plan plan, bool inlineHint)
    {
        var method = DefineScalar(api, function);
        BindInputs(method, function);
        if (inlineHint) method.SetImplementationFlags(MethodImplAttributes.AggressiveInlining);
        EmitInteger(method, plan);
    }

    // Compute these once, even when several methods share a plan.
    private sealed class IntegerGraph
    {
        public Activity[] Nodes { get; }
        public int[] Uses { get; }

        public IntegerGraph(Plan plan)
        {
            Nodes = plan.Steps.Select(s => s.Activity).ToArray();
            Uses = new int[Nodes.Length + 1];
            // Dormant consumers cannot turn an otherwise single use into a spill.
            for (int i = Nodes.Length - 1; i >= 0; i--)
                if (Nodes[i].Id == plan.Result || Uses[Nodes[i].Id] != 0)
                    foreach (int id in Nodes[i].Inputs) Uses[id]++;
        }
    }

    // Both library exports and source-free search plans share this lowering.
    private static void EmitInteger(MethodBuilder method, Plan plan, bool checkOverflow = false,
        IntegerRegion? region = null)
    {
        var graph = region?.Graph ?? new IntegerGraph(plan);
        var nodes = graph.Nodes;
        var uses = graph.Uses;
        var il = method.GetILGenerator();

        // Only reuse a value defined on every path to this use. When emitting
        // the arms of a Select, each inherits the predicate's definitions.
        var locals = new LocalBuilder?[nodes.Length + 1];
        var computed = new BitArray(nodes.Length + 1);
        // Truth means any nonzero int, including negative values.
        OpCode? BooleanTest(int id)
        {
            var inputs = nodes[id - 1].Inputs;
            var yes = nodes[inputs[1] - 1];
            var no = nodes[inputs[2] - 1];
            if (yes.Name != "Const" || no.Name != "Const") return null;
            return (yes.Literal, no.Literal) switch
            {
                (0, 1) => OpCodes.Ceq,
                (1, 0) => OpCodes.Cgt_Un,
                _ => null
            };
        }

        // In wrapping arithmetic (x - y) == 0 iff x == y, including
        // signed overflow. Keep shared differences available for value users.
        bool Difference(int id)
        {
            // Equality folding would suppress a checked subtraction failure.
            if (checkOverflow) return false;
            while (nodes[id - 1].Name == "Copy")
            {
                // Do not look through a shared copy and duplicate its producer.
                if (uses[id] > 1) return false;
                id = nodes[id - 1].Inputs[0];
            }
            var node = nodes[id - 1];
            if (node.Name != "Sub" || uses[id] > 1) return false;
            Emit(node.Inputs[0]);
            Emit(node.Inputs[1]);
            return true;
        }

        void BranchIfZero(int id, Label target)
        {
            if (Difference(id)) il.Emit(OpCodes.Beq, target);
            else
            {
                Emit(id);
                il.Emit(OpCodes.Brfalse, target);
            }
        }

        void Emit(int id, bool inputsReady = false)
        {
            if (region != null && region.UsesGetter(id))
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, region.Getters[id]!);
                return;
            }
            if (computed[id])
            {
                il.Emit(OpCodes.Ldloc, locals[id]!);
                return;
            }
            var node = nodes[id - 1];
            var inputs = node.Inputs;
            switch (node.Name)
            {
                case "Parameter":
                    if (region == null) il.Emit(OpCodes.Ldarg_S, (byte)(id - 1));
                    else
                    {
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, region.Arguments[id]);
                    }
                    return;
                case "Const": il.Emit(OpCodes.Ldc_I4, node.Literal!.Value); return;
                case "Copy": if (!inputsReady) Emit(inputs[0]); break;
                case "Select":
                    if (BooleanTest(id) is { } test)
                    {
                        if (test == OpCodes.Ceq && Difference(inputs[0]))
                            il.Emit(OpCodes.Ceq);
                        else
                        {
                            Emit(inputs[0]);
                            il.Emit(OpCodes.Ldc_I4_0);
                            il.Emit(test);
                        }
                        break;
                    }
                    var otherwise = il.DefineLabel();
                    var done = il.DefineLabel();
                    BranchIfZero(inputs[0], otherwise);
                    var before = new BitArray(computed);
                    Emit(inputs[1]);
                    var left = computed;
                    il.Emit(OpCodes.Br, done);
                    il.MarkLabel(otherwise);
                    computed = before;
                    Emit(inputs[2]);
                    computed.And(left);
                    il.MarkLabel(done);
                    break;
                default:
                    if (!inputsReady)
                    {
                        Emit(inputs[0]);
                        Emit(inputs[1]);
                    }
                    if (node.Name is "Div" or "Mod")
                    {
                        var operation = checkOverflow && node.Name == "Div" ? "CheckedDiv" : node.Name;
                        il.Emit(OpCodes.Call, typeof(Monad.Runtime.Library).GetMethod(operation)!);
                        break;
                    }
                    if (node.Name is "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight")
                    {
                        // Check the evaluated count before the CLR masks it. The unsigned
                        // comparison rejects negative counts too, even in wrapping stages.
                        var valid = il.DefineLabel();
                        il.Emit(OpCodes.Dup);
                        il.Emit(OpCodes.Ldc_I4, 32);
                        il.Emit(OpCodes.Blt_Un_S, valid);
                        il.Emit(OpCodes.Ldstr, "count");
                        il.Emit(OpCodes.Ldstr, "Shift count outside the operand width.");
                        il.Emit(OpCodes.Newobj, typeof(ArgumentOutOfRangeException).GetConstructor([typeof(string), typeof(string)])!);
                        il.Emit(OpCodes.Throw);
                        il.MarkLabel(valid);
                        if (node.Name is "RotateLeft" or "RotateRight")
                        {
                            il.Emit(OpCodes.Call, typeof(int).GetMethod(node.Name, [typeof(int), typeof(int)])!);
                            break;
                        }
                    }
                    il.Emit(node.Name switch
                    {
                        "Add" when checkOverflow => OpCodes.Add_Ovf,
                        "Sub" when checkOverflow => OpCodes.Sub_Ovf,
                        "Mul" when checkOverflow => OpCodes.Mul_Ovf,
                        "Add" => OpCodes.Add, "Sub" => OpCodes.Sub,
                        "Mul" => OpCodes.Mul, "Less" => OpCodes.Clt,
                        "BitAnd" => OpCodes.And, "BitOr" => OpCodes.Or, "BitXor" => OpCodes.Xor,
                        "Shl" => OpCodes.Shl, "Shr" => OpCodes.Shr, "Ushr" => OpCodes.Shr_Un,
                        _ => throw new InvalidOperationException("Unexpected compact integer operation.")
                    });
                    break;
            }
            if (uses[id] < 2 || id == region?.Root) return;
            locals[id] ??= il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, locals[id]!);
            computed[id] = true;
        }
        // A tail selection has no consumer that needs the arms to rejoin.
        void EmitReturn(int id)
        {
            if (region != null && region.UsesGetter(id))
            {
                Emit(id);
                il.Emit(OpCodes.Ret);
                return;
            }
            var node = nodes[id - 1];
            var inputs = node.Inputs;
            if (node.Name == "Copy")
            {
                EmitReturn(inputs[0]);
                return;
            }
            if (node.Name == "Select" && BooleanTest(id) == null && !computed[id])
            {
                var otherwise = il.DefineLabel();
                BranchIfZero(inputs[0], otherwise);
                var before = new BitArray(computed);
                EmitReturn(inputs[1]);
                il.MarkLabel(otherwise);
                computed = before;
                EmitReturn(inputs[2]);
                return;
            }
            Emit(id);
            il.Emit(OpCodes.Ret);
        }
        // The caller stores a shared result before returning its cached value.
        if (region == null && nodes.Length > Plan.MaxActivities &&
            !nodes.Any(a => a.Form == Form.Select || !a.Guards.IsEmpty))
        {
            // Preserve left-to-right failure order without recursing down a
            // long expression. Shared producers still use the same CIL locals.
            var pending = new Stack<(int Id, bool Ready)>();
            pending.Push((plan.Result, false));
            while (pending.TryPop(out var next))
            {
                var inputs = nodes[next.Id - 1].Inputs;
                if (computed[next.Id] || next.Ready || inputs.IsEmpty)
                {
                    Emit(next.Id, inputsReady: true);
                    continue;
                }
                pending.Push((next.Id, true));
                for (int i = inputs.Length - 1; i >= 0; i--)
                    pending.Push((inputs[i], false));
            }
            il.Emit(OpCodes.Ret);
        }
        else if (region != null && region.Root != plan.Result) Emit(region.Root);
        else EmitReturn(plan.Result);
    }
}
