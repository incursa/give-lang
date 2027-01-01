// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Expr = Monad.Library.ByteTransform.Expr;

namespace Monad.Library;

/// <summary>A pure byte DAG derived from an existing package. Arguments occupy the
/// first slots. Remaining slots are topologically ordered, including joins.</summary>
public sealed class ByteGraph
{
    public sealed record Node(ImmutableArray<int> Sources, ByteBranch? Transform);
    public int InputCount { get; }
    public ImmutableArray<Node> Nodes { get; }
    public ImmutableArray<int> Outputs { get; }

    private static InvalidDataException Reject(string why) =>
        new($"GV3010: cannot schedule byte graph ({why}).");

    public ByteGraph(EntryPackage package)
    {
        if (package.Library != null || package.Exports is not [var name])
            throw Reject("expected a single closed entry");
        var entry = package.Analyze(name);
        InputCount = entry.Inputs.Length;
        if (!entry.Requirements.IsEmpty || InputCount is < 1 or > 32 || entry.Inputs.Any(t => t != "bytes"))
            throw Reject("expected a pure entry with 1..32 byte buffers");
        var result = ByteTransform.ExpandGraph(package, entry);
        Expr[] outputs = entry.Output == "bytes" ? [result] :
            package.RecordResults.ContainsKey(name) && result.Op == "Report" ? result.Args :
            throw Reject("expected bytes or a flat record of bytes");
        if (outputs.Length is < 1 or > 32) throw Reject("expected 1..32 fields");

        // Count demanded edges by expression identity after expanding helpers.
        // Reads within one pass refer to its source, not to extra producers.
        var uses = new Dictionary<Expr,int>();
        void Count(Expr e, int depth)
        {
            if (depth > 256) throw Reject("graph depth");
            if (!uses.TryAdd(e, 1)) { uses[e]++; return; }
            if (uses.Count > 256) throw Reject("expanded graph size");
            if (e.Op == "Input") return;
            if (e.Op is not ("Frame" or "Concat")) throw Reject("unproved byte producer " + e.Op);
            Count(e.Args[0], depth+1);
            if (e.Op == "Concat") Count(e.Args[1], depth+1);
        }
        foreach (var field in outputs) Count(field, 0);

        var nodes = ImmutableArray.CreateBuilder<Node>();
        var slots = new Dictionary<Expr,int>();
        int Visit(Expr e)
        {
            if (e.Op == "Input") return e.Value;
            if (slots.TryGetValue(e, out int slot)) return slot;
            Node node;
            if (e.Op == "Concat")
                node = new([Visit(e.Args[0]), Visit(e.Args[1])], null);
            else
            {
                // Retain a single device dispatch through single-consumer chains.
                // A shared or exported intermediate has its own immutable slot.
                var stages = new Stack<Stencil>();
                var source = e;
                do
                {
                    stages.Push(Stencil.Prove(source.Args[0], source.Args[1]));
                    source = source.Args[0];
                }
                while (source.Op == "Frame" && uses[source] == 1 && stages.Count < ByteTransform.MaxPasses);
                int parent = Visit(source);
                node = new([parent], new ByteBranch(parent, new ByteTransform(stages)));
            }
            if (nodes.Count == 64) throw Reject("more than 64 scheduled operations");
            slot = InputCount + nodes.Count;
            nodes.Add(node);
            slots.Add(e, slot);
            return slot;
        }
        Outputs = [.. outputs.Select(Visit)];
        Nodes = nodes.ToImmutable();
    }
}
