// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static partial class Program
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static SourceText Source(string name, bool serial = false)
    {
        using var file = typeof(Program).Assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException("Missing embedded Give source", name);
        using var reader = new StreamReader(file);
        string text = reader.ReadToEnd();
        if (serial) text = text.Replace("public int main", "public serial int main");
        return new SourceText(text, name);
    }

    private static EntryPackage Inventory(string file, string entry, bool serial = false)
    {
        var program = new GivePackage([Source(file, serial),
            Source("Stock.gv"), Source("Length.gv"), Source("FrozenDictionary.gv"), Source("Locations.gv")],
            entries: [entry]);
        return EntryPackage.Read(program.Model.Write());
    }

    private static LinkedEntry Order(EntryPackage package) => package.Link(["Desk.main"],
        [new HostBinding(new("host.Desk.Supplier", ["int"], "int", Effect.Read))])["Desk.main"];

    private static void Main(string[] args)
    {
        if (args is ["--dispatch", .. var rest])
        {
            DispatchChecks(rest).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--riders"])
        {
            RiderChecks();
            return;
        }
        bool admissionOnly = args is ["--admission"];
        if (args.Length != 0 && !admissionOnly) throw new ArgumentException("Expected no arguments, --admission, --riders or --dispatch.");
        var order = Order(Inventory("Order.gv", "Desk.main"));
        var shelf = Inventory("Shelf.gv", "Shelf.Total").Link(["Shelf.Total"], [])["Shelf.Total"];
        AdmissionChecks(order, shelf);
        if (admissionOnly) return;

        ResourceControls().GetAwaiter().GetResult();
        MapBoundaries();
        var serial = Order(Inventory("Order.gv", "Desk.main", serial: true));
        var printer = new GivePackage([Source("Printer.gv")], entries: ["Printer.Issue"]).Model;
        foreach (bool strict in new[] { true, false })
        {
            Console.WriteLine(strict ? "Checked" : "Prepared");
            foreach (int workers in new[] { 1, 2 })
            {
                Console.WriteLine($"  Two independent rows, map limit {workers} including caller");
                using var budget = CpuExecution.Limit(workers);
                Reads(order, strict, 2, 2, work: () => "map: " + Map(shelf, strict, workers, Batch.Totals))
                    .GetAwaiter().GetResult();
                string faults = Map(shelf, strict, workers, Batch.Faults);
                string canceled = Map(shelf, strict, workers, Batch.Cancel);
                string recovered = Map(shelf, strict, workers, Batch.Totals);
                Console.WriteLine($"  fault: {faults}\n  cancel: {canceled}\n  recovery: {recovered}");
            }
            ExternalCallers(shelf, strict);
            Controls(order, serial, printer, strict).GetAwaiter().GetResult();
        }
        Console.WriteLine("PASS worker and provider checks");
    }

    private static async Task Controls(LinkedEntry order, LinkedEntry serial, EntryPackage printer, bool strict)
    {
        await Reads(order, strict, 2, 1);
        await Reads(serial, strict, 2, 2, serial: true);
        await Reads(order, strict, 1, 2);
        await Reads(order, strict, 8, 2);
        await Reads(order, strict, 2, 2, fail: true);
        await IndependentRequests(order, strict);
        await Receiver(printer, strict, cancelQueued: true);
        await Receiver(printer, strict, cancelQueued: false);
    }
}
