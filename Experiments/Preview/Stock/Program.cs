// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Monad.Runtime;
using Shop;

if (args is not ([] or ["--json"]))
{
    Console.Error.WriteLine("Use --json for machine-readable traces or no arguments to watch live.");
    return 1;
}
bool json = args.Length != 0;
await Show(false, 8);
await Show(false, 9);
await Show(true, 8);
return 0;

async Task Show(bool serial, int quantity)
{
    string method = serial ? nameof(Stock.Ordered) : nameof(Stock.Available);
    if (!json) Console.WriteLine($"\n{method} · shelf 8 · basket {quantity} · overflow 5");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    using var trace = CallbackTrace.Begin();
    var clock = Stopwatch.StartNew();
    var pending = Channel.CreateUnbounded<(string Name, TaskCompletionSource<int> Reply)>();
    Task<int> Read(string location, CancellationToken token)
    {
        var reply = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Writer.TryWrite((location, reply));
        return reply.Task.WaitAsync(token);
    }

    // Observe the actual admissions before releasing any supplier. The host
    // controls the simulated I/O latency and never selects the next read.
    var result = serial
        ? Stock.Ordered("shelf", "basket", "overflow", Read, timeout.Token)
        : Stock.Available("shelf", "basket", "overflow", Read, timeout.Token);
    var waves = new List<string[]>();
    while (!result.IsCompleted)
    {
        var ready = pending.Reader.WaitToReadAsync(timeout.Token).AsTask();
        if (await Task.WhenAny(ready, result) == result) break;
        await ready;
        var active = new Dictionary<string, TaskCompletionSource<int>>();
        while (pending.Reader.TryRead(out var read)) active.Add(read.Name, read.Reply);
        var names = active.Keys.Order(StringComparer.Ordinal).ToArray();
        waves.Add(names);
        if (!json) Console.WriteLine($"{clock.ElapsedMilliseconds,5} ms  reading {string.Join(" + ", names)}");
        await Task.Delay(json ? 1 : 1000, timeout.Token);
        foreach (var (name, reply) in active)
            reply.SetResult(name switch { "shelf" => 8, "basket" => quantity, "overflow" => 5,
                _ => throw new InvalidDataException(name) });
    }
    pending.Writer.Complete();
    int available = await result;
    string pattern = string.Join("/", waves.Select(w => string.Join("+", w)));
    string expected = serial ? "shelf/basket/overflow" : quantity > 8 ? "basket+shelf/overflow" : "basket+shelf";
    if (pattern != expected || available != (quantity > 8 ? 13 : 8))
        throw new InvalidDataException($"Unexpected execution {pattern}, result {available}");
    if (json)
        Console.WriteLine(JsonSerializer.Serialize(new { method, quantity, available, waves, events = trace.Snapshot() },
            JsonSerializerOptions.Web));
    else
        Console.WriteLine($"{clock.ElapsedMilliseconds,5} ms  available {available}, overflow {(waves.Any(w => w.Contains("overflow")) ? "read" : "skipped")}");
}
