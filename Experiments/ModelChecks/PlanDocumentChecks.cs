// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Computation;

internal static class PlanDocumentChecks
{
    private static Activity Arg(int id, string type) =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + reason);
    }

    private static void RoundTrip(int version, Plan plan)
    {
        var export = new NamedPlan("Probe.Emit", plan);
        string encoded = PlanDocument.Write([export]);
        var bytes = Encoding.UTF8.GetBytes(encoded);
        if (JsonElement.Parse(bytes).GetProperty("schema").GetString() != $"monad.computation.v{version}" ||
            encoded.Contains('\r') || PlanDocument.Write(PlanDocument.Read(bytes)) != encoded)
            throw new Exception($"Unstable plan document v{version}.");

        string generic = PlanDocument.WriteGeneric([export]);
        var legacy = PlanDocument.ReadGeneric(Encoding.UTF8.GetBytes(generic));
        if (PlanDocument.WriteGeneric(legacy) != generic || (version <= 5) != (generic == encoded))
            throw new Exception($"Changed generic meaning for plan v{version}.");
        if (version <= 5) return;
        Reject(() => PlanDocument.ReadGeneric(bytes), "checked operations in a legacy document");
        Reject(() => PlanDocument.Read(Encoding.UTF8.GetBytes(generic)), "downgraded operation schema");
        Reject(() => PlanDocument.Write(legacy), "implicit promotion of generic names");
    }

    internal static void Run()
    {
        // A producer can supply a body without using the serializer or a frontend.
        const string source = """
            {"schema":"monad.computation.v1","exports":[{"name":"Browser.main","plan":{
              "steps":[
                {"activity":{"id":1,"form":"argument","name":"Parameter","type":"text",
                  "inputs":[],"guards":[],"after":[],"effect":"pure","resource":null,"literal":0},"previous":null},
                {"activity":{"id":2,"form":"apply","name":"Utf8","type":"bytes",
                  "inputs":[1],"guards":[],"after":[],"effect":"pure","resource":null,"literal":null},"previous":null}
              ],"result":2,"roots":[2]}}]}
            """;
        var independent = PlanDocument.Read(Encoding.UTF8.GetBytes(source));
        if (!JsonElement.DeepEquals(JsonElement.Parse(source), JsonElement.Parse(PlanDocument.Write(independent))))
            throw new Exception("The independently authored compiler signature changed.");
        RoundTrip(1, independent.Single().Plan);

        Activity Write(int id, params string[] groups) =>
            new(id, Form.Apply, "host.Write", "int", [1], [], [], Effect.Ordered, "io") { Groups = [.. groups] };
        var join = Plan.Create([Arg(1, "int"), Write(2, "left"), Write(3, "right"), Write(4, "left", "right")], 1);
        RoundTrip(2, join);
        RoundTrip(3, Plan.Create([new Activity(1, Form.Constant, "Text", "text", [], [], [])
            { Text = "a\0\U0001F4E6" }], 1));
        RoundTrip(4, Plan.Create([new Activity(1, Form.Constant, "Bytes", "bytes", [], [], [])
            { Bytes = new([0, 127, 128, 255]) }], 1));
        RoundTrip(5, Plan.Create([new Activity(1, Form.Constant, "Lines", "lines", [], [], [])
            { Bytes = LineConstants.Encode(["", "two"]) }], 1));
        RoundTrip(6, Plan.Create([Arg(1, "bytes"), Arg(2, "bytes"),
            new(3, Form.Apply, "ColumnAppend.bytes", "bytes", [1, 2], [], [])], 3));
        RoundTrip(7, Plan.Create([Arg(1, "text"), Arg(2, "int"), Arg(3, "int"),
            new(4, Form.Apply, "CodePointRange", "text", [1, 2, 3], [], [])], 4));
        RoundTrip(8, Plan.Create([Arg(1, "int"), Arg(2, "int"),
            new(3, Form.Apply, "CountAppend", "int", [1, 2], [], [])], 3));

        foreach (var malformed in new[] {
            source.Replace("\"roots\":[2]", "\"roots\":[1]"),
            source.Replace("\"previous\":null", "\"previous\":1"),
            source.Replace("\"inputs\":[1]", "\"inputs\":[2]")
        })
        {
            var bytes = Encoding.UTF8.GetBytes(malformed);
            Reject(() => PlanDocument.Read(bytes), "inconsistent checked body");
            Reject(() => PlanDocument.ReadGeneric(bytes), "inconsistent generic body");
        }
        Console.WriteLine("PASS independent plan documents v1 through v8 and explicit legacy profiles");
    }
}
