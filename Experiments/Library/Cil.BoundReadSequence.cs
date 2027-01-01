// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Library;

public static partial class Cil
{
    // Both graphs have one int parameter. The exact read consumes that parameter
    // and has no After edges. Provider steps have no effects or gates of their own.
    // Rebuild the graph before planning so that resource order, demand and the
    // all-assignments sequence proof are recomputed for the actual emitted body.
    private static LibraryFunction InlineClosedRead(LibraryFunction service, int slot,
        ClrImport contract, DataGraph provider)
    {
        int extra = provider.Nodes.Length - 1;
        int ServiceId(int id) => id < slot ? id : id + extra;
        int ProviderId(int id) => id == 1 ? 1 : slot + id - 2;
        int Guard(int id) => Math.Sign(id) * ServiceId(Math.Abs(id));

        var nodes = new List<DataNode>(service.Graph.Nodes.Length + extra);
        foreach (var node in service.Graph.Nodes)
        {
            if (node.Id != slot)
            {
                nodes.Add(node with
                {
                    Id = ServiceId(node.Id),
                    Inputs = [.. node.Inputs.Select(ServiceId)],
                    Guards = [.. node.Guards.Select(Guard)],
                    After = [.. node.After.Select(ServiceId)]
                });
                continue;
            }

            // All the guard predicates precede this occurrence. Keep a gated
            // value even for the identity body or a constant result.
            foreach (var step in provider.Nodes.Skip(1))
                nodes.Add(step with
                {
                    Id = ProviderId(step.Id), Inputs = [.. step.Inputs.Select(ProviderId)],
                    Guards = node.Guards, Span = node.Span, CallSites = node.CallSites
                });
            nodes.Add(node with
            {
                Id = ServiceId(slot), Op = "Copy", Inputs = [ProviderId(provider.Result)], Resource = null
            });
        }
        return service with
        {
            ClrImports = service.ClrImports.Remove(contract),
            Graph = new([.. nodes], ServiceId(service.Graph.Result))
        };
    }
}
