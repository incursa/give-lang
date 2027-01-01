// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Apps;

namespace Monad.Web;

internal static class Server
{
    internal static WebApplication Create(string path, int port, int maxReads,
        Func<int, CancellationToken, Task>? delay = null)
    {
        var (package, cil, _, _) = Package.Compile(path);
        var eval = Package.Load(cil);
        var settings = new Settings(MaxReads: maxReads);

        return Loopback.Create(port, package.Manifest.Inputs.Length, async (values, aborted) =>
        {
            foreach (var input in package.Manifest.Inputs)
            {
                if (!values.TryGetValue(input.Name, out int value))
                    return Results.Problem($"Missing input '{input.Name}'.", statusCode: 400);
                if (input.Choices is { } choices && (value < 1 || value > choices.Length))
                    return Results.Problem($"Input '{input.Name}' requires a choice from 1 to {choices.Length}.", statusCode: 400);
            }

            // Only an acknowledged graph token means "unused". Aborting HTTP interrupts
            // all simulated reads in this invocation, including mandatory reads.
            async Task<int> Read(Input input, int value, CancellationToken unused)
            {
                aborted.ThrowIfCancellationRequested();
                if (input.DelayMs == 0) return value;
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(aborted, unused);
                try { await (delay ?? Task.Delay)(input.DelayMs, linked.Token); }
                catch (OperationCanceledException) when (linked.IsCancellationRequested)
                {
                    aborted.ThrowIfCancellationRequested();
                    unused.ThrowIfCancellationRequested();
                    throw;
                }
                return value;
            }

            aborted.ThrowIfCancellationRequested();
            var report = await Apps.Runtime.Run(package.Graph, package.Manifest, eval, values, settings, provider: Read);
            aborted.ThrowIfCancellationRequested();
            return Results.Json(report, statusCode: report.Success ? 200 : 422);
        });
    }
}
