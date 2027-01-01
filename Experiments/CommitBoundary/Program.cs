// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Apps;

namespace Monad.CommitBoundary;

internal static class Program
{
    private enum Case
    {
        Save, StopBefore, StopAfter, CancelAcknowledgement, LostAcknowledgement, WrongReceipt,
        MissingDestination, StagingOccupied, CleanupFailure, PermissionDenied, HostFailure
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task Main()
    {
        var (app, cil, _, _) = Package.Compile(Path.Combine(AppContext.BaseDirectory, "receipt.msf"));
        var eval = Package.Load(cil);
        var write = app.Graph.Nodes.Single(n => n.Op == "write");
        var answer = app.Graph.Nodes.Single(n => n.Id == app.Graph.Outputs["result"]);
        Require(write.Resource == "receipt" && answer.Success.Contains(write.Id)
            && !answer.Inputs.Contains(write.Id), "Expected a real write and a serial-only dependency.");

        foreach (var test in Enum.GetValues<Case>())
        {
            var root = Directory.CreateTempSubdirectory("monad-commit-");
            try
            {
                await RunCase(test, root.FullName, app, eval, write.Id, answer.Id);
            }
            finally
            {
                root.Delete(recursive: true);
            }
            Require(!Directory.Exists(root.FullName), "The isolated directory survived cleanup.");
        }
        Console.WriteLine("PASS receipt commit boundary");
    }

    private static async Task RunCase(Case test, string directory, Package app, Func<int, int, int, int> eval,
        string writeId, string answerId)
    {
        var file = new ReceiptFile(directory);
        bool admitted = test is not (Case.PermissionDenied or Case.HostFailure);
        bool prepared = admitted && test != Case.StagingOccupied;
        bool replaced = prepared && test is not (Case.StopBefore or Case.MissingDestination);
        string? initial = test == Case.MissingDestination ? null : "17";
        if (initial != null)
        {
            using var seed = new FileStream(file.Destination, FileMode.CreateNew, FileAccess.Write);
            seed.Write("17"u8);
            seed.Flush(flushToDisk: true);
        }
        if (test == Case.StagingOccupied) File.WriteAllText(file.Staging, "prior owner");

        // A pre-existing handle continues to refer to the old file after replacement.
        using var original = initial == null ? null : new StreamReader(new FileStream(file.Destination,
            FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        using var stop = new CancellationTokenSource();
        int attempts = 0;
        Exception? providerError = null;
        async Task<int> Writer(string resource, int amount)
        {
            attempts++;
            Require(resource == "receipt" && amount == 42, "Wrong compiled write payload.");
            try
            {
                int result = await file.WriteAsync(amount, stop.Token);
                // Negative control: interrupting the reply cannot reverse a successful commit.
                if (test == Case.CancelAcknowledgement) stop.Token.ThrowIfCancellationRequested();
                return test == Case.WrongReceipt ? result + 1 : result;
            }
            catch (Exception error)
            {
                providerError = error;
                throw;
            }
        }

        var events = new List<Transition>();
        var inputs = new Dictionary<string, int> { ["units"] = test == Case.PermissionDenied ? 0 : 6 };
        var settings = new Settings(Fail: test == Case.HostFailure ? "receipt" : null);
        var run = Runtime.Run(app.Graph, app.Manifest, eval, inputs, settings, events.Add, writer: Writer);
        string? ReadReceipt() => File.Exists(file.Destination) ? File.ReadAllText(file.Destination) : null;

        async Task At(Gate gate)
        {
            // Detect an early return or a skipped checkpoint without relying on scheduling delays.
            var next = await Task.WhenAny(gate.Reached, run).WaitAsync(TimeSpan.FromSeconds(10));
            Require(next == gate.Reached && !run.IsCompleted && events[^1] is { Kind: "start", Resource: "receipt" },
                $"{test}: write settled, successor ran or scope drained before acknowledgement.");
        }

        Report report;
        try
        {
            if (prepared)
            {
                await At(file.Prepared);
                Require(ReadReceipt() == initial && File.ReadAllText(file.Staging) == "42", "Preparation leaked.");
                if (test == Case.StopBefore) stop.Cancel();
                file.Prepared.Release();
            }
            if (replaced)
            {
                await At(file.Replaced);
                Require(ReadReceipt() == "42" && !File.Exists(file.Staging), "Replacement was not visible.");
                if (test == Case.StopAfter)
                {
                    stop.Cancel();
                    File.WriteAllText(file.Staging, "new owner");
                }
                if (test == Case.LostAcknowledgement) file.Replaced.Fail(new IOException("lost acknowledgement"));
                else file.Replaced.Release();
            }
            if (admitted)
            {
                await At(file.Cleanup);
                Require(file.Prepared.Reached.IsCompleted == prepared && file.Replaced.Reached.IsCompleted == replaced,
                    $"{test}: unexpected commit phase.");
                if (test == Case.CancelAcknowledgement) stop.Cancel();
                if (test == Case.CleanupFailure) file.Cleanup.Fail(new IOException("cleanup failed"));
                else file.Cleanup.Release();
            }
            report = await run;
        }
        finally
        {
            // Even an assertion failure must not tear down a directory with an outstanding writer.
            file.Prepared.Release();
            file.Replaced.Release();
            file.Cleanup.Release();
            await run;
        }

        Require(attempts == (admitted ? 1 : 0), $"{test}: incorrect number of writer calls.");
        Require(original == null || original.ReadToEnd() == initial, $"{test}: old file was mutated in place.");
        string? expected = replaced ? "42" : initial;
        Require(ReadReceipt() == expected, $"{test}: wrong final receipt.");
        string? other = test switch
        {
            Case.StagingOccupied => "prior owner",
            Case.StopAfter => "new owner",
            _ => null
        };
        Require((File.Exists(file.Staging) ? File.ReadAllText(file.Staging) : null) == other,
            $"{test}: leaked a staging file or deleted another owner's data.");

        Require(events.SequenceEqual(report.Events), $"{test}: observer and returned report diverged.");
        CheckReport(test, report, writeId, answerId, providerError, stop.Token);
        Console.WriteLine($"{test} | calls={attempts} write={report.Events.Last(e => e.Id == writeId).Kind} " +
            $"receipt={expected ?? "absent"} result={report.Result?.ToString() ?? "none"}");
    }

    private static void CheckReport(Case test, Report report, string writeId, string answerId,
        Exception? providerError, CancellationToken stop)
    {
        bool success = test is Case.Save or Case.StopAfter;
        var events = report.Events;
        var outcome = events.Single(e => e.Id == writeId && e.Kind != "start");
        var writeState = success ? "ok" : test == Case.PermissionDenied ? "blocked" : "failed";
        Require(outcome.Kind == writeState && outcome.Value == (success ? 42 : null), $"{test}: bad write outcome.");
        Require(events.Count(e => e.Id == writeId && e.Kind == "start") == (test == Case.PermissionDenied ? 0 : 1),
            $"{test}: wrong write attempt trace.");
        Require(test switch
        {
            Case.StopBefore or Case.CancelAcknowledgement =>
                providerError is OperationCanceledException canceled && canceled.CancellationToken == stop && stop.IsCancellationRequested,
            Case.StagingOccupied or Case.MissingDestination => providerError is IOException,
            Case.LostAcknowledgement => providerError is IOException { Message: "lost acknowledgement" },
            Case.CleanupFailure => providerError is IOException { Message: "cleanup failed" },
            Case.WrongReceipt => outcome.Error == "Write receipt mismatch.",
            Case.HostFailure => outcome.Error == "injected",
            Case.PermissionDenied => events.Single(e => e.Kind == "failed").Id == "main/approved",
            _ => providerError == null
        }, $"{test}: unexpected failure cause.");
        Require(providerError == null || outcome.Error == providerError.Message, $"{test}: lost provider fault.");
        Require(report.Success == success && report.Result == (success ? 43 : null), $"{test}: wrong result.");
        Require(events.Where(e => e.Id == answerId).Select(e => e.Kind).SequenceEqual(success
                ? ["start", "ok", "publish", "drain"] : ["blocked", "drain"])
            && events[^1].Kind == "drain" && events[^1].Value == report.Result
            && events.Count(e => e.Kind == "drain") == 1
            && !events.Any(e => e.Kind is "cancel-request" or "canceled"),
            $"{test}: invalid successor, publication, cancellation or drain.");
    }
}
