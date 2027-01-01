// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

const string quote = "Shipping.Quote", total = "Gauges.CorrectedTotal";
int checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    checks++;
}

static SourceText Load(string name) => new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name)), name);

static SourceText Edit(SourceText file, string before, string after)
{
    if (!file.Text.Contains(before, StringComparison.Ordinal)) throw new Exception("Missing edit target " + before);
    return new(file.Text.Replace(before, after, StringComparison.Ordinal), file.Path);
}

void Reject(string label, Action action, string? reason = null)
{
    try { action(); }
    catch (InvalidDataException error) when (reason == null || error.Message.Contains(reason, StringComparison.Ordinal))
    {
        checks++;
        Console.WriteLine($"PASS rejected {label} ({error.Message.Split('\n')[0]})");
        return;
    }
    throw new Exception("Unexpected acceptance of " + label);
}

EntryPackage Read(GivePackage package, params string[] expected)
{
    var bytes = package.Model.Write();
    var model = EntryPackage.Read(bytes);
    Check(bytes.SequenceEqual(model.Write()), "Unstable package round trip");
    Check(model.Exports.Order().SequenceEqual(expected.Order()), "Unexpected public surface");
    foreach (var entry in expected)
        Check(model.Analyze(entry).Requirements.IsEmpty, "Unexpected provider on " + entry);
    return model;
}

void Run(EntryPackage model, string entry, params (object[] Args, object Value)[] cases)
{
    var runner = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Host call"));
    foreach (var (input, expected) in cases)
    foreach (var strict in new[] { true, false })
    {
        object value;
        try { value = strict ? runner.RunChecked(input) : runner.Run(input); }
        catch (Exception e) when (expected is Type) { value = e.GetType(); }
        Check(value.Equals(expected), $"{entry}({string.Join(",", input)}) checked={strict} expected {expected}, got {value}");
    }
}

var library = Load("Page.gv");
var shipping = Load("Shipping.gv");
var gauges = Load("Gauges.gv");
static string Pin(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
GiveModule Pack(SourceText file)
{
    var wire = GiveModule.Create("Give.Collections", [file]).Write();
    Check(JsonNode.Parse(wire)!["schema"]!.GetValue<string>() == "give.module.v12", "Expected template module");
    var module = GiveModule.Read(wire, Pin(wire));
    Check(wire.SequenceEqual(module.Write()), "Template module round trip");
    return module;
}

var module = Pack(library);
var first = new GivePackage([shipping, library, gauges]);
var both = Read(first, quote, total);
var declarations = first.SourceTree(library.Path) ?? throw new Exception("Missing shared source");
Check(declarations.ToFullString() == library.Text, "Changed library source");
var update = declarations.Root.Functions.Single(f => f.Name.Text == "With");
Check(!first.VisibleFrom(library.Path).Any(), "Clients visible in library");
foreach (var client in new[] { shipping, gauges })
{
    var tree = first.SourceTree(client.Path) ?? throw new Exception("Missing " + client.Path);
    Check(tree.ToFullString() == client.Text && tree.Diagnostics.IsEmpty, "Lost client syntax");
    var calls = tree.Root.DescendantNodes().OfType<InvocationSyntax>().Where(c => c.TypeArgument != null).ToArray();
    Check(calls.Select(c => c.Name.Text).ToHashSet().SetEquals(["Page", "At", "With"]), "Missing template use");
    foreach (var call in calls)
    {
        var argument = call.TypeArgument!;
        Check(client.Text.Substring(argument.Span.Start, argument.Span.Length) == argument.Text, "Type argument offset");
    }
    var imported = first.VisibleFrom(client.Path).ToArray();
    Check(imported.Length == 3 && imported.All(x => x.Source.Path == library.Path), "Unexpected visible declarations");
    foreach (var (_, declaration) in imported)
    {
        var name = declaration switch
        {
            FunctionSyntax { TypeParameter: not null } f => f.Name,
            TypeDeclarationSyntax { TypeParameter: not null } t => t.Name,
            _ => throw new Exception("Expected open declarations")
        };
        Check(library.Text.Substring(name.Span.Start, name.Span.Length) == name.Text, "Import declaration offset");
    }
}
Console.WriteLine("PASS imported syntax, visibility and offsets");

(object[], object)[] prices = [
    (["pickup"], 0), (["ground"], 120), (["rail"], 230), (["train"], 270), (["air"], 590),
    (["boat"], 90), (["courier"], 415), (["bike"], 65), (["overnight"], 820),
    ([""], -1), (["Train"], -1), (["🚆"], -1)
];
(object[], object)[] volumes = [
    ([0, 11], 44), ([1, 0], 29), ([2, 4], 28), ([3, 3], 33), ([4, 18], 43),
    ([5, 4], 37), ([6, 5], 36), ([7, 10], 36), ([-1, 60], 33), ([8, 50], 33),
    ([int.MinValue, int.MaxValue], 33), ([int.MaxValue, 20], 33),
    ([2, int.MaxValue], typeof(OverflowException)), ([2, 9], 33)
];
Run(both, quote, prices);
Run(both, total, volumes);
Run(Read(new GivePackage([library, shipping]), quote), quote, prices);
Run(Read(new GivePackage([gauges, library]), total), total, volumes);
var pinned = new GivePackage([shipping, gauges], modules: [module]);
var restored = Read(pinned, quote, total);
Check(both.Write().SequenceEqual(restored.Write()), "Source and pinned packages differ");
Run(restored, quote, prices);
Run(restored, total, volumes);
Run(Read(new GivePackage([shipping], modules: [module]), quote), quote, prices);
Run(Read(new GivePackage([gauges], modules: [module]), total), total, volumes);
Console.WriteLine("PASS separate and combined clients, source and pinned, checked and prepared");

EntryPackage Rebuild(SourceText source, SourceText tariff)
{
    var warm = new GivePackage([tariff, source, gauges], first);
    var cold = new GivePackage([tariff, source, gauges]);
    Check(warm.Model.Write().SequenceEqual(cold.Model.Write()), "Stale incremental result");
    var next = source == library ? module : Pack(source);
    var resealed = new GivePackage([tariff, gauges], pinned, modules: [next]);
    Check(cold.Model.Write().SequenceEqual(resealed.Model.Write()), "Stale pinned rebuild");
    return Read(warm, quote, total);
}

var offer = Edit(Edit(shipping, "\"train\"", "\"express\""), "Rate(270, 3)", "Rate(305, 2)");
Run(Rebuild(library, offer), quote, (["express"], 305), (["train"], -1), (["rail"], 230));
// A body-only edit changes the first read to use the second field in both clients.
var redirect = Edit(library, "{ items.a } else", "{ items.b } else");
var changed = Rebuild(redirect, shipping);
Run(changed, quote, (["pickup"], 120), (["rail"], 230));
Run(changed, total, ([0, 11], 33), ([2, 4], 28));
// Changing just With also invalidates the precomputed tariff.
var keepOld = Edit(library, "{ " + update.Parameters[^1].Text + " } else { items.c }", "{ items.c } else { items.c }");
var retained = Rebuild(keepOld, shipping);
Run(retained, quote, (["train"], -1), (["rail"], 230));
Run(retained, total, ([2, 4], 33), ([0, 11], 44));
Run(Read(first, quote, total), quote, (["pickup"], 0), (["train"], 270));
Run(both, total, ([0, 11], 44));
Console.WriteLine("PASS changed consumer and shared helper, original preserved");

var lazy = Edit(gauges, "Samples, station, volume", "Samples, station, 1 / volume");
Run(Read(new GivePackage([library, lazy]), total), total,
    ([-1, 0], 33), ([8, 0], 33), ([0, 0], typeof(DivideByZeroException)), ([0, 1], 34));
Console.WriteLine("PASS unselected replacement stays dormant");

var invalid = Edit(shipping, "Rate(270, 3)", "Rate(270, 0)");
Reject("invalid nested rate", () => _ = new GivePackage([invalid, library, gauges], first), "GV2015");
Reject("missing library", () => _ = new GivePackage([shipping]));
Reject("missing import", () => _ = new GivePackage([library, Edit(gauges, "import Give.Collections;", "")]));
Reject("selecting an open helper", () => _ = new GivePackage([library, shipping], entries: ["Give.Collections.At"]));
var host = Edit(library, "namespace Give.Collections;", "namespace Give.Collections;\nread int Sensor(int n);");
var effect = Edit(host, "if (i < 4)", "if (Sensor(i) < 4)");
Reject("read in shared lookup", () => _ = new GivePackage([effect, gauges]));
Reject("packing read in shared lookup", () => GiveModule.Create("Give.Collections", [effect]));
Reject("invalid rate with module", () => _ = new GivePackage([invalid, gauges], pinned, modules: [module]), "GV2015");
Reject("extending sealed namespace", () => _ = new GivePackage([library, shipping], modules: [module]), "sealed");
var editedBytes = Pack(redirect).Write();
Reject("stale pin", () => GiveModule.Read(editedBytes, Pin(module.Write())), "SHA-256");

// The reader must compare the declared signature with the source even if the new digest matches.
var doc = JsonNode.Parse(module.Write())!;
doc["exports"]![0]!["result"] = "int";
var candidate = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(doc);
Reject("inconsistent template result", () => GiveModule.Read(candidate, Pin(candidate)), "metadata");
Console.WriteLine($"PASS {checks} shared source and module checks");
