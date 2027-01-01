// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.MapExecution;

/// <summary>Bounded observations of a metered closed entry. No payloads,
/// cell references, host calls or extra demands cross this boundary.</summary>
public sealed class CheckedEntryTrace
{
    public sealed record Observation(string Method, int Iteration, int Slot, string Operation,
        string Value, string? Operands, bool Fault);
    private readonly List<Observation> events = [];
    private readonly int limit;
    public IReadOnlyList<Observation> Events => events.AsReadOnly();
    public bool Truncated { get; private set; }

    public CheckedEntryTrace(int limit)
    {
        if (limit is < 0 or > 4096) throw new ArgumentOutOfRangeException(nameof(limit));
        this.limit = limit;
    }

    internal void Add(Observation item)
    {
        if (events.Count == limit) Truncated = true;
        else events.Add(item);
    }
}

public sealed partial class EntryRunner
{
    public object RunRecorded(CancellationToken token, CheckedWorkMeter meter, CheckedEntryTrace recording)
    {
        ArgumentNullException.ThrowIfNull(meter);
        ArgumentNullException.ThrowIfNull(recording);
        return RunCheckedCore([], token, null, meter, null, recording);
    }

    private sealed class RecordedCell(CheckedEntryTrace recording, string method, int iteration, Activity activity) : Cell
    {
        public CheckedEntryTrace Recording { get; } = recording;
        public int Iteration { get; } = iteration;
        public ScalarFailure? Error;
        public string? Operands;

        public void Observe()
        {
            // Skips and propagated faults did not run this operation.
            if (Recording.Truncated || Error == null && (Fault != null || Value == null)) return;
            var preview = Error?.ToString() ?? (Value switch
            {
                string s => $"{s.Length} UTF-16 units",
                string[] lines => $"{lines.Length} lines",
                OwnedColumn.Snapshot column => $"{column.Length} bytes",
                BytePieces packet => $"{packet.Length} bytes",
                byte[] bytes => $"{bytes.Length} bytes",
                bool b => b ? "true" : "false",
                Bit bit => bit.ToString(),
                System.Text.Rune rune => $"char U+{rune.Value:X4}",
                sbyte or byte or short or ushort or int or uint or long or ulong =>
                    Convert.ToString(Value, CultureInfo.InvariantCulture)!,
                _ => "structured value"
            });
            Recording.Add(new(method, Iteration, activity.Id, activity.Name, preview, Operands, Error != null));
        }
    }
}
