// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.MapExecution;

internal static class GenericStatementChecks
{
    private const string Lookup = """
        T Pick<T>(T[] rows,int slot,T missing) {
            for (var i = 0; i < Count(rows); i++) {
                if (i < slot) { continue; }
                if (i > slot) { break; }
                return rows[i];
            }
            return missing;
        }
        """;

    public static void Run()
    {
        int checks = 0;
        void Check(bool valid, string reason)
        {
            if (!valid) throw new Exception("Generic statement: " + reason);
            checks++;
        }
        void Reject(Action compile, string code)
        {
            try { compile(); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal)) { checks++; return; }
            throw new Exception($"Missing {code} for an uncalled helper");
        }
        void Invalid(string body, string token, string code = "GV2082")
        {
            string helper = "T Choose<T>(T input,int n){" + body + "}";
            SourceText source = new("namespace Client;private "+helper+" public int main(int n){return n;}", "Client.gv");
            var syntax = SyntaxTree.ParseGiveText(source);
            Check(syntax.Diagnostics.IsEmpty, body + ": " + string.Join(", ", syntax.Diagnostics));
            var errors = DataCompiler.BindGive(syntax).Diagnostics;
            Check(errors.Any(d => d.Code == code && source.Text.Substring(d.Span.Start, d.Span.Length) == token),
                $"Expected {code} on '{token}' in {body}, got " + string.Join(", ", errors.Select(d =>
                    d.Code + " on " + source.Text.Substring(d.Span.Start, d.Span.Length))));
            Reject(() => new GivePackage([source]), code);
            Reject(() => GiveModule.Create("Choices", [new("namespace Choices;public "+helper, "Choices.gv")]), code);
        }

        Invalid("var a=input;a=n;return a;", "n");
        Invalid("var a=input;input=a;return input;", "input");
        Invalid("var a=input;a=gone;return a;", "gone");
        Invalid("int a=input;return input;", "int");
        Invalid("T a=n;return a;", "T");
        Invalid("var n=input;return input;", "n");
        Invalid("var T=input;return input;", "T");
        Invalid("var a=input;if(n>2){a=n;}return a;", "n");
        Invalid("if(n>1){var a=input;}return a;", "a");
        Invalid("var a=input;if(a){return input;}return a;", "a");
        Invalid("var a=input;for(var i=0;i<n;i++){i=i+1;}return a;", "i");
        Invalid("var a=input;for(var i=0;i<input;i++){a=input;}return a;", "input");
        Invalid("var a=input;for(var i=0;i<n;i++){a=i;}return a;", "i");
        Invalid("var a=input;for(var i=0;i<n;i++){a=input;}return i;", "i");
        Invalid("var a=input;if(n>0){return a;}", "Choose");
        Invalid("var a=input;return Choose<T>(a,n);", "Choose", "GV2083");

        int[] values = [-2, -1, 0, 1, 2, 4, int.MaxValue];
        BlockChecks.Compare("var rows=Append(Append(int[](),9),7);return Pick<int>(rows,n,1/(n-n));", values,
            n => n switch { 0 => 9, 1 => 7, _ => typeof(DivideByZeroException) }, definitions: Lookup);
        // The seed of a counted loop is demanded even when its first
        // visit overwrites the accumulator. A return-only fallback differs.
        BlockChecks.Compare("return CopyFirst<int>(n,n,1/(n-n));", values, _ => typeof(DivideByZeroException),
            definitions: "T CopyFirst<T>(T x,int n,T y){var r=y;for(var i=0;i<n;i++){r=x;break;}return r;}");
        BlockChecks.Compare("return CopyFirst<int>(n,n,7);", values, n => n > 0 ? n : 7,
            definitions: "T CopyFirst<T>(T x,int n,T y){var r=y;for(var i=0;i<n;i++){r=x;break;}return r;}");
        BlockChecks.Compare("return Value<int>(n,n,4);", values, n => n == 0 ? 4 : n,
            definitions: "T Value<T>(T x,int n,T y){var a=x;if(n>0){return a;}if(n==0){return y;}return Tail<T>(x,1);}" +
                         "T Tail<T>(T value,int n){var a=value;return a;}");

        // The template is separate from both the nominal record and its
        // consumer. A later call in the same file closes to a different T.
        SourceText library = new("namespace Choices; public " + Lookup, "Choices.gv");
        SourceText client = new("""
            namespace Client;
            import Choices;
            private record Frame { int offset; int line; }
            public int main(int n) {
                var rows = Append(Append(Frame[](), Frame(21,3)), Frame(48,4));
                var found = Pick(rows,n,Frame(-7,1/(n-n)));
                var value = Pick<int>(Append(int[](),4),n,3);
                return found.offset + value;
            }
            """, "Client.gv");
        var bytes = GiveModule.Create("Choices", [library]).Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var direct = new GivePackage([client, library]).Model;
        var loaded = new GivePackage([client], modules: [pin]).Model;
        Check(direct.Write().SequenceEqual(loaded.Write()), "source vs pinned template");
        foreach (var package in new[] { direct, loaded })
        {
            var runner = new EntryRunner(package.Link(["Client.main"], [])["Client.main"], (_, _) => throw new Exception());
            foreach (int n in values)
            {
                int expected = n switch { 0 => 25, 1 => 51, _ => -4 };
                Check(runner.Run([n]).Equals(expected) && runner.RunChecked([n]).Equals(expected), $"input {n}");
            }
        }
        Console.WriteLine($"PASS {checks} generic statement checks plus scalar and retained demand");
    }
}
