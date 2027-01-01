// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Runtime;

namespace Monad.Library;

public static partial class Cil
{
    internal sealed record CpuDecision(string Strategy, string Reason, int? Left = null, int? Right = null)
    {
        public int GrainNanoseconds => CpuSite.GrainNanoseconds;
    }

    // Keep logical dependencies until the final target-specific decision.
    // One fork at the root. Leaves inside each operand stay together.
    internal static CpuDecision Decide(LibraryFunction function)
    {
        var graph = function.Graph;
        if (function.IsAsync) return new("inline", "async-host");
        var root = graph.Nodes[graph.Result - 1];
        if (root.Inputs.Length != 2 || root.Op is "ClrCall" or "Select")
            return new("inline", "no-binary-join");
        if (!root.After.IsEmpty || !root.Guards.IsEmpty) return new("inline", "permission");
        var left = Path(root.Inputs[0]);
        var right = Path(root.Inputs[1]);
        if (left.Overlaps(right)) return new("inline", "shared-slot");
        if (left.Concat(right).Select(id => graph.Nodes[id - 1]).Any(n =>
            n.Op == "Select" || !n.After.IsEmpty || !n.Guards.IsEmpty))
            return new("inline", "permission");
        if (!Expensive(left) || !Expensive(right)) return new("inline", "cheap");
        return new("adaptive-pair", "independent-kernels", root.Inputs[0], root.Inputs[1]);

        HashSet<int> Path(int id)
        {
            var seen = new HashSet<int>();
            void Visit(int slot)
            {
                var node = graph.Nodes[slot - 1];
                // Only prevalidated, read-only inputs may be shared. No
                // memoization cell is written by both branches.
                if (node.Op == "Parameter" || !seen.Add(slot)) return;
                foreach (int input in node.Inputs) Visit(input);
            }
            Visit(id);
            return seen;
        }

        bool Expensive(HashSet<int> path) => path.Any(id => graph.Nodes[id - 1].Op is
            "ClrCall" or "Sort" or "Distinct" or "Utf8" or "DecodeUtf8" or "Base64" or "Unbase64" or "Hex" or "Unhex");
    }

    private static FieldBuilder Site(TypeBuilder frame, string name, DataNode root)
    {
        var field = frame.DefineField("Site", typeof(CpuSite),
            FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly);
        var il = frame.DefineTypeInitializer().GetILGenerator();
        il.Emit(OpCodes.Ldstr, name);
        foreach (var input in root.Inputs) il.Emit(OpCodes.Ldc_I4, input);
        il.Emit(OpCodes.Newobj, typeof(CpuSite).GetConstructor([typeof(string),typeof(int),typeof(int)])!);
        il.Emit(OpCodes.Stsfld, field);
        il.Emit(OpCodes.Ret);
        return field;
    }

    private static void Pair(TypeBuilder frame, ILGenerator il, FieldBuilder site,
        DataNode node, MethodBuilder[] getters)
    {
        // Constrained generic calls avoid boxing and per-call delegate allocation.
        var left = getters[node.Inputs[0]];
        var right = getters[node.Inputs[1]];
        frame.AddInterfaceImplementation(typeof(ICpuPair<,>).MakeGenericType(left.ReturnType, right.ReturnType));
        var a = Bind("Left", left);
        var b = Bind("Right", right);
        il.Emit(OpCodes.Ldsfld, site);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloca, a);
        il.Emit(OpCodes.Ldloca, b);
        il.Emit(OpCodes.Callvirt, typeof(CpuSite).GetMethod(nameof(CpuSite.Evaluate))!
            .MakeGenericMethod(frame, left.ReturnType, right.ReturnType));
        il.Emit(OpCodes.Ldloc, a);
        il.Emit(OpCodes.Ldloc, b);

        LocalBuilder Bind(string name, MethodBuilder getter)
        {
            var method = frame.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Final |
                MethodAttributes.Virtual | MethodAttributes.NewSlot, getter.ReturnType, Type.EmptyTypes);
            var body = method.GetILGenerator();
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Call, getter);
            body.Emit(OpCodes.Ret);
            return il.DeclareLocal(getter.ReturnType);
        }
    }
}
