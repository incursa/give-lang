// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

const string header = """
    namespace Demo;
    private record Series<T> { T[] values; }
    private Series<T> Start<T>() {return Series<T>(T[]());}
    private Series<T> Push<T>(Series<T> xs,T value){return Series<T>(Append(xs.values,value));}
    private Series<T> Change<T>(Series<T> xs,int n,T value){return Series<T>(ReplaceAt(xs.values,n,value));}
    private T Read<T>(Series<T> xs,int n,T fallback){return if(n<0){fallback}else{if(n<Count(xs.values)){xs.values[n]}else{fallback}};}

    """;
const string build = """
    private Series<int> Build() {
        var xs=Start<int>();
        for(var i=0;i<32;i++){xs=Push<int>(xs,i);}
        return xs;
    }

    """;

int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    checks++;
}

(ScalarPlan Plan, EntryPackage Package) Expect(string code, params (int Input, object Result)[] cases)
{
    var file = new SourceText(header + code, "Demo.gv");
    var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
    if (result.Scalar is not { } scalar)
        throw new Exception(code + "\n" + string.Join("\n", result.Diagnostics));
    var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
    Check(plan.Write() == scalar.Write(), "Unstable scalar round trip");
    var bytes = new GivePackage([file]).Model.Write();
    var model = EntryPackage.Read(bytes);
    Check(bytes.SequenceEqual(model.Write()), "Unstable package round trip");
    var entry = new EntryRunner(model.Link(["Demo.main"],[])["Demo.main"], (_,_)=>throw new Exception("Unexpected host"));
    foreach (var (input, expected) in cases)
    {
        Observe(() => ScalarRunner.RunChecked(plan, input));
        Observe(() => ScalarRunner.Run(plan, input));
        Observe(() => entry.RunChecked([input]));
        Observe(() => entry.Run([input]));

        void Observe(Func<object> run)
        {
            object actual;
            try { actual = run(); }
            catch (Exception ex) when (expected is Type) { actual = ex.GetType(); }
            Check(actual.Equals(expected), $"Input {input} expected {expected}, got {actual}\n{code}");
        }
    }
    return (plan, model);
}

var dynamicBuild = Expect(build + "public int main(int i){return Read<int>(Build(),i,-1);}",
    (21,21), (31,31), (32,-1));
Check(dynamicBuild.Plan.Functions.Count == 1 && dynamicBuild.Plan.Functions.Single().Value.UsesColumns,
    "Expected one shared column step");

var constant = Expect(build + """
    private const Series<int> Saved=Build();
    public int main(int n){return Read<int>(Push<int>(Saved,100),n,-1);}
    """, (0,0), (31,31), (32,100), (33,-1));
Check(constant.Plan.Functions.IsEmpty &&
      !constant.Package.Definitions.Any(d => d.Name.Contains("Build") || d.Plan.Steps.Any(s => s.Activity.Name == "Iterate")),
    "Deployed constant builder");

Expect("""
    public int main(int n){
        var xs=int[]();
        for(var i=0;i<9;i++){if(i==n){break;} if(i==1){continue;} xs=Append(xs,i);}
        return if(Count(xs)==0){-1}else{xs[^1]};
    }
    """, (0,-1), (2,0), (3,2), (9,8));

Expect("""
    public int main(int n){
        var xs=Push<int>(Start<int>(),n);
        var old=xs;
        for(var i=0;i<4;i++){
            xs=Push<int>(xs,i);
            xs=Change<int>(xs,0,Read<int>(old,0,-1)+i);
        }
        return Read<int>(xs,0,-1)+Read<int>(old,0,-1)+Count(old.values);
    }
    """, (10,24));
Expect("""
    private record Pair { int x; int y; }
    public int main(int n){
        var xs=Start<Pair>();
        for(var i=0;i<4;i++){xs=Push<Pair>(xs,Pair(i,i+100));}
        var row=Read<Pair>(xs,n,Pair(-1,0));
        return row.x+row.y;
    }
    """, (0,100), (3,106), (4,-1));
Expect("""
    private record Row {int key; int other; requires Positive;}
    private bool Positive(int key,int other){return key>0;}
    private record Batch {int first; Row[] rows; int last;}
    public int main(int n){
        var state=Batch(1,Row[](),7);
        var total=100;
        for(var i=0;i<5;i++){
            if(i==3){break;}
            state=Batch(state.first+1,Append(state.rows,Row(n+i,20+i)),state.last+2);
            total=total+state.first;
        }
        var row=state.rows[2];
        return total+row.key+row.other+state.last;
    }
    """, (1,147), (0,typeof(ContractException)));
Expect("""
    private record Pair { int x; int y; }
    public int main(int n){
        var xs=Start<Pair>();
        for(var i=0;i<4;i++){xs=Push<Pair>(xs,Pair(i,1/0));}
        var row=Read<Pair>(xs,2,Pair(0,0));
        return if(n==0){row.x}else{row.y};
    }
    """, (0,2), (1,typeof(DivideByZeroException)));
Expect("""
    private Series<int> Until(int n){
        var xs=Start<int>();
        for(var i=0;i<5;i++){
            if(i==n){return xs;}
            xs=Push<int>(xs,i);
        }
        return xs;
    }
    public int main(int n){var result=Until(n);return Count(result.values);}
    """, (0,0), (2,2), (5,5));
Expect("""
    public int main(int n){
        var xs=Start<int>();
        for(var i=0;i<3;i++){
            if(n==0){continue;}
            xs=Change<int>(xs,0,9);
        }
        return Count(xs.values);
    }
    """, (0,0),(1,typeof(ArgumentOutOfRangeException)));

// A guarded update can share a prior, unchanged array across levels.
Expect("""
    public int main(int n){
        var a=Start<int>();
        var b=Push<int>(Start<int>(),7);
        for(var i=0;i<3;i++){
            var saved=b;
            for(var j=0;j<2;j++){
                if(j==n){continue;}
                a=Push<int>(a,Read<int>(saved,0,0)+j);
            }
            b=Change<int>(b,0,i);
        }
        return Count(a.values)*100+Read<int>(a,0,0)+Read<int>(b,0,0);
    }
    """, (0,310), (1,309), (2,609));

Expect("""
    public int main(int n){
        var xs=int[]();
        for(var i=0;i<n;i++){
            var next=9/(i-2);
            xs=Append(xs,next);
        }
        return Count(xs);
    }
    """, (0,0), (2,2), (3,typeof(DivideByZeroException)));

Expect("""
    public int main(int n){
        var xs=char[]();
        foreach(var letter in "A🌈Z"){xs=Append(xs,letter);}
        return if(xs[n]=='🌈'){Count(xs)}else{0};
    }
    """, (0,0), (1,3), (2,0));

// Captured field selection and private carry paths must retain the
// producer's validator without forcing an unrelated sibling field.
Expect("""
    private record Bundle {int[] rows; int mark; int spare; requires Allowed;}
    private bool Allowed(int[] rows,int mark,int spare){return mark>0;}
    public int main(int n){
        var original=Bundle(Append(int[](),5),n,1/0);
        var xs=int[]();
        for(var i=0;i<3;i++){
            if(n==0){continue;}
            xs=Append(xs,original.rows[0]);
        }
        return Count(xs);
    }
    """, (0,0), (1,3), (-1,typeof(ContractException)));

// Rebuilding a wrapper must keep the original gated column.
Expect("""
    private record Table {int[] rows; int mark; requires Allowed;}
    private bool Allowed(int[] rows,int mark){return mark>0;}
    public int main(int n){
        var xs=Table(int[](),1);
        for(var i=0;i<3;i++){
            xs=Table(Append(xs.rows,i),n-i);
        }
        return Count(xs.rows);
    }
    """, (3,3), (2,typeof(ContractException)));

void Reject(string expected, string code)
{
    var file = new SourceText(header + code, "Demo.gv");
    var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
    Check(result.Scalar == null && result.Diagnostics.Any(d => d.Code == expected), expected + " scalar");
    try { _ = new GivePackage([file]).Model; }
    catch (InvalidDataException ex) when (ex.Message.Contains(expected, StringComparison.Ordinal))
    {
        checks++;
        return;
    }
    throw new Exception("Package accepted invalid program " + code);
}
Reject("GV2034", "public int main(int n){var xs=int[]();for(var i=0;i<Count(xs);i++){xs=Append(xs,i);}return n;}");
Reject("MS5108", "public int main(int n){var xs=int[]();for(var i=0;i<3;i++){xs=Append(xs,true);}return n;}");
Reject("MS3058", "public int main(int n){var xs=Start<int>();for(var i=0;i<3;i++){xs=Start<bool>();}return n;}");
Expect("private record Plain{int x;} public int main(int n){var x=Plain(n);for(var i=0;i<3;i++){x=Plain(i);}return x.x;}", (10,2), (0,2));
Reject("GV2004", "private record Bad{Bad x; int[] data;} public int main(int n){var x=Start<int>();for(var i=0;i<3;i++){x=Push<int>(x,i);}return n;}");
Reject("GV2015", build.Replace("Push<int>(xs,i)", "Push<int>(xs,1/(i-2))") +
    "private const Series<int> Saved=Build(); public int main(int n){return n;}");
Reject("GV2015", """
    private record Pair { int x; int y; }
    private Series<Pair> Build(){
        var xs=Start<Pair>();
        for(var i=0;i<4;i++){xs=Push<Pair>(xs,Pair(i,1/0));}
        return xs;
    }
    private const Series<Pair> Saved=Build();
    public int main(int n){return n;}
    """);

Reject("GV2035", "private record Plain{int x;} private int Use(Plain p){for(var i=0;i<2;i++){p=Plain(i);}return p.x;}public int main(int n){return Use(Plain(n));}");
Reject("GV2034", "private record Plain{int x;} public int main(int n){var x=Plain(n);for(var i=0;i<x.x;i++){x=Plain(i);}return x.x;}");
Reject("GV2035", "private record Plain{int x;} public int main(int n){var x=Attempt(n);for(var i=0;i<2;i++){x=Attempt(i);}return x.value;}");
Reject("GV2035", "private record Plain{int x;} public int main(int n){var x=Attempt(Plain(n));for(var i=0;i<2;i++){x=Attempt(Plain(i));}return x.value.x;}");
Reject("GV2035", "private record Plain{int x;} public int main(int n){var x=Optional(true,n);for(var i=0;i<2;i++){x=Optional(true,i);}return x.value;}");
Reject("MS5109", "private record Plain{int x;} public int main(int n){var x=Plain(n);for(var i=0;i<2;i++){x=i;}return x.x;}");

string Wide(int count) =>
    "private record Big{" + string.Concat(Enumerable.Range(0,count).Select(i => $"int f{i};")) +
    "} public int main(int n){var xs=Start<Big>();for(var i=0;i<2;i++){xs=xs;}return Count(xs.values);}";
Expect(Wide(64), (0,0));
Expect(Wide(65), (0,0));
Expect(Wide(80), (0,0));
Expect("""
    public int main(int n){
        var a=int[]();
        var b=int[]();
        for(var i=0;i<n;i++){
            a=Append(a,i);
            b=Append(b,a[i]+10);
        }
        return a[1]+b[2];
    }
    """, (3,13));
Expect("""
    private record Row { int id; int amount; }
    public int main(int n){
        var rows=Row[]();
        var totals=int[]();
        for(var i=0;i<n;i++){
            var before=rows;
            rows=Append(rows,Row(i,i+10));
            totals=Append(totals,Count(before)+rows[i].amount);
        }
        var sum=0;
        for(var i=0;i<n;i++){sum=sum+rows[i].id+totals[i];}
        return sum;
    }
    """, (0,0), (1,10), (3,39));
Console.WriteLine($"PASS {checks} array loop checks");
Console.WriteLine($"PASS {RecordCarryChecks.Run()} record state checks");
