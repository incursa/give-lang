// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using Monad.MapExecution;

internal static class Scale
{
    // Deliberately independent walks over the two known shapes.
    private static string Expected(bool wide, int size)
    {
        var text = new StringBuilder();
        var trace = new StringBuilder();
        if (wide)
        {
            text.Append("f(");
            trace.Append("CNf(");
            for (int i = 0; i < size; i++)
            {
                if (i > 0)
                {
                    text.Append(',');
                    trace.Append(',');
                }
                text.Append('x');
                trace.Append("Nx");
            }
            text.Append(')');
            trace.Append(')');
        }
        else
        {
            text.Append('(', size).Append('x').Append(')', size);
            for (int i = 0; i < size; i++) trace.Append("G(");
            trace.Append("Nx").Append(')', size);
        }
        return $"{text.Length}:{text}{trace}";
    }

    private static void CheckEdits(Seed seed)
    {
        const int groups = 128, arguments = 257;
        var left = new string('(', groups);
        var right = new string(')', groups);
        var prefix = "f(" + string.Concat(Enumerable.Repeat("x,", arguments - 1));
        foreach (var (wide, size, oldText, newText) in new[]
        {
            (false, groups, left + "x" + right, left + "last" + right),
            (true, arguments, prefix + "x)", prefix + "last)")
        })
        {
            if (seed.Compare("Pilot.DistantEdit", wide, size) != $"{newText.Length}:{newText}{oldText}")
                throw new Exception("Distant edit lost an occurrence or changed the previous tree.");
        }
        Console.WriteLine($"PASS spelling edits through {groups} groups and at argument {arguments}, with old snapshots.");
    }

    public static void Check(Seed seed, int depth, int width)
    {
        CheckEdits(seed);
        var runner = seed.Runner("Pilot.Scale");
        foreach (var (wide, size) in new[] { (false, depth), (true, width) })
        {
            var expected = Expected(wide, size);
            string shape = wide ? "width" : "depth";
            foreach (bool prepared in new[] { false, true })
            {
                string mode = prepared ? "prepared" : "checked";
                void Run(int n, string answer, IterationOptions? limits = null)
                {
                    var result = (string)(prepared
                        ? runner.Run([wide, n], default, limits)
                        : runner.RunChecked([wide, n], default, limits));
                    if (result != answer) throw new Exception($"{mode} {shape} {n} traversal disagreed ({result.Length} characters).");
                }

                try
                {
                    Run(size, expected, new(1));
                    throw new Exception("Missing iteration refusal.");
                }
                catch (IterationLimitException error) when (error.Limit == 1) { }

                Run(2, Expected(wide, 2));
                var timer = Stopwatch.StartNew();
                Run(size, expected);
                timer.Stop();

                // Sample live managed memory on a separate run, including the
                // runner itself. Never include forced collections in timing.
                int samples = 0;
                long sampledPeak = 0;
                void Sample()
                {
                    sampledPeak = Math.Max(sampledPeak, GC.GetTotalMemory(true));
                    samples++;
                }
                Sample();
                Run(size, expected, new(observe: step =>
                {
                    if (step.Phase == IterationPhase.Visit && step.ExactCount >= size &&
                        step.ExactVisits == step.ExactCount / 2) Sample();
                }));
                Sample();
                if (samples <= 2) throw new Exception("No live sample during traversal.");
                using var process = Process.GetCurrentProcess();
                Console.WriteLine($"PASS {mode} {shape}={size} quota=refused time_ms={timer.Elapsed.TotalMilliseconds:F1} " +
                    $"sampled_peak_live_bytes={sampledPeak} samples={samples} process_peak_bytes={process.PeakWorkingSet64}");
            }
        }
    }
}
