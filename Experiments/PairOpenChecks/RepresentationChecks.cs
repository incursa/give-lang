// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class RepresentationChecks
{
    public static int Run()
    {
        int checks = 0;
        var source = new SourceText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Dictionary.gv")), "Dictionary.gv");
        byte[] wire = GiveModule.Create("Collections", [source]).Write();
        string pin = Convert.ToHexStringLower(SHA256.HashData(wire));
        var module = GiveModule.Read(wire, pin);
        void Verify(bool success, string detail)
        {
            if (!success) throw new Exception(detail);
            checks++;
        }
        void Reject(string client, string code)
        {
            foreach (bool sealedModule in new[] { false, true })
            {
                try
                {
                    _ = sealedModule ? new GivePackage([Client(client)], modules: [module]) :
                        new GivePackage([Client(client), source]);
                }
                catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
                {
                    checks++;
                    continue;
                }
                throw new Exception($"Expected {code} in {(sealedModule ? "sealed" : "direct")} client {client}");
            }
        }
        static SourceText Client(string body) => new("namespace Client; import Collections; " + body, "Client.gv");
        object Run(EntryPackage package, string name, object value, bool guided)
        {
            var entry = package.Link(["Client." + name], [])["Client." + name];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host"));
            return guided ? runner.Run([value]) : runner.RunChecked([value]);
        }
        var app = Client("""
            private const Dictionary<char,int> Seed=Add<char,int>(Empty<char,int>(),'a',7);
            public int Main(int n){return GetOr<char,int>(Add<char,int>(Seed,'b',n),'b',-1);}
            public int SizeNow(int n){return Size<char,int>(Seed);}
            public int Miss(int n){return GetOr<char,int>(Seed,'z',n);}
            public int KeyCode(int n){return if(KeyAt<char,int>(Seed,0)=='a'){1}else{0};}
            public int Change(int n){return ValueAt<char,int>(Replace<char,int>(Seed,'a',n),0);}
            public int Duplicate(int n){return Size<char,int>(Add<char,int>(Seed,'a',n));}
            public int MissingReplace(int n){return Size<char,int>(Replace<char,int>(Seed,'z',n));}
            """);
        var direct = new GivePackage([app, source]).Model;
        var sealedPlan = new GivePackage([app], modules: [module]).Model;
        Verify(direct.Write().SequenceEqual(sealedPlan.Write()), "Direct and pinned package differ");
        var restored = EntryPackage.Read(sealedPlan.Write());
        Verify(restored.Write().SequenceEqual(sealedPlan.Write()), "Pinned package round trip");
        foreach (var (entry, input, expected) in new[] { ("Main",3,3), ("SizeNow",0,1), ("Miss",4,4),
            ("KeyCode",0,1), ("Change",12,12) })
        foreach (bool guided in new[] { false, true })
        foreach (var model in new[] { direct, restored })
            Verify(Equals(Run(model,entry,input,guided),expected), entry + " checked/guided result");
        foreach (string entry in new[] { "Duplicate", "MissingReplace" })
        foreach (var model in new[] { direct, restored })
        foreach (bool guided in new[] { false, true })
        {
            try { _ = Run(model, entry, 3, guided); }
            catch (ContractException) { checks++; continue; }
            throw new Exception(entry + " accepted an invalid dictionary operation");
        }
        Reject("public int Main(int n){var d=Empty<char,int>();return Count(d.keys);}", "GV2090");
        Reject("public int Main(int n){var d=Empty<char,int>();return Count(d.values);}", "GV2090");
        Reject("public int Main(int n){var d=Empty<char,int>();return Count(d.keys)+n;}", "GV2090");
        Reject("private int Spy(int n){var d=Empty<char,int>();return Count(d.keys);} public int Main(int n){return n;}", "GV2090");
        Reject("public int Main(int n){var d=Dictionary<char,int>(char[](),int[]());return n;}", "GV2090");
        Reject("private Dictionary<char,int> Get(){return Empty<char,int>();}public int Main(int n){return Count(Get().keys);}", "GV2090");
        Reject("private int Spy(char key){return Count(Empty<char,int>().keys);}public int Main(int n){return n;}", "GV2090");
        Reject("private int Spy<K,V>(Dictionary<K,V> d){return Count(d.keys);}public int Main(int n){return n;}", "GV2090");
        Reject("public int Main(int n){var d=Empty<char,int>();return Array_char(Utf8(\"x\")).c0[0]+n;}", "MS5106");
        Reject("private record Key{int n;}public int Main(int n){var d=Add<Key,int>(Empty<Key,int>(),Key(n),1);return Size<Key,int>(d);}", "GV2089");
        Reject("private record Dictionary<K,V>{K[] keys; V[] values;}public int Main(int n){return n;}", "GV2086");
        var nested = Client("""
            private record Item {int cost; int spare; requires Positive;}
            private bool Positive(int cost,int spare){return cost>0;}
            public int Price(int n){
                var d=Add<char,Item>(Empty<char,Item>(),'a',Item(n,1/0));
                return GetOr<char,Item>(d,'a',Item(1,0)).cost;
            }
            """);
        foreach (var model in new[] { new GivePackage([nested, source]).Model,
            new GivePackage([nested], modules: [module]).Model })
        foreach (bool guided in new[] { false, true })
        {
            Verify(Equals(Run(model, "Price", 2, guided), 2), "Nested record demand");
            try { _ = Run(model, "Price", 0, guided); }
            catch (ContractException) { checks++; continue; }
            throw new Exception("Nested validator disappeared");
        }
        var wrong = new SourceText(source.Text.Replace("d.keys[i] == key", "d.keys[i] != key"), "Dictionary.gv");
        byte[] changed = GiveModule.Create("Collections", [wrong]).Write();
        Verify(!changed.SequenceEqual(wire), "Changed key comparison kept stale pin");
        try { _ = GiveModule.Read(changed, pin); throw new Exception("Accepted old pin on changed module"); }
        catch (InvalidDataException) { checks++; }
        var invalid = new SourceText(source.Text + "\npublic bool Wrong<K,V>(K a,V b){return a==b;}\n", "Dictionary.gv");
        try { _ = GiveModule.Create("Collections", [invalid]); throw new Exception("Accepted invalid dormant open helper"); }
        catch (InvalidDataException ex) when (ex.Message.Contains("GV2082", StringComparison.Ordinal)) { checks++; }
        try { _ = GiveModule.Read(wire, new string('0', 64)); throw new Exception("Accepted forged module pin"); }
        catch (InvalidDataException) { checks++; }
        return checks;
    }
}
