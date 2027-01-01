// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;

internal static partial class SemanticAuditChecks
{
    private static void GroupedOperands()
    {
        foreach (int depth in new[] { 64, 65, 66 })
        {
            string Group(string value) => new string('(', depth) + value + new string(')', depth);
            var groupedInput = Run(Return(Group("n")));
            Check(groupedInput.Documents.Single().Root.DescendantNodes().OfType<ParenthesizedExpressionSyntax>().Count() == depth,
                "Grouping lost syntax at depth " + depth);
            string name = Group("Id");
            var inferred = Run(Identity + Row + Return(name + "(Row(n)).Get()"));
            var source = inferred.Documents.Single();
            var invocation = source.Root.DescendantNodes().OfType<InvocationSyntax>().Single(c => c.Name.Text == "Id");
            Check(source.SourceText.Text.Substring(invocation.Span.Start, invocation.Span.Length) == name + "(Row(n))" &&
                source.SourceText.Text.Substring(invocation.Name.Span.Start, invocation.Name.Span.Length) == "Id",
                "Incorrect grouped invocation span at depth " + depth);
            Refuse(Identity + "private U Forward<U>(U x){return " + name + "(x,x);}" + Return("n"), "GV2082", "Id");
        }

        const string start = Main + "{var xs=Append(Append(int[](),n),n);var i=0;";
        string CountTo(string end, string body = "i++;") =>
            start + "while(i<" + end + "){" + body + "}return i;}";
        foreach (var bound in new[] { "Count(xs)", "(Count(xs))", "Count((xs))", "((Count(((xs)))))" })
        {
            Run(CountTo(bound), 2);
            Run(CountTo(bound + " && i<1"), 1);
            Run(CountTo(bound).Replace("Append(Append(int[](),n),n)", "int[]()"), 0);
            Refuse(CountTo(bound, "i++;xs=Append(xs,n);"), "GV2034", "xs");
            Refuse(CountTo(bound, "if(i>0){continue;}i++;"), "GV2139");
            Refuse(CountTo(bound, "i=i+0;"), "GV2139");
        }
        Run(Main + "{var s=\"abc\";var i=0;while(i<Length((s))){i++;}return i;}", 3);
        Run(Main + "{var s=\"\";var i=0;while(i<Length(((s)))){i++;}return i;}", 0);
        Run(start + "var a=xs;while(i<Count(((a)))){i++;}return i;}", 2);
        Run(start + "while(i<Count(((xs)))){if(i==0){i++;continue;}break;}return i;}", 1);
        Run("private T Pick<T>(T[] xs,T fallback){var i=0;while(i<Count(((xs)))){" +
            "if(i>0){return xs[i];}i++;}return fallback;}" + Row +
            Return("Pick(Append(Append(Row[](),Row(0)),Row(n)),Row(1)).Get()"));
        Refuse("private int Length(int x){return x;}" + Main +
            "{var i=0;while(i<Length((n))){i++;}return i;}", "MS5103", "Length");
        Refuse(CountTo("Count((Append(xs,n)))"), "GV2138");
        Refuse(CountTo("Count((xs))+n"), "GV2138");
        Refuse(Main + "{var s=\"abc\";var i=0;while(i<Length((s))){i++;s=s+\"!\";}return i;}", "GV2034", "s");

        const string walk = "private int Walk(int n){return @;}";
        const string test = "if(n<=0){1}else{Walk(n-1)}";
        var direct = Run(walk.Replace("@", test) + Return("Walk(n)"), 1);
        foreach (var condition in new[] { "(" + test + ")", "(((" + test + ")))", "(if(n<=0){1}else{((Walk(n-1)))})" })
        {
            var grouped = Run(walk.Replace("@", condition) + Return("Walk(n)"), 1);
            var tree = grouped.Documents.Single();
            Check(tree.Root.UsesBoundedTailCalls && tree.Root.Functions[0].ReturnExpression is ParenthesizedExpressionSyntax,
                "A grouped tail call lost its profile or original syntax");
            Check(grouped.Model!.Write().SequenceEqual(direct.Model!.Write()), "Grouping changed the bounded call");
        }
        Run(walk.Replace("@", "((" + test + "))") + Return("Walk(n)"), 1, 0);
        foreach (var wrong in new[] { "Walk(n)", "Walk(n+1)", "Walk(n-0)", "1+Walk(n-1)" })
            Refuse(walk.Replace("@", "((" + test.Replace("Walk(n-1)", wrong) + "))") + Return("Walk(n)"),
                "MS5110", "Walk");

        var group = Run(Step + Return("Fold(n,0,((Step)))"));
        Check(group.Documents.Single().Root.DescendantNodes().OfType<InvocationSyntax>()
            .Single(c => c.Name.Text == "Fold").Arguments[2] is ComputedArgumentSyntax
                { Expression: ParenthesizedExpressionSyntax }, "Binding changed the source argument");
        Run(Step + Main + "{var count=(int m)=>Fold(m,0,((Step)));return count(n);}");
        Run(Step + Main + "{var count=(int m)=>{return Fold(m,0,(Step));};return count(n);}");
        Run(Step + "static class S{int CountSteps(int m){return Fold(m,0,(Step));}}" + Return("S.CountSteps(n)"));
        Run(Step + Main + " requires(Fold(n,0,(Step))>0){return n;}");
        Run(Step + Main + " ensures(Fold(n,0,(Step))==result){return n;}");
        Run(Step + Return("FoldBytes(Byte(n),n-1,(Step))"));
        Run(Handlers + Return("Resolve(Optional(true,n),(Echo),((Empty)))"));
        Run(Handlers + Return("Resolve(Optional(false,n),((Echo)),(Empty))"), 0);
        Run(Handlers + Return("Resolve(Attempt(n),(Echo),((Echo)))"));
        Refuse(Step + Return("Fold(n,0,(Missing))"), "GV2002");
        Refuse(Step + Return("Fold(n,0,(Step(n,n)))"), "GV2002");
        Refuse(Handlers + Return("Fold(n,0,((Echo)))"), "GV2002");
        Refuse(Step + Main + "{var Step=0;return Fold(n,0,(Step));}", "MS5104", "Step");
        Refuse(Handlers + Return("Resolve(Optional(true,n),(Empty),(Echo))"), "GV2013");
        Refuse(Handlers + Return("Resolve(Optional(false,n),(Echo(n)),(Empty))"), "GV2013");

        foreach (string value in new[] { "\"abc\"", "(\"abc\")", "'a'", "('a')" })
            Refuse(Return(value + ".bad"), "MS5100", "bad");

        foreach (var name in new[] { "f", "(f)", "((f))" })
        {
            var local = Run(Main + "{var f=(int x)=>x;return " + name + "(n);}");
            var document = local.Documents.Single();
            var use = document.Root.DescendantNodes().OfType<InvocationSyntax>().Single(c => c.Name.Text == "f");
            Check(document.SourceText.Text.Substring(use.Span.Start, use.Span.Length) == name + "(n)" &&
                document.SourceText.Text.Substring(use.Name.Span.Start, use.Name.Span.Length) == "f",
                "Lost the location of a grouped call");
            Run(Handlers + Return(name.Replace("f", "Echo") + "(n)"));
            Run(Identity + Row + Return(name.Replace("f", "Id") + "(Row(n).Get())"));
        }
        Refuse(Return("((Missing))(n)"), "MS5106", "Missing");
        foreach (var indirect in new[] { "Echo(n)(n)", "((Echo(n)))(n)", "(if(true){Echo}else{Echo})(n)" })
        {
            var invalid = SyntaxTree.ParseGiveText(new SourceText("namespace Demo;" + Handlers + Return(indirect)));
            Check(invalid.Diagnostics.Any(d => d.Code == "MS2011"), "Accepted an indirect call " + indirect);
        }

        const string map = "private int Twice(int n){return n+n;}" +
            "public long main(lines rows){return Sum(Map(Decode(rows,@),#));}";
        foreach (string source in new[] { "Numbers.Int32", "(Numbers.Int32)", "((Numbers.Int32))" })
        foreach (string method in new[] { "Twice", "(Twice)", "((Twice))" })
        {
            var pipeline = DataCompiler.AnalyzeGive(Parse(map.Replace("@", source).Replace("#", method)));
            Check(pipeline.Diagnostics.IsEmpty && pipeline.Pipeline != null, string.Join(" ", pipeline.Diagnostics));
        }
        foreach (var (source, method, code) in new[]
        {
            ("(Numbers.Unknown)", "(Twice)", "GV2001"),
            ("(Numbers.Int32)", "((Missing))", "GV2002"),
            ("(Numbers.Int32)", "(Twice(1))", "GV2002")
        })
        {
            var binding = DataCompiler.BindGive(Parse(map.Replace("@", source).Replace("#", method)));
            Check(binding.Diagnostics.Any(d => d.Code == code), "Accepted " + source + " and " + method);
        }

        var lib = new SourceText("namespace Walkers;" +
            walk.Replace("@", "((" + test + "))").Replace("private ", "public "), "Walk.gv");
        var model = GiveModule.Create("Walkers", [lib]);
        var bytes = model.Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var app = Parse("import Walkers;" + Return("Walk(n)"));
        Execute(new GivePackage([app.SourceText, lib]).Model, 1);
        Execute(new GiveCompilation([app], [pin]), 1);
    }
}
