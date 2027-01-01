// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;

internal static class LineChecks
{
    private static Activity Item(ByteConstant data) =>
        new(1, Form.Constant, "Lines", "lines", [], [], []) { Bytes = data };
    private static Activity Number(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + reason);
    }

    public static void Run()
    {
        string[] expected = ["", "a\r\nb", "\0", "é", "e\u0301", "\uFEFF🦋"];
        var original = expected.ToArray();
        var payload = LineConstants.Encode(original);
        var item = Item(payload);
        original[2] = "overwritten";
        void Change(object? value)
        {
            var lines = (string[])value!;
            Check(lines.SequenceEqual(expected), "line literal changed after another use");
            lines[2] = "changed";
        }
        Change(LineConstants.Decode(payload));
        Change(Integral.Constant(item));
        Check(LineConstants.Encode([]).Length == 0 &&
            LineConstants.Encode([""]).ToArray() is [0,0,0,0], "empty list and empty string");
        Check(LineConstants.Encode(["é"]).ToArray() is [2,0,0,0,195,169], "UTF-8 byte lengths");
        var scalar = new ScalarPlan(Plan.Create([item],1));
        string json = scalar.Write();
        var copy = ScalarPlan.Read(Encoding.UTF8.GetBytes(json));
        Check(scalar.Version == "give.scalar.v16" && json.Contains("monad.computation.v5") &&
              copy.Write() == json && copy.HasLineConstants && !copy.HasByteConstants &&
              copy.ConstantBytes == 4 * expected.Length + expected.Sum(s => Encoding.UTF8.GetByteCount(s)),
              "line constant round trip or size");
        foreach (var bad in new[] {
            json.Replace("give.scalar.v16","give.scalar.v15"),
            json.Replace("monad.computation.v5","monad.computation.v4"),
            json.Replace("\"name\":\"Lines\"","\"name\":\"Bytes\""),
            json.Replace("\"type\":\"lines\"","\"type\":\"bytes\"")
        })
        {
            Check(bad != json, "stale encoding test");
            Reject(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(bad)), "mistyped lines or schema downgrade");
        }

        // Ordinary composition, host calls, and wrappers must all detach.
        var optional = new ScalarPlan(Plan.Create([item, Number(2,1),
            new(3,Form.Apply,"PublishOption","option.lines",[2,1],[],[])],3));
        var result = new ScalarPlan(Plan.Create([item, Number(2,0),
            new(3,Form.Apply,"PublishResult","result.lines",[2,1],[],[])],3));
        var library = ScalarComposition.Create([new("Table",scalar)],[new("Read",["Table"])]);
        Check(library.Version == "give.composition.v10", "composition version");
        var linked = Plan.Create([new(1,Form.Apply,"scalar.Read","lines",[],[],[])],1);
        var throughHost = Plan.Create([item,
            new(2,Form.Apply,"host.Probe.Read","int",[1],[],[],Effect.Read),
            new(3,Form.Apply,"Copy","lines",[1],[],[2])],3);
        var package = new EntryPackage([new("Probe.Local",throughHost),new("Probe.Linked",linked)],
            ["Probe.Linked","Probe.Local"], library:library);
        var restored = EntryPackage.Read(package.Write());
        Check(restored.Version == "give.entries.v14" && restored.ConstantBytes == payload.Length * 2,
            "library and local storage");
        var host = new HostBinding(new("host.Probe.Read",["lines"],"int",Effect.Read));
        var routes = restored.Link(restored.Exports,[host]);
        var direct = new EntryRunner(routes["Probe.Local"],(_,args)=>{ Change(args[0]); return 1; });
        var composed = new EntryRunner(routes["Probe.Linked"],(_,_)=>throw new Exception("unexpected host"));
        Parallel.For(0,256,i=>{
            bool guided = (i & 1) == 0;
            object Run(ScalarPlan plan) => guided ? ScalarRunner.Run(plan) : ScalarRunner.RunChecked(plan);
            Change(Run(copy));
            Change(((ScalarResult<string[]>.Success)ScalarRunner.TryRun<string[]>(scalar)).Value);
            Change(((PublishedOption)Run(optional)).Value);
            Change(((PublishedResult)Run(result)).Value);
            Change(guided ? direct.Run([]) : direct.RunChecked([]));
            Change(guided ? composed.Run([]) : composed.RunChecked([]));
        });
        Check(copy.Write() == json && restored.Write().SequenceEqual(package.Write()), "stored plan changed");
        Limits(item);
        Console.WriteLine("PASS line framing, strict Unicode, dormant validation, limits and 256 isolated publications");
    }

    private static void Limits(Activity item)
    {
        // The generic host model leaves operation names to its author.
        // A previously legal numeric literal remains a v1 custom operation.
        var custom = Plan.Create([item with { Bytes=null, Literal=0 }],1);
        string document = PlanDocument.Write([new("Read.Custom",custom)]);
        Check(document.Contains("monad.computation.v1") &&
              PlanDocument.Write(PlanDocument.Read(Encoding.UTF8.GetBytes(document))) == document,
              "generic operation name reserved by checked language");
        Reject(() => new ScalarPlan(custom),"integer posing as frozen lines");
        Reject(() => LineConstants.Encode(["\uD800"]), "unpaired high surrogate");
        Reject(() => LineConstants.Encode(["\uDC00"]), "unpaired low surrogate");
        Reject(() => LineConstants.Encode([null!]), "missing item");
        Reject(() => LineConstants.Encode(Enumerable.Repeat("",65_537)), "too many items");
        Check(LineConstants.Decode(LineConstants.Encode(Enumerable.Repeat("",65_536))).Length == 65_536,
            "maximum valid count");
        foreach (var bytes in new byte[][] {
            [0], [0,0,0], [1,0,0,0], [255,255,255,255], [2,0,0,0,192,128],
            [3,0,0,0,237,160,128], [4,0,0,0,244,144,128,128], new byte[4*65_537]
        })
            Reject(() => Plan.Create([Item(new(bytes)), Number(2,1)],2), "malformed dormant lines");
        foreach (var bad in new[] {
            item with { Name="Bytes" }, item with { Type="bytes" }, item with { Form=Form.Apply },
            item with { Bytes=null }, item with { Literal=0 }, item with { Text="" }
        })
            Reject(() => Plan.Create([bad,Number(2,1)],2),"invalid dormant lines shape");
        int max = TextConstants.MaxBodyBytes;
        var full = Plan.Create([Item(LineConstants.Encode([new string('a', max-4)]))],1);
        Reject(() => LineConstants.Encode([new string('a', max-3)]), "large item");
        var extra = new Activity(2,Form.Constant,"Bytes","bytes",[],[],[]) { Bytes=new([1]) };
        Reject(() => Plan.Create([full.Steps[0].Activity,extra],1), "combined payload over body bound");
        var eight = Enumerable.Range(0,8).Select(i=>new NamedPlan("Read.F"+i,full)).ToArray();
        Check(new EntryPackage([..eight],["Read.F0"]).ConstantBytes == max*8, "exact package limit");
        var more = new NamedPlan("Read.More",Plan.Create([item],1));
        Reject(() => new EntryPackage([..eight,more],["Read.F0"]), "aggregate line storage");
        Reject(() => PlanDocument.Write([..eight,more]), "aggregate document storage");
    }
}
