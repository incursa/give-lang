// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;

internal static partial class TypedChecks
{
    private static void GenericBrowserCases(Action<string, EntryPackage, object[][]> check)
    {
        static SourceText Read(string file) =>
            new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)), file);
        static GiveModule Pin(string unit, SourceText source)
        {
            var wire = GiveModule.Create(unit, [source]).Write();
            return GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        }

        var stack = Read("Stack.gv");
        var sequences = Read("Sequences.gv");
        var savedStack = Pin("Give.Stacks", stack);
        var savedSequences = Pin("Give.Sequences", sequences);
        void Run(string name, string source, params int[] examples)
        {
            var client = new SourceText("""
                namespace Sample;
                import Give.Stacks;
                import Give.Sequences;
                private record Location { int start; int end; }
                private record Token { Location span; int kind; }
                """ + "\n" + source, "Client.gv");
            var edited = new GivePackage([stack, sequences, client], entries: [BrowserEntry]).Model;
            var pinned = new GivePackage([client], entries: [BrowserEntry],
                modules: [savedStack, savedSequences]).Model;
            if (!edited.Write().SequenceEqual(pinned.Write()) ||
                !BrowserWasm.EmitStandalone(edited, BrowserEntry).SequenceEqual(
                    BrowserWasm.EmitStandalone(pinned, BrowserEntry)))
                throw new Exception($"Source and pinned modules differ for {name}.");
            check(name, pinned, examples.Select(n => new object[] { n }).ToArray());
        }

        Run("stack-token", """
            public int main(int n) {
                var frames = Empty<Token>();
                for (var i = 0; i < n; i++) {
                    frames = Push(frames, Token(Location(i, i + 2), i + 7));
                }
                var earlier = Pop(frames);
                var edited = Push(earlier, Token(Location(99, 101), 3));
                var trimmed = TrimStack(earlier);
                return Peek(frames).kind + Peek(edited).span.end
                    + Peek(trimmed).span.start + Depth(earlier);
            }
            """, -1, 0, 1, 2, 31, 32, 33, 65, 1025, 4096);
        Run("snapshot-token", """
            public int main(int n) {
                var page = NewBuffer<Token>();
                for (var i = 0; i < n; i++) {
                    page = Write(page, Token(Location(i, i + 1), i + 9));
                }
                var old = Snapshot(page);
                var next = Write(Reset(page), Token(Location(2, 5), 11));
                var small = TrimList(Snapshot(next));
                var more = AddLast(small, Token(Location(13, 16), 17));
                var left = SetItem(old, 0, ItemAt(more, 1));
                var right = SetItem(old, n - 1, ItemAt(small, 0));
                return ItemAt(old, n - 1).kind + ItemAt(left, 0).span.end
                    + ItemAt(right, n - 1).span.start + Written(next) + ListCount(old);
            }
            """, -1, 0, 1, 2, 31, 32, 33, 64, 65, 257, 2048, 4097);
        Run("list-projection", """
            public int main(int n) {
                var old = AddLast(NewList<Token>(), Token(Location(5, 1 / (n - n)), 13));
                var other = Token(Location(17, 19), 1 / (n - n));
                var copy = Snapshot(Write(ToBuffer(old), other));
                if (n == 0) { return ListCount(copy); }
                if (n == 1) { return ItemAt(old, 0).span.end; }
                if (n == 2) { return ItemAt(copy, 0).kind; }
                if (n == 3) { return ItemOr(copy, -1, other).span.start; }
                if (n == 4) { return ItemOr(copy, 0, other).span.start; }
                if (n == 5) { return ItemAt(copy, 1).kind; }
                return ItemAt(copy, n).span.end;
            }
            """, 0, 1, 2, 3, 4, 5, 6, -1);
        Run("buffer-prefix", """
            public int main(int n) {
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
            """, 0, 1, 2, 3, 4, 5, 6, 7);
        Run("generic-fields", """
            private record Pair<T,U> { T first; U second; }
            private T First<T,U>(Pair<T,U> p) { return p.first; }
            private U Second<T,U>(Pair<T,U> p) { return p.second; }
            public int main(int n) {
                var left = Pair<Location,long>(Location(11, 12), (long)n);
                var right = Pair<string,Location>("value", Location(n, 9 / n));
                var tokens = Push(Empty<Token>(), Token(First(left), (int)Second(left)));
                return Peek(tokens).span.end + Peek(tokens).kind + Length(First(right))
                    + Second(right).start;
            }
            """, int.MinValue, -1, 0, 1, 31, int.MaxValue);
    }
}
