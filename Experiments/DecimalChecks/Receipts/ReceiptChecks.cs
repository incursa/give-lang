// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ReceiptChecks
{
    public static void Run(GiveModule module)
    {
        const string folder = "Experiments/DecimalChecks";
        const string money = "record.Decimal.coefficient.long.scale.int";
        const string modulePin = "cb9a51dc87b8d3b8f15dd006cb001ebcd390c69d7e13f07cdea0f1c2f318c83b";
        const string legacyPin = "0a20f5dc07eb6f13a1f042747df3902d2df1a06a62f0516df56c254df5eaa303";
        Check(Convert.ToHexStringLower(SHA256.HashData(module.Write())) == modulePin, "Decimal module bytes changed");

        static void Check(bool valid, string label)
        {
            if (!valid) throw new Exception(label);
        }

        var feeSource = File.ReadAllText("Experiments/RecordInputChecks/Fee.gv");
        var feeBuild = module.Link(SyntaxTree.ParseText(feeSource)).Plan();
        if (feeBuild.Scalar is not { } scalar || !feeBuild.Diagnostics.IsEmpty)
            throw new Exception("Fee.gv " + string.Join(", ", feeBuild.Diagnostics));
        var feeBytes = Encoding.UTF8.GetBytes(scalar.Write());
        Check(Convert.ToHexStringLower(SHA256.HashData(feeBytes)) ==
            "81bfde91ac215d4393131212119f6f654dfb51338ea215923479221858d8144c", "Fee.gv bytes changed");
        var fee = ScalarPlan.Read(feeBytes);
        Check(fee.Input == money && fee.Output == "record.PriceAndFee.coefficient.long.scale.int.feeCents.long",
            "Fee.gv signature");

        var legacy = Load("OverBudget.gv", "text", "text");
        var receipt = Load("Receipts/Receipt.gv", "text", "record.Receipt.printed.text");
        var numeric = Load("Receipts/Total.gv", money, money);
        var itemized = Load("Receipts/Itemized.gv", money, "record.Itemized.feeCents.long.printed.text");

        Func<bool, object, object> Load(string file, string input, string output)
        {
            var source = File.ReadAllText(Path.Combine(folder, file));
            var build = module.Link(SyntaxTree.ParseText(source)).Plan();
            if (build.Transform is not { } transform || !build.Diagnostics.IsEmpty || build.Scalar != null)
                throw new Exception(file + " expected retained transform " + string.Join(", ", build.Diagnostics));
            var bytes = transform.Write();
            var plan = TransformPlan.Read(bytes);
            var package = plan.Package;
            var version = output == "text" ? TransformPlan.Schema : TransformPlan.RecordSchema;
            Check(plan.Version == version && plan.Input == input && plan.RecordInput == (input == money ? money : null)
                && bytes.SequenceEqual(plan.Write()), file + " transform round trip");
            Check(package.UsesRetainedFolds && package.Definitions.All(d => d.Plan.Steps.Length <= 256),
                file + " retained bounds");
            if (output == "text")
                Check(Convert.ToHexStringLower(SHA256.HashData(bytes)) == legacyPin, "OverBudget.gv bytes changed");
            else
                Check(package.RecordResults.TryGetValue(plan.Name, out var result)
                    && RecordLayout.Ports(result.Output).First().Layout.Descriptor == output, file + " public layout");
            var runner = new EntryRunner(package.Link([plan.Name], [])[plan.Name],
                (_, _) => throw new Exception("Unexpected host call"));
            Console.WriteLine($"{file} {plan.Version} {package.Definitions.Length} bodies");
            return (prepared, value) =>
            {
                var ports = TransformArguments.Bind(plan, value);
                return prepared ? runner.Run(ports) : runner.RunChecked(ports);
            };
        }

        // Reverse insertion order to check that binding follows the Decimal layout.
        static PublishedRecord Amount(long n, int scale) =>
            new("Decimal", new Dictionary<string, object> { ["scale"] = scale, ["coefficient"] = n });

        static object Observe(Func<object> run)
        {
            try { return run(); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { return failure; }
        }

        static void Expect(object actual, string type, string label, params (string Key, object Value)[] fields)
        {
            if (actual is not PublishedRecord row || row.Type != type)
                throw new Exception($"{label} expected {type}, got {actual}");
            Check(row.Fields.Keys.SequenceEqual(fields.Select(f => f.Key)), $"{label} incomplete or reordered {type}");
            foreach (var (key, value) in fields)
                Check(Equals(row.Fields[key], value), $"{label} {type}.{key} expected {value}, got {row.Fields[key]}");
        }

        static decimal Unit(int scale)
        {
            decimal unit = 1;
            for (int i = 0; i < scale; i++) unit *= 10;
            return unit;
        }

        // Adjacent coefficients straddle the last representable total at each scale.
        // A fee can be perfectly representable even when the final addition fails.
        (long N, int Scale)[] prices = [
            (0, 0), (100, 2), (300, 2), (-100, 2), (-300, 2), (12340, 3), (-12340, 3),
            (99, 2), (101, 2), (-99, 2), (-101, 2), (1, 18), (-1, 18),
            (85798809645160705, 0), (85798809645160706, 0),
            (8579880964516070518, 2), (8579880964516070519, 2),
            (-8579880964516070519, 2), (-8579880964516070520, 2),
            (8583372036854775807, 18), (8583372036854775808, 18),
            (-8583372036854775808, 18), (-8583372036854775809, 18),
            (long.MaxValue, 0), (long.MinValue, 0), (long.MaxValue, 18), (long.MinValue, 18)
        ];
        (string Input, object Expected)[] textCases = [
            ("+001.00", "1.08"), ("-0.000", "0.000"), ("", ScalarFailure.Contract), ("1.", ScalarFailure.Contract),
            ("0.0000000000000000000", ScalarFailure.Contract), ("9223372036854775808", ScalarFailure.Overflow),
            ("-9223372036854775809", ScalarFailure.Overflow)
        ];

        foreach (bool prepared in new[] { false, true })
        {
            void Text(string input, object expected)
            {
                var plain = Observe(() => legacy(prepared, input));
                var wrapped = Observe(() => receipt(prepared, input));
                Check(Equals(plain, expected), $"OverBudget({input}) expected {expected}, got {plain}");
                if (expected is string printed) Expect(wrapped, "Receipt", input, ("printed", printed));
                else Check(Equals(wrapped, expected), $"Receipt({input}) expected {expected}, got {wrapped}");
            }

            foreach (var (input, expected) in textCases) Text(input, expected);
            foreach (int scale in new[] { -1, 19 })
                Check(Observe(() => itemized(prepared, Amount(1, scale))) is ScalarFailure.Contract,
                    $"Invalid Decimal scale {scale}");
            Check(Observe(() => itemized(prepared, Amount(1, 0) with { Type = "Money" })) is ScalarFailure.InvalidValue,
                "Wrong record identity accepted");

            int lateFailures = 0;
            foreach (var (n, scale) in prices)
            {
                // System.Decimal fits these exact intermediates, including the extra
                // fractional digit of the fee in cents. Round once before addition.
                decimal price = n / Unit(scale);
                string input = price.ToString("F" + scale, CultureInfo.InvariantCulture);
                decimal cents = decimal.Round(price * 7.5m, 0, MidpointRounding.ToEven);
                decimal total = price + cents / 100;
                int places = Math.Max(scale, 2);
                var amount = Amount(n, scale);
                var pair = Observe(() => prepared ? ScalarRunner.Run(fee, amount) : ScalarRunner.RunChecked(fee, amount));
                var sum = Observe(() => numeric(prepared, amount));
                var issued = Observe(() => itemized(prepared, amount));
                if (cents is < long.MinValue or > long.MaxValue)
                    Check(pair is ScalarFailure.Overflow, $"Fee overflow {input}");
                else
                {
                    Expect(pair, "PriceAndFee", input, ("coefficient", n), ("scale", scale), ("feeCents", (long)cents));
                    if (total * Unit(places) is >= long.MinValue and <= long.MaxValue)
                    {
                        string printed = total.ToString("F" + places, CultureInfo.InvariantCulture);
                        Text(input, printed);
                        Expect(sum, "Decimal", input, ("coefficient", (long)(total * Unit(places))), ("scale", places));
                        Expect(issued, "Itemized", input, ("feeCents", (long)cents), ("printed", printed));
                        continue;
                    }
                    lateFailures++;
                }
                Text(input, ScalarFailure.Overflow);
                Check(sum is ScalarFailure.Overflow, $"Expected total overflow for {input}, got {sum}");
                Check(issued is ScalarFailure.Overflow, $"Expected overflow without a partial receipt for {input}, got {issued}");
            }
            Check(lateFailures == 7, $"Expected seven valid fees followed by overflow, got {lateFailures}");
            Text("3.00", "3.22");
            Expect(itemized(prepared, Amount(300, 2)), "Itemized", "after failure", ("feeCents", 22L), ("printed", "3.22"));
            Console.WriteLine($"PASS {(prepared ? "prepared" : "checked")} {prices.Length} prices, " +
                $"{lateFailures} late overflows, {textCases.Length} text cases, 3 rejected inputs and recovery");
        }
    }
}
