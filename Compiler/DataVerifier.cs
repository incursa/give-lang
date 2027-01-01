// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>Checks a mixed graph independently of source binding and runtime demand.</summary>
public static class DataVerifier
{
    private const int MaxNodes = 256;
    private const int MaxCalls = 128;
    private const int MaxParameters = 32;
    private const int MaxNameLength = 200;

    public static void Verify(DataGraph graph) => VerifyGraph(graph, null);

    /// <summary>Validate one export, including callback contracts, unreachable nodes and both Select arms.</summary>
    /// <remarks>
    /// Every declared callback must appear in this graph and every call must match its declaration.
    /// The binder owns manifest order and source-only name checks. The verifier never invokes a callback.
    /// </remarks>
    /// <exception cref="InvalidDataException">The signature or graph is invalid.</exception>
    public static void VerifyLibrary(LibraryFunction function)
    {
        if (function is null || !ValidName(function.Name))
            throw new InvalidDataException($"Expected a library identifier of at most {MaxNameLength} characters.");
        if (function.ParameterNames.IsDefault || function.ParameterKinds.IsDefault ||
            function.ParameterNames.Length != function.ParameterKinds.Length || function.ParameterNames.Length > MaxParameters)
            throw new InvalidDataException($"Expected matching parameter names and kinds for 0 to {MaxParameters} parameters.");
        if (!LibraryTypes.Supported.Contains(function.ReturnKind))
            throw new InvalidDataException($"Unknown library return kind {function.ReturnKind}.");

        // Validate descriptors before inspecting IsAsync, even for hand-built graphs.
        ClrImport.ValidateAll(function.ClrImports);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in function.ParameterNames)
            if (!ValidName(name) || !names.Add(name))
                throw new InvalidDataException($"Expected unique parameter identifiers of at most {MaxNameLength} characters.");

        if (function.IsAsync && names.Contains("cancellationToken"))
            throw new InvalidDataException("An async export reserves the parameter name 'cancellationToken'.");
        foreach (var import in function.ClrImports)
            if (import.Name == function.Name || names.Contains(import.Name))
                throw new InvalidDataException($"CLR import '{import.Name}' conflicts with the export or a parameter.");

        VerifyGraph(function.Graph, function);

        // The callback ABI includes even dormant calls. Multiple nodes may share
        // one callback, and declaration order need not match first use.
        foreach (var import in function.ClrImports)
            if (!function.Graph.Nodes.Any(n => n.Op == "ClrCall" && n.Resource == import.Name))
                throw new InvalidDataException($"Unused CLR import '{import.Name}'.");

        static bool ValidName(string? name) => name is { Length: <= MaxNameLength } && SyntaxFacts.IsValidIdentifier(name);
    }

    private static void VerifyGraph(DataGraph graph, LibraryFunction? library)
    {
        if (graph is null || graph.Nodes.IsDefault || graph.Nodes.Length > MaxNodes)
            throw new InvalidDataException($"Expected a data graph with 0 to {MaxNodes} nodes.");

        var nodes = graph.Nodes;
        if (library != null && nodes.Length < library.ParameterKinds.Length)
            throw new InvalidDataException("Missing library parameter nodes.");
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i] ?? throw new InvalidDataException($"Data node {i + 1} is null.");
            if (node.Id != i + 1)
                throw new InvalidDataException($"Expected data node ID {i + 1}, got {node.Id}.");
            if (!LibraryTypes.Supported.Contains(node.Kind))
                throw Invalid(node, $"Unknown result kind {node.Kind}.");
            if (node.Text != null)
                throw Invalid(node, "Typed text constants require a checked Give plan.");
            if (node.Inputs.IsDefault || node.Guards.IsDefault || node.After.IsDefault)
                throw Invalid(node, "Inputs, Guards and After must be initialized.");
            if (node.CallSites.IsDefault || node.CallSites.Length > MaxCalls)
                throw Invalid(node, $"CallSites must contain 0 to {MaxCalls} caller spans.");

            if (library != null && i < library.ParameterKinds.Length)
            {
                VerifyParameter(library, i, node);
                continue;
            }
            VerifyGuards(nodes, node);
            VerifyAfter(node);
            VerifyOperation(nodes, node, library);
        }

        if (!ValidSlot(graph.Result, nodes.Length, library != null))
            throw new InvalidDataException($"Data result slot {graph.Result} is out of range.");
        if (graph.Result == 0) return;
        var result = nodes[graph.Result - 1];
        var expected = library?.ReturnKind ?? TextKind.Text;
        if (result.Kind != expected || !result.Guards.IsEmpty)
            throw Invalid(result, $"The result must be an unguarded {expected.ToString().ToLowerInvariant()} slot.");
    }

    // Only the data entry point has an implicit text value at slot zero.
    private static bool ValidSlot(int slot, int lastAvailable, bool isLibrary) =>
        slot >= (isLibrary ? 1 : 0) && slot <= lastAvailable;

    // The emitter stores argument i in slot i + 1. Exact CLR kinds matter even
    // for unused parameters. Array validation and copying happen at the ABI boundary.
    private static void VerifyParameter(LibraryFunction function, int index, DataNode node)
    {
        if (node.Op != "Parameter" || node.Literal != index)
            throw Invalid(node, $"Expected parameter index {index}.");
        if (node.Kind != function.ParameterKinds[index])
            throw Invalid(node, $"Wrong kind for parameter {index}.");
        if (!node.Inputs.IsEmpty || !node.Guards.IsEmpty || !node.After.IsEmpty || node.Resource != null)
            throw Invalid(node, "Parameters cannot have dependencies or resources.");
        // Hand-built graphs may omit source locations. The graph alone cannot
        // establish the spelling at an offset, but it can check its width.
        if (!node.CallSites.IsEmpty || (node.Span != default && node.Span.Length != function.ParameterNames[index].Length))
            throw Invalid(node, "A parameter must refer to its declaration name.");
    }

    private static InvalidDataException Invalid(DataNode node, string message) =>
        new($"Data node {node.Id} ({node.Op}): {message}");

    private static void VerifyGuards(ImmutableArray<DataNode> nodes, DataNode node)
    {
        // One terminal conditional per function, including main.
        if (node.Guards.Length > MaxCalls + 1)
            throw Invalid(node, $"Expected at most {MaxCalls + 1} guards.");

        // Nested calls can retest the same actual argument. Each test must be
        // available under just the outer guards, before its own outcome is known.
        for (int i = 0; i < node.Guards.Length; i++)
        {
            int signed = node.Guards[i];
            if (signed == 0 || signed <= -node.Id || signed >= node.Id)
                throw Invalid(node, $"Guard {signed} must name an earlier predicate.");
            var predicate = nodes[Math.Abs(signed) - 1];
            if (predicate.Kind != TextKind.Int || !node.Guards.AsSpan(0, i).StartsWith(predicate.Guards.AsSpan()))
                throw Invalid(node, $"Guard {signed} must be an int visible before test {i}.");
        }
    }

    private static void VerifyAfter(DataNode node)
    {
        // After consumes completion only. A skipped arm can satisfy it without supplying a value.
        if (node.After.IsEmpty) return;
        var seen = new HashSet<int>();
        foreach (int id in node.After)
        {
            if (id <= 0 || id >= node.Id)
                throw Invalid(node, $"After slot {id} must name an earlier operation.");
            if (!seen.Add(id))
                throw Invalid(node, $"Duplicate After slot {id}.");
        }
    }

    private static void VerifyOperation(ImmutableArray<DataNode> nodes, DataNode node, LibraryFunction? library)
    {
        if (node.Op == "Parameter")
            throw Invalid(node, "Only a library parameter prefix can contain Parameter nodes.");
        if (node.Literal.HasValue != (node.Op == "Const"))
            throw Invalid(node, "A literal is required only on Const.");
        if (node.Resource != null && node.Op is not ("ReadText" or "ClrCall"))
            throw Invalid(node, "Only ReadText and ClrCall accept a resource.");

        switch (node.Op)
        {
            case "Const": Signature(TextKind.Int); break;
            case "ReadText":
                if (library != null)
                    throw Invalid(node, "Library functions cannot read resources.");
                if (!SyntaxFacts.IsValidIdentifier(node.Resource))
                    throw Invalid(node, "ReadText requires a simple resource name.");
                Signature(TextKind.Text);
                break;
            case "ClrCall":
                if (library == null)
                    throw Invalid(node, "ClrCall is only available in library functions.");
                // At most 16 validated contracts. Match by exact name, never by position.
                foreach (var import in library.ClrImports)
                {
                    if (import.Name != node.Resource) continue;
                    DeclaredSignature(import.Output, import.Input, import.SecondInput);
                    return;
                }
                throw Invalid(node, $"Unknown CLR import '{node.Resource}'.");
            case "Add" or "Sub" or "Mul" or "Div" or "Mod" or "Less":
                Signature(TextKind.Int, TextKind.Int, TextKind.Int);
                break;
            case "Copy": Signature(node.Kind, node.Kind); break;
            case "Select": Signature(node.Kind, TextKind.Int, node.Kind, node.Kind); break;
            default:
                if (DataCatalog.Find(node.Op) is not { } op)
                    throw Invalid(node, "Unknown data operation.");
                DeclaredSignature(op.Result, op.Left, op.Right);
                break;
        }

        // A second declared operand is mandatory, in order, even for a dormant call.
        // The provider's cancellation token is supplied by the host, never a graph edge.
        void DeclaredSignature(TextKind result, TextKind first, TextKind? second)
        {
            if (second is { } right) Signature(result, first, right);
            else Signature(result, first);
        }

        void Signature(TextKind result, params ReadOnlySpan<TextKind> inputs)
        {
            if (node.Kind != result)
                throw Invalid(node, $"Expected result kind {result}, got {node.Kind}.");
            if (node.Inputs.Length != inputs.Length)
                throw Invalid(node, $"Expected {inputs.Length} inputs, got {node.Inputs.Length}.");

            for (int i = 0; i < inputs.Length; i++)
            {
                int slot = node.Inputs[i];
                if (!ValidSlot(slot, node.Id - 1, library != null))
                    throw Invalid(node, $"Input {i} must reference an earlier slot, got {slot}.");
                var producer = slot == 0 ? null : nodes[slot - 1];
                var kind = producer?.Kind ?? TextKind.Text;
                if (kind != inputs[i])
                    throw Invalid(node, $"Input {i} expects {inputs[i]}, got {kind} from slot {slot}.");
                if (producer != null && !Visible(node, i, producer))
                    throw Invalid(node, $"Input {i} references slot {slot} outside its guards.");
            }
        }
    }

    private static bool Visible(DataNode node, int input, DataNode producer)
    {
        var scope = node.Guards.AsSpan();
        var required = producer.Guards.AsSpan();
        if (scope.StartsWith(required)) return true;

        // A Select may also consume a value produced inside the corresponding arm.
        return node.Op == "Select" && input > 0 && required.Length == scope.Length + 1 &&
            required.StartsWith(scope) && required[^1] == (input == 1 ? node.Inputs[0] : -node.Inputs[0]);
    }
}
