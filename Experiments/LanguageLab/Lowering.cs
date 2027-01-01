// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace LanguageLab;

// One closed use of an already bound body. A generic property access carries
// its contract until this point, where a checked concrete member must exist.
internal sealed partial class Instance(Output output, Kind? argument)
{
    internal Kind Resolve(Kind type) => type.In(argument);
    private string Arguments(IEnumerable<Value> values) => string.Join(", ", values.Select(v => v.Emit(this)));

    internal string Construct(Kind type, Value[] values, Call call)
    {
        var target = output.Spelling(type);
        output.Evidence.Add(new { use = call.Name.Location, constructor = type.ToString(),
            declaration = output.Environment.Layouts[type.Name].Source.Name.Location, target });
        return $"{target}(1, {Arguments(values)})";
    }

    internal string Constant(Routine constant, Word use)
    {
        string target = output.Function(constant, null);
        output.Evidence.Add(new { use = use.Location, declaration = constant.Source.Name.Location,
            constant = constant.Id, target });
        return target;
    }

    internal string Call(Routine function, Kind? actual, Value[] args, Call call)
    {
        string target = output.Function(function, actual);
        output.Evidence.Add(new { use = call.Name.Location, declaration = function.Source.Name.Location,
            function = function.Id, generic = actual == null ? null : function.Id, argument = actual?.ToString(),
            inferred = actual != null && call.Explicit == null, constraint = function.Constraint == null ? null :
                output.Environment.Identity(function.Constraint), target });
        return $"{target}({Arguments(args)})";
    }

    internal string Witness(Contract contract, Word name, string receiver)
    {
        var type = argument!;
        output.Environment.CheckClaim(type, contract, name);
        var selected = output.Environment.Layouts[type.Name].Members[name.Text];
        return Read(selected, type, name, receiver, contract);
    }

    internal string Read(Member member, Kind type, Word name, string receiver, Contract? contract = null)
    {
        string target = member.Property.Init ? Output.Field(member) : output.Getter(member, type);
        // Wildcard selections have no reference token for an implicit read.
        if (name != member.Property.Name)
            output.Evidence.Add(new { use = name.Location, receiver = type.ToString(), property = name.Text,
                origin = member.Scope, resolution = member.Extension != null ? "extension" : member.Property.Init ? "stored" : "getter",
                declaration = member.Property.Name.Location, requiredBy = contract == null ? null :
                    output.Environment.Requirements(contract).Single(p => p.Name.Text == name.Text).Name.Location, constraint = contract == null ? null :
                    output.Environment.Identity(contract), target });
        return member.Property.Init ? $"({receiver}).{target}" : $"{target}({receiver})";
    }

    internal string Replace(Kind type, string receiver, Dictionary<string, Value> changes)
    {
        var fields = output.Environment.Layouts[type.Name].Stored.Where(f => changes.ContainsKey(f.Name)).ToArray();
        string target = output.Update(type, fields);
        // Keep each expression at one call site, even when multiple old
        // fields are needed. The callee can demand a subset of its arguments.
        return $"{target}({receiver}, {Arguments(fields.Select(f => changes[f.Name]))})";
    }
}

internal sealed partial class Output(Declarations declarations, string app)
{
    internal Declarations Environment => declarations;
    internal List<object> Evidence { get; } = [.. declarations.Derivations];
    private readonly Dictionary<string, (string Name, string Source)> definitions = new(StringComparer.Ordinal);
    private readonly HashSet<string> active = new(StringComparer.Ordinal);
    private readonly HashSet<string> entryNames = new(StringComparer.Ordinal);
    private int next, length;
    internal bool ConsoleApp => declarations.Scopes[app].Imports.Contains("Give.Console");
    internal static string Field(Member m) => "p_" + m.Name;

    private string Define(string key, string stem, Word at, Func<string, string> generate, bool entry = false)
    {
        if (definitions.TryGetValue(key, out var existing)) return existing.Name;
        if (active.Count >= 64 || !active.Add(key)) throw at.Error("LAB300", $"Cycle or excessive depth resolving {key}.");
        if (next >= 512) throw at.Error("LAB301", "Too many concrete definitions.");
        string name;
        do { name = $"lab{++next}_{stem}"; } while (entryNames.Contains(name));
        if (entry) name = stem;
        string source = generate(name);
        if ((length += source.Length) > 1 << 20) throw at.Error("LAB301", "Generated source exceeds the lab limit.");
        definitions.Add(key, (name, source));
        active.Remove(key);
        return name;
    }

    internal string Source()
    {
        var roots = declarations.Functions.Values.Where(f => declarations.Scope(f.Source).Owner == app &&
            !f.Source.Constant && f.Source.Public && f.Source.Variable == null && Kind.Builtin(f.Result.Name) &&
            f.Parameters.All(p => Kind.Builtin(p.Name)) && (!ConsoleApp || f.Source.Name.Text == "main"))
            .OrderBy(f => f.Id, StringComparer.Ordinal).ToArray();
        if (roots.Length == 0) throw new InvalidDataException($"LAB302 No supported public entry in '{app}'.");
        foreach (var f in roots) entryNames.Add(f.Source.Name.Text);
        // Every constant is a publication obligation, including hidden declarations.
        foreach (var c in declarations.Functions.Values.Where(f => f.Source.Constant).OrderBy(f => f.Id, StringComparer.Ordinal))
            Function(c, null);
        foreach (var f in roots) Function(f, null);
        var result = new StringBuilder($"namespace {app};\n");
        if (ConsoleApp) result.Append("import Give.Console;\n");
        foreach (var (_, body) in definitions.Values) result.Append('\n').Append(body).Append('\n');
        return result.ToString();
    }

    internal string Function(Routine f, Kind? actual)
    {
        bool entry = !f.Source.Constant && actual == null && declarations.Scope(f.Source).Owner == app && entryNames.Contains(f.Source.Name.Text);
        return Define($"function {f.Id}<{actual}>", f.Source.Name.Text, f.Source.Name, name =>
        {
            var ctx = new Instance(this, actual);
            string type = Spelling(ctx.Resolve(f.Result));
            if (f.Source.Constant)
            {
                string initializer = f.Return.Emit(ctx);
                string locals = ctx.TakeLocals();
                // A lowered match may need a local to share its scrutinee.
                if (locals.Length != 0)
                    initializer = Define($"initializer {f.Id}", "initializer", f.Source.Name, helper =>
                        $"private {type} {helper}() {{\n{locals}    return {initializer};\n}}") + "()";
                return $"private const {type} {name} = {initializer};";
            }
            var parameters = f.Source.Parameters.Select((p, i) => Spelling(ctx.Resolve(f.Parameters[i])) + " " + Body.Local(p.Name));
            var text = new StringBuilder(entry ? "public " : "private ")
                .Append(type).Append(' ').Append(name).Append('(').AppendJoin(", ", parameters).Append(") {\n");
            foreach (var (s, value) in f.Body)
            {
                string expression = value.Emit(ctx);
                text.Append(ctx.TakeLocals());
                text.Append(s.Write ? $"    Console.WriteLine({expression});\n" :
                    $"    var {Body.Local(s.Name)} = {expression};\n");
            }
            string result = f.Return.Emit(ctx);
            return text.Append(ctx.TakeLocals()).Append("    return ").Append(result).Append(";\n}").ToString();
        }, entry);
    }

    // Trial-only private layout. The extra constant field gives a
    // projection that demands the validator even for a constant getter.
    // It is never itself accepted as a certificate from a caller.
    internal string Spelling(Kind type)
    {
        if (Kind.Builtin(type.Name)) return type.Name;
        if (declarations.Unions.TryGetValue(type.Name, out var union)) return UnionSpelling(type, union);
        var layout = declarations.Layouts[type.Name];
        return Define($"record {type}", layout.Source.Name.Text, layout.Source.Name, name =>
        {
            var ctx = new Instance(this, type.Argument);
            var fields = layout.Stored;
            string FieldType(Member m) => Spelling(ctx.Resolve(m.Type));
            var parameters = fields.Select(m => $"{FieldType(m)} {Body.Local(m.Property.Name)}");
            string valid = Define($"validator {type}", "valid", layout.Source.Name, check =>
            {
                string inputs = string.Join(", ", parameters);
                string tests = string.Concat(layout.Checks.Select(c => " && (" + c.Test.Emit(ctx) + ")"));
                return $"private bool {check}(int live, {inputs}) {{\n{ctx.TakeLocals()}    return live != 0{tests};\n}}";
            });
            var text = new StringBuilder($"private record {name} {{\n    int live;\n");
            foreach (var field in fields) text.Append($"    {FieldType(field)} {Field(field)};\n");
            Evidence.Add(new { record = type.ToString(), target = name, validator = valid,
                fields = fields.Select(f => f.Name).ToArray(), checks = layout.Checks.Select(c => c.At.Location).ToArray() });
            return text.Append($"    requires {valid};\n}}").ToString();
        });
    }

    internal string Getter(Member member, Kind type) =>
        Define($"read {type} {member.Scope} {member.Name} {member.Extension != null}",
            "get_" + member.Name, member.Property.Name, name =>
        {
            var ctx = new Instance(this, type.Argument);
            var kind = ctx.Resolve(member.Type);
            string result = Spelling(kind);
            string input = Spelling(type);
            string value = member.Getter!.Emit(ctx);
            string guarded = Kind.Builtin(kind.Name) ? $"Require(receiver.live, {value})" :
                $"{Guard(kind, member.Property.Name)}(receiver.live, {value}).payload";
            return $"private {result} {name}({input} receiver) {{\n{ctx.TakeLocals()}    return {guarded};\n}}";
        });

    // Require has a scalar payload in v3. A checked projection from a
    // private pair gates a record without forcing every one of its fields.
    private string Guard(Kind kind, Word at) =>
        Define($"guard {kind}", "guard", at, name =>
        {
            string result = Spelling(kind);
            string check = Define($"guard check {kind}", "guardValid", at, label =>
                $"private bool {label}(int gate, {result} payload) {{ return gate != 0; }}");
            return $"private record {name} {{\n    int gate;\n    {result} payload;\n    requires {check};\n}}";
        });

    internal string Update(Kind type, Member[] changed)
    {
        var layout = declarations.Layouts[type.Name];
        return Define($"update {type} " + string.Join(',', changed.Select(m => m.Name)), "replace", layout.Source.Name, name =>
        {
            string record = Spelling(type);
            var parameters = changed.Select(m => $"{Spelling(m.Type.In(type.Argument))} {Field(m)}");
            var values = layout.Stored.Select(m => changed.Contains(m) ? Field(m) : "prior." + Field(m));
            // Reading prior.live preserves validation of the old receiver even
            // on total replacement. Validate the final candidate in one step.
            return $"private {record} {name}({record} prior, {string.Join(", ", parameters)}) {{\n" +
                $"    return {record}(prior.live, {string.Join(", ", values)});\n}}";
        });
    }
}
