// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.MapExecution;

// A direct ordinary import plus a private helper used to bypass the
// representation check when linking a single scalar graph.
internal static class OrdinaryArgumentOwnerChecks
{
    private const string Id = "private E Id<E>(E value){return value;}";

    internal static void Run()
    {
        int checks = 0;
        foreach (var name in new[] { "Row", "byte", "char", "uint", "string" })
        {
            var data = new SourceText("namespace Kit;public record " + name + "{int v;}public " +
                name + " Make(int n){return " + name + "(n);}", "Kit.gv");
            var bytes = GiveModule.Create("Kit", [data]).Write();
            var kit = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));

            static SourceText Caller(string body) => new("namespace App;import Kit;" + body, "App.gv");
            void RetainedOnly(string body, string code)
            {
                var caller = Caller(body);
                var syntax = SyntaxTree.ParseGiveText(caller);
                void Reject(Func<object> action)
                {
                    try { _ = action(); }
                    catch (InvalidDataException ex) when (ex.Message.StartsWith("App.gv(", StringComparison.Ordinal) &&
                        ex.Message.Contains(code, StringComparison.Ordinal)) { checks++; return; }
                    throw new Exception("Accepted imported layout in " + body);
                }
                var direct = new GivePackage([data, caller], entries: ["App.main"]);
                var pinned = new GivePackage([caller], entries: ["App.main"], modules: [kit]);
                if (!direct.Model.Write().SequenceEqual(pinned.Model.Write()))
                    throw new Exception("Lost retained owner " + body);
                var model = Monad.Computation.EntryPackage.Read(pinned.Model.Write());
                var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"],
                    (_, _) => throw new Exception("Unexpected host call."));
                if (!runner.RunChecked([7]).Equals(7) || !runner.Run([7]).Equals(7))
                    throw new Exception("Wrong retained projection " + body);
                checks += 2;
                // Preserve each scalar refusal, including dormant declarations.
                Reject(() => kit.Link(syntax));
                Reject(() => GiveModule.Link(syntax, [kit]));
                Reject(() => kit.LinkWithImports(syntax, [], new()));
            }
            string call = "Id<" + name + ">(Make(n)).v";
            RetainedOnly(Id + "public int main(int n){return " + call + ";}", "GV2084");
            RetainedOnly(Id + "private int Unused(int n){return " + call + ";}public int main(int n){return n;}", "GV2084");
            RetainedOnly("private record Holder<E>{E x;}public int main(int n){return Holder<" +
                name + ">(Make(n)).x.v;}", "GV2084");
            RetainedOnly("private record Wrapper{" + name + " x;}public int main(int n){return Wrapper(Make(n)).x.v;}", "GV4004");

            foreach (string body in new[] { Id + "public int main(int n){return Id(Make(n).v);}",
                         Id + "public int main(int n){return Id<int>(Make(n).v);}",
                         "private int Project(" + name + " item){return item.v;}public int main(int n){return Project(Make(n));}" })
            {
                var caller = Caller(body);
                var direct = new GivePackage([data, caller]);
                var pinned = new GivePackage([caller], modules: [kit]);
                if (!direct.Model.Write().SequenceEqual(pinned.Model.Write())) throw new Exception("Changed package.");
                var plan = kit.Link(SyntaxTree.ParseGiveText(caller)).Plan().Scalar ?? throw new Exception(body);
                var runner = new EntryRunner(pinned.Model.Link(["App.main"], [])["App.main"],
                    (_, _) => throw new Exception("Unexpected host call."));
                if (!runner.RunChecked([7]).Equals(7) || !runner.Run([7]).Equals(7) ||
                    !ScalarRunner.RunChecked(plan, 7).Equals(7) || !ScalarRunner.Run(plan, 7).Equals(7))
                    throw new Exception("Lost ordinary projection " + body);
                checks++;
            }
        }
        Console.WriteLine($"PASS {checks} ordinary record argument ownership checks");
    }
}
