// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.WritePilot;

// No provider runs here. The compiled method returns an owned byte array.
internal sealed class WritePlan(Guid key, string destinations)
{
    private readonly byte[] payload = Dispatch.Plan.Pack(destinations);
    public Guid Key { get; } = key;
    public ReadOnlySpan<byte> Payload => payload;
}

internal enum Outcome { Committed, Replay, Conflict, Stopped, Uncertain }
internal enum Observation { Missing, Match, Conflict, Unavailable }
internal enum Boundary { Prepared, Published }

internal sealed class DispatchStore(string directory)
{
    private string Destination(Guid key) => Path.Combine(directory, $"{key:N}.dispatch");

    public Observation Inspect(WritePlan plan)
    {
        try
        {
            byte[] stored = File.ReadAllBytes(Path.Combine(Destination(plan.Key), "payload"));
            return plan.Payload.SequenceEqual(stored) ? Observation.Match : Observation.Conflict;
        }
        catch (DirectoryNotFoundException) when (Directory.Exists(directory)) { return Observation.Missing; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Observation.Unavailable;
        }
    }

    // The immutable destination is the effect and the receipt. No second
    // journal entry or in-process deduplication table can get out of sync.
    public async Task<Outcome> CommitAsync(WritePlan plan, CancellationToken stop = default,
        Func<Boundary, Task>? checkpoint = null)
    {
        if (stop.IsCancellationRequested) return Outcome.Stopped;
        string pending = Path.Combine(directory, $"{Guid.NewGuid():N}.pending");
        Directory.CreateDirectory(pending);
        string payload = Path.Combine(pending, "payload");
        bool ownsPending = false;
        try
        {
            using (var file = new FileStream(payload, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsPending = true;
                file.Write(plan.Payload);
                file.Flush(flushToDisk: true);
            }
            if (checkpoint != null) await checkpoint(Boundary.Prepared);
            if (stop.IsCancellationRequested) return Outcome.Stopped;

            // Publish a nonempty directory in the same parent. Another rename
            // cannot replace that directory while the payload remains in it.
            try
            {
                Directory.Move(pending, Destination(plan.Key));
                ownsPending = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Inspect(plan) switch
                {
                    Observation.Match => Outcome.Replay,
                    Observation.Conflict => Outcome.Conflict,
                    _ => Outcome.Uncertain
                };
            }

            // Once published, a late stop cannot roll back this name.
            if (checkpoint != null)
            {
                try { await checkpoint(Boundary.Published); }
                catch (Exception e) when (e is IOException or OperationCanceledException)
                {
                    return Outcome.Uncertain;
                }
            }
            return Outcome.Committed;
        }
        finally
        {
            if (ownsPending)
            {
                File.Delete(payload);
                Directory.Delete(pending);
            }
        }
    }
}
