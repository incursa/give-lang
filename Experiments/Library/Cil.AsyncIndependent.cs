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
    private sealed record IndependentShape(int LeftRead, int RightRead, int LeftArg, int RightArg,
        IndependentIntOperation Operation);

    // Deliberately bounded. The verifier has already checked the complete
    // plan; this matcher only chooses a more direct implementation of one
    // permitted shape. Extra roots, guards, effects or dormant nodes stay on
    // the general frame rather than changing demand or failure observation.
    private static IndependentShape? MatchIndependent(Plan plan)
    {
        if (plan.Roots.Length != 1 || plan.Roots[0] != plan.Result || plan.Steps.Length is < 4 or > 5)
            return null;
        Activity At(int id) => plan.Steps[id - 1].Activity;
        bool Plain(int id)
        {
            var step = plan.Steps[id - 1];
            return step.Previous == null && step.Predecessors.IsDefaultOrEmpty &&
                step.Activity.Guards.IsEmpty && step.Activity.After.IsEmpty && step.Activity.Groups.IsDefault;
        }

        int resultId = plan.Result;
        var result = At(resultId);
        if (!Plain(resultId) || result.Form != Form.Apply || result.Effect != Effect.Pure ||
            result.Type != "int" || result.Inputs.Length != 2 ||
            result.Name is not ("Add" or "Sub" or "Mul" or "Less" or "Div" or "Mod") ||
            !Enum.TryParse<IndependentIntOperation>(result.Name, out var operation) ||
            !Enum.IsDefined(operation)) return null;

        int left = result.Inputs[0], right = result.Inputs[1];
        if (left == right || !Plain(left) || !Plain(right)) return null;
        var a = At(left);
        var b = At(right);
        if (!Read(a) || !Read(b)) return null;
        int leftArg = a.Inputs[0], rightArg = b.Inputs[0];
        if (!Plain(leftArg) || !Plain(rightArg) || !Argument(At(leftArg)) || !Argument(At(rightArg)))
            return null;
        HashSet<int> covered = [resultId, left, right, leftArg, rightArg];
        return covered.Count == plan.Steps.Length ? new(left, right, leftArg, rightArg, operation) : null;

        static bool Read(Activity activity) => activity.Form == Form.Apply && activity.Effect == Effect.Read &&
            activity.Type == "int" && activity.Inputs.Length == 1 &&
            activity.Name.StartsWith("host.", StringComparison.Ordinal);
        static bool Argument(Activity activity) => activity.Form == Form.Argument &&
            activity.Name == "Parameter" && activity.Type == "int" && activity.Effect == Effect.Pure &&
            activity.Inputs.IsEmpty && activity.Literal is >= 0;
    }

    private static void ExportIndependent(TypeBuilder api, LibraryFunction function, Plan plan)
    {
        var shape = MatchIndependent(plan) ?? throw new InvalidDataException("Invalid independent read shape.");
        if (function.ReturnKind != TextKind.Int)
            throw new InvalidDataException("Independent reads require an integer result.");
        var il = AsyncEntry(api, function).GetILGenerator();
        Activity At(int id) => plan.Steps[id - 1].Activity;
        void LoadInput(int id)
        {
            int index = At(id).Literal!.Value;
            if (index >= function.ParameterKinds.Length || function.ParameterKinds[index] != TextKind.Int)
                throw new InvalidDataException("Invalid independent read parameter.");
            il.Emit(OpCodes.Ldarg, (short)index);
            il.Emit(OpCodes.Call, Runtime("Validate", typeof(int)));
        }
        (int Index, string Name) Provider(int id)
        {
            string name = At(id).Name["host.".Length..];
            int index = -1;
            for (int i = 0; i < function.ClrImports.Length; i++)
                if (function.ClrImports[i].Name == name) { index = i; break; }
            if (index < 0) throw new InvalidDataException($"Missing CLR read '{name}'.");
            var import = function.ClrImports[index];
            if (import.Input != TextKind.Int || import.Output != TextKind.Int ||
                import.SecondInput != null || import.Effect != ClrEffect.Read || !import.Groups.IsDefault)
                throw new InvalidDataException($"Invalid independent read '{name}'.");
            return (function.ParameterKinds.Length + index, name);
        }

        var first = Provider(shape.LeftRead);
        var second = Provider(shape.RightRead);
        // Store immutable graph metadata once per emitted export. The public
        // method still passes caller values and delegates in the same order.
        var holder = api.DefineNestedType($"<{function.Name}>Independent",
            TypeAttributes.NestedPrivate | TypeAttributes.Abstract | TypeAttributes.Sealed, typeof(object));
        var descriptor = holder.DefineField("Descriptor", typeof(IndependentDescriptor),
            FieldAttributes.Static | FieldAttributes.Assembly | FieldAttributes.InitOnly);
        var setup = holder.DefineTypeInitializer().GetILGenerator();
        setup.Emit(OpCodes.Ldstr, function.Name);
        setup.Emit(OpCodes.Ldc_I4, shape.LeftRead);
        setup.Emit(OpCodes.Ldstr, first.Name);
        setup.Emit(OpCodes.Ldc_I4, shape.RightRead);
        setup.Emit(OpCodes.Ldstr, second.Name);
        setup.Emit(OpCodes.Ldc_I4, (int)shape.Operation);
        setup.Emit(OpCodes.Newobj, typeof(IndependentDescriptor).GetConstructors().Single());
        setup.Emit(OpCodes.Stsfld, descriptor);
        setup.Emit(OpCodes.Ret);
        holder.CreateType();

        LoadInput(shape.LeftArg);
        LoadInput(shape.RightArg);
        il.Emit(OpCodes.Ldarg, (short)first.Index);
        il.Emit(OpCodes.Ldarg, (short)second.Index);
        il.Emit(OpCodes.Ldsfld, descriptor);
        il.Emit(OpCodes.Ldarg, (short)(function.ParameterKinds.Length + function.ClrImports.Length));
        il.Emit(OpCodes.Call, typeof(AsyncIndependent).GetMethod(nameof(AsyncIndependent.RunDescriptor))!);
        il.Emit(OpCodes.Ret);
    }
}
