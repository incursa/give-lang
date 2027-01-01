// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

/// <summary>
/// Detached Give syntax for constructing a file without source text or locations.
/// Only syntax can be supplied. Each build produces fresh positioned nodes,
/// tokens and trivia, even when a fragment occurs at several different sites.
/// </summary>
public static partial class GiveSyntax
{
    public enum Access { Implicit, Private, Internal, Public }

    public sealed record Document(string Namespace, ImmutableArray<Declaration> Declarations,
        ImmutableArray<string> Imports = default)
    {
        public string LeadingTrivia { get; init; } = "";
        public string TrailingTrivia { get; init; } = "";
        public SyntaxTree ToSyntaxTree(string path = "") => new Writer().Build(this, path);
    }

    public abstract record Declaration
    {
        private protected Declaration() { }
        public string LeadingTrivia { get; init; } = "";
    }

    public sealed record Parameter(string Type, string Name)
    {
        public string LeadingTrivia { get; init; } = "";
    }
    public sealed record Record(string Name, ImmutableArray<Parameter> Fields,
        ImmutableArray<Function> Operations = default, Access Visibility = Access.Implicit) : Declaration;
    public sealed record Function(string ReturnType, string Name, ImmutableArray<Parameter> Parameters,
        Expression Result, string? TypeParameter = null, Access Visibility = Access.Implicit) : Declaration;

    public abstract record Expression
    {
        private protected Expression() { }
        public string LeadingTrivia { get; init; } = "";
    }

    public sealed record Name(string Text) : Expression;
    public sealed record Number(int Value) : Expression;
    public sealed record Text(string Value) : Expression;
    public sealed record Unary(TokenKind Operator, Expression Operand) : Expression;
    public sealed record Binary(Expression Left, TokenKind Operator, Expression Right) : Expression;
    public sealed record Group(Expression Value) : Expression;
    public sealed record Field(Expression Receiver, string Member) : Expression;
    public sealed record Element(Expression Receiver, Expression Index, bool FromEnd = false) : Expression;
    public sealed record Call(string Function, ImmutableArray<Expression> Arguments,
        string? TypeArgument = null, Expression? Receiver = null) : Expression;

    private sealed partial class Writer
    {
        private readonly StringBuilder text = new();
        private readonly ImmutableArray<SyntaxToken>.Builder tokens = ImmutableArray.CreateBuilder<SyntaxToken>();
        private readonly ImmutableArray<SyntaxTrivia>.Builder trivia = ImmutableArray.CreateBuilder<SyntaxTrivia>();
        private readonly ImmutableArray<SyntaxToken>.Builder body = ImmutableArray.CreateBuilder<SyntaxToken>();
        private readonly ImmutableArray<(TextSpan Span, int TriviaStart)>.Builder expressionSpans =
            ImmutableArray.CreateBuilder<(TextSpan, int)>();
        private bool inBody;

        private TextSpan Span(int start) => TextSpan.FromBounds(start, text.Length);

        private void Space(int count = 1)
        {
            if (count > 0) Trivia(TriviaKind.Whitespace, new string(' ', count));
        }

        private void Line() => Trivia(TriviaKind.LineBreak, "\n");

        private void Trivia(TriviaKind kind, string value)
        {
            // Generated indentation and two successive prefixes can share a
            // whitespace run or form a single CRLF at their boundary.
            if (trivia.Count > 0 && trivia[^1].Kind == kind &&
                (kind == TriviaKind.Whitespace || kind == TriviaKind.LineBreak && trivia[^1].Text == "\r" && value == "\n"))
            {
                var last = trivia[^1];
                trivia[^1] = new(kind, last.Text + value, new(last.Span.Start, last.Span.Length + value.Length));
            }
            else trivia.Add(new(kind, value, new(text.Length, value.Length)));
            text.Append(value);
        }

        private void AuthoredTrivia(string value, bool atEnd = false)
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length == 0) return;
            // Scan just the supplied gap. No document, token or position is
            // accepted from the caller. A line comment cannot hide the next token.
            var gap = Lexer.LexGive(value);
            var items = gap.Tokens[^1].LeadingTrivia;
            if (!gap.Diagnostics.IsEmpty || gap.Tokens.Length != 1 ||
                !atEnd && !items.IsEmpty && items[^1].Kind == TriviaKind.LineComment)
                throw new ArgumentException("Expected complete Give trivia.", nameof(value));
            foreach (var item in items) Trivia(item.Kind, item.Text);
        }

        private SyntaxToken Token(TokenKind kind, string? value = null)
        {
            string spelling = value ?? SyntaxFacts.GetText(kind) ??
                throw new ArgumentException($"Expected a token spelling for {kind}.");
            var token = new SyntaxToken(kind, spelling, new(text.Length, spelling.Length), trivia.ToImmutable());
            trivia.Clear();
            text.Append(spelling);
            tokens.Add(token);
            if (inBody) body.Add(token);
            return token;
        }

        private SyntaxToken Id(string name)
        {
            if (!SyntaxFacts.IsValidIdentifier(name))
                throw new ArgumentException("Expected one Give identifier.", nameof(name));
            return Token(Identifier, name);
        }

        private TextSpan Header(string keyword, string qualified)
        {
            if (string.IsNullOrEmpty(qualified) || qualified.Length > 198)
                throw new ArgumentException("Expected a qualified namespace of up to 198 characters.");
            Id(keyword);
            Space();
            int start = text.Length;
            foreach (string part in qualified.Split('.'))
            {
                if (text.Length != start) Token(Dot);
                Id(part);
            }
            var span = Span(start);
            Token(Semicolon);
            Line();
            return span;
        }

        private SyntaxToken? Modifier(Access access)
        {
            if (access == Access.Implicit) return null;
            var token = Id(access switch
            {
                Access.Private => "private",
                Access.Public => "public",
                Access.Internal => "internal",
                _ => throw new ArgumentException("Unknown declaration visibility.")
            });
            Space();
            return token;
        }

        internal SyntaxTree Build(Document file, string path)
        {
            ArgumentNullException.ThrowIfNull(path);
            AuthoredTrivia(file.LeadingTrivia);
            Header("namespace", file.Namespace);
            var imports = file.Imports.IsDefault ? [] : file.Imports;
            var seen = new HashSet<string>(StringComparer.Ordinal) { file.Namespace };
            TextSpan first = default;
            foreach (string name in imports)
            {
                if (seen.Count > 63 || !seen.Add(name))
                    throw new ArgumentException("Expected distinct imported namespaces.");
                var site = Header("import", name);
                if (first == default) first = site;
            }
            if (file.Declarations.IsDefaultOrEmpty) throw new ArgumentException("Expected a Give declaration.");
            var types = ImmutableArray.CreateBuilder<TypeDeclarationSyntax>();
            var functions = ImmutableArray.CreateBuilder<FunctionSyntax>();
            var visible = new HashSet<int>();
            var local = new HashSet<int>();
            foreach (var declaration in file.Declarations)
            {
                Line();
                var access = declaration switch
                {
                    Record r => r.Visibility,
                    Function f => f.Visibility,
                    _ => throw new ArgumentException("Expected a record or function.")
                };
                inBody = false;
                AuthoredTrivia(declaration.LeadingTrivia);
                Modifier(access);
                inBody = true;
                if (access == Access.Public) visible.Add(text.Length);
                if (access == Access.Internal) local.Add(text.Length);
                if (declaration is Record type) types.Add(WriteRecord(type));
                else functions.Add(WriteFunction((Function)declaration));
                Line();
            }
            AuthoredTrivia(file.TrailingTrivia, atEnd: true);
            Token(EndOfFile);
            var source = new SourceText(text.ToString(), path);
            var root = new CompilationUnitSyntax(functions.DrainToImmutable(), Span(0)) { Types = types.DrainToImmutable() };
            var unit = GiveUnit.Complete(source, file.Namespace, imports, first, [], body.DrainToImmutable(),
                root, visible, local, GiveTemplates.None, libraryAllowed: true);
            return SyntaxTree.Constructed(unit, tokens.DrainToImmutable(), file, expressionSpans.DrainToImmutable());
        }

        private TypeDeclarationSyntax WriteRecord(Record record)
        {
            if (record.Fields.IsDefaultOrEmpty) throw new ArgumentException("Expected record fields.");
            int start = Id("record").Span.Start;
            Space();
            var owner = Id(record.Name);
            Space();
            Token(OpenBrace);
            var fields = ImmutableArray.CreateBuilder<FieldSyntax>();
            foreach (var field in record.Fields)
            {
                ArgumentNullException.ThrowIfNull(field);
                Line();
                Space(4);
                AuthoredTrivia(field.LeadingTrivia);
                var type = Id(field.Type);
                Space();
                var name = Id(field.Name);
                Token(Semicolon);
                fields.Add(new(type, name, Span(type.Span.Start)));
            }
            var members = ImmutableArray.CreateBuilder<FunctionSyntax>();
            if (!record.Operations.IsDefault)
                foreach (var method in record.Operations)
                {
                    Line();
                    Space(4);
                    members.Add(WriteFunction(method, owner));
                }
            Line();
            Token(CloseBrace);
            return new(owner, null, Span(start))
            {
                Kind = DeclarationKind.Record, Fields = fields.DrainToImmutable(), Members = members.DrainToImmutable()
            };
        }

        private FunctionSyntax WriteFunction(Function fn, SyntaxToken? owner = null)
        {
            ArgumentNullException.ThrowIfNull(fn);
            if (fn.Parameters.IsDefault) throw new ArgumentException("Expected a parameter list.");
            if (owner != null) AuthoredTrivia(fn.LeadingTrivia);
            int start = text.Length;
            var types = ImmutableArray.CreateBuilder<SyntaxToken>();
            var names = ImmutableArray.CreateBuilder<SyntaxToken>();
            SyntaxToken? access = null;
            if (owner != null)
            {
                if (fn.TypeParameter != null) throw new ArgumentException("A record operation cannot declare a type parameter.");
                access = Modifier(fn.Visibility);
                var keyword = Id("operation");
                names.Add(new(Identifier, "self", keyword.Span, []));
                types.Add(owner);
                Space();
            }
            var resultType = Id(fn.ReturnType);
            Space();
            var name = Id(fn.Name);
            SyntaxToken? generic = null;
            if (fn.TypeParameter != null)
            {
                Token(Less);
                generic = Id(fn.TypeParameter);
                Token(Greater);
            }
            Token(OpenParen);
            for (int i = 0; i < fn.Parameters.Length; i++)
            {
                var p = fn.Parameters[i];
                ArgumentNullException.ThrowIfNull(p);
                if (i > 0) { Token(Comma); Space(); }
                AuthoredTrivia(p.LeadingTrivia);
                types.Add(Id(p.Type));
                Space();
                names.Add(Id(p.Name));
            }
            Token(CloseParen);
            Space();
            Token(OpenBrace);
            Space();
            Token(Return);
            Space();
            var expression = WriteExpression(fn.Result);
            Token(Semicolon);
            Space();
            Token(CloseBrace);
            var reference = expression as ReferenceExpressionSyntax;
            return new(name, names.DrainToImmutable(), [], [], Span(start))
            {
                ParameterTypes = types.DrainToImmutable(), TypeParameter = generic, ReturnType = resultType,
                AccessKeyword = access, DeclaringType = owner?.Text,
                ReturnExpression = reference == null ? expression : null, ScalarReturn = reference?.Reference
            };
        }
    }
}
