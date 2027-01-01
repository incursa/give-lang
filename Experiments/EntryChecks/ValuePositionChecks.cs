// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using Monad.Computation;
using Monad.MapExecution;

// Build only public computation objects. Vary producer and use independently.
// Every shape keeps a required host binding on an unreachable path, and every
// call crosses the normalized package boundary before either interpreter runs.
internal static class ValuePositionChecks
{
    private enum Producer { Argument, Computed, Copy, Call, Field, Member, Selected, Read }
    private enum Use { Return, Argument, Record, Receiver, TrueArm, FalseArm, Require, Ordered, Shared, Ignored }

    private static Activity Arg(int id, string type) =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Const(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
    private static Activity Op(int id, string name, string type, params int[] args) =>
        new(id, Form.Apply, name, type, [.. args], [], []);
    private static Activity Pick(int id, string type, int test, int yes, int no) =>
        new(id, Form.Select, "Select", type, [test, yes, no], [], []);

    private static (string Box, NamedPlan Id, NamedPlan Get) Definitions(string type)
    {
        string box = $"record.Box.item.{type}.spare.int@unit.Example";
        return (box, new("Example.Id", Plan.Create([Arg(1, type)], 1)),
            new("Example.Get", Plan.Create([Arg(1, box), Op(2, "Field.0", type, 1)], 2)));
    }

    private static NamedPlan Route(string type, string box, Producer producer, Use use)
    {
        var slots = new List<Activity>
        {
            Arg(1, type), Arg(2, "int"), Const(3, 65),
            Op(4, "host.Unused", "int") with { Effect = Effect.Read },
            Op(5, "host.Fetch", type) with { Effect = Effect.Read },
            Op(6, "Record", box, 1, 4),
            Op(7, "CodePoint", "text", 3)
        };
        int Add(Activity a) { slots.Add(a); return a.Id; }
        int computed = type switch
        {
            "int" => 3, "text" => 7,
            "bool" => Add(Op(8, "Truth", type, 3)),
            "long" => Add(Op(8, "Widen", type, 3)),
            "bytes" => Add(Op(8, "Byte", type, 3)),
            "lines" => Add(Op(8, "SplitLines", type, 7)),
            _ => throw new ArgumentException(type)
        };
        int id = slots.Count + 1;
        int value = producer switch
        {
            Producer.Argument => 1,
            Producer.Computed => computed,
            Producer.Copy => Add(Op(id, "Copy", type, 1)),
            Producer.Call => Add(Op(id, "call.Example.Id", type, 1)),
            Producer.Field => Add(Op(id, "Field.0", type, 6)),
            Producer.Member => Add(Op(id, "call.Example.Get", type, 6)),
            Producer.Selected => Add(Pick(id, type, 2, 1, computed)),
            Producer.Read => 5,
            _ => throw new ArgumentException()
        };

        int next = slots.Count + 1;
        int result;
        switch (use)
        {
            case Use.Return: result = value; break;
            case Use.Argument: result = Add(Op(next, "call.Example.Id", type, value)); break;
            case Use.Record:
            case Use.Receiver:
                int owner = Add(Op(next, "Record", box, value, 4));
                result = Add(Op(next+1, use == Use.Record ? "Field.0" : "call.Example.Get", type, owner));
                break;
            case Use.TrueArm: result = Add(Pick(next, type, 2, value, 1)); break;
            case Use.FalseArm: result = Add(Pick(next, type, 2, 1, value)); break;
            case Use.Require: result = Add(Op(next, "Require", type, 2, value)); break;
            case Use.Ordered:
                result = Add(Op(next, "host.Put", type, value) with { Effect = Effect.Ordered, Resource = "sink" });
                break;
            case Use.Shared:
                // Two demanded inputs share one slot even if that slot reads a provider.
                result = Add(Op(next, "host.Compare", type, value, value));
                break;
            case Use.Ignored: result = 1; break;
            default: throw new ArgumentException();
        }
        return new($"Api.{producer}{use}", Plan.Create([.. slots], result));
    }

    internal static void Test()
    {
        int pairs = 0;
        foreach (var (type, input, computed) in new (string, object, object)[]
        {
            ("int", int.MinValue, 65), ("long", long.MaxValue, 65L), ("bool", false, true),
            ("text", "A\0🚲e\u0301", "A"), ("bytes", new byte[] { 0, 255 }, new byte[] { 65 }),
            ("lines", new[] { "é", "", "🚲" }, new[] { "A" })
        })
        {
            var (box, id, get) = Definitions(type);
            var cases = (from producer in Enum.GetValues<Producer>()
                         from use in Enum.GetValues<Use>()
                         select (producer, use, route: Route(type, box, producer, use))).ToArray();
            var model = new EntryPackage([id, get, .. cases.Select(c => c.route)], [.. cases.Select(c => c.route.Name)]);
            var wire = model.Write();
            var app = EntryPackage.Read(wire);
            if (!wire.SequenceEqual(app.Write())) throw new Exception($"Noncanonical {type} package.");
            var all = app.Link(app.Exports, [
                new(new("host.Unused", [], "int", Effect.Read)), new(new("host.Fetch", [], type, Effect.Read)),
                new(new("host.Put", [type], type, Effect.Ordered, "sink"), "output"),
                new(new("host.Compare", [type, type], type, Effect.Pure))
            ]);
            foreach (var (producer, use, route) in cases)
            foreach (int flag in new[] { 0, -1 })
            {
                bool requested = use switch
                {
                    Use.Ignored => false, Use.TrueArm or Use.Require => flag != 0, Use.FalseArm => flag == 0, _ => true
                };
                bool contract = use == Use.Require && flag == 0;
                object want = requested && (producer is Producer.Computed or Producer.Read ||
                    producer == Producer.Selected && flag == 0) ? computed : input;
                int reads = 0, writes = 0;
                string context = $"{type} {route.Name} flag {flag}";
                void Verify(object value)
                {
                    if (!StructuralComparisons.StructuralEqualityComparer.Equals(value, want))
                        throw new Exception("Different value in " + context);
                }
                object Host(HostBinding binding, object[] args)
                {
                    switch (binding.Contract.Name)
                    {
                        case "host.Fetch": reads++; return computed;
                        case "host.Put": writes++; Verify(args[0]); return args[0];
                        case "host.Compare":
                            Verify(args[0]); Verify(args[1]);
                            if (args[0] is Array && ReferenceEquals(args[0], args[1]))
                                throw new Exception("Aliased mutable snapshots in " + context);
                            return args[0];
                        default: throw new Exception("Spare demanded in " + context);
                    }
                }
                var linked = all[route.Name];
                if (!linked.Entry.Requirements.Any(r => r.Name == "host.Unused"))
                    throw new Exception("Dropped a dormant binding in " + context);
                if (linked.Entry.Slots.Contains(4) || linked.Entry.Output != type)
                    throw new Exception("Unexpected static demand or output in " + context);
                var runner = new EntryRunner(linked, Host);
                foreach (bool guided in new[] { false, true })
                {
                    reads = writes = 0;
                    try
                    {
                        var value = guided ? runner.Run([input, flag]) : runner.RunChecked([input, flag]);
                        if (contract) throw new Exception("Missing contract fault in " + context);
                        Verify(value);
                        if (value is Array && (ReferenceEquals(value, input) || ReferenceEquals(value, computed)))
                            throw new Exception("Escaping array in " + context);
                    }
                    catch (ContractException) when (contract) { }
                    if (reads != (requested && producer == Producer.Read ? 1 : 0) ||
                        writes != (use == Use.Ordered ? 1 : 0))
                        throw new Exception("Wrong provider demand in " + context);
                }
                pairs++;
            }
        }
        Console.WriteLine($"PASS {pairs} checked/guided value positions across all six owned entry types");
    }
}
