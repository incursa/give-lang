// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("AcceleratorHost")]

namespace Monad.Library;

/// <summary>A proved byte pipeline. Input is a graph source slot or, for
/// Split, the original argument ordinal independent of field order.</summary>
public sealed class ByteBranch
{
    private readonly ByteTransform pipeline;
    public int Input { get; }
    public int Passes => pipeline.Passes.Count;
    public byte[] EmitCpu() => Cil.EmitByteTransform(pipeline);
    public MetalLoops EmitMetal() => MetalLoops.Transform(pipeline);

    // Optional device hosts consume the same proved passes as the CIL and Metal emitters.
    internal Stencil StencilAt(int index) => pipeline.Passes[index];

    internal ByteBranch(int input, ByteTransform pipeline) => (Input, this.pipeline) = (input, pipeline);

    public static (ByteBranch First, ByteBranch Second) Split(EntryPackage package)
    {
        static InvalidDataException Refuse(string why) => new($"GV3010: cannot split byte result ({why}).");
        if (package.Library != null || package.Exports is not [var name] ||
            !package.RecordResults.ContainsKey(name) || package.Analyze(name) is not
                { Inputs: ["bytes", "bytes"], Requirements.IsEmpty: true, Plan: var plan })
            throw Refuse("expected a pure two-input record entry");
        if (plan.Roots is not [var root] || root != plan.Result ||
            plan.Steps[root-1].Activity is not { Name: "Record", Inputs: [var left, var right] })
            throw Refuse("expected two fields with one completion root");
        foreach (var step in plan.Steps)
            if (step.Previous != null || !step.Predecessors.IsDefaultOrEmpty ||
                step.Activity is not { Effect: Effect.Pure, Guards.IsEmpty: true, After.IsEmpty: true }
                || !step.Activity.Groups.IsDefaultOrEmpty)
                throw Refuse("ordered, effectful or guarded entry");

        // Slice only unguarded data edges. Renumber in topological order.
        // Neither the verified package nor the original record contract changes.
        var used = new HashSet<int>();
        ByteBranch Slice(int result)
        {
            if (plan.Steps[result-1].Activity.Type != "bytes") throw Refuse("expected byte fields");
            var needed = new HashSet<int> { result };
            for (int i = result; i > 0; --i)
                if (needed.Contains(i)) needed.UnionWith(plan.Steps[i-1].Activity.Inputs);
            var input = -1;
            var ids = new int[result+1];
            var body = new List<Activity>();
            for (int i = 1; i <= result; ++i)
            {
                if (!needed.Contains(i)) continue;
                var a = plan.Steps[i-1].Activity;
                if (!used.Add(i) && a.Form != Form.Constant) throw Refuse("shared computation");
                if (a.Form == Form.Argument)
                {
                    if (input >= 0) throw Refuse("field reads both inputs");
                    input = a.Literal!.Value;
                    a = a with { Literal = 0 };
                }
                ids[i] = body.Count + 1;
                body.Add(a with { Id = ids[i], Inputs = [.. a.Inputs.Select(id => ids[id])] });
            }
            if (input < 0) throw Refuse("missing input");
            var slice = Plan.Create([.. body], ids[result]);
            var definitions = package.Definitions.Select(d => d.Name == name ? new NamedPlan(name,slice) : d);
            var pipeline = new ByteTransform(new EntryPackage([.. definitions], [name]));
            if (pipeline.Passes.Count == 0) throw Refuse("requires total neighborhood pipelines");
            return new ByteBranch(input, pipeline);
        }
        var first = Slice(left);
        var second = Slice(right);
        if (first.Input == second.Input) throw Refuse("expected distinct inputs");
        return (first, second);
    }
}
