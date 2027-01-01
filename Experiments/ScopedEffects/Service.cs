// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using FrozenContracts;
using FrozenEffects;
using Monad.Compiler;
using Monad.Computation;

internal static class Service
{
    internal const string Entry = "Orders.Price";
    private static readonly string[] Reads = ["Account", "Address", "Stock", "Tax", "Coupon",
        "Points", "Credit", "Shipping", "Zone", "Offer", "Exchange", "Limit", "Refund", "Bundle", "Schedule"];

    // Generate a bounded service chain and the corresponding pre-inlining
    // helper facts together. The retained model must corroborate every use.
    internal static (GivePackage Build, ImmutableArray<Routine> Helpers) Generate()
    {
        var src = new StringBuilder("namespace Orders;\n");
        foreach (var name in Reads) src.AppendLine($"read int {name}(int key);");
        src.AppendLine("ordered journal(sales, review) int Record(int amount);");
        src.AppendLine("public int Price(int key) {");
        var helpers = ImmutableArray.CreateBuilder<Routine>();
        for (int i = 0; i < Reads.Length; i++)
        {
            string operation = Reads[i];
            string expression = i == 0 ? $"{operation}(n)" :
                $"if (n == {i}) {{ {operation}(n) }} else {{ layer{i - 1}(n) }}";
            src.AppendLine($"var layer{i}=(int n)=>{expression};");
            var host = new Host("host.Orders." + operation);
            helpers.Add(new($"layer{i}", Visibility.Private, new([Mark.Infer]),
                i == 0 ? [host] : [host, new Call($"layer{i - 1}", [0])]));
        }
        src.AppendLine($"var posted=Record(layer{Reads.Length - 1}(key)); return key; }}");
        return (new GivePackage([new(src.ToString(), "Orders.gv")]), helpers.ToImmutable());
    }

    internal static Routine Public(ImmutableArray<string> bound) => new(Entry, Visibility.Public,
        new([Mark.Read], bound), [new Call($"layer{Reads.Length - 1}", [0]), new Host("host.Orders.Record")]);

    // Shortest witness for each operation in this closed Call/Host fixture.
    // The named paths come from the generator above, never from guessed slot names.
    internal static Dictionary<string, string> Explain(Routine root, ImmutableArray<Routine> helpers)
    {
        var targets = helpers.ToDictionary(r => r.Name, StringComparer.Ordinal);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var work = new Queue<(Routine Routine, string Path)>();
        work.Enqueue((root, root.Name));
        while (work.TryDequeue(out var item))
        {
            if (!seen.Add(item.Routine.Name)) continue;
            foreach (var fact in item.Routine.Body)
                switch (fact)
                {
                    case Host host: paths.TryAdd(host.Name, item.Path + " -> " + host.Name); break;
                    case Call call: work.Enqueue((targets[call.Target], item.Path + " -> " + call.Target)); break;
                    default: throw new InvalidDataException("Unsupported chain fact.");
                }
        }
        return paths;
    }
}
