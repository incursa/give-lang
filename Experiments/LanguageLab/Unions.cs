// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace LanguageLab;

internal sealed record CaseInfo(Variant Source, int Tag, Kind[] Fields)
{
    public string Field(int index) => $"arm{Tag}item{index}";
}

internal sealed class UnionInfo(string id, Union source)
{
    internal Union Source => source;
    internal Kind Type { get; } = new(id, source.Variable == null ? null : Kind.Variable);
    internal Dictionary<string, CaseInfo> Cases { get; } = new(StringComparer.Ordinal);

    internal CaseInfo Find(Word label) => Cases.TryGetValue(label.Text, out var item) ? item :
        throw label.Error("LAB251", $"No case '{label.Text}' in '{id}'. Choose {string.Join(", ", Cases.Keys)}.");
}

internal sealed partial class Declarations
{
    internal readonly Dictionary<string, UnionInfo> Unions = new(StringComparer.Ordinal);

    private void Register(string id, Union source, Context scope)
    {
        var info = new UnionInfo(id, source);
        Unions.Add(id, info);
        int slots = 1;
        foreach (var option in source.Cases)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            List<Kind> fields = [];
            foreach (var field in option.Fields)
            {
                if (++slots > 32) throw field.Name.Error("LAB102", "The trial layout has room for 31 payload fields.");
                if (!names.Add(field.Name.Text)) throw field.Name.Error("LAB250", "Repeated payload name.");
                var type = Type(scope, field.Type, source.Variable);
                if (source.Public) CheckPublic(type, field.Type.Name);
                fields.Add(type);
            }
            if (!info.Cases.TryAdd(option.Name.Text, new(option, info.Cases.Count, [.. fields])))
                throw option.Name.Error("LAB250", $"Repeated case '{option.Name.Text}'.");
        }
    }

    internal UnionInfo? VisibleUnion(Context scope, Word name)
    {
        if (!Visible(scope, name.Text)) return null;
        return Lookup(scope, name) is Union u ? Unions[Identity(u)] : null;
    }

    private IEnumerable<(Kind Type, TypeUse Source)> PayloadFields(Kind type)
    {
        if (Layouts.TryGetValue(type.Name, out var layout))
            return layout.Stored.Select(m => (m.Type, m.Property.Type));
        return Unions[type.Name].Cases.Values.SelectMany(c =>
            c.Fields.Select((t, i) => (t, c.Source.Fields[i].Type)));
    }
}

internal sealed partial class Body
{
    private Value SuggestCases(UnionInfo union, Word at)
    {
        declarations.Suggestions = [.. union.Cases.Keys];
        throw at.Error("LAB251", "Choose a union case.");
    }

    private Value Qualified(QualifiedCall expression)
    {
        var call = expression.Call;
        if (expression.Argument == null && declarations.Projection(scope, expression.Owner) is { } projection)
        {
            if (declarations.Cursor == (call.Name.File.Path, call.Name.Token.Span.Start)) return SuggestProjection(call.Name);
            if (call.Name.Text == "From") return Project(projection, call);
        }
        var union = declarations.VisibleUnion(scope, expression.Owner);
        if (union == null)
        {
            if (expression.Argument != null || call.Values.Length != 1)
                throw call.Name.Error("LAB234", "Expected a union case or a qualified extension with a single argument.");
            return Property(Bind(call.Values[0]), call.Name, expression.Owner.Text);
        }
        if (declarations.Cursor == (call.Name.File.Path, call.Name.Token.Span.Start))
            declarations.Suggestions = [.. union.Cases.Keys];
        var option = union.Find(call.Name);
        var args = call.Values.Select(Bind).ToArray();
        var argument = Match(call with { Explicit = expression.Argument }, union.Source.Variable, option.Fields, args);
        var type = union.Type.In(argument);
        return new(type, ctx => ctx.CaseValue(ctx.Resolve(type), union, option, args, call.Name));
    }

    private Value MatchCases(Switch node)
    {
        var subject = Bind(node.Subject);
        if (!declarations.Unions.TryGetValue(subject.Type.Name, out var union))
            throw node.Keyword.Error("LAB252", $"Expected a closed union, got '{subject.Type}'.");
        var remaining = union.Cases.Keys.ToHashSet(StringComparer.Ordinal);
        List<(CaseInfo Case, Arm Syntax, Value Result)> branches = [];
        foreach (var arm in node.Arms)
        {
            var option = union.Find(arm.Case);
            if (!remaining.Remove(arm.Case.Text))
                throw arm.Case.Error("LAB253", $"Duplicate arm '{arm.Case.Text}'.");
            if (option.Fields.Length != arm.Bindings.Length)
                throw arm.Case.Error("LAB254", $"'{arm.Case.Text}' binds {option.Fields.Length} values.");
            foreach (var (index, name) in arm.Bindings.Index())
            {
                var type = option.Fields[index].In(subject.Type.Argument);
                Define(name, new(type, ctx => ctx.Subject(node) + "." + option.Field(index)));
            }
            var result = Bind(arm.Result);
            foreach (var name in arm.Bindings) symbols.Remove(name.Text);
            branches.Add((option, arm, result));
        }
        if (remaining.Count != 0)
            throw node.Keyword.Error("LAB255", "Missing cases: " + string.Join(", ", remaining.Order(StringComparer.Ordinal)) + ".");
        var resultType = branches[0].Result.Type;
        if (branches.All(b => b.Result.Type.Numeric) && branches.Any(b => b.Result.Type == Kind.Long))
            resultType = Kind.Long;
        var cases = branches.Select(b => (b.Case, b.Syntax.Case, Expect(b.Result, resultType, b.Syntax.Result.At))).ToArray();
        return new(resultType, ctx => ctx.SelectCase(node, subject, cases, ctx.Resolve(resultType)));
    }
}

internal sealed partial class Instance
{
    private readonly Dictionary<Switch, string> subjects = new(ReferenceEqualityComparer.Instance);
    private readonly StringBuilder locals = new();
    private int nextJoin;

    internal string TakeLocals()
    {
        var result = locals.ToString();
        locals.Clear();
        return result;
    }

    internal string Subject(Switch node) => subjects[node];

    internal string CaseValue(Kind type, UnionInfo layout, CaseInfo option, Value[] args, Word use)
    {
        string target = output.Spelling(type);
        output.CaseEvidence(use, type, option, true);
        var values = new List<string> { option.Tag.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        foreach (var item in layout.Cases.Values)
        foreach (var (index, field) in item.Fields.Index())
            values.Add(item == option ? args[index].Emit(this) : output.Padding(field.In(type.Argument), use));
        return $"{target}({string.Join(", ", values)})";
    }

    internal string SelectCase(Switch node, Value subject, (CaseInfo Case, Word Label, Value Result)[] cases, Kind resultType)
    {
        // A pure v3 local shares a producer. Hoisting it past an unselected
        // guard does not demand it. Its dependencies may introduce locals too.
        string expression = subject.Emit(this);
        string name = $"choice{subjects.Count}";
        subjects.Add(node, name);
        locals.Append($"    var {name} = {expression};\n");
        // Labels are exhaustive and disjoint. Split by tag and name the
        // intermediate choices so a broad union does not become one deeply
        // nested source expression. Each child is still demanded lazily.
        Array.Sort(cases, (a, b) => a.Case.Tag.CompareTo(b.Case.Tag));
        string result = Choose(0, cases.Length);
        return cases.Length == 1 ? output.SingleCase(resultType, name, result, node.Keyword) : result;

        string Choose(int start, int end)
        {
            if (end - start == 1)
            {
                var branch = cases[start];
                output.CaseEvidence(branch.Label, Resolve(subject.Type), branch.Case, false);
                return branch.Result.Emit(this);
            }
            int middle = start + (end - start) / 2;
            string left = Choose(start, middle), right = Choose(middle, end);
            string join = $"join{nextJoin++}";
            locals.Append($"    var {join} = if ({name}.tag < {middle}) {{ {left} }} else {{ {right} }};\n");
            return join;
        }
    }
}

internal sealed partial class Output
{
    internal string SingleCase(Kind result, string name, string value, Word at) =>
        Kind.Builtin(result.Name) ? $"Require({name}.tag == 0, {value})" :
            $"{Guard(result, at)}(if ({name}.tag == 0) {{ 1 }} else {{ 0 }}, {value}).payload";

    internal void CaseEvidence(Word use, Kind type, CaseInfo option, bool construct) =>
        Evidence.Add(new { use = use.Location, declaration = option.Source.Name.Location,
            constructor = type + "." + option.Source.Name.Text, role = construct ? "constructor" : "pattern" });

    private string UnionSpelling(Kind type, UnionInfo union) =>
        Define($"union {type}", union.Source.Name.Text, union.Source.Name, name =>
        {
            var text = new StringBuilder($"private record {name} {{\n    int tag;\n");
            foreach (var option in union.Cases.Values)
            foreach (var (index, field) in option.Fields.Index())
                text.Append($"    {Spelling(field.In(type.Argument))} {option.Field(index)};\n");
            return text.Append('}').ToString();
        });

    // Only compiler-generated private records cross helper boundaries.
    // Inactive fields are inaccessible. No tag or padding is a public input.
    internal string Padding(Kind type, Word at)
    {
        if (Kind.Builtin(type.Name)) return type.Name switch
        {
            "int" => "0", "long" => "Widen(0)", "bool" => "false", "text" => "\"\"",
            "bytes" => "Utf8(\"\")", "lines" => "SplitLines(\"\")",
            _ => throw at.Error("LAB256", $"No inactive representation of {type}.")
        };
        // Share definitions instead of recursively duplicating inactive products.
        string helper = Define($"padding {type}", "unused", at, name =>
        {
            var fields = new List<string> { "0" };
            if (declarations.Unions.TryGetValue(type.Name, out var union))
                foreach (var option in union.Cases.Values)
                    fields.AddRange(option.Fields.Select(t => Padding(t.In(type.Argument), at)));
            else fields.AddRange(declarations.Layouts[type.Name].Stored.Select(m => Padding(m.Type.In(type.Argument), at)));
            string record = Spelling(type);
            return $"private {record} {name}() {{ return {record}({string.Join(", ", fields)}); }}";
        });
        return helper + "()";
    }
}
