// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Runtime;

namespace Monad.MapExecution;

public sealed record RangeBinding(string Reset, string Cut, int Minimum,
    PrefixLength NextRegion, PrefixLength NextRecord);

/// <summary>Bind an independently authored document before accessing any input.</summary>
public static class RangeRunner
{
    public static IEnumerable<ByteSlice> Run(RangePlan plan, RangeBinding binding,
        ReadOnlyMemory<byte> input, RangeOptions options, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(binding);
        if (plan.Reset != binding.Reset || plan.Cut != binding.Cut || plan.Minimum != binding.Minimum)
            throw new InvalidDataException("Range provider does not match the plan.");
        return RangeExecution.Split(input, binding.NextRegion, binding.NextRecord, plan.Minimum, options, token);
    }
}
