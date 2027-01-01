// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using WideTime;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
try
{
    switch (args)
    {
        case ["--check"]:
            Checks.Run();
            break;
        case ["--bench"]:
            Checks.Run();
            Costs.Run();
            break;
        case []:
            var fiveMinutes = TimeSpan.FromMinutes(5);
            var policy = new CachePolicy(fiveMinutes, TimeSpan.FromSeconds(30), TimeSpan.Zero);
            var stored = DateTimeOffset.UnixEpoch;
            foreach (long ticks in new[] { fiveMinutes.Ticks - 1, fiveMinutes.Ticks, -1L })
            {
                var now = stored.AddTicks(ticks);
                bool current = policy.Current(true, 2, now - stored);
                Console.WriteLine($"Elapsed {ticks} ticks, lifetime {fiveMinutes.Ticks} ticks, " +
                    (current ? "hit" : "refresh"));
            }
            break;
        case [var elapsed, var limit]:
            var duration = TickAdapter.Parse(limit);
            var custom = new CachePolicy(duration, duration, duration);
            Console.WriteLine(custom.Current(true, 2, TickAdapter.Parse(elapsed)) ? "hit" : "refresh");
            break;
        default:
            Console.Error.WriteLine("Usage: run.sh [--check | --bench | --plan | ELAPSED_TICKS LIMIT_TICKS]");
            return 1;
    }
    return 0;
}
catch (InvalidDataException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
