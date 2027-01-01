// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;

// Source-free admission, wire and flattening checks for record transforms.
internal static class TransformRecordChecks
{
    private const string Entry = "Sample.Run";
    private const string Input = "record.Query.first.int.nested.(Part.title.text.data.bytes).tags.lines";
    private static Activity Arg(int id, string type) =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, string type, params int[] args) =>
        new(id, Form.Apply, name, type, [.. args], [], []);
    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected a rejected record transform.");
    }

    internal static void Test()
    {
        var body = Plan.Create([
            Arg(1, "int"), Arg(2, "text"), Arg(3, "bytes"), Arg(4, "lines"),
            Op(5, "ByteCount", "int", 3), Op(6, "Add", "int", 1, 5)
        ], 6);
        var package = EntryPackage.Read(new EntryPackage([new(Entry, body)], [Entry]).Write());
        var plan = new TransformPlan(package, Input);
        if (plan.Version != TransformPlan.RecordSchema || plan.Input != Input ||
            package.Analyze(Entry).Inputs.SequenceEqual(RecordLayout.Parse(Input).Leaves) == false)
            throw new Exception("Wrong record transform signature.");
        Reject(() => new TransformPlan(package));
        Reject(() => new TransformPlan(package, "record.Query.first.int.nested.(Part.title.text.data.bytes).tags.bytes"));
        Reject(() => new TransformPlan(package, null));
        var canonical = plan.Write();
        var reloaded = TransformPlan.Read(canonical);
        if (!canonical.AsSpan().SequenceEqual(reloaded.Write()) ||
            reloaded.InputLayout?.Descriptor != Input || plan.InputLayout?.Descriptor != Input)
            throw new Exception("Record transform wire was not deterministic.");
        string wire = Encoding.UTF8.GetString(canonical);
        Reject(() => TransformPlan.Read(Encoding.UTF8.GetBytes(wire.Replace("give.transform.v2", "give.transform.v1"))));
        Reject(() => TransformPlan.Read(Encoding.UTF8.GetBytes(wire.Replace("\"recordInput\":", "\"other\":\"x\",\"recordInput\":"))));
        Reject(() => TransformPlan.Read(Encoding.UTF8.GetBytes(wire.Replace("\"recordInput\":", "\"recordInput\":null,\"recordInput\":"))));
        Reject(() => TransformPlan.Read(Encoding.UTF8.GetBytes(wire.Replace("\"recordInput\":\"" + Input + "\",", ""))));
        Reject(() => TransformPlan.Read("[]"u8));

        var oneLeafPackage = new EntryPackage([new(Entry,
            Plan.Create([Arg(1, "int"), Op(2, "Copy", "int", 1)], 2))], [Entry]);
        var oneLeaf = new TransformPlan(oneLeafPackage, "record.Single.value.int");
        Reject(() => TransformPlan.Read(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(oneLeaf.Write())
            .Replace(TransformPlan.RecordSchema, TransformPlan.Schema))));

        byte[] data = [4, 5, 6];
        string[] tags = ["a", "b"];
        var nested = new PublishedRecord("Part", new Dictionary<string, object>(StringComparer.Ordinal)
        { ["title"] = "Hello", ["data"] = data });
        var record = new PublishedRecord("Query", new Dictionary<string, object>(StringComparer.Ordinal)
        { ["first"] = 9, ["nested"] = nested, ["tags"] = tags });
        var args = TransformArguments.Bind(plan, record);
        if (args.Length != 4 || (int)args[0] != 9 || (string)args[1] != "Hello" ||
            !((byte[])args[2]).SequenceEqual(data) || !((string[])args[3]).SequenceEqual(tags))
            throw new Exception("Wrong record input flattening.");
        data[0] = 99; tags[0] = "changed";
        if (((byte[])args[2])[0] != 4 || ((string[])args[3])[0] != "a")
            throw new Exception("Mutable record input escaped its snapshot.");
        var runner = new EntryRunner(package.Link([Entry], [])[Entry],
            (_, _) => throw new Exception("Unexpected host operation."));
        if ((int)runner.Run(args) != 12 || (int)runner.RunChecked(args) != 12)
            throw new Exception("Bound record input changed execution.");
        var shape = plan.InputLayout;
        for (int i = 0; i < 3; i++)
            if (!ReferenceEquals(shape, plan.InputLayout) ||
                (int)runner.Run(TransformArguments.Bind(plan, record)) != 12)
                throw new Exception("Repeated bind changed the verified layout or result.");

        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
        {
            byte[] bytes = [(byte)i, 2];
            string[] lines = [$"line {i}"];
            var item = new PublishedRecord("Query", new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["first"] = i,
                ["nested"] = new PublishedRecord("Part", new Dictionary<string, object>(StringComparer.Ordinal)
                    { ["title"] = "title", ["data"] = bytes }),
                ["tags"] = lines
            });
            object[] bound = TransformArguments.Bind(plan, item);
            bytes[0] = 255; lines[0] = "changed";
            if (!ReferenceEquals(shape, plan.InputLayout) || ((byte[])bound[2])[0] != (byte)i ||
                ((string[])bound[3])[0] != $"line {i}" || (int)runner.Run(bound) != i + 2 ||
                (int)runner.RunChecked(bound) != i + 2)
                throw new Exception("Parallel bind shared request state or lost a snapshot.");
        });

        const string aliasInput = "record.Alias.a.bytes.b.bytes.x.lines.y.lines";
        var aliasBody = Plan.Create([Arg(1, "bytes"), Arg(2, "bytes"), Arg(3, "lines"),
            Arg(4, "lines"), Op(5, "ByteCount", "int", 1)], 5);
        var aliasPlan = new TransformPlan(new EntryPackage([new(Entry, aliasBody)], [Entry]), aliasInput);
        byte[] sharedBytes = [1, 2]; string[] sharedLines = ["old"];
        var aliasRecord = new PublishedRecord("Alias", new Dictionary<string, object>(StringComparer.Ordinal)
        { ["a"] = sharedBytes, ["b"] = sharedBytes, ["x"] = sharedLines, ["y"] = sharedLines });
        object[] detached = TransformArguments.Bind(aliasPlan, aliasRecord);
        ((byte[])detached[0])[0] = 99; ((string[])detached[2])[0] = "new";
        if (sharedBytes[0] != 1 || ((byte[])detached[1])[0] != 1 || sharedLines[0] != "old" ||
            ((string[])detached[3])[0] != "old")
            throw new Exception("Aliased mutable record fields were not detached independently.");

        Reject(() => TransformArguments.Bind(plan, new PublishedRecord("Query",
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            { ["FIRST"] = 1, ["nested"] = nested, ["tags"] = tags })));
        Reject(() => TransformArguments.Bind(plan, new PublishedRecord("Query",
            new Dictionary<string, object>(StringComparer.Ordinal)
            { ["first"] = 1, ["nested"] = new PublishedRecord("Wrong", nested.Fields), ["tags"] = tags })));
        Reject(() => TransformArguments.Bind(plan, new PublishedRecord("Query",
            new Dictionary<string, object>(StringComparer.Ordinal)
            { ["first"] = 1L, ["nested"] = nested, ["tags"] = tags })));

        const string output = "record.Reply.value.int.copy.int@unit.Sample";
        var result = Plan.Create([Arg(1, "int"), Op(2, "Copy", "int", 1),
            Op(3, "Record", output, 1, 2)], 3);
        var resultPackage = new EntryPackage([new(Entry, result)], [Entry], null, null,
            [new EntryRecordResult(Entry, ["int"], output)]);
        var resultPlan = new TransformPlan(resultPackage, null);
        if (resultPlan.RecordInput != null || resultPlan.Input != "int" ||
            TransformArguments.Bind(resultPlan, 4) is not [4])
            throw new Exception("Record result transform lost scalar input.");
        Reject(() => new TransformPlan(resultPackage));
        var nullary = Plan.Create([
            new Activity(1, Form.Constant, "Const", "int", [], [], [], Literal: 7),
            new Activity(2, Form.Constant, "Const", "int", [], [], [], Literal: 8),
            Op(3, "Record", output, 1, 2)
        ], 3);
        var nullaryPackage = new EntryPackage([new(Entry, nullary)], [Entry], null, null,
            [new EntryRecordResult(Entry, [], output)]);
        var nullaryPlan = TransformPlan.Read(new TransformPlan(nullaryPackage, null).Write());
        if (nullaryPlan.Input != null || TransformArguments.Bind(nullaryPlan, null).Length != 0)
            throw new Exception("Nullary record result gained an input.");
        Reject(() => TransformArguments.Bind(nullaryPlan, 1));

        var v1 = new TransformPlan(new EntryPackage([new(Entry,
            Plan.Create([Arg(1, "int"), Op(2, "Copy", "int", 1)], 2))], [Entry]));
        if (v1.Version != TransformPlan.Schema || !v1.Write().AsSpan().SequenceEqual(TransformPlan.Read(v1.Write()).Write()))
            throw new Exception("v1 transform bytes changed.");
    }
}
