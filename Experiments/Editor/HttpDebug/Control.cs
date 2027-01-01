// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;

namespace Give.HttpDebug;

// At most one waiter. A delayed or repeated acknowledgement for another
// request (or another event in this request) never advances the evaluator.
internal sealed class Control
{
    private sealed record Waiter(int Request, int Step)
    {
        public readonly TaskCompletionSource Permit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // The blocking reader may see EOF after Kestrel has already stopped.
    // It only signals this completion, never a disposed token source.
    private readonly TaskCompletionSource stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Waiter? pending;
    public Task Stopped => stop.Task;
    public bool Failed { get; private set; }
    public void Stop() => stop.TrySetResult();

    public void Read()
    {
        try
        {
            while (Console.ReadLine() is { } line && line != "stop")
            {
                if (line.Split(' ') is not ["advance", var id, var ordinal] ||
                    !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int request) ||
                    !int.TryParse(ordinal, NumberStyles.None, CultureInfo.InvariantCulture, out int step) ||
                    request < 1)
                    throw new InvalidDataException("Invalid debug command.");
                var waiter = Volatile.Read(ref pending);
                if (waiter != null && waiter.Request == request && waiter.Step == step)
                    waiter.Permit.TrySetResult();
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            Failed = true;
        }
        finally { Stop(); }
    }

    public void Send(object message)
    {
        var line = JsonSerializer.Serialize(message, JsonSerializerOptions.Web);
        if (line.Length > 4 * 1024 * 1024) throw new InvalidDataException("Debug information too large.");
        Console.WriteLine(line);
    }

    // The HTTP worker, never the thread reading commands, waits here.
    public void Wait(int request, int step, object message, CancellationToken aborted)
    {
        aborted.ThrowIfCancellationRequested();
        var waiter = new Waiter(request, step);
        if (Interlocked.CompareExchange(ref pending, waiter, null) != null)
            throw new InvalidOperationException("Concurrent debugger wait.");
        try
        {
            Send(message);
            waiter.Permit.Task.WaitAsync(aborted).GetAwaiter().GetResult();
            aborted.ThrowIfCancellationRequested();
        }
        finally { Volatile.Write(ref pending, null); }
    }
}
