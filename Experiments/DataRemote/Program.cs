// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Globalization;
using Monad.Compiler;
using Monad.Data;

namespace Monad.DataRemote;

internal sealed record Quote(DataReport Report, string[] Trace);

internal static class Program
{
    private const string Usage = "Monad.DataRemote demo UNITS [--serial] [--demand deferred|prefetch|eager] [--json] | test";

    internal static DataGraph Compile(bool serial)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "examples", serial ? "serial.msf" : "quote.msf");
        var tree = SyntaxTree.ParseText(File.ReadAllText(path), path);
        var analysis = DataCompiler.Analyze(tree);
        if (analysis.Graph is not { } graph || !analysis.Diagnostics.IsEmpty)
            throw new InvalidDataException(string.Join(Environment.NewLine, analysis.Diagnostics.Select(tree.SourceText.Format)));
        DataVerifier.Verify(graph);
        return graph;
    }

    internal static async Task<Quote> RunAsync(DataGraph graph, string units, Fixture? fixture = null,
        Action<string>? observe = null, DemandMode mode = DemandMode.Deferred)
    {
        if (units.Length is < 1 or > 10 ||
            !int.TryParse(units, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ||
            n.ToString(CultureInfo.InvariantCulture) != units)
            throw new ArgumentException("Expected a canonical nonnegative Int32 unit count.");
        int rate = graph.Nodes.Single(node => node.Op == "ReadText" && node.Resource == "rate").Id;
        var trace = new ConcurrentQueue<string>();
        Exception? observerError = null;
        void Mark(string name)
        {
            trace.Enqueue(name);
            try { observe?.Invoke(name); }
            catch (Exception error) { Interlocked.CompareExchange(ref observerError, error, null); }
        }
        void Record(DataEvent e)
        {
            if (e.Kind is "publish" or "cancel-request" or "drain") Mark(e.Kind);
            else if (e.Id == rate) Mark($"rate-{e.Kind}");
        }

        // Keep even listener creation behind the same demand boundary as the HTTP request.
        async Task<string> Read(string resource, CancellationToken stop)
        {
            await using var supplier = await Supplier.StartAsync(Mark, fixture);
            return await supplier.ReadAsync(resource, stop);
        }
        var report = await DataRuntime.RunAsync(graph, units, Read, Record, mode);
        if (observerError != null) throw new InvalidOperationException("Trace observer failed.", observerError);
        return new(report, trace.ToArray());
    }

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["test"])
            {
                await Checks.Test().WaitAsync(TimeSpan.FromSeconds(60));
                return 0;
            }
            if (args is not ["demo", var units, ..]) throw new ArgumentException(Usage);
            bool serial = false, json = false;
            DemandMode? mode = null;
            for (int i = 2; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--serial" && !serial) serial = true;
                else if (arg == "--json" && !json) json = true;
                else if (arg == "--demand" && mode == null && i + 1 < args.Length) mode = DemandPolicy.Parse(args[++i]);
                else throw new ArgumentException(Usage);
            }
            var quote = await RunAsync(Compile(serial), units, observe: json ? null : Console.WriteLine,
                mode: mode ?? DemandMode.Deferred);
            if (json) Console.WriteLine(Format.Json(quote));
            else
            {
                foreach (var e in quote.Report.Events.Where(e => e.Kind == "failed"))
                    Console.Error.WriteLine($"Step {e.Id} failed: {e.Error}");
                Console.WriteLine($"Quote for {units} units: {quote.Report.Result ?? "unavailable"}");
                Console.WriteLine($"Scope {(quote.Report.Success ? "succeeded" : "failed")}");
            }
            return quote.Report.Success ? 0 : 2;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(args is ["test"] ? error.ToString() : error.Message);
            return 1;
        }
    }
}
