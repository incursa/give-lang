// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using Monad.Compiler;
using Monad.Library;

namespace Monad.Types;

internal static class Checks
{
    public static void Run(Product product, string domain, string batch, ImmutableArray<string> exports)
    {
        // Keep the fixture mutations independent of checkout line endings.
        domain = domain.ReplaceLineEndings("\n");
        int passed = 0;
        void Expect(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"Failed {name}.");
            passed++;
        }

        void Reject(Action test, string expected)
        {
            try { test(); }
            catch (InvalidDataException ex) when (ex.Message.Contains(expected, StringComparison.Ordinal))
            {
                passed++;
                return;
            }
            throw new InvalidOperationException($"Expected rejection containing '{expected}'.");
        }

        Expect(product.Functions.Select(f => f.Name).SequenceEqual(exports), "only requested exports");
        foreach (var function in product.Functions)
        {
            var nodes = function.Graph.Nodes;
            var labels = function.Name == "ParcelCents";
            Expect(function.ParameterKinds.SequenceEqual([TextKind.Int, TextKind.Int, TextKind.Int,
                labels ? TextKind.Lines : TextKind.Bytes]) && function.ReturnKind == TextKind.Int, "primitive ABI");
            Expect(nodes.Length == 7 && nodes[4].Op == (labels ? "Count" : "ByteCount") &&
                nodes[4].Inputs is [4] && nodes[5] is { Op: "Mul", Inputs: [5, 3] } &&
                nodes[6] is { Op: "Add", Inputs: [6, 3] } && function.Graph.Result == 7,
                "only count and price contribute, in shape order");
            Expect(nodes.All(n => n.After.IsEmpty && n.Guards.IsEmpty), "no extra completion barriers");
            Console.WriteLine($"{function.Name} {string.Join(" ", nodes.Select(n => $"{n.Id}={n.Op}({string.Join(",", n.Inputs)})"))}");
        }

        static Type LoadApi(Product program) =>
            Assembly.Load(Cil.Emit("BatchPrices", "Demo.Pricing", program.Functions))
                .GetType("Demo.Pricing", throwOnError: true)!;
        var api = LoadApi(product);
        var parcels = api.GetMethod("ParcelCents")!.CreateDelegate<Func<int, int, int, string[], int>>();
        var transfers = api.GetMethod("TransferCents")!.CreateDelegate<Func<int, int, int, byte[], int>>();
        int parcel = parcels(99, 77, 125, ["Box", "Label", "Paper"]);
        int transfer = transfers(99, 77, 2, [1, 2, 3, 4]);
        Expect(parcel == 500 && transfer == 10, "real CIL batch fees");
        Expect(parcels(0, 0, 125, []) == 125 && transfers(0, 0, 2, []) == 2, "empty list setup fee");
        Expect(parcels(1, 2, 1, ["", "a\nb", "🚀"]) == 4, "count elements, including empty entries");
        Expect(transfers(0, 0, int.MaxValue, [0]) == -2, "wrapping i32");
        Console.WriteLine($"CIL returned {parcel} parcel cents and {transfer} transfer cents.");

        const int lines = TextCatalog.MaxLines, units = TextCatalog.MaxUnits;
        Expect(parcels(0, 0, 1, [.. Enumerable.Repeat("", lines)]) == lines + 1, "list count boundary");
        Expect(parcels(0, 0, 1, [new string('a', units)]) == 2, "text boundary");
        Expect(transfers(0, 0, 1, new byte[units]) == units + 1, "byte boundary");
        Reject(() => parcels(0, 0, 1, new string[lines + 1]), "lines");
        Reject(() => parcels(0, 0, 1, [new string('a', units), "x"]), "units");
        Reject(() => transfers(0, 0, 1, new byte[units + 1]), "units");
        Reject(() => parcels(0, 0, 1, ["\ud800"]), "UTF-16");
        Reject(() => parcels(0, 0, 1, [null!]), "text");
        Reject(() => transfers(0, 0, 1, null!), "bytes");

        void BadDomain(string from, string to, string diagnostic) =>
            Reject(() => TypeBridge.Compile(domain.Replace(from, to), batch, exports), diagnostic);
        void BadBatch(string from, string to, string diagnostic) =>
            Reject(() => TypeBridge.Compile(domain, batch.Replace(from, to), exports), diagnostic);

        BadDomain("Order(order, customer,", "Order(customer, order,", "MS3040");
        BadDomain("price, quantity)", "quantity, price)", "MS3040");
        BadDomain("Quantity Units;\n}", "Quantity Count;\n}", "missing field 'Units'");
        BadDomain("Quantity Units;\n    UnitCents Price;", "OrderId Units;\n    UnitCents Price;", "MS3058");
        BadDomain("shape Billable {", "shape Billable { OrderId Units;", "MS3052");
        BadDomain("record Order {", "record Order { UnitCents Units;", "MS3052");
        BadDomain("value(row.Units)", "row.Units", "MS3040");
        BadDomain("shape Billable", "interface Billable", "MS3058");
        BadDomain("shape Billable", "record Billable", "MS3058");
        Reject(() => TypeBridge.Compile(domain + "\nOrderId Bad(CustomerId id) { return id; }", batch, exports), "MS3040");
        Reject(() => TypeBridge.Compile(domain, batch, ["Charge"]), "Cannot export typed helper");
        BadBatch("Price(orderNumber, customerNumber, unitCents, count)", "Charge(count, unitCents)", "cannot call typed helper");
        BadBatch("List<text>", "List<int>", "only List<text>");
        BadBatch("List<text>", "List<List<text>>", "only List<text>");
        BadBatch("int ParcelCents", "List<text> ParcelCents", "only on parameters");
        BadBatch("Size(labels)", "Size(unitCents)", "needs a list parameter");
        BadBatch("Size(labels)", "ByteCount(labels)", "MS5108");
        BadBatch("Size(labels)", "Size(labels, labels)", "needs a list parameter");

        BadBatch("Size(labels)", "Size(labels.Part)", "needs a list parameter");
        BadBatch("Size(labels)", "Size(labels)>", "MS2004");
        BadBatch("Size(labels)", "Size(labels)@", "MS1001");
        BadBatch("Size(labels)", "Size(labels) /*", "MS1002");

        // The domain permits more fields than a flattened library signature.
        static string Wide(int count) => "shape Wide { " +
            string.Join(" ", Enumerable.Range(0, count).Select(i => $"int F{i};")) + " }\n";
        const string first = "int First(Wide row) { return row.F0; }";
        Expect(TypeBridge.Compile(Wide(64) + domain, batch, exports).Functions.Length == 2,
            "64 fields bind even when unused");
        Expect(TypeBridge.Compile(Wide(65) + domain, batch, exports).Functions.Length == 2,
            "a wide declaration does not widen a library signature");
        Expect(TypeBridge.Compile(Wide(32) + domain + first, batch, exports).Functions.Length == 2,
            "32 flattened parameters");
        Reject(() => TypeBridge.Compile(Wide(33) + domain + first, batch, exports), "MS5201");

        var comments = "// Size(labels) Charge(x) List<int>\n" +
            batch.Replace("List<text>", "List /* label */ < text\n >").Replace("Size(labels)", "Size /* n */ (labels)");
        var spaced = TypeBridge.Compile(domain, comments, exports);
        Expect(spaced.Primitive.Contains("// Size(labels) Charge(x) List<int>") &&
            spaced.Primitive.Contains("/* label */") && spaced.Functions[0].Graph.Nodes[4].Op == "Count", "token-aware specialization");
        var pair = TypeBridge.Compile(domain, """
            int SizeBoth(List<byte>data, List<text>labels) {
                par counts {
                    var a = Size(data);
                    var b = Size(labels);
                }
                return a + b;
            }
            """, ["SizeBoth"]).Functions.Single();
        Expect(pair.Graph.Nodes is [_, _, { Op: "ByteCount", Inputs: [1] }, { Op: "Count", Inputs: [2] }, { Op: "Add" }],
            "two specializations in one scope");
        // Make an unprojected field fail. Ordinary demand can omit that field.
        // A serial Price must await every statement before returning the amount.
        var fallible = domain.Replace("var order = OrderId(orderNumber);",
            "var quotient = orderNumber / customerNumber; var order = OrderId(quotient);");
        var lazy = TypeBridge.Compile(fallible, batch, ["Price"]);
        var serial = TypeBridge.Compile(fallible.Replace("int Price(", "serial int Price("), batch, ["Price"]);
        static int Price(Product program) =>
            LoadApi(program).GetMethod("Price")!.CreateDelegate<Func<int, int, int, int, int>>()(99, 0, 125, 3);
        Expect(Price(lazy) == 500, "unused failed field has no demand");
        Reject(() => Price(serial), "division by zero");
        Expect(serial.Functions.All(f => f.Graph.Nodes.Any(n => !n.After.IsEmpty)), "retain explicit serial gates");
        Console.WriteLine($"{passed} checks passed.");
    }
}
