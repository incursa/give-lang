// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Runtime;
using Preview;
using ResourcePilot;

if (args is ["--trace"])
{
    // Record one invocation. Hold the two moves until both have entered.
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    using var trace = CallbackTrace.Begin();
    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int arrivals = 0;
    var observed = new CursorPair((name, token) =>
    {
        if (name == nameof(CursorPair.Snapshot)) return Task.CompletedTask;
        if (Interlocked.Increment(ref arrivals) == 2) ready.SetResult();
        return ready.Task.WaitAsync(token);
    });
    Console.WriteLine(await Cursors.AdvanceBoth(4, 8, "left", "right",
        observed.AdvanceLeft, observed.AdvanceRight, observed.Snapshot, timeout.Token));
    Console.Error.WriteLine(JsonSerializer.Serialize(new { status = "ok", events = trace.Snapshot() },
        JsonSerializerOptions.Web));
    return;
}

var pair = new CursorPair();
var first = await Cursors.AdvanceBoth(4, 8, "left", "right",
    pair.AdvanceLeft, pair.AdvanceRight, pair.Snapshot, CancellationToken.None);
Console.WriteLine($"After advancing both cursors    {first}");
await Cursors.MoveLeft(3, pair.AdvanceLeft, CancellationToken.None);
var next = await Cursors.Inspect("left", "right", pair.Snapshot, CancellationToken.None);
Console.WriteLine($"After moving left again        {next}");
if (first != "left=4 right=8" || next != "left=7 right=8")
    throw new InvalidOperationException("Unexpected cursor positions");

await Checks.Run().WaitAsync(TimeSpan.FromSeconds(15));
