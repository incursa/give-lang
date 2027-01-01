// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    /// <summary>Does this standalone file require generic argument inference?
    /// Imported helpers are checked separately against the exact pinned declarations.</summary>
    public static bool UsesInferredCalls(CompilationUnitSyntax root) => UsesInferredCalls(root, null);

    internal static bool UsesInferredCalls(CompilationUnitSyntax root, GiveTemplates? imports) =>
        HasImplicitCall(root, imports, peersOnly: false);

    // A source profile describes a request to infer a visible helper's
    // arguments. It does not require a concrete substitution in advance.
    private static bool HasImplicitCall(CompilationUnitSyntax root, GiveTemplates? imports, bool peersOnly)
    {
        if (peersOnly && imports?.Scope.Peers.IsEmpty != false) return false;
        return CallScope(root, imports)?.HasImplicitCall(root, peersOnly) == true;
    }

    private static CallInference? CallScope(CompilationUnitSyntax source, GiveTemplates? imports)
    {
        if ((imports == null || imports.IsEmpty && imports.Scope.Peers.IsEmpty) &&
            !source.Functions.Any(f => f.TypeParameter != null)) return null;
        var inference = new CallInference(imports);
        if (!inference.Declare(source)) return null;
        if (imports != null)
            foreach (var library in imports.Libraries)
                if (!inference.Declare(library.Root, library.Public)) return null;
        if (inference.Helpers.Count == 0 && imports?.Scope.Peers.IsEmpty != false) return null;
        if (imports != null) inference.DeclareOrdinary(imports.Scope);
        return inference;
    }

    internal static CompilationUnitSyntax InferPrivateCalls(CompilationUnitSyntax root, GiveTemplates? imports = null) =>
        InferPrivateCalls(root, root, 0, null, imports, out _);

    internal static bool UsesInferredPeerCalls(GiveUnit file) =>
        HasImplicitCall(file.Root, file.Templates, peersOnly: true);

    // The parser and the editor keep the exact physical source. Only the copy
    // entering specialization gets type arguments. In particular, adding hidden
    // definitions to a scalar link cannot supply new evidence for a caller.
    internal static CompilationUnitSyntax InferPrivateCalls(CompilationUnitSyntax syntax, CompilationUnitSyntax source,
        int offset, IReadOnlyDictionary<string, string>? hidden, GiveTemplates? imports, out bool usedPeer)
    {
        usedPeer = false;
        if (CallScope(source, imports) is not { } inference) return syntax;
        var original = inference.Bind(source);
        usedPeer = inference.UsedPeer;
        if (ReferenceEquals(original, source)) return syntax;
        if (ReferenceEquals(syntax, source)) return original;
        // Replay by callee offset in this file, including the linker's renaming
        // of private nominal arguments. Never resolve against relocated names.
        return inference.Relocate(syntax, offset, hidden);
    }

    // Exact input evidence only. This pass does not infer a type from a
    // destination or convert an argument. All declarations and expressions
    // still pass the ordinary open and closed checks, including dormant uses.
    private sealed partial class CallInference(GiveTemplates? imports)
    {
        internal readonly Dictionary<string, FunctionSyntax> Helpers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TypeDeclarationSyntax> records = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (TypeDeclarationSyntax Type, bool Imported)> products = new(StringComparer.Ordinal);
        private readonly HashSet<string> names = new(StringComparer.Ordinal);
        private readonly HashSet<string> typeNames = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string?> locals = new(StringComparer.Ordinal);
        private readonly Dictionary<int, string> decisions = [];
        private bool replay;
        private int offset;
        private IReadOnlyDictionary<string, string>? hidden;
        private HashSet<string>? unowned;
        private HashSet<int>? unavailableCalls;

        internal bool HasImplicitCall(CompilationUnitSyntax root, bool peersOnly)
        {
            // An older dependency profile can see a record's public fields
            // without admitting the record itself as a private type argument.
            // Exclude only calls known to require that missing permission.
            if (imports != null && foreign.Count != 0)
            {
                unowned = foreign.Keys.Where(name => !imports.Scope.RetainedElements.Contains(name))
                    .ToHashSet(StringComparer.Ordinal);
                if (unowned.Count != 0) Bind(root);
            }
            foreach (var call in root.DescendantNodes().OfType<InvocationSyntax>())
            {
                if (call.IsMember || call.IsCall || call.Name.IsMissing || call.TypeArgument != null || call.MutKeyword != null ||
                    unavailableCalls?.Contains(call.Name.Span.Start) == true) continue;
                string name = call.Name.Text;
                if ((!peersOnly || !Helpers.ContainsKey(name)) && Lookup(name) != null) return true;
            }
            return false;
        }

        internal bool Declare(CompilationUnitSyntax root, ImmutableHashSet<string>? exports = null)
        {
            bool imported = exports != null;
            foreach (var type in root.Types)
            {
                string name = type.Name.Text;
                if (!names.Add(name)) return false;
                if (type.Kind != DeclarationKind.Static) typeNames.Add(name);
                if (type.Kind != DeclarationKind.Record || name == "string" || GiveTypes.ContainsKey(name)) continue;
                if (type.TypeParameter == null) records.Add(name, type);
                else products.Add(name, (type, imported));
            }
            foreach (var f in root.Functions)
            {
                if (exports != null && !exports.Contains(f.Name.Text)) continue;
                if (!names.Add(f.Name.Text)) return false;
                if (f.TypeParameter != null) Helpers.Add(f.Name.Text, f);
                else if (!imported && f.TypeParameter == null) functions.Add(f.Name.Text, f);
            }
            return true;
        }

        internal bool UsedPeer { get; private set; }

        private FunctionSyntax? Lookup(string name)
        {
            if (Helpers.TryGetValue(name, out var local)) return local;
            if (names.Contains(name)) return null;
            return imports?.Scope.Peers.GetValueOrDefault(name);
        }

        internal CompilationUnitSyntax Relocate(CompilationUnitSyntax root, int start, IReadOnlyDictionary<string, string>? labels)
        {
            replay = true;
            offset = start;
            hidden = labels;
            return Bind(root);
        }

        private string? Closed(string spelling)
        {
            if (StoredImport(spelling) != null) return spelling;
            // A function or local with a contextual primitive spelling is
            // not a type declaration. Only visible types shadow that spelling.
            if (spelling == "string" || GiveTypeNames.Extended(spelling))
                return typeNames.Contains(spelling) || imports?.Scope.ContextualTypes.Contains(spelling) == true
                    ? null : spelling == "string" ? "text" : spelling;
            if (spelling is "int" or "long" or "bool" or "text" or "bytes" or "lines")
                return names.Contains(spelling) ? null : spelling;
            return OwnedRecord(spelling) != null ? spelling : null;
        }

        private static string? Element(string? type) =>
            type != null && type.EndsWith("[]", StringComparison.Ordinal) ? type[..^2] : null;

        // Array evidence must match on both sides. Strip one layer before
        // comparing the actual and formal record names and their slots.
        private static bool MatchArray(ref string formal, ref string source)
        {
            if (Element(formal) is not { } element) return !source.EndsWith("[]", StringComparison.Ordinal);
            if (Element(source) is not { } item) return false;
            formal = element;
            source = item;
            return true;
        }

        private string? Match(FunctionSyntax helper, string?[] inputs)
        {
            if (inputs.Length != helper.ParameterTypes.Length) return null;
            string variable = helper.TypeParameter!.Text;
            if (variable.Contains(',')) return MatchPair(helper, inputs);
            string? actual = null;
            for (int i = 0; i < inputs.Length; i++)
            {
                if (inputs[i] is not { } source) return null;
                string formal = helper.ParameterTypes[i].Text;
                if (formal is "int" or "int[]" or "bool" or "text" or "string" || FixedWord(formal))
                {
                    // A field, parameter, constant or typed local still has
                    // its source spelling here. Normalize both sides and
                    // reject missing evidence for a shadowed string.
                    var expected = formal == "string" ? Closed(formal) : formal;
                    if (expected == null || expected != (source == "string" ? Closed(source) : source)) return null;
                    continue;
                }
                if (!MatchArray(ref formal, ref source)) return null;
                string? candidate;
                if (formal == variable) candidate = source;
                else
                {
                    int open = formal.IndexOf('<');
                    if (open <= 0 || !products.TryGetValue(formal[..open], out var product) ||
                        !source.StartsWith(formal[..(open + 1)], StringComparison.Ordinal) || !source.EndsWith('>')) return null;
                    string arguments = formal[(open + 1)..^1];
                    candidate = source[(open + 1)..^1];
                    if (arguments != variable)
                    {
                        if (!product.Type.TypeParameter!.Text.Contains(',') ||
                            FixedSlot.Match(variable, arguments, Closed("string") == "text") is not { } fixedSlot ||
                            ClosedPair(candidate) is not { } pair ||
                            (fixedSlot.Index == 0 ? pair.Left : pair.Right) != fixedSlot.Type) return null;
                        candidate = fixedSlot.Index == 0 ? pair.Right : pair.Left;
                    }
                }
                if (candidate == null || Closed(candidate) is not { } type || actual != null && actual != type) return null;
                actual = type;
            }
            return actual;
        }

        private string? Result(FunctionSyntax helper, string actual) =>
            helper.TypeParameter!.Text.Contains(',') ? PairMember(helper.ReturnType?.Text, helper.TypeParameter.Text, actual) :
            Closed(actual) is { } type ? Substitute(helper.ReturnType?.Text, helper.TypeParameter.Text, type) : null;

        private string? Substitute(string? result, string variable, string actual)
        {
            if (result == variable) return actual;
            if (result == variable + "[]") return actual + "[]";
            if (result is "int" or "int[]" or "bool" or "text" || FixedWord(result)) return result;
            if (result == "string") return Closed(result);
            string? row = Element(result);
            string? type = row ?? result;
            int open = type?.IndexOf('<') ?? -1;
            if (open <= 0 || !products.TryGetValue(type![..open], out var product)) return null;
            var arguments = type[(open + 1)..^1];
            if (arguments != variable)
            {
                if (!product.Type.TypeParameter!.Text.Contains(',') ||
                    FixedSlot.Match(variable, arguments, Closed("string") == "text") is not { } slot) return null;
                actual = slot.Apply(actual);
            }
            return type[..(open + 1)] + actual + (row == null ? ">" : ">[]");
        }

        private string? Field(string? owner, string name)
        {
            if (owner == null) return null;
            if (OwnedRecord(owner) is { } record)
                return record.Fields.FirstOrDefault(f => f.Name.Text == name)?.Type.Text;
            // Imported field visibility still belongs to the declaring unit.
            if (foreign.TryGetValue(owner, out var match) && match != null)
            {
                string? value = match.Fields.FirstOrDefault(f => !f.IsPrivate && f.Name.Text == name)?.Type.Text;
                return ExportedValue(value);
            }
            int open = owner.IndexOf('<');
            if (open <= 0 || !owner.EndsWith('>') || !products.TryGetValue(owner[..open], out var product)) return null;
            var member = product.Type.Fields.FirstOrDefault(f => f.Name.Text == name);
            if (member == null || product.Imported && member.IsPrivate) return null;
            string variables = product.Type.TypeParameter!.Text, arguments = owner[(open + 1)..^1];
            if (variables.Contains(','))
                return PairMember(member.Type.Text, variables, arguments);
            return Closed(arguments) is { } actual ? Substitute(member.Type.Text, variables, actual) : null;
        }

        private string? Reference(ReferenceSyntax r)
        {
            if (!locals.TryGetValue(r.Name.Text, out var type)) type = OrdinaryResult(r.Name.Text, null);
            if (r.Port != null) return Field(type, r.Port.Text);
            return r.Name.Text is "true" or "false" ? "bool" : type;
        }

        private TypeDeclarationSyntax? Union(string name) =>
            (OwnedRecord(name) ?? foreign.GetValueOrDefault(name)) is { IsUnion: true } type ? type : null;

        private async Traversal<(InvocationSyntax Node, string? Type)> Call(InvocationSyntax call)
        {
            string? result = null;
            string name = call.Name.Text;
            bool plain = !call.IsCall && !call.IsMember && call.MutKeyword == null && !call.Name.IsMissing;
            bool known = plain && !replay && !locals.ContainsKey(name);
            var helper = known ? Lookup(name) : null;
            var types = known && (helper != null || name is "Append" or "ReplaceAt" or "Require")
                ? new string?[call.Arguments.Length] : null;
            ImmutableArray<ArgumentSyntax>.Builder? arguments = null;
            for (int i = 0; i < call.Arguments.Length; i++)
            {
                var arg = call.Arguments[i];
                var (update, type) = await Argument(arg);
                if (types != null) types[i] = type;
                if (!ReferenceEquals(update, arg)) (arguments ??= call.Arguments.ToBuilder())[i] = update;
            }
            if (arguments != null) call = call with { Arguments = arguments.ToImmutable() };
            if (projectNames) return (NamedOperands(call), null);
            if (!plain)
            {
                if (!replay && call.IsMember && call.TypeArgument == null &&
                    call.Arguments is [ReferenceSyntax { Port: null } owner, ..] &&
                    !locals.ContainsKey(owner.Name.Text) && Union(owner.Name.Text) is { } union &&
                    union.Cases.Any(c => c.Name.Text == name && c.Parameters.Length == call.Arguments.Length - 1))
                    result = owner.Name.Text;
                return (call, result);
            }

            string? actual;
            if (replay)
            {
                if (call.TypeArgument != null || !decisions.TryGetValue(call.Name.Span.Start - offset, out actual)) return (call, result);
            }
            else if (helper != null)
            {
                if (call.TypeArgument != null)
                {
                    result = Result(helper, call.TypeArgument.Text);
                    return (call, result);
                }
                if (unowned != null && types!.Any(type => type != null && GiveTemplates.ContainsRow(type, unowned)))
                {
                    (unavailableCalls ??= []).Add(call.Name.Span.Start);
                    return (call, result);
                }
                actual = Match(helper, types!);
                if (actual == null) return (call, result);
                UsedPeer |= !Helpers.ContainsKey(name);
                decisions[call.Name.Span.Start] = actual;
                result = Result(helper, actual);
            }
            else
            {
                if (!known) return (call, result);
                if (call.TypeArgument is { } argument && products.ContainsKey(name)) result = name + "<" + argument.Text + ">";
                else if (call.TypeArgument == null)
                {
                    if (OwnedRecord(name) != null || StoredImport(name)?.Fields.Length == call.Arguments.Length ||
                        (unowned?.Contains(name) == true && foreign[name]?.Fields.Length == call.Arguments.Length) ||
                        call.Arguments.IsEmpty && Element(name) != null) result = name;
                    else if (!names.Contains(name) && types is [var array, ..] && Element(array) != null &&
                        (name == "Append" && types.Length == 2 || name == "ReplaceAt" && types.Length == 3)) result = array;
                    // Require returns its second operand unchanged after checking
                    // its guard. Do not evaluate the guard or unwrap the call.
                    else if (name == "Require" && types is [_, var payload] &&
                        !names.Contains(name) && !functions.ContainsKey(name) && !foreign.ContainsKey(name))
                        result = payload;
                    else result = OrdinaryResult(name, call.Arguments.Length);
                }
                return (call, result);
            }
            string label = RelocatedArgument(actual);
            return (call with
            {
                TypeArgument = new(TokenKind.Identifier, label, call.Name.Span, []),
                InferredArgument = actual
            }, result);
        }
    }
}
