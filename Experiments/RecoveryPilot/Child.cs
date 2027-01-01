// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json;

namespace Monad.RecoveryPilot;

internal sealed class Rendezvous(int participants)
{
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Arrive()
    {
        if (Interlocked.Decrement(ref participants) == 0) release.SetResult();
        return release.Task;
    }
}

internal static class Child
{
    // One JSON request and reply per process. Only an explicitly selected gate
    // may interrupt this exchange. Never target a process by name or supplied PID.
    public static async Task<Reply> Call(Request request, Rendezvous? race = null)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(Child).Assembly.Location, "worker" },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Worker failed to start.");
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var limit = watchdog.Token;
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request));
            string? line = await process.StandardOutput.ReadLineAsync(limit);
            if (request.Pause != null && line == "paused " + request.Pause)
            {
                if (race == null)
                {
                    process.Kill();
                    await process.WaitForExitAsync(limit);
                    if (process.ExitCode == 0) throw new InvalidOperationException("Expected an abrupt stop.");
                    return new("Killed");
                }
                await race.Arrive().WaitAsync(limit);
                await process.StandardInput.WriteLineAsync("go");
                line = await process.StandardOutput.ReadLineAsync(limit);
            }
            else if (race != null) throw new InvalidOperationException("Missed race checkpoint.");

            await process.WaitForExitAsync(limit);
            if (process.ExitCode != 0 || line == null) throw new IOException("Worker exited without a reply.");
            return JsonSerializer.Deserialize<Reply>(line) ?? throw new InvalidDataException("Empty reply.");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
        }
    }
}
