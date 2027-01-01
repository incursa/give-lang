// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.ExceptionServices;
using Monad.Computation;

namespace Monad.MapExecution;

public sealed partial class EntryRunner
{
    // A join still reports its first failure in dependency order. If an
    // observation handles that value failure, any independently required host
    // failure must still escape. Retain at most those two dispatch records.
    private sealed class Failure(ExceptionDispatchInfo first, ExceptionDispatchInfo? required)
    {
        private readonly ExceptionDispatchInfo original = first;
        private readonly ExceptionDispatchInfo? boundary = required;

        // Scalar compositions wrap checked errors with the stage name and
        // ordinal. Classify the cause, but rethrow the intact wrapper if an
        // ordinary demand escapes. Never infer the origin from its type.
        private static Exception Cause(Exception error) =>
            error is CompositionException { InnerException: { } cause } ? cause : error;

        public static Failure Capture(Exception error, bool valueOrigin, IterationSession session)
        {
            var info = ExceptionDispatchInfo.Capture(error);
            var cause = Cause(error);
            bool handled = valueOrigin && !session.IsObserverFault(error) && !session.IsObserverFault(cause) &&
                ScalarRunner.Classify(cause) != null;
            return new(info, handled ? null : info);
        }

        public static Failure? Join(Failure? left, Failure? right)
        {
            if (left == null) return right;
            if (left.boundary != null || right?.boundary == null) return left;
            return new(left.original, right.boundary);
        }

        public Failure? Unhandled => boundary == null ? null :
            original == boundary ? this : new(boundary, boundary);
        public int Code => ScalarRunner.ErrorCode(ScalarRunner.Classify(Cause(original.SourceException))!.Value);
        public void Throw() => original.Throw();
    }

    // Both machines settle only the first operand before reaching this point.
    // A captured error stays on its producer. Other demands can still see it.
    private readonly record struct Observation(object? Value = null, Failure? Fault = null, bool Next = false);

    private static Observation Observe(Activity operation, object? value, Failure? fault)
    {
        if (operation.Name == "OptionalValue")
        {
            if (fault != null) return new(Fault: fault);
            return (int)value! == 0 ? new(ScalarRunner.DefaultValue(operation.Type)) : new(Next: true);
        }
        if (fault?.Unhandled is { } escaping) return new(Fault: escaping);
        return operation.Name switch
        {
            "FailureCode" => new(fault?.Code ?? 0),
            "ValueOrDefault" => new(fault == null ? value : ScalarRunner.DefaultValue(operation.Type)),
            "Recover" => fault == null ? new(value) : new(Next: true),
            _ => throw new InvalidOperationException("Unknown retained observation.")
        };
    }
}
