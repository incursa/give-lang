// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class IndexedChecks
{
    private static void CheckRepeatedNames(SourceText index, GiveModule library, bool large)
    {
        const string name = "Occurrences.main";
        var caller = Load("Occurrences.gv");
        var direct = new GivePackage([index, caller], entries: [name]);
        var packed = new GivePackage([caller], modules: [library], entries: [name]);
        Check(direct.Model.Write().SequenceEqual(packed.Model.Write()), "Repeated scans changed through a pin");
        foreach (var model in new[] { packed.Model, GiveSpecialization.Apply(direct.Model) })
        {
            var saved = EntryPackage.Read(model.Write());
            var entry = saved.Link([name], [])[name];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host"));
            var emitted = CompiledColumns.Compile(saved);
            int[] scans = large ? [0, 37, 38, 293, 294, 4095, 4096, 4097, 9239] : [37, 38, 4097];
            foreach (int n in scans)
            {
                // A full pass sees each code once. The scan with index 37
                // sees part103 because 37 * 7 = 256 + 3.
                int expected = n / 256 + (n % 256 > 37 ? 1 : 0);
                void Compare(object value) => Check(expected.Equals(value),
                    $"{n} scans found {value} occurrences, expected {expected}");
                Compare(runner.Run([n]));
                Compare(runner.RunChecked([n]));
                Compare(emitted.Run([n]));
            }

            if (!large) continue;
            const int size = 5283;
            long cost = 0;
            object result = runner.RunChecked([size], default, new(observe: e =>
            {
                if (e.Phase == IterationPhase.Visit) cost++;
            }));
            Check(result.Equals(21) && cost > size, "Observed scan lost a visit");
            foreach (var run in new Func<IterationOptions, object>[]
            {
                options => runner.Run([size], default, options),
                options => runner.RunChecked([size], default, options),
                options => emitted.Run([size], iterations: options)
            })
            {
                Check(run(new(cost)).Equals(result), "A repeated index lookup consumed extra visits");
                Throws<IterationLimitException>(() => run(new(cost - 1)));
            }
        }
    }
}
