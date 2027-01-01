// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace ImportEffects;

internal readonly record struct Run(string Events, int Failures, int Breaches);

internal static class Planner
{
    private enum Phase { Waiting, Active, Draining, Settled }

    // Bounded exhaustive model. Lowercase = attempt, uppercase = return, digit = drain.
    // Failure bits are supplied by the fixture and become visible only at settlement.
    public static IEnumerable<Run> Explore(Contract[] calls, int faults, bool serial)
    {
        if (calls.Length is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(calls));
        var phase = new Phase[calls.Length];
        foreach (var result in Visit("", 0, 0)) yield return result;

        IEnumerable<Run> Visit(string events, int failures, int breaches)
        {
            bool advanced = false;
            for (int i = 0; i < calls.Length; i++)
            {
                var previous = phase[i];
                if (previous == Phase.Settled) continue;
                if (previous == Phase.Waiting)
                {
                    // A failed serial sibling denies permission. Conflicts require settlement only.
                    if (serial && failures != 0) continue;
                    bool wait = false;
                    for (int j = 0; j < i; j++)
                        if (phase[j] != Phase.Settled && (serial || calls[i].ConflictsWith(calls[j])))
                            wait = true;
                    if (wait) continue;
                }

                advanced = true;
                var (next, symbol) = previous switch
                {
                    Phase.Waiting => (Phase.Active, 'a'),
                    Phase.Active => (calls[i].Completion == Lifetime.ScopedDrain ? Phase.Draining : Phase.Settled, 'A'),
                    Phase.Draining => (Phase.Settled, '0'),
                    _ => throw new InvalidOperationException()
                };
                phase[i] = next;
                int failed = next == Phase.Settled ? faults & (1 << i) : 0;
                int breach = calls[i].Failure == Failure.Infallible ? failed : 0;
                foreach (var run in Visit(events + (char)(symbol + i), failures | failed, breaches | breach))
                    yield return run;
                phase[i] = previous;
            }
            if (!advanced) yield return new(events, failures, breaches);
        }
    }
}
