// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Normalize the single bound variable across declarations. An applied
        // product is identified by its local template, never by its shape.
        private readonly record struct OpenType(string? Product, TextKind? Primitive = null, bool IsArray = false,
            int Parameter = 0, bool IsCallback = false, FixedSlot? Fixed = null)
        {
            internal static OpenType Variable => default;
            internal static OpenType Array => new(null, IsArray: true);
            internal static OpenType Integer => new(null, TextKind.Int);
            internal static OpenType Integers => new(null, TextKind.Int, IsArray: true);
            internal static OpenType Boolean => new(null, TextKind.Bool);
            internal static OpenType Callback => new(null, TextKind.Bool, IsCallback: true);
        }

        private sealed record OpenSignature(OpenType[] Inputs, OpenType Result, bool NeedsEquality = false, bool Pair = false);

        // The binding copy uses fresh names for private library functions.
        // Check the owner too, so a consumer cannot make an ordinary
        // concrete declaration callable from an unrelated open body.
        private bool templateOwner;
        private readonly Dictionary<string, OpenSignature> scalarHelpers = new(StringComparer.Ordinal);

        private static OpenSignature ScalarSignature(FunctionSyntax f)
        {
            static OpenType Scalar(SyntaxToken token) => token.Text switch
            {
                "int" => OpenType.Integer,
                "text" => new(null, TextKind.Text),
                "bool" => OpenType.Boolean,
                var name when FixedWord(name) => new(null, GiveTypes[name]),
                _ => throw new GenericError("GV2085", token, "Expected an integer, bit, char, string or bool in a private scalar helper.")
            };
            return new(f.ParameterTypes.Select(Scalar).ToArray(), Scalar(f.ReturnType!));
        }

        private OpenSignature? ScalarCall(FunctionSyntax f, InvocationSyntax call)
        {
            string name = call.Name.Text;
            if (!scalarHelpers.TryGetValue(name, out var signature) ||
                templateScope.OwnerOf(name) != templateScope.OwnerOf(f.Name.Text)) return null;
            if (signature.Inputs.Length != call.Arguments.Length)
                throw new GenericError("GV2082", call.Name, "Wrong argument count for private scalar helper.");
            return signature;
        }

        private OpenType? ProductPort(FunctionSyntax f, SyntaxToken token)
        {
            if (AppliedType(token.Text) is not (var name, var arguments, var array) ||
                !recordTemplates.TryGetValue(name, out var target)) return null;
            string variables = f.TypeParameter!.Text;
            var slot = FixedSlot.Match(variables, arguments, f.StringAlias);
            if (arguments != variables && slot == null ||
                arguments.Contains(',') != target.TypeParameter!.Text.Contains(',')) return null;
            if (array)
            {
                if (recordFileStarts != null && !templateScope.Records.Contains(name) &&
                    RecordFile(token.Span) != RecordFile(target.Name.Span))
                    throw new GenericError("GV2084", token, $"Use private record template '{name}' in its declaring file.");
                // Visiting a checked import does not add the feature to
                // its client. A closed application is classified by its
                // own row layout, including any extra fields supplied by T.
                UsesPrivateCollections |= openLayouts?.GetValueOrDefault(name).Storage == true &&
                    templateScope.OwnerOf(f.Name.Text) == null;
            }
            return new(name, IsArray: array, Fixed: slot);
        }

        private OpenType UnaryPort(FunctionSyntax f, SyntaxToken token)
        {
            string variable = f.TypeParameter!.Text;
            string type = token.Text;
            if (type == variable) return OpenType.Variable;
            if (type == variable + "[]") return OpenType.Array;
            if (type == "int[]") return OpenType.Integers;
            if (type == "bool(int)") return OpenType.Callback;
            if (type == "text") return new(null, TextKind.Text);
            if (type == "bool") return OpenType.Boolean;
            if (type == "int") return OpenType.Integer;
            if (FixedWord(type)) return new(null, GiveTypes[type]);
            return ProductPort(f, token) ?? throw new GenericError("GV2085", token,
                "Expected a type parameter or applied record, an array of either, an integer, bit, char, int[], text or bool.");
        }

        private OpenSignature OpenPorts(FunctionSyntax f)
        {
            if (f.TypeParameter!.Text.Contains(',', StringComparison.Ordinal))
                return OpenPairPorts(f);
            OpenType Port(SyntaxToken token) => UnaryPort(f, token);
            var inputs = f.ParameterTypes.Select(Port).ToArray();
            var result = Port(f.ReturnType!);
            if (result.IsCallback || inputs.Any(t => t.IsCallback))
            {
                if (result != OpenType.Boolean || inputs.Count(t => t.IsCallback) != 1 ||
                    !inputs.Contains(OpenType.Array) || inputs.Any(t => t != OpenType.Array &&
                        t != OpenType.Integer && t != OpenType.Boolean && !t.IsCallback))
                    throw new GenericError("GV2085", f.Name,
                        "A callback helper must return bool and take one bool(int), at least one T[] and only optional int or bool inputs.");
            }
            // An empty builder needs no value of T. Count and bounds can
            // return a primitive without inspecting any element of T.
            bool Storage(OpenType t) => t.IsArray || t.Product is { } name &&
                (openLayouts?.GetValueOrDefault(name).Storage ??
                    recordTemplates[name].Fields.Any(p => p.Type.Text.EndsWith("[]", StringComparison.Ordinal)));
            bool Metadata(OpenType t) => t.Fixed != null || t.Product is { } name &&
                (openLayouts?.GetValueOrDefault(name).Metadata ??
                    recordTemplates[name].Fields.Any(p => p.Type.Text is "int" or "bool"));
            // Neither a fixed column nor its cells stand for the type argument.
            // The signature must still mention T, including on an empty builder.
            if (result.Primitive != null && inputs.All(t => t.Primitive != null))
                throw new GenericError("GV2085", f.Name, "Use the type parameter in an input or the result.");
            // A comparison can consume T without returning it. Check that
            // obligation after following all calls, including forwarders.
            bool plainResult = result.Primitive != null && !result.IsArray && !inputs.Any(Storage) && !inputs.Any(Metadata);
            if (plainResult && result != OpenType.Boolean ||
                inputs.All(t => t.Primitive != null) && !Storage(result))
                throw new GenericError("GV2085", f.Name, "Use the variable in both an input and the result, or provide array storage.");
            return new(inputs, result, NeedsEquality: plainResult);
        }

        // Pair parameters retain their identity through arrays and record
        // fields. Parameter zero is reserved for the existing unary checker.
        private OpenSignature OpenPairPorts(FunctionSyntax f)
        {
            var variables = PairVariables(f);
            OpenType Port(SyntaxToken token) => PairPort(f, variables, token);
            var inputs = f.ParameterTypes.Select(Port).ToArray();
            var result = Port(f.ReturnType!);
            if (!inputs.Any(p => p.Parameter != 0 || p.Product != null) &&
                result.Parameter == 0 && result.Product == null)
                throw new GenericError("GV2085", f.Name, "The pair helper needs a typed input or result.");
            return new(inputs, result, Pair: true);
        }

        private OpenType PairPort(FunctionSyntax f, string[] variables, SyntaxToken token)
        {
            string type = token.Text;
            for (int i = 0; i < 2; i++)
            {
                if (type == variables[i]) return new(null, Parameter: i + 1);
                if (type == variables[i] + "[]") return new(null, IsArray: true, Parameter: i + 1);
            }
            if (type == "int") return OpenType.Integer;
            if (type == "int[]") return new(null, TextKind.Int, IsArray: true);
            if (type == "bool") return OpenType.Boolean;
            if (FixedWord(type)) return new(null, GiveTypes[type]);
            return ProductPort(f, token) ?? throw new GenericError("GV2085", token,
                "Expected a type parameter or ordered pair record, an array of either, an integer, bit, char, int[] or bool.");
        }

        private static string[] PairVariables(FunctionSyntax f) => PairVariables(f.TypeParameter!);

        private static string[] PairVariables(SyntaxToken token)
        {
            var names = token.Text.Split(',', StringSplitOptions.TrimEntries);
            if (names.Length != 2 || names.Any(string.IsNullOrEmpty) ||
                names[0] == names[1])
                throw new GenericError("GV2085", token, "Expected two distinct type parameters.");
            return names;
        }

        [Flags]
        private enum OpenUse { None = 0, Equality = 1, Scalar = 2, IntConversion = 4 }

        // Check every open expression and record the operations needed on
        // each variable. A caller forwarding the pair inherits these uses.
        private void CheckOpenPairBody(FunctionSyntax f, Dictionary<string, OpenSignature> signatures,
            List<OpenCall> dependencies, Func<string, bool> shadowsStorage, OpenUse[] uses, HashSet<string> concrete)
        {
            var names = PairVariables(f);
            var signature = signatures[f.Name.Text];
            var parameters = f.Parameters.Index().ToDictionary(p => p.Item.Text, p => signature.Inputs[p.Index],
                StringComparer.Ordinal);
            var flow = new OpenFlow(signature.Result, parameters, type => PairPort(f, names, type), OpenOperand);
            bool terminal = flow.Check(f.Body, Infer).Run();
            SyntaxNode? final = f.ScalarReturn ?? (SyntaxNode?)f.ReturnExpression ?? f.ConditionalReturn;
            if (final != null)
            {
                if (terminal) throw new GenericError("GV2082", final.Span, "Unreachable return in pair helper.");
                Expect(final, signature.Result).Run();
            }
            else if (!terminal)
                throw new GenericError("GV2082", f.Name, "Every pair helper path needs a checked return.");

            OpenType Variable(int i) => new(null, Parameter: i);
            OpenType Array(int i) => new(null, IsArray: true, Parameter: i);
            OpenType Port(FieldSyntax field, TypeDeclarationSyntax record)
            {
                if (AppliedType(field.Type.Text) is { } nested) return new(nested.Name, IsArray: nested.IsArray);
                var names = PairVariables(record.TypeParameter!);
                if (field.Type.Text == "int") return OpenType.Integer;
                if (field.Type.Text == "int[]") return new(null, TextKind.Int, IsArray: true);
                for (int i = 0; i < 2; i++)
                {
                    if (field.Type.Text == names[i]) return Variable(i + 1);
                    if (field.Type.Text == names[i] + "[]") return Array(i + 1);
                }
                throw new GenericError("GV2082", field.Type, "Expected a field of an ordered pair record.");
            }
            async Traversal<OpenType> Expect(SyntaxNode node, OpenType expected)
            {
                if (await Infer(node) != expected)
                    throw new GenericError("GV2082", node.Span, "Mismatched type in open pair helper.");
                return expected;
            }
            OpenType Field(OpenType receiver, SyntaxToken field)
            {
                if (!receiver.IsArray && receiver.Product is { } name && recordTemplates.TryGetValue(name, out var record) &&
                    record.Fields.FirstOrDefault(p => p.Name.Text == field.Text) is { } member)
                {
                    if (member.IsPrivate) CheckRepresentation(record, f, field);
                    return Port(member, record);
                }
                throw new GenericError("GV2082", field, "Expected a declared field of a pair record.");
            }
            async Traversal<OpenType> Infer(SyntaxNode node)
            {
                switch (node)
                {
                    case ReferenceSyntax r when parameters.TryGetValue(r.Name.Text, out var type):
                        return r.Port == null ? type : Field(type, r.Port);
                    case ReferenceSyntax { Name.Text: "true" or "false", Port: null }:
                        return OpenType.Boolean;
                    case ReferenceExpressionSyntax r: return await Infer(r.Reference);
                    case FieldExpressionSyntax field: return Field(await Infer(field.Receiver), field.Field);
                    case ComputedArgumentSyntax a: return await Infer(a.Expression);
                    case ParenthesizedExpressionSyntax group: return await Infer(group.Expression);
                    case IntegerSyntax n when TryInteger(n, out _, out var kind, out _):
                        return new(null, kind);
                    case TextLiteralSyntax { Token.Kind: TokenKind.Character } c when Lexer.TryCharacter(c.Token.Text, out _):
                        return new(null, TextKind.Char);
                    case TextLiteralSyntax literal when literal.Token.Kind != TokenKind.Character && DecodeTextLiteral(literal.Token) != null:
                        return new(null, TextKind.Text);
                    case UnaryExpressionSyntax unary:
                        return OpenUnary(unary, await Infer(unary.Operand), f, uses, concrete);
                    case BinaryExpressionSyntax binary:
                        return OpenBinary(binary, await Infer(binary.Left), await Infer(binary.Right), uses);
                    case ConditionalExpressionSyntax choice when choice.Condition.TestType == null:
                        return await OpenChoice(choice, Infer);
                    case ConditionalReturnSyntax branch when branch.Condition.TestType == null:
                        CheckOpenCondition(branch.Condition, await Infer(branch.Condition.AsExpression()));
                        var yes = await flow.Arm(branch.Then, Infer);
                        if (await flow.Arm(branch.Else, Infer) != yes)
                            throw new GenericError("GV2082", OpenValueSpan(branch.Else), "Pair return arms have different types.");
                        return yes;
                    case ReturnArmSyntax arm: return await flow.Arm(arm, Infer);
                    case IndexExpressionSyntax { Start: { } position, Range: null, Replacement: null } index:
                        var array = await Infer(index.Receiver);
                        if (!array.IsArray || array.Parameter is not (0 or 1 or 2))
                            throw new GenericError("GV2082", index.Receiver.Span, "Index a typed pair array.");
                        await Expect(position.Distance, OpenType.Integer);
                        return array with { IsArray = false };
                    case InvocationSyntax { TypeArgument: null, IsMember: false } op:
                        if (parameters.ContainsKey(op.Name.Text))
                            throw new GenericError("GV2082", op.Name, "An open value is not callable.");
                        if (signatures.TryGetValue(op.Name.Text, out var forwarded))
                            return await Forward(f, op, forwarded, dependencies, Infer);
                        if (ScalarCall(f, op) is { } helper)
                        {
                            for (int a = 0; a < op.Arguments.Length; a++) await Expect(op.Arguments[a], helper.Inputs[a]);
                            return helper.Result;
                        }
                        if (op.Name.Text == names[0] + "[]" && op.Arguments.IsEmpty) return Array(1);
                        if (op.Name.Text == names[1] + "[]" && op.Arguments.IsEmpty) return Array(2);
                        if (op.Name.Text == "int[]" && op.Arguments.IsEmpty) return OpenType.Integers;
                        if (op.Arguments.IsEmpty && ProductPort(f, op.Name) is { IsArray: true } rows)
                            return rows;
                        if (op.Name.Text is "Append" or "ReplaceAt" or "Count" && shadowsStorage(op.Name.Text))
                            throw new GenericError("GV2082", op.Name, "Array operation is shadowed in this scope.");
                        if (op.Name.Text == "Count" && op.Arguments is [var countArray])
                        {
                            if (!(await Infer(countArray)).IsArray)
                                throw new GenericError("GV2082", countArray.Span, "Count requires a typed array.");
                            return OpenType.Integer;
                        }
                        if (op.Name.Text is "Append" or "ReplaceAt" && op.Arguments.Length ==
                            (op.Name.Text == "Append" ? 2 : 3))
                        {
                            var stored = await Infer(op.Arguments[0]);
                            if (!stored.IsArray || stored.Parameter is not (0 or 1 or 2))
                                throw new GenericError("GV2082", op.Arguments[0].Span, "Expected a typed pair array.");
                            if (op.Arguments.Length == 3) await Expect(op.Arguments[1], OpenType.Integer);
                            await Expect(op.Arguments[^1], stored with { IsArray = false });
                            return stored;
                        }
                        if (op.Name.Text == "Require" && op.Arguments is [var test, var required])
                        {
                            CheckOpenCondition(test, await Infer(test));
                            var payload = await Infer(required);
                            if (payload.IsArray || payload.Product != null)
                                throw new GenericError("GV2082", required.Span, "Require needs a scalar payload.");
                            if (payload.Parameter != 0) uses[payload.Parameter - 1] |= OpenUse.Scalar;
                            return payload;
                        }
                        throw new GenericError("GV2082", op.Name, "Expected a typed array or Require operation.");
                    case InvocationSyntax call when call.TypeArgument?.Text == f.TypeParameter!.Text && !call.IsMember:
                        dependencies.Add(new(call));
                        string name = call.Name.Text;
                        if (recordTemplates.TryGetValue(name, out var record) && record.Fields.Length == call.Arguments.Length)
                        {
                            if (record.Fields.Any(p => p.IsPrivate)) CheckRepresentation(record, f, call.Name);
                            foreach (var (i, argument) in call.Arguments.Index()) await Expect(argument, Port(record.Fields[i], record));
                            return new(name);
                        }
                        if (signatures.TryGetValue(name, out var callee) && callee.Inputs.Length == call.Arguments.Length)
                        {
                            foreach (var (i, argument) in call.Arguments.Index())
                                CheckOpenArgument(argument, await Infer(argument), callee.Inputs[i], null);
                            return callee.Result;
                        }
                        throw new GenericError("GV2082", call.Name, "Expected matching ordered pair arguments.");
                    default:
                        throw new GenericError("GV2082", node.Span, "Expected a bound name or supported expression in an open pair helper.");
                }
            }
        }

        // An expression joins its operands before any use of the result.
        // Keep the separate return checks for blocks and declared results.
        private async Traversal<OpenType> OpenChoice(ConditionalExpressionSyntax choice,
            Func<SyntaxNode, Traversal<OpenType>> infer)
        {
            CheckOpenCondition(choice.Condition, await infer(choice.Condition.AsExpression()));
            var yes = await infer(choice.Then);
            var no = await infer(choice.Else);
            if (yes == no) return yes;
            if (yes is { Primitive: not null, IsArray: false, IsCallback: false } &&
                no is { Primitive: not null, IsArray: false, IsCallback: false } &&
                CommonPrimitive(OpenOperand(choice.Then, yes), OpenOperand(choice.Else, no)) is { } kind)
                return new(null, kind);
            throw new GenericError("GV2082", choice.Else.Span, "Incompatible conditional arms in an open helper.");
        }

        private static TextSpan OpenValueSpan(SyntaxNode node) => node is ReturnArmSyntax arm
            ? arm.Reference?.Span ?? arm.Expression?.Span ?? arm.ConditionalReturn?.Span ?? arm.Span
            : node.Span;

        private void CheckOpenBody(FunctionSyntax f, Dictionary<string, OpenSignature> signatures,
            List<OpenCall> dependencies, Func<string, bool> shadowsStorage, OpenUse[] uses, HashSet<string> concrete)
        {
            var signature = signatures[f.Name.Text];
            var parameters = f.Parameters.Index().ToDictionary(p => p.Item.Text, p => signature.Inputs[p.Index]);
            bool callback = signature.Inputs.Any(t => t.IsCallback);
            bool each = UsesGenericForeach(f);
            if (each && callback)
                throw new GenericError("GV2082", f.Name, "A generic foreach cannot capture callbacks.");

            OpenFlow? flow = callback ? null :
                new(signature.Result, parameters, type => UnaryPort(f, type), OpenOperand, each ? f.TypeParameter!.Text : null);
            SyntaxNode? final = f.ScalarReturn ?? (SyntaxNode?)f.ReturnExpression ?? f.ConditionalReturn;
            bool terminal = (flow?.Check(f.Body, Infer, final) ?? Statements(f.Body)).Run();
            if (final != null)
            {
                if (terminal) throw new GenericError("GV2082", final.Span, "Unreachable helper return.");
                Expect(final, signature.Result).Run();
            }
            else if (!terminal)
                throw new GenericError("GV2082", f.Name, "Every helper path needs a checked return.");
            flow?.Complete();

            // Only the callback formal is callable. Its invocations are ordinary
            // boolean expressions, and the loop index is scoped to this body.
            async Traversal<bool> Statements(IEnumerable<StatementSyntax> body)
            {
                bool returned = false;
                foreach (var statement in body)
                {
                    if (returned) throw new GenericError("GV2082", statement.Span, "Unreachable callback helper statement.");
                    switch (statement)
                    {
                        case BlockSyntax block:
                            returned = await Statements(block.Statements);
                            break;
                        case TransferSyntax { Kind: Transfer.Return, Value: { } value }:
                            await Expect(value, OpenType.Boolean);
                            returned = true;
                            break;
                        case BranchSyntax branch when branch.Condition.TestType == null:
                            await Expect(branch.Condition.AsExpression(), OpenType.Boolean);
                            bool yes = await Statements(branch.Then.Statements);
                            bool no = branch.Else != null && await Statements(branch.Else.Statements);
                            returned = yes && no;
                            break;
                        case RepeatSyntax { Initial: null } loop when loop.Keyword.Text == "for":
                            var bound = loop.Source;
                            while (bound is ParenthesizedExpressionSyntax group) bound = group.Expression;
                            if (bound is not InvocationSyntax { Name.Text: "Count" })
                                throw new GenericError("GV2082", bound.Span, "Use the array count as the loop bound.");
                            await Expect(bound, OpenType.Integer);
                            if (!parameters.TryAdd(loop.Name.Text, OpenType.Integer))
                                throw new GenericError("GV2082", loop.Name, "The loop index hides an open binding.");
                            await Statements(loop.Body.Statements);
                            parameters.Remove(loop.Name.Text);
                            // The array can be empty, so the loop cannot establish return.
                            break;
                        default:
                            throw new GenericError("GV2082", statement.Span, "Unsupported statement in callback helper.");
                    }
                }
                return returned;
            }

            async Traversal<OpenType> Expect(SyntaxNode node, OpenType expected)
            {
                if (await Infer(node) != expected)
                    throw new GenericError("GV2082", OpenValueSpan(node), "Mismatched type in open helper.");
                return expected;
            }

            OpenType Field(OpenType receiver, SyntaxToken field)
            {
                if (!receiver.IsArray && receiver.Product is { } name &&
                    recordTemplates[name].Fields.FirstOrDefault(p => p.Name.Text == field.Text) is { } member)
                {
                    if (member.IsPrivate) CheckRepresentation(recordTemplates[name], f, field);
                    return FieldType(recordTemplates[name], member, receiver.Fixed);
                }
                throw new GenericError("GV2082", field, "Expected a declared field of a known record template.");
            }

            async Traversal<OpenType> Choice(ConditionSyntax condition, SyntaxNode yes, SyntaxNode no)
            {
                CheckOpenCondition(condition, await Infer(condition.AsExpression()));
                var result = await Infer(yes);
                await Expect(no, result);
                return result;
            }

            async Traversal<OpenType> ArrayType(SyntaxNode node)
            {
                var array = await Infer(node);
                if (!array.IsArray)
                    throw new GenericError("GV2082", node.Span, "Expected a typed array.");
                return array;
            }

            async Traversal<OpenType> Infer(SyntaxNode node)
            {
                switch (node)
                {
                    case ReferenceSyntax r when parameters.TryGetValue(r.Name.Text, out var type):
                        if (type.IsCallback)
                            throw new GenericError("GV2082", r.Name, "Invoke the callback directly with one int argument.");
                        return r.Port == null ? type : Field(type, r.Port);
                    case ReferenceSyntax { Port: null, Name.Text: "true" or "false" }:
                        return OpenType.Boolean;
                    case ReferenceExpressionSyntax r: return await Infer(r.Reference);
                    case FieldExpressionSyntax field: return Field(await Infer(field.Receiver), field.Field);
                    case ComputedArgumentSyntax a: return await Infer(a.Expression);
                    case ParenthesizedExpressionSyntax group: return await Infer(group.Expression);
                    case IntegerSyntax n when TryInteger(n, out _, out var kind, out _):
                        return new(null, kind);
                    case TextLiteralSyntax { Token.Kind: TokenKind.Character } c when Lexer.TryCharacter(c.Token.Text, out _):
                        return new(null, TextKind.Char);
                    case TextLiteralSyntax literal when literal.Token.Kind != TokenKind.Character && DecodeTextLiteral(literal.Token) != null:
                        return new(null, TextKind.Text);
                    case UnaryExpressionSyntax unary:
                        return OpenUnary(unary, await Infer(unary.Operand), f, uses, concrete);
                    case BinaryExpressionSyntax binary:
                        return OpenBinary(binary, await Infer(binary.Left), await Infer(binary.Right), uses);
                    case ConditionalExpressionSyntax choice when choice.Condition.TestType == null:
                        return await OpenChoice(choice, Infer);
                    case ConditionalReturnSyntax branch when branch.Condition.TestType == null:
                        return await Choice(branch.Condition, branch.Then, branch.Else);
                    case ReturnArmSyntax arm when flow != null:
                        return await flow.Arm(arm, Infer);
                    case ReturnArmSyntax arm when arm.Body.IsEmpty:
                        return await Infer((SyntaxNode?)arm.Reference ?? (SyntaxNode?)arm.Expression ?? arm.ConditionalReturn!);
                    case IndexExpressionSyntax { Start: { } position, Range: null, Replacement: null } index:
                        var indexed = await ArrayType(index.Receiver);
                        await Expect(position.Distance, OpenType.Integer);
                        return indexed with { IsArray = false };
                    case InvocationSyntax shadow when !callback && parameters.ContainsKey(shadow.Name.Text):
                        throw new GenericError("GV2082", shadow.Name, "An open value is not callable.");
                    case InvocationSyntax { TypeArgument: null, IsMember: false } op when callback:
                        if (parameters.TryGetValue(op.Name.Text, out var callable))
                        {
                            if (!callable.IsCallback || op.Arguments.Length != 1)
                                throw new GenericError("GV2082", op.Name, "Expected a bool(int) parameter and one argument.");
                            await Expect(op.Arguments[0], OpenType.Integer);
                            return OpenType.Boolean;
                        }
                        if (op.Name.Text == "Count" && !shadowsStorage("Count") && op.Arguments is [var array])
                        {
                            await Expect(array, OpenType.Array);
                            return OpenType.Integer;
                        }
                        throw new GenericError("GV2082", op.Name, "Use the callback or an unshadowed array count.");
                    case InvocationSyntax { TypeArgument: null, IsMember: false } op:
                        if (signatures.TryGetValue(op.Name.Text, out var forwarded))
                            return await Forward(f, op, forwarded, dependencies, Infer);
                        if (ScalarCall(f, op) is { } helper)
                        {
                            for (int a = 0; a < op.Arguments.Length; a++) await Expect(op.Arguments[a], helper.Inputs[a]);
                            return helper.Result;
                        }
                        if (op.Name.Text == f.TypeParameter!.Text + "[]" && op.Arguments.IsEmpty)
                            return OpenType.Array;
                        if (op.Name.Text == "int[]" && op.Arguments.IsEmpty) return OpenType.Integers;
                        if (op.Arguments.IsEmpty && ProductPort(f, op.Name) is { IsArray: true } rows)
                            return rows;
                        if (op.Name.Text is "Append" or "ReplaceAt" or "Count" && shadowsStorage(op.Name.Text))
                            throw new GenericError("GV2082", op.Name,
                                $"'{op.Name.Text}' is shadowed here. Rename the conflicting declaration to use the array operation.");
                        if (op.Name.Text == "Count" && op.Arguments is [var values])
                        {
                            await ArrayType(values);
                            return OpenType.Integer;
                        }
                        if (op.Name.Text == "Append" && op.Arguments.Length == 2 ||
                            op.Name.Text == "ReplaceAt" && op.Arguments.Length == 3)
                        {
                            var stored = await ArrayType(op.Arguments[0]);
                            if (op.Arguments.Length == 3) await Expect(op.Arguments[1], OpenType.Integer);
                            await Expect(op.Arguments[^1], stored with { IsArray = false });
                            return stored;
                        }
                        throw new GenericError("GV2082", op.Name, "Expected a typed array operation or explicit template argument.");
                    case InvocationSyntax { TypeArgument: { } args, IsMember: false } call when !callback:
                        var variable = f.TypeParameter!.Text;
                        var slot = FixedSlot.Match(variable, args.Text, f.StringAlias);
                        if (slot == null && args.Text != variable)
                            throw new GenericError("GV2082", call.Span, "Unsupported expression in open helper.");
                        dependencies.Add(new(call, slot));
                        string name = call.Name.Text;
                        if (recordTemplates.TryGetValue(name, out var template) && template.Fields.Length == call.Arguments.Length)
                        {
                            if (template.Fields.Any(p => p.IsPrivate)) CheckRepresentation(template, f, call.Name);
                            if (template.TypeParameter!.Text.Contains(',') != slot.HasValue)
                                throw new GenericError("GV2082", call.Name, "Expected the record's declared type arguments.");
                            foreach (var (i, argument) in call.Arguments.Index())
                                await Expect(argument, FieldType(template, template.Fields[i], slot));
                            return new(name, Fixed: slot);
                        }
                        if (signatures.TryGetValue(name, out var callee) && callee.Inputs.Length == call.Arguments.Length)
                        {
                            foreach (var (i, argument) in call.Arguments.Index())
                                CheckOpenArgument(argument, await Infer(argument), callee.Inputs[i], slot);
                            return BindSlot(callee.Result, slot);
                        }
                        throw new GenericError("GV2082", call.Name, "Expected a matching local template and argument count.");
                    default:
                        throw new GenericError("GV2082", node.Span, "Unsupported expression in open helper.");
                }
            }
        }
    }
}
