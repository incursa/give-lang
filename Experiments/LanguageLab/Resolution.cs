// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace LanguageLab;

internal sealed partial class Body
{
    private IEnumerable<Member> VisibleExtensions(Kind type) => declarations.Extensions.Where(
        m => m.Receiver == type && scope.CanSee(m.Scope, m.Property.Public));

    private IEnumerable<string> Readable(Kind type)
    {
        if (type == Kind.Variable)
            return constraint == null ? [] : declarations.Requirements(constraint).Select(m => m.Name.Text);
        if (!declarations.Layouts.TryGetValue(type.Name, out var layout)) return [];
        var accessible = layout.Members.Values.Where(m => m.Property.Public || owner == layout);
        var extensions = VisibleExtensions(type).GroupBy(m => m.Name)
            .Where(g => !layout.Members.ContainsKey(g.Key) && g.Count() == 1);
        return accessible.Select(m => m.Name).Concat(extensions.Select(g => g.Key));
    }

    private Value Property(Value receiver, Word name, string? qualifier = null)
    {
        var type = receiver.Type;
        if (qualifier == null && declarations.Cursor == (name.File.Path, name.Token.Span.Start))
            declarations.Suggestions = [.. Readable(type).Order(StringComparer.Ordinal)];
        if (type == Kind.Variable)
        {
            // Never use the accidental members of a particular instantiation.
            if (qualifier != null || constraint == null || declarations.Requirement(constraint, name.Text) is not { } result)
                throw name.Error("LAB230", $"The constraint on '{variable!.Text}' does not expose '{name.Text}'.");
            return new(result, ctx => ctx.Witness(constraint, name, receiver.Emit(ctx)));
        }
        if (!declarations.Layouts.TryGetValue(type.Name, out var layout))
            throw name.Error("LAB231", $"'{type}' has no trial properties.");
        if (qualifier == null && layout.Members.TryGetValue(name.Text, out var declared))
        {
            if (!declared.Property.Public && owner != layout)
                throw name.Error("LAB232", $"'{type}.{name.Text}' is private to its declaring type.");
            if (!declared.Property.Init) declarations.Depends(current, declared.Property.Name, name);
            return new(declared.Type.In(type.Argument), ctx =>
                ctx.Read(declared, ctx.Resolve(type), name, receiver.Emit(ctx)));
        }
        var candidates = VisibleExtensions(type).Where(m => m.Name == name.Text &&
                (qualifier == null || m.Scope == qualifier))
            .OrderBy(m => m.Scope, StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0)
            throw name.Error("LAB231", $"No accessible '{name.Text}' on '{type}' in {scope.Owner}.");
        if (candidates.Length != 1)
            throw name.Error("LAB233", $"Ambiguous extension. Select " +
                string.Join(" or ", candidates.Select(m => $"{m.Scope}.{m.Name}(receiver)")) + ".");
        var extension = candidates[0];
        declarations.Depends(current, extension.Property.Name, name);
        return new(extension.Type, ctx => ctx.Read(extension, type, name, receiver.Emit(ctx)));
    }

    private Value Invoke(Call call)
    {
        if (symbols.ContainsKey(call.Name.Text))
            throw call.Name.Error("LAB225", $"Local value '{call.Name.Text}' is not callable.");
        var args = call.Values.Select(Bind).ToArray();
        if (call.Name.Text is "FormatInt" or "Widen" or "Narrow")
        {
            if (args.Length != 1 || call.Explicit != null)
                throw call.Name.Error("LAB234", "Expected one value and no type argument.");
            var arg = Expect(args[0], call.Name.Text == "Narrow" ? Kind.Long : Kind.Int, call.Values[0].At);
            var output = call.Name.Text switch { "FormatInt" => Kind.Text, "Widen" => Kind.Long, _ => Kind.Int };
            return new(output, ctx => $"{call.Name.Text}({arg.Emit(ctx)})");
        }
        var d = declarations.Lookup(scope, call.Name);
        declarations.Depends(current, d.Name, call.Name);
        string id = declarations.Identity(d);
        switch (d)
        {
            case Product p:
                var layout = declarations.Layouts[id];
                var fields = layout.Stored;
                if (fields.Any(f => !f.Property.Public) && owner != layout)
                    throw call.Name.Error("LAB232", $"The positional constructor of '{id}' has a private initializer.");
                var argument = Match(call, p.Variable, [.. fields.Select(f => f.Type)], args);
                var result = new Kind(id, argument);
                return new(result, ctx => ctx.Construct(ctx.Resolve(result), args, call));
            case Function { Constant: true }:
                throw call.Name.Error("LAB225", "Use a constant without parentheses.");
            case Function:
                var function = declarations.Functions[id];
                if (function.Source.Body.Any(s => s.Write))
                    throw call.Name.Error("LAB220", "A console entry cannot supply a value to a pure expression.");
                var actual = Match(call, function.Source.Variable, function.Parameters, args);
                if (function.Constraint is { } required)
                {
                    if (actual == Kind.Variable) CheckForwarding(required, call.Name);
                    else declarations.CheckClaim(actual!, required, call.Name);
                }
                return new(function.Result.In(actual), ctx =>
                    ctx.Call(function, actual == null ? null : ctx.Resolve(actual), args, call));
            case ProjectionRule:
                throw call.Name.Error("LAB266", "Apply a projection in a record declaration.");
            default:
                throw call.Name.Error("LAB234", "A shape or interface cannot construct a value.");
        }
    }

    // Prove the call from the open signature. A concrete specialization may
    // have additional members or claims that are absent from this promise.
    private void CheckForwarding(Contract required, Word at)
    {
        if (constraint == required) return;
        string id = declarations.Identity(required);
        if (constraint == null || required.Nominal)
            throw at.Error("LAB210", $"The caller does not promise '{id}'.");

        // Trial shapes consist solely of public getters. Preserve their exact
        // result types, including the declaring identity of a nested record.
        foreach (var member in declarations.Requirements(required))
        {
            string name = member.Name.Text;
            var expected = declarations.Requirement(required, name);
            if (declarations.Requirement(constraint, name) != expected)
                throw at.Error("LAB211", $"'{declarations.Identity(constraint)}' must guarantee a public {expected} {name} getter for '{id}'.");
        }
    }

    private Kind? Match(Call call, Word? parameter, Kind[] parameters, Value[] args)
    {
        if (args.Length != parameters.Length)
            throw call.Name.Error("LAB234", $"'{call.Name.Text}' expects {parameters.Length} values, got {args.Length}.");
        Kind? actual = null;
        if (call.Explicit != null)
        {
            if (parameter == null) throw call.Name.Error("LAB206", "Unexpected type argument.");
            actual = declarations.Type(scope, call.Explicit, variable);
            declarations.Editor?.RecordTypes(call.Explicit, actual);
        }
        else if (parameter != null)
        {
            for (int i = 0; i < args.Length; i++) Infer(parameters[i], args[i].Type);
            if (actual == null) throw call.Name.Error("LAB235", $"Cannot infer '{parameter.Text}'. Supply it explicitly.");
        }
        for (int i = 0; i < args.Length; i++)
            args[i] = Expect(args[i], parameters[i].In(actual), call.Values[i].At);
        return actual;

        void Infer(Kind parameterType, Kind valueType)
        {
            if (parameterType == Kind.Variable)
            {
                if (actual != null && actual != valueType)
                    throw call.Name.Error("LAB235", $"Conflicting inferences for '{parameter!.Text}': {actual} and {valueType}.");
                actual = valueType;
            }
            else if (parameterType.Name == valueType.Name && parameterType.Argument != null && valueType.Argument != null)
                Infer(parameterType.Argument, valueType.Argument);
        }
    }

    private Value Replace(Update update)
    {
        var receiver = Bind(update.Receiver);
        if (!declarations.Layouts.TryGetValue(receiver.Type.Name, out var layout))
            throw update.Keyword.Error("LAB240", "A functional update requires a concrete record.");
        declarations.Depends(current, layout.Source.Name, update.Keyword);
        var changed = new Dictionary<string, Value>(StringComparer.Ordinal);
        foreach (var (key, expression) in update.Fields)
        {
            if (!layout.Members.TryGetValue(key.Text, out var field) || !field.Property.Init)
                throw key.Error("LAB240", $"'{key.Text}' is not an initialized stored property of '{receiver.Type}'.");
            if (owner != layout && !field.Property.Public) throw key.Error("LAB232", $"'{key.Text}' has a private initializer.");
            if (!changed.TryAdd(key.Text, Expect(Bind(expression), field.Type.In(receiver.Type.Argument), expression.At)))
                throw key.Error("LAB241", $"Duplicate replacement for '{key.Text}'.");
        }
        return new(receiver.Type, ctx => ctx.Replace(ctx.Resolve(receiver.Type), receiver.Emit(ctx), changed));
    }
}
