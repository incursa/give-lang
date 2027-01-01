// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

/// <summary>Admission of complete source snapshots, independent of model
/// verification, runtime request quotas and optional optimization effort.</summary>
public sealed record GiveBuildBudget(int Units = 64, int SourceBytes = 8 << 20, int Declarations = 1024)
{
    // The ordinary local compiler accepts as much input as this API can
    // represent. Hosts can still opt into the bounded constructor defaults.
    internal static GiveBuildBudget Local { get; } = new(int.MaxValue, int.MaxValue, int.MaxValue);

    public GiveConstantLimits Constants { get; init; } = new();
    public CancellationToken Cancellation { get; init; }

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Constants);
        Constants.Validate();
        Cancellation.ThrowIfCancellationRequested();
        if (Units < 1 || SourceBytes < 1 || Declarations < 1)
            throw new InvalidDataException("Expected positive integers for --units, --source-bytes and --declarations.");
    }
}
