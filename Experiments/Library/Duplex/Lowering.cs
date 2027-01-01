// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using System.Text.Json;

namespace Monad.Library.Duplex;

internal sealed record Lowered(List<Activity> Slots, IReadOnlyList<int> Roots, int Result,
    EntryPackage? Decoder, string? Endpoint, byte[] Manifest, int Operations)
{
    internal byte[] Wasm()
    {
        var response = Decoder == null ? null : BrowserWasm.EmitStandalone(Decoder, Decoder.Exports.Single());
        return new Emitter(new Linker(response, Manifest, Operations), Slots, Roots, Result).Build();
    }
}

// Lower the live, straight-line part of the verified entry. Every host
// occurrence keeps its own ID. Previous, After and Inputs are distinct
// in the plan and apply in that order before a consumer can run.
internal static class Lowering
{
    internal const string Read = "Give.Console.ReadLine";
    internal const string Send = "Give.Http.SendV3";
    internal const string Write = "Give.Console.WriteLine";

    internal static Lowered Build(EntryPackage package, Plan plan, string? endpoint)
    {
        var entry = package.Exports.Single();
        string owner = "host." + entry[..^5] + ".Console.";
        // Link checked the fully qualified names and signatures. Only that
        // caller's authorized hooks can become portable operation names.
        Activity Normalize(Activity a) => a.Effect == Effect.Pure ? a : a with
        {
            Name = a.Name switch
            {
                "host.Give.Http.SendV3" => Send,
                var name when name == owner + "ReadLine" => Read,
                var name when name == owner + "WriteLine" => Write,
                _ => throw new InvalidDataException($"Unknown host operation {a.Name}.")
            }
        };
        var cells = plan.Steps.Select(s => Normalize(s.Activity)).ToArray();
        Activity At(int id) => cells[id - 1];
        string TextSource(int id)
        {
            // Inspect the original text representation through helper returns.
            // All intervening copies still execute their own prerequisites.
            var source = At(id);
            while (source is { Name: "Copy", Type: "text" }) source = At(source.Inputs.Single());
            return source.Name;
        }
        if (plan.Steps.Any(s => !s.Activity.Guards.IsEmpty || !s.Activity.Groups.IsDefault ||
            !s.Predecessors.IsDefaultOrEmpty))
            throw new InvalidDataException("Branches and grouped receivers require a different scheduler.");

        var slices = new Slices(package, plan);
        var decoders = new Dictionary<int, (int Request, HashSet<int> Covered)>();
        EntryPackage? response = null;
        foreach (var a in cells)
        {
            if (a.Name == Send)
            {
                if (endpoint == null)
                    throw new InvalidDataException("Give.Http.SendV3 requires an explicit --allow-get NAME.");
                if (a.Inputs.Select(id => slices.Constant(id, a)).ToArray() is not
                    ["GET", string name, "", byte[] { Length: 0 }, byte[] { Length: 0 }, 16] || name != endpoint)
                    throw new InvalidDataException($"Only GET {endpoint} with a 16-byte limit is granted.");
            }
            else if (a.Name == "ParseInt" && TextSource(a.Inputs.Single()) != Read)
            {
                // Identify the packet through value inputs only. An earlier
                // GET in a serial region is an obligation, not the packet.
                var request = Packet(a);
                var decoder = slices.Response(a.Id, request, out var covered);
                if (response != null && !response.Write().AsSpan().SequenceEqual(decoder.Write()))
                    throw new InvalidDataException("Expected a common HTTP response decoder.");
                response = decoder;
                decoders.Add(a.Id, (request.Id, covered));
            }
        }
        if (response == null && cells.Any(a => a.Name == Send))
            throw new InvalidDataException("Expected an integer HTTP response.");

        var live = plan.Roots.ToHashSet();
        List<Activity> slots = [];
        foreach (var step in plan.Steps.Reverse())
        {
            var a = At(step.Activity.Id);
            if (!live.Contains(a.Id)) continue;
            if (decoders.TryGetValue(a.Id, out var decoder))
            {
                // Keep transport settlement separate from decoding failure.
                // The latter belongs to this consumer, not the HTTP receiver.
                a = a with { Name = "Decode", Inputs = [decoder.Request], After = [] };
            }
            else
            {
                // A serial join can include intermediate HTTP fields as well
                // as the complete parse. The decoder already checks them.
                var after = a.After.Where(id => !a.After.Any(other => other != id &&
                    decoders.TryGetValue(other, out var otherDecoder) && otherDecoder.Covered.Contains(id)));
                a = a with { After = [.. after] };
                switch (a.Name)
                {
                    case Send: a = a with { Inputs = [] }; break; // statically checked grant
                    case Read: break;
                    case Write when TextSource(a.Inputs.Single()) is "Text" or "FormatInt": break;
                    case "Text" when a.Text != null: break;
                    case "Copy" when a.Type == "text": break;
                    case "ParseInt" when TextSource(a.Inputs.Single()) == Read: break;
                    case "FormatInt": break;
                    case "Copy" or "Const" or "Add" or "Sub" or "Mul" when a.Type == "int": break;
                    default: throw new InvalidDataException($"Unsupported pending operation at {a.Id}: {a.Name}.");
                }
            }
            if (step.Previous is int previous) a = a with { After = a.After.Insert(0, previous) };
            live.UnionWith(a.After);
            live.UnionWith(a.Inputs);
            slots.Add(a);
        }
        slots.Reverse();
        var operations = slots.Where(a => a.Effect != Effect.Pure).Select(a =>
            a.Name == Send
                ? (object)new { id = a.Id, operation = a.Name, resource = a.Resource, endpoint, maxBytes = 16 }
                : new { id = a.Id, operation = a.Name, resource = a.Resource }).ToArray();
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, entry, operations });
        return new(slots, plan.Roots, plan.Result, response, endpoint, manifest, operations.Length);

        Activity Packet(Activity parse)
        {
            HashSet<int> needed = [parse.Id];
            Activity? packet = null;
            for (int id = parse.Id; id > 0; id--)
            {
                if (!needed.Contains(id)) continue;
                var activity = At(id);
                if (activity.Effect == Effect.Pure) needed.UnionWith(activity.Inputs);
                else if (activity.Name == Send && packet == null) packet = activity;
                else throw new InvalidDataException("Expected a single HTTP packet per response.");
            }
            return packet ?? throw new InvalidDataException("Expected a line read or HTTP packet.");
        }
    }
}
