// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.MapExecution;

namespace Give.HttpDebug;

internal sealed class Requests(GiveLinkedScalar link, Control owner, CancellationToken shutdown)
{
    private int nextRequest;
    private int active;

    public async Task<IResult> Run(Dictionary<string, int> values, CancellationToken disconnected)
    {
        if (!values.TryGetValue("input", out int input))
            return Results.Problem("Expected one signed 32-bit integer named 'input'.", statusCode: 400);
        if (shutdown.IsCancellationRequested) return Results.StatusCode(503);
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0)
            return Results.Problem("Another request is being debugged.", statusCode: 409);
        try
        {
            // A held breakpoint must not occupy the Kestrel worker pool.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(disconnected, shutdown);
            return await Task.Factory.StartNew(() => Execute(input, stop.Token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (Exception)
        {
            // A broken debugger must never be interpreted as a Give failure.
            owner.Stop();
            return Results.StatusCode(503);
        }
        finally { Volatile.Write(ref active, 0); }
    }

    private IResult Execute(int input, CancellationToken aborted)
    {
        int request = checked(++nextRequest);
        int step = 0;
        bool admitted = false;
        try
        {
            owner.Wait(request, step, new { kind = "begin", request, step }, aborted);
            admitted = true;
            var result = ScalarRunner.DebugChecked(link.Plan, input, (row, origin) =>
            {
                ++step;
                owner.Wait(request, step, new { kind = "settled", request, step, row, origin }, aborted);
            });
            // Check the saved selection again before returning the actual
            // result. A fault seen earlier may have been caught by Recover.
            int status = result is ScalarResult<int>.Success ? 200 : 422;
            ++step;
            owner.Wait(request, step, new { kind = "finish", request, step, status }, aborted);
            owner.Send(new { kind = "end", request, status });
            return result switch
            {
                ScalarResult<int>.Success ok => Results.Ok(new { success = true, result = ok.Value }),
                ScalarResult<int>.Failure error => Results.Json(new
                {
                    success = false, failure = error.Kind.ToString()
                }, statusCode: 422),
                _ => throw new InvalidOperationException()
            };
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            if (!shutdown.IsCancellationRequested)
                owner.Send(new { kind = "aborted", request, admitted });
            return Results.StatusCode(503);
        }
    }
}
