// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace Monad.Compiler;

public static class StressTests
{
    private const string Sample = """
        fn main() {
            let x = -2147483648;
            serial s { par p { let y = read(db); let pair = call split(x,y); } }
            if branch(pair.late) { let gate = check(pair.late); }
            else { let save = write(audit,pair.early); }
            return {early=pair.early, late=pair.late};
        }
        fn split(a,b) { let sum = add(a,a); return {early=sum, late=b}; }
        """;

    private enum Phase { Clean, Lex, Parse, Bind }

    public static void Test()
    {
        var sample = Check("sample", Sample, Phase.Clean);
        var source = sample.Bound!.Source!;
        Require(source.Functions[0].Body[0].Value == int.MinValue, "signed minimum");
        var graph = Frontend.Lower(source);
        Require(graph.Outputs["early"] == "main/s/p/pair/sum" && graph.Outputs["late"] == "main/s/p/pair/$port/late",
            "lost independent call outputs through serial/par");

        var tokens = sample.Lexed.Tokens;
        const string gap = " \t\v\f/*\ud800 /* */\r\n//\0\udc00\r\n\n\r";
        var decorated = gap + string.Join(gap, tokens.Select(t => t.Text)) + "// tail";
        var noisy = Check("trivia at every boundary", decorated, Phase.Clean);
        Require(tokens.Select(t => (t.Kind, t.Text)).SequenceEqual(noisy.Lexed.Tokens.Select(t => (t.Kind, t.Text))),
            "trivia changed significant tokens");
        Require(Format.Json(source) == Format.Json(noisy.Bound!.Source), "trivia changed binding");
        Require(noisy.Lexed.Tokens[^1].LeadingTrivia.Last().Kind == TriviaKind.LineComment, "EOF lost line comment");

        var main = noisy.Parsed.Root.Functions[0];
        var region = (RegionSyntax)((RegionSyntax)main.Body[1]).Body[0];
        var branch = (IfSyntax)main.Body[2];
        Require(noisy.Bound.Locations["/functions/0"] == main.Span &&
            noisy.Bound.Locations["/functions/0/body/1/body/0/body/1"] == region.Body[1].Span &&
            noisy.Bound.Locations["/functions/0/body/2/else/0"] == branch.Else!.Value[0].Span,
            "source map drifted under trivia");

        // A serial modifier can now be inserted at either function header. Other edits
        // may be syntactically legal (e.g. deleting the minus) but must fail at binding.
        var insertions = tokens[..^1].DistinctBy(t => t.Kind).ToArray();
        foreach (var token in tokens)
        {
            int at = token.Span.Start;
            foreach (var extra in insertions)
            {
                string edited = Sample.Insert(at, $" {extra.Text} ");
                if (token.Kind == TokenKind.Fn && extra.Kind == TokenKind.Serial)
                {
                    var marked = Check($"serial modifier at {at}", edited, Phase.Clean);
                    var function = marked.Bound!.Source!.Functions.Single(f => f.Serial);
                    Require(function.Name == (at == 0 ? "main" : "split"), "modifier attached to wrong function");
                }
                else RejectEdit($"insert {extra.Kind} at {at}", edited);
            }
            if (token.Kind == TokenKind.EndOfFile) break;
            RejectEdit($"delete {token.Kind} at {at}", Sample.Remove(at, token.Span.Length));
        }

        static void RejectEdit(string edit, string text) =>
            Require(Check(edit, text).Phase is Phase.Parse or Phase.Bind, $"expected syntax or binding error for {edit}");

        var incomplete = Check("missing final brace", Sample[..^1], Phase.Parse);
        Require(incomplete.Parsed.MissingTokens.Any(t => t.Kind == TokenKind.CloseBrace &&
            t.Span.Start == Sample.Length - 1), "missing brace must be anchored at EOF");

        const string single = "fn main(){if c(x){let a=call f(x.y,z);}else{}return{v=x};}";
        for (int i = 0; i < single.Length; i++)
            Check($"prefix {i}", single[..i], Phase.Parse);

        Arithmetic();
        Malformed();
        Depth();
        Concurrent();
    }

    private static void Arithmetic()
    {
        static SyntaxTree Parse(string text, bool valid = true)
        {
            var tree = SyntaxTree.ParseText(text);
            Require(tree.ToFullString() == text && tree.Diagnostics.IsEmpty == valid, "arithmetic parse or tape");
            Tree(tree.Root, tree.Root.Span, text);
            Require(tree.Diagnostics.All(d => d.Code.StartsWith("MS2", StringComparison.Ordinal) &&
                d.Span.End <= text.Length), "arithmetic error location or phase");
            return tree;
        }

        const string text = "int f(int x){var y=x;var a=x+8/4*2%3-1;return (a + x.p) / -2147483648;}";
        var tree = Parse(text);
        var function = tree.Root.Functions.Single();
        Require(function.Body[0] is LetSyntax { Expression: ReferenceExpressionSyntax { Reference.Name.Text: "x" } },
            "standalone typed reference");
        var value = (BinaryExpressionSyntax)((LetSyntax)function.Body[1]).Expression;
        Require(value.Operator.Kind == TokenKind.Minus && value.Left is BinaryExpressionSyntax
            { Operator.Kind: TokenKind.Plus, Right: BinaryExpressionSyntax
                { Operator.Kind: TokenKind.Percent, Left: BinaryExpressionSyntax
                    { Operator.Kind: TokenKind.Star, Left: BinaryExpressionSyntax { Operator.Kind: TokenKind.Slash } } } },
            "incorrect arithmetic precedence or associativity");
        var result = (BinaryExpressionSyntax)function.ReturnExpression!;
        Require(function.ScalarReturn == null && result.Operator.Kind == TokenKind.Slash &&
            result.Right is IntegerSyntax { Minus.Kind: TokenKind.Minus, Number.Text: "2147483648" } &&
            text[result.Left.Span.Start..result.Left.Span.End] == "(a + x.p)", "group or negative literal span");
        Require(tree.FindNode(result.Left.Span.Start) is ParenthesizedExpressionSyntax &&
            ReferenceEquals(tree.FindNode(result.Operator.Span.Start), result) &&
            tree.FindNode(text.IndexOf("x.p", StringComparison.Ordinal)) is ReferenceSyntax { Port.Text: "p" },
            "node lookup inside arithmetic");
        var choice = Parse("int f(int x){if(x){return x--1;}else{return (x%2)*3;}}")
            .Root.Functions.Single().ConditionalReturn!;
        Require(choice.Then.Expression is BinaryExpressionSyntax { Right: IntegerSyntax { Minus: not null } } &&
            choice.Else.Expression is BinaryExpressionSyntax { Left: ParenthesizedExpressionSyntax },
            "terminal arm arithmetic");
        Parse("int f(int x){var y=check(x);if(x){return y;}else{return fail();}}");
        Parse("int f(){return 1;}");
        Parse("int f(int x){var a=-x;var b=+1;return -F(+a, -b);}");
        foreach (string sign in new[] { "+", "-" })
        {
            var signedTree = Parse($"int main(){{return {sign}(1);}}");
            Require(new Compilation(signedTree).Emit().Diagnostics is [{ Code: "MS3060" }] &&
                DataCompiler.AnalyzeLibrary(signedTree, ["main"]).Diagnostics is [{ Code: "MS5100" }],
                "numeric unary signs require Give v3");
        }
        Parse("fn f(){let x=1+2;return{v=x};}", false);
        foreach (var invalid in new[] { "()", "1+", "2*/3", "-", "+", "(1+2", "x+f(y)(z)", "f(y)+", "x<" })
        {
            var bad = Parse($"int f(){{var broken={invalid};var kept=1;return kept;}}int next(){{return 0;}}", false);
            if (invalid == "x+f(y)(z)")
                Require(bad.Diagnostics is [{ Code: "MS2011" }], "indirect call produced cascading diagnostics");
            Require(bad.Root.Functions[0].Body[^1].Name.Text == "kept" &&
                bad.Root.Functions[^1].Name.Text == "next", "arithmetic recovery consumed later syntax");
        }

        static string Group(int count) => new string('(', count) + "1" + new string(')', count);
        static string Chain(int count) => "1" + string.Concat(Enumerable.Repeat("+1", count));
        Parse($"int f(){{var a={Group(64)};return {Chain(64)};}}");
        foreach (string expression in new[] { Group(4096), Chain(4096), new string('-', 4096) + "n", "(" + Chain(64) + ")" })
        {
            var deep = Parse($"int f(){{return {expression};}}int next(){{return 1;}}");
            Require(deep.Root.Functions[0].ReturnExpression?.Span.Length == expression.Length &&
                deep.Root.Functions[^1].Name.Text == "next", "lost deep expression or following function");
        }
    }

    private static void Malformed()
    {
        // An odd stride permutes all 65,536 code units. Keep each case small enough to replay in isolation.
        for (int start = 0; start < 65536; start += 128)
        {
            string chunk = string.Create(128, start, static (buffer, offset) =>
            {
                for (int i = 0; i < buffer.Length; i++)
                    buffer[i] = unchecked((char)((offset + i) * 40503));
            });
            Check($"UTF-16 chunk {start}", "fn main(){let x=" + chunk + ";return{};}", Phase.Lex);
        }

        foreach (string bad in new[] { "\0", "\ud800", "\udc00", "\udc00\ud800", "😀", "/*/", "/**", "\u00a0", "\uffff" })
        {
            var result = Check($"invalid suffix U+{(int)bad[0]:X4}", Sample + bad, Phase.Lex);
            Require(result.Lexed.Diagnostics[0].Span.Start == Sample.Length, "bad suffix offset");
            if (bad[0] != '/')
                Require(result.Lexed.Tokens[^2].Kind == TokenKind.Bad, "invalid input lost its bad token");
        }

        Check("comma flood", "fn main(" + new string(',', 8192) + ") {return{};}", Phase.Parse);
        Check("extra closers", Sample + new string('}', 8192), Phase.Parse);
        Check("long integer", "fn main(){let v=" + new string('9', 32768) + ";return{};}", Phase.Bind);
        Check("overflow", Sample.Replace("-2147483648", "2147483648"), Phase.Bind);
        Check("underflow", Sample.Replace("-2147483648", "-2147483649"), Phase.Bind);
        Check("unknown port", Sample.Replace("pair.early", "pair.absent"), Phase.Bind);
        Check("qualified resource", Sample.Replace("write(audit", "write(pair.late"), Phase.Bind);
        string escaped = Sample.Replace("early=pair.early", "early=gate");
        var escape = Check("branch escape", escaped, Phase.Bind);
        var use = new TextSpan(escaped.LastIndexOf("gate", StringComparison.Ordinal), 4);
        Require(escape.Bound!.Diagnostics.Any(d => d.Span == use), "branch escape must identify the inaccessible use");
        Check("sibling arm leak", Sample.Replace("write(audit,pair.early)", "write(audit,gate)"), Phase.Bind);
        Check("duplicate across arms", Sample.Replace("let save", "let gate"), Phase.Bind);
    }

    private static void Depth()
    {
        const int depth = 4096;
        var nested = new StringBuilder("fn main(){");
        for (int i = 0; i < depth; i++) nested.Append($"serial s{i}{{");
        Check("truncated depth", nested.ToString(), Phase.Parse);
        nested.Append('}', depth).Append("return{};} fn next(){return{};}");
        var balanced = SyntaxTree.ParseText(nested.ToString());
        Require(balanced.Diagnostics.IsEmpty && balanced.Root.Functions[^1].Name.Text == "next" &&
            balanced.Root.DescendantNodes().OfType<RegionSyntax>().Count() == depth, "lost nested regions");

        // Check a deep definition graph independently of the source tree's shape.
        var chain = new StringBuilder("fn main(){let c=call f0();return{};}");
        for (int i = 0; i < depth; i++) chain.Append($"fn f{i}(){{let c=call f{i + 1}();return{{}};}}");
        chain.Append($"fn f{depth}(){{");
        var acyclic = Check("long call chain", chain + "return{};}", Phase.Clean);
        Require(acyclic.Bound!.Source!.Functions.Length == depth + 2, "truncated call chain");
        Check("back edge", chain + "let c=call f0();return{};}", Phase.Bind);
    }

    private static (Phase Phase, LexResult Lexed, ParseResult Parsed, BindResult? Bound)
        Check(string label, string text, Phase? expected = null)
    {
        try
        {
            var lexed = Lexer.Lex(text);
            var parsed = Parser.Parse(lexed);
            Tape(text, lexed);
            Diagnostics(lexed.Diagnostics, "MS1");
            Diagnostics(parsed.Diagnostics, "MS2");
            Tree(parsed.Root, new(0, text.Length), text);
            foreach (var token in parsed.MissingTokens)
                Require(token.IsMissing && token.FullSpan.Length == 0 && token.Text.Length == 0 &&
                    token.Span.End <= text.Length, "invalid recovery token");
            Require(parsed.MissingTokens.IsEmpty || !parsed.Diagnostics.IsEmpty, "silent repair");
            // Even a function missing every required delimiter needs fewer than 16 repairs per input token.
            Require(parsed.Diagnostics.Length + parsed.MissingTokens.Length <= 16L * lexed.Tokens.Length,
                "excessive recovery cascade");

            BindResult? bound = null;
            Phase phase;
            if (!lexed.Diagnostics.IsEmpty) phase = Phase.Lex;
            else if (!parsed.Diagnostics.IsEmpty) phase = Phase.Parse;
            else
            {
                bound = Binder.Bind(parsed.Root);
                Diagnostics(bound.Diagnostics, "MS3");
                phase = bound.Diagnostics.IsEmpty ? Phase.Clean : Phase.Bind;
                Require((bound.Source != null) == (phase == Phase.Clean), "inconsistent bind outcome");
                foreach (var span in bound.Locations.Values)
                    Require(span.End <= text.Length, "location outside source");
            }

            Require(expected == null || expected == phase, $"expected {expected}, found {phase}");
            return (phase, lexed, parsed, bound);

            void Diagnostics(IEnumerable<Diagnostic> diagnostics, string prefix)
            {
                foreach (var diagnostic in diagnostics)
                {
                    string code = diagnostic.Code;
                    Require(code.Length == 6 && code.StartsWith(prefix, StringComparison.Ordinal) &&
                        code.AsSpan(3).IndexOfAnyExceptInRange('0', '9') < 0, $"unexpected {prefix} code {code}");
                    Require(diagnostic.Span.End <= text.Length, $"{code} outside source");
                }
            }
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"Syntax stress case '{label}' failed", error);
        }
    }

    private static void Tape(string text, LexResult lexed)
    {
        int position = 0;
        Require(!lexed.Tokens.IsDefaultOrEmpty, "no EOF");
        for (int i = 0; i < lexed.Tokens.Length; i++)
        {
            var token = lexed.Tokens[i];
            bool eof = i == lexed.Tokens.Length - 1;
            Require(!token.IsMissing && (token.Kind == TokenKind.EndOfFile) == eof, "invalid token or EOF");
            Require(token.FullSpan.Start == position, "noncontiguous full span");
            foreach (var trivia in token.LeadingTrivia) Consume(trivia.Span, trivia.Text, false);
            Consume(token.Span, token.Text, eof);
            Require(token.Kind != TokenKind.Bad || !lexed.Diagnostics.IsEmpty, "silent bad token");
        }
        Require(position == text.Length, "lost suffix");

        void Consume(TextSpan span, string value, bool empty)
        {
            Require(span.Start == position && (span.Length == 0) == empty &&
                text.AsSpan(position, span.Length).SequenceEqual(value), "lossy or noncontiguous tape");
            position = span.End;
        }
    }

    private static void Tree(SyntaxNode root, TextSpan outer, string text)
    {
        var pending = new Stack<(SyntaxNode Node, TextSpan Parent)>();
        pending.Push((root, outer));
        while (pending.TryPop(out var item)) CheckNode(item.Node, item.Parent, text, pending);
    }

    private static void CheckNode(SyntaxNode node, TextSpan parent, string text,
        Stack<(SyntaxNode Node, TextSpan Parent)> pending)
    {
        var span = node.Span;
        Require(span.Start >= parent.Start && span.End <= parent.End, "node outside parent");
        if (node is StatementSyntax statement) Token(statement.Name);
        switch (node)
        {
            case CompilationUnitSyntax unit:
                foreach (var type in unit.Types) Child(type);
                foreach (var function in unit.Functions) Child(function);
                break;
            case TypeDeclarationSyntax type:
                Token(type.Name);
                if (type.UnderlyingType is { } underlying) Token(underlying);
                foreach (var implemented in type.Interfaces) Token(implemented);
                foreach (var field in type.Fields) Child(field);
                break;
            case FieldSyntax fieldSyntax:
                Token(fieldSyntax.Type);
                Token(fieldSyntax.Name);
                break;
            case FunctionSyntax f:
                if (f.SerialKeyword is { } modifier) Token(modifier);
                if (f.ReturnType is { } result) Token(result);
                foreach (var parameterType in f.ParameterTypes) Token(parameterType);
                Token(f.Name);
                foreach (var parameter in f.Parameters) Token(parameter);
                foreach (var step in f.Body) Child(step);
                foreach (var port in f.Returns) Child(port);
                if (f.ScalarReturn is { } scalar) Child(scalar);
                if (f.ReturnExpression is { } expression) Child(expression);
                if (f.ConditionalReturn is { } resultChoice) Child(resultChoice);
                break;
            case ConditionalReturnSyntax choice:
                Child(choice.Condition);
                Child(choice.Then);
                Child(choice.Else);
                break;
            case ConditionSyntax condition:
                Child(condition.Left);
                if (condition.Less != null) Token(condition.Less);
                if (condition.Limit != null) Child(condition.Limit);
                if (condition.LimitReference != null) Child(condition.LimitReference);
                if (condition.LimitExpression != null) Child(condition.LimitExpression);
                break;
            case ReturnArmSyntax arm:
                foreach (var statementInArm in arm.Body) Child(statementInArm);
                if (arm.Expression != null) Child(arm.Expression);
                if (arm.Reference != null) Child(arm.Reference);
                if (arm.ConditionalReturn != null) Child(arm.ConditionalReturn);
                break;
            case LetSyntax let:
                Child(let.Expression);
                break;
            case RegionSyntax region:
                Token(region.Keyword);
                foreach (var step in region.Body) Child(step);
                break;
            case IfSyntax branch:
                Child(branch.Condition);
                foreach (var step in branch.Body) Child(step);
                foreach (var step in branch.Else ?? []) Child(step);
                break;
            case PortSyntax port:
                Token(port.Name);
                Child(port.Value);
                break;
            case ConditionalExpressionSyntax valueChoice:
                Child(valueChoice.Condition);
                Child(valueChoice.Then);
                Child(valueChoice.Else);
                break;
            case UnaryExpressionSyntax unary:
                Token(unary.Operator);
                Child(unary.Operand);
                break;
            case BinaryExpressionSyntax binary:
                Child(binary.Left);
                Token(binary.Operator);
                Child(binary.Right);
                break;
            case ParenthesizedExpressionSyntax group:
                Child(group.Expression);
                break;
            case ReferenceExpressionSyntax operand:
                Child(operand.Reference);
                break;
            case InvocationSyntax invocation:
                Token(invocation.Name);
                foreach (var argument in invocation.Arguments) Child(argument);
                break;
            case IntegerSyntax integer:
                if (integer.Minus != null) Token(integer.Minus);
                Token(integer.Number);
                break;
            case ComputedArgumentSyntax argument:
                Child(argument.Expression);
                break;
            case ReferenceSyntax reference:
                Token(reference.Name);
                if (reference.Port != null) Token(reference.Port);
                break;
            default: throw new InvalidOperationException($"Unknown syntax {node.GetType().Name}");
        }

        void Child(SyntaxNode child) => pending.Push((child, span));
        void Token(SyntaxToken token) =>
            Require(token.Span.Start >= span.Start && token.Span.End <= span.End &&
                token.IsMissing == (token.Span.Length == 0) &&
                text.AsSpan(token.Span.Start, token.Span.Length).SequenceEqual(token.Text), "invalid tree token");
    }

    private static void Concurrent()
    {
        static IEnumerable<(string, TextSpan)> Errors(IEnumerable<Diagnostic> diagnostics) =>
            diagnostics.Select(d => (d.Code, d.Span));

        string[] cases = [Sample, Sample + "\ud800", "fn main(,,){let = -;return{a=};}", Sample.Replace("db", "x.y"),
            "fn main(){let z=2147483647;return{v=z};}"];
        var serial = cases.Select((text, i) => Check($"serial {i}", text)).ToArray();
        Parallel.For(0, 128, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            int index = i % cases.Length;
            var baseline = serial[index];
            var actual = Check($"parallel {i}", cases[index], baseline.Phase);
            Require(Errors(actual.Lexed.Diagnostics).SequenceEqual(Errors(baseline.Lexed.Diagnostics)) &&
                actual.Lexed.Tokens.Select(t => (t.Kind, t.Span)).SequenceEqual(
                    baseline.Lexed.Tokens.Select(t => (t.Kind, t.Span))), $"parallel lex {i}");
            var shared = Parser.Parse(baseline.Lexed);
            foreach (var parsed in new[] { shared, actual.Parsed })
                Require(Errors(parsed.Diagnostics).SequenceEqual(Errors(baseline.Parsed.Diagnostics)) &&
                    parsed.MissingTokens.Select(t => (t.Kind, t.Span)).SequenceEqual(
                        baseline.Parsed.MissingTokens.Select(t => (t.Kind, t.Span))), $"parallel parse {i}");

            if (baseline.Bound is not { } expected) return;
            foreach (var bound in new[] { Binder.Bind(baseline.Parsed.Root), actual.Bound! })
                Require(Errors(bound.Diagnostics).SequenceEqual(Errors(expected.Diagnostics)) &&
                    bound.Locations.OrderBy(k => k.Key, StringComparer.Ordinal).SequenceEqual(
                        expected.Locations.OrderBy(k => k.Key, StringComparer.Ordinal)) &&
                    Format.Json(bound.Source) == Format.Json(expected.Source), $"parallel bind {i}");
        });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
