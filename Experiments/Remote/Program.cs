// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;

namespace Monad.Remote;

internal static class Program
{
    private const string Usage = """
        Monad.Remote demo UNITS [--max-reads 1..256] [--json]
        Monad.Remote test
        """;

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["test"])
            {
                await Checks.Test().WaitAsync(TimeSpan.FromSeconds(60));
                return 0;
            }
            if (args is not ["demo", var units, ..] ||
                !int.TryParse(units, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                throw new ArgumentException(Usage);

            bool json = false;
            int? limit = null;
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--json" && !json) json = true;
                else if (args[i] == "--max-reads" && limit == null && ++i < args.Length &&
                    int.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out int cap) &&
                    cap is >= 1 and <= 256) limit = cap;
                else throw new ArgumentException(Usage);
            }

            await using var host = await QuoteHost.StartAsync();
            var clock = Stopwatch.StartNew();
            void Display(string name) => Console.WriteLine($"{clock.Elapsed.TotalMilliseconds,8:F1} ms  {name}");
            var quote = await host.RunAsync(number, limit ?? 256, json ? null : new(Observe: Display));
            if (json) Console.WriteLine(Format.Json(quote));
            else
            {
                foreach (var e in quote.Report.Events.Where(e => e.Kind == "failed"))
                    Console.WriteLine($"{e.Id} failed: {e.Error}");
                Console.WriteLine($"Quote for {number} units: {quote.Report.Result?.ToString() ?? "unavailable"}");
                Console.WriteLine($"Scope {(quote.Report.Success ? "succeeded" : "failed")}");
            }
            return quote.Report.Success ? 0 : 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(args is ["test"] ? ex.ToString() : ex.Message);
            return 1;
        }
    }
}
