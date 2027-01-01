// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>Compile the byte predicate and post-reduction rules into a
    /// standalone assembly. The runtime enforces the borrowing and output protocol.</summary>
    public static byte[] EmitSegments(SegmentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("SegmentPipeline") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var api = assembly.DefineDynamicModule("SegmentPipeline.dll").DefineType("Monad.Generated.SegmentPipeline",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, Contract(typeof(object)));
        var bind = api.DefineMethod("Bind", MethodAttributes.Private | MethodAttributes.Static,
            typeof(SegmentRules), Type.EmptyTypes);
        var il = bind.GetILGenerator();
        void Rule(string name, MapPlan body, bool checkOverflow)
        {
            var method = MapRule(api, name, body, checkOverflow, allowDivision: true);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ldftn, method);
            il.Emit(OpCodes.Newobj, typeof(Func<int, int>).GetConstructor([typeof(object), typeof(IntPtr)])!);
        }
        il.Emit(OpCodes.Ldstr, plan.Framing);
        il.Emit(OpCodes.Ldc_I4, plan.Width);
        il.Emit(OpCodes.Ldc_I4, plan.Slice?.Offset ?? 0);
        il.Emit(OpCodes.Ldc_I4, plan.Slice?.Length ?? -1);
        il.Emit(OpCodes.Ldc_I4, plan.Reduction == "lengths" ? 1 : 0);
        il.Emit(OpCodes.Ldc_I4, plan.Take ?? -1);
        if (plan.Predicate == null) il.Emit(OpCodes.Ldnull);
        else Rule("Match", plan.Predicate, plan.CheckedPredicate);
        il.Emit(OpCodes.Ldc_I4, plan.Stages.Length);
        il.Emit(OpCodes.Newarr, typeof(Func<int, int>));
        int filters = 0;
        for (int i = 0; i < plan.Stages.Length; i++)
        {
            var stage = plan.Stages[i];
            if (stage.Kind == "filter") filters |= 1 << i;
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            Rule($"Stage{i}", stage.Body, stage.Checked);
            il.Emit(OpCodes.Stelem_Ref);
        }
        il.Emit(OpCodes.Ldc_I4, filters);
        il.Emit(OpCodes.Newobj, typeof(SegmentRules).GetConstructors().Single());
        il.Emit(OpCodes.Ret);
        foreach (string name in new[] { nameof(SegmentRules.Run), nameof(SegmentRules.Visit) })
        {
            var target = typeof(SegmentRules).GetMethod(name)!;
            var parameters = target.GetParameters().Select(p => Contract(p.ParameterType)).ToArray();
            var body = api.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Static,
                target.ReturnType, parameters).GetILGenerator();
            body.Emit(OpCodes.Call, bind);
            for (short i = 0; i < parameters.Length; i++) body.Emit(OpCodes.Ldarg, i);
            body.Emit(OpCodes.Callvirt, target);
            body.Emit(OpCodes.Ret);
        }
        api.CreateType();
        return Serialize(assembly);
    }
}
