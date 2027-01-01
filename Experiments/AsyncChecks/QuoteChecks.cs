// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace AsyncChecks;

internal static class QuoteChecks
{
    public static async Task Test()
    {
        var seen = new List<string>();
        Task<int> Gate(int value, CancellationToken token)
        {
            seen.Add($"gate:{value}");
            return Task.FromResult(value == 0 ? 0 : 1);
        }
        Task<int> Read(int value, CancellationToken token)
        {
            seen.Add($"read:{value}");
            return Task.FromResult(10);
        }
        Task<int> Publish(int value, CancellationToken token)
        {
            seen.Add($"publish:{value}");
            return Task.FromResult(value + 7);
        }

        var denied = Quoting.Service.Quote(0, Gate, Read, Publish, default);
        if (!denied.IsCompletedSuccessfully || await denied != -1 || !seen.SequenceEqual(["gate:0"]))
            throw new InvalidDataException("Denied quote started a read or publication.");
        seen.Clear();
        var allowed = Quoting.Service.Quote(2, Gate, Read, Publish, default);
        if (!allowed.IsCompletedSuccessfully || await allowed != 1209 ||
            !seen.SequenceEqual(["gate:2", "read:2", "publish:1202"]))
            throw new InvalidDataException("Completed quote changed provider order or result.");

        seen.Clear();
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = Quoting.Service.Quote(2, Gate,
            (value, _) => { seen.Add($"read:{value}"); return release.Task; }, Publish, default);
        if (resumed.IsCompleted || !seen.SequenceEqual(["gate:2", "read:2"]))
            throw new InvalidDataException("Quote ran past a pending lookup.");
        release.SetResult(10);
        if (await resumed != 1209 || !seen.SequenceEqual(["gate:2", "read:2", "publish:1202"]))
            throw new InvalidDataException("Quote did not resume at publication exactly once.");

        var original = new IOException("lookup");
        int publishes = 0;
        var faulted = Quoting.Service.Quote(2, Gate,
            (_, _) => Task.FromException<int>(original),
            (_, _) => { publishes++; return Task.FromResult(0); }, default);
        try { await faulted; throw new InvalidDataException("Expected lookup failure."); }
        catch (IOException error) when (ReferenceEquals(error, original)) { }
        if (publishes != 0) throw new InvalidDataException("Published after lookup failure.");

        var zero = Quoting.Service.Quote(2, Gate, (_, _) => Task.FromResult(0),
            (_, _) => { publishes++; return Task.FromResult(0); }, default);
        try { await zero; throw new InvalidDataException("Expected division failure."); }
        catch (InvalidDataException error) when (error.Message == "division by zero") { }
        if (publishes != 0) throw new InvalidDataException("Published after division failure.");

        using var cancel = new CancellationTokenSource();
        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Quoting.Service.Quote(2, Gate, (_, _) => held.Task,
            (_, _) => { publishes++; return Task.FromResult(0); }, cancel.Token);
        if (pending.IsCompleted) throw new InvalidDataException("Quote ignored a pending provider.");
        cancel.Cancel();
        if (pending.IsCompleted) throw new InvalidDataException("Quote skipped provider cleanup.");
        held.SetResult(10);
        try { await pending; throw new InvalidDataException("Expected quote cancellation."); }
        catch (OperationCanceledException error) when (error.CancellationToken == cancel.Token) { }
        if (publishes != 0) throw new InvalidDataException("Published after cancellation.");
    }
}
