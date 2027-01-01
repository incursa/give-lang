// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Fulfillment;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class Program
{
    private static async Task Demand(string folder)
    {
        foreach (string policy in new[] { "stock", "price", "guard" })
        foreach (bool serial in new[] { false, true })
        foreach (bool swap in new[] { false, true })
        {
            string name = $"{policy}-{(serial ? "serial" : "ordinary")}-{(swap ? "pa" : "ap")}";
            string path = Path.Combine(folder, "variants", name + ".json");
            var entry = Submission.Link(EntryPackage.Read(File.ReadAllBytes(path)));
            bool priceFirst = serial ? swap : policy == "price";
            bool independent = !serial && policy != "guard";
            string first = priceFirst ? "P" : "A";
            string both = priceFirst ? "PA" : "AP";
            var unavailable = new ArithmeticException("No stock reading.");
            var noPrice = new FormatException("Bad price.");
            Exception primary = priceFirst ? noPrice : unavailable;

            foreach (bool reference in new[] { true, false })
            {
                // A previously available synchronous entry is the control.
                string reads = "";
                var old = new EntryRunner(entry, (binding, _) =>
                {
                    if (binding.Contract.Name.EndsWith(".Available", StringComparison.Ordinal))
                    {
                        reads += "A";
                        throw unavailable;
                    }
                    reads += "P";
                    throw noPrice;
                });
                try
                {
                    if (reference) old.RunChecked([Frame()]);
                    else old.Run([Frame()]);
                    throw new Exception("Failure disappeared.");
                }
                catch (Exception error)
                {
                    Check(ReferenceEquals(error, primary) && reads == (independent ? both : first), name);
                }

                foreach (var mode in new[] { "throw", "faulted", "stock-first", "price-first" })
                {
                    reads = "";
                    var stock = Hold<int>();
                    var price = Hold<int>();
                    int publications = 0;
                    Task<int> Next(string id, Task<int> task, Exception error)
                    {
                        reads += id;
                        return mode switch
                        {
                            "throw" => throw error,
                            "faulted" => Task.FromException<int>(error),
                            _ => task
                        };
                    }
                    var service = new Submission(entry, (_, _) => Next("A", stock.Task, unavailable),
                        (_, _) => Next("P", price.Task, noPrice),
                        (_, _) => { publications++; return Task.FromResult(1L); });
                    var work = service.SubmitAsync(Frame(), reference);
                    Check(reads == (independent ? both : first), $"{name} {mode} starts {reads}");
                    if (mode is "stock-first" or "price-first")
                    {
                        Check(!work.IsCompleted, name + " returned while held");
                        if (independent)
                        {
                            if (mode == "price-first") price.SetException(noPrice); else stock.SetException(unavailable);
                            Check(!work.IsCompleted, name + " returned the earliest fault without a drain");
                            if (mode == "price-first") stock.SetException(unavailable); else price.SetException(noPrice);
                        }
                        else if (priceFirst) price.SetException(noPrice);
                        else stock.SetException(unavailable);
                    }
                    var error = await Expect<Exception>(work);
                    Check(ReferenceEquals(error, primary) && reads == (independent ? both : first) && publications == 0,
                        $"{name} {mode} {error} {reads}");
                }

                reads = "";
                var invalid = new Submission(entry,
                    (_, _) => { reads += "A"; return Task.FromResult(-1); },
                    (_, _) => { reads += "P"; return Task.FromException<int>(noPrice); },
                    (_, _) => throw new Exception("Unexpected publication."));
                var failure = await Expect<Exception>(invalid.SubmitAsync(Frame(), reference));
                bool skipped = !serial && policy == "guard";
                Check(skipped ? failure is ContractException && reads == "A" :
                    ReferenceEquals(failure, noPrice) && reads == (serial && swap ? "P" : both),
                    $"{name} invalid stock, got {failure.GetType().Name} after {reads}");
            }
        }
    }
}
