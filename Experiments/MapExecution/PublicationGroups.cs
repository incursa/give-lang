// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.MapExecution;

internal static class PublicationGroups
{
    // A group behaves as one producer to outside consumers. Contract its members
    // before checking for cycles. Inside a group the original Plan order suffices.
    internal static ImmutableArray<int>[] Validate(Activity[] nodes, ImmutableArray<ImmutableArray<int>> groups)
    {
        if (groups.IsDefault) throw new InvalidDataException("Missing publication groups.");
        var membership = new ImmutableArray<int>[nodes.Length + 1];
        foreach (var group in groups)
        {
            if (group.IsDefaultOrEmpty || group.Length < 2 || group.Length > nodes.Length)
                throw new InvalidDataException("Expected at least two distinct publication slots.");
            var sorted = group.Sort();
            foreach (int id in sorted)
            {
                if (id < 1 || id > nodes.Length || nodes[id - 1].Form != Form.Apply || !membership[id].IsDefault)
                    throw new InvalidDataException($"Invalid or overlapping publication slot {id}.");
                membership[id] = sorted;
            }
        }
        if (groups.IsEmpty) return membership;

        int Owner(int id) => membership[id].IsDefault ? id : membership[id][0];
        var active = new bool[membership.Length];
        var done = new bool[membership.Length];
        foreach (var node in nodes) Visit(Owner(node.Id));
        return membership;

        void Visit(int owner)
        {
            if (done[owner]) return;
            if (active[owner]) throw new InvalidDataException($"Publication cycle at slot {owner}.");
            active[owner] = true;
            ImmutableArray<int> members = membership[owner].IsDefault ? [owner] : membership[owner];
            foreach (int id in members)
            {
                var a = nodes[id - 1];
                foreach (int dep in a.After.Concat(a.Inputs))
                    if (Owner(dep) != owner) Visit(Owner(dep));
            }
            active[owner] = false;
            done[owner] = true;
        }
    }
}
