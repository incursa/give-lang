// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace LanguageLab;

// Locations belong to the original file, including when a property is used
// from a different file or read through a constrained parameter.
internal sealed record Word(SourceText File, SyntaxToken Token)
{
    public string Text => Token.Text;
    public SourceIssue Error(string code, string message) => new(this, code, message);
    public object Location
    {
        get
        {
            var (line, column) = File.GetLinePosition(Token.Span.Start);
            return new { file = File.Path, line = line + 1, column = column + 1, length = Token.Span.Length };
        }
    }
}

internal sealed class SourceIssue(Word at, string code, string reason)
    : Exception(at.File.Format(new(code, reason, at.Token.Span)))
{
    internal object Diagnostic => new { location = at.Location, code, message = reason };
}

internal sealed record TypeUse(Word Name, TypeUse? Argument = null);
internal sealed record Parameter(TypeUse Type, Word Name);
internal sealed record FileUnit(string Owner, Word[] Imports, Declaration[] Declarations);
internal abstract record Declaration(Word Name, bool Public);
internal sealed record Property(Word Name, bool Public, TypeUse Type, Expression? Getter, bool Init);
internal sealed record Contract(Word Name, bool Public, bool Nominal, Property[] Members) : Declaration(Name, Public)
{
    internal Word[] Parents { get; init; } = [];
}
internal abstract record ProjectionRule(Word Name, bool Public) : Declaration(Name, Public);
internal sealed record KeySelection(Word Name, bool Public, Word Keys, bool Exclude, Word[] Terms)
    : ProjectionRule(Name, Public);
internal sealed record ShapeSelection(Word Name, bool Public, Word Shape) : ProjectionRule(Name, Public);
internal sealed record ProjectionUse(Word Rule, TypeUse Source, Word[] Fields);
internal sealed record Product(Word Name, bool Public, Word? Variable, Word[] Claims,
    Property[] Members, Expression[] Checks) : Declaration(Name, Public)
{
    internal ProjectionUse[] Projections { get; init; } = [];
}
internal sealed record Extension(Parameter Receiver, Property[] Members) : Declaration(Receiver.Name, false);
internal sealed record Function(Word Name, bool Public, TypeUse Result, Word? Variable, Word? Constraint,
    Parameter[] Parameters, Statement[] Body, Expression Return, bool Constant = false) : Declaration(Name, Public);
internal sealed record Statement(Word Name, Expression Value, bool Write);
internal abstract record Expression(Word At);
internal sealed record Atom(Word Token) : Expression(Token);
internal sealed record Unary(Word Op, Expression Value) : Expression(Op);
internal sealed record Binary(Word Op, Expression Left, Expression Right) : Expression(Op);
internal sealed record Choice(Word Keyword, Expression Test, Expression Yes, Expression No) : Expression(Keyword);
internal sealed record Call(Word Name, TypeUse? Explicit, Expression[] Values) : Expression(Name);
internal sealed record Read(Word Name, Expression Receiver, string? ExtensionScope = null) : Expression(Name);
internal sealed record Update(Word Keyword, Expression Receiver, (Word Field, Expression Value)[] Fields) : Expression(Keyword);
internal sealed record Union(Word Name, bool Public, Word? Variable, Variant[] Cases) : Declaration(Name, Public);
internal sealed record Variant(Word Name, Parameter[] Fields);
internal sealed record QualifiedCall(Word Owner, TypeUse? Argument, Call Call) : Expression(Call.Name);
internal sealed record Switch(Word Keyword, Expression Subject, Arm[] Arms) : Expression(Keyword);
internal sealed record Arm(Word Case, Word[] Bindings, Expression Result);
