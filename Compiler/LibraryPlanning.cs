// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Compiler;

/// <summary>Translate verified exports to source-independent execution plans.
/// The expansion pass has already established source order across helper calls.
/// Source ranges remain in the compiler graph, keyed by the same stable slot.</summary>
public static class LibraryPlanning
{
    public static Plan Create(LibraryFunction function)
    {
        DataVerifier.VerifyLibrary(function);
        return Plan.Create([.. function.Graph.Nodes.Select(Convert)], function.Graph.Result);

        Activity Convert(DataNode node)
        {
            var form = node.Op switch
            {
                "Parameter" => Form.Argument, "Const" => Form.Constant, "Select" => Form.Select,
                _ => Form.Apply
            };
            var import = node.Op == "ClrCall" ? function.ClrImports.Single(i => i.Name == node.Resource) : null;
            var effect = import?.Effect switch
            {
                ClrEffect.Ordered => Effect.Ordered,
                ClrEffect.Read => Effect.Read,
                _ => Effect.Pure
            };
            string name = import == null ? node.Op : "host." + import.Name;
            return new(node.Id, form, name, node.Kind.ToString().ToLowerInvariant(), node.Inputs,
                node.Guards, node.After, effect, import?.Resource, node.Literal)
                { Groups = import?.Groups ?? default };
        }
    }
}
