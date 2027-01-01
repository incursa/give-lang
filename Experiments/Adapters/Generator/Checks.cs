// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Adapters;

internal static class Checks
{
    // Mutate the real library manifest and matching Delivery/adapter.json fixture.
    public static void Run(byte[] api, byte[] schema)
    {
        int count = 0;
        void Reject(string label, byte[] candidate, byte[] contract)
        {
            try { Schema.Load(candidate, contract); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                count++;
                return;
            }
            throw new InvalidOperationException($"Accepted mutation '{label}'.");
        }

        void Invalid(string label, Action<JsonNode> edit)
        {
            var node = JsonNode.Parse(schema)!;
            edit(node);
            Reject(label, api, JsonSerializer.SerializeToUtf8Bytes(node));
        }

        void Mismatch(string label, Action<JsonNode> edit)
        {
            var node = JsonNode.Parse(api)!;
            edit(node["exports"]![0]!);
            Reject(label, JsonSerializer.SerializeToUtf8Bytes(node), schema);
        }

        Mismatch("wrong export", x => x["name"] = "Unknown");
        Mismatch("return", x => x["returnKind"] = "bytes");
        Mismatch("async", x => x["isAsync"] = false);
        Mismatch("renamed parameter", x => x["parameters"]![2]!["name"] = "region");
        Mismatch("wrong kind", x => x["parameters"]![1]!["kind"] = "lines");
        Mismatch("missing parameter", x => x["parameters"]!.AsArray().RemoveAt(0));
        Mismatch("callback omitted", x => x["clrImports"] = new JsonArray());
        foreach (var (field, value) in new[] { ("name", "Lookup"), ("input", "lines"),
            ("secondInput", "text"), ("output", "text"), ("effect", "pure") })
            Mismatch(field, x => x["clrImports"]![0]![field] = value);
        Mismatch("explicit null", x => x["clrImports"]![0]!["secondInput"] = null);
        Mismatch("arity", x => x["clrImports"]![0]!.AsObject().Remove("secondInput"));

        foreach (string name in new[] { "", "class", "A.B", "É", "A\nFoo", "A;bad", "GetType", "Quote", "Decision" })
            Invalid("bad name " + name, x => x["facade"] = name);
        Invalid("wrong assembly", x => x["assembly"] = "Other");
        Invalid("wrong type", x => x["type"] = "Other.Type");
        Invalid("unknown key", x => x["async"] = true);
        Invalid("null", x => x["inputs"]![0] = null);
        Invalid("duplicate ABI", x => x["inputs"]![0]!["parameter"] = "zone");
        Invalid("field collision", x => x["outputs"]![1]!["name"] = "Order");
        Invalid("optional nominal", x => x["inputs"]![0]!["presence"] = "hasOrder");
        Invalid("bad bounds", x => x["inputs"]![0]!["max"] = 0);
        Invalid("unknown echo", x => x["outputs"]![0]!["whenPresent"] = "Zone");
        Invalid("bad product", x => x["outputs"]![1]!["product"]![0] = "TotalCents");
        Invalid("null callback arity", x => x["callbacks"]![0]!["secondInput"] = null);
        Invalid("zero version", x => x["version"] = 0);
        Invalid("approval as rejection", x => x["rejections"]![0]!["code"] = 0);
        Invalid("duplicate rejection", x => x["rejections"]!.AsArray().Add(new { code = 1, reason = "Invalid" }));
        Reject("duplicate key", api, Encoding.UTF8.GetBytes("{\"version\":4," + Encoding.UTF8.GetString(schema)[1..]));

        var generated = Emit.Render(Schema.Load(api, schema));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            if (generated.Contains('\r') || generated != Emit.Render(Schema.Load(api, schema)))
                throw new InvalidOperationException("Non-deterministic generation.");
        }
        finally { CultureInfo.CurrentCulture = previous; }
        Console.WriteLine($"{count} rejected mutations and deterministic generation passed.");
    }
}
