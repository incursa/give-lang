// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace LanguageLab;

internal sealed partial class Declarations
{
    internal EditorBindings? Editor { get; set; }
}

internal sealed partial class Body
{
    // Completion uses the same local scope, namespace lookup, accessibility
    // and ambiguity rules as an ordinary read, even for an incomplete name.
    private void SuggestConstants()
    {
        var choices = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in declarations.Functions.Values.Where(f => f.Source.Constant))
        {
            var name = f.Source.Name;
            if (name == current || symbols.ContainsKey(name.Text) || owner?.Members.ContainsKey(name.Text) == true) continue;
            try
            {
                if (declarations.Constant(scope, name) == f) choices[name.Text] = EditorBindings.Label(f);
            }
            catch (SourceIssue) { } // An ambiguous import has no single completion.
        }
        declarations.Suggestions = [.. choices.Keys];
        declarations.Editor!.Completions = choices;
    }
}

// Extra evidence lives only in the open-buffer protocol. Never publish
// bindings until the generated package has checked and round-tripped.
internal sealed class EditorBindings(Declarations declarations)
{
    internal SortedDictionary<string, string>? Completions { get; set; }
    private readonly List<object> bindings = [];
    internal static string Label(Routine routine) =>
        $"{(routine.Source.Public ? "public" : "private")} const {routine.Result} {routine.Id}";

    internal void RecordConstant(Word use, Routine routine) =>
        bindings.Add(new { use = use.Location, declaration = routine.Source.Name.Location,
            constant = routine.Id, label = Label(routine) });

    internal void RecordTypes(TypeUse? type, Kind? kind)
    {
        while (type != null && kind != null)
        {
            if (declarations.Layouts.TryGetValue(kind.Name, out var layout))
                bindings.Add(new { use = type.Name.Location, declaration = layout.Source.Name.Location,
                    type = kind.ToString(), role = "record" });
            else if (declarations.Unions.TryGetValue(kind.Name, out var union))
                bindings.Add(new { use = type.Name.Location, declaration = union.Source.Name.Location,
                    type = kind.ToString(), role = "union" });
            type = type.Argument;
            kind = kind.Argument;
        }
    }

    internal IEnumerable<object> Bindings()
    {
        foreach (var routine in declarations.Functions.Values)
        {
            var source = routine.Source;
            if (routine.Constraint is { } constraint)
                bindings.Add(new { use = source.Constraint!.Location, declaration = constraint.Name.Location,
                    type = declarations.Identity(constraint), role = constraint.Nominal ? "interface" : "shape" });
            if (!source.Constant) continue;
            RecordConstant(source.Name, routine);
            RecordTypes(source.Result, routine.Result);
        }
        return bindings;
    }

    // The diagnostic span belongs to generated v3. Match its enclosing
    // constant by the exact emitted identity, never by a stem or message.
    internal static SourceIssue? AtConstant(Output output, SourceText source, Diagnostic issue)
    {
        var generated = SyntaxTree.ParseGiveText(source).Root.Functions.FirstOrDefault(f =>
            f.ConstantKeyword != null && f.Span.Start <= issue.Span.Start && issue.Span.End <= f.Span.End);
        if (generated == null) return null;
        foreach (var routine in output.Environment.Functions.Values)
            if (routine.Source.Constant && output.Function(routine, null) == generated.Name.Text)
                return routine.Source.Name.Error(issue.Code,
                    issue.Message.Replace($"'{generated.Name.Text}'", $"'{routine.Id}'", StringComparison.Ordinal));
        return null;
    }
}
