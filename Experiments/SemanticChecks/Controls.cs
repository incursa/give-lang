// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.MapExecution;

internal static class Controls
{
    // COMP-01, ADR 0002. Split each prefix of the same computation without
    // changing the number of calls, the input, or any execution barrier.
    public static IEnumerable<Probe> Chains()
    {
        const string declarations = """
            namespace Orders;
            private record Foo { int value; }
            private record Part { int size; operation Foo Get(){return Foo(self.size);} }
            private record Line { Part[] parts; }
            private record Order { Line[] lines; }
            private int Use(Foo f){return 3*f.value+1;}
            public int main(int n){
                var pieces=Append(Append(Part[](),Part(19)),Part(7));
                var order=Order(Append(Line[](),Line(pieces)));
            """;
        string[] suffix = [".lines", "[n]", ".parts", "[1]", ".Get()"];
        for (int split = 0; split <= suffix.Length; split++)
        {
            string prefix = "order" + string.Concat(suffix.Take(split));
            string binding = split == 0 ? "" : $"var saved={prefix};";
            string rest = (split == 0 ? "order" : "saved") + string.Concat(suffix.Skip(split));
            foreach (bool group in new[] { false, true })
            {
                string expression = group ? $"(({rest}))" : rest;
                string source = declarations + binding + $"return Use({expression});}}";
                yield return new($"chain/{split}/{(group ? "group" : "plain")}", source,
                    [new(0, 22), new(-1, ScalarFailure.Bounds), new(1, ScalarFailure.Bounds)]);
            }
        }
        yield return new("chain/named", declarations +
            "var a=order.lines;var b=a[n];var c=b.parts;var d=c[1];var e=d.Get();return Use(e);}",
            [new(0, 22), new(-1, ScalarFailure.Bounds), new(1, ScalarFailure.Bounds)]);
        yield return new("chain/other-part", declarations + "return Use(order.lines[n].parts[0].Get());}",
            [new(0, 58), new(1, ScalarFailure.Bounds)]);
    }

    public static IEnumerable<Probe> Demand()
    {
        const string head = "namespace Cases;";
        const string main = "public int main(int n){";
        const string id = "private T Id<T>(T x){return x;}";
        const string sum = "private int Combine(int a,int b){return a+b;}";
        foreach (var (name, expression) in new[] { ("plain", "n+1"), ("group", "((n+1))"), ("call", "Combine(n,1)") })
            yield return new("demand/sum/" + name, head + id + sum + main + $"return Id({expression})-1;}}",
                [new(int.MaxValue, ScalarFailure.Overflow), new(int.MaxValue-1, int.MaxValue-1), new(-1, -1)]);
        yield return new("demand/regroup", head + main + "return n+(1-1);}", [new(int.MaxValue, int.MaxValue)]);
        yield return new("demand/recover", head + id + main + "return Id(Recover(10/n,41));}",
            [new(0, 41), new(-3, -3), new(2, 5)]);
        yield return new("demand/requires", head + id + "public int main(int n) requires (Id(n)>0){return n;}",
            [new(0, ScalarFailure.Contract), new(-1, ScalarFailure.Contract), new(1, 1)]);
        yield return new("demand/ensures", head + id + "public int main(int n) ensures (Id(result)>0){return n;}",
            [new(0, ScalarFailure.Contract), new(2, 2)]);
        yield return new("demand/validator", head +
            "private record Ticket{int key;int other;requires Valid;}" +
            "private bool Valid(int key,int other){return key>0;}" + id + main +
            "return Id(Ticket(n,17)).other;}", [new(-1, ScalarFailure.Contract), new(1, 17)]);
        yield return new("demand/choice", head + id + main +
            "return Id(if(n==0){23}else{18/n});}", [new(0, 23), new(-4, -4), new(3, 6)]);
        yield return new("demand/empty-fold", head +
            "private int Step(int s,int i){return s+1/i;}" + id + main +
            "return Id(Fold(n,12,Step));}", [new(0, 12), new(1, ScalarFailure.DivisionByZero)]);
    }

    // Both truth values on each side, with distinct bits. Cost is part of
    // the answer for these cases. Replacing two reads with a local matters.
    public static IEnumerable<Probe> Booleans()
    {
        const string head = "namespace Lights;read int Poll(int key);public int main(int n){";
        const string left = "Append(bool[](),(n&1)!=0)[0]";
        foreach (var (name, op, answers, calls) in new[]
        {
            ("and", "&&", new[] { 0, 0, 0, 1 }, new[] { 0, 1, 0, 1 }),
            ("or",  "||", new[] { 0, 1, 1, 1 }, new[] { 1, 0, 1, 0 }),
            ("equal", "==", new[] { 1, 0, 0, 1 }, new[] { 1, 1, 1, 1 })
        })
        foreach (bool group in new[] { false, true })
        {
            string right = group ? "((Poll((n))>0))" : "(Poll(n)>0)";
            string source = head + $"return if({left}{op}{right}){{1}}else{{0}};}}";
            yield return new($"read/{name}/{(group ? "group" : "plain")}", source,
                [.. Enumerable.Range(0, 4).Select(i => new Sample(i, answers[i], calls[i]))]);
        }
        yield return new("read/shared", head + "var v=Poll((n));return v+v;}", [new(0, 0, 1), new(2, 2, 1)]);
        yield return new("read/fresh", head + "return Poll(n)+Poll((n));}", [new(0, 0, 2), new(2, 2, 2)]);
        const string pure = "namespace Lights;public int main(int n){return if(";
        const string fault = "(1/(n-n)>0)){1}else{0};}";
        yield return new("demand/and", pure + left + "&&" + fault,
            [new(0, 0), new(1, ScalarFailure.DivisionByZero)]);
        yield return new("demand/or", pure + left + "||" + fault,
            [new(0, ScalarFailure.DivisionByZero), new(1, 1)]);
        yield return new("demand/equal", pure + left + "==" + fault,
            [new(0, ScalarFailure.DivisionByZero), new(1, ScalarFailure.DivisionByZero)]);
    }
}
