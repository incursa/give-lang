// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

// This partial class is included only by the candidate project. The verified
// binding is the sole caller, after all input uses and outputs are checked.
public static partial class ScalarRunner
{
    internal static object ExecuteRead(ScalarPlan plan, object argument, bool guided, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        object result = Execute(plan, plan.Body, argument, 0, guided ? plan.Proof : null);
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal static int DirectByteAt(ReadOnlyMemory<byte> data, int index) => ByteAt(data, index);
}
