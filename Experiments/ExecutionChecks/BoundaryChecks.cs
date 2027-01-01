// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using static Verify;

internal static class BoundaryChecks
{
    public static void Recovery()
    {
        const string code = "int main(int n) { return Recover(80 / n, 14 / (n - 1)); }";
        var scalar = Scalar(code);
        var entry = Entry("public " + code);
        // At one the fallback would divide by zero. At minimum it would
        // overflow. Neither fallback is needed. At zero the fallback is -14.
        foreach (var (n, expected) in new (int, int)[] { (0, -14), (1, 80), (int.MinValue, 0), (-3, -26) })
        {
            var row = new Example([n], Outcome.Int(expected));
            row.Check("recovery checked", Outcome.Observe(() => ScalarRunner.RunChecked(scalar, n)));
            row.Check("recovery guided", Outcome.Observe(() => ScalarRunner.Run(scalar, n)));
            row.Check("entry checked", Outcome.Observe(() => entry.RunChecked([n])));
            row.Check("entry prepared", Outcome.Observe(() => entry.Run([n])));
        }
        // The numeric engines share this capability boundary. A refusal
        // must identify the operation before returning an image.
        foreach (var (target, emit) in new (string, Func<ScalarPlan, byte[]>)[]
            { ("CIL", Cil.EmitNumeric), ("Wasm", NumericWasm.Emit) })
        {
            var error = Throws<InvalidDataException>(() => emit(scalar), "numeric recovery");
            That(error.Message.StartsWith("GV3010:", StringComparison.Ordinal) &&
                error.Message.Contains("cannot lower Recover"), $"Unexpected refusal: {error.Message}");
            Console.WriteLine($"{target} refused {error.Message}");
        }
    }

    public static void Recording()
    {
        var scalar = Scalar("""
            int main(int n) {
                var sum = 0;
                for (var i = 0; i < 5000; i++) { sum = sum + 1; }
                return sum + 10 / n;
            }
            """);
        foreach (bool guided in new[] { false, true })
        foreach (int n in new[] { 0, 2, 0 })
        {
            ScalarReplay Record() => guided ? ScalarRunner.Trace(scalar, n) : ScalarRunner.TraceChecked(scalar, n);
            var history = Record();
            var repeated = Record();
            That(history.Truncated && history.Events.Length == 4096 &&
                !history.Events.Any(e => e.Operation == "Div") &&
                history.Failure == (n == 0 ? ScalarFailure.DivisionByZero : null), "Wrong clipped history");
            That(repeated.Truncated && repeated.Failure == history.Failure &&
                history.Events.SequenceEqual(repeated.Events), "Nondeterministic recording prefix");
            var row = new Example([n], n == 0 ? Outcome.DivisionByZero : Outcome.Int(5005));
            row.Check("recording terminal outcome", Outcome.Observe(() =>
                guided ? ScalarRunner.Run(scalar, n) : ScalarRunner.RunChecked(scalar, n)));
        }
        var limit = Throws<IterationLimitException>(() =>
            ScalarRunner.TraceWithActivations(scalar, 0, iterations: new(4999)), "execution during recording");
        That(limit.Limit == 4999, "A clipped recording hid execution exhaustion");
    }
}
