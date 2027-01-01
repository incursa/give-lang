// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using System.Collections.Concurrent;

// Hold actual provider receipts so the checks depend on order, not elapsed time.
internal static class PromptChecks
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static async Task Run(Func<string, LinkedEntry> bind)
    {
        foreach (var file in new[] { "Prompt.gv", "Helper.gv" })
        {
            using var prompt = new StreamReader(typeof(PromptChecks).Assembly.GetManifestResourceStream(file)!);
            await Compare(bind, prompt.ReadToEnd());
            Console.WriteLine($"PASS {file} scoped prompt, both reply orders, failed writes, final receipt, par and serial main controls (checked and prepared)");
        }
    }

    static async Task Compare(Func<string, LinkedEntry> bind, string source)
    {
        var scoped = bind(source);
        var independent = bind(source.Replace("serial prompt", "par prompt"));
        var sequential = bind(source.Replace("public int main", "public serial int main"));
        foreach (bool check in new[] { true, false })
        {
            await Hold(scoped, check, Scenario.PriceFirst);
            await Hold(scoped, check, Scenario.InputFirst);
            await Hold(scoped, check, Scenario.FailedFlush);
            await Hold(scoped, check, Scenario.FailedPriceWrite);
            await Hold(independent, check, Scenario.NoBarrier);
            await Hold(sequential, check, Scenario.SerialMain);
        }
    }

    enum Scenario { PriceFirst, InputFirst, FailedFlush, FailedPriceWrite, NoBarrier, SerialMain }

    static async Task Hold(LinkedEntry entry, bool check, Scenario scenario)
    {
        static TaskCompletionSource<object> Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompt = Gate();
        var price = Gate();
        var input = Gate();
        var reading = Gate();
        var printing = Gate();
        var priceReceipt = Gate();
        var total = Gate();
        var receipt = Gate();
        var events = new ConcurrentQueue<string>();
        void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException($"{scenario}: {message}. Observed {string.Join(", ", events)}");
        }

        var runner = new AsyncEntryRunner(entry, (binding, args, _) =>
        {
            switch (binding.Contract.Name)
            {
                case "host.Calculator.Console.ReadLine":
                    events.Enqueue("read");
                    reading.SetResult(0);
                    return input.Task;
                case "host.Give.Http.SendV3":
                    Require(args is ["GET", "price", "", byte[] { Length: 0 }, byte[] { Length: 0 }, 16],
                        "Unexpected HTTP request");
                    events.Enqueue("GET");
                    return price.Task;
                case "host.Calculator.Console.WriteLine":
                    string line = (string)args.Single();
                    events.Enqueue(line);
                    if (line == "Quantity?") return prompt.Task;
                    if (line == "300")
                    {
                        printing.SetResult(0);
                        return priceReceipt.Task;
                    }
                    if (line == "1200")
                    {
                        total.SetResult(0);
                        return receipt.Task;
                    }
                    throw new InvalidOperationException("Unexpected output");
                default: throw new InvalidOperationException(binding.Contract.Name);
            }
        });
        var done = check ? runner.RunCheckedAsync([]) : runner.RunAsync([]);
        async Task FailWrite(TaskCompletionSource<object> write, int expectedCount)
        {
            var error = new IOException("Write failed");
            write.SetException(error);
            try { await done.WaitAsync(Timeout); throw new InvalidOperationException("Expected write failure"); }
            catch (IOException e) when (ReferenceEquals(e, error)) { }
            Require(events.Count == expectedCount, "Unexpected read or write after failure");
        }
        Require(events.Contains("Quantity?") && events.Contains("GET") == (scenario != Scenario.SerialMain)
            && events.Contains("read") == (scenario == Scenario.NoBarrier),
            "Wrong operations before prompt acknowledgment");
        byte[] response = [0, 200, .. "325"u8];
        if (scenario == Scenario.FailedFlush)
        {
            input.SetResult("4"); // Buffered input must remain untouched.
            price.SetResult(response);
            await FailWrite(prompt, 2);
            return;
        }
        if (scenario == Scenario.InputFirst) input.SetResult("4");
        prompt.SetResult(0);
        await reading.Task.WaitAsync(Timeout);
        if (scenario == Scenario.SerialMain)
        {
            Require(!events.Contains("GET"), "GET preceded quantity");
            input.SetResult("4");
        }
        Require(!printing.Task.IsCompleted, "Price printed before HTTP reply");
        price.SetResult(response);
        await printing.Task.WaitAsync(Timeout);
        if (scenario is Scenario.PriceFirst or Scenario.NoBarrier)
        {
            priceReceipt.SetResult(0);
            Require(!done.IsCompleted && !total.Task.IsCompleted, "Total preceded quantity");
            input.SetResult("4");
        }
        else
        {
            Require(!total.Task.IsCompleted, "Total preceded price acknowledgment");
            if (scenario == Scenario.FailedPriceWrite)
            {
                input.SetResult("4");
                await FailWrite(priceReceipt, 4);
                return;
            }
            priceReceipt.SetResult(0);
        }
        await total.Task.WaitAsync(Timeout);
        Require(!done.IsCompleted, "Published result before final write completed");
        receipt.SetResult(0);
        Require(Equals(await done.WaitAsync(Timeout), 1200) && events.Count == 5 &&
            events.Where(e => e is not ("GET" or "read")).SequenceEqual(["Quantity?", "300", "1200"]),
            "Unexpected result or output order");
    }
}
