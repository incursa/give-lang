// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using Monad.Compiler;

namespace LanguageLab;

// Bind every body once. A Value holds a checked type and a rendering of the
// already selected operations. Rendering never performs a new scope lookup.
internal sealed partial class Body(Declarations declarations, Context scope, Word current, Word? variable = null,
    Contract? constraint = null, Layout? owner = null)
{
    private readonly Dictionary<string, Value> symbols = new(StringComparer.Ordinal);

    internal static void Bind(Declarations d, string app)
    {
        foreach (var f in d.Functions.Values)
        {
            var scope = d.Scope(f.Source);
            if (scope.Owner == app && scope.Imports.Contains("Give.Console") && f.Source.Name.Text == "main" &&
                (f.Source.Constant || !f.Source.Public || f.Source.Variable != null || f.Result != Kind.Int || f.Parameters.Length > 1 ||
                 f.Parameters.Any(p => p.Name is not ("int" or "long" or "bool" or "text"))))
                throw f.Source.Name.Error("LAB220", "Expected public int main with at most one int, long, bool or text input.");
            var body = new Body(d, scope, f.Source.Name, f.Source.Variable, f.Constraint);
            foreach (var (i, p) in f.Source.Parameters.Index())
                body.Define(p.Name, f.Parameters[i], Local(p.Name));
            foreach (var s in f.Source.Body)
            {
                if (s.Write && (scope.Owner != app || !scope.Imports.Contains("Give.Console") ||
                    f.Source.Name.Text != "main" || !f.Source.Public || f.Source.Variable != null))
                    throw s.Name.Error("LAB220", "Only public main with import Give.Console may write.");
                var value = body.Bind(s.Value);
                if (s.Write) value = Expect(value, Kind.Text, s.Value.At);
                else body.Define(s.Name, value.Type, Local(s.Name));
                f.Body.Add((s, value));
            }
            f.Return = Expect(body.Bind(f.Source.Return), f.Result, f.Source.Return.At);
        }
        foreach (var layout in d.Layouts.Values)
        {
            var source = layout.Source;
            var scope = d.Scope(source);
            var validator = new Body(d, scope, source.Name, source.Variable);
            foreach (var field in layout.Stored) validator.Define(field.Property.Name, field.Type, Local(field.Property.Name));
            foreach (var check in source.Checks)
                layout.Checks.Add(new(check.At, Expect(validator.Bind(check), Kind.Boolean, check.At)));
            foreach (var member in layout.Members.Values.Where(m => !m.Property.Init))
            {
                var getter = new Body(d, scope, member.Property.Name, source.Variable, owner: layout);
                member.Getter = Expect(getter.Bind(member.Property.Getter!), member.Type, member.Property.Name);
            }
        }
        foreach (var member in d.Extensions)
        {
            var getter = new Body(d, d.Scopes[member.Scope], member.Property.Name);
            getter.Define(member.Extension!, member.Receiver, "receiver");
            member.Getter = Expect(getter.Bind(member.Property.Getter!), member.Type, member.Property.Name);
        }
        d.CheckDependencies();
    }

    internal static string Local(Word name) => "v_" + name.Text;

    private void Define(Word name, Kind type, string code) => Define(name, Literal(type, code));

    private void Define(Word name, Value value)
    {
        if (name.Text == "Console" || name.Text == variable?.Text || !symbols.TryAdd(name.Text, value))
            throw name.Error("LAB201", $"Duplicate or reserved binding '{name.Text}'.");
    }

    private static Value Literal(Kind type, string code) => new(type, _ => code);

    private static Value Expect(Value value, Kind expected, Word at)
    {
        if (value.Type == expected) return value;
        if (expected == Kind.Long && value.Type == Kind.Int)
            return new(Kind.Long, ctx => $"Widen({value.Emit(ctx)})");
        throw at.Error("LAB221", $"Expected {expected}, got {value.Type}.");
    }

    private Value Bind(Expression node) => node switch
    {
        Atom a => Name(a.Token),
        Call c => Invoke(c),
        QualifiedCall c => Qualified(c),
        Switch s => MatchCases(s),
        Read { Receiver: Atom a, ExtensionScope: null } r when
            declarations.Cursor == (r.Name.File.Path, r.Name.Token.Span.Start) &&
            !symbols.ContainsKey(a.Token.Text) && declarations.VisibleUnion(scope, a.Token) is { } union
                => SuggestCases(union, r.Name),
        Read { Receiver: Atom a, ExtensionScope: null } r when
            declarations.Cursor == (r.Name.File.Path, r.Name.Token.Span.Start) &&
            !symbols.ContainsKey(a.Token.Text) && declarations.Projection(scope, a.Token) != null
                => SuggestProjection(r.Name),
        Read r => Property(Bind(r.Receiver), r.Name, r.ExtensionScope),
        Update u => Replace(u),
        Unary u => Prefix(u),
        Binary b => Operation(b),
        Choice c => Select(c),
        _ => throw node.At.Error("LAB100", "Unknown expression.")
    };

    private Value Name(Word token)
    {
        if (declarations.Cursor == (token.File.Path, token.Token.Span.Start)) SuggestConstants();
        if (token.Token.Kind == TokenKind.Number)
        {
            if (!int.TryParse(token.Text, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw token.Error("LAB222", "Expected an i32 literal.");
            return Literal(Kind.Int, token.Text);
        }
        if (token.Token.Kind == TokenKind.QuotedText)
        {
            string text;
            try { text = JsonSerializer.Deserialize<string>(token.Text)!; }
            catch (JsonException) { throw token.Error("LAB222", "Invalid text literal or escape."); }
            if (text.EnumerateRunes().Count() > 85) throw token.Error("LAB222", "Use at most 85 scalars per literal.");
            return Literal(Kind.Text, token.Text);
        }
        if (token.Text is "true" or "false") return Literal(Kind.Boolean, token.Text);
        if (symbols.TryGetValue(token.Text, out var value)) return value;
        if (owner != null)
        {
            var self = Literal(owner.Type, "receiver");
            if (token.Text == "this") return self;
            if (owner.Members.ContainsKey(token.Text)) return Property(self, token);
        }
        if (declarations.Constant(scope, token) is { } constant)
        {
            declarations.Depends(current, constant.Source.Name, token);
            declarations.Editor?.RecordConstant(token, constant);
            return new(constant.Result, ctx => ctx.Constant(constant, token));
        }
        throw token.Error("LAB223", $"No value '{token.Text}' in this scope.");
    }

    private Value Prefix(Unary unary)
    {
        if (unary is { Op.Text: "-", Value: Atom { Token.Token.Kind: TokenKind.Number } n })
        {
            if (!int.TryParse("-" + n.Token.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                throw n.Token.Error("LAB222", "Expected a signed i32 literal.");
            return Literal(Kind.Int, "-" + n.Token.Text);
        }
        var value = Bind(unary.Value);
        if (unary.Op.Text == "!")
        {
            Expect(value, Kind.Boolean, unary.Op);
            return new(Kind.Boolean, ctx => $"!({value.Emit(ctx)})");
        }
        if (!value.Type.Numeric) throw unary.Op.Error("LAB224", "Negation requires a signed integer.");
        return new(value.Type, ctx => $"(0 - {value.Emit(ctx)})");
    }

    private Value Operation(Binary node)
    {
        var a = Bind(node.Left);
        var b = Bind(node.Right);
        string op = node.Op.Text;
        Kind result;
        if (op == "+" && a.Type == Kind.Text && b.Type == Kind.Text) result = Kind.Text;
        else if (a.Type == Kind.Boolean && b.Type == Kind.Boolean && op is "&&" or "||" or "==" or "!=")
            result = Kind.Boolean;
        else if (a.Type.Numeric && b.Type.Numeric && op is not ("&&" or "||"))
        {
            if (op is "<<" or ">>" or ">>>")
            {
                Expect(b, Kind.Int, node.Right.At);
                result = a.Type;
            }
            else
            {
                var common = a.Type == Kind.Long || b.Type == Kind.Long ? Kind.Long : Kind.Int;
                a = Expect(a, common, node.Left.At);
                b = Expect(b, common, node.Right.At);
                result = op is "==" or "!=" or "<" or "<=" or ">" or ">=" ? Kind.Boolean : common;
            }
        }
        else throw node.Op.Error("LAB224", $"Operator '{op}' is unavailable for {a.Type} and {b.Type}.");
        return new(result, ctx => $"({a.Emit(ctx)} {op} {b.Emit(ctx)})");
    }

    private Value Select(Choice node)
    {
        var test = Expect(Bind(node.Test), Kind.Boolean, node.Test.At);
        var yes = Bind(node.Yes);
        var no = Bind(node.No);
        Kind result = yes.Type.Numeric && no.Type.Numeric && yes.Type != no.Type ? Kind.Long : yes.Type;
        yes = Expect(yes, result, node.Yes.At);
        no = Expect(no, result, node.No.At);
        return new(result, ctx => $"(if ({test.Emit(ctx)}) {{ {yes.Emit(ctx)} }} else {{ {no.Emit(ctx)} }})");
    }
}
