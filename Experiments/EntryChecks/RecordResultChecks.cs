// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

// Exercise the public model and executor with no Give source or compiler.
internal static class RecordResultChecks
{
    private const string Entry = "Packets.Make";
    private const string Child = "record.Child.n.int.payload.bytes@unit.Packets";
    private const string Result = "record.Reply.part.(Child.n.int.payload.bytes).again.bytes.tags.lines@unit.Packets";

    private static Activity Arg(int id, string type) =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("Record result " + reason);
    }
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    internal static void Test()
    {
        var body = Plan.Create([
            Arg(1, "int"), Arg(2, "bytes"), Arg(3, "lines"),
            Op(4, "Record", Child, 1, 2), Op(5, "Record", Result, 4, 2, 3)
        ], 5);
        var root = new NamedPlan(Entry, body);
        var contract = new EntryRecordResult(Entry, ["int", "bytes", "lines"], Result);
        EntryPackage Pack(EntryRecordResult c) => new([root], [Entry], null, null, [c]);
        Throws<InvalidDataException>(() => new EntryPackage([root], [Entry]));
        Throws<InvalidDataException>(() => new EntryRegistry([root]).Link([Entry], []));
        Throws<InvalidDataException>(() => Pack(contract with { Name = "Packets.Hidden" }));
        Throws<InvalidDataException>(() => Pack(contract with { Inputs = ["long", "bytes", "lines"] }));
        Throws<InvalidDataException>(() => Pack(contract with { Output = Child }));
        Throws<InvalidDataException>(() => new EntryPackage([root with { Name = "Other.Make" }],
            ["Other.Make"], null, null, [contract with { Name = "Other.Make" }]));
        var pkg = EntryPackage.Read(Pack(contract).Write());
        Throws<InvalidDataException>(() => new TransformPlan(pkg));
        Throws<InvalidDataException>(() => EntryCatalog.Write([pkg], Stream.Null));
        Check(pkg.Version == EntryPackage.RecordSchema && pkg.Analyze(Entry).RequiredArguments is [0, 1, 2],
            "full demand");
        var link = pkg.Link([Entry], [])[Entry];
        object Unexpected(HostBinding _, object[] __) => throw new Exception("Unexpected callback");
        Throws<InvalidDataException>(() => new EntryRunner(new(link.Entry, link.Bindings), Unexpected));
        Throws<InvalidDataException>(() => new EntryRunner(link with { Entry = link.Entry with { Name = "Packets.Private" } }, Unexpected));
        Throws<InvalidDataException>(() => new EntryRunner(link with { Entry = link.Entry with { Plan = body } }, Unexpected));
        var runner = new EntryRunner(link, Unexpected);
        Parallel.For(0, 512, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var bytes = new byte[] { (byte)(i & 255) };
            string[] lines = [$"{i}", "A\n"];
            object[] args = [i, bytes, lines];
            var reply = (PublishedRecord)(i % 2 == 0 ? runner.RunChecked(args) : runner.Run(args));
            var part = (PublishedRecord)reply.Fields["part"];
            var copy = (byte[])part.Fields["payload"];
            var tags = (string[])reply.Fields["tags"];
            Check(reply.Type == "Reply" && part.Type == "Child" && (int)part.Fields["n"] == i &&
                copy.SequenceEqual(bytes) && tags.SequenceEqual(lines), "wrong owner or concurrent snapshot");
            copy[0] ^= 1;
            tags[0] = "changed";
            Check(copy[0] != bytes[0] && ((byte[])reply.Fields["again"])[0] == bytes[0] &&
                lines[0] == $"{i}", "returned fields must not alias caller or sibling storage");
        });
        Effects();
        Console.WriteLine("PASS typed record entry contracts, isolated snapshots, 512 concurrent replies, drain and cancellation");
    }

    private static void Effects()
    {
        // Field order differs from definition order. A shared read occurs
        // once. A fault still drains the other fields and independent root.
        const string result = "record.Report.one.int.two.int.again.int@unit.Packets";
        var body = Plan.Create([
            Arg(1, "int"),
            Op(2, "host.Second", "int", 1) with { Effect = Effect.Read },
            Op(3, "host.First", "int", 1) with { Effect = Effect.Read },
            Op(4, "Record", result, 3, 2, 3),
            Op(5, "host.Settle", "int", 1) with { Effect = Effect.Ordered, Resource = "log" }
        ], 4);
        var pkg = new EntryPackage([new(Entry, body)], [Entry], null, null, [new(Entry, ["int"], result)]);
        var routes = pkg.Link([Entry], [.. pkg.Analyze(Entry).Requirements.Select(r => new HostBinding(r, r.Resource))]);
        foreach (bool strict in new[] { false, true })
        {
            using var stop = new CancellationTokenSource();
            var reads = new List<string>();
            object Provider(HostBinding b, object[] values)
            {
                reads.Add(b.Contract.Name);
                if ((int)values[0] == 0)
                {
                    if (b.Contract.Name == "host.First") throw new DivideByZeroException();
                    if (b.Contract.Name == "host.Second") throw new OverflowException();
                }
                if ((int)values[0] == -1) stop.Cancel();
                return values[0];
            }
            var runner = new EntryRunner(routes[Entry], Provider);
            object Run(int value) => strict ? runner.RunChecked([value], stop.Token) : runner.Run([value], stop.Token);
            Throws<DivideByZeroException>(() => Run(0));
            Check(reads is ["host.First", "host.Second", "host.Settle"], "drain order");
            reads.Clear();
            Check(Run(7) is PublishedRecord r && (int)r.Fields["again"] == 7 &&
                reads is ["host.First", "host.Second", "host.Settle"], "successful demand order");
            reads.Clear();
            Throws<OperationCanceledException>(() => Run(-1));
            Check(reads is ["host.First"], "cancellation in a demanded field");
        }
    }
}
