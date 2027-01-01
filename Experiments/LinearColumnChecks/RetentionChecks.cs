// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class RetentionChecks
{
    // Keep the old revision alive in the result. Its trailing item fits on
    // its own, but retaining that item during a second large write would
    // exceed the per-column limit. No custom runtime operation is needed.
    private const string Client = """
        namespace Archive;
        import Give.Stacks;
        import Give.Sequences;

        public int Messages(string payload, int mode) {
            var saved = Push(Push(Push(Empty<string>(), "a"), "b"), payload);
            var one = Pop(Pop(saved));
            var baseStack = if (mode == 0) { one } else { TrimStack(one) };
            var next = Push(baseStack, payload);
            return Length(Peek(next)) + Length(Peek(saved)) + Length(Peek(Pop(next)));
        }

        public int Labels(string payload, int mode) {
            var input = Write(Write(NewBuffer<string>(), "a"), payload);
            var retained = Snapshot(input);
            var empty = Reset(input);
            var next = Write(if (mode == 0) { empty } else { TrimBuffer(empty) }, payload);
            return Length(ItemAt(Snapshot(next), 0)) + Length(ItemAt(retained, 1));
        }

        public int Revise(string payload, int mode) {
            var input = Write(Write(Write(NewBuffer<string>(), "a"), "b"), payload);
            var first = Snapshot(input);
            var one = Snapshot(Write(Reset(input), "x"));
            var live = if (mode == 0) { one } else { TrimList(one) };
            var second = AddLast(live, payload);
            return Length(ItemAt(second, 1)) + Length(ItemAt(first, 2)) + ListCount(second);
        }

        private record Frame { int index; int spare; }

        public int Frames(int n) {
            var full = Empty<Frame>();
            for (var i = 0; i < n; i++) {
                full = Push(full, Frame(i, 1/(n-n)));
            }
            var active = full;
            for (var i = 0; i < n-2; i++) { active = Pop(active); }
            var small = TrimStack(active);
            var list = Snapshot(Write(Write(NewBuffer<Frame>(), Frame(7, 8)), Frame(9, 10)));
            var branch = Write(Reset(ToBuffer(list)), Frame(3, 1/(n-n)));
            var latest = SetItem(TrimList(Snapshot(branch)), 0, Frame(4, 5));
            return Peek(small).index + Peek(full).index + ItemAt(list, 1).index
                + ItemAt(latest, 0).index + ItemAt(Snapshot(TrimBuffer(branch)), 0).index;
        }

        public int CopyPrefix(int count, int keep) {
            var stack = Empty<int>();
            for (var i = 0; i < count; i++) { stack = Push(stack, i); }
            for (var i = 0; i < count - keep; i++) { stack = Pop(stack); }
            return Peek(Push(TrimStack(stack), 7));
        }

        public int RecordPrefix() {
            return CopyPrefix(40, 2);
        }
        """;

    internal static async Task Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception("Collection storage: " + message);
            ++checks;
        }
        static SourceText Read(string name) => new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name)), name);
        static GiveModule Pin(string name, SourceText input)
        {
            var bytes = GiveModule.Create(name, [input]).Write();
            return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        var stack = Read("Stack.gv");
        var sequences = Read("Sequences.gv");
        var app = new SourceText(Client, "Archive.gv");
        var direct = new GivePackage([app, stack, sequences]).Model;
        var sealedModel = new GivePackage([app],
            modules: [Pin("Give.Stacks", stack), Pin("Give.Sequences", sequences)]).Model;
        Check(direct.Write().SequenceEqual(sealedModel.Write()), "source and pinned plans");
        var large = new string('x', 1 << 19);
        foreach (bool specialize in new[] { false, true })
        {
            var model = EntryPackage.Read((specialize ? GiveSpecialization.Apply(direct) : direct).Write());
            var frames = CompiledColumns.Compile(new EntryPackage(model.Definitions, ["Archive.Frames"]));
            var compact = CompiledColumns.Compile(new EntryPackage(model.Definitions, ["Archive.CopyPrefix"]));
            foreach (var (name, added) in new[] { ("Messages", 1), ("Labels", 0), ("Revise", 2), ("Frames", 0) })
            {
                string root = "Archive." + name;
                var link = model.Link([root], [])[root];
                var sync = new EntryRunner(link, (_, _) => throw new Exception("Host"));
                var asyncRunner = new AsyncEntryRunner(link, (_, _, _) => throw new Exception("Host"));
                for (int mode = 0; mode < 4; mode++)
                {
                    async Task<object> Run(params object[] args) => mode switch
                    {
                        0 => sync.RunChecked(args),
                        1 => sync.Run(args),
                        2 => await asyncRunner.RunCheckedAsync(args),
                        _ => await asyncRunner.RunAsync(args)
                    };
                    if (name == "Frames")
                    {
                        foreach (int count in new[] { 2, 3, 31, 32, 33, 65, 129 })
                            Check(await Run(count) is int value && value == count + 16, $"frame {count}/{mode}");
                        if (mode == 0)
                            Check(frames.Run([4096]) == 4112, "compiled frame chain");
                        continue;
                    }
                    Check(await Run("ab", 0) is int original && original == 4 + added, name + " before");
                    Check(await Run("ab", 1) is int after && after == 4 + added, name + " after");
                    try { _ = await Run(large, 0); throw new Exception("Missing high-water refusal in " + name); }
                    catch (InvalidDataException e) when (e.Message.Contains("Inline column too large")) { checks++; }
                    Check(await Run(large, 1) is int released && released == 2 * large.Length + added,
                        $"{name} did not discard spare positions");
                }
            }

            var prefix = new EntryRunner(model.Link(["Archive.CopyPrefix"], [])["Archive.CopyPrefix"], (_, _) => throw new Exception());
            foreach (int keep in new[] { 0, 1, 2, 31, 32, 33, 64, 65, 129, 4096 })
            {
                int visits = 4096 + (4096 - keep) + (keep == 4096 ? 0 : keep);
                var seen = 0;
                var options = new IterationOptions(visits, e => { if (e.Phase == IterationPhase.Visit) ++seen; });
                Check(prefix.Run([4096, keep], default, options) is 7 && seen == visits, "copied wrong prefix");
                seen = 0;
                Check(compact.Run([4096, keep], default, options) == 7 && seen == visits, "wrong compiled prefix");
                try
                {
                    _ = compact.Run([4096, keep], default, new(visits - 1));
                    throw new Exception("Missing compiled visit quota");
                }
                catch (IterationLimitException) { ++checks; }
                try
                {
                    _ = prefix.RunChecked([4096, keep], default, new(visits - 1));
                    throw new Exception("Missing compact visit quota");
                }
                catch (IterationLimitException) { ++checks; }
            }
        }
        var trace = new CheckedEntryTrace(4096);
        var meter = new CheckedWorkMeter(new(65536, 80, 1 << 20));
        var runner = new EntryRunner(direct.Link(["Archive.RecordPrefix"], [])["Archive.RecordPrefix"], (_, _) => throw new Exception());
        Check(runner.RunRecorded(default, meter, trace) is 7 && !trace.Truncated, "prefix trace");
        var writes = trace.Events.Where(x => x.Operation is "ColumnAppend.int" or "ColumnSet.int").ToArray();
        Check(writes.Length == 43 && writes[39].Value == "204 bytes" &&
            writes.TakeLast(3).Select(e => e.Value).SequenceEqual(["48 bytes", "52 bytes", "56 bytes"]),
            "rebuild only live positions");
        Console.WriteLine($"PASS {checks} stack, list and buffer retention checks");
    }
}
