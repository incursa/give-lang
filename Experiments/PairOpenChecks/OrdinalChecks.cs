// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class OrdinalChecks
{
    public static int Run()
    {
        int checks = 0;
        var library = new SourceText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FrozenDictionary.gv")), "FrozenDictionary.gv");
        var wire = GiveModule.Create("FrozenCollections", [library]).Write();
        var pin = Convert.ToHexStringLower(SHA256.HashData(wire));
        var module = GiveModule.Read(wire, pin);
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }
        void Reject(Action action, string diagnostic)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(diagnostic, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception("Expected " + diagnostic);
        }
        static SourceText Client(string body) => new("namespace Client; import FrozenCollections; " + body, "Client.gv");
        object Run(EntryPackage model, string entry, int input, bool guided)
        {
            var linked = model.Link(["Client." + entry], [])["Client." + entry];
            var runner = new EntryRunner(linked, (_, _) => throw new Exception("Unexpected host"));
            return guided ? runner.Run([input]) : runner.RunChecked([input]);
        }
        var app = Client("""
            public int Main(int n) {
                var d=AddFrozen<char,int>(StartFrozen<char,int>(),'a',n);
                var e=Freeze<char,int>(d);
                return FrozenGetOr<char,int>(e,'a',-1);
            }
            public int Miss(int n) {
                var d=Freeze<int,int>(AddFrozen<int,int>(StartFrozen<int,int>(),n,17));
                return FrozenGetOr<int,int>(d,n+1,-1);
            }
            """);
        var direct = new GivePackage([app, library]).Model;
        var sealedModel = new GivePackage([app], modules: [module]).Model;
        Check(direct.Write().SequenceEqual(sealedModel.Write()), "Direct and pinned models differ");
        Check(EntryPackage.Read(sealedModel.Write()).Write().SequenceEqual(sealedModel.Write()), "Model round trip");
        foreach (var model in new[] { direct, sealedModel })
        foreach (bool guided in new[] { false, true })
        {
            Check(Equals(Run(model, "Main", 31, guided), 31), "Frozen char key lookup");
            Check(Equals(Run(model, "Miss", 31, guided), -1), "Frozen int key miss");
        }
        var castWide = Client("public int Main(int n){var d=StartFrozen<uint,int>();return FrozenFind<uint,int>(d,(uint)n);}");
        Reject(() => _ = new GivePackage([castWide, library]), "GV2091");
        Reject(() => _ = new GivePackage([castWide], modules: [module]), "GV2091");
        var tooWide = Client("public int Main(int n){return FrozenSize<uint,int>(StartFrozen<uint,int>());}");
        Check(new GivePackage([tooWide], modules: [module]).Model != null, "Unused ordinal obligation was forced");
        var invalidOpen = new SourceText(library.Text +
            "\npublic int Bad<K,V>(FrozenDictionary<K,V> d,K key){return (int)d.keys;}\n", "FrozenDictionary.gv");
        Reject(() => _ = GiveModule.Create("FrozenCollections", [invalidOpen]), "GV2082");
        var changed = new SourceText(library.Text.Replace("return d.offsets[code - d.low] - 1;",
            "return d.offsets[code - d.low];", StringComparison.Ordinal), "FrozenDictionary.gv");
        var changedWire = GiveModule.Create("FrozenCollections", [changed]).Write();
        Check(!changedWire.SequenceEqual(wire), "Changed ordinal lookup kept stale module bytes");
        Reject(() => _ = GiveModule.Read(changedWire, pin), "pin");
        // Test both bounds on the chosen representation. 129 keys let
        // width 257 satisfy the density rule and violate only the hard cap.
        var boundary = Client("""
            private FrozenDictionary<int,int> Build(int n, int last) {
                var d = StartFrozen<int,int>();
                for (var i = 0; i < n; i++) { d = AddFrozen<int,int>(d,i,i); }
                return Freeze<int,int>(AddFrozen<int,int>(d,last,500));
            }
            private const FrozenDictionary<int,int> Exact = Build(127,255);
            private const FrozenDictionary<int,int> Wide = Build(128,256);
            private const FrozenDictionary<int,int> Thin = Build(1,4);
            public int At(int n) { return FrozenGetOr<int,int>(Exact,n,-1); }
            public int Over(int n) { return FrozenGetOr<int,int>(Wide,n,-1); }
            public int Few(int n) { return FrozenGetOr<int,int>(Thin,n,-1); }
            """);
        var bySource = new GivePackage([boundary, library]).Model.Write();
        Check(bySource.SequenceEqual(new GivePackage([boundary], modules: [module]).Model.Write()), "Cap parity");
        var imported = EntryPackage.Read(bySource);
        var services = imported.Link(imported.Exports, []);
        foreach (var (name, n, limit, expected) in new (string, int, long, int?)[]
        {
            ("At", 255, 0, 500), ("At", 126, 0, 126), ("At", 127, 0, -1),
            // 129 sparse keys select 259 hash slots. All keys here map
            // directly to distinct buckets, including the missing 255.
            ("Over", 256, 0, null), ("Over", 255, 0, null), ("Over", 127, 1, 127),
            ("Over", 256, 1, 500), ("Over", 255, 1, -1), ("Few", 4, 0, null), ("Few", 4, 2, 500)
        })
        foreach (bool guided in new[] { false, true })
        {
            var runner = new EntryRunner(services["Client." + name], (_, _) => throw new Exception("Unexpected host"));
            try
            {
                object result = guided ? runner.Run([n], default, new(limit)) :
                    runner.RunChecked([n], default, new(limit));
                Check(expected.HasValue && Equals(result, expected.Value), $"{name}({n}) under {limit} visits");
            }
            catch (IterationLimitException) when (!expected.HasValue) { checks++; }
        }

        // This helper converts its second variable. A record may still
        // occupy the first position through an otherwise unused argument.
        var conversions = new SourceText("""
            namespace Mapping;
            public int Ordinal<K,V>(K unused,V item){return (int)item;}
            public int Relay<A,B>(A x,B y){return Ordinal<A,B>(x,y);}
            """, "Mapping.gv");
        foreach (string kind in new[] { "sbyte", "byte", "short", "ushort", "bit", "char", "int",
                 "uint", "long", "ulong", "bool", "string", "bytes", "lines", "Row" })
        {
            string value = kind switch
            {
                "bool" => "true", "string" => "\"1\"", "bytes" => "Utf8(\"1\")",
                "lines" => "Lines(\"1\")", "Row" => "Row(1)", _ => $"({kind})1"
            };
            var use = new SourceText("namespace Client;import Mapping;private record Row{int n;}" +
                $"public int Main(int n){{return Relay<Row,{kind}>(Row(n),{value});}}", "Client.gv");
            if (kind is "uint" or "long" or "ulong" or "bool" or "string" or "bytes" or "lines" or "Row")
                Reject(() => _ = new GivePackage([conversions, use]), "GV2091");
            else
            {
                var model = new GivePackage([conversions, use]).Model;
                foreach (bool guided in new[] { false, true })
                    Check(Equals(Run(model, "Main", -9, guided), 1), "Conversion of " + kind);
            }
        }
        return checks;
    }
}
