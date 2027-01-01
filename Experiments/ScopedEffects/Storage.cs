// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using FrozenContracts;
using FrozenEffects;
using static FrozenContracts.Analysis;
using static FrozenEffects.Mark;

internal static class Storage
{
    // Fixed capacity for the three-square fixture. A reader of the live
    // buffer observes writes. A separately frozen copy observes none.
    private sealed class Buffer
    {
        private readonly FrozenList.Writable storage = new(0, 0, 0);
        private int count;
        public ReadList Reader => storage.Read;
        public void AppendSquare()
        {
            int n = count + 1;
            storage.Set(count, n * n);
            count = n;
        }
        public void Rewrite(int value) => storage.Set(0, value);
        public FrozenList Freeze() => storage.Freeze();
        public FrozenList Copy() => new FrozenList.Writable(Reader.At(0), Reader.At(1), Reader.At(2)).Freeze();
    }

    internal static void Test(Action<bool, string> check, Action<Action> invalid)
    {
        Routine Helper(string name, int ports, params Fact[] body) =>
            new(name, Visibility.Private, new([.. Enumerable.Repeat(Infer, ports)]), [.. body]);

        // Add's receiver is Store's second argument. The private helper
        // mentions the same slot twice. No inference depends on method names.
        Routine[] methods = [
            Helper("Store", 2, new Use(1, UseKind.Write)),
            Helper("Append", 1, new Call("Store", [0, 0])),
            new("Add", Visibility.Public, new([Mut]), [new Call("Append", [0])]),
            Helper("Fill", 2, new Call("Add", [1]), new Call("Add", [1]), new Call("Add", [1])),
            new("Squares", Visibility.Public, new([Read]), [new Call("Fill", [0, Local])]),
            new("Into", Visibility.Public, new([Read, Mut]), [new Call("Fill", [0, 1])]),
            Helper("Alias", 1, new Call("Into", [0, 0]))
        ];
        var signatures = Signature.Analyze([], methods);
        check(signatures["Store"].Mutates == 2 && signatures["Append"].Mutates == 1 &&
            signatures["Add"].Mutates == 1, "Receiver remapping");
        check(signatures["Squares"].LocalMutation && signatures["Squares"].CanStage(Access.Frozen),
            "Confined mutation");
        check(signatures["Into"].Mutates == 2 && signatures["Alias"].Mutates == 1 &&
            !signatures["Into"].CanStage(Access.Frozen, Access.Frozen), "Caller mutation");
        invalid(() => Signature.Analyze([], [.. methods, new("Missing", Visibility.Public,
            new([Read, Read]), [new Call("Fill", [0, 1])])]));
        invalid(() => Signature.Analyze([], [.. methods, new("WrongPort", Visibility.Public,
            new([Mut, Read]), [new Call("Fill", [0, 1])])]));
        invalid(() => Signature.Analyze([], [.. methods, new("Frozen", Visibility.Public,
            new([Frozen]), [new Call("Add", [0])])]));

        // Interpret the exact same finite write and call facts. Return the
        // frame's local allocation to this test for the final freeze only.
        var bodies = methods.ToDictionary(m => m.Name);
        Buffer Execute(string name, params Buffer[] actuals)
        {
            var local = new Buffer();
            Buffer Resolve(int port) => port == Local ? local : actuals[port];
            foreach (var step in bodies[name].Body)
                switch (step)
                {
                    case Call call: Execute(call.Target, [.. call.Arguments.Select(Resolve)]); break;
                    case Use(var slot, UseKind.Write): Resolve(slot).AppendSquare(); break;
                    default: throw new InvalidDataException("Unsupported fixture body.");
                }
            return local;
        }
        static bool Squares(ReadList reader) => reader.At(0) == 1 && reader.At(1) == 4 && reader.At(2) == 9;
        var caller = new Buffer();
        var before = caller.Reader;
        var confined = Execute("Squares", caller);
        var result = confined.Freeze();
        check(Squares(result.Read) && before.At(0) == 0, "Confined builder modified caller");
        try { confined.Rewrite(7); throw new Exception("Writer survived freeze"); }
        catch (ObjectDisposedException) { check(Squares(result.Read), "Frozen storage modified"); }

        FrozenList SquaresInto(Buffer receiver, Buffer target)
        {
            Execute("Into", receiver, target);
            return target.Copy();
        }
        var destination = new Buffer();
        var retainedReader = destination.Reader;
        var retainedWriter = destination;
        var copy = SquaresInto(caller, destination);
        check(before.At(0) == 0 && Squares(retainedReader) && Squares(copy.Read),
            "Frozen result did not imply caller isolation");
        retainedWriter.Rewrite(42);
        check(retainedReader.At(0) == 42 && Squares(copy.Read), "Defensive copy leaked storage");
        Execute("Alias", caller);
        check(Squares(before), "Aliased receiver did not observe writes");

        // Neither kind of live retention can silently discharge local work.
        // The preceding study conservatively requires a frozen or writable
        // contract for any escape. It has no escaping read-only borrow.
        var retain = Helper("Retain", 1, new Use(0, UseKind.Escape));
        invalid(() => Signature.Analyze([], retain, Helper("Leak", 1, new Call("Retain", [Local]))));
        invalid(() => Signature.Analyze([], new Routine("LeakRead", Visibility.Public,
            new([Read]), [new Use(0, UseKind.Escape)])));
        var writer = Signature.Analyze([], new Routine("RetainWriter", Visibility.Public,
            new([Mut | Escape]), [new Use(0, UseKind.Escape)]))["RetainWriter"];
        check(writer.Escapes == 1 && writer.Mutates == 1 && writer.Ports is [Access.Writable],
            "A retained writer needs explicit mutation and retention bounds");
        var retained = Signature.Analyze([], new Routine("Remember", Visibility.Public,
            new([Frozen | Escape]), [new Use(0, UseKind.Escape)]))["Remember"];
        check(retained.Mutates == 0 && retained.Escapes == 1 && !retained.CanStage(Access.Frozen),
            "Retention and mutation must remain distinct");
    }
}
