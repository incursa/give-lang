// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;

namespace BatchPilot;

internal static class Program
{
    private const string Usage = "Usage: BatchPilot [FILE.csv] [--jobs 1..32] [--trace] | --test";
    internal static string Fixture(string file) => Path.Combine(AppContext.BaseDirectory, "fixtures", file);

    public static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            bool trace = args is [.., "--trace"];
            if (trace) args = args[..^1];
            if (!trace && args is ([] or ["--test"]))
            {
                await Checks.Run().WaitAsync(TimeSpan.FromSeconds(30), stop.Token);
                if (args.Length > 0) return 0;
            }
            int jobs = 4;
            string path = Fixture("orders.csv");
            if (args is [var file, ..] && !file.StartsWith("--", StringComparison.Ordinal))
            {
                path = file;
                args = args[1..];
            }
            if (args.Length != 0 && (args is not ["--jobs", var raw] ||
                !int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out jobs) || jobs is < 1 or > 32))
                throw new ArgumentException(Usage);

            await using var stream = File.OpenRead(path);
            var results = await Market.Batch.RunAsync(stream, jobs, stop.Token, trace);
            var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            foreach (var result in results) Console.WriteLine(JsonSerializer.Serialize(result, json));
            int accepted = results.Count(row => row.Error == null);
            long cents = results.Sum(row => (long)(row.TotalCents ?? 0));
            Console.Error.WriteLine($"{accepted} accepted, {results.Length - accepted} rejected, {cents} cents");
            return accepted == results.Length ? 0 : 2;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Console.Error.WriteLine("Batch canceled.");
            return 130;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }
}
