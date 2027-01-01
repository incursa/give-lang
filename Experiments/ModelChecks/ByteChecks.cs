// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;

internal static class ByteChecks
{
    private static Activity Bytes(int id, ByteConstant data) =>
        new(id, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = data };
    private static Activity Number(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
    private static Activity Text(int id, string text) =>
        new(id, Form.Constant, "Text", "text", [], [], []) { Text = text };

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

    // Mutating any public result must be invisible to every other demand,
    // including a concurrent invocation on the same prepared entry.
    private static void Change(object value)
    {
        var data = (byte[])value;
        Check(data is [0, 255, 65], "literal storage escaped");
        data[1] = 0;
    }

    public static void Run()
    {
        byte[] original = [0,255,65];
        var table = new ByteConstant(original);
        var item = Bytes(1, table);
        original[1] = 1;
        Change(table.ToArray());
        Change(Integral.Constant(item));
        Check(table[1] == 255 && table.Equals(new ByteConstant([0,255,65])), "immutable byte payload");
        var plan = Plan.Create([item], 1);
        var scalar = new ScalarPlan(plan);
        string json = scalar.Write();
        var again = ScalarPlan.Read(Encoding.UTF8.GetBytes(json));
        Check(again.Write() == json && scalar.Version == "give.scalar.v15" &&
            scalar.ConstantBytes == 3 && scalar.TextBytes == 0 && scalar.HasByteConstants, "stable bytes schema");
        Check(json.Contains("\"bytes\":\"AP9B\"") && json.Contains("monad.computation.v4"),"canonical payload");
        var empty = new ScalarPlan(Plan.Create([Bytes(1,new([]))],1));
        Check(empty.Version == scalar.Version && empty.ConstantBytes == 0 && empty.Write().Contains("\"bytes\":\"\""),
            "empty constant lost its type");
        foreach (var bad in new[] {
            json.Replace("give.scalar.v15","give.scalar.v14"),
            json.Replace("monad.computation.v4","monad.computation.v3"),
            json.Replace("\"AP9B\"","null"), json.Replace("\"AP9B\"","false"),
            json.Replace("\"AP9B\"","\"AP9B\",\"text\":\"\""),
            json.Replace("\"AP9B\"","\"AP9B\",\"bytes\":\"\""),
            json.Replace("AP9B","AP9B "), json.Replace("AP9B","AP9"), json.Replace("AP9B","AB=="),
            json.Replace("\"literal\":null","\"literal\":1"),
            json.Replace("\"type\":\"bytes\"","\"type\":\"text\"")
        })
        {
            Check(bad != json,"stale malformed example");
            Reject(()=>ScalarPlan.Read(Encoding.UTF8.GetBytes(bad)), "invalid byte payload or version");
        }
        foreach (var bad in new[] {
            item with { Type="text" }, item with { Name="Const" }, item with { Form=Form.Apply },
            item with { Literal=0 }, item with { Text="" }, item with { Bytes=null }
        })
            Reject(()=>Plan.Create([bad,Number(2,1)],2),"invalid dormant byte constant");

        var option = new ScalarPlan(Plan.Create([item, Number(2,1),
            new(3,Form.Apply,"PublishOption","option.bytes",[2,1],[],[])],3));
        var result = new ScalarPlan(Plan.Create([item, Number(2,0),
            new(3,Form.Apply,"PublishResult","result.bytes",[2,1],[],[])],3));
        var library = ScalarComposition.Create([new("Table",scalar)],[new("Read",["Table"])]);
        Check(library.Version == "give.composition.v9" && library.ConstantBytes == 3, "composition storage");
        var linked = Plan.Create([new(1,Form.Apply,"scalar.Read","bytes",[],[],[])],1);
        var throughHost = Plan.Create([item,
            new(2,Form.Apply,"host.Check.Read","int",[1],[],[],Effect.Read),
            new(3,Form.Apply,"Copy","bytes",[1],[],[2])],3);
        var package = new EntryPackage([new("Table.Linked",linked),new("Table.Check",throughHost)],
            ["Table.Linked","Table.Check"], library:library);
        var restored = EntryPackage.Read(package.Write());
        Check(restored.Version=="give.entries.v13" && restored.ConstantBytes == 6,"count library and own definition");
        var host = new HostBinding(new("host.Check.Read",["bytes"],"int",Effect.Read));
        var routes = restored.Link(restored.Exports,[host]);
        var direct = new EntryRunner(routes["Table.Check"],(_,args)=>{ Change(args[0]); return 1; });
        var composed = new EntryRunner(routes["Table.Linked"],(_,_)=>throw new Exception("unexpected host"));
        Parallel.For(0,256,i=>{
            bool proof = (i&1)==0;
            Change(proof ? ScalarRunner.Run(again) : ScalarRunner.RunChecked(again));
            Change(((ScalarResult<byte[]>.Success)ScalarRunner.TryRun<byte[]>(scalar)).Value);
            Change(((PublishedOption)(proof ? ScalarRunner.Run(option) : ScalarRunner.RunChecked(option))).Value!);
            Change(((PublishedResult)(proof ? ScalarRunner.Run(result) : ScalarRunner.RunChecked(result))).Value!);
            Change(proof ? direct.Run([]) : direct.RunChecked([]));
            Change(proof ? composed.Run([]) : composed.RunChecked([]));
        });
        Check(again.Write()==json && restored.Write().SequenceEqual(package.Write()),"mutation reached a saved program");
        Storage();
        Console.WriteLine("PASS byte constants, canonical JSON, 256 concurrent snapshots, linked isolation and shared storage limits");
    }

    private static void Storage()
    {
        int max = TextConstants.MaxBodyBytes;
        Reject(()=>new ByteConstant(new byte[max+1]),"oversize byte literal");
        var bytes = new ByteConstant(new byte[max-4]);
        var full = Plan.Create([Bytes(1,bytes),Text(2,"🎸")],1);
        Check(full.ConstantBytes==max && full.TextBytes==4,"decoded units");
        Reject(()=>Plan.Create([Bytes(1,bytes),Text(2,"🎸!")],1),"unused text beyond combined body storage");
        Reject(()=>Plan.Create([Text(1,"🎸!"),Bytes(2,bytes)],1),"unused bytes beyond combined body storage");
        var eight = Enumerable.Range(0,8).Select(i=>new NamedPlan("Read.Plan"+i,full)).ToArray();
        Check(new EntryPackage([..eight],["Read.Plan0"]).ConstantBytes==8*max,"exact package storage");
        var extra = new NamedPlan("Read.Extra",Plan.Create([Bytes(1,new([1]))],1));
        Reject(()=>new EntryPackage([..eight,extra],["Read.Plan0"]),"package storage");
        Reject(()=>PlanDocument.Write([..eight,extra]),"document storage");
    }
}
