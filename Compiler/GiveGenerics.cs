// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // Recognize only a single guard followed immediately by its fallback.
    // Pair helpers and array predicates already check statements in their
    // own right. Preserve their original bodies and emitted plans.
    internal static bool TryGenericGuardTail(FunctionSyntax f,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ConditionalReturnSyntax? choice)
    {
        choice = null;
        if (f.TypeParameter is not { } variable || variable.Text.Contains(',') ||
            CompilationUnitSyntax.ArrayPredicate(f) ||
            f.Body is not [BlockSyntax body] ||
            body.Statements is not [BranchSyntax { Else: null } guard, TransferSyntax tail] ||
            guard.Then.Statements is not [TransferSyntax { Kind: Transfer.Return, Value: { } yes }] ||
            tail is not { Kind: Transfer.Return, Value: { } no })
            return false;

        static ReturnArmSyntax Arm(ExpressionSyntax value, TextSpan span) =>
            value is ReferenceExpressionSyntax reference
                ? new([], reference.Reference, null, span)
                : new([], null, value, span);

        choice = new(guard.Condition, Arm(yes, guard.Then.Span) with
            { IsShorthand = guard.Then.Name.Kind == TokenKind.Return },
            Arm(no, tail.Span), TextSpan.FromBounds(guard.Span.Start, tail.Span.End));
        return true;
    }

    private sealed partial class Analysis
    {
        // A closed definition is just a private helper. Dotted keys cannot be
        // spelled as free identifiers. A type cannot own the same name.
        private readonly HashSet<string> genericNames = new(StringComparer.Ordinal);
        private bool stringRecord;
        // Read the argument in the caller's lexical type space. A linked
        // sibling may declare a distinct record with the same spelling.
        private static string ClosedName(string name, string type) =>
            type.Contains(',') ? name + ".of2_" + PairLabel(ArgumentsOf(type)) :
                name + ".of_" + GiveTypeNames.Spelling(type);

        private string? ResolveHelper(InvocationSyntax call, FunctionSyntax caller)
        {
            string name = call.Name.Text;
            if (call.TypeArgument is { } argument)
            {
                var forwarded = caller.ForwardedArguments?.GetValueOrDefault(argument.Span.Start) ?? caller.ClosedType;
                if (recordTemplates.ContainsKey(name))
                {
                    if (forwarded is { } actual)
                    {
                        if (generatedRecords.TryGetValue((name, actual), out var product)) return product;
                    }
                    else if (closedRecords.TryGetValue($"{name}<{argument.Text}>", out var product)) return product;
                }
                if (genericNames.Contains(name)) return ClosedName(name, forwarded ?? ClosedArgument(argument, caller));
                Error("GV2084", call.Name.Span, "Expected a private generic declaration.");
                return null;
            }
            if (call.IsMember || !genericNames.Contains(name) && !recordTemplates.ContainsKey(name)) return name;
            Error("GV2084", call.Name.Span, $"Supply the type argument to '{name}' explicitly.");
            return null;
        }

        private string ClosedArgument(SyntaxToken argument, FunctionSyntax caller)
        {
            if (ArgumentsOf(argument.Text) is [var left, var right])
                return ClosedArgument(argument with { Text = left }, caller) + "," +
                    ClosedArgument(argument with { Text = right }, caller);
            if (closedRecords.TryGetValue(argument.Text, out var product)) return product;
            if (argument.Text == "string" && (caller.StringAlias || !stringRecord)) return "text";
            return GiveTypeNames.Protect(argument, caller.PrimitiveAliases).Text;
        }

        private sealed class GenericError(string code, TextSpan at, string message) : Exception(message)
        {
            public Diagnostic Issue { get; } = new(code, message, at);
            public GenericError(string code, SyntaxToken token, string message) : this(code, token.Span, message) { }
        }

        private CompilationUnitSyntax CloseGenerics(CompilationUnitSyntax root, string? owner = null)
        {
            if (root.UsesGenericPairs && (OriginalLayout || textMode != GiveTextMode.Inline))
            {
                Error("GV2085", root.Span, "Two-parameter templates require current Give with inline text.");
                return root;
            }
            root = CloseRecords(root, owner);
            if (errors.Count != 0 || !root.UsesClosedGenerics) return root;
            try { return Specialize(root, owner); }
            catch (GenericError e) { errors.Add(e.Issue); return root; }
        }

        private CompilationUnitSyntax Specialize(CompilationUnitSyntax root, string? owner,
            Func<string, string, SyntaxToken, string>? apply = null)
        {
            var templates = new Dictionary<string, FunctionSyntax>(StringComparer.Ordinal);
            var types = root.Types.Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
            var concrete = root.Types.Where(t => t.Kind == DeclarationKind.Record)
                .Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
            var reserved = root.Functions.Where(f => f.TypeParameter == null).Select(f => f.Name.Text)
                .Concat(root.Types.SelectMany(t => t.Methods.Select(m => m.Signature.Name.Text)))
                .ToHashSet(StringComparer.Ordinal);
            bool Conflict(string name) => recordTemplates.ContainsKey(name) || reserved.Contains(name) || functions.ContainsKey(name) ||
                types.Contains(name) || importedNames.Contains(name) || IsOperation(name) || name is "main" or "Self" or "string" or "value" or
                "add" or "check" or "opaque" or "fail" or "read" or "write" || GiveTypes.ContainsKey(name);

            concrete.UnionWith(importedElements);
            // Consult declarations in the caller's type space before closing
            // the helper. Layout strings and inferred scalar ports confer nothing.
            var declarations = new Dictionary<string, TypeDeclarationSyntax>(StringComparer.Ordinal);
            foreach (var type in root.Types)
                if (type.EqualityField != null) declarations.TryAdd(type.Name.Text, type);
            if (importedRecordTypes != null)
                foreach (var (name, export) in importedRecordTypes)
                    if (export.Type.EqualityField != null) declarations.TryAdd(name, export.Type);
            stringRecord = GiveTypeNames.DeclaresString(root) || records.ContainsKey("string") ||
                importedElements.Contains("string");
            foreach (var f in root.Functions)
            {
                if (f.TypeParameter == null)
                {
                    if ((templateOwner || templateScope.OwnerOf(f.Name.Text) != null) &&
                        !scalarHelpers.TryAdd(f.Name.Text, ScalarSignature(f)))
                        throw new GenericError("GV2085", f.Name, "Duplicate private helper.");
                    continue;
                }
                if (f.MutKeyword != null || f.DescendantNodes().OfType<InvocationSyntax>().Any(c => c.MutKeyword != null))
                    throw new GenericError("GV2093", f.Name, "Writable arguments require a concrete helper.");
                if (OriginalLayout)
                    throw new GenericError("GV2085", f.Name, "Generic helpers require current Give lowering.");
                // Project the binding copy only. Both arms still go through
                // open type and dependency checks, even for uncalled helpers.
                var template = TryGenericGuardTail(f, out var choice)
                    ? f with { Body = [], ConditionalReturn = choice } : f;
                if (Conflict(f.Name.Text) || !templates.TryAdd(f.Name.Text, template))
                    throw new GenericError("GV2085", f.Name, "Conflicting or reserved generic helper name.");
                genericNames.Add(f.Name.Text);
            }

            // Check *all* bodies while the variable is abstract. No concrete
            // representation, witness, host or overload is available here.
            var edges = new Dictionary<string, List<OpenCall>>(StringComparer.Ordinal);
            var signatures = new Dictionary<string, OpenSignature>(StringComparer.Ordinal);
            var obligations = new Dictionary<string, OpenUse[]>(StringComparer.Ordinal);
            foreach (var (name, f) in templates)
            {
                var variable = f.TypeParameter!;
                var variables = ArgumentsOf(variable.Text);
                if (variables.Any(v => Conflict(v) || genericNames.Contains(v)) || f.SerialKeyword != null ||
                    f.Requires != null || f.Ensures != null || (variables.Length == 1 && !f.Body.IsEmpty &&
                        !CompilationUnitSyntax.ArrayPredicate(f) && !UsesGenericForeach(f) && !UsesGenericStatements(f)))
                    throw new GenericError("GV2085", variable, "Use fresh type parameters and a supported generic body.");
                var parameters = new HashSet<string>(StringComparer.Ordinal);
                foreach (var parameter in f.Parameters)
                {
                    string id = parameter.Text;
                    if (variables.Contains(id) || types.Contains(id) || genericNames.Contains(id) || reserved.Contains(id) ||
                        functions.ContainsKey(id) || importedNames.Contains(id) || IsOperation(id) || id.Length > MaxPublicNameLength ||
                        recordTemplates.ContainsKey(id) || !parameters.Add(id))
                        throw new GenericError("GV2085", parameter, "Repeated or reserved parameter.");
                }
                if (variables.Length == 2 || !f.Body.IsEmpty)
                {
                    foreach (var local in f.DescendantNodes().OfType<StatementSyntax>())
                    {
                        if (local is not (LetSyntax or RepeatSyntax or LoopSyntax)) continue;
                        string id = local.Name.Text;
                        if (variables.Contains(id) || genericNames.Contains(id) || reserved.Contains(id) ||
                            functions.ContainsKey(id) || importedNames.Contains(id) || recordTemplates.ContainsKey(id) ||
                            types.Contains(id) || IsOperation(id))
                            throw new GenericError("GV2082", local.Name, "Reserved or conflicting local in an open helper.");
                    }
                }
                var ports = OpenPorts(f);
                foreach (var shape in ports.Inputs.Append(ports.Result))
                    if (shape.Product != null && recordTemplates[shape.Product].TypeParameter!.Text.Contains(',') !=
                        (shape.Fixed != null || variable.Text.Contains(',')))
                        throw new GenericError("GV2085", variable, "The open record needs the same number of type parameters.");
                signatures.Add(name, ports);
            }
            foreach (var (name, f) in templates)
            {
                edges[name] = [];
                // A library has already resolved these operations at its declaration
                // site. A local helper must not silently bypass a same-scope name.
                bool ShadowsStorage(string op) => !templateScope.Helpers.Contains(name) &&
                    !(f.PackageOrigin is GiveModule.LinkOrigin origin && origin.Foreign(op)) &&
                    (reserved.Contains(op) || types.Contains(op) || importedNames.Contains(op) ||
                     functions.ContainsKey(op) || genericNames.Contains(op) || recordTemplates.ContainsKey(op));
                obligations[name] = new OpenUse[ArgumentsOf(f.TypeParameter!.Text).Length];
                if (f.TypeParameter!.Text.Contains(','))
                    CheckOpenPairBody(f, signatures, edges[name], ShadowsStorage, obligations[name], concrete);
                else CheckOpenBody(f, signatures, edges[name], ShadowsStorage, obligations[name], concrete);
                foreach (var edge in edges[name])
                {
                    if (edge.Syntax.InferredArgument != null && recordFileStarts != null &&
                        RecordFile(edge.Name.Span) != RecordFile(templates[edge.Name.Text].Name.Span) &&
                        templateScope.FileSignature(templates[edge.Name.Text], privateRows))
                        throw new GenericError("GV2084", edge.Name,
                            "A private record application on a signature requires its declaring file.");
                    var parameters = recordTemplates.TryGetValue(edge.Name.Text, out var t)
                        ? t.TypeParameter : templates[edge.Name.Text].TypeParameter;
                    if (parameters!.Text.Contains(',') != (edge.Fixed != null || f.TypeParameter.Text.Contains(',')))
                        throw new GenericError("GV2082", edge.Name, "Open forwarding requires the same type parameters.");
                }
            }

            // Only a back edge on the current path denotes recursion. Resolve
            // each helper once, then propagate its requirements to all callers,
            // including callers in disconnected components.
            var done = new HashSet<string>(StringComparer.Ordinal);
            var active = new HashSet<string>(StringComparer.Ordinal);
            async Traversal<OpenUse[]> Visit(SyntaxToken token)
            {
                var caller = obligations[token.Text];
                if (done.Contains(token.Text)) return caller;
                if (!active.Add(token.Text))
                    throw new GenericError("GV2083", token, $"Recursive generic call to '{token.Text}'.");
                foreach (var call in edges[token.Text])
                {
                    if (!templates.ContainsKey(call.Name.Text)) continue;
                    var needed = await Visit(call.Name);
                    if (call.Fixed is { } slot)
                    {
                        // Check fixed requirements even if no caller ever
                        // instantiates this helper. Only the other slot
                        // can impose a requirement on the caller.
                        CheckUses(needed[slot.Index], slot.Type, false, call.Syntax.TypeArgument!);
                        caller[0] |= needed[1 - slot.Index];
                    }
                    else
                        for (int i = 0; i < caller.Length; i++) caller[i] |= needed[i];
                }
                if (signatures[token.Text].NeedsEquality && (caller[0] & OpenUse.Equality) == 0)
                    throw new GenericError("GV2085", templates[token.Text].Name,
                        "A predicate without storage or metadata must compare values of its type parameter.");
                active.Remove(token.Text);
                done.Add(token.Text);
                return caller;
            }
            foreach (var f in templates.Values) Visit(f.Name).Run();

            var ordinary = root with { Functions = [.. root.Functions.Where(f => f.TypeParameter == null)] };
            var closed = new Dictionary<string, FunctionSyntax>(StringComparer.Ordinal);
            var labels = reserved.Concat(types).Concat(genericNames).ToHashSet(StringComparer.Ordinal);
            bool bindingCalls = false;
            foreach (var caller in ordinary.DescendantNodes().OfType<FunctionSyntax>())
            foreach (var call in caller.DescendantNodes().OfType<InvocationSyntax>())
            {
                if (call.TypeArgument is not { } argument || recordTemplates.ContainsKey(call.Name.Text)) continue;
                string actual = ClosedArgument(argument, caller);
                foreach (var part in ArgumentsOf(actual))
                {
                    if (importedElements.Contains(part)) UsesImportedElements = true;
                    if (!concrete.Contains(part) && (records.ContainsKey(part) ||
                        !GiveTypes.TryGetValue(GiveTypeNames.Spelling(part), out var kind) || !OwnedScalar(kind)))
                        throw new GenericError("GV2084", argument, "Expected an owned scalar or local concrete record.");
                }
                Add(call, actual, argument).Run();
                if (call.InferredArgument != null)
                    (inferredArguments ??= [])[call.Name.Span] = call.InferredArgument;
            }
            if (layoutRequests != null)
                foreach (var request in layoutRequests.Values)
                    Add(request, request.TypeArgument!.Text, request.TypeArgument).Run();
            foreach (var (name, fn) in closed)
                if (fn.ParameterTypes.Any(p => p.Text == "bool(int)")) callbacks.Add(name, fn);
            bindingCalls = true;
            if (textMode == GiveTextMode.Inline && !OriginalLayout)
                closeFromArguments = CloseFromArguments;
            return ordinary with
            {
                Functions = ordinary.Functions.AddRange(closed.Values.Where(f => !callbacks.ContainsKey(f.Name.Text)))
            };

            string? CloseFromArguments(InvocationSyntax call, FunctionSyntax caller, Value[] inputs)
            {
                if (!templates.TryGetValue(call.Name.Text, out var template)) return null;
                // The open check already proved this edge and propagated its
                // obligations. Use this caller's substitution, even when the
                // same source occurrence is instantiated at several types.
                if (caller.ForwardedArguments?.TryGetValue(call.Name.Span.Start, out var forwarded) == true)
                    return ClosedName(call.Name.Text, forwarded);
                if (recordFileStarts != null && RecordFile(call.Name.Span) != RecordFile(template.Name.Span) &&
                    templateScope.FileSignature(template, privateRows)) return null;
                int arity = ArgumentsOf(template.TypeParameter!.Text).Length;
                var actual = MatchBoundInputs(call.Name, signatures[call.Name.Text], arity, inputs);
                if (actual == null) return null;
                foreach (var part in ArgumentsOf(actual))
                {
                    if (records.TryGetValue(part, out var nominal) &&
                        (!ReferenceEquals(caller.PackageOrigin, nominal.PackageOrigin) ||
                         ForeignRecord(call.Name.Span, nominal.Name.Span))) return null;
                    if (importedElements.Contains(part)) UsesImportedElements = true;
                    if (!concrete.Contains(part) && !appliedRecords.ContainsKey(part) && (records.ContainsKey(part) ||
                        !GiveTypes.TryGetValue(GiveTypeNames.Spelling(part), out var kind) || !OwnedScalar(kind)))
                        return null;
                }
                int count = closed.Count;
                var argument = new SyntaxToken(TokenKind.Identifier, actual, call.Name.Span, []);
                if (layoutRequests != null && collectingWrites != null && !closed.ContainsKey(ClosedName(call.Name.Text, actual)))
                {
                    layoutRequests.TryAdd(ClosedName(call.Name.Text, actual), call with { TypeArgument = argument });
                    return null;
                }
                string closedName;
                try { closedName = Add(call with { TypeArgument = argument }, actual, argument).Run(); }
                catch (GenericError e) { errors.Add(e.Issue); return null; }
                // Register the entire newly reachable set before binding any
                // of it. A forward reference sees the same signatures as a
                // previously requested or explicitly supplied specialization.
                foreach (var (id, syntax) in closed.Skip(count))
                {
                    if (syntax.ParameterTypes.Any(t => t.Text == "bool(int)"))
                    {
                        callbacks.Add(id, syntax);
                        continue;
                    }
                    var d = new Definition(syntax, TypeOf(syntax.ReturnType!), syntax.ParameterTypes.Select(TypeOf).ToArray());
                    functions.Add(id, d);
                    inferredDefinitions.Add(d);
                }
                (inferredArguments ??= [])[call.Name.Span] = string.Join(",", ArgumentsOf(actual).Select(DisplayRecord));
                return closedName;
            }

            async Traversal<string> Add(InvocationSyntax call, string actual, SyntaxToken origin)
            {
                string id = ClosedName(call.Name.Text, actual);
                if (closed.ContainsKey(id)) return id;
                if (!templates.TryGetValue(call.Name.Text, out var f))
                    throw new GenericError("GV2084", call.Name, "Missing private generic declaration.");
                CheckArity(actual, f.TypeParameter!, call.TypeArgument!);
                var actuals = ArgumentsOf(actual);
                foreach (var (i, part) in actuals.Index())
                    CheckUses(obligations[call.Name.Text][i], part, concrete.Contains(part) || appliedRecords.ContainsKey(part), call.TypeArgument!,
                        declarations.GetValueOrDefault(part));
                // A qualified Id.of_int would collide with a legal function
                // of_int in namespace Demo.Id. Reserve an opaque single
                // segment before binding any build-time call graph.
                string stem = id.Replace('.', '_');
                string label = stem;
                for (int n = 1; !labels.Add(label); n++)
                    label = stem + "_" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (label.Length + (owner ?? buildOwner).Length + 1 > MaxPublicNameLength)
                    throw new GenericError("GV2084", call.Name, "The closed helper exceeds the qualified name length limit.");
                var signature = signatures[call.Name.Text];
                // The open declaration provides the representation. Its caller
                // owns the concrete argument, including through forwarding.
                string Product(string name, SyntaxToken at, string? element = null)
                {
                    string type = element ?? actual;
                    var site = templateScope.Helpers.Contains(call.Name.Text) && ForeignRecord(origin.Span, at.Span)
                        ? origin : at;
                    // Once the type environment is frozen, a use can only
                    // request a layout the declaration phase registered.
                    if (bindingCalls && !(name == "[]" ? arrayByElement.ContainsKey(type) :
                        generatedRecords.ContainsKey((name, type))))
                        throw new GenericError("GV2084", origin, "No matching closed layout for this private call.");
                    return apply?.Invoke(name, type, site) ??
                        throw new GenericError("GV2084", at, "Missing local record template.");
                }
                SyntaxToken Substitute(SyntaxToken type, OpenType shape)
                {
                    if (shape.Primitive != null)
                        return shape.IsArray ? type with { Text = Product("[]", type, "int") } : type;
                    string element = shape.Product is { } product
                        ? Product(product, type, shape.Fixed?.Apply(actual))
                        : actuals[Math.Max(0, shape.Parameter - 1)];
                    return type with { Text = shape.IsArray ? Product("[]", type, element) : element };
                }
                // Resolve local annotations and empty-array constructors once
                // per specialization. Their syntax spans are shared by all callers.
                OpenType Port(SyntaxToken token) => actuals.Length == 1
                    ? UnaryPort(f, token) : PairPort(f, PairVariables(f), token);
                Dictionary<int, SyntaxToken>? localPorts = null;
                foreach (var local in f.DescendantNodes().OfType<LetSyntax>())
                    if (local.DeclaredType is { } type)
                        (localPorts ??= []).Add(type.Span.Start, Substitute(type, Port(type)));
                Dictionary<int, string>? forwarded = null;
                foreach (var edge in edges[call.Name.Text])
                    if (edge.Fixed != null || edge.Syntax.InferredArgument != null)
                        (forwarded ??= []).TryAdd(edge.Syntax.TypeArgument!.Span.Start, edge.Fixed?.Apply(actual) ?? actual);
                var result = Substitute(f.ReturnType!, signature.Result);
                ImmutableArray<SyntaxToken> ports = [.. f.ParameterTypes.Select((p, i) => Substitute(p, signature.Inputs[i]))];
                foreach (var op in f.DescendantNodes().OfType<InvocationSyntax>())
                    if (op.Name.Text.EndsWith("[]", StringComparison.Ordinal))
                        (localPorts ??= [])[op.Name.Span.Start] = Substitute(op.Name, Port(op.Name));
                closed.Add(id, InferredItem(f) with
                {
                    Name = f.Name with { Text = id }, TypeParameter = null, ClosedType = actual, ClosedLabel = label,
                    LocalPorts = localPorts, ForwardedArguments = forwarded,
                    TemplateOwner = templateScope.OwnerOf(call.Name.Text),
                    ReturnType = result, ParameterTypes = ports
                });
                foreach (var next in edges[call.Name.Text])
                {
                    string argument = next.Fixed == null ? actual : forwarded![next.Syntax.TypeArgument!.Span.Start];
                    if (recordTemplates.ContainsKey(next.Name.Text)) Product(next.Name.Text, next.Name, argument);
                    else await Add(next.Syntax, argument, origin);
                }
                return id;
            }
        }
    }
}
