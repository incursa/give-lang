// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Runtime;
using System.Text.Json;
using static Monad.Library.ReplayFiles;

namespace Monad.Library;

internal static partial class BindingCommand
{
    private const int MaxBatches = 16;

    // The interval is one call to TraceChecked. Do not count a map item
    // while it is queued, inspecting its binding, or explaining a decision.
    private sealed class ActivityCount
    {
        private int active, peak;
        internal int Peak => Volatile.Read(ref peak);

        internal void Enter()
        {
            int count = Interlocked.Increment(ref active);
            int prior = Peak;
            while (prior < count)
            {
                int observed = Interlocked.CompareExchange(ref peak, count, prior);
                if (observed == prior) break;
                prior = observed;
            }
        }

        internal void Exit() => Interlocked.Decrement(ref active);
    }

    // Bound repeated source paths and dependency lists before any request.
    // Reserve separate space for 64 calls x at most 256 numeric decisions,
    // including fault metadata. Nothing reaches stdout until fully rendered.
    private sealed class ReportBuffer : MemoryStream
    {
        private const int PreviewLimit = 4 << 20;
        private const int FinalLimit = 14 << 20;
        private int limit = PreviewLimit;

        internal void BeginRun()
        {
            SetLength(0);
            limit = FinalLimit;
        }

        private void Check(int size)
        {
            if (Position + size > limit)
                throw new InvalidDataException($"Batch report exceeds {limit >> 20} MiB. Select fewer batches.");
        }

        public override void Write(byte[] bytes, int offset, int count)
        {
            Check(count);
            base.Write(bytes, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            Check(bytes.Length);
            base.Write(bytes);
        }
    }

    private static void ExplainBatches(GiveLinkedScalar link, Batch[] batches, bool run, bool json,
        int workers, string inputsSha256, string sourceSha256, string? manifestSha256,
        string? librarySha256, string? libraryManifestSha256, string? moduleSha256)
    {
        var activity = new ActivityCount();
        int possibleConcurrency = batches.Count(b => b.Calls.Count > 0);
        int callCount = batches.Sum(b => b.Calls.Count);
        string planSha256 = Hash(Utf8.GetBytes(ScalarDocument(link.Plan)));
        var sources = link.Sources.Select(s => Hash(Utf8.GetBytes(s.Text))).ToArray();

        using var buffer = new ReportBuffer();
        Render(batches, false);
        if (run)
        {
            buffer.BeginRun();
            // One synchronous producer. Map counts this caller in the limit,
            // joins the helper and returns its rows in submission order.
            using var budget = CpuExecution.Limit(workers);
            var completed = CollectionExecution.Map(batches, batch =>
            {
                batch.Execute(link.Plan, activity);
                return batch;
            }, workers);
            Render(completed, true);
        }
        buffer.Position = 0;
        buffer.CopyTo(Console.OpenStandardOutput());

        void Render(Batch[] rows, bool executed)
        {
            int executedCalls = rows.Sum(b => b.Observations.Count);
            if (json)
            {
                var report = new
                {
                    schema = "give.binding-batches.v1", mode = executed ? "run" : "inspect", link.Entry,
                    sourceSha256, manifestSha256, librarySha256, libraryManifestSha256, moduleSha256,
                    inputsSha256, planSha256, sources, input = link.Plan.Input, output = link.Plan.Output,
                    batchCount = rows.Length, callCount, executedCalls,
                    possibleConcurrency, workerLimit = workers, observedPeak = activity.Peak,
                    batches = rows.Select((batch, i) => new
                    {
                        index = i + 1, batchSha256 = batch.Digest,
                        fixedFields = FixedNames(link, batch), callCount = batch.Calls.Count,
                        predictions = Predictions(link, batch), batch.Observations, totals = Totals(batch)
                    })
                };
                JsonSerializer.Serialize(buffer, report, JsonSerializerOptions.Web);
                buffer.Write(Utf8.GetBytes(Console.Out.NewLine));
                return;
            }

            using var text = new StreamWriter(buffer, Utf8, leaveOpen: true);
            text.WriteLine($"{rows.Length} batches, {callCount} validated calls, {executedCalls} executed");
            text.WriteLine($"Independent nonempty batches {possibleConcurrency}   worker limit {workers}   peak active evaluations {activity.Peak}");
            text.WriteLine($"Plan {planSha256}   inputs {inputsSha256}");
            text.WriteLine($"Caller {sourceSha256}   project {manifestSha256}");
            if (librarySha256 != null)
                text.WriteLine($"Library {librarySha256}   project {libraryManifestSha256 ?? "absent"}");
            if (moduleSha256 != null) text.WriteLine($"Module {moduleSha256}");
            for (int i = 0; i < rows.Length; i++)
            {
                text.WriteLine();
                text.WriteLine($"Batch {i + 1}   {rows[i].Digest}");
                Show(text, link, rows[i], moduleSha256);
            }
        }
    }
}
