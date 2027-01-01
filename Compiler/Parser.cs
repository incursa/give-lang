// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

/// <summary>Parses an EOF-terminated token tape. Lexical diagnostics stay on the input.</summary>
public static partial class Parser
{
    public static ParseResult Parse(LexResult input) => Parse(input, allowTypesOnly: false);

    internal static ParseResult Parse(LexResult input, bool allowTypesOnly, bool give = false) =>
        new Reader(Tape(input), give).ParseFile(allowTypesOnly);

    // The caller resolves explicit imports. These names only disambiguate
    // syntax in this token tape and do not introduce declarations.
    internal static ParseResult ParseGive(LexResult input, bool allowTypesOnly,
        ImmutableHashSet<string> recordNames, ImmutableHashSet<string> helperNames)
    {
        ArgumentNullException.ThrowIfNull(recordNames);
        ArgumentNullException.ThrowIfNull(helperNames);
        return new Reader(Tape(input), true, recordNames, helperNames).ParseFile(allowTypesOnly);
    }

    private static ImmutableArray<SyntaxToken> Tape(LexResult input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Tokens.IsDefaultOrEmpty || input.Tokens[^1].Kind != EndOfFile)
            throw new ArgumentException("Expected a final EOF token.", nameof(input));
        return input.Tokens;
    }

    private sealed partial class Reader(ImmutableArray<SyntaxToken> tokens, bool give,
        ImmutableHashSet<string>? importedRecords = null, ImmutableHashSet<string>? importedHelpers = null)
    {
        private readonly ImmutableArray<SyntaxToken>.Builder missing = ImmutableArray.CreateBuilder<SyntaxToken>();
        private readonly ImmutableArray<Diagnostic>.Builder diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        private int index;
        private int end;
        private int lastError = -1;
        private int lastLineBreak = -1;
        private bool usesTrailingComma;
        private bool typed;
        private SyntaxToken Current => tokens[index];
        private TokenKind Kind => Current.Kind;
        private TextSpan SpanFrom(int start) => TextSpan.FromBounds(start, end);

        private void SkipBad()
        {
            while (Kind == Bad) index++;
        }

        private SyntaxToken Take()
        {
            // Remember the token owning the break. Nested lists can then test
            // their own bounds without rescanning trivia or the token tape.
            if (give && HasLineBreakBefore(Current)) lastLineBreak = index;
            var token = tokens[index++];
            end = token.Span.End;
            SkipBad();
            return token;
        }

        private void Report(string code, string message, TextSpan span)
        {
            // A single missing construct can require several insertions at the same token.
            if (lastError == index) return;
            diagnostics.Add(new(code, message, span));
            lastError = index;
        }

        private SyntaxToken Insert(TokenKind kind, string expected, string code = "MS2001")
        {
            // A missing delimiter before a line break belongs to the unfinished
            // line. Leave the next declaration's comments and indentation outside
            // the recovered node. EOF still owns the final insertion position.
            end = Kind != EndOfFile && HasLineBreakBefore(Current) ? Current.FullSpan.Start : Current.Span.Start;
            var token = new SyntaxToken(kind, "", new(end, 0), [], IsMissing: true);
            missing.Add(token);
            Report(code, $"Expected {expected}.", token.Span);
            return token;
        }

        private static bool HasLineBreakBefore(SyntaxToken token)
        {
            if (token.LeadingTrivia.IsDefaultOrEmpty) return false;
            foreach (var trivia in token.LeadingTrivia)
                if (trivia.Kind == TriviaKind.LineBreak || (trivia.Kind == TriviaKind.BlockComment &&
                    trivia.Text.AsSpan().IndexOfAny('\r', '\n') >= 0)) return true;
            return false;
        }

        // Look ahead across lexical errors without altering the tape or consuming trivia.
        private TokenKind Peek(int distance) => distance == 0 ? Kind : PeekToken(distance).Kind;

        private SyntaxToken PeekToken(int distance) => tokens[PeekIndex(distance)];

        private int PeekIndex(int distance)
        {
            int next = index;
            while (distance-- > 0 && tokens[next].Kind != EndOfFile)
            {
                do { next++; } while (tokens[next].Kind == Bad);
            }
            return next;
        }

        // Two names and '(' typically mark a typed header. A named serial
        // block has a single name followed by '{'.
        private bool AtAccess => IsAccess(0);
        private bool IsAccess(int offset) => give && PeekToken(offset).Text is "public" or "internal" or "private";

        private bool AtTypedHeader(int offset = 0)
        {
            if (Peek(offset) != Identifier) return false;
            int next = TypeEnd(offset);
            return Peek(next) == Identifier && Peek(next + 1) == OpenParen;
        }

        private bool AtConstant(int offset = 0) =>
            PeekToken(offset).Text == "const" && Peek(offset + 1) == Identifier && Peek(TypeEnd(offset + 1)) == Identifier;

        private bool AtDeclaration(int offset = 0) => Peek(offset) switch
        {
            Fn => true,
            Identifier => AtTypedHeader(offset) || AtConstant(offset) || AtGenericHeader(offset),
            Serial => Peek(offset + 1) == Fn || AtTypedHeader(offset + 1),
            _ => false
        };

        // At file scope a type and name are enough to retain an unfinished
        // declaration in the outline. Never consume the next intact header.
        private bool AtPartialHeader()
        {
            int offset = Kind == Serial ? 1 : 0;
            int name = offset + (AtArrayType(offset) ? 3 : 1);
            return Peek(offset) == Identifier && Peek(name) == Identifier &&
                (Peek(name + 1) is EndOfFile or OpenBrace || AtDeclaration(name + 1));
        }

        private bool AtAggregateHeader(int offset = 0) =>
            Peek(offset) == Identifier && (PeekToken(offset).Text is "record" or "shape" or "interface" ||
                give && PeekToken(offset).Text == "union") &&
            Peek(offset + 1) == Identifier &&
            (Peek(offset + 2) == OpenBrace || PeekToken(offset + 2).Text is "implements" or "extends");

        // A damaged block can leave a namespace access modifier on the
        // recovery tape. Let file-level recovery keep the declaration.
        private bool AtOuterHeader(int offset = 0)
        {
            if (IsAccess(offset))
            {
                offset++;
                if (AtDeclaration(offset)) return true;
            }
            if (AtAggregateHeader(offset)) return true;
            return PeekToken(offset).Text switch
            {
                "static" => PeekToken(offset + 1).Text == "class" && Peek(offset + 2) == Identifier &&
                    Peek(offset + 3) == OpenBrace,
                "record" => Peek(offset + 1) == Identifier && AngleEnd(offset + 2) is int next && Peek(next) == OpenBrace,
                _ => false
            };
        }

        // In an unfinished argument, do not reinterpret a new declaration as
        // comparisons, an empty index or a field name. Keep contextual names
        // such as 'const' available in ordinary expressions like 'const is T'.
        private bool AtNextStatement(int offset = 0)
        {
            if (Peek(offset) != Identifier || !HasLineBreakBefore(PeekToken(offset))) return false;
            int name = TypeEnd(offset);
            return AtOuterHeader(offset) || Peek(offset + 1) == Equal ||
                Peek(name) == Identifier && (Peek(name + 1) is OpenParen or Equal || TypeSlot(name + 1)) ||
                AtConstant(offset) && Peek(TypeEnd(offset + 1) + 1) == Equal ||
                AtIndexWrite(offset);
        }

        // A read can continue an argument list. Only a matching ']' followed
        // by assignment distinguishes an indexed write from that continuation.
        private bool AtIndexWrite(int offset)
        {
            if (Peek(offset + 1) != OpenBracket) return false;
            int start = PeekIndex(offset + 1), depth = 1;
            for (int i = start + 1; i < tokens.Length; i++)
            {
                switch (tokens[i].Kind)
                {
                    case EndOfFile or Semicolon: return false;
                    case OpenBracket: depth++; break;
                    case CloseBracket:
                        if (--depth == 0) return tokens[i + 1].Kind == Equal;
                        break;
                }
            }
            return false;
        }

        // Don't take the start of a later declaration or binding as a missing name.
        private bool AtNameBoundary()
        {
            if (Kind != Identifier) return false;
            if ((inBranchCondition || give && argumentDepth != 0) && AtStatementLine()) return true;
            if (Peek(1) != Identifier) return false;
            if (Peek(2) == OpenParen || AtAggregateHeader()) return true;
            if (!AtVar()) return false;
            return Peek(2) == Equal || (HasLineBreakBefore(Current) &&
                (Peek(2) is EndOfFile or Semicolon || AtDeclaration(2)));
        }

        private SyntaxToken Expect(TokenKind kind, string expected)
        {
            if (Kind != kind || (kind == Identifier && AtNameBoundary())) return Insert(kind, expected);
            return Take();
        }

        public ParseResult ParseFile(bool allowTypesOnly)
        {
            SkipBad();
            var types = ImmutableArray.CreateBuilder<TypeDeclarationSyntax>();
            var functions = ImmutableArray.CreateBuilder<FunctionSyntax>();
            var theorems = ImmutableArray.CreateBuilder<TheoremSyntax>();
            while (Kind != EndOfFile)
            {
                if (AtType())
                {
                    types.Add(ParseTypeDeclaration());
                }
                else if (AtTheorem()) theorems.Add(ParseTheorem());
                else if (AtConstant()) functions.Add(ParseConstant());
                else if (AtDeclaration() || AtPartialHeader()) functions.Add(ParseFunction(generic: AtGenericHeader(0)));
                else
                {
                    Report("MS2002", "Expected a type or function declaration.", Current.Span);
                    do { Take(); } while (Kind != EndOfFile && !AtDeclaration() && !AtType() &&
                        !(HasLineBreakBefore(Current) && AtPartialHeader()));
                }
            }
            if (functions.Count == 0 && theorems.Count == 0 && diagnostics.Count == 0 &&
                !(allowTypesOnly && types.Count > 0) && !types.Any(t => !t.Methods.IsEmpty || !t.Members.IsEmpty))
                Insert(Fn, "a function declaration", "MS2002");

            var root = new CompilationUnitSyntax(functions.DrainToImmutable(), new(0, Current.Span.Start))
            {
                Types = types.DrainToImmutable(), Theorems = theorems.DrainToImmutable(),
                UsesTrailingComma = usesTrailingComma
            };
            if (root.UsesGenericRecords || root.UsesArrays)
                root = root with { RecordSourceNames = tokens.Where(t => t.Kind == Identifier)
                    .Select(t => t.Text).ToImmutableHashSet(StringComparer.Ordinal) };
            return new(root, missing.DrainToImmutable(), diagnostics.DrainToImmutable());
        }

        // Preserve existing typed functions returning a nominal named record, shape or interface.
        private bool AtType() => Kind == Identifier && !AtArrayType() &&
            (Current.Text == "type" || give && Current.Text == "union" && AtAggregateHeader() ||
             Current.Text == "static" && PeekToken(1).Text == "class" && Peek(2) != OpenParen ||
             (Current.Text is "record" or "shape" or "interface" && !AtTypedHeader()));

        private TypeDeclarationSyntax ParseTypeDeclaration()
        {
            var keyword = Take();
            int start = keyword.Span.Start;
            if (keyword.Text == "static")
            {
                Take(); // class
                var owner = Expect(Identifier, "a static class name");
                Expect(OpenBrace, "'{' after the class name");
                var methods = ImmutableArray.CreateBuilder<FunctionSyntax>();
                while (AtTypedHeader() || AtAccess && AtTypedHeader(1))
                {
                    var access = AtTypedHeader() ? null : Take();
                    var member = ParseFunction();
                    methods.Add(member with
                    {
                        AccessKeyword = access, DeclaringType = owner.Text,
                        Span = SpanFrom(access?.Span.Start ?? member.Span.Start)
                    });
                }
                if (methods.Count == 0) Report("MS2009", "Expected a typed function in the static class.", Current.Span);
                Expect(CloseBrace, "'}' after the static functions");
                return new(owner, null, SpanFrom(start)) { Kind = DeclarationKind.Static, Members = methods.ToImmutable() };
            }
            if (keyword.Text == "union") return ParseUnion(keyword);
            if (keyword.Text != "type") return ParseAggregate(keyword);
            var name = Expect(Identifier, "a type name");
            Expect(OpenParen, "'('");
            var underlying = Expect(Identifier, "an underlying type");
            Expect(CloseParen, "')'");
            Expect(Semicolon, "';'");
            return new(name, underlying, SpanFrom(start));
        }

        private TypeDeclarationSyntax ParseAggregate(SyntaxToken keyword)
        {
            var kind = keyword.Text switch
            {
                "record" => DeclarationKind.Record,
                "shape" => DeclarationKind.Shape,
                _ => DeclarationKind.Interface
            };
            // In "record shape implements implements {", the second and fourth
            // words are names. Prefer this complete header to a recovery split.
            bool hasInterfaceList = Kind == Identifier && PeekToken(1).Text is "implements" or "extends" &&
                Peek(2) == Identifier && Peek(3) is Comma or OpenBrace;
            var name = hasInterfaceList ? Take() : Expect(Identifier, "a type name");
            SyntaxToken? parameter = null;
            if (give && kind == DeclarationKind.Record && Kind == Less)
                parameter = ParseTypeSlot();
            SyntaxToken? baseType = null;
            if (Kind == Identifier && Current.Text == "extends")
            {
                Take();
                baseType = Expect(Identifier, "a base contract name");
            }
            ImmutableArray<SyntaxToken> interfaces = [];
            if (Kind == Identifier && Current.Text == "implements")
            {
                Take();
                interfaces = ParseList("an interface name", Take);
                if (interfaces.IsEmpty) Insert(Identifier, "an interface name");
            }
            Expect(OpenBrace, "'{' before fields");
            var fields = ImmutableArray.CreateBuilder<FieldSyntax>();
            var requirements = ImmutableArray.CreateBuilder<SyntaxToken>();
            SyntaxToken? equality = null, ordinal = null;
            var operations = ImmutableArray.CreateBuilder<SyntaxToken>();
            var members = ImmutableArray.CreateBuilder<FunctionSyntax>();
            var methods = ImmutableArray.CreateBuilder<OperationSyntax>();
            var overrides = ImmutableArray.CreateBuilder<OverrideSyntax>();
            while (Kind is not (CloseBrace or EndOfFile) && !AtDeclaration())
            {
                if (Kind != Identifier)
                {
                    Report("MS2009", "Expected a field type and name.", Current.Span);
                    Take();
                    continue;
                }
                if (AtAggregateHeader()) break;
                // Parentheses distinguish these from ordinary field types.
                if (give && kind == DeclarationKind.Record && Current.Text is "equality" or "ordinal" && Peek(1) == OpenParen)
                {
                    var marker = Take();
                    Take();
                    var fieldName = Expect(Identifier, "a field name");
                    Expect(CloseParen, "')' after the field name");
                    Expect(Semicolon, $"';' after {marker.Text}");
                    bool code = marker.Text == "ordinal";
                    if ((code ? ordinal : equality) != null || parameter != null)
                        Report(code ? "GV2132" : "GV2131", $"Declare {marker.Text} once on a concrete record.", marker.Span);
                    if (code) ordinal = fieldName;
                    else equality = fieldName;
                    continue;
                }
                // Keep "operator" contextual. A field or a named operation
                // with that spelling retains its original interpretation.
                int modifier = AtAccess ? 1 : 0;
                if (give && PeekToken(modifier).Text == "static" && Peek(modifier + 1) == Identifier &&
                    PeekToken(modifier + 2).Text == "operator")
                {
                    var operatorAccess = AtAccess ? Take() : null;
                    var startStatic = Take();
                    if (kind != DeclarationKind.Record || operatorAccess?.Text != "public")
                        Report("GV2050", "Declare a public static operator in a record.", (operatorAccess ?? startStatic).Span);
                    var method = ParseFunction(arithmetic: true);
                    members.Add(method with
                    {
                        AccessKeyword = operatorAccess, DeclaringType = name.Text,
                        Span = SpanFrom(operatorAccess?.Span.Start ?? startStatic.Span.Start)
                    });
                    continue;
                }
                // Preserve e.g. "internal value;" where internal is the type name.
                SyntaxToken? access = null;
                bool privateField = give && kind == DeclarationKind.Record && parameter != null &&
                    Current.Text == "private" && Peek(1) == Identifier &&
                    (AtArrayType(1) || (Peek(TypeEnd(1)) == Identifier && Peek(TypeEnd(1) + 1) == Semicolon));
                if (privateField) access = Take();
                else if (AtAccess && Peek(1) == Identifier && Peek(2) == Identifier)
                {
                    access = Take();
                    if (kind != DeclarationKind.Record ||
                        !(Current.Text == "operation" && AtTypedHeader(1) ||
                          Current.Text == "mut" && PeekToken(1).Text == "operation" && AtTypedHeader(2)))
                        Report("GV4013", "Use a visibility modifier on a record operation. Fields share their record's visibility.", access.Span);
                }
                SyntaxToken? mutReceiver = null;
                if (give && kind == DeclarationKind.Record && Current.Text == "mut" &&
                    PeekToken(1).Text == "operation" && AtTypedHeader(2))
                    mutReceiver = Take();
                var type = give && kind == DeclarationKind.Record ? TakeType() : TakeSimpleType();
                if (type.Text == "operation" && kind == DeclarationKind.Record && AtTypedHeader())
                {
                    var method = ParseFunction(receiverMut: mutReceiver);
                    var self = new SyntaxToken(Identifier, "self", type.Span, []);
                    members.Add(method with
                    {
                        Parameters = [self, .. method.Parameters],
                        ParameterTypes = [name, .. method.ParameterTypes],
                        MutParameter = mutReceiver != null ? 0 : method.MutParameter is int marked ? marked + 1 : null,
                        AccessKeyword = access, DeclaringType = name.Text,
                        Span = SpanFrom(access?.Span.Start ?? mutReceiver?.Span.Start ?? type.Span.Start)
                    });
                    continue;
                }
                if (type.Text == "operation" && kind is DeclarationKind.Shape or DeclarationKind.Interface)
                {
                    if (AtTypedHeader())
                    {
                        methods.Add(ParseOperation(name, type));
                        continue;
                    }
                    operations.Add(Expect(Identifier, "a function name"));
                    Expect(Semicolon, "';' after an operation");
                    continue;
                }
                if (type.Text == "override" && kind == DeclarationKind.Record && Peek(1) == Equal)
                {
                    var operation = Expect(Identifier, "an operation");
                    Take();
                    var implementation = Expect(Identifier, "an implementation");
                    Expect(Semicolon, "';' after an override");
                    overrides.Add(new(operation, implementation, SpanFrom(type.Span.Start)));
                    continue;
                }
                if (type.Text == "requires")
                {
                    requirements.Add(Expect(Identifier, "a validator name"));
                    Expect(Semicolon, "';' after a validator");
                    continue;
                }
                var field = Expect(Identifier, "a field name");
                Expect(Semicolon, "';' after the field");
                fields.Add(new(type, field, SpanFrom(access?.Span.Start ?? type.Span.Start)) { IsPrivate = privateField });
            }
            Expect(CloseBrace, "'}' after fields");
            if (ordinal != null && ordinal.Text != equality?.Text)
                Report("GV2132", "Declare equality and ordinal on the same field.", ordinal.Span);
            return new(name, null, SpanFrom(keyword.Span.Start))
            {
                Kind = kind, TypeParameter = parameter, Interfaces = interfaces, Fields = fields.DrainToImmutable(),
                EqualityField = equality, OrdinalField = ordinal,
                Members = members.DrainToImmutable(), Methods = methods.DrainToImmutable(),
                Overrides = overrides.DrainToImmutable(),
                BaseType = baseType, Operations = operations.DrainToImmutable(), Requirements = requirements.DrainToImmutable()
            };
        }

        private OperationSyntax ParseOperation(SyntaxToken owner, SyntaxToken keyword)
        {
            var result = TakeSimpleType();
            var name = Take();
            Take(); // Opening parenthesis, checked by AtTypedHeader.
            var types = ImmutableArray.CreateBuilder<SyntaxToken>();
            types.Add(owner);
            var parameters = ParseList("an operation parameter", () =>
            {
                types.Add(TakeSimpleType());
                return Expect(Identifier, "a parameter name");
            });
            Expect(CloseParen, "')' after operation parameters");
            bool previous = typed;
            typed = true;
            var requires = ParseClause("requires");
            var ensures = ParseClause("ensures");
            typed = previous;
            SyntaxToken? fallback = null;
            if (Kind == Identifier && Current.Text == "default")
            {
                Take();
                fallback = Expect(Identifier, "a default implementation");
            }
            Expect(Semicolon, "';' after operation");
            var span = SpanFrom(keyword.Span.Start);
            var self = new SyntaxToken(Identifier, "self", keyword.Span, []);
            return new(new(name, [self, .. parameters], [], [], span)
            {
                ParameterTypes = types.DrainToImmutable(), ReturnType = result,
                Requires = requires, Ensures = ensures
            }, fallback, span);
        }

        private ConditionSyntax? ParseClause(string word)
        {
            if (Kind != Identifier || Current.Text != word || Peek(1) != OpenParen) return null;
            Take();
            Take();
            var condition = ParseCondition();
            Expect(CloseParen, "')' after the contract");
            return condition;
        }

        // A named constant is a closed value definition. Represent it with
        // the existing zero-parameter signature and retain the declaration kind.
        private FunctionSyntax ParseConstant()
        {
            typed = true;
            var keyword = Take();
            var type = TakeType();
            var name = Take();
            Expect(Equal, "'=' after the constant name");
            var value = ParseExpression();
            Expect(Semicolon, "';' after the constant value");
            return new(name, [], [], [], SpanFrom(keyword.Span.Start))
                { ConstantKeyword = keyword, ReturnType = type, ReturnExpression = value };
        }

        private SyntaxToken ParseArithmeticToken()
        {
            if (Kind == Identifier && Current.Text is "checked" or "unchecked" or "wrapping")
            {
                var mode = Take();
                if (mode.Text != "checked")
                    Report("GV2050", "An operator must implement checked arithmetic.", mode.Span);
            }
            if (Kind is Plus or Slash) return Take();
            const string message = "This arithmetic trial supports operator + and operator /.";
            if (Kind is OpenParen or OpenBrace or CloseBrace or EndOfFile)
                return Insert(Plus, message, "GV2050");
            Report("GV2050", message, Current.Span);
            return Take();
        }

        private FunctionSyntax ParseFunction(bool arithmetic = false, bool generic = false,
            SyntaxToken? receiverMut = null)
        {
            int start = Current.Span.Start;
            int? markedParameter = receiverMut == null ? null : 0;
            SyntaxToken? marker = receiverMut;
            var serial = Kind == Serial ? Take() : null;
            var head = TakeType();
            typed = head.Kind == Identifier;
            var name = Expect(Identifier, "a function name");
            var variable = generic ? ParseTypeSlot() : null;
            var op = arithmetic ? ParseArithmeticToken() : null;
            if (op != null)
                name = op with { Kind = Identifier, Text = op.Kind == Plus ? "op_Addition" : "op_Division" };
            Expect(OpenParen, "'('");
            var parameterTypes = typed ? ImmutableArray.CreateBuilder<SyntaxToken>() : null;
            var parameters = typed ? ParseList("a parameter type", ParseTypedParameter, allowTrailingComma: !arithmetic)
                : ParseList("a parameter name", Take);
            Expect(CloseParen, "')'");
            if (give)
            {
                castNames = ImmutableHashSet<string>.Empty;
                foreach (var parameter in parameters) ValueName(parameter);
            }
            var requires = typed ? ParseClause("requires") : null;
            var ensures = typed ? ParseClause("ensures") : null;
            if (give && typed)
            {
                var block = ParseGiveBlock().Run();
                var function = new FunctionSyntax(name, parameters, [], [], SpanFrom(start))
                {
                    ReturnType = head, ParameterTypes = parameterTypes!.DrainToImmutable(), OperatorToken = op, TypeParameter = variable,
                    SerialKeyword = serial, Requires = requires, Ensures = ensures,
                    MutParameter = markedParameter, MutKeyword = marker
                };
                return marker == null ? GiveFunction(function, block) : function with { Body = [block] };
            }
            Expect(OpenBrace, "'{'");
            var body = ParseStatements(nested: false).Run();

            if (AtConditionalReturn())
            {
                var choice = ParseConditionalReturn().Run();
                Expect(CloseBrace, "'}' after terminal if");
                return new(name, parameters, body, [], SpanFrom(start))
                {
                    SerialKeyword = serial, Requires = requires, Ensures = ensures,
                    ReturnType = head,
                    ParameterTypes = parameterTypes!.DrainToImmutable(),
                    ConditionalReturn = choice
                };
            }

            var keyword = Expect(Return, "'return' at the end of the function");
            ImmutableArray<PortSyntax> ports = [];
            ReferenceSyntax? scalar = null;
            ExpressionSyntax? result = null;
            if (typed) (scalar, result) = ParseReturnValue(inArm: false);
            else if (keyword.IsMissing)
            {
                // Keep the existing closing brace for the function itself.
                Insert(OpenBrace, "'{'");
                Insert(CloseBrace, "'}'");
            }
            else
            {
                Expect(OpenBrace, "'{'");
                ports = ParseList("an output name", ParsePort);
                Expect(CloseBrace, "'}'");
            }
            Expect(Semicolon, "';'");
            Expect(CloseBrace, "'}'");
            return new(name, parameters, body, ports, SpanFrom(start))
            {
                SerialKeyword = serial, Requires = requires, Ensures = ensures,
                ReturnType = typed ? head : null,
                ParameterTypes = parameterTypes?.DrainToImmutable() ?? [],
                ScalarReturn = scalar,
                ReturnExpression = result
            };

            SyntaxToken ParseTypedParameter()
            {
                if (give && Current.Text == "mut" && Peek(1) == Identifier &&
                    Peek(TypeEnd(1)) == Identifier)
                {
                    var keyword = Take();
                    if (marker != null) Report("GV2100", "A function has one writable parameter.", keyword.Span);
                    else
                    {
                        marker = keyword;
                        markedParameter = parameterTypes!.Count;
                    }
                }
                parameterTypes!.Add(TakeParameterType());
                return Expect(Identifier, "a parameter name after its type");
            }
        }

        // Only typed call arguments can start with a non-identifier. Consume an item, a
        // separator or a run of junk on every iteration. Leave outer delimiters alone.
        private ImmutableArray<T> ParseList<T>(string item, Func<T> parseItem,
            bool allowTrailingComma = false, bool lambdaParameters = false) =>
            ParseItems(item, parseItem, null, allowTrailingComma, lambdaParameters).Run();

        private async Traversal<ImmutableArray<T>> ParseItems<T>(string item, Func<T>? parseItem,
            Func<Traversal<T>>? argument, bool allowTrailingComma, bool lambdaParameters = false)
        {
            bool expressions = argument != null;
            int first = index, errors = diagnostics.Count;
            // A missing ')' must not turn the arrow and body into more parameters.
            bool AtArrow() => lambdaParameters && Kind == Equal && Peek(1) == Greater;
            bool Boundary() => AtListBoundary() || AtArrow();
            bool ValueChoice() => expressions && Kind == If && Peek(1) == OpenParen;
            bool StartsItem() => Kind == Identifier || expressions && Kind is QuotedText or Character or TemplateStart or Number or Plus or Minus or Not or Tilde or OpenParen || ValueChoice();
            var items = ImmutableArray.CreateBuilder<T>();
            bool afterComma = false, occupied = false;
            while (!Boundary() || !occupied && ValueChoice())
            {
                if (Kind == Comma)
                {
                    if (!occupied) Insert(Identifier, item, "MS2005");
                    Take();
                    afterComma = true;
                    occupied = false;
                    continue;
                }
                if (StartsItem())
                {
                    if (occupied) Insert(Comma, "',' between items", "MS2005");
                    items.Add(argument == null ? parseItem!() : await argument());
                }
                else
                {
                    Report("MS2005", $"Expected {item} or a list delimiter.", Current.Span);
                    do { Take(); } while (Kind != Comma && !StartsItem() && !Boundary());
                }
                // Even invalid text fills a slot, so a following comma is a separator.
                afterComma = false;
                occupied = true;
            }
            if (afterComma && !AtArrow())
            {
                // Include trivia of the unconsumed ')' but exclude the opening
                // parenthesis. A recovery boundary never terminates a valid list.
                if (give && allowTrailingComma && !inTheorem && Kind == CloseParen &&
                    items.Count > 0 && tokens[index - 1].Kind == Comma &&
                    (lastLineBreak >= first || HasLineBreakBefore(Current)))
                {
                    // Keep an inner error local. A damaged item cannot opt into
                    // new syntax or require another item at each enclosing ')'.
                    if (diagnostics.Count == errors) usesTrailingComma = true;
                }
                else Insert(Identifier, $"{item} after ','", "MS2005");
            }
            return items.DrainToImmutable();
        }

        private bool AtListBoundary() => Kind is CloseParen or CloseBracket or DotDot or OpenBrace or Semicolon or
            HoleEnd or TemplateEnd || AtStatementBoundary();
        private bool AtVar() => typed && Kind == Identifier && Current.Text == "var";
        private bool AtStatementBoundary() =>
            Kind is Let or Serial or Par or If or Return or Else or CloseBrace or Fn or EndOfFile ||
            AtNameBoundary();

        private PortSyntax ParsePort()
        {
            var name = Take();
            Expect(Equal, "'=' after the output name");
            var value = ParseReference();
            return new(name, value, SpanFrom(name.Span.Start));
        }

        private ReferenceSyntax ParseReference()
        {
            var name = Expect(Identifier, "a reference name");
            SyntaxToken? port = null;
            if (Kind == Dot)
            {
                Take();
                port = Expect(Identifier, "a port name after '.'");
            }
            return new(name, port, SpanFrom(name.Span.Start));
        }

        // Named if regions remain ordinary statements. An unlabelled if is a
        // terminal expression in the typed function grammar and needs two returns.
        // After "if x)" or "if x.y)" prefer a single missing '(' over
        // inventing a named block with both a missing '(' and missing operand.
        private bool AtConditionalReturn()
        {
            if (!typed || Kind != If) return false;
            if (Peek(1) == OpenParen) return true;
            if (Peek(1) != Identifier) return false;
            int after = Peek(2) == Dot && Peek(3) == Identifier ? 4 : 2;
            return Peek(after) == Less || (Peek(after) == CloseParen && Peek(after + 1) == OpenBrace);
        }

        private async Traversal<ConditionalReturnSyntax> ParseConditionalReturn()
        {
            int start = Take().Span.Start;
            Expect(OpenParen, "'(' before the condition");
            var condition = ParseCondition();
            Expect(CloseParen, "')' after the condition");
            var yes = await ParseReturnArm();
            Expect(Else, "'else' before the alternate return");
            var no = await ParseReturnArm(allowElseIf: true);
            return new(condition, yes, no, SpanFrom(start));
        }

        // Parse the full value first. Preserve historical condition nodes for
        // bare type tests and signed comparisons, including their source spans.
        private ConditionSyntax ParseCondition() => Condition(Current, ParseArithmetic().Run());

        private ConditionSyntax Condition(SyntaxToken first, ExpressionSyntax expression)
        {
            var match = expression as TypeTestExpressionSyntax;
            var comparison = expression as BinaryExpressionSyntax;
            if (comparison?.Operator.Kind != Less) comparison = null;
            var operand = match?.Operand ?? comparison?.Left ?? expression;
            // Do not anchor a missing test to the next declaration's name.
            if (inBranchCondition && operand is IntegerSyntax { Minus: null, Number.IsMissing: true } absent)
                first = absent.Number;
            ArgumentSyntax left = operand is ReferenceExpressionSyntax alias
                ? alias.Reference : new ComputedArgumentSyntax(first, operand);
            if (match != null) return new(left, null, null, match.Span) { TestType = match.Target };
            // Older profiles only allow this syntax at a condition boundary.
            if (!give && comparison == null && Kind == Identifier && Current.Text == "is")
            {
                Take();
                var target = Expect(Identifier, "a shape or interface");
                return new(left, null, null, SpanFrom(left.Span.Start)) { TestType = target };
            }
            if (comparison == null) return new(left, null, null, left.Span);
            var right = comparison.Right;
            return new(left, comparison.Operator, right as IntegerSyntax, SpanFrom(left.Span.Start))
            {
                LimitReference = (right as ReferenceExpressionSyntax)?.Reference,
                LimitExpression = right is ReferenceExpressionSyntax or IntegerSyntax ? null : right
            };
        }

        private async Traversal<ReturnArmSyntax> ParseReturnArm(bool allowElseIf = false)
        {
            // An else-if has an empty local scope and no extra closing brace.
            bool shorthand = allowElseIf && AtConditionalReturn();
            int start = shorthand ? Current.Span.Start : Expect(OpenBrace, "'{' before the return arm").Span.Start;
            ImmutableArray<StatementSyntax> body = shorthand ? [] : await ParseStatements(nested: true);
            if (AtConditionalReturn())
            {
                var nested = await ParseConditionalReturn();
                if (!shorthand) Expect(CloseBrace, "'}' after the return arm");
                return new(body, null, null, SpanFrom(start)) { ConditionalReturn = nested };
            }
            Expect(Return, "'return' at the end of this arm");
            var (reference, expression) = ParseReturnValue(inArm: true);
            Expect(Semicolon, "';' after the return value");
            Expect(CloseBrace, "'}' after the return arm");
            return new(body, reference, expression, SpanFrom(start));
        }

        private (ReferenceSyntax?, ExpressionSyntax?) ParseReturnValue(bool inArm)
        {
            // Ordinary returns and arms share the initializer expression grammar.
            // Retain the existing missing scalar shape for an unfinished function.
            if (!inArm && (AtNameBoundary() || Kind is not (Identifier or QuotedText or Character or TemplateStart or Number or Plus or Minus or Not or Tilde or OpenParen or If)))
                return (ParseReference(), null);

            var value = ParseExpression();
            return value is ReferenceExpressionSyntax reference ? (reference.Reference, null) : (null, value);
        }

        // An empty, premature return cannot finish this body if a binding or
        // another return follows. Keep its text on the tape and resume the body.
        private bool AtPrematureReturn()
        {
            var next = PeekToken(1);
            int offset = next.Kind == Semicolon ? 2 : 1;
            if (offset == 2) next = PeekToken(offset);
            return next.Kind == Return || (next.Text == "var" &&
                Peek(offset + 1) == Identifier && Peek(offset + 2) == Equal);
        }

        private async Traversal<ImmutableArray<StatementSyntax>> ParseStatements(bool nested)
        {
            var body = ImmutableArray.CreateBuilder<StatementSyntax>();
            while (Kind is not (CloseBrace or EndOfFile))
            {
                // Deleting '=' in "var x=F(a);" merges x and F. The arguments
                // distinguish this damaged binding from a new function header.
                bool atHeader = AtDeclaration();
                if (atHeader && (!AtVar() || !HasCallArguments())) break;
                if (Kind == Return)
                {
                    if (!typed || !AtPrematureReturn()) break;
                    Take();
                    Insert(Identifier, "a return value");
                    Expect(Semicolon, "';' after the return value");
                    continue;
                }
                if ((Kind == Else && nested) || AtConditionalReturn()) break;
                if (typed && Kind == Identifier && Current.Text is "for" or "foreach" && Peek(1) == OpenParen)
                {
                    body.Add(ParseLoop());
                    continue;
                }
                if (typed && Kind == Identifier && Peek(1) == Dot && Peek(2) == Identifier && Peek(3) == OpenParen)
                {
                    var start = Current;
                    var expression = ParseExpression();
                    Expect(Semicolon, "';' after the call");
                    body.Add(new CallStatementSyntax(start, expression, SpanFrom(start.Span.Start)));
                    continue;
                }
                if (Kind is Let or Serial or Par or If || AtVar()) body.Add(await ParseStatement(mergedBinding: atHeader));
                else
                {
                    string binding = typed ? "var" : "let";
                    Report("MS2003", $"Expected '{binding}', 'serial', 'par' or 'if' to start a statement.", Current.Span);
                    do { Take(); } while (!AtStatementBoundary());
                }
            }
            return body.DrainToImmutable();
        }

        // In "var x F(a);" the two names resemble a new function. An
        // untyped argument or an empty call followed by ';' rules that out.
        private bool MissingEqualsBeforeCall() => AtTypedHeader() && !HasLineBreakBefore(Current) && HasCallArguments();

        private bool HasCallArguments()
        {
            // The first three tokens are two names and '('. Preserve a following
            // function body even when its single parameter lacks a name.
            if (Peek(3) == CloseParen) return Peek(4) == Semicolon;
            if (Peek(3) != Identifier) return false;
            return Peek(4) is Comma or Dot || (Peek(4) == CloseParen && Peek(5) != OpenBrace);
        }

        private async Traversal<StatementSyntax> ParseStatement(bool mergedBinding)
        {
            if (typed && Kind == Let)
                Report("MS2008", "Use 'var' for bindings in typed functions.", Current.Span);
            var keyword = Take();
            int start = keyword.Span.Start;
            bool binding = keyword.Kind is Let or Identifier;
            // A merged token cannot be split reliably. Retain it as the callee
            // so the argument list is navigable and no spurious local is declared.
            SyntaxToken name;
            if (mergedBinding) name = Insert(Identifier, "a binding name");
            else if (binding && MissingEqualsBeforeCall()) name = Take();
            else name = Expect(Identifier, $"a name after '{keyword.Text}'");
            if (binding)
            {
                Expect(Equal, "'=' after the binding name");
                var expression = give && typed && AtLambda() ? await ParseLambda() : ParseExpression();
                Expect(Semicolon, "';'");
                return new LetSyntax(name, expression, SpanFrom(start));
            }

            if (keyword.Kind == If)
            {
                Expect(OpenParen, "'('");
                ArgumentSyntax condition;
                if (typed)
                {
                    var parsed = give ? ParseBranchCondition() : ParseCondition();
                    if (parsed.TestType is { } target)
                        Report("GV2011", "A type test requires a Give value or return condition.", target.Span);
                    condition = parsed.Less == null ? parsed.Left
                        : new ComputedArgumentSyntax(parsed.Left.Name, parsed.AsExpression());
                }
                else condition = ParseReference();
                Expect(CloseParen, "')'");
                var body = await NamedArm(false);
                ImmutableArray<StatementSyntax>? alternative = null;
                if (Kind == Else)
                {
                    Take();
                    alternative = await NamedArm(true);
                }
                return new IfSyntax(name, condition, body, alternative, SpanFrom(start));

                async Traversal<ImmutableArray<StatementSyntax>> NamedArm(bool isElse) => give && typed
                    ? (await ParseBranchArm(isElse, region: true)).Statements
                    : await ParseBlock();
            }

            var statements = await ParseBlock();
            return new RegionSyntax(name, keyword, statements, SpanFrom(start));
        }

        private async Traversal<ImmutableArray<StatementSyntax>> ParseBlock()
        {
            // Serial and par have always been scheduling regions. They use
            // ordinary statements but introduce no new lexical namespace.
            if (give && typed) return (await ParseGiveBlock(region: true)).Statements;
            Expect(OpenBrace, "'{'");
            var statements = await ParseStatements(nested: true);
            Expect(CloseBrace, "'}'");
            return statements;
        }

        private IntegerSyntax ParseInteger()
        {
            var minus = Kind == Minus ? Take() : null;
            var number = Expect(Number, minus is null ? "an integer" : "an integer after '-'");
            return new(minus, number, SpanFrom(minus?.Span.Start ?? number.Span.Start));
        }

        private ExpressionSyntax ParseExpression() =>
            (typed && Kind != Call ? ParseArithmetic() : ParseInvocation()).Run();

        private async Traversal<ArgumentSyntax> ParseArgument()
        {
            var first = Current;
            if (give && AtLambda())
                return new ComputedArgumentSyntax(first, await ParseLambda(argument: true));
            var value = await ParseArithmetic();
            return value is ReferenceExpressionSyntax alias
                ? alias.Reference : new ComputedArgumentSyntax(first, value);
        }

        private async Traversal<ExpressionSyntax> ParseInvocation()
        {
            int start = Current.Span.Start;
            if (Kind is Minus or Number) return ParseInteger();
            if (Kind is not (Call or Identifier) || AtNameBoundary())
            {
                var missingNumber = Insert(Number, "an integer or invocation", "MS2004");
                return new IntegerSyntax(null, missingNumber, missingNumber.Span);
            }

            bool isCall = Kind == Call;
            if (typed && isCall)
                Report("MS2008", "Invoke functions directly without 'call' in typed functions.", Current.Span);
            if (isCall) Take();
            bool closed = AtGenericCall();
            bool array = typed && !isCall && AtArrayCall();
            var name = array ? TakeType() : Expect(Identifier, "a function name after 'call'");
            var argument = closed ? TakeTypeArgument() : null;
            return await InvocationArguments(start, name, argument, isCall, array);
        }

        private async Traversal<InvocationSyntax> InvocationArguments(int start, SyntaxToken name, SyntaxToken? argument, bool isCall, bool array)
        {
            Expect(OpenParen, "'('");
            if (array && Kind is not (CloseParen or EndOfFile))
                Report("MS2005", "An empty array constructor takes no arguments.", Current.Span);
            var (arguments, marked, marker) = typed
                ? await ParseUpdateArguments(0)
                : (ParseList<ArgumentSyntax>("a reference", ParseReference), (int?)null, (SyntaxToken?)null);
            Expect(CloseParen, "')'");
            if (marker != null && !updateStatement)
                Report("GV2100", "A writable call must be a statement.", marker.Span);
            return new InvocationSyntax(isCall, name, arguments, SpanFrom(start))
                { TypeArgument = argument, MutParameter = marked, MutKeyword = marker };
        }

        private async Traversal<ExpressionSyntax> ParseValueChoice()
        {
            var keyword = Take();
            Expect(OpenParen, "'(' before the condition");
            var condition = Condition(Current, await ParseArithmetic());
            Expect(CloseParen, "')' after the condition");
            var yes = await Arm();
            Expect(Else, "'else' before the alternate value");
            var no = await Arm();
            return new ConditionalExpressionSyntax(condition, yes, no, SpanFrom(keyword.Span.Start));

            async Traversal<ExpressionSyntax> Arm()
            {
                Expect(OpenBrace, "'{' before a value");
                var value = await ParseArithmetic();
                Expect(CloseBrace, "'}' after the value");
                return value;
            }
        }

        private static int Precedence(TokenKind kind) => SyntaxFacts.BinaryPrecedence(kind);

        // An unfinished group or call must leave its hole's closing brace here.
        private async Traversal<TemplateSyntax> ParseTemplate()
        {
            var start = Take();
            var parts = ImmutableArray.CreateBuilder<ExpressionSyntax>();
            while (Kind is TemplateText or HoleStart)
            {
                var segment = Take();
                if (segment.Kind == TemplateText)
                {
                    parts.Add(new TextLiteralSyntax(segment, segment.Span));
                    continue;
                }

                ExpressionSyntax value;
                if (Kind == HoleEnd)
                {
                    var missing = Insert(Identifier, "an expression inside the interpolation", "GV2026");
                    value = new IntegerSyntax(null, missing, missing.Span);
                }
                else value = await ParseArithmetic();
                Expect(HoleEnd, "the closing interpolation brace");
                parts.Add(new InterpolationSyntax(value, SpanFrom(segment.Span.Start)));
            }
            var end = Expect(TemplateEnd, "the closing string delimiter");
            return new(start, parts.DrainToImmutable(), end, SpanFrom(start.Span.Start));
        }

        private async Traversal<IndexExpressionSyntax> ParseIndex(ExpressionSyntax receiver)
        {
            int start = receiver.Span.Start;
            var open = Take();
            IndexEndpointSyntax? first = Kind == DotDot ? null : await Endpoint();
            var range = Kind == DotDot ? Take() : null;
            IndexEndpointSyntax? last = range != null && Kind != CloseBracket ? await Endpoint() : null;
            var close = Expect(CloseBracket, "']' after an index or range");
            return new(receiver, open, first, range, last, close, SpanFrom(start));

            async Traversal<IndexEndpointSyntax> Endpoint()
            {
                var caret = Kind == Caret ? Take() : null;
                if (Kind is CloseBracket or DotDot)
                {
                    var missing = Insert(Number, caret == null ? "an index or '..'" : "a distance after '^'", "GV2030");
                    return new(caret, new IntegerSyntax(null, missing, missing.Span),
                        SpanFrom(caret?.Span.Start ?? missing.Span.Start));
                }
                var value = await ParseArithmetic();
                // Recovery may insert an operand before the next token's
                // leading line break. Use the recovered operand's own start.
                return new(caret, value, SpanFrom(caret?.Span.Start ?? value.Span.Start));
            }
        }

        // Raising the minimum for the right operand makes equal precedence left-associative.
        private async Traversal<ExpressionSyntax> ParseArithmetic(int minimum = 1)
        {
            var first = Current;
            int start = first.Span.Start;
            ExpressionSyntax left;
            (int Tokens, int Closers) interrupted = default;
            // Keep negative literals intact, including the two signed minima.
            // A sign on a computed value binds after postfix access, before multiplication.
            if (Kind == Number || Kind == Minus && Peek(1) == Number) left = ParseInteger();
            else if (Kind is QuotedText or Character) left = new TextLiteralSyntax(Take(), first.Span);
            else if (Kind == TemplateStart) left = await ParseTemplate();
            else if (Kind == OpenParen && AtCast())
            {
                Take();
                var type = Take();
                Take();
                left = new UnaryExpressionSyntax(type, await ParseArithmetic(11), SpanFrom(start));
            }
            else if (Kind is Not or Minus or Plus or Tilde)
            {
                var op = Take();
                left = new UnaryExpressionSyntax(op, await ParseArithmetic(11), SpanFrom(start));
            }
            else if (Kind == If) left = await ParseValueChoice();
            else if (Kind == Identifier && (Peek(1) == OpenParen || AtGenericCall(out interrupted) || AtArrayCall()))
            {
                left = await ParseInvocation();
            }
            else if (Kind == Identifier && !AtNameBoundary())
            {
                var reference = ParseReference();
                // An unfinished application such as Id<Box<int> would otherwise
                // consume the next declaration as the RHS of a comparison.
                if (interrupted.Tokens != 0 && !inTheorem && AtNextStatement(interrupted.Tokens))
                {
                    for (int i = 0; i < interrupted.Tokens; i++) Take();
                    for (int i = 0; i < interrupted.Closers; i++) Insert(Greater, "'>' after the type argument list");
                }
                left = new ReferenceExpressionSyntax(reference, reference.Span);
            }
            else if (Kind == OpenParen)
            {
                Take();
                var value = await ParseArithmetic();
                Expect(CloseParen, "')' after the grouped expression");
                left = new ParenthesizedExpressionSyntax(value, SpanFrom(start));
                if (give && Kind == OpenParen)
                {
                    // Only a grouped simple name can name a direct call. The
                    // name keeps its own span inside the complete invocation.
                    while (value is ParenthesizedExpressionSyntax inner) value = inner.Expression;
                    if (value is ReferenceExpressionSyntax { Reference.Port: null } callee)
                        left = await InvocationArguments(start, callee.Reference.Name, null, isCall: false, array: false);
                }
            }
            else
            {
                // A missing receiver can precede the dot's leading line break.
                // Postfix parents must include this zero-width insertion.
                first = Insert(Number, "an integer, reference, invocation or grouped expression", "MS2004");
                start = first.Span.Start;
                left = new IntegerSyntax(null, first, first.Span);
            }

            // Keep the receiver as the first argument. Binding selects the
            // operation and records the available implementations.
            if (Kind == OpenParen && left is ReferenceExpressionSyntax { Reference.Port: { } method } member)
            {
                Take();
                var receiver = member.Reference.Name;
                left = await MemberCall(method, new ReferenceSyntax(receiver, null, receiver.Span), start);
            }

            // Postfix access is left-associative. Keep each computed receiver
            // as one expression argument, including its original source span.
            while (Kind == OpenBracket || Kind == Dot && (give || left is InvocationSyntax or FieldExpressionSyntax or
                ReferenceExpressionSyntax or ParenthesizedExpressionSyntax or ConditionalExpressionSyntax or IndexExpressionSyntax) ||
                give && Kind == Identifier && Current.Text == "switch" && Peek(1) == OpenBrace)
            {
                if (Kind == Identifier)
                {
                    left = await ParseSwitch(left);
                    continue;
                }
                if (Kind == OpenBracket)
                {
                    left = await ParseIndex(left);
                    continue;
                }
                Take();
                var field = Expect(Identifier, "a field or operation name");
                if (Kind != OpenParen)
                {
                    left = new FieldExpressionSyntax(left, field, SpanFrom(start));
                    continue;
                }
                Take();
                left = await MemberCall(field, new ComputedArgumentSyntax(first, left), start);
            }

            if (Kind == OpenParen)
            {
                Report("MS2011", "Only a simple name can be invoked.", Current.Span);
                SkipArithmetic();
            }

            while (true)
            {
                bool typeTest = give && Kind == Identifier && Current.Text == "is" &&
                    lastError != index && !AtNextStatement();
                int precedence = typeTest ? 4 : Precedence(Kind);
                if (precedence < minimum) break;
                if (precedence == 4 &&
                    (left is TypeTestExpressionSyntax || left is BinaryExpressionSyntax b && Precedence(b.Operator.Kind) == 4))
                    Report("MS2001", "Join separate comparisons with &&.", Current.Span);
                var op = Take();
                if (typeTest)
                {
                    var target = Expect(Identifier, "a shape or interface");
                    left = new TypeTestExpressionSyntax(left, op, target, SpanFrom(left.Span.Start));
                    continue;
                }
                var right = await ParseArithmetic(precedence + 1);
                left = new BinaryExpressionSyntax(left, op, right, SpanFrom(left.Span.Start));
            }
            return left;
        }

        private void SkipArithmetic()
        {
            // Keep the closers belonging to groups the caller already opened.
            int nested = 0;
            while (Kind is not (Semicolon or HoleEnd or TemplateEnd) && !AtStatementBoundary())
            {
                if (nested == 0 && Kind is CloseParen or CloseBracket or DotDot) break;
                if (Kind is OpenParen or OpenBracket) nested++;
                if (Kind is CloseParen or CloseBracket) nested--;
                Take();
            }
        }
    }
}
