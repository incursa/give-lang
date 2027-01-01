// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;

internal static partial class CountedStartChecks
{
    private static void WhileProgressDepth()
    {
        // Isolate the progress check from source parsing and subsequent loop
        // lowering. Only the shallow fixture supplies tokens and error spans.
        var inspect = typeof(DataCompiler).GetNestedType("Analysis", BindingFlags.NonPublic)!
            .GetMethod("InspectCursor", BindingFlags.NonPublic | BindingFlags.Static)!;
        const string prefix = "int main(int n){var p=0;while(";
        const string guard = "p<1){";

        static WhileSyntax Parse(string statements)
        {
            var tree = SyntaxTree.ParseGiveText(new(prefix + guard + statements + "}return p;}", "Depth.gv"));
            Check(tree.Diagnostics.IsEmpty, $"while fixture: {string.Join("; ", tree.Diagnostics)}");
            return tree.Root.DescendantNodes().OfType<WhileSyntax>().First();
        }

        void Expect(string statements, string? failure = null, Func<BlockSyntax, StatementSyntax>? wrap = null)
        {
            var loop = Parse(statements);
            var body = loop.Body;
            for (int i = 0; i < 4096; i++)
                body = body with { Statements = [wrap == null ? body : wrap(body)] };

            object?[] arguments = [loop with { Body = body }, null];
            var diagnostic = (Diagnostic?)inspect.Invoke(null, arguments);
            if (failure == null)
            {
                Check(diagnostic == null && arguments[1] != null, $"deep while: {statements} {diagnostic}");
                return;
            }
            int start = prefix.Length + (guard + statements).IndexOf(failure, StringComparison.Ordinal);
            Check(diagnostic is { Code: "GV2139" } && diagnostic.Span == new TextSpan(start, failure.Length) &&
                arguments[1] == null, $"deep while: {statements} expected GV2139 at {failure}, got {diagnostic}");
        }

        Expect("p++;");
        Expect("p+=0;", "p+=0");
        Expect("continue;", "continue");
        Expect("{p++;}continue;");
        Expect("for(var k=0;k<1;k++){p++;}continue;", "continue");
        Expect("p++;while(n<1){break;}continue;");
        Expect("if(n>0){p++;}", "p");
        Expect("if(n<=0){break;}p+=n;");
        Expect("if(n>0){p+=0;}else{continue;}", "p+=0");

        var branch = (BranchSyntax)Parse("if(n>0){break;}else{break;}").Body.Statements.Single();
        Expect("p+=n;", wrap: body => branch with { Then = body });
        Expect("p++;", wrap: body => branch with { Else = body });
        Expect("p+=n;", "p+=n", body => branch with { Else = body });
        var region = (RegionSyntax)Parse("serial step {p++;}").Body.Statements.Single();
        Expect("p++;", wrap: body => region with { Body = body.Statements });
        var repeat = (RepeatSyntax)Parse("for(var k=0;k<1;k++){p++;}").Body.Statements.Single();
        Expect("p++;", "p", body => repeat with { Body = body });
        var nested = Parse("p++;");
        Expect("continue;", "p", body => nested with { Body = body });
        Expect("p+=0;", "p+=0", body => nested with { Body = body });
    }
}
