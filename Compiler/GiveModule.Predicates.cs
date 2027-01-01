// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public sealed partial class GiveModule
{
    private const string PredicateSchema = "give.module.v19";
    private const string PredicatePackage = "GV2114: Predicate modules require a scoped package with current Give.";
    private bool HasPredicates => scoped?.Predicates == true;

    // Inference alone also needs v19, even for a law with no callback.
    private static bool RequiresPredicateSchema(CompilationUnitSyntax root) =>
        root.UsesPredicates || root.Theorems.Any(t => t.Steps.IsEmpty);
}
