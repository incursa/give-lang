// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    private readonly string uri;
    private readonly int version;
    private readonly SemanticModel? model;
    private readonly DataGraph? dataGraph;
    private readonly ImmutableArray<Diagnostic> diagnostics;
    // A package can supply a context-sensitive parse. Keep the original
    // input separate so a failed edit cannot retain imported syntax.
    internal SyntaxTree InputTree { get; }
    internal SyntaxTree Tree { get; private init; }
    private bool IsTextProfile => model is null;
    private bool IsDataProfile { get; }

    public string? Manifest { get; }
    private readonly PackageSession? package;
    private bool IsGive { get; }
    internal const string DraftRunMessage = "Use Create or Save as Give Project, then Run Give. Select Integer explicitly to run a legacy program.";
    internal SourceText Source => Tree.SourceText;
    internal Document InPackage(PackageSession? session) => new(uri, version, Source.Text, Selection, Manifest, session,
        inputTree: IsGive ? InputTree : null);
    public string Selection { get; }
    public Document Select(string selection) => new(uri, version, Tree.SourceText.Text, selection, Manifest);
    public Document WithManifest(string? manifest) => new(uri, version, Tree.SourceText.Text, Selection, manifest);

    public Document(string uri, int version, string text, string selection = "auto", string? manifest = null,
        PackageSession? package = null, bool checkFrozen = false, SyntaxTree? inputTree = null)
    {
        this.uri = uri;
        this.version = version;
        Selection = selection;
        Manifest = manifest;
        this.package = package;
        // Give drafts use the same syntax and diagnostics as an attached
        // project. Only a version-matched project can describe a Run entry.
        Uri.TryCreate(uri, UriKind.Absolute, out var file);
        var local = file is { IsFile: true, IsUnc: false } && Path.GetExtension(file.LocalPath) is ".gv" or ".give";
        var untitled = file?.Scheme == "untitled" && !file.AbsolutePath.EndsWith(".msf", StringComparison.OrdinalIgnoreCase);
        IsGive = selection == "auto" && (manifest != null || package != null || local || untitled);
        if (inputTree != null && (inputTree.SourceText.Path != uri || inputTree.SourceText.Text != text))
            throw new ArgumentException("The syntax tree must match the document.", nameof(inputTree));
        Tree = InputTree = inputTree ?? (IsGive ? SyntaxTree.ParseGiveText(new(text, uri)) : SyntaxTree.ParseText(text, uri));
        if (package != null)
        {
            Profile = "give-package";
            diagnostics = [];
            return;
        }
        if (IsGive)
        {
            if (local && text.Contains("Frozen", StringComparison.Ordinal))
            {
                IsFrozenCollection = DataCompiler.IsCollectionSource(Tree);
                IsFrozen = IsFrozenCollection || DataCompiler.IsFrozenSource(Tree);
            }
            Profile = IsFrozen ? "give-frozen" : manifest != null ? "give" : "give-draft";
            diagnostics = Profile == "give-draft" && string.IsNullOrWhiteSpace(text) ? [] : BindProject(checkFrozen);
            return;
        }
        var bound = SourceProfile.Analyze(Tree, selection);
        model = bound.IntegerModel;
        dataGraph = bound.Data;
        IsDataProfile = bound.DataEditing;
        diagnostics = bound.Diagnostics;
        Profile = bound.Execution;
    }

    private EditorModel? editor;
    private EditorModel Editor => editor ??= EditorModel.Create(Tree);
    private SymbolInfo? SymbolAt(int offset)
    {
        if (IsGive && !Tree.Root.Types.IsEmpty && Tree.FindToken(offset) is { Kind: TokenKind.Identifier } token &&
            token.Span.Start <= offset && KeyAt(token.Span) is { } clause)
            return token.Span == clause.Argument.Span && KeyField(clause) is { } field
                ? new(field.Name.Text, SymbolKind.Field, field.Name.Span) : null;
        if (IsGive && TryFoldStep(offset, out var step)) return step;
        if (IsGive && (UpdateSymbol(offset) ?? GenericSymbolAt(offset) ?? ArraySymbolAt(offset)) is { } generic) return generic;
        if (IsDataProfile && ReadArgument(Tree.FindToken(offset)) != null) return null;
        var symbol = model is { Diagnostics.IsEmpty: true } ? model.GetSymbolInfo(offset) : Editor.GetSymbolInfo(offset);
        return IsGive && ConflictingPairUse(offset, symbol) ? null : symbol;
    }

    private int Offset(JsonElement position) => Tree.SourceText.GetOffset(
        position.GetProperty("line").GetInt32(), position.GetProperty("character").GetInt32());

    private EmitResult? emission;
    private Dictionary<string, FunctionEffectSummary>? effects;
    public int Version => version;
    public string Profile { get; }

    private object Position(int offset)
    {
        var (line, character) = Tree.SourceText.GetLinePosition(offset);
        return new { line, character };
    }

    private object Range(TextSpan span) => new { start = Position(span.Start), end = Position(span.End) };

    public IEnumerable<object> Diagnostics()
    {
        if (package?.Problem(uri) is { } problem)
            yield return new { range = Range(problem.Span), severity = 1, problem.Code, source = "Give", problem.Message };
        foreach (var d in diagnostics.Take(100))
        {
            // Report unfinished input at the insertion point without painting completed
            // code red. These diagnostics still prevent execution and effect analysis.
            bool unfinished = d.Span.Length == 0 && d.Span.Start == Tree.SourceText.Text.Length &&
                d.Code.StartsWith("MS2", StringComparison.Ordinal);
            yield return new { range = Range(d.Span), severity = unfinished || d.Code is "MS3003" or "GVFROZENCHECK" ? 3 : 1,
                d.Code, source = IsGive ? "Give" : "MonadSharp", message = DiagnosticMessage(d) };
        }
        if (diagnostics.Length > 100)
            yield return new { range = Range(new TextSpan(0, 0)), severity = 3, source = "MonadSharp",
                message = $"Showing 100 of {diagnostics.Length} diagnostics." };
    }

    public object? Lookup(JsonElement position, bool definition)
    {
        int offset = Offset(position);
        if (ProofSite(offset)) return ProofLookup(offset, definition);
        var symbol = SymbolAt(offset);
        var token = Tree.FindToken(offset);
        if (IsGive && token.Kind != TokenKind.Identifier && offset >= token.Span.Start &&
            CompoundLookup(token, definition) is { } updateOperator) return updateOperator;
        if (IsGive && token.Kind is TokenKind.Plus or TokenKind.Slash &&
            offset >= token.Span.Start && offset < token.Span.End && SelectionAt(token.Span) is { } choice)
            return definition ? OperatorDefinition(choice) : Hover(token,
                $"Give · {choice.Signature} · checked, exact operands, no conversions");
        if (IsGive && token.Kind == TokenKind.Identifier && token.Span.Start <= offset && offset < token.Span.End)
        {
            if (AlternativeLookup(token, definition) is { } alternative) return alternative;
            if (CaseLabel(token)) return null;
            if (definition && RejectedCall(token)) return null;
            if (KeyAt(token.Span) is { } clause) return KeyLookup(clause, token, definition);
            if (UpdateLookup(token, definition) is { } update) return update;
            if (SourceCall(token) is { } site)
                return site.Symbol is not { } target ? null : definition
                    ? GiveLocation(target.Document, target.Declaration.Name)
                    : Hover(token, CallDescription(target.Declaration, site.Syntax));
            if (VerifiedGive && Tree.FindNode(offset) is FunctionSyntax method && method.Name.Span == token.Span &&
                method.OperatorToken == null && Receiver(offset) != null)
                return definition ? GiveLocation(Source, method.Name) : Hover(token, "Give · " + MemberSignature(method).Label);
            if (GiveSelector(token, definition) is { } selector) return selector;
            if (definition && symbol == null && FrozenProducerDefinition(token) is { } producer) return producer;
            if (symbol == null && Tree.FindNode(offset) is ReferenceSyntax { Port: not null } reference &&
                reference.Name.Span == token.Span && RecordConstant(token.Text) is { } constant)
                return definition ? GiveLocation(constant.Source, constant.Declaration.Name) :
                    Hover(token, ConstantDescription(constant.Source.Path, constant.Declaration));
            if (symbol == null && package?.Valid == true && ImportAt(token, definition) is { } imported)
                return imported;
        }
        if (definition) return symbol is null ? null : new { uri, range = Range(symbol.Definition) };
        if (offset < token.Span.Start || offset >= token.Span.End) return null;
        if (IsGive)
            return GiveDescription(token, symbol) is { } description ? Hover(token, description) : null;
        if (IsTextProfile)
            return TextDescription(token, symbol) is { } hint ? Hover(token, hint) : null;
        var lines = new List<string>();
        if (token.Kind == TokenKind.Serial)
            lines.Add("serial · Each sibling waits for prior siblings to succeed. Skipped work is neutral.");
        else if (symbol != null)
        {
            lines.Add($"{symbol.Kind} {symbol.Name}");
            if (symbol.Kind == SymbolKind.Type && DescribeType(symbol.Name) is { } description)
                lines.Add(description);
            if (symbol.Kind == SymbolKind.Field && Tree.FindNode(symbol.Definition.Start) is FieldSyntax field)
                lines.Add($"Read-only field of type {field.Type.Text}");
            if (symbol.Kind == SymbolKind.Function && Tree.FindNode(symbol.Definition.Start) is FunctionSyntax fn)
            {
                if (!diagnostics.IsEmpty && Tree.FindNode(offset) is InvocationSyntax call &&
                    diagnostics.Any(d => d.Span.Start >= call.Span.Start && d.Span.Start < call.Span.End))
                    return null;
                lines.Add(SignatureFor(fn).Label);
                for (int i = 0; i < fn.ParameterTypes.Length && i < fn.Parameters.Length; i++)
                {
                    var type = fn.ParameterTypes[i];
                    if (DescribeType(type.Text) is { } rule)
                        lines.Add($"{fn.Parameters[i].Text} · {rule}");
                }
                if (diagnostics.IsEmpty)
                {
                    effects ??= EffectAnalysis.Analyze(Binder.Bind(Tree.Root).Source!).ToDictionary(f => f.Function);
                    var info = effects[symbol.Name];
                    lines.Add(info.Serial ? "Serial body · prior sibling success required" :
                        "Default body · independent work may overlap");
                    if (info.MayRead.Length > 0) lines.Add("May read " + string.Join(", ", info.MayRead));
                    if (info.MayWrite.Length > 0) lines.Add("May write " + string.Join(", ", info.MayWrite));
                    if (info.Opaque) lines.Add("Unknown effects on any resource");
                    if (info.MayFail) lines.Add("May fail");
                }
            }
        }
        else if (DescribeHostResource(token) is { } resource)
            lines.Add(resource);
        else return null;
        var caller = Tree.Root.Functions.FirstOrDefault(f => f.Span.Start <= offset && offset < f.Span.End);
        if (caller?.SerialKeyword != null && caller.Name.Span != token.Span && token.Kind != TokenKind.Serial)
            lines.Add($"Inside {caller.Name.Text} · serial at the outer body");
        return Hover(token, string.Join("\n", lines));
    }

    private object Hover(SyntaxToken token, string value) =>
        new { contents = new { kind = "plaintext", value }, range = Range(token.Span) };

    private string? DescribeHostResource(SyntaxToken token)
    {
        // A clean file has a single signature style. Preserve v0 call and port semantics.
        if (token.Kind != TokenKind.Identifier || !diagnostics.IsEmpty ||
            Tree.Root.Functions is not [{ ReturnType: not null }, ..] ||
            Tree.FindNode(token.Span.Start) is not ReferenceSyntax { Port: { } member } argument)
            return null;

        // The end of an argument is on the delimiter or the trivia before it, inside
        // the invocation. Check identity so only its first operand can be a resource.
        if (Tree.FindNode(argument.Span.End) is not InvocationSyntax { IsCall: false, Arguments: [var first, ..] } call ||
            !ReferenceEquals(first, argument) || SymbolAt(call.Name.Span.Start) != null)
            return null;

        return (call.Name.Text, argument.Name.Text) switch
        {
            ("read", "input") =>
                $"Host input · input.{member.Text}\nReads the integer supplied by the host for '{member.Text}'.",
            ("write", "output") =>
                $"Host output · output.{member.Text}\nWrites the second argument to the host's '{member.Text}' output if this step succeeds.",
            _ => null
        };
    }

    private Dictionary<string, TypeDeclarationSyntax>? declarations;
    private string? DescribeType(string name)
    {
        declarations ??= Tree.Root.Types.GroupBy(t => t.Name.Text, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        if (!declarations.TryGetValue(name, out var type)) return null;
        return type.Kind switch
        {
            DeclarationKind.Shape => $"Shape {name} · requires " +
                string.Join(", ", type.Fields.Select(f => $"{f.Type.Text} {f.Name.Text}")),
            DeclarationKind.Interface => $"Interface {name} · requires declared conformance",
            DeclarationKind.Record => $"Record {name} · requires this exact record",
            _ => $"Nominal {name} · requires this exact scalar type"
        };
    }

    // The integer inspector uses its own graph and execution model.
    private EmitResult Program()
    {
        if (Profile == "give-draft") throw new RpcError(-32803, DraftRunMessage);
        if (IsFrozen) throw new RpcError(-32803, FrozenRunMessage);
        if (IsGive)
            throw new RpcError(-32803, "Give projects use Run Give. Integer simulation and debugging are unavailable.");
        if (IsDataProfile)
            throw new RpcError(-32803,
                "Integer run, flow and trace are unavailable for mixed programs. Use MonadSharp: Inspect Data Program.");
        if (IsTextProfile)
            throw new RpcError(-32803,
                "Integer run, flow and trace are unavailable for the text profile. Use MonadSharp: Run Text Program.");
        if (emission != null) return emission;
        if (!diagnostics.IsEmpty)
        {
            var error = diagnostics[0];
            throw new RpcError(-32803, $"{error.Code} {error.Message}");
        }
        var result = new Compilation(Tree).Emit();
        if (!result.Success)
        {
            var d = result.Diagnostics.First();
            throw new RpcError(-32803, $"{d.Code} {d.Message}");
        }
        if (result.Graph!.Nodes.Length > 256)
            throw new RpcError(-32803, "Editor inspection supports 256 nodes. Use the CLI for larger graphs.");
        Verifier.Verify(result.Graph);
        return emission = result;
    }

    private object Describe(Node n) => new
    {
        n.Id, n.Function, n.Op, n.Value, n.Resource, n.Inputs, n.Guards, n.Success, n.Order,
        n.Location, range = Range(Program().Locations[n.Location])
    };

    public object Inspect()
    {
        var graph = Program().Graph!;
        return new { uri, version, graphVersion = graph.Version, nodes = graph.Nodes.Select(Describe).ToArray(), graph.Outputs };
    }

    public object Trace(string id)
    {
        var graph = Program().Graph!;
        if (!graph.Nodes.Any(n => n.Id == id)) throw new RpcError(-32602, "Unknown flow occurrence.");
        // The verifier guarantees producer-before-consumer order. Preserve shared
        // subgraphs and repeated operand positions without enumerating every path.
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        var nodes = new List<object>();
        foreach (var n in graph.Nodes)
        {
            var via = n.Inputs.Select((from, operand) => new { from, operand })
                .Where(edge => seen.Contains(edge.from)).ToArray();
            if (n.Id != id && via.Length == 0) continue;
            seen.Add(n.Id);
            nodes.Add(new { occurrence = Describe(n), via });
        }
        return new
        {
            uri, version, origin = id, kind = "static-operand-dependence",
            limit = "Possible uses only. Excludes implicit flow through storage, control and external code.",
            nodes, outputs = graph.Outputs.Where(p => seen.Contains(p.Value)).ToDictionary()
        };
    }

    public object Run(string? fault, string? hold)
    {
        var program = Program();
        string[] faults = fault is null ? [] : [fault];
        var reference = hold is null ? Reference.Evaluate(program.Source!, faults) : null;
        var run = hold is null ? Simulator.Execute(program.Graph!, faults)
            : Simulator.Pause(program.Graph!, faults, [hold]);
        var waits = program.Graph!.Nodes.Where(n => n.Resource != null)
            .Select(n => new { n.Id, n.Resource, n.Inputs, n.Guards, n.Success, n.Order }).ToArray();
        return new
        {
            uri, version, fault, hold, partial = run.Trace.Length < program.Graph!.Nodes.Length,
            reference, waits, matchesSource = reference is null ? (bool?)null : Compare.Equal(reference, run.Observation),
            simulated = run.Observation, schedule = run.Trace
        };
    }
}
