// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Some argument types are known only in the body which owns the call.
        // In particular an operation can depend on the receiver, its visibility
        // and a local substitution. Keep the checked open signatures available
        // until the ordinary binder has seen those arguments.
        private Func<InvocationSyntax, FunctionSyntax, Value[], string?>? closeFromArguments;
        private readonly List<Definition> inferredDefinitions = [];

        // A helper can introduce the first use of a closed record or array in
        // this compilation. Layouts must be available before record validation
        // and retained signature binding. Collect requests with the ordinary
        // binder, stopping before expansion, constant evaluation and lowering.
        private Dictionary<string, InvocationSyntax>? layoutRequests;

        private void DiscoverLayouts(CompilationUnitSyntax root, Action<Analysis> bind)
        {
            if (collectingWrites != null || OriginalLayout || textMode != GiveTextMode.Inline) return;
            var helpers = root.Functions.Where(f => f.TypeParameter != null)
                .Select(f => f.Name.Text).ToHashSet(StringComparer.Ordinal);
            if (helpers.Count == 0 || !root.Functions.Concat(root.Types.SelectMany(t => t.Members))
                .Where(f => f.TypeParameter == null).SelectMany(f => f.DescendantNodes())
                .OfType<InvocationSyntax>().Any(c => !c.IsMember && c.TypeArgument == null && helpers.Contains(c.Name.Text)))
                return;

            // Every new request has concrete argument identities. Replay
            // those first, in discovery order, so a dependent call can now
            // consume the newly available result. Unresolved inputs cannot
            // add evidence. The final bind owns all diagnostics and facts.
            layoutRequests = new(StringComparer.Ordinal);
            int known;
            do
            {
                Build.Cancellation.ThrowIfCancellationRequested();
                known = layoutRequests.Count;
                var probe = new Analysis(true, [], true, textMode, replay)
                {
                    collectingWrites = new(StringComparer.Ordinal), Build = Build, ConsoleArity = ConsoleArity,
                    tables = tables, collections = collections, recordFileStarts = recordFileStarts,
                    arraySources = arraySources, templateScope = templateScope
                };
                bind(probe);
            } while (layoutRequests.Count != known);
        }

        private string? MatchBoundInputs(SyntaxToken name, OpenSignature signature, int arity, Value[] arguments)
        {
            if (arguments.Length != signature.Inputs.Length) return null;
            var slots = new string?[arity];
            bool Match(int index, string candidate)
            {
                if (index >= slots.Length) return false;
                slots[index] ??= candidate;
                if (slots[index] == candidate) return true;
                Error("GV2084", name.Span, $"Conflicting input types for '{name.Text}': " +
                    $"'{DisplayRecord(slots[index]!)}' and '{DisplayRecord(candidate)}'.");
                return false;
            }
            for (int i = 0; i < arguments.Length; i++)
            {
                var pattern = signature.Inputs[i];
                var argument = arguments[i];
                if (pattern.IsCallback || argument.Kind == null) return null;
                // A fixed parameter supplies no type variable. Check the same
                // conversion as the eventual call, without emitting it twice.
                if (!pattern.IsArray && pattern.Primitive is { } expected)
                {
                    if (!Implicit(argument, expected)) return null;
                    continue;
                }
                string type;
                if (argument.Product is { } product)
                {
                    if (pattern.IsArray)
                    {
                        if (!arrays.TryGetValue(product, out var array)) return null;
                        type = array.Element;
                    }
                    else
                    {
                        if (arrays.ContainsKey(product)) return null;
                        type = product;
                    }
                }
                else
                {
                    if (pattern.IsArray || !OwnedScalar(argument.Kind)) return null;
                    type = Name(argument.Kind.Value);
                    // A contextual primitive cannot be rebound as a local
                    // record with the same spelling when closing a helper.
                    if (records.ContainsKey(type)) return null;
                }
                if (pattern.Primitive is { } primitive)
                {
                    if (type != Name(primitive)) return null;
                    continue;
                }
                if (pattern.Product is { } template)
                {
                    // Match layout identities, including private names. Two
                    // different records with identical columns cannot unify.
                    if (!appliedRecords.TryGetValue(type, out var key) || key.Template != template) return null;
                    var parts = ArgumentsOf(key.Element);
                    if (pattern.Fixed is { } fixedSlot)
                    {
                        if (parts.Length != 2 || parts[fixedSlot.Index] != fixedSlot.Type ||
                            !Match(0, parts[1 - fixedSlot.Index])) return null;
                    }
                    else
                    {
                        if (parts.Length != arity) return null;
                        for (int j = 0; j < parts.Length; ++j)
                            if (!Match(j, parts[j])) return null;
                    }
                }
                else if (!Match(Math.Max(0, pattern.Parameter - 1), type)) return null;
            }
            if (!slots.Contains(null)) return string.Join(",", slots);
            Error("GV2084", name.Span, $"The inputs to '{name.Text}' do not determine every type argument.");
            return null;
        }
    }
}
