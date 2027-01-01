// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.AcceleratorHost;

internal static class Program
{
    private const string Usage = "Expected cpu|gpu|compare|auto|explain (--graph ENTRY SOURCE.gv | --model PACKAGE) [INPUT ...]";

    private static byte[] Read(string path, int maximum)
    {
        using var file = File.OpenRead(path);
        long length = file.Length;
        if (length > maximum) throw new InvalidDataException($"Expected at most {maximum} bytes in {path}.");
        var input = new byte[length];
        file.ReadExactly(input);
        if (file.ReadByte() != -1) throw new InvalidDataException($"File changed while reading {path}.");
        return input;
    }

    private static string? EstimateShape(string[] group, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { return string.Join(',', group.Select(path => new FileInfo(path).Length)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            // Metadata is only a hint. Read will report an input error in
            // call order, after earlier results have been published.
            return null;
        }
    }

    private static EntryPackage FromSource(string entry, string path)
    {
        var tree = GiveProject.LoadStandalone(path);
        bool bytes = tree.Root.Functions.Any(f => f.Name.Text == entry.Split('.').Last() && f.ReturnType?.Text == "bytes");
        return (bytes ? new GivePackage([tree.SourceText], entries: [entry]) :
            new GivePackage([tree.SourceText], recordEntries: [entry])).Model;
    }

    private static int Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            using Stream output = OperatingSystem.IsWindows() ? new WindowsOutput() : new UnixOutput(1);
            Run(args, output, Console.Error, stop.Token);
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or DeviceUnavailableException or NotSupportedException or ArgumentException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    internal static void Run(string[] args, Stream output, TextWriter trace, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (model, files) = args switch
        {
            [_, "--graph", var entry, var path, .. var rest] => (FromSource(entry, path), rest),
            [_, "--model", var path, .. var rest] => (EntryPackage.Read(Read(path, EntryPackage.MaxBytes)), rest),
            _ => throw new InvalidDataException(Usage)
        };
        var plan = new GraphPlan(model);
        var graph = plan.Graph;
        int width = graph.InputCount;
        if (args[0] == "explain" && files.Length == 0)
        {
            var explanation = new
            {
                model = plan.ModelId, inputs = width, outputs = graph.Outputs,
                nodes = graph.Nodes.Select((node, i) => new
                {
                    slot = i + width, sources = node.Sources, passes = node.Transform?.Passes ?? 0,
                    eligible = node.Transform != null, reason = node.Transform == null ? "checked join" : "proved byte transform"
                })
            };
            output.Write(JsonSerializer.SerializeToUtf8Bytes(explanation));
            return;
        }
        var mode = args[0] switch
        {
            "cpu" => Mode.Cpu, "gpu" => Mode.Device, "compare" => Mode.Compare, "auto" => Mode.Automatic,
            _ => throw new InvalidDataException(Usage)
        };
        if (files.Length == 0 || files.Length % width != 0)
            throw new InvalidDataException($"Expected groups of {width} files for {model.Exports.Single()}.");

        var groups = files.Chunk(width).ToArray();
        // File lengths only estimate the number of remaining uses. The
        // runner always checks its own snapshot before choosing a route.
        var shapes = groups.Select(group => EstimateShape(group, token)).ToArray();
        var remaining = shapes.OfType<string>().CountBy(key => key).ToDictionary();
        token.ThrowIfCancellationRequested();
        using var device = mode switch
        {
            Mode.Cpu => null,
            Mode.Automatic when !OperatingSystem.IsWindows() => null,
            _ => new OpenClDevice()
        };
        if (mode is Mode.Device or Mode.Compare) device!.Open();
        var runner = new GraphRunner(plan, device);
        for (int i = 0; i < groups.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var inputs = groups[i].Select(p => Read(p, Monad.Runtime.Library.MaxUnits)).ToArray();
            int left = shapes[i] is { } shape ? --remaining[shape] : 0;
            if (left > 0 && shapes[i] != string.Join(',', inputs.Select(x => x.Length))) left = 0;
            var result = runner.Run(inputs, mode, token, remaining: left);
            trace.WriteLine(PlacementReport.Format(plan.ModelId, args[0], i + 1, device?.Description, result, left));
            token.ThrowIfCancellationRequested();
            result.Publish(output);
        }
    }
}
