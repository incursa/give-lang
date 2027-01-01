// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// A compact suspended body must expose exactly the same memo cells as
// ordinary execution. The caller can choose the order or skip a field.
internal static class SuspendedProjectionChecks
{
    private const string Root = "Rate.Read";
    private const string Type = "record.Row.hot.int.cold.int@unit.Rate";
    private static int checks;

    private static Activity Arg(int id, string type = "int") =>
        new(id,Form.Argument,"Parameter",type,[],[],[],Literal:id-1);
    private static Activity Const(int id, int value) =>
        new(id,Form.Constant,"Const","int",[],[],[],Literal:value);
    private static Activity Do(int id, string name, string type, params int[] args) =>
        new(id,Form.Apply,name,type,[..args],[],[]);

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Suspended projection: "+detail);
        checks++;
    }

    private static object Answer(Func<object> run)
    {
        try { return run(); }
        catch (Exception e) when (ScalarRunner.Classify(e) is {} code) { return code; }
        catch (EntryCallLimitException) { return "limit"; }
    }

    private static void Compare(EntryPackage app, object[] inputs, object expected, int? calls=null)
    {
        var linked = app.Link([Root],[])[Root];
        var sync = new EntryRunner(linked,(_,_)=>throw new Exception("unexpected host"),null,0,calls);
        var asyncRunner = new AsyncEntryRunner(linked,(_,_,_)=>throw new Exception("unexpected host"),callLimit:calls);
        foreach (var invoke in new Func<object>[] {
            ()=>sync.RunChecked(inputs), ()=>sync.Run(inputs),
            ()=>asyncRunner.RunCheckedAsync(inputs).GetAwaiter().GetResult(),
            ()=>asyncRunner.RunAsync(inputs).GetAwaiter().GetResult(),
            ()=>sync.RunObserved(inputs,new ApplicationLog(true))
        })
        {
            var result=Answer(invoke);
            Check(result.Equals(expected), $"expected {expected} for {string.Join(",",inputs)} but saw {result}");
        }
    }

    // Even a dormant value might need the immediately preceding visit much
    // later. The two reads of the same field are distinct activities.
    private static void LateState()
    {
        const string state = "locals.int.int.int";
        foreach (int width in new[] { 15, 16, 17, 23, 24, 25, 32, 65, 255, 256 })
        {
            var steps = new List<Activity>
            {
                Arg(1,state), Arg(2), Arg(3),
                Const(4,-1), Do(5,"Same","bool",2,4),
                Do(6,"BlockField.0","int",1),
                Do(7,"Add","int",6,2),
                Do(8,"BlockField.0","int",1),
                Do(9,"BlockField.1","int",1),
                Do(10,"Add","int",8,9),
                Do(11,"BlockField.2","int",1),
                Do(12,"Div","int",11,3),
                Const(13,0)
            };
            while (steps.Count < width-2)
            {
                int id = steps.Count+1;
                steps.Add(Do(id,"Add","int",id == 14 ? 10 : id-1,13));
            }
            steps.Add(Do(width-1,"BlockState",state,7,width==15 ? 10 : width-2,12));
            steps.Add(Do(width,"BlockResult","iteration."+state,5,width-1));
            var step = Plan.Create([.. steps], width);
            foreach (bool reverse in new[] { false, true })
            {
                var caller = Plan.Create([
                    Arg(1), Arg(2), Arg(3), Const(4,2), Const(5,7), Const(6,81),
                    Do(7,"BlockState",state,4,5,6),
                    Do(8,"Iterate.Rate.Advance",state,1,7,2),
                    Do(9,"BlockField.0","int",8), Do(10,"BlockField.1","int",8),
                    Do(11,"BlockField.2","int",8),
                    Do(12,"Add","int",reverse ? 10 : 9, reverse ? 9 : 10),
                    Do(13,"Add","int",12,11),
                    new(14,Form.Select,"Select","int",[3,13,12],[],[])
                ],14);
                var app = EntryPackage.Read(new EntryPackage([new(Root,caller),new("Rate.Advance",step)],[Root]).Write());
                foreach (int n in new[]{0,1,2,3,9,33})
                foreach (int divisor in new[]{0,1,3})
                foreach (bool cold in new[]{true,false})
                {
                    int a=2,b=7,c=81;
                    for (int i=0; i<n; i++)
                    {
                        b+=a;
                        a+=i;
                        if (divisor != 0) c/=divisor;
                    }
                    object expected = !cold && divisor==0 && n>0 ? ScalarFailure.DivisionByZero :
                        a+b+(cold?0:c);
                    Compare(app,[n,divisor,cold?0:1],expected);
                }
            }
        }
    }

    public static void Run()
    {
        LateState();
        foreach (int width in new[]{14,15,16,17,22,23,24,25,31,32,33,62,63,64,65,78,79,80,81,126,127,128,129,254,255,256})
        {
            // A pass-through call returns a reference to an argument whose
            // producer is in the live caller. The caller also owns the hot
            // value, which must run once, even when a nested result is cold.
            var pass = Plan.Create([Arg(1,Type)],1);
            var first = Plan.Create([Arg(1)],1);
            var list = new List<Activity> {Arg(1),Const(2,1),Do(3,"call.Rate.Start","int",1)};
            while(list.Count < width-6)
            {
                int id=list.Count+1;
                list.Add(Do(id,"Add","int",id-1,2));
            }
            int hot=list.Count;
            list.Add(Do(hot+1,"Div","int",2,1));
            list.Add(Do(hot+2,"Record",Type,hot+1,2) with {After=[hot]});
            list.Add(Do(hot+3,"call.Rate.Pass",Type,hot+2));
            list.Add(Do(hot+4,"Field.0","int",hot+3));
            list.Add(Do(hot+5,"Field.1","int",hot+3));
            list.Add(Do(hot+6,"Record",Type,hot,hot+4) with {After=[hot+5]});
            var wide=Plan.Create([..list],width);
            var root=Plan.Create([Arg(1),Arg(2),Do(3,"call.Rate.Build",Type,1),
                Do(4,"Field.0","int",3),Do(5,"Field.1","int",3),Do(6,"Add","int",4,5),
                new(7,Form.Select,"Select","int",[2,6,4],[],[])],7);
            var model=EntryPackage.Read(new EntryPackage([new(Root,root),new("Rate.Pass",pass),
                new("Rate.Start",first),new("Rate.Build",wide)],[Root]).Write());
            foreach(int n in new[]{0,1,-1,27,int.MaxValue})
            foreach(int flag in new[]{0,1})
            {
                object expected=n==int.MaxValue ? ScalarFailure.Overflow :
                    flag!=0 && n==0 ? ScalarFailure.DivisionByZero : n+(hot-3)+(flag==0?0:1/n);
                Compare(model,[n,flag],expected,3);
            }
            Compare(model,[0,0],"limit",2);
        }
        var heavy=string.Concat(Enumerable.Repeat("price+=3;\n",44));
        var source=$$"""
            namespace Rate;
            private record Quote { int cost; int charge; }
            private Quote Compute(int n) {
                var price = n;
                {{heavy}}
                if (price % 3 == 0) { return Quote(price, 18 / n); }
                return Quote(price+1, 10 / (n-1));
            }
            public int Read(int count) {
                var total=0;
                var bill=0;
                var index=0;
                while(index<count) {
                    var price=index;
                    {{heavy}}
                    var hit=Compute(price-132);
                    index++;
                    if(index==1){total=hit.cost;continue;}
                    if (index==8) {break;}
                    if(index%2==0){total+=hit.cost;}
                    else{bill+=hit.charge;}
                }
                return total+bill;
            }
            """;
        var basic=new GivePackage([new(source,"Rate.gv")]).Model;
        foreach(var variant in new[]{basic,GiveSpecialization.Apply(basic)})
        {
            var model=EntryPackage.Read(variant.Write());
            Check(model.Definitions.Count(d=>d.Plan.Steps.Length>=64)>=2,"expected two wide bodies");
            for(int n=-2;n<16;n++)
            {
                int expected=0;
                for(int i=0;i<Math.Min(n,7);i++)
                    expected+=i==0||i%2!=0 ? i+132+(i%3==0?0:1) : i%3==0 ? 18/i : 10/(i-1);
                Compare(model,[n],expected);
            }
        }
        Console.WriteLine($"PASS {checks} suspended record, alias, quota and activation page checks");
    }
}
