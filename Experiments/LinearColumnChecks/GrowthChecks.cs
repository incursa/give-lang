// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GrowthChecks
{
    private const string Source = """
        namespace Growth;
        import Give.Stacks;
        import Give.Sequences;
        private record Frame { int ordinal; int width; }

        public int Frames(int n) {
            var frames = Empty<Frame>();
            for (var i = 0; i < n; i++) {
                frames = Push(frames, Frame(i, i + 2));
            }
            var branch = Push(Pop(frames), Frame(99, 100));
            return Peek(frames).ordinal + Peek(branch).width + Peek(Pop(branch)).ordinal;
        }

        public int Text(int n) {
            var rows = string[]();
            for (var i = 0; i < n; i++) { rows = Append(rows, "abc"); }
            return Length(rows[n - 1]);
        }

        public int Lists(int n) {
            var rows = NewList<Frame>();
            for (var i = 0; i < n; i++) { rows = AddLast(rows, Frame(i, i + 2)); }
            var left = SetItem(rows, 0, Frame(17, 18));
            var right = SetItem(rows, n - 1, Frame(21, 22));
            return ItemAt(rows, 0).ordinal + ItemAt(left, 0).width
                + ItemAt(right, n - 1).width + ItemAt(rows, n - 1).ordinal;
        }

        public int Buffers(int n) {
            var page = NewBuffer<string>();
            for (var i = 0; i < n; i++) { page = Write(page, "📐"); }
            var old = Snapshot(page);
            var revised = Write(Reset(page), "new");
            var more = AddLast(Snapshot(revised), "last");
            var next = Write(ToBuffer(more), "abcde");
            return Length(ItemAt(old, 0)) + Length(ItemAt(old, n - 1))
                + Length(ItemAt(more, 0)) + Length(ItemAt(more, 1))
                + Length(ItemAt(Snapshot(next), 2)) + Written(revised)
                + Written(next) + ListCount(old);
        }

        public int SelectField(int n) {
            var old = AddLast(NewList<Frame>(), Frame(5, 1 / (n - n)));
            var copy = Snapshot(Write(ToBuffer(old), Frame(7, 8)));
            if (n == 0) { return ListCount(copy); }
            if (n == 1) { return ItemAt(old, 0).width; }
            var total = 0;
            for (var i = 0; i < ListCount(copy); i++) {
                total = total + ItemAt(copy, i).ordinal;
            }
            return total;
        }

        public int Reuse() {
            var page = Write(Write(NewBuffer<int>(), 12), 15);
            var old = Snapshot(page);
            var one = Write(Reset(page), 20);
            var latest = Write(Write(one, 25), 30);
            return ItemAt(old, 1) + ItemAt(Snapshot(latest), 2);
        }

        public int Hidden(int n) {
            var first = Write(Write(NewBuffer<int>(), 3), 4);
            var reset = Reset(first);
            var one = Snapshot(Write(reset, 5));
            if (n == 0) { return ItemAt(Snapshot(reset), 0); }
            if (n == 1) { return ItemAt(one, 1); }
            if (n == 2) { return ItemAt(SetItem(one, 1, 6), 0); }
            if (n == 3) { return ItemOr(one, 1, 7); }
            if (n == 4) { return ItemOr(one, -1, 8); }
            if (n == 5) { return ItemOr(one, 0, 1 / (n - n)); }
            if (n == 6) { return ItemOr(one, 1, 1 / (n - n)); }
            return ItemAt(Snapshot(first), 1);
        }
        """;

    private static SourceText Read(string file) => new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)), file);
    private static GiveModule Pin(string name, SourceText source)
    {
        var bytes = GiveModule.Create(name, [source]).Write();
        return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }

        var stack = Read("Stack.gv");
        var sequences = Read("Sequences.gv");
        var client = new SourceText(Source, "Growth.gv");
        var desk = Read("ParcelDesk.gv");
        var live = new GivePackage([stack, sequences, client, desk]);
        var saved = new GivePackage([client, desk],
            modules: [Pin("Give.Stacks", stack), Pin("Give.Sequences", sequences)]);
        Check(live.Model.Write().SequenceEqual(saved.Model.Write()), "Edited and packed collections differ");
        var reuse = saved.Model.Link(["Growth.Reuse"], [])["Growth.Reuse"];
        var observe = new EntryRunner(reuse, (_, _) => throw new Exception("Unexpected host"));
        var trace = new CheckedEntryTrace(512);
        var meter = new CheckedWorkMeter(new(10000, 100, 10000));
        Check((int)observe.RunRecorded(default, meter, trace) == 45 && !trace.Truncated, "Reset result");
        Check(trace.Events.Where(e => e.Operation is "ColumnAppend.int" or "ColumnSet.int")
            .Select(e => (e.Operation, e.Value)).SequenceEqual([
                ("ColumnAppend.int", "48 bytes"), ("ColumnAppend.int", "52 bytes"),
                ("ColumnSet.int", "52 bytes"), ("ColumnSet.int", "52 bytes"),
                ("ColumnAppend.int", "56 bytes")]), "Writes must reuse both positions before growing");

        foreach (bool specialize in new[] { false, true })
        {
            var original = specialize ? GiveSpecialization.Apply(saved.Model) : saved.Model;
            var model = EntryPackage.Read(original.Write());
            foreach (var name in new[] { "Growth.Frames", "Growth.Text", "Growth.Lists", "Growth.Buffers",
                "Growth.Hidden", "Growth.SelectField", "ParcelDesk.main" })
            {
                var link = model.Link([name], [])[name];
                var cil = CompiledColumns.Compile(new EntryPackage(model.Definitions, [name]));
                var runner = new EntryRunner(link, (_, _) => throw new Exception("Unexpected host"));
                var pending = new AsyncEntryRunner(link, (_, _, _) => throw new Exception("Unexpected host"));
                int[] inputs = name switch
                {
                    "Growth.Hidden" => [0, 1, 2, 3, 4, 5, 6, 7],
                    "Growth.SelectField" => [0, 1, 2],
                    _ => [0, 1, 2, 31, 32, 33, 63, 64, 65, 257]
                };
                foreach (int n in inputs)
                {
                    object expected = name switch
                    {
                        "Growth.Frames" => n < 2 ? "Bounds" : 2 * n + 97,
                        "Growth.Text" => n == 0 ? "Bounds" : 3,
                        "Growth.Lists" => n == 0 ? "Bounds" : n + 39,
                        "Growth.Buffers" => n == 0 ? "Bounds" : n + 20,
                        "Growth.SelectField" => n switch { 0 => 2, 1 => "DivisionByZero", _ => 12 },
                        "Growth.Hidden" => n switch
                        {
                            0 or 1 or 2 => "Bounds", 3 => 7, 4 => 8, 5 => 5, 6 => "DivisionByZero", _ => 4
                        },
                        _ => n == 0 ? "Contract" : n + 139
                    };
                    for (int mode = 0; mode < 5; mode++)
                    {
                        object result;
                        try
                        {
                            result = mode switch
                            {
                                0 => runner.RunChecked([n]),
                                1 => runner.Run([n]),
                                2 => await pending.RunCheckedAsync([n]),
                                3 => await pending.RunAsync([n]),
                                _ => cil.Run([n])
                            };
                        }
                        catch (Exception error) when (ScalarRunner.Classify(error) is { } kind) { result = kind.ToString(); }
                        Check(expected.Equals(result), $"{name}({n}) mode {mode} expected {expected}, got {result}");
                    }
                }

                if (specialize || name is "Growth.Hidden" or "Growth.SelectField" or "ParcelDesk.main") continue;
                // Include the scheduler and all calls, after warmup. A full prefix
                // copy on every append grows toward 16x for four times the input.
                long Bytes(int n)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    _ = runner.Run([n]);
                    return GC.GetAllocatedBytesForCurrentThread() - before;
                }
                long small = Bytes(1024), large = Bytes(4096);
                Console.WriteLine($"{name} 1024 / 4096 items allocated {small} / {large} bytes");
                Check(small > 0 && large < 6 * small, name + " excessive allocation growth");
            }
        }
        Console.WriteLine($"PASS {checks} growable collection checks");
    }
}
