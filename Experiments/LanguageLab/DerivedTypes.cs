// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace LanguageLab;

// Sources are resolved in the declaring namespace, even when the caller
// has a different import set. Preserve the identity of every selected type.
internal sealed record Selection(Kind Type, (Word Use, Member Member)[] Fields);

internal sealed partial class Declarations
{
    private readonly Dictionary<Contract, Property[]> combined = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Layout, Selection[]> selections = [];

    internal Property[] Requirements(Contract contract) => combined.GetValueOrDefault(contract, contract.Members);

    internal Layout? Projection(Context scope, Word name) =>
        Visible(scope, name.Text) && Lookup(scope, name) is Product { Projections.Length: > 0 } p
            ? Layouts[Identity(p)] : null;

    internal Selection[] Selections(Layout target) => selections[target];

    internal List<object> Derivations { get; } = [];

    private readonly Dictionary<ShapeSelection, Contract> shapes = new(ReferenceEqualityComparer.Instance);

    private IEnumerable<(Word Key, Member Source)> SelectMembers(
        Layout origin, Kind type, ProjectionRule projection, ProjectionUse use)
    {
        if (projection is ShapeSelection byShape)
        {
            if (use.Fields.Length != 0)
                throw use.Fields[0].Error("LAB267", "The shape already supplies the complete selection.");
            var contract = shapes[byShape];
            CheckClaim(type, contract, use.Source.Name);
            // Preserve contract order, even if the source declares getters in another order.
            foreach (var requirement in Requirements(contract))
                yield return (requirement.Name, origin.Members[requirement.Name.Text]);
            yield break;
        }

        var rule = (KeySelection)projection;
        if (use.Fields.Length == 0) throw use.Rule.Error("LAB260", "Supply at least one property.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var term in rule.Terms)
        {
            // Keep caller tokens for diagnostics and navigation. Fixed terms
            // retain their location in the declaring library.
            foreach (var key in term.Text == rule.Keys.Text ? use.Fields : [term])
            {
                if (!origin.Members.TryGetValue(key.Text, out var member) || !member.Property.Public)
                    throw key.Error("LAB264", $"Expected a declared public property '{key.Text}' on '{origin.Id}'.");
                if (!seen.Add(key.Text)) throw key.Error("LAB265", $"Repeated selector '{key.Text}'.");
                if (rule.Exclude)
                    Derivations.Add(new { use = key.Location, declaration = member.Property.Name.Location,
                        role = "excluded property", target = origin.Id + "." + key.Text });
                else yield return (key, member);
            }
        }
        if (!rule.Exclude) yield break;
        // Complement follows declaration order, independent of exclusion order.
        foreach (var member in origin.Members.Values)
            if (member.Property.Public && !seen.Contains(member.Name))
                yield return (member.Property.Name, member);
    }

    private void ResolveDerivedTypes()
    {
        // Bind in the library, even for rules without any callers.
        foreach (var rule in names.Values.OfType<ShapeSelection>())
        {
            var contract = ContractFor(Scope(rule), rule.Shape);
            if (contract.Nominal) throw rule.Shape.Error("LAB262", "Select a structural shape.");
            if (rule.Public && !contract.Public) throw rule.Shape.Error("LAB207", "A public rule cannot expose a private shape.");
            shapes.Add(rule, contract);
            Derivations.Add(new { use = rule.Shape.Location, declaration = contract.Name.Location,
                role = "shape", target = Identity(contract) });
        }
        var active = new HashSet<Declaration>(ReferenceEqualityComparer.Instance);
        var depths = new Dictionary<Declaration, int>(ReferenceEqualityComparer.Instance);
        foreach (var declaration in names.Values)
            if (declaration is Contract { Parents.Length: > 0 } or Product { Projections.Length: > 0 })
                Visit(declaration, declaration.Name);

        int Visit(Declaration d, Word at)
        {
            if (depths.TryGetValue(d, out int known)) return known;
            if (active.Count >= 32 || !active.Add(d)) throw at.Error("LAB261", "Cyclic or excessively deep type derivation.");
            int depth = 1;
            var scope = Scope(d);
            if (d is Contract { Parents.Length: > 0 } contract)
            {
                var members = contract.Members.ToDictionary(p => p.Name.Text, StringComparer.Ordinal);
                foreach (var label in contract.Parents)
                {
                    var part = ContractFor(scope, label);
                    if (part.Nominal) throw label.Error("LAB262", "Use a structural shape here. Preserve interface claims separately.");
                    if (contract.Public && !part.Public) throw label.Error("LAB207", "A public contract cannot expose a private shape.");
                    Derivations.Add(new { use = label.Location, declaration = part.Name.Location,
                        role = "shape", target = Identity(part) });
                    depth = Math.Max(depth, 1 + Visit(part, label));
                    foreach (var member in Requirements(part))
                    {
                        var name = member.Name.Text;
                        var type = requirements[part][name];
                        if (members.TryAdd(name, member)) requirements[contract].Add(name, type);
                        else if (requirements[contract][name] != type)
                            throw label.Error("LAB263", $"Incompatible results for '{name}' in '{contract.Name.Text}'.");
                    }
                    if (members.Count > 64) throw label.Error("LAB102", "Expected at most 64 combined properties.");
                }
                combined.Add(contract, [.. members.Values]);
            }
            else if (d is Product { Projections.Length: > 0 } product)
            {
                var target = Layouts[Identity(product)];
                var sources = new List<Selection>();
                foreach (var use in product.Projections)
                {
                    if (Lookup(scope, use.Rule) is not ProjectionRule rule)
                        throw use.Rule.Error("LAB266", "Expected a projection declaration.");
                    Derivations.Add(new { use = use.Rule.Location, declaration = rule.Name.Location,
                        role = "projection-rule", target = Identity(rule) });
                    var type = Type(scope, use.Source, null);
                    if (!Layouts.TryGetValue(type.Name, out var origin))
                        throw use.Source.Name.Error("LAB260", "A projection requires a concrete record.");
                    if (product.Public) CheckPublic(type, use.Source.Name);
                    depth = Math.Max(depth, 1 + Visit(origin.Source, use.Source.Name));
                    if (rule is ShapeSelection byShape)
                        depth = Math.Max(depth, 1 + Visit(shapes[byShape], byShape.Shape));
                    var fields = new List<(Word, Member)>();
                    foreach (var (key, source) in SelectMembers(origin, type, rule, use))
                    {
                        var result = source.Type.In(type.Argument);
                        if (product.Public) CheckPublic(result, key);
                        // Retain the resolved type. A computed getter becomes a stored
                        // field, with no getter body, receiver or validation contract.
                        var field = new Property(key, true, source.Property.Type, null, true);
                        if (!target.Members.TryAdd(key.Text, new(scope.Owner, field, result, target.Type, null)))
                            throw key.Error("LAB265", $"Two values would supply '{key.Text}'. Select one source.");
                        if (target.Members.Count > 31) throw key.Error("LAB102", "Expected at most 31 projected fields.");
                        fields.Add((key, source));
                    }
                    if (fields.Count == 0) throw use.Rule.Error("LAB260", "The selection leaves no public properties.");
                    sources.Add(new(type, [.. fields]));
                }
                selections.Add(target, [.. sources]);
            }
            active.Remove(d);
            if (depth > 32) throw at.Error("LAB261", "Excessively deep type derivation.");
            depths.Add(d, depth);
            return depth;
        }
    }
}

internal sealed partial class Body
{
    private Value SuggestProjection(Word name)
    {
        declarations.Suggestions = ["From"];
        throw name.Error("LAB260", "Use From to select the declared fields.");
    }

    private Value Project(Layout target, Call call)
    {
        var sources = declarations.Selections(target);
        if (call.Values.Length != sources.Length)
            throw call.Name.Error("LAB234", $"'{target.Id}.From' expects {sources.Length} source values.");
        var args = new List<Value>();
        declarations.Depends(current, target.Source.Name, call.Name);
        foreach (var (i, source) in sources.Index())
        {
            args.Add(Expect(Bind(call.Values[i]), source.Type, call.Values[i].At));
            foreach (var (use, member) in source.Fields)
                if (!member.Property.Init) declarations.Depends(current, member.Property.Name, use);
        }
        return new(target.Type, ctx => ctx.Project(target, sources, args, call.Name));
    }
}

internal sealed partial class Instance
{
    private int nextProjection;

    internal string Project(Layout target, Selection[] sources, List<Value> args, Word use)
    {
        var values = new List<string>();
        foreach (var (i, source) in sources.Index())
        {
            // A local shares the source, without demanding every field.
            string expression = args[i].Emit(this);
            string receiver = $"source{nextProjection++}";
            locals.Append($"    var {receiver} = {expression};\n");
            foreach (var (key, member) in source.Fields)
                values.Add(Read(member, source.Type, key, receiver));
        }
        string record = output.Spelling(target.Type);
        output.Evidence.Add(new { use = use.Location, declaration = target.Source.Name.Location,
            constructor = target.Id + ".From", role = "projection", target = record });
        return $"{record}(1, {string.Join(", ", values)})";
    }
}
