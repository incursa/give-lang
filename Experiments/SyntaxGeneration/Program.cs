// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Run(args);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Run(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("Supply a command and output directory.");
        var output = args[1];
        if (args[0] == "generate")
        {
            var seed = new Seed(["Schema.gv", "DocumentShapes.gv", "Generator.gv", "Machinery.gv", "SchemaCases.gv"],
                "Generation.Source", "Generation.Diagnostic");
            string[] diagnostics = [
                "duplicate kind", "duplicate slot", "unknown family", "token choices",
                "node cardinality", "separator", "token choices", "token choices",
                "invalid slot name", "empty family", "empty kind", "invalid kind name",
                "token cardinality", "choices on node", "unexpected separator", "reserved kind",
                "missing group", "group signature", "invalid kind name", "no required child",
                "invalid family", "invalid family", "unexpected separator", "group signature"
            ];
            for (int index = 0; index < diagnostics.Length; index++)
            {
                int example = index + 2;
                var issue = seed.Compare("Generation.Diagnostic", example);
                var partial = seed.Compare("Generation.Source", example);
                if (issue != diagnostics[index] || partial != "")
                    throw new Exception($"Bad schema {example} returned '{issue}' and {partial.Length} characters.");
                Console.WriteLine($"Refused schema {example} ({issue}), no output.");
            }
            Directory.CreateDirectory(output);
            for (var i = 0; i < 2; i++)
            {
                var problem = seed.Compare("Generation.Diagnostic", i);
                if (problem.Length != 0) throw new Exception(problem);
                var source = seed.Compare("Generation.Source", i);
                if (source.Length == 0) throw new Exception("Empty generation.");
                var file = Path.Combine(output, i == 0 ? "Syntax.gv" : "Optional.gv");
                File.WriteAllText(file, source, new UTF8Encoding(false, true));
            }
            Console.WriteLine("PASS checked and prepared generation for two descriptions.");
            return;
        }
        if (args[0] == "check")
        {
            var seed = new Seed(["../../examples/collections/Stack.gv", "Policy.gv",
                Path.Combine(output, "Syntax.gv"), "Observe.gv", "Consumer.gv", "Refusals.gv"],
                "Pilot.Inspect", "Pilot.Snapshots", "Pilot.Boundary", "Pilot.Refuse", "Pilot.Operators");
            var cases = Oracle.Check(seed);
            seed.Refusals("Pilot.Refuse", 34, 17, 18);
            Reference.Check(seed, cases);
            return;
        }
        if (args[0] is "documents" or "frontend")
        {
            var seed = new Seed(["../../examples/collections/Stack.gv", "Policy.gv",
                Path.Combine(output, "Syntax.gv"), "Observe.gv", "Consumer.gv", "Documents.gv", "Fixtures.gv",
                "DocumentRefusals.gv"],
                "Pilot.DemoTree", "Pilot.Fixture", "Pilot.ShelfDocument", "Pilot.RejectDocument");
            var documents = Oracle.CheckDocuments(seed);
            Reference.CheckDemo(documents);
            var fixtures = Oracle.CheckFixtures(seed);
            var shelf = Oracle.CheckShelf(seed);
            seed.Refusals("Pilot.RejectDocument", 21);
            if (args[0] == "frontend") FrontendComparison.Check(documents[0], fixtures, shelf);
            return;
        }
        if (args[0] == "optional")
        {
            var seed = new Seed(["../../examples/collections/Stack.gv", "Policy.gv",
                Path.Combine(output, "Optional.gv"), "Observe.gv", "OptionalConsumer.gv"],
                "Pilot.PrefixCase", "Pilot.Omitted");
            Oracle.CheckOptional(seed);
            return;
        }
        if (args[0] == "scale" && args.Length == 4)
        {
            var seed = new Seed(["../../examples/collections/Stack.gv", "Policy.gv",
                Path.Combine(output, "Syntax.gv"), "Observe.gv", "Consumer.gv", "Scale.gv"],
                "Pilot.Scale", "Pilot.DistantEdit");
            Scale.Check(seed, int.Parse(args[2]), int.Parse(args[3]));
            return;
        }
        throw new ArgumentException("Expected generate, check, documents, frontend, optional or scale with depth and width.");
    }
}
