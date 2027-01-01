// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Computation;
using Monad.MapExecution;

enum Operation { Start, Finish, Fail }
sealed record Command(string Job, string Id, Operation Action, long Version, long Attempt, string? Output = null);
sealed record Receipt(Command Input, long Number, string? Publication);
sealed record Job(int State, long Version, long Attempt, ImmutableDictionary<string, Receipt> Receipts)
{
    public static readonly Job Empty = new(0, 0, 0, ImmutableDictionary.Create<string, Receipt>(StringComparer.Ordinal));
}

sealed class ChangedRequest() : InvalidOperationException("Request ID reused with different input.");

// The receipt containing the output IS the publication. Readers see the entire
// replacement row or its predecessor. Replaying an answer never appends a row.
sealed class Journal(ScalarPlan policy, bool strict)
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, Job> jobs = new(StringComparer.Ordinal);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public Job Read(string job)
    {
        lock (gate) return jobs.GetValueOrDefault(job, Job.Empty);
    }

    public long Commit(Command command, long? observed = null, CancellationToken token = default,
        Action? beforeCommit = null)
    {
        if (string.IsNullOrWhiteSpace(command.Job) || command.Job.Length > 128 ||
            string.IsNullOrWhiteSpace(command.Id) || command.Id.Length > 128 ||
            (command.Action == Operation.Finish) != (command.Output != null) ||
            command.Output != null && Utf8.GetByteCount(command.Output) > 4096)
            throw new InvalidDataException("Invalid command.");
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var job = jobs.GetValueOrDefault(command.Job, Job.Empty);
            if (observed != null && observed != job.Receipts.Count) return 0;
            if (job.Receipts.TryGetValue(command.Id, out var prior))
                return prior.Input == command ? prior.Number : throw new ChangedRequest();

            var input = new PublishedRecord("Request", new Dictionary<string, object>
            {
                ["state"] = job.State, ["version"] = job.Version, ["attempt"] = job.Attempt,
                ["command"] = (int)command.Action, ["expectedVersion"] = command.Version,
                ["expectedAttempt"] = command.Attempt
            });
            var result = (PublishedRecord)(strict
                ? ScalarRunner.RunChecked(policy, input) : ScalarRunner.Run(policy, input));
            var fields = result.Fields;
            long sequence = job.Receipts.Count + 1L;
            var receipt = new Receipt(command, (bool)fields["accepted"] ? sequence : -sequence,
                (bool)fields["publish"] ? command.Output : null);
            var next = new Job((int)fields["state"], (long)fields["version"], (long)fields["attempt"],
                job.Receipts.Add(command.Id, receipt));
            beforeCommit?.Invoke();
            token.ThrowIfCancellationRequested();
            jobs[command.Job] = next;
            return receipt.Number;
        }
    }
}
