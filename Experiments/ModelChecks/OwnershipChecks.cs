// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

internal static class OwnershipChecks
{
    private const string Entry = "Mail.Open";
    private const string Envelope = "record.Envelope.size.int.body.(Payload.chunk.bytes)";
    private const string Payload = "record.Payload.chunk.bytes";
    private static readonly string Pin = new('a', 64);
    private static readonly string Other = new('b', 64);

    private static Activity Arg(string type) => new(1, Form.Argument, "Parameter", type, [], [], [], Literal: 0);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("Ownership: " + label);
    }
    private static T Reject<T>(Action action, string label) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new Exception("Accepted " + label);
    }

    private static Plan Slice(int result) => Plan.Create([
        Arg("bytes"),
        new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
        new(3, Form.Constant, "Const", "int", [], [], [], Literal: 2),
        Op(4, "Slice", "view", 1, 2, 3), Op(5, "Retain", "bytes", 4)
    ], result);

    private static void Published()
    {
        var retain = Slice(5);
        var publish = new ScalarPlan(Plan.Create([.. retain.Steps.Select(s => s.Activity),
            Op(6, "PublishRecord", Envelope, 3, 5)], 6));
        var take = new ScalarPlan(Plan.Create([Arg(Payload), Op(2, "Field.0", "bytes", 1)], 2));

        EntryPackage Package(string projected, string receiver)
        {
            var library = ScalarComposition.Create([
                new("Wrap", publish, OutputModule: Pin), new("Take", take, InputModule: receiver)
            ], [new("Transfer.Wrap", ["Wrap"]), new("Transfer.Take", ["Take"])]);
            var body = Plan.Create([
                Arg("bytes"), Op(2, "scalar.Transfer.Wrap", Envelope + "@" + Pin, 1),
                Op(3, "Field.1", projected, 2), Op(4, "scalar.Transfer.Take", "bytes", 3)
            ], 4);
            return new([new(Entry, body)], [Entry], library: library);
        }

        string child = Payload + "@" + Pin;
        var package = Package(child, Pin);
        byte[] bytes = package.Write();
        foreach (var candidate in new[] { package, EntryPackage.Read(bytes) })
        {
            Check(candidate.Library!.InputPort("Transfer.Take") == child &&
                candidate.Write().SequenceEqual(bytes), "lost module identity");
            var runner = new EntryRunner(candidate.Link([Entry], [])[Entry], (_, _) => throw new Exception());
            foreach (bool guided in new[] { false, true })
            {
                byte[] Run(byte[] input) => (byte[])(guided ? runner.Run([input]) : runner.RunChecked([input]));
                var error = Reject<CompositionException>(() => Run([11]), "short slice");
                Check(error is { Entry: "Transfer.Wrap", Part: "Wrap", Ordinal: 0,
                    InnerException: ArgumentOutOfRangeException }, "failure moved across the handoff");
                byte[] original = [11, 22, 33];
                var output = Run(original);
                original[0] = 0;
                Check(output is [11, 22], "published a borrowed slice");
                output[1] = 0;
                Check(original[1] == 22 && Run([11, 22, 44]) is [11, 22], "shared result storage");
            }
        }
        Reject<InvalidDataException>(() => Package(child, Other), "different receiver pin");
        Reject<InvalidDataException>(() => Package(Payload + "@" + Other, Other), "relabeled nested port");
        Reject<InvalidDataException>(() => Package(Payload + "@unit.Mail", Pin), "local lookalike");
        var forged = Encoding.UTF8.GetString(bytes).Replace(child, Payload + "@" + Other);
        Reject<InvalidDataException>(() => EntryPackage.Read(Encoding.UTF8.GetBytes(forged)), "changed wire owner");
        Reject<InvalidDataException>(() => new ScalarPlan(Slice(4)), "borrowed result");
        Reject<InvalidDataException>(() => new EntryPackage([.. package.Definitions, new("Mail.Bad", Slice(4))],
            [Entry], library: package.Library), "unreferenced borrowed result");
        Reject<InvalidDataException>(() => RecordLayout.Parse("record.Payload.chunk.view"), "borrowed field");
    }

    private static void Frozen()
    {
        byte[] source = [99, 11, 22, 77];
        var blob = new FrozenBlob(source.Length, Convert.ToHexStringLower(SHA256.HashData(source)));
        FrozenTable Table(int offset)
        {
            using var stream = new MemoryStream();
            var index = FrozenTable.Create(stream, [new(blob, FrozenReference.RawBytesTypeId, offset, 2)],
                _ => new MemoryStream(source, false), new());
            stream.Position = 0;
            return FrozenTable.Load(stream, index.Pin, new());
        }
        var table = Table(1);
        var shifted = Table(2);
        var reader = FrozenReader.Create(new(Slice(5)), table.Index);
        var runner = new FrozenRunner(reader, table, reader.Pin);
        Reject<InvalidDataException>(() => new FrozenRunner(reader, shifted, reader.Pin), "changed frozen window");
        Reject<InvalidDataException>(() => new FrozenRunner(reader, table, table.Index.Pin), "table pin as reader pin");
        Reject<InvalidDataException>(() => Table(3), "out-of-range frozen window");
        source[1] = 0;
        var owned = (byte[])runner.RunChecked();
        Check(owned is [11, 22], "frozen source alias");
        owned[0] = 0;
        Check((byte[])runner.Run() is [11, 22], "escaped table storage");
        var alias = new ScalarPlan(Plan.Create([Arg("bytes"), Op(2, "Copy", "bytes", 1)], 2));
        Reject<InvalidDataException>(() => FrozenReader.Create(alias, table.Index), "copied frozen alias");
    }

    private static void Origins()
    {
        foreach (string owner in new[] { "", "@unit.Mail.Outgoing", "@" + Pin })
        {
            var ports = RecordLayout.Ports(Envelope + owner).ToArray();
            Check(ports.Length == 2 && ports[1].Port == Payload + owner &&
                RecordLayout.NestedField(ports[1].Port, owner) == "(Payload.chunk.bytes)", "lost child owner");
        }
        foreach (string bad in new[] { "@", "@unit.", "@unit.Mail..Out", "@unit.7", "@unit.Mail@unit.Mail",
            "@unit." + new string('a', 201), "@" + Pin[..63], "@" + Pin.ToUpperInvariant(), "@" + Pin + "a",
            "@" + Pin[..63] + "g", "@unreviewed" })
        {
            Reject<InvalidDataException>(() => RecordLayout.Ports(Envelope + bad).First(), "record owner " + bad);
            Reject<InvalidDataException>(() => RecordLayout.NestedField(Payload + bad, bad), "nested owner " + bad);
        }
        Reject<InvalidDataException>(() => RecordLayout.Ports(null!).First(), "missing record port");
        Reject<InvalidDataException>(() => RecordLayout.NestedField(Payload + "@" + Pin, "@" + Other),
            "foreign module field");
        Reject<InvalidDataException>(() => RecordLayout.NestedField(Payload + "@unit.Mail", null!),
            "missing parent origin");
    }

    public static void Run()
    {
        Published();
        Frozen();
        Origins();
        Console.WriteLine("PASS linked record owners, byte publication, borrowed views and frozen windows");
    }
}
