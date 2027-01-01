// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class OriginTests
{
    public static void Test()
    {
        RepeatedCalls();
        SerialCopies();
        Branches();
        FailedEmissions();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static EmitResult Compile(string text)
    {
        var result = new Compilation(SyntaxTree.ParseText(text)).Emit();
        Require(result.Success, string.Join(", ", result.Diagnostics));
        var graph = result.Graph!;
        Require(Format.Json(graph) == Format.Json(Frontend.Lower(result.Source!)), "Origins changed Flow.");
        Require(result.Origins.Count == graph.Nodes.Length, "Wrong number of origins.");
        foreach (var node in graph.Nodes)
        {
            var origin = result.Origins[node.Id];
            Require(origin.Span == result.Locations[node.Location] && !origin.CallSites.IsDefault,
                $"Missing or incorrect origin for {node.Id}.");
        }
        return result;
    }

    private static void RepeatedCalls()
    {
        const string text = "int main() { var n=2; /*🌍*/ var a=Wrap(n); var b=Wrap(a); return b; }\r\n" +
            "int Wrap(int x) { par group { var y=\r\n  Scale(x); } return y; }\r\n" +
            "int Scale(int x) { var z=(x+1)*3; return z; }";
        var result = Compile(text);
        var first = new TextSpan(text.IndexOf("Wrap(n)", StringComparison.Ordinal), 4);
        var second = new TextSpan(text.IndexOf("Wrap(a)", StringComparison.Ordinal), 4);
        var inner = new TextSpan(text.IndexOf("Scale(x)", StringComparison.Ordinal), 5);
        Require(result.Origins["main/n"].CallSites.IsEmpty, "Entry point gained a call.");
        foreach (var (name, outer) in new[] { ("a", first), ("b", second) })
        {
            var nodes = result.Graph!.Nodes.Where(n => n.Id.StartsWith($"main/{name}/", StringComparison.Ordinal)).ToArray();
            Require(nodes.Length == 4, "Expected two generated literals and two operators.");
            foreach (var node in nodes)
            {
                var origin = result.Origins[node.Id];
                Require(origin.CallSites is [var caller, var callee] && caller == outer && callee == inner,
                    $"Wrong caller token for {node.Id}.");
                string term = text[origin.Span.Start..origin.Span.End];
                Require(node.Op switch
                {
                    "const" => term == node.Value.ToString(),
                    "add" => term == "(x+1)",
                    "mul" => term == "(x+1)*3",
                    _ => false
                }, $"Wrong arithmetic span for {node.Id}.");
            }
        }
    }

    private static void SerialCopies()
    {
        const string text = """
            serial fn main() {
                let n=1;
                if guard(n) {} else {}
                let w=call Wrap(n);
                return {result=w.out};
            }
            fn Wrap(x) { let p=call Pair(x); return {out=p.a}; }
            fn Pair(x) { let y=add(x,x); return {a=x,b=x,c=y}; }
            """;
        var result = Compile(text);
        var empty = result.Origins["main/guard"];
        Require(empty.CallSites.IsEmpty && text[empty.Span.Start..empty.Span.End] == "if guard(n) {} else {}",
            "Empty serial arm lost the statement span.");
        var wrap = new TextSpan(text.IndexOf("Wrap(n)", StringComparison.Ordinal), 4);
        var pair = new TextSpan(text.IndexOf("Pair(x)", StringComparison.Ordinal), 4);
        foreach (var port in new[] { "a", "b" })
        {
            var copy = result.Origins["main/w/p/$port/" + port];
            Require(copy.CallSites is [var call] && call == wrap &&
                text[copy.Span.Start..copy.Span.End] == "let p=call Pair(x);", "Forwarded port belongs to the caller.");
        }
        Require(result.Origins["main/w/p/y"].CallSites.SequenceEqual([wrap, pair]), "Missing callee frame.");
        Require(result.Origins.Count == 5, "Unexpected origin for an alias without an emitted copy.");
    }

    private static void Branches()
    {
        const string text = """
            int Choose(int n) {
                if (n < 4) { return Left(n); }
                else { return Right(n); }
            }
            int Left(int x) { return x + 1; }
            int Right(int x) { return x - 1; }
            int main() { var n=1; var r=Choose(n); var done=write(output.total,r); return done; }
            """;
        var result = Compile(text);
        var outer = new TextSpan(text.IndexOf("Choose(n)", StringComparison.Ordinal), 6);
        foreach (var node in result.Graph!.Nodes)
        {
            var calls = result.Origins[node.Id].CallSites;
            if (node.Function == "main")
                Require(calls.IsEmpty, "Branch call escaped into the caller.");
            else if (node.Function == "Choose")
                Require(calls is [var entry] && entry == outer, "Branch metadata leaked into the select or test.");
            else
            {
                var arm = new TextSpan(text.IndexOf(node.Function + "(n)", StringComparison.Ordinal), node.Function.Length);
                Require(calls.SequenceEqual([outer, arm]), $"Incorrect branch call for {node.Id}.");
            }
        }
    }

    private static void FailedEmissions()
    {
        string oversized = "fn main() {" + string.Concat(Enumerable.Range(0, 1025).Select(i => $"let n{i}=1;")) +
            "return {};}";
        foreach (string text in new[] { "?", "int main(){return missing;}", oversized })
        {
            var result = new Compilation(SyntaxTree.ParseText(text)).Emit();
            Require(!result.Success && result.Origins.IsEmpty, "Failed emission exposed partial origins.");
        }
    }
}
