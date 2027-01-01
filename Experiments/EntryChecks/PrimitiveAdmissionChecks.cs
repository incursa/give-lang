// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

internal static class PrimitiveAdmissionChecks
{
    // A host may use a struct deserializer that never called the constructor.
    private static T Raw<T>(int value) where T : struct =>
        MemoryMarshal.Read<T>(BitConverter.GetBytes(value));

    private static void Reject(Action read)
    {
        try { read(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid primitive crossed a host or storage boundary.");
    }

    internal static void Test()
    {
        Check("bit", new Bit(0), new Bit(1), [Raw<Bit>(-1), Raw<Bit>(2), Raw<Bit>(256)]);
        Check("char", new Rune(0), new Rune(0x10ffff),
            [Raw<Rune>(-1), Raw<Rune>(0xd800), Raw<Rune>(0xdfff), Raw<Rune>(0x110000)]);
        Console.WriteLine("PASS constrained CLR primitives, input and result snapshots, records and columns");
    }

    private static void Check(string port, object low, object high, object[] invalid)
    {
        const string entry = "Check.Read";
        var identity = Plan.Create([new(1, Form.Argument, "Parameter", port, [], [], [], Literal: 0)], 1);
        var scalar = new ScalarPlan(identity);
        var package = EntryPackage.Read(new EntryPackage([new(entry, identity)], [entry]).Write());
        var runner = new EntryRunner(package.Link([entry], [])[entry], (_, _) => throw new Exception());
        var transform = new TransformPlan(package, "record.Item.value." + port);
        static PublishedRecord Wrap(object item) => new("Item", new Dictionary<string, object> { ["value"] = item });

        var host = Plan.Create([new(1, Form.Apply, "host.Value", port, [], [], []) { Effect = Effect.Read }], 1);
        var registry = new EntryRegistry([new(entry, host)]);
        var signature = registry.Analyze(entry).Requirements.Single();
        var link = registry.Link([entry], [new HostBinding(signature, signature.Resource)])[entry];
        object reply = high;
        var read = new EntryRunner(link, (_, _) => reply);
        var column = OwnedColumn.Append(port, OwnedColumn.Empty(port), low);
        foreach (object value in invalid)
        {
            reply = value;
            Reject(() => ScalarRunner.Run(scalar, value));
            Reject(() => ScalarRunner.RunChecked(scalar, value));
            Reject(() => runner.Run([value]));
            Reject(() => runner.RunChecked([value]));
            Reject(() => read.Run([]));
            Reject(() => read.RunChecked([]));
            Reject(() => TransformArguments.Bind(transform, Wrap(value)));
            Reject(() => OwnedColumn.Append(port, column, value));
            Reject(() => OwnedColumn.Set(port, column, 0, value));
            Reject(() => Integral.Format(value));
            Reject(() => Integral.Number(value));
        }

        foreach (object value in new[] { low, high })
        {
            reply = value;
            var args = TransformArguments.Bind(transform, Wrap(value));
            if (!read.Run([]).Equals(value) || !read.RunChecked([]).Equals(value) ||
                !runner.Run(args).Equals(value) || !runner.RunChecked(args).Equals(value) ||
                !ScalarRunner.RunChecked(scalar, value).Equals(value) || !ScalarRunner.Run(scalar, value).Equals(value) ||
                !OwnedColumn.Get(port, OwnedColumn.Set(port, column, 0, value), 0).Equals(value) ||
                !OwnedColumn.Get(port, column, 0).Equals(low))
                throw new Exception($"Changed valid {port} argument or original column.");
        }
    }
}
