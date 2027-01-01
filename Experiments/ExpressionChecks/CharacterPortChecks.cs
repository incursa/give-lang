// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class CharacterPortChecks
{
    private const string Record = "private record char{int k;}";
    private const string Main = "Client.main";

    public static void Run()
    {
        // An inferred character is a scalar even when the source name 'char'
        // resolves to a record. The extra ports below exist only after lifting.
        Expect("int z=0;text s=\"a\";foreach(var c in s){z=z+(int)c;}return z;", 97);
        Expect("int z=0;foreach(var c in \"a🌈b\"[1..^1]){z+=(int)c;}return z;", 0x1F308);
        Expect("int z=0;foreach(var c in \"a\"){z+=1;}return z;", 1);
        Expect("int z=0;foreach(var c in \"a\"){if(c=='a'){return (int)c;}z+=1;}return z;", 97);
        Expect("var c='a';int z=0;for(int i=0;i<1;i++){z+=(int)c;}return z;", 97);
        Expect("var c='a';for(int i=0;i<1;i++){c='b';}return (int)c;", 98);
        Expect("var c='a';var f=(int i)=>(int)c;return f(n);", 97);
        Expect("var f=(int i)=>\"a\"[i];return (int)f(n);", 97);
        Expect("var c=char(7);int z=0;for(int i=0;i<1;i++){z+=c.k;}return z;", 7);
        Expect("int z=0;foreach(char c in Append(char[](),char(7))){z+=c.k;}return z;", 7);
        Expect("int z=0;foreach(text s in Append(text[](),\"🌈\")){foreach(var c in s){z+=(int)c;}}return z;",
            0x1F308);

        // An explicit type still denotes the lexical record, in either loop form.
        Reject("int z=0;foreach(char c in \"a\"){z+=1;}return z;");
        Reject("int z=0;foreach(char c in \"a\"){if(n==0){return 3;}z+=1;}return z;");
        Console.WriteLine("PASS retained character ports, scalar captures and nominal headers");
    }

    private static SourceText Source(string name, string function, string body) =>
        new($"namespace {name};{Record}public int {function}(int n){{{body}}}", name + ".gv");

    private static void Reject(string body)
    {
        var file = Source("Client", "main", body);
        int offset = file.Text.IndexOf("foreach(char", StringComparison.Ordinal) + "foreach(".Length;
        var binding = DataCompiler.BindGive(SyntaxTree.ParseGiveText(file));
        if (binding.Diagnostics is not [{ Code: "GV2034", Span: var span }] || span != new TextSpan(offset, 4))
            throw new Exception(body + "\n" + string.Join("\n", binding.Diagnostics));
        try { _ = new GivePackage([file], entries: [Main]); }
        catch (InvalidDataException e) when (e.Message.Contains("GV2034", StringComparison.Ordinal)) { return; }
        throw new Exception("Accepted a nominal item for a text cursor");
    }

    private static void Expect(string body, int wanted)
    {
        var local = Source("Client", "main", body);
        var lib = Source("Lib", "Inspect", body);
        SourceText client = new("namespace Client;import Lib;public int main(int n){return Inspect(n);}", "Client.gv");
        var wire = GiveModule.Create("Lib", [lib]).Write();
        var pin = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(local)));
        Scalar(pin.Link(SyntaxTree.ParseGiveText(client)));
        Retained(new GivePackage([local], entries: [Main]).Model.Write());
        var source = new GivePackage([client, lib], entries: [Main]).Model.Write();
        var sealedPlan = new GivePackage([client], modules: [pin], entries: [Main]).Model.Write();
        if (!source.SequenceEqual(sealedPlan)) throw new Exception("Changed linked plan: " + body);
        Retained(sealedPlan);

        void Check(object value)
        {
            if (!value.Equals(wanted)) throw new Exception($"Expected {wanted}, got {value}: {body}");
        }

        void Scalar(GiveBinding binding)
        {
            var plan = binding.Plan().Scalar ?? throw new Exception(body + "\n" + string.Join("\n", binding.Diagnostics));
            var replay = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
            Check(ScalarRunner.RunChecked(replay, 0));
            Check(ScalarRunner.Run(replay, 0));
        }

        void Retained(byte[] bytes)
        {
            var entry = EntryPackage.Read(bytes).Link([Main], [])[Main];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host"));
            Check(runner.RunChecked([0]));
            Check(runner.Run([0]));
        }
    }
}
