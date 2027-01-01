// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.AcceleratorHost;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;

internal static partial class Checks
{
    private static int count;

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        count++;
    }

    private static T Throws<T>(Action work, string? contains = null) where T : Exception
    {
        try { work(); }
        catch (T error) when (contains == null || error.Message.Contains(contains, StringComparison.Ordinal))
        {
            count++;
            return error;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name} {contains}.");
    }

    private const string Source = """
        namespace Samples;
        public record Result { bytes second; bytes combined; bytes first; }
        private bytes Half(bytes data) {
            var result = Utf8("");
            for (var i = 0; i < ByteCount(data); i++) {
                result = ConcatBytes(result, Byte(data[i] / 2));
            }
            return result;
        }
        public Result Process(bytes left, bytes right) {
            var x = Half(left);
            var y = Half(right);
            return Result(y, Half(ConcatBytes(x, y)), x);
        }
        public bytes Repeat(bytes data) {
            var x = Half(data);
            return Half(ConcatBytes(x, x));
        }
        public bytes Chain(bytes data) { return Half(Half(data)); }
        """;

    private static EntryPackage Bind(string source = Source, string entry = "Samples.Process", bool record = true)
    {
        var text = new SourceText(source, "Input.gv");
        return (record ? new GivePackage([text], recordEntries: [entry]) : new GivePackage([text], entries: [entry])).Model;
    }

    private static byte[][] Sample() => [[0, 1, 6, 17, 255], [255, 128, 7]];
    private static byte[][] Expected() => [[127, 64, 3], [0, 0, 1, 4, 63, 63, 32, 1], [0, 0, 3, 8, 127]];

    private static void Equal(GraphResult actual, params byte[][] expected)
    {
        Check(actual.Status == 0 && actual.Outputs.Length == expected.Length &&
            actual.Outputs.Zip(expected).All(pair => pair.First.SequenceEqual(pair.Second)), "Wrong result or field order.");
    }

    private static void Order(ByteGraph graph, GraphResult run)
    {
        var visited = run.Visits.ToDictionary(v => v.Slot);
        Check(visited.Count == graph.Nodes.Length, "A producer was skipped or repeated.");
        for (int i = 0; i < graph.Nodes.Length; i++)
        {
            var node = graph.Nodes[i];
            var step = visited[graph.InputCount + i];
            Check(step.End >= step.Start && (node.Transform != null || step.Route == Route.Cpu),
                "Invalid interval or device join.");
            foreach (int source in node.Sources)
                if (source >= graph.InputCount)
                    Check(visited[source].End <= step.Start, "A consumer raced its input.");
        }
    }

    private static void Main(string[] args)
    {
        bool physical = args.Contains("--opencl");
        string[] options = args.Where(a => a != "--opencl").ToArray();
        string filter = options switch
        {
            [] => "all",
            ["--filter", "graph" or "placement" or "recovery" or "device" or "grouped" or "diagnostics" or "fallback"
                or "layered" or "nested"] => options[1],
            _ => throw new ArgumentException("Expected [--opencl] [--filter graph|placement|recovery|device|grouped|diagnostics|fallback|layered|nested].")
        };
        if (filter is "all" or "graph" or "placement" or "recovery") ByteGraphs(filter);
        if (filter is "all" or "layered") Layered(physical);
        if (filter is "all" or "diagnostics") Diagnostics();
        if (filter is "all" or "fallback") CpuFallback();
        if (filter is "all" or "device")
        {
            DriverErrors();
            Commands(physical);
            if (physical) Physical();
        }
        if (filter is "all" or "grouped") Grouped(physical);
        if (filter is "all" or "nested") Nested(physical);
        Console.WriteLine($"{count} accelerator checks passed.");
    }

    private static void ByteGraphs(string filter)
    {
        var model = Bind();
        var plan = new GraphPlan(model);
        var saved = model.Write();
        var reopened = new GraphPlan(EntryPackage.Read(saved));
        Check(plan.ModelId == reopened.ModelId, "Reopening changed model identity.");
        Equal(new GraphRunner(plan).Run(Sample(), Mode.Cpu), Expected());
        if (filter is "all" or "graph")
        {
            Eligibility();
            Scheduling(reopened);
            Overlap(reopened);
            Reference();
        }
        if (filter is "all" or "recovery")
        {
            Recovery(reopened);
            Refusals(reopened);
        }
        if (filter is "all" or "placement")
        {
            Placement(reopened);
            Automatic(reopened);
        }
        Check(model.Write().SequenceEqual(saved), "Placement changed the package.");
    }
}
