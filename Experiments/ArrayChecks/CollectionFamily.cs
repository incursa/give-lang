// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class CollectionFamily
{
    // Each level combines a record with a variable-length array. Changing
    // the depth changes only Give declarations and normal user expressions.
    private sealed record Family(string Owner, int Depth, bool Reverse = false)
    {
        private static string Kind(int i) => i == 0 ? "Leaf" : $"Level{i}";
        public string Top => Kind(Depth);

        public SourceText Source(bool strict = false)
        {
            var text = new StringBuilder($"namespace {Owner};\n");
            text.AppendLine("public record Leaf { bool valid; int value; requires Allowed; }");
            text.AppendLine("private bool Allowed(bool valid, int value) { return " +
                (strict ? "valid && value > 10" : "valid") + "; }");
            text.AppendLine("private T Keep<T>(T input) { return input; }");
            var levels = Enumerable.Range(1, Depth);
            foreach (int i in Reverse ? levels.Reverse() : levels)
                text.AppendLine($"public record {Kind(i)} {{ string label; {Kind(i-1)}[] children; }}");
            text.AppendLine("private Leaf Make0(int n) { return Leaf(n >= 0, 20 / n); }");
            foreach (int i in levels)
            {
                string empty = i == 1 ? "Leaf(true, 21)" : $"{Kind(i-1)}(\"empty\", {Kind(i-2)}[]())";
                text.AppendLine($$"""
                    private {{Kind(i)}} Make{{i}}(int n) {
                        var rows = Append({{Kind(i-1)}}[](), {{empty}});
                        var middle = Append(rows, Make{{i-1}}(n));
                        return Keep({{Kind(i)}}("layer{{i}}", Append(middle, rows[0])));
                    }
                    """);
            }
            text.AppendLine($"public {Top} Build(int n) {{ return Make{Depth}(n); }}");
            text.AppendLine($"public {Top} One(int n) {{ return {Top}(\"one\", Append({Kind(Depth-1)}[](),Make{Depth-1}(n))); }}");
            text.AppendLine($"public {Top} Empty(int n) {{ return {Top}(\"none\", {Kind(Depth-1)}[]()); }}");
            return new(text.ToString(), Owner + ".gv");
        }

        public SourceText Consumer()
        {
            var text = new StringBuilder($"namespace Reader;\nimport {Owner};\n");
            text.AppendLine("private Leaf Revise0(Leaf original) { return Leaf(original.valid, original.value + 7); }");
            foreach (int i in Enumerable.Range(1, Depth))
                text.AppendLine($$"""
                    private {{Kind(i)}} Revise{{i}}({{Kind(i)}} original) {
                        var rows = original.children;
                        return {{Kind(i)}}(original.label, ReplaceAt(rows, 1, Revise{{i-1}}(rows[1])));
                    }
                    """);
            var path = string.Concat(Enumerable.Repeat(".children[1]", Depth));
            text.AppendLine($$"""
                public int Amount({{Top}} node) { return node{{path}}.value; }
                public int Outer({{Top}} node) { return Count(node.children); }
                public {{Top}} Revised({{Top}} node) { return Revise{{Depth}}(node); }
                public {{Top}} Forward({{Top}} node) { return node; }
                """);
            return new(text.ToString(), "Reader.gv");
        }

        public SourceText Client() => new($$"""
            namespace Client;
            import {{Owner}};
            import Reader;
            public int CountAll(int n) { return Outer(Forward(Build(n))); }
            public int Value(int n) { return Amount(Forward(Build(n))); }
            public int Difference(int n) {
                var original = Build(n);
                return Amount(Revised(original)) - Amount(original);
            }
            public int Small(int n) { return Outer(One(n)) + Outer(Empty(n)); }
            public int BadIndex(int n) { return Amount(Empty(n)); }
            """, "Client.gv");
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static (ReadOnlyMemory<byte>, string) Pin(byte[] bytes) => (bytes, Hash(bytes));

    private static PublishedRecord[] Rows(PublishedRecord item) => (PublishedRecord[])item.Fields["children"];
    private static int Units(object value) => 1 + (value switch
    {
        PublishedRecord row => row.Fields.Values.Sum(Units),
        PublishedRecord[] rows => rows.Sum(Units),
        string text => text.Length,
        _ => 0
    });

    internal static async Task Run()
    {
        int checks = 0;
        void Check(bool valid, string detail)
        {
            if (!valid) throw new Exception(detail);
            checks++;
        }
        void Reject(Action use, string text)
        {
            try { use(); }
            catch (InvalidDataException e) when (e.Message.Contains(text, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception("Expected refusal containing " + text);
        }

        void Inspect(Family family, PublishedRecord row, int expected)
        {
            for (int level = family.Depth; level > 0; level--)
            {
                string prefix = family.Owner + ".";
                Check(row.Type == prefix + "Level" + level && row.Fields["label"].Equals("layer" + level),
                    $"Wrong owner or label at {level}");
                var children = Rows(row);
                Check(children.Length == 3, $"Wrong length at {level}");
                foreach (int index in new[] { 0, 2 })
                {
                    var side = children[index];
                    Check(level == 1 ? side.Type == prefix + "Leaf" && side.Fields["valid"].Equals(true) &&
                        side.Fields["value"].Equals(21) :
                        side.Type == prefix + "Level" + (level - 1) && side.Fields["label"].Equals("empty") &&
                        Rows(side).Length == 0, $"Damaged sibling {level}.{index}");
                }
                row = children[1];
            }
            Check(row.Type == family.Owner + ".Leaf" && row.Fields["valid"].Equals(true) &&
                  row.Fields["value"].Equals(expected), "Incorrect nested payload");
        }

        string[] entries = ["Client.CountAll", "Client.Value", "Client.Difference", "Client.Small", "Client.BadIndex"];
        foreach (int depth in new[] { 1, 2, 3, 10 })
        foreach (bool reverse in new[] { false, true })
        foreach (string name in depth == 10 ? new[] { "Depot", "Supplies" } : new[] { "Depot" })
        {
            var family = new Family(name, depth, reverse);
            var owner = family.Source();
            var consumer = family.Consumer();
            var client = family.Client();
            var first = GiveModule.Create(family.Owner, [owner]).Write();
            var pin = GiveModule.Read(first, Hash(first));
            var second = GiveModule.CreateWithImports("Reader", [consumer], [pin], new()).Write();
            var modules = GiveModule.ReadMany([Pin(second), Pin(first)], new());
            var source = new GivePackage([client, owner, consumer], entries: [..entries]);
            var mixed = new GivePackage([consumer, client], modules: [pin], entries: [..entries]);
            var sealedCopy = new GivePackage([client], modules: modules, entries: [..entries]);
            var bytes = sealedCopy.Model.Write();
            Check(bytes.SequenceEqual(source.Model.Write()) && bytes.SequenceEqual(mixed.Model.Write()),
                $"Source, mixed or pinned model drift at {depth}, reversed={reverse}");
            // Count requires each immediate constructor. The validator of
            // a deeper child is dormant until its own array is requested.
            await BatchRecords.VerifyCases(sealedCopy.Model, entries, Check,
                (0, -1, depth == 1 ? "Contract" : 3), (0, 0, 3), (1, -1, "Contract"),
                (1, 0, "DivisionByZero"), (1, 1, 20), (1, 2, 10), (2, 0, "DivisionByZero"),
                (2, 2, 7), (3, 0, 1), (3, -1, depth == 1 ? "Contract" : 1), (4, 2, "Bounds"));

            var build = GivePackage.BindDataComponent(family.Owner + ".Build", owner);
            var revise = GivePackage.BindDataComponent("Reader.Revised", consumer, modules: [pin]);
            var amount = GivePackage.BindDataComponent("Reader.Amount", consumer, [owner]);
            var count = GivePackage.BindDataComponent("Reader.Outer", consumer, modules: [pin]);
            foreach (bool reference in new[] { true, false })
            {
                object Run(GiveComponent<object, object> operation, object input) =>
                    reference ? operation.RunChecked(input) : operation.Run(input);
                var before = (PublishedRecord)Run(build, 2);
                var after = (PublishedRecord)Run(revise, before);
                Inspect(family, before, 10);
                Inspect(family, after, 17);
                Check(Run(amount, before).Equals(10) && Run(amount, after).Equals(17) &&
                      Run(count, before).Equals(3), "ReplaceAt mutated the original");
                var exact = Units(before);
                Check(build.TryRun(2, reference, outputLimit: exact) is ScalarResult<object>.Success,
                    "Rejected exact output budget");
                Reject(() => build.TryRun(2, reference, outputLimit: exact - 1), "output limit");
                Check(build.TryRun(0, reference) is ScalarResult<object>.Failure { Kind: ScalarFailure.DivisionByZero } &&
                      build.TryRun(-1, reference) is ScalarResult<object>.Failure { Kind: ScalarFailure.Contract },
                      "Publishing the complete value hid a fault");
                // The same side row occurs twice in Give. The host owns
                // its returned storage and can replace a row independently.
                var side = Rows(after)[2];
                Rows(after)[0] = Rows(after)[1];
                Check(Rows(after)[2] == side && Run(amount, before).Equals(10), "Repeated sibling alias");
                var cursor = after;
                for (int level = 1; level < depth; level++) cursor = Rows(cursor)[1];
                var siblings = Rows(cursor);
                var leaf = siblings[1];
                siblings[1] = leaf with { Type = "Foreign.Leaf" };
                Reject(() => Run(count, after), "Leaf");
                siblings[1] = leaf with { Fields = new Dictionary<string, object> { ["valid"] = false, ["value"] = 17 } };
                Check(count.TryRun(after, reference) is ScalarResult<object>.Failure { Kind: ScalarFailure.Contract },
                    "Host failed to validate a nested field before a count");
                Inspect(family, before, 10);
                Inspect(family, (PublishedRecord)Run(build, 2), 10);
            }
            if (depth == 10)
            {
                var capacity = count.Input.Fields[1].Type.Capacity;
                var oversized = new PublishedRecord(family.Owner + "." + family.Top,
                    new Dictionary<string, object> { ["label"] = "too large", ["children"] = new PublishedRecord[capacity + 1] });
                // Reject the length before trying to read the first null item.
                Reject(() => count.Run(oversized), "Too many elements");
                var changed = GiveModule.Create(family.Owner, [family.Source(strict: true)]).Write();
                Reject(() => GiveModule.ReadMany([Pin(second), Pin(changed)], new()), "Stale pin");
                var fresh = GiveModule.Read(changed, Hash(changed));
                var strict = GivePackage.BindDataComponent("Reader.Outer", consumer, modules: [fresh]);
                var saved = build.Run(2);
                Check(strict.TryRun(saved) is ScalarResult<object>.Failure { Kind: ScalarFailure.Contract } &&
                      count.Run(saved).Equals(3) && strict.Run(build.Run(1)).Equals(3), "Stale validator or snapshot");
            }
        }
        Console.WriteLine($"PASS {checks} nested collection family checks");
    }
}
