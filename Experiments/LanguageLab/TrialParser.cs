// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace LanguageLab;

// The lab consumes the real lexer, including comments, quoted text and
// UTF-16 offsets. Only this parser admits ':' for the proposed declarations.
internal sealed class TrialParser
{
    private readonly Word[] tokens;
    private int index, depth, parts;
    private Word Here => tokens[index];

    internal TrialParser(SourceText source)
    {
        if (source.Text.Length > 65536) throw new InvalidDataException("Trial source exceeds 65536 UTF-16 units.");
        var lex = Lexer.Lex(source.Text);
        foreach (var d in lex.Diagnostics)
            if (!(d.Code == "MS1001" && d.Span.Length == 1 && source.Text[d.Span.Start] == ':'))
                throw new Word(source, new(TokenKind.Bad, "", d.Span, [])).Error(d.Code, d.Message);
        tokens = [.. lex.Tokens.Select(t => new Word(source, t))];
    }

    private Word Take() => Here.Token.Kind != TokenKind.EndOfFile ? tokens[index++] :
        throw Here.Error("LAB100", "Unexpected end of source.");
    private bool Eat(string token)
    {
        if (Here.Text != token) return false;
        Take();
        return true;
    }
    private Word Expect(string token) => Here.Text == token ? Take() :
        throw Here.Error("LAB100", $"Expected '{token}'.");
    private Word Identifier()
    {
        if (Here.Token.Kind != TokenKind.Identifier || Here.Text is "true" or "false" or "this" or
            "record" or "interface" or "shape" or "namespace" or "import" or "public" or "private" or "var" or "const")
            throw Here.Error("LAB101", "Expected a name.");
        if (Here.Text.Length > 64) throw Here.Error("LAB101", "Expected at most 64 characters in a name.");
        return Take();
    }

    private Word Qualified()
    {
        var first = Identifier();
        string name = first.Text;
        while (Eat("."))
        {
            name += "." + Identifier().Text;
            if (name.Length > 96) throw first.Error("LAB101", "Expected a namespace of at most 96 characters.");
        }
        return new(first.File, first.Token with { Text = name,
            Span = TextSpan.FromBounds(first.Token.Span.Start, tokens[index - 1].Token.Span.End) });
    }

    private T[] List<T>(string close, Func<T> read)
    {
        List<T> values = [];
        if (Eat(close)) return [];
        do
        {
            if (values.Count == 32) throw Here.Error("LAB102", "Expected at most 32 items.");
            values.Add(read());
        } while (Eat(","));
        Expect(close);
        return [.. values];
    }

    // In a type argument only, consume one closing angle of a shift token.
    private void CloseType()
    {
        if (Here.Text is ">>" or ">>>")
        {
            var t = Here.Token;
            tokens[index] = new(Here.File, t with { Kind = t.Text.Length == 2 ? TokenKind.Greater : TokenKind.ShiftRight,
                Text = t.Text[1..], Span = new(t.Span.Start + 1, t.Span.Length - 1) });
        }
        else Expect(">");
    }

    private TypeUse Type(int level = 0)
    {
        if (level >= 16) throw Here.Error("LAB102", "A type may nest at most 16 levels.");
        var name = Identifier();
        if (!Eat("<")) return new(name);
        var inner = Type(level + 1);
        CloseType();
        return new(name, inner);
    }

    private Word? Variable()
    {
        if (!Eat("<")) return null;
        var name = Identifier();
        Expect(">");
        return name;
    }

    private Parameter Parameter() => new(Type(), Identifier());

    internal FileUnit Parse()
    {
        Expect("namespace");
        var owner = Qualified();
        Expect(";");
        List<Word> imports = [];
        while (Eat("import"))
        {
            imports.Add(Qualified());
            Expect(";");
        }
        List<Declaration> declarations = [];
        while (Here.Text != "")
        {
            if (declarations.Count == 128) throw Here.Error("LAB102", "Too many trial declarations.");
            if (Eat("extension"))
            {
                Expect("(");
                var receiver = Parameter();
                Expect(")");
                declarations.Add(new Extension(receiver, Properties(null, extension: true)));
                continue;
            }
            bool visible = Eat("public");
            if (!visible) Eat("private");
            // A one-parameter generic function may return a record named projection.
            if (Here.Text == "projection" && tokens[index + 1].Token.Kind == TokenKind.Identifier &&
                tokens[index + 2].Text == "<" && index + 4 < tokens.Length &&
                (tokens[index + 4].Text == "," || tokens[index + 4].Text == ">" && tokens[index + 5].Text == "="))
            {
                declarations.Add(Rule(visible));
                continue;
            }
            if (Here.Text is "interface" or "shape")
            {
                var keyword = Take();
                var name = Identifier();
                if (keyword.Text == "shape" && Eat("="))
                {
                    List<Word> parents = [];
                    do
                    {
                        if (parents.Count >= 32) throw Here.Error("LAB102", "Expected at most 32 shapes.");
                        parents.Add(Identifier());
                    } while (Eat("&"));
                    Expect(";");
                    declarations.Add(new Contract(name, visible, false, []) { Parents = [.. parents] });
                    continue;
                }
                Word[] bases = keyword.Text == "interface" && Eat(":") ? [Identifier()] : [];
                declarations.Add(new Contract(name, visible, keyword.Text == "interface",
                    Properties(null, contract: true, allowEmpty: bases.Length != 0)) { Parents = bases });
                continue;
            }
            if (Here.Text == "union" && tokens[index + 1].Token.Kind == TokenKind.Identifier &&
                tokens[index + 2].Text is "{" or "<")
            {
                Take();
                var name = Identifier();
                var variable = Variable();
                Expect("{");
                List<Variant> variants = [];
                while (!Eat("}"))
                {
                    if (variants.Count >= 32) throw Here.Error("LAB102", "Expected at most 32 cases.");
                    var label = Identifier();
                    Expect("(");
                    variants.Add(new(label, List(")", Parameter)));
                    Expect(";");
                }
                if (variants.Count == 0) throw name.Error("LAB250", "A union needs at least one case.");
                declarations.Add(new Union(name, visible, variable, [.. variants]));
                continue;
            }
            if (Eat("record"))
            {
                var name = Identifier();
                var variable = Variable();
                if (variable == null && Eat("="))
                {
                    List<ProjectionUse> projections = [];
                    do
                    {
                        if (projections.Count >= 31) throw Here.Error("LAB102", "Expected at most 31 record sources.");
                        var rule = Identifier();
                        Expect("<");
                        var source = Type();
                        Word[] fields = [];
                        if (Eat(","))
                        {
                            fields = List(">", Identifier);
                            if (fields.Length == 0) throw source.Name.Error("LAB260", "Supply at least one property.");
                        }
                        else CloseType();
                        projections.Add(new(rule, source, fields));
                    } while (Eat("&"));
                    Expect(";");
                    declarations.Add(new Product(name, visible, null, [], [], []) { Projections = [.. projections] });
                    continue;
                }
                var claims = new List<Word>();
                if (Eat(":")) do
                {
                    if (claims.Count >= 32) throw Here.Error("LAB102", "Too many contract claims.");
                    claims.Add(Identifier());
                } while (Eat(","));
                List<Expression> checks = [];
                declarations.Add(new Product(name, visible, variable, [.. claims], Properties(checks), [.. checks]));
                continue;
            }
            if (Eat("const"))
            {
                var result = Type();
                var name = Identifier();
                Expect("=");
                var initializer = Value();
                Expect(";");
                // Reuse body checking with an empty environment and no type parameters.
                declarations.Add(new Function(name, visible, result, null, null, [], [], initializer, Constant: true));
                continue;
            }
            declarations.Add(ParseFunction(visible));
        }
        return new(owner.Text, [.. imports], [.. declarations]);
    }

    // A rule is a finite selection over one source, never an executable body.
    private ProjectionRule Rule(bool visible)
    {
        Expect("projection");
        var name = Identifier();
        Expect("<");
        var source = Identifier();
        if (Eat(">"))
        {
            Expect("=");
            Expect(source.Text);
            Expect(".");
            Expect("Select");
            Expect("<");
            var shape = Identifier();
            Expect(">");
            Expect("(");
            Expect(")");
            Expect(";");
            return new ShapeSelection(name, visible, shape);
        }
        Expect(",");
        var keys = Identifier();
        if (keys.Text == source.Text) throw keys.Error("LAB201", "Use distinct source and key parameters.");
        Expect(">");
        Expect("=");
        Expect(source.Text);
        Expect("{");
        bool exclude = Eat("*");
        if (exclude) Expect("-");
        var terms = List("}", Identifier);
        Expect(";");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var term in terms)
            if (!seen.Add(term.Text)) throw term.Error("LAB265", $"Repeated selector '{term.Text}'.");
        if (!seen.Contains(keys.Text))
            throw keys.Error("LAB266", $"Include the key parameter '{keys.Text}' in the selection.");
        return new KeySelection(name, visible, keys, exclude, terms);
    }

    private Property[] Properties(List<Expression>? checks, bool contract = false, bool extension = false,
        bool allowEmpty = false)
    {
        List<Property> members = [];
        Expect("{");
        while (!Eat("}"))
        {
            if (checks != null && Eat("requires"))
            {
                if (checks.Count >= 32) throw Here.Error("LAB102", "Too many requirements.");
                checks.Add(Value());
                Expect(";");
                continue;
            }
            bool visible = Eat("public");
            if (!visible && !contract) Eat("private");
            var type = Type();
            var name = Identifier();
            Expect("{");
            Expect("get");
            Expression? getter = null;
            if (contract) Expect(";");
            else if (!extension && Eat(";"))
            {
                Expect("init");
                Expect(";");
            }
            else
            {
                Expect("{");
                if (Here.Text == "Console") throw Here.Error("LAB220", "A getter cannot perform a console write.");
                Expect("return");
                getter = Value();
                Expect(";");
                Expect("}");
            }
            Expect("}");
            members.Add(new(name, visible || contract, type, getter, !contract && getter == null));
            if (members.Count > 64) throw name.Error("LAB102", "Too many properties.");
        }
        if (!allowEmpty && members.Count == 0) throw tokens[index - 1].Error("LAB102", "Expected at least one property.");
        return [.. members];
    }

    private Function ParseFunction(bool visible)
    {
        var result = Type();
        var name = Identifier();
        var variable = Variable();
        Expect("(");
        var parameters = List(")", Parameter);
        Word? constraint = null;
        if (Eat("where"))
        {
            var bound = Identifier();
            if (bound.Text != variable?.Text) throw bound.Error("LAB103", "Specify the declared type parameter.");
            Expect(":");
            constraint = Identifier();
        }
        var body = new List<Statement>();
        Expect("{");
        while (Here.Text is "var" or "Console")
        {
            if (body.Count >= 128) throw Here.Error("LAB102", "Too many statements.");
            var keyword = Take();
            if (keyword.Text == "var")
            {
                var local = Identifier();
                Expect("=");
                body.Add(new(local, Value(), false));
            }
            else
            {
                Expect(".");
                Expect("WriteLine");
                Expect("(");
                body.Add(new(keyword, Value(), true));
                Expect(")");
            }
            Expect(";");
        }
        Expect("return");
        var output = Value();
        Expect(";");
        Expect("}");
        return new(name, visible, result, variable, constraint, parameters, [.. body], output);
    }

    // Same operator precedence as the current Give expression grammar.
    private static int Priority(string token) => token switch
    {
        "*" or "/" or "%" => 10, "+" or "-" => 9, "<<" or ">>" or ">>>" => 8,
        "&" => 7, "^" => 6, "|" => 5, "<" or ">" or "<=" or ">=" => 4,
        "==" or "!=" => 3, "&&" => 2, "||" => 1, _ => 0
    };

    private bool ExplicitCall()
    {
        if (Here.Text != "<") return false;
        int pos = index, nest = 0;
        while (tokens[pos].Text == "<")
        {
            if (++nest > 16 || tokens[++pos].Token.Kind != TokenKind.Identifier) return false;
            pos++;
        }
        while (tokens[pos].Text is ">" or ">>" or ">>>") nest -= tokens[pos++].Text.Length;
        return nest == 0 && tokens[pos].Text is "(" or ".";
    }

    private Expression Value()
    {
        parts = 0;
        return ParseExpression();
    }

    private Expression ParseExpression(int minimum = 1)
    {
        if (++depth > 48 || ++parts > 128) throw Here.Error("LAB102", "Trial expression exceeds its nesting or size limit.");
        var token = Take();
        Expression left;
        if (token.Text == "if")
        {
            Expect("(");
            var test = ParseExpression();
            Expect(")");
            Expect("{");
            var yes = ParseExpression();
            Expect("}");
            Expect("else");
            Expect("{");
            var no = ParseExpression();
            Expect("}");
            left = new Choice(token, test, yes, no);
        }
        else if (token.Text == "(")
        {
            left = ParseExpression();
            Expect(")");
        }
        else if (token.Text is "-" or "!") left = new Unary(token, ParseExpression(11));
        else if (token.Token.Kind is TokenKind.Number or TokenKind.QuotedText || token.Text is "true" or "false" or "this")
            left = new Atom(token);
        else if (token.Token.Kind == TokenKind.Identifier)
        {
            TypeUse? argument = null;
            if (ExplicitCall())
            {
                Expect("<");
                argument = Type();
                CloseType();
            }
            if (argument != null && Eat("."))
            {
                var label = Identifier();
                Expect("(");
                left = new QualifiedCall(token, argument, new(label, null, List(")", () => ParseExpression())));
            }
            else left = Eat("(") ? new Call(token, argument, List(")", () => ParseExpression())) : new Atom(token);
        }
        else throw token.Error("LAB100", "Expected an expression.");

        while (true)
        {
            if (Eat("."))
            {
                if (++parts > 128) throw Here.Error("LAB102", "Too many selectors.");
                var name = Identifier();
                if (Eat("("))
                {
                    var path = new Stack<string>();
                    while (left is Read { ExtensionScope: null } part)
                    {
                        path.Push(part.Name.Text);
                        left = part.Receiver;
                    }
                    if (left is not Atom first || first.Token.Token.Kind != TokenKind.Identifier)
                        throw name.Error("LAB100", "The trial uses Namespace.Property(receiver) to select an extension.");
                    if (first.Token.Text == "Console")
                        throw first.Token.Error("LAB220", "A console write is a statement in main, not a value.");
                    path.Push(first.Token.Text);
                    var args = List(")", () => ParseExpression());
                    if (path.Count == 1) left = new QualifiedCall(first.Token, null, new(name, null, args));
                    else if (args.Length == 1) left = new Read(name, args[0], string.Join('.', path));
                    else throw name.Error("LAB234", "Select an extension with a single receiver.");
                }
                else left = new Read(name, left);
            }
            else if (Here.Text == "switch" && minimum == 1)
            {
                if (++parts > 128) throw Here.Error("LAB102", "Too many switches.");
                var keyword = Take();
                Expect("{");
                var arms = new List<Arm>();
                while (!Eat("}"))
                {
                    if (arms.Count >= 32) throw Here.Error("LAB102", "Expected at most 32 switch arms.");
                    var name = Identifier();
                    Expect("(");
                    var bindings = List(")", Identifier);
                    var equal = Expect("=");
                    if (Here.Token.Span.Start != equal.Token.Span.End)
                        throw Here.Error("LAB100", "Expected '=>'.");
                    Expect(">");
                    arms.Add(new(name, bindings, ParseExpression()));
                    if (!Eat(",")) { Expect("}"); break; }
                }
                left = new Switch(keyword, left, [.. arms]);
            }
            else if (Here.Text == "with")
            {
                var keyword = Take();
                Expect("{");
                var changes = List("}", () =>
                {
                    var field = Identifier();
                    Expect("=");
                    return (field, ParseExpression());
                });
                if (changes.Length == 0) throw keyword.Error("LAB100", "Expected an updated property.");
                left = new Update(keyword, left, changes);
            }
            else if (Priority(Here.Text) >= minimum)
            {
                var op = Take();
                left = new Binary(op, left, ParseExpression(Priority(op.Text) + 1));
            }
            else break;
        }
        depth--;
        return left;
    }
}
