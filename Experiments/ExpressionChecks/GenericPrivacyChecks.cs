// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GenericPrivacyChecks
{
    private const string Type = "namespace Data;public record Table<T>{private int[] keys;private T[] values;}";
    private const string Operations = "namespace Data;" +
        "public Table<T> Pack<T>(int key,T[] values){return Table<T>(Append(int[](),key),values);}" +
        "public int KeyAt<T>(Table<T> table,int i){return table.keys[i];}" +
        "public T ValueAt<T>(Table<T> table,int i){return table.values[i];}";

    public static void Run()
    {
        int checks = 0;
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText File(string name, string source) => new(source, name + ".gv");
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }
        void Refuse(Action action, string marker, string label)
        {
            try { action(); }
            catch (InvalidDataException error) when (error.Message.Contains(marker, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Accepted " + label);
        }
        var owner = File("Data", Type + Operations["namespace Data;".Length..]);
        var module = GiveModule.Create("Data", [owner]);
        byte[] bytes = module.Write();
        Check(JsonDocument.Parse(bytes).RootElement.GetProperty("schema").GetString() == "give.module.v29",
            "Fixed field source version");
        module = GiveModule.Read(bytes, Hash(bytes));

        void Compare(string source, Func<int, int> expected)
        {
            var app = File("App", "namespace App;import Data;" + source);
            byte[] direct = new GivePackage([app, owner], entries: ["App.main"]).Model.Write();
            byte[] pinned = new GivePackage([app], modules: [module], entries: ["App.main"]).Model.Write();
            Check(direct.SequenceEqual(pinned), "Source/pin bytes changed: " + source);
            var bound = GiveModule.Link(SyntaxTree.ParseGiveText(app), [module]).Plan();
            var scalar = bound.Scalar ?? throw new Exception(string.Join("\n", bound.Diagnostics));
            var directRunner = new EntryRunner(EntryPackage.Read(direct).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            var pinnedRunner = new EntryRunner(EntryPackage.Read(pinned).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            foreach (int n in new[] { 0, 7 })
            {
                int answer = expected(n);
                var options = new IterationOptions(0, _ => throw new Exception("Unexpected loop visit"));
                Check(Equals(ScalarRunner.RunChecked(scalar, n, default, options), answer), "scalar checked");
                Check(Equals(ScalarRunner.Run(scalar, n, default, options), answer), "scalar guided");
                Check(Equals(directRunner.RunChecked([n], default, options), answer), "source checked");
                Check(Equals(directRunner.Run([n], default, options), answer), "source guided");
                Check(Equals(pinnedRunner.RunChecked([n], default, options), answer), "pinned checked");
                Check(Equals(pinnedRunner.Run([n], default, options), answer), "pinned guided");
            }
        }
        Compare("private int keys(int n){return 100;}private int values(int n){return 200;}" +
            "private record T{int x;}public int main(int n){var row=Pack<int>(n," +
            "Append(int[](),n+2));return KeyAt<int>(row,0)+ValueAt<int>(row,0);}", n => 2*n+2);
        Compare("private record Row{int x;}public int main(int n){var row=Pack<Row>(n," +
            "Append(Row[](),Row(n+2)));return KeyAt<Row>(row,0)+ValueAt<Row>(row,0).x;}", n => 2*n+2);

        void RejectClient(string body, string label)
        {
            var app = File(label, "namespace App;import Data;public int main(int n){" + body + "}");
            Refuse(() => new GivePackage([app], modules: [module], entries: ["App.main"]),
                "GV2090", label + " retained");
            var bound = GiveModule.Link(SyntaxTree.ParseGiveText(app), [module]).Plan();
            Check(bound.Scalar == null && bound.Diagnostics.Any(d => d.Code == "GV2090"), label + " scalar");
        }
        RejectClient("var row=Pack<int>(n,Append(int[](),n));return row.keys[0];",
            "private keys");
        RejectClient("var row=Pack<int>(n,Append(int[](),n));return row.values[0];",
            "private values");
        RejectClient("return KeyAt<int>(Table<int>(Append(int[](),n),Append(int[](),n)),0);",
            "private constructor");
        var peer = File("Peer", "namespace Peer;import Data;public int Sneak(int n){" +
            "var row=Pack<int>(n,Append(int[](),n));return row.keys[0];}");
        Refuse(() => GiveModule.CreateWithImports("Peer", [peer], [module], new()),
            "GV2090", "foreign module reads private key");

        var opened = File("Data", owner.Text.Replace("private int[] keys;", "int[] keys;",
            StringComparison.Ordinal));
        var openModule = GiveModule.Create("Data", [opened]);
        Check(Hash(openModule.Write()) != Hash(bytes), "Visibility edit reused old module identity");
        var keyClient = File("OpenKey", "namespace App;import Data;public int main(int n){" +
            "var row=Pack<int>(n,Append(int[](),n));return row.keys[0];}");
        var openPackage = new GivePackage([keyClient], modules: [openModule], entries: ["App.main"]);
        var openRunner = new EntryRunner(openPackage.Model.Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        Check(Equals(openRunner.RunChecked([7]), 7), "Edited public key inaccessible");
        Refuse(() => new GivePackage([keyClient], modules: [module], entries: ["App.main"]),
            "GV2090", "old private key acquired edited visibility");

        var stale = GiveModule.Create("Data", [File("Data", owner.Text + "// changed\n")]);
        Refuse(() => GiveModule.Read(stale.Write(), Hash(bytes)), "pin", "stale owner pin");
        var dormant = GiveModule.Create("Data", [File("Idle", Type.Replace("public record", "private record",
            StringComparison.Ordinal) + "public int Ping(){return 1;}")]);
        Check(JsonDocument.Parse(dormant.Write()).RootElement.GetProperty("schema").GetString() == "give.module.v29",
            "Dormant fixed-field declaration lost source version");
        Console.WriteLine($"PASS {checks} unary generic privacy checks");
    }
}
