// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private const ModelProfile Linked = ModelProfile.LinkedEntries;
    private static CheckedModel LinkedText(string text) => ModelText.Read(Encoding.UTF8.GetBytes(text), Linked);

    private static void CheckOutcomes(string path, string output)
    {
        var model = RoundTrip(path, output, Linked);
        foreach (var decoded in new[] { LinkedText(ListingOf(model)), CompactModel.Read(CompactModel.Write(model), Linked) })
        foreach (bool guided in new[] { false, true })
        {
            object Call(string route, int x) => guided ?
                CompositionRunner.Run(decoded.Package.Library!, route, x) :
                CompositionRunner.RunChecked(decoded.Package.Library!, route, x);
            Require(Call("Shares.Maybe", 0) is PublishedOption(false, null) &&
                Call("Shares.Maybe", 1) is PublishedOption(true, 12), "An absent payload demanded a division.");
            foreach (int n in new[] { int.MinValue, -1, 0, 1, 2, 3, 4, 5, 12, int.MaxValue })
            {
                int share = n == 0 ? 12 : 12 / n;
                var value = Call("Shares.Result", n);
                var report = Call("Shares.Report", n);
                if (n == 0)
                    Require(value is PublishedResult(2, null) && report is PublishedResult(2, null),
                        "Division by zero must be an error without a payload.");
                else
                    Require(value is PublishedResult(0, int part) && part == share &&
                        report is PublishedResult(0, PublishedRecord record) && record.Type == "Report" &&
                        record.Fields["perPerson"] is int amount && amount == share, "Wrong scalar or record result.");
                foreach (string route in new[] { "Api.Default", "Api.Chained", "Api.Delivered", "Api.Original" })
                    Require(Execute(Pure(decoded, route), [n], guided) == new Outcome(route == "Api.Original" ? n : share),
                        $"Changed nested projection or fallback in {route}.");
            }
        }
        Console.WriteLine("PASS linked absence, typed failure, recovery and nested scalar and entry projections");
    }

    // Lists of calls carry order and multiplicity even when every port is i32.
    // The shared slot budget includes unused parts and each fold function once.
    private static void CheckCompositionLimits()
    {
        const string program = """
            give.model.0 checked.linked.1
            part Inc
              main(%1: i32) -> i32
                %2: i32 = const 1
                %3: i32 = add.checked(%1, %2)
                result %3
              end
            end
            part Twice
              main(%1: i32) -> i32
                %2: i32 = add.checked(%1, %1)
                result %2
              end
            end
            route Apply(Inc, Twice)
            export Limit.Apply(%1: i32) -> i32
              %2: i32 = use Apply(%1)
              result %2
            end
            """;
        static string Calls(int n) => string.Join(", ", Enumerable.Repeat("Inc", n));
        static void Verify(string input, int expected)
        {
            var model = LinkedText(input);
            var bytes = CompactModel.Write(model);
            var read = CompactModel.Read(bytes, Linked);
            var again = LinkedText(ListingOf(read));
            Require(model.Package.Write().SequenceEqual(again.Package.Write()) &&
                CompactModel.Write(again).SequenceEqual(bytes), "Unstable composition order or part table.");
            foreach (bool guided in new[] { false, true })
                Require(Execute(Pure(again, "Limit.Apply"), [3], guided) == new Outcome(expected),
                    "Reordered or dropped a scalar call.");
        }
        static void Reject(string source, string expected)
        {
            try { LinkedText(source); }
            catch (InvalidDataException e) when (e.Message.Contains(expected, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException($"Expected rejection for {expected}.");
        }
        Verify(program, 8);
        Verify(program.Replace("Inc, Twice", "Twice, Inc"), 7);
        Verify(program.Replace("Inc, Twice", Calls(64)), 67);
        Reject(program.Replace("Inc, Twice", Calls(65)), "64");
        // Seven slots above + 15 full bodies + 249 slots in the last body.
        static string Padding(int last) => string.Concat(Enumerable.Range(1, 16).Select(i =>
            $"part Padding.P{i} main() -> i32 " +
            string.Concat(Enumerable.Range(1, i == 16 ? last : 256).Select(s => $"%{s}: i32 = const 0 ")) +
            "result %1 end end\n"));
        Verify(program.Replace("route Apply", Padding(249) + "route Apply"), 8);
        Verify(program.Replace("route Apply", Padding(250) + "route Apply"), 8);
        Console.WriteLine("PASS repeated calls, order, 64/65 route lengths and shared 4096/4097 slot round trips");
    }

    private static void CheckLinked(string path, string python, string output)
    {
        CheckCompositionLimits();
        CheckOutcomes(Path.Combine(Path.GetDirectoryName(path)!, "Share.gasm"), output);
        var model = RoundTrip(path, output, Linked);
        var second = RoundTrip(python, output, Linked);
        byte[] bytes = CompactModel.Write(model);
        Require(bytes.SequenceEqual(ReadFile(python)) && second.Package.Write().SequenceEqual(model.Package.Write()),
            "Independent linked authors disagree.");
        var library = model.Package.Library!;
        string pin = Convert.ToHexStringLower(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
        Require(model.Package.Version == "give.entries.v2" && library.Version == "give.composition.v2" &&
            library.InputPort("Counter.Finish") == "int" && library.OutputPort("Counter.Finish") == "int" &&
            library.OutputPort("Counter.Make") == "record.Counter.total.int@" + pin, "Changed module identity.");
        foreach (var decoded in new[] { model, second, CompactModel.Read(bytes, Linked), LinkedText(ListingOf(model)) })
        foreach (string route in new[] { "Quota.Count", "Quota.Project" })
        foreach (bool guided in new[] { false, true })
        {
            var runner = Pure(decoded, route);
            foreach (int n in new[] { 0, 1 })
                Require(Execute(runner, [n], guided) == new Outcome(int.MaxValue - 1 + n), $"Counter at {n} through {route}.");
            foreach (int n in new[] { -1, 2, 10, 65536, 65537 })
            {
                try { Execute(runner, [n], guided); }
                catch (CompositionException issue)
                {
                    var expected = n is -1 or 65537 ? ScalarFailure.Bounds : ScalarFailure.Overflow;
                    Require(issue.Entry == (route == "Quota.Count" ? "Counter.Finish" : "Counter.Make") &&
                        issue.Part == "Count.Advance" && issue.Ordinal == 0 &&
                        ScalarRunner.Classify(issue.InnerException!) == expected, $"Wrong provenance for {n}.");
                    continue;
                }
                throw new InvalidOperationException($"Expected a fold failure for {n}.");
            }
            Require(Execute(runner, [1], guided, new CancellationToken(true)) == new Outcome(null, "canceled"),
                "Pre-canceled invocation ran.");
        }
        var source = File.ReadAllText(path);
        var digits = LinkedText(source.Replace("Next", "1"));
        Require(CompactModel.Write(LinkedText(ListingOf(CompactModel.Read(CompactModel.Write(digits), Linked))))
            .SequenceEqual(CompactModel.Write(digits)), "Lost a numeric scalar step name.");
        var edited = LinkedText(source.Replace("2147483646", "-2"));
        foreach (bool guided in new[] { false, true })
            Require(Execute(Pure(edited, "Quota.Count"), [65536], guided) == new Outcome(65534), "Edited closed seed.");
        int rejected = 0;
        void Reject(string label, Action action)
        {
            try { action(); }
            catch (InvalidDataException) { rejected++; return; }
            throw new InvalidOperationException($"Accepted {label}.");
        }
        void Bad(string from, string to)
        {
            var text = source.Replace(from, to);
            Require(text != source, $"Missing {from}.");
            Reject(to, () => LinkedText(text));
        }
        foreach (var older in new[] { ModelProfile.CheckedEntries, ModelProfile.OwnedEntries })
        {
            Reject("legacy reader on linked package", () => new CheckedModel(model.Package, older));
            Reject("legacy reader on linked listing", () => ModelText.Read(ModelText.Write(model), older));
            Reject("legacy reader on linked bytes", () => CompactModel.Read(bytes, older));
        }
        Bad("checked.linked.1", "checked.linked.2");
        Bad("type counter", "type unused = \"state.int\"\ntype counter");
        Bad("type counter", "type counter = \"view\"\ntype counter");
        Bad("type counter", "type i32");
        Bad("record.Counter.total.int", "record.Counter.total.unknown");
        Bad("record.Counter.total.int", "record.Counter.total.int@unit.Counter");
        Bad("record.Counter.total.int", "record.Counter.total.int!");
        Bad("record.Counter.total.int", new string('x', 65_602));
        Bad("output \"00", "output \"ff");
        Bad("input \"00", "input \"ff");
        Bad("input \"00", "input \"AA");
        Bad("input \"00", "input \"");
        Bad("int@00", "int@ff");
        Bad("field 0", "field 1");
        Bad("field 0", "field -1");
        Bad("field total", "field other");
        Bad("field total", "field 0");
        Bad("fold.count Next", "fold.bytes Next");
        Bad("step Next", "step Missing");
        Bad("step Next", "step main");
        Bad("Next(%1, %2)", "Next(%1, %3)");
        Bad("Next(%1, %2)", "Next(%1, %2) when (+%2)");
        Bad("step Next(%1: i32", "step Next(%1: i64");
        Bad("add.checked", "add.wrapping");
        Bad("add.checked(%1, %3)", "use Counter.Make(%1)");
        Bad("publish.record(%3)", "publish.record(%2, %3)");
        Bad("Counter.Finish(Count.Advance, Count.Read)", "Counter.Finish(Count.Read, Count.Advance)");
        Bad("Counter.Finish(Count.Advance, Count.Read)", "Counter.Finish(Count.Advance, Missing)");
        Bad("route Counter.Make", "route Counter.Finish");
        Bad("use Counter.Finish", "call Counter.Finish");
        Bad("use Counter.Finish", "use Counter.Make");
        Bad("use Counter.Make(%1)", "use Counter.Make()");
        Bad("use Counter.Make(%1)", "use Counter.Make(%1) after (%2)");
        Bad("field total(%2)", "field total(%2) previous %1");
        Bad("result %3", "result %3 complete (%2)");
        Reject("trailing byte", () => CompactModel.Read([.. bytes, 0], Linked));
        var (truncated, invalid, valid) = Mutations(Linked, bytes);
        Console.WriteLine($"PASS independent linked quota, two routes, pins, fold bounds, cancellation and checked overflow, {rejected} rejections, {truncated} truncations, {invalid} invalid and {valid} valid single-bit edits");
    }
}
