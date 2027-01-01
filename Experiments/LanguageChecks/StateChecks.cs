// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class StateChecks
{
    private static ScalarPlan Compile(string source)
    {
        var bound = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source, "State.gv"));
        var plan = bound.Scalar ?? throw new Exception(source + string.Join(" ", bound.Diagnostics));
        var read = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        if (read.Write() != plan.Write()) throw new Exception("Unstable scalar plan");
        return read;
    }

    private static void Expect(string source, object? input, object result)
    {
        var plan = Compile(source);
        foreach (var run in new Func<ScalarPlan, object?, object>[] { ScalarRunner.Run, ScalarRunner.RunChecked })
        {
            object actual;
            try { actual = run(plan, input); }
            catch (Exception ex) when (ex.GetType().Equals(result)) { continue; }
            if (!actual.Equals(result)) throw new Exception($"{source} expected {result}, received {actual}");
        }
    }

    public static void Test()
    {
        const string decl = "record Pair{int lo;long hi;}";
        const string swap = "Pair Step(Pair p,int i){return Pair(Narrow(p.hi),p.lo);}";
        const string entry = "int main(int n){var p=Fold(n,Pair(1,2),Step);return p.lo;}";
        foreach (int n in new[] {0,1,2,9,16,8193})
            Expect(decl + entry + swap, n, 1 + n%2);
        Expect(decl + entry + "Pair Step(Pair p,int i){return p;}", 2, 1);
        Expect(decl + entry + "Pair Step(Pair p,int i){return Pair(4,1/0);}", 1, typeof(DivideByZeroException));
        Expect(decl + entry.Replace("1,2", "1,1/0") + swap, 0, typeof(DivideByZeroException));
        Expect(decl + entry.Replace("1,2", "1,1/0") + swap, -1, typeof(ArgumentOutOfRangeException));
        Expect(decl + "Pair Add(Pair p,int b){return Pair(p.lo+1,p.hi+b);}" +
            "long main(bytes b){var a=FoldBytes(b,Pair(0,0),Add);return a.hi*10+a.lo;}", new byte[]{255,2}, 2572L);
        Expect("record R{text s;bytes b;} R Edit(R r,int i){return R(Concat(r.s,CodePoint(i+65)),ReplaceByte(r.b,0,i));}" +
            "text main(){var r=Fold(3,R(CodePoint(35),Byte(0)),Edit);return Concat(r.s,Hex(r.b));}", null, "#ABC02");

        foreach (var (expr, code) in new (string,int)[] { ("1",0), ("2147483647+1",1), ("10/0",2),
            ("RotateLeft(1,32)",3), ("Require(0,1/0)",4), ("ByteAt(Byte(1),1)",5) })
        {
            string program = "IntResult Try(){return Attempt(" + expr + ");}" +
                "int Tally(IntResult r){return r.error*10+r.ok+r.value;}";
            Expect(program + "int main(){return Tally(Try());}", null, code == 0 ? 2 : code*10);
            Expect("serial int main(){var a=Attempt(" + expr + ");var b=a.error;return b;}", null, code);
        }
        const string contract = "shape Positive{int x;requires Valid;}record Raw{int x;}" +
            "int Valid(int x){return if(0<x){1}else{0};}int Read(Positive p){return p.x;}";
        foreach (var prefix in new[] { "", "serial " })
        {
            string start = contract + prefix + "int main(){";
            Expect(start + "var r=Attempt(Read(Raw(-1)));return r.error;}", null, 4);
            Expect(start + "var r=Recover(Read(Raw(-1)),7);return r;}", null, 7);
            Expect(start + "return Require(1,Read(Raw(-1)));}", null, typeof(ContractException));
            Expect(start + "var r=Attempt(Recover(Read(Raw(-1)),1/0));return r.error;}", null, 2);
            Expect(start + "var r=Attempt(Recover(Read(Raw(8)),1/0));return r.value;}", null, 8);
        }
        Expect("serial int main(){var x=Recover(1/0,3);return x+1;}", null, 4);
        Expect("serial int main(){var x=Recover(7,1/0);return x;}", null, 7);
        Expect("serial int main(){var x=Require(0,1/0);return x;}", null, typeof(ContractException));
        Expect("serial int main(){var bad=1/0;var a=Attempt(bad);return a.error;}", null, typeof(DivideByZeroException));
        Expect("serial int Bad(){var b=1/0;return 3;}int main(){var a=Attempt(Bad());return a.error;}", null, 2);
        Expect("int main(){var a=Attempt(1/0);return if(a.ok){1/0}else{9};}", null, 9);
        Expect("int main(){var a=Attempt(CodePoint(55296));return Length(a.value)+a.error;}", null, 3);
        Expect("int main(){var a=Attempt(Byte(-1));return ByteCount(a.value)+a.error;}", null, 1);
        Expect("int main(){var a=Attempt(SplitLines(CodePoint(-1)));return Count(a.value)+a.error;}", null, 3);
        Expect("long main(){var a=Attempt(9223372036854775807+1);return a.value+a.error;}", null, 1L);
        Expect("int main(text s){return CodePointCount(s)*1000000+CodePointAt(s,1);}", "a😀b", 3128512);
        Expect("text main(){return CodePoint(128512);}", null, "😀");
        Expect("int main(text s){return CodePointAt(s,-1);}", "", typeof(ArgumentOutOfRangeException));
        Expect("int main(){return RotateLeft(1,31);}", null, int.MinValue);
        Expect("long main(){return RotateRight(Widen(1),1);}", null, long.MinValue);
        Expect("int main(bytes b){var c=ReplaceByte(b,0,17);return ByteAt(b,0)+ByteAt(c,0);}", new byte[]{1}, 18);
        foreach (var source in new[] {
            decl + "record R{int lo;long hi;}" + entry.Replace("Pair(1,2)", "R(1,2)") + swap,
            decl + "record R{int lo;long hi;}" + entry + "R Step(Pair p,int i){return R(1,2);}",
            "int main(){var a=IntResult(1,0,5);return a.value;}",
            "record IntResult{int x;}int main(){return 1;}",
            "int main(){var a=Attempt(Slice(Byte(0),0,1));return a.error;}",
            "int main(){return RotateRight(1,Widen(1));}" })
            if (DataCompiler.BindGive(SyntaxTree.ParseText(source)).Diagnostics.IsEmpty)
                throw new Exception("Accepted: " + source);

        var wire = Compile(decl + entry + swap).Write();
        foreach (string altered in new[] { wire.Replace("Field.0","Field.02"), wire.Replace("Field.1","Field.0"),
            wire.Replace("state.int.long","state.int.view"), wire.Replace("state.int.long","state.long.int"),
            wire.Replace("give.scalar.v3","give.scalar.v2") })
        {
            try { ScalarPlan.Read(Encoding.UTF8.GetBytes(altered)); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Accepted forged state");
        }
        Console.WriteLine("PASS record state, typed attempts, rotations, bytes, Unicode scalars and malformed wire");
    }
}
