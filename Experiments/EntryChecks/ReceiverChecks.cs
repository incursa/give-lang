// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

// Source-free design probe. A private intermediate product lets an ordinary
// retained call demand the validator without requiring every receiver field.
// No special type name, consumer convention or new instruction is involved.
internal static class ReceiverChecks
{
    private const string Pair = "record.Pair.first.int.spare.int@unit.Values";
    private const string Receiver = "record.CheckedPair.valid.int.value.(Pair.first.int.spare.int)@unit.Values";

    private static Activity Arg(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Number(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
    private static Activity Use(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("Receiver demand: " + reason);
    }
    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected a model rejection.");
    }

    // Require is executable. The integer field is a reference to its outcome
    // in this program, never evidence that an unrelated product is valid.
    private static NamedPlan Make(bool checkSpare = false) => new("Values.Make", Plan.Create([
        Arg(1), Arg(2), Number(3, 0), Use(4, "Greater", "bool", checkSpare ? 2 : 1, 3),
        Use(5, "Flag", "int", 4), Use(6, "Require", "int", 5, 5),
        Use(7, "Record", Pair, 1, 2) with { After = [6] },
        Use(8, "Record", Receiver, 6, 7) with { After = [6] }
    ], 8));

    private static NamedPlan Member(string name, bool constant, bool strict) =>
        new(name, Plan.Create([
            Arg(1, Receiver), Use(2, "Field.0", "int", 1), Use(3, "Field.1", Pair, 1),
            (constant ? Number(4, 7) : Use(4, "Field.0", "int", 3)) with { After = [strict ? 1 : 2] }
        ], 4));

    // Reuse the untouched field by reference. Before constructing the new
    // value, check the old receiver. The replacement owes its own validator.
    private static NamedPlan Replace() => new("Values.Replace", Plan.Create([
        Arg(1, Receiver), Arg(2), Use(3, "Field.0", "int", 1), Use(4, "Field.1", Pair, 1),
        Use(5, "Field.1", "int", 4),
        Use(6, "call.Values.Make", Receiver, 2, 5) with { After = [3] }
    ], 6));

    private static NamedPlan Route(string name)
    {
        var nodes = new List<Activity>
        {
            Arg(1), Arg(2), Use(3, "host.Spare", "int") with { Effect = Effect.Read },
            Use(4, "call.Values.Make", Receiver, 1, 3)
        };
        if (name == "Choose")
        {
            nodes.Add(Number(5, 42));
            nodes.Add(Use(6, "call.Values.Make", Receiver, 5, 3));
            nodes.Add(new(7, Form.Select, "Select", Receiver, [2, 4, 6], [], []));
        }
        if (name is "Replace" or "Handoff" or "Both")
            nodes.Add(Use(5, "call.Values.Replace", Receiver, 4, 2));
        int owner = nodes.Count;
        string operation = name is "Handoff" or "All" ? "All" : name is "Tag" or "Choose" ? "Tag" : "Get";
        nodes.Add(Use(owner + 1, "call.Values." + operation, "int", owner));
        if (name == "Both")
        {
            nodes.Add(Use(7, "call.Values.Get", "int", 4));
            nodes.Add(Use(8, "Add", "int", 6, 7));
        }
        int result = nodes.Count;
        // An independent ordered obligation must survive a failed result.
        // The second effect has a success edge as well as resource order.
        nodes.Add(Use(result + 1, "host.Audit", "int") with { Effect = Effect.Ordered, Resource = "log" });
        nodes.Add(Use(result + 2, "host.Publish", "int", result) with
            { Effect = Effect.Ordered, Resource = "log", After = [result] });
        return new("Api." + name, Plan.Create([.. nodes], result));
    }

    internal static void Test()
    {
        var routes = new[] { "Get", "Tag", "All", "Choose", "Replace", "Handoff", "Both" }.Select(Route).ToArray();
        var get = Member("Values.Get", false, false);
        var model = new EntryPackage([Make(), get, Member("Values.Tag", true, false),
            Member("Values.All", false, true), Replace(), .. routes], [.. routes.Select(r => r.Name)]);
        var bytes = model.Write();
        var app = EntryPackage.Read(bytes);
        Check(app.Version == "give.entries.v3" && bytes.SequenceEqual(app.Write()), "retained package");
        var spare = new HostBinding(new("host.Spare", [], "int", Effect.Read));
        var audit = new HostBinding(new("host.Audit", [], "int", Effect.Ordered, "log"), "journal");
        var publish = new HostBinding(new("host.Publish", ["int"], "int", Effect.Ordered, "log"), "journal");
        Reject(() => app.Link(["Api.Tag"], [audit, publish]));
        Reject(() => app.Link(["Values.Make"], []));
        // Matching field layouts from another namespace cannot substitute
        // for the selected receiver, even on a private call edge.
        var wrong = Plan.Create([Arg(1, Receiver.Replace("@unit.Values", "@unit.Elsewhere")), Number(2, 7)], 2);
        Reject(() => new EntryPackage([.. app.Definitions.Select(d => d.Name == get.Name ?
            new NamedPlan(get.Name, wrong) : d)], app.Exports));

        // An edit moving the validator to the other field must change
        // demand, including for a member that returns a constant.
        var updated = new EntryPackage([.. model.Definitions.Select(d => d.Name == "Values.Make" ?
            Make(checkSpare: true) : d)], model.Exports, model);
        Check(updated.Analyze("Api.Tag").Slots.Contains(3), "changed validator is active");
        Check(!model.Analyze("Api.Tag").Slots.Contains(3), "old snapshot is unchanged");
        var edited = EntryPackage.Read(updated.Write()).Link(["Api.Tag", "Api.Handoff"], [spare, audit, publish]);
        var linked = app.Link(app.Exports, [spare, audit, publish]);
        foreach (string name in app.Exports)
        {
            var summary = app.Analyze(name);
            bool strict = name is "Api.All" or "Api.Handoff";
            Check(summary.Slots.Contains(3) == strict, "spare in " + name);
            Check(summary.RequiredArguments.Contains(0), "receiver validation in " + name);
            Check(summary.Requirements.Any(r => r.Name == spare.Contract.Name),
                "unused binding in " + name);
        }

        int pairs = 0;
        void Scenario(string route, int n, int other, object expected, int? spareValue = null, int reads = 0, bool revised = false)
        {
            foreach (bool guided in new[] { false, true })
            {
                var actions = new List<string>();
                int attempts = 0;
                object Host(HostBinding binding, object[] inputs)
                {
                    switch (binding.Contract.Name)
                    {
                        case "host.Spare":
                            attempts++;
                            return spareValue ?? throw new IOException("spare");
                        case "host.Audit": actions.Add("audit"); return 1;
                        case "host.Publish": actions.Add("publish " + inputs[0]); return 1;
                        default: throw new Exception("Unexpected capability");
                    }
                }
                var runner = new EntryRunner((revised ? edited : linked)["Api." + route], Host);
                object actual;
                try { actual = guided ? runner.Run([n, other]) : runner.RunChecked([n, other]); }
                catch (Exception error) when (error is ContractException or IOException or OverflowException)
                {
                    actual = error.GetType();
                }
                string context = $"{route}({n}, {other}) guided={guided}";
                Check(actual.Equals(expected) && attempts == reads, $"result or reads for {context}: {actual}, {attempts}");
                Check(actions.SequenceEqual(expected is int ? ["audit", "publish " + expected] : new[] { "audit" }),
                    "completion for " + context);
            }
            pairs++;
        }
        Scenario("Get", 1, 0, 1);
        Scenario("Tag", 1, 0, 7);
        Scenario("Get", 0, 0, typeof(ContractException));
        Scenario("Tag", -1, 0, typeof(ContractException));
        Scenario("All", 1, 0, typeof(IOException), reads: 1);
        Scenario("All", 1, 0, 1, spareValue: 12, reads: 1);
        Scenario("All", 0, 0, typeof(ContractException));
        Scenario("Choose", 0, 0, 7);
        Scenario("Choose", 0, 1, typeof(ContractException));
        Scenario("Replace", 1, 8, 8);
        Scenario("Replace", 0, 8, typeof(ContractException));
        Scenario("Replace", 1, 0, typeof(ContractException));
        Scenario("Handoff", 1, 8, typeof(IOException), reads: 1);
        Scenario("Handoff", 1, 8, 8, spareValue: 12, reads: 1);
        Scenario("Handoff", 1, -1, typeof(ContractException));
        Scenario("Both", 1, 8, 9);
        Scenario("Both", int.MaxValue, 1, typeof(OverflowException));
        Scenario("Tag", 1, 0, typeof(IOException), reads: 1, revised: true);
        Scenario("Tag", 1, 0, typeof(ContractException), spareValue: 0, reads: 1, revised: true);
        Scenario("Tag", 1, 0, 7, spareValue: 3, reads: 1, revised: true);
        Scenario("Handoff", 1, 8, 8, spareValue: 3, reads: 1, revised: true);
        Console.WriteLine($"PASS {pairs} direct receiver pairs, validation, update, strict handoff and publication");
    }
}
