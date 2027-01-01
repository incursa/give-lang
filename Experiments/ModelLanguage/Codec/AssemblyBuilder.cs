// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.ModelLanguage;

// Both readers use this adapter. Rebuild with the existing verifier before
// accepting any redundant edge, signature, visibility or host declaration.
internal sealed class AssemblyBuilder(ModelProfile profile)
{
    internal ModelTypes Types { get; } = new(profile);
    private long typeBytes;

    private void Account(string type)
    {
        if ((typeBytes += type.Length) > CheckedModel.MaxBytes)
            throw new InvalidDataException("Expanded type references exceed the JSON buffer capacity.");
    }
    private readonly Dictionary<string, HostRequirement> imports = new(StringComparer.Ordinal);
    private readonly List<string> exports = [];
    private readonly List<EntryRecordResult> recordResults = [];
    private readonly List<NamedPlan> bodies = [];
    private readonly List<ScalarPart> parts = [];
    private readonly List<ScalarEntry> routes = [];
    private readonly List<Step> steps = [];
    private long total;
    private string name = "", output = "";

    public void Import(HostRequirement import)
    {
        if (!import.Name.StartsWith("host.", StringComparison.Ordinal)
            || !imports.TryAdd(import.Name, import))
            throw new InvalidDataException($"Invalid, duplicate or excessive import '{import.Name}'.");
    }

    public void Begin(string definition, bool visible, ImmutableArray<string> parameters, string resultType)
    {
        if (visible)
        {
            exports.Add(definition);
            if ((profile == ModelProfile.RecordEntries || profile.SupportsPrimitives()) && resultType.StartsWith("record.", StringComparison.Ordinal))
                recordResults.Add(new(definition, parameters, resultType));
        }
        (name, output) = (definition, resultType);
        steps.Clear();
        foreach (var type in parameters)
        {
            Account(type);
            steps.Add(new(new(steps.Count + 1, Form.Argument, "Parameter", type, [], [], [], Literal: steps.Count), null));
        }
    }

    public void Add(int id, string type, Instruction op, string? target, int? literal, ImmutableArray<int> inputs,
        ImmutableArray<int> guards, ImmutableArray<int> after, int? previous, ImmutableArray<int> join, string? text,
        ByteConstant? bytes, Effect loopEffect, string? loopResource)
    {
        if (id != steps.Count + 1)
            throw new InvalidDataException($"Expected local %{steps.Count + 1} in {name}.");
        Account(type);
        if (op.Name == "Field")
        {
            if (inputs is not [var source] || source < 1 || source > steps.Count)
                throw new InvalidDataException("A field needs one earlier receiver.");
            var record = Types.Layout(steps[source - 1].Activity.Type);
            var field = record.Fields.FirstOrDefault(f => f.Name == target) ??
                throw new InvalidDataException($"No field '{target}' on {record.Name}.");
            op = op with { Name = FormattableString.Invariant($"Field.{field.Offset}") };
        }
        HostRequirement? import = null;
        if (op.Name == "host" && !imports.TryGetValue(target!, out import))
            throw new InvalidDataException($"Undeclared host import '{target}' at {name} %{id}.");
        string operation = op.Name == "host" ? target! : op.Named ? op.Name + "." + target : op.Name;
        var a = new Activity(id, op.Kind, operation, type, inputs, guards, after,
            import?.Effect ?? loopEffect, import?.Resource ?? loopResource, literal) { Groups = import?.Groups ?? default, Text = text, Bytes = bytes };
        steps.Add(new(a, previous) { Predecessors = join });
    }

    public NamedPlan End(int result, ImmutableArray<int> complete)
    {
        CheckedModel.CheckCount(total += steps.Count);
        var plan = Plan.Create([.. steps.Select(s => s.Activity)], result);
        if (output != plan.Steps[result - 1].Activity.Type)
            throw new InvalidDataException($"Wrong result type for {name}.");
        if (!plan.Roots.AsSpan()[1..].SequenceEqual(complete.AsSpan()))
            throw new InvalidDataException($"Inconsistent completion roots in {name}.");
        foreach (var expected in plan.Steps)
        {
            var supplied = steps[expected.Activity.Id - 1];
            if (supplied.Previous != expected.Previous ||
                supplied.Predecessors.IsDefault != expected.Predecessors.IsDefault ||
                !supplied.Predecessors.AsSpan().SequenceEqual(expected.Predecessors.AsSpan()))
                throw new InvalidDataException($"Inconsistent ordered predecessors at {name} %{expected.Activity.Id}.");
        }
        return new(name, plan);
    }

    public void Entry(NamedPlan body) => bodies.Add(body);

    public void Part(string part, string? inputPin, string? outputPin, NamedPlan main, ImmutableArray<NamedPlan> helpers)
    {
        if (parts.Count == ScalarComposition.MaxParts) throw new InvalidDataException("Too many library parts.");
        parts.Add(new(part, new ScalarPlan(main.Plan, helpers), inputPin, outputPin));
    }

    public void Route(string route, ImmutableArray<string> calls)
    {
        if (routes.Count == ScalarComposition.MaxEntries) throw new InvalidDataException("Too many library routes.");
        routes.Add(new(route, calls));
    }

    public CheckedModel Build(bool canonical = false)
    {
        var library = profile == ModelProfile.LinkedEntries || parts.Count != 0 || routes.Count != 0
            ? ScalarComposition.Create([.. parts], [.. routes]) : null;
        var model = new CheckedModel(new([.. bodies], [.. exports], null, library, [.. recordResults]), profile);
        if (Types.Linked && !(canonical ? Types.Descriptors.SequenceEqual(model.Types.Descriptors) :
            Types.Descriptors.ToHashSet(StringComparer.Ordinal).SetEquals(model.Types.Descriptors)))
            throw new InvalidDataException("Unused, missing or noncanonical linked types.");
        if (Types.Records.Count != model.Types.Records.Count)
            throw new InvalidDataException("Unused record declaration.");
        if (canonical && !Types.Records.Select(r => r.Port).SequenceEqual(model.Types.Records.Select(r => r.Port)))
            throw new InvalidDataException("Noncanonical record order.");
        if (imports.Count != model.Imports.Length) throw new InvalidDataException("Unused import declaration.");
        foreach (var import in model.Imports)
            if (!CheckedModel.Same(import, imports[import.Name]))
                throw new InvalidDataException($"Wrong signature for import '{import.Name}'.");
        return model;
    }
}
