// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private const int MaxExports = 64, MaxParameters = 32;
    internal const int MaxPublicNameLength = 200;

    /// <summary>Bind a pure library, checking every function including unexported helpers.</summary>
    /// <param name="tree">The combined source snapshot. No main is required. ReadText is forbidden.</param>
    /// <param name="exports">One to 64 distinct function names, matched ordinally in the requested order.</param>
    /// <returns>The ordered exports on success, or an empty function list and source-ordered diagnostics.</returns>
    /// <remarks>
    /// Each graph starts with explicit parameter nodes in declaration order, using IDs 1 through N
    /// and zero-based literal indexes. There is no implicit slot zero. The 256-node limit includes
    /// parameters and serial barriers. Aliases count toward the 1,024 expanded binding limit even
    /// when they reuse a slot. Calls are limited to 128 levels. Functions accept up to 32 parameters.
    /// Export and parameter names are limited to 200 ASCII identifier characters.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is null.</exception>
    public static LibraryAnalysis AnalyzeLibrary(SyntaxTree tree, ImmutableArray<string> exports) =>
        AnalyzeLibrary(tree, exports, []);

    /// <summary>Bind a library with explicit, caller-supplied .NET callbacks.</summary>
    /// <param name="tree">The combined source snapshot, including private helpers.</param>
    /// <param name="exports">The ordered list of source functions to expose.</param>
    /// <param name="clrImports">Up to 16 distinct unary or binary contracts in manifest order.</param>
    /// <returns>All exports with their required callbacks, or no exports and source diagnostics.</returns>
    /// <remarks>
    /// Callback names are case-sensitive and local to this library. Each argument and result
    /// may be int, text, bytes or lines. A call supplies the declared input followed by
    /// <see cref="ClrImport.SecondInput"/> when present. The runtime supplies the cancellation
    /// token separately for read callbacks. Each export lists its referenced callbacks once
    /// in manifest order, including calls in conditional or unused computations. A read callback
    /// makes the export asynchronous and reserves the parameter name <c>cancellationToken</c>.
    /// The caller is responsible for honoring the declared effects. Analysis never invokes a callback.
    /// </remarks>
    /// <exception cref="InvalidDataException">The callback contracts are invalid.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is null.</exception>
    public static LibraryAnalysis AnalyzeLibrary(SyntaxTree tree, ImmutableArray<string> exports,
        ImmutableArray<ClrImport> clrImports)
    {
        ClrImport.ValidateAll(clrImports);
        var diagnostics = CheckSource(tree);
        if (!diagnostics.IsEmpty) return new([], diagnostics);
        return new Analysis(library: true, clrImports).RunLibrary(tree.Root, exports);
    }

    private sealed partial class Analysis
    {
        private void CheckLibraryParameters(FunctionSyntax fn, bool privateHelper = false)
        {
            if (!privateHelper && fn.Parameters.Length > MaxParameters)
                Error("MS5201", fn.Parameters[MaxParameters].Span,
                    $"Library functions accept at most {MaxParameters} parameters.");
            foreach (var parameter in fn.Parameters)
                if (parameter.Text.Length > MaxPublicNameLength)
                    Error("MS5202", parameter.Span,
                        $"Library parameter names cannot exceed {MaxPublicNameLength} characters.");
        }

        public LibraryAnalysis RunLibrary(CompilationUnitSyntax root, ImmutableArray<string> exports,
            bool allowEmpty = false)
        {
            CheckFunctions(root);
            if (!allowEmpty || !exports.IsEmpty) CheckExports(exports);
            if (errors.Count != 0) return new([], Diagnostics());

            var result = ImmutableArray.CreateBuilder<LibraryFunction>(exports.Length);
            foreach (string name in exports)
            {
                var function = functions[name];
                var graph = ExpandEntry(function);
                var export = new LibraryFunction(name, [.. function.Syntax.Parameters.Select(p => p.Text)],
                    [.. function.Parameters.Select(kind => kind!.Value)], function.Result!.Value, graph)
                    { ClrImports = UsedImports(graph) };
                int reserved = export.IsAsync ? export.ParameterNames.IndexOf("cancellationToken") : -1;
                if (reserved >= 0)
                    Error("MS5207", function.Syntax.Parameters[reserved].Span,
                        "Asynchronous exports reserve the parameter name 'cancellationToken'.");
                result.Add(export);
            }
            return errors.Count == 0 ? new(result.MoveToImmutable(), []) : new([], Diagnostics());
        }

        // Collect after inlining. The callback signature must be fixed before
        // runtime demand is known, even when a branch never executes.
        private ImmutableArray<ClrImport> UsedImports(DataGraph graph)
        {
            if (clrImports.IsEmpty) return [];
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in graph.Nodes)
                if (node.Op == "ClrCall") used.Add(node.Resource!);
            return [.. clrImports.Where(import => used.Contains(import.Name))];
        }

        private void CheckExports(ImmutableArray<string> exports, bool scopedModule = false)
        {
            // The export list has no source tokens. Anchor manifest-only errors
            // at the start of the snapshot and use real declaration spans when known.
            if (exports.IsDefaultOrEmpty || exports.Length > MaxExports)
            {
                Error("MS5203", default, $"A library must export between 1 and {MaxExports} functions.");
                return;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < exports.Length; i++)
            {
                string name = exports[i];
                if (name is null || name.Length > MaxPublicNameLength || !SyntaxFacts.IsValidIdentifier(name))
                {
                    Error("MS5204", default,
                        $"Export {i + 1} must be an identifier of at most {MaxPublicNameLength} characters.");
                    continue;
                }

                functions.TryGetValue(name, out var function);
                if (!seen.Add(name))
                    Error("MS5205", function?.Syntax.Name.Span ?? default, $"Duplicate export '{name}'.");
                else if (function == null)
                    Error("MS5206", default, $"No function named '{name}' to export.");
                else if (function.Syntax.MutParameter != null)
                    Error("GV2093", function.Syntax.Name.Span, "Call a mut helper from an ordinary exported function.");
                else if (function.Syntax.ParameterTypes.Append(function.Syntax.ReturnType!)
                    .Any(t => t != null && ContainsArray(t.Text)))
                    Error("GV4011", function.Syntax.Name.Span, "Owned arrays are private. Export an operation on the elements.");
                else if (unified && !scopedModule && function.Syntax.ParameterTypes.Append(function.Syntax.ReturnType!)
                    .Any(t => t != null && ContainsUnion(t.Text)))
                    Error("GV2137", function.Syntax.Name.Span,
                        "A closed union requires a typed component. Use a scalar caller or select a component.");
                else if (function.Size is { } size && size.Nodes > MaxSteps - function.Parameters.Length)
                    Error("MS5111", function.Syntax.Name.Span,
                        $"Export '{name}' exceeds {MaxSteps} nodes including parameters.");
            }
        }
    }
}
