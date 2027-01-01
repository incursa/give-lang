// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace LanguageLab;

// A single invariant parameter is sufficient to compare a concrete record,
// a constrained operation and a nested container. Never substitute by layout.
internal sealed record Kind(string Name, Kind? Argument = null)
{
    internal static readonly Kind Variable = new("$T"), Int = new("int"), Long = new("long"),
        Boolean = new("bool"), Text = new("text");
    internal static bool Builtin(string name) => name is "int" or "long" or "bool" or "text" or "string" or "bytes" or "lines";
    internal bool Numeric => this == Int || this == Long;
    internal Kind In(Kind? actual) => this == Variable ? actual ?? this :
        Argument == null ? this : new(Name, Argument.In(actual));
    public override string ToString() => Argument == null ? Name : $"{Name}<{Argument}>";
}

internal sealed record Context(string Owner, string[] Imports)
{
    public bool CanSee(string owner, bool visible) => Owner == owner || visible && Imports.Contains(owner);
}

internal sealed record Value(Kind Type, Func<Instance, string> Emit);
internal sealed record Condition(Word At, Value Test);
internal sealed class Member(string scope, Property property, Kind type, Kind receiver, Word? extension)
{
    internal string Scope => scope;
    internal Property Property => property;
    internal Kind Type => type;
    internal Kind Receiver => receiver;
    internal Word? Extension => extension;
    internal string Name => property.Name.Text;
    internal Value? Getter { get; set; }
}

internal sealed class Layout(string id, Product product)
{
    internal string Id => id;
    internal Product Source => product;
    internal Kind Type { get; } = new(id, product.Variable == null ? null : Kind.Variable);
    internal Dictionary<string, Member> Members { get; } = new(StringComparer.Ordinal);
    internal Member[] Stored => [.. Members.Values.Where(m => m.Property.Init)];
    internal List<string> Claims { get; } = [];
    internal List<Condition> Checks { get; } = [];
}

internal sealed class Routine(string id, Function source, Kind result, Kind[] parameters, Contract? constraint)
{
    internal string Id => id;
    internal Function Source => source;
    internal Kind Result => result;
    internal Kind[] Parameters => parameters;
    internal Contract? Constraint => constraint;
    internal List<(Statement Statement, Value Value)> Body { get; } = [];
    internal Value Return { get; set; } = null!;
}

internal sealed partial class Declarations
{
    internal readonly Dictionary<string, Context> Scopes = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, Layout> Layouts = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, Routine> Functions = new(StringComparer.Ordinal);
    internal readonly List<Member> Extensions = [];
    internal (string File, int Offset)? Cursor { get; init; }
    internal string[]? Suggestions { get; set; }
    private readonly Dictionary<string, Declaration> names = new(StringComparer.Ordinal);
    private readonly Dictionary<Declaration, string> owners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Contract, Dictionary<string, Kind>> requirements = new(ReferenceEqualityComparer.Instance);

    internal Context Scope(Declaration d) => Scopes[owners[d]];
    internal string Identity(Declaration d) => owners[d] + "." + d.Name.Text;
    internal Kind? Requirement(Contract contract, string name) => requirements[contract].GetValueOrDefault(name);

    internal Declarations(FileUnit[] files)
    {
        // Collect a whole namespace before checking any type or body. A
        // declaration keeps its own imports when called by another consumer.
        foreach (var group in files.GroupBy(f => f.Owner))
        {
            if (group.Key == "Give.Console") throw new InvalidDataException("Give.Console is a reserved host capability.");
            string[] imports = [.. group.SelectMany(f => f.Imports).Select(n => n.Text).Distinct().Order(StringComparer.Ordinal)];
            Scopes.Add(group.Key, new(group.Key, imports));
            foreach (var d in group.SelectMany(f => f.Declarations))
            {
                owners.Add(d, group.Key);
                if (d is Extension) continue;
                if (Kind.Builtin(d.Name.Text) && d is not Product { Name.Text: "string" } ||
                    d.Name.Text is "Console" or "FormatInt" or "Widen" or "Narrow" ||
                    !names.TryAdd(Identity(d), d))
                    throw d.Name.Error("LAB201", $"Duplicate or reserved declaration '{d.Name.Text}'.");
            }
        }
        if (owners.Count > 256) throw new InvalidDataException("Expected at most 256 declarations in a trial package.");
        foreach (var file in files)
        foreach (var name in file.Imports)
            if (name.Text == file.Owner || (!Scopes.ContainsKey(name.Text) && name.Text != "Give.Console"))
                throw name.Error("LAB202", $"Supply the imported namespace '{name.Text}' as a separate input.");

        foreach (var (id, d) in names)
        {
            var scope = Scope(d);
            Word? variable = d switch { Function fn => fn.Variable, Product prod => prod.Variable, Union u => u.Variable, _ => null };
            if (variable != null && (Kind.Builtin(variable.Text) || Visible(scope, variable.Text)))
                throw variable.Error("LAB201", $"A type parameter cannot hide '{variable.Text}'.");
            switch (d)
            {
                case Union union:
                    Register(id, union, scope);
                    break;
                case Product p:
                    var layout = new Layout(id, p);
                    Layouts.Add(id, layout);
                    foreach (var property in p.Members)
                    {
                        var type = Type(scope, property.Type, p.Variable);
                        if (p.Public && property.Public) CheckPublic(type, property.Type.Name);
                        if (!layout.Members.TryAdd(property.Name.Text, new(scope.Owner, property, type, layout.Type, null)))
                            throw property.Name.Error("LAB201", $"Duplicate property '{property.Name.Text}'.");
                    }
                    if (p.Projections.Length == 0 && layout.Stored.Length is < 1 or > 31)
                        throw p.Name.Error("LAB203", "Expected 1–31 stored properties in a trial record.");
                    break;
                case Contract c:
                    var properties = new Dictionary<string, Kind>(StringComparer.Ordinal);
                    foreach (var member in c.Members)
                    {
                        var type = Type(scope, member.Type, null);
                        if (c.Public) CheckPublic(type, member.Type.Name);
                        if (!properties.TryAdd(member.Name.Text, type))
                            throw member.Name.Error("LAB201", $"Duplicate property '{member.Name.Text}'.");
                    }
                    requirements.Add(c, properties);
                    break;
                case Function f:
                    var constraint = f.Constraint == null ? null : ContractFor(scope, f.Constraint);
                    var result = Type(scope, f.Result, f.Variable);
                    Kind[] parameters = [.. f.Parameters.Select(p => Type(scope, p.Type, f.Variable))];
                    if (f.Public)
                    {
                        CheckPublic(result, f.Result.Name);
                        foreach (var (i, parameter) in f.Parameters.Index()) CheckPublic(parameters[i], parameter.Type.Name);
                        if (constraint is { Public: false })
                            throw f.Constraint!.Error("LAB207", "A public function cannot require a private constraint.");
                    }
                    Functions.Add(id, new(id, f, result, parameters, constraint));
                    break;
            }
        }
        ResolveDerivedTypes();
        foreach (var layout in Layouts.Values)
        foreach (var name in layout.Source.Claims)
        {
            var contract = ContractFor(Scope(layout.Source), name);
            if (layout.Source.Public && !contract.Public)
                throw name.Error("LAB207", "A public type cannot declare a private contract.");
            if (layout.Claims.Contains(Identity(contract))) throw name.Error("LAB201", $"Repeated contract '{name.Text}'.");
            layout.Claims.Add(Identity(contract));
            CheckClaim(layout.Type, contract, name);
        }

        foreach (var ext in owners.Keys.OfType<Extension>())
        {
            var scope = Scope(ext);
            var receiver = Type(scope, ext.Receiver.Type, null);
            if (!Layouts.ContainsKey(receiver.Name)) throw ext.Receiver.Name.Error("LAB203", "Extend a concrete trial record.");
            foreach (var p in ext.Members)
            {
                var type = Type(scope, p.Type, null);
                if (p.Public)
                {
                    CheckPublic(receiver, ext.Receiver.Type.Name);
                    CheckPublic(type, p.Type.Name);
                }
                if (Extensions.Any(m => m.Scope == scope.Owner && m.Receiver == receiver && m.Name == p.Name.Text))
                    throw p.Name.Error("LAB201", $"Duplicate extension for {receiver}.{p.Name.Text}.");
                Extensions.Add(new(scope.Owner, p, type, receiver, ext.Receiver.Name));
            }
        }
    }

    private bool Visible(Context scope, string label) => names.ContainsKey(scope.Owner + "." + label) ||
        scope.Imports.Any(ns => names.GetValueOrDefault(ns + "." + label) is { Public: true });

    private void CheckPublic(Kind type, Word at)
    {
        if (names.GetValueOrDefault(type.Name) is { Public: false })
            throw at.Error("LAB207", $"A public signature cannot expose private type '{type.Name}'.");
        if (type.Argument != null) CheckPublic(type.Argument, at);
    }

    internal Routine? Constant(Context scope, Word name) =>
        Visible(scope, name.Text) && Lookup(scope, name) is Function { Constant: true } f
            ? Functions[Identity(f)] : null;

    internal Declaration Lookup(Context scope, Word name)
    {
        if (names.TryGetValue(scope.Owner + "." + name.Text, out var own)) return own;
        var matches = scope.Imports.Select(ns => names.GetValueOrDefault(ns + "." + name.Text))
            .Where(d => d is { Public: true }).ToArray();
        return matches.Length switch
        {
            1 => matches[0]!,
            0 => throw name.Error("LAB202", $"No visible declaration named '{name.Text}' in {scope.Owner}."),
            _ => throw name.Error("LAB204", $"Ambiguous name '{name.Text}' from " +
                string.Join(", ", matches.Select(d => Identity(d!))) + ".")
        };
    }

    private Contract ContractFor(Context scope, Word name) => Lookup(scope, name) as Contract ??
        throw name.Error("LAB205", "Expected an interface or shape.");

    internal Kind Type(Context scope, TypeUse type, Word? variable)
    {
        string label = type.Name.Text;
        // Preserve the release's contextual alias. A visible 'string' record wins.
        bool aliasHidden = label == "string" && Visible(scope, label);
        if (variable?.Text == label || Kind.Builtin(label) && !aliasHidden)
        {
            if (type.Argument != null) throw type.Name.Error("LAB206", $"'{label}' does not take a type argument.");
            return variable?.Text == label ? Kind.Variable : new(label == "string" ? "text" : label);
        }
        var declaration = Lookup(scope, type.Name);
        var parameter = declaration switch
        {
            Product p => p.Variable,
            Union u => u.Variable,
            _ => throw type.Name.Error("LAB205", "Expected a record or union type. Use a contract as a constraint.")
        };
        if ((parameter == null) != (type.Argument == null))
            throw type.Name.Error("LAB206", $"'{label}' expects {(parameter == null ? "no type arguments" : "one type argument")}.");
        return new(Identity(declaration), type.Argument == null ? null : Type(scope, type.Argument, variable));
    }

    internal void CheckClaim(Kind type, Contract constraint, Word at)
    {
        string id = Identity(constraint);
        if (!Layouts.TryGetValue(type.Name, out var layout))
            throw at.Error("LAB210", $"'{type}' does not supply '{id}'.");
        if (constraint.Nominal && !layout.Claims.Contains(id))
            throw at.Error("LAB210", $"'{type}' must explicitly declare '{id}'. Extensions cannot supply conformance.");
        foreach (var (name, expected) in requirements[constraint])
            if (!layout.Members.TryGetValue(name, out var member) || !member.Property.Public ||
                member.Type.In(type.Argument) != expected)
                throw at.Error("LAB211", $"'{type}' needs a public {expected} {name} getter to satisfy '{id}'.");
    }
}
