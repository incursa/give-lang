// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Monad.Computation.Proofs;

public static class ProofModelChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }

        void Reject(Action action, string why)
        {
            try { action(); }
            catch (InvalidDataException) { checks++; return; }
            throw new Exception("Accepted invalid theorem document: " + why);
        }

        static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
        static ProofTerm Var(string name) => new("Var", "int", [], name);
        static ProofTerm Eq(ProofTerm a, ProofTerm b) => new("Eq", "bool", [a,b]);
        var x = Var("x");
        var zero = new ProofTerm("Const", "int", [], Number: 0);
        var add = new ProofTerm("Add", "int", [x,zero]);
        var lemma = new ProofTheorem("Rates.Same", [new("x","int")], [], Eq(add,x),
            [new("AddZero", [], [x])], "none");
        var use = new ProofStep("Use", [], [x], lemma.Name);
        var rule = lemma with { Name = "Rates.UseSame", Steps = [use], Rewrite = "forward" };
        var pair = new ProofModel([lemma,rule]);
        static ProofModel One(ProofTheorem item) => new([item]);

        // Independent spelling of the wire. Optional attributes are absent.
        const string variable = """{"op":"Var","type":"int","args":[],"name":"x"}""";
        const string literal = """{"op":"Const","type":"int","args":[],"number":0}""";
        const string plus = """{"op":"Add","type":"int","args":[""" + variable + "," + literal + "]}";
        const string equality = """{"op":"Eq","type":"bool","args":[""" + plus + "," + variable + "]}";
        const string gold = """{"schema":"give.theorems.v1","theorems":[{"name":"Rates.Same","parameters":[{"name":"x","type":"int"}],"premises":[],"conclusion":""" +
            equality + ""","steps":[{"kind":"AddZero","references":[],"arguments":[""" + variable + """]}],"rewrite":"none"}]}""";
        Check(One(lemma).Write().SequenceEqual(Utf8(gold)), "Canonical lemma bytes");
        var wire = pair.Write();
        var read = ProofModel.Read(wire);
        Check(read.Theorems is [{ Rewrite: "none" }, { Rewrite: "forward", Steps: [{ Lemma: "Rates.Same" }] }] &&
            wire.SequenceEqual(read.Write()), "Declaration order or lemma reference lost");
        Array.Clear(wire);
        Check(read.Write().SequenceEqual(pair.Write()), "Retained a mutable wire buffer");
        var reordered = gold.Replace(variable, """{ "name":"x", "args":[], "type":"int", "op":"Var" }""")
            .Replace("""{"schema":"give.theorems.v1","theorems":""", """{ "theorems" : """);
        reordered = "\n" + reordered[..^1] + ", \"schema\": \"give.theorems.v1\" }\n";
        Check(Utf8(gold).SequenceEqual(ProofModel.Read(Utf8(reordered)).Write()), "Property order or whitespace");
        Check(ProofModel.Read(Utf8(gold.PadRight(ProofModel.MaxBytes))).Write().SequenceEqual(Utf8(gold)),
            "Inclusive document bound");
        Reject(() => ProofModel.Read(Utf8(gold.PadRight(ProofModel.MaxBytes + 1))), "byte limit");
        Reject(() => ProofModel.Read([]), "empty bytes");
        var invalidUtf8 = Utf8(gold);
        invalidUtf8[gold.IndexOf("Rates", StringComparison.Ordinal)] = 0xff;
        Reject(() => ProofModel.Read(invalidUtf8), "bad UTF-8");
        foreach (string bad in new[]
        {
            gold + "{}", gold[..^1], gold + "/* */", gold.Replace("v1", "v2"),
            gold.Replace("\"schema\"", "\"Schema\""), gold.Replace("Rates.Same", @"Rates.\uD800"),
            gold.Replace("\"number\":0", "\"number\":0.0"), gold.Replace("\"number\":0", "\"number\":2147483648"),
            gold.Replace("\"op\":\"Var\"", "\"op\":\"Var\",\"op\":\"Var\""),
            gold.Replace("\"theorems\":", "\"theorems\":[],\"theorems\":"),
            gold.Replace("\"kind\":", "\"lemma\":null,\"kind\":"),
            gold.Replace("\"args\":[]", "\"args\":[],\"args\":[]"),
            gold.Replace("\"premises\":[]", "\"premises\":[null]"),
            gold.Replace("\"references\":[]", "\"references\":[\"0\"]"),
            gold.Replace("\"steps\":[", "\"steps\":[null,"),
            gold.Replace("\"rewrite\":", "\"unknown\":1,\"rewrite\":")
        }) Reject(() => ProofModel.Read(Utf8(bad)), "JSON shape or encoding");

        // Every required property must be present even if empty. Check each
        // record independently, including nested terms and parameters.
        Func<JsonNode, JsonObject>[] objects =
        [
            n => n.AsObject(), n => n["theorems"]![0]!.AsObject(),
            n => n["theorems"]![0]!["parameters"]![0]!.AsObject(),
            n => n["theorems"]![0]!["conclusion"]!.AsObject(),
            n => n["theorems"]![0]!["steps"]![0]!.AsObject()
        ];
        foreach (var select in objects)
        {
            var doc = JsonNode.Parse(gold)!;
            var obj = select(doc);
            foreach (string key in obj.Select(p => p.Key).ToArray())
            {
                var prior = obj[key];
                obj.Remove(key);
                Reject(() => ProofModel.Read(Utf8(doc.ToJsonString())), "missing " + key);
                obj[key] = null;
                Reject(() => ProofModel.Read(Utf8(doc.ToJsonString())), "null " + key);
                obj[key] = prior;
            }
            obj["extra"] = true;
            Reject(() => ProofModel.Read(Utf8(doc.ToJsonString())), "unknown nested property");
        }

        // This codec checks a representation, not a derivation. Unknown
        // operations and unproved statements must still reach the checker.
        void RoundTrip(ProofModel model)
        {
            var bytes = model.Write();
            Check(ProofModel.Read(bytes).Write().SequenceEqual(bytes), "Unstable proof representation");
        }
        var uncheckedJson = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        void BadShape(ProofModel model, string why)
        {
            Reject(() => model.Write(), why);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(
                new { schema = ProofModel.Schema, theorems = model.Theorems }, uncheckedJson);
            Reject(() => ProofModel.Read(bytes), why);
        }
        static ImmutableArray<T> Many<T>(T value, int n) => [.. Enumerable.Repeat(value, n)];
        var part = new string('a', 64);
        var fullName = $"{part}.{part}.{part}.Valid";
        var slots = new ProofTerm("ColumnGet.int", "int", [new("Var","int[]",[],"data"),x]);
        var all = new ProofTerm("ForAll", "bool", [slots.Args[0], Eq(slots,x)], "x");
        RoundTrip(One(rule with
        {
            Name = fullName,
            Parameters = [new(part, "int[]"),new("_b2","bool")],
            Premises = [all],
            Conclusion = Eq(slots, new("Const","int",[],Number: int.MinValue)),
            Steps = [new("Fresh", [1,0], [zero with { Number = int.MaxValue }], fullName)]
        }));
        foreach (string bad in new[] { "", "Single", "A..B", ".X", "Y.", "a.2", "a.ş", "a.b-c", fullName+"x", part+"q.z" })
            BadShape(One(rule with { Name = bad }), "qualified name " + bad);
        foreach (var bad in new[]
        {
            rule with { Parameters = [new("a.b","int")] },
            rule with { Parameters = [new("x","Int")] },
            rule with { Conclusion = x with { Name = "0" } },
            rule with { Conclusion = x with { Op = "Op." } },
            rule with { Conclusion = x with { Type = "Int32" } },
            rule with { Steps = [use with { Lemma = "NoNamespace" }] },
            rule with { Steps = [use with { Kind = "Not.Valid" }] },
            rule with { Rewrite = "Forward" },
            rule with { Parameters = Many(new ProofParameter("v","int"),9) },
            rule with { Premises = Many(x,17) },
            rule with { Steps = Many(use,17) },
            rule with { Steps = [use with { References = Many(0,17) }] },
            rule with { Steps = [use with { Arguments = Many(x,9) }] },
            rule with { Conclusion = add with { Args = Many(x,9) } }
        }) BadShape(One(bad), "invalid label or overlong array");

        var wide = new ProofTerm("Other", "bool", Many(x,8));
        var step = new ProofStep("Other", Many(0,16), Many(x,8));
        RoundTrip(One(rule with
        {
            Parameters = [.. Enumerable.Range(0,8).Select(i => new ProofParameter("v"+i,"int"))],
            Premises = Many(wide,16), Conclusion = wide, Steps = Many(step,16)
        }));
        var declarations = new ProofModel([.. Enumerable.Range(0,32).Select(i => rule with { Name = "A.Rule" + i })]);
        RoundTrip(declarations);
        BadShape(new(declarations.Theorems.Add(lemma)), "33 theorems");

        // A caller constructing records directly has no JSON boundary.
        Reject(() => new ProofModel(default).Write(), "missing theorem array");
        Reject(() => new ProofModel([null!]).Write(), "null declaration");
        foreach (var bad in new[]
        {
            rule with { Name = null! }, rule with { Rewrite = null! },
            rule with { Parameters = default }, rule with { Parameters = [null!] },
            rule with { Premises = default }, rule with { Premises = [null!] },
            rule with { Conclusion = null! }, rule with { Conclusion = add with { Args = default } },
            rule with { Conclusion = add with { Args = [null!] } },
            rule with { Steps = default }, rule with { Steps = [null!] },
            rule with { Steps = [use with { References = default }] },
            rule with { Steps = [use with { Arguments = default }] },
            rule with { Steps = [use with { Arguments = [null!] }] }
        }) Reject(() => One(bad).Write(), "missing record or array");

        ProofModel Argument(ProofTerm t) => One(rule with { Steps = [use with { Arguments = [t] }] });
        var deep = x;
        for (int i = 1; i < 16; i++) deep = new("Wrap","int",[deep]);
        RoundTrip(Argument(deep));
        BadShape(Argument(new("Wrap","int",[deep])), "depth 17");
        // Shared references consume a node for every occurrence on the wire.
        var tree = x;
        for (int i = 0; i < 10; i++) tree = Eq(tree,tree);
        var full = rule with { Conclusion = tree, Premises = [x], Steps = [] };
        RoundTrip(One(full)); // 2047 + 1
        BadShape(One(full with { Premises = [x,x] }), "2049 term nodes");
        BadShape(new([full,lemma]), "node limit across declarations");
        var huge = x with { Op = fullName };
        for (int i = 0; i < 10; i++) huge = new(fullName,"int",[huge,huge]);
        Reject(() => One(full with { Conclusion = huge }).Write(), "encoded size");
        var dag = x;
        for (int i = 0; i < 15; i++) dag = new("Tree","int",Many(dag,8));
        Reject(() => Argument(dag).Write(), "shared expansion");
        return checks;
    }
}
