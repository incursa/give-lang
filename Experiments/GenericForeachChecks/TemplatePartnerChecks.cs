// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TemplatePartnerChecks
{
    public static void Run()
    {
        const string series = """
            public record Series<T>{T[] values;}
            public Series<T> Start<T>(){return Series<T>(T[]());}
            public Series<T> Push<T>(Series<T> xs,T value){return Series<T>(Append(xs.values,value));}
            public T Read<T>(Series<T> xs,int n,T fallback){return if(n<0){fallback}else{if(n<Count(xs.values)){xs.values[n]}else{fallback}};}
            """;
        const string partner = """
            private bool Valid(int n){return n>0;}
            public record Ticket{int amount;requires Valid;}
            public Ticket Issue(int n){return Ticket(n);}
            public int Value(Ticket x){return x.amount;}
            """;
        const string imports = "import Store;import Tickets;";
        const string main = "public int main(int n){return Read<int>(Push<int>(Start<int>(),Value(Issue(n))),0,0);}";
        const string idle = "public int main(int n){return n;}";
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText File(string name, string body) => new($"namespace {name};" + body, name + ".gv");
        static SyntaxTree Tree(string body) => SyntaxTree.ParseGiveText(File("App", body));
        GiveModule Load(string name, string body)
        {
            var wire = GiveModule.Create(name, [File(name, body)]).Write();
            var module = GiveModule.Read(wire, Pin(wire));
            Check(module.Write().SequenceEqual(wire), "Pin round trip.");
            return module;
        }
        static ScalarPlan Plan(GiveBinding binding)
        {
            var analysis = binding.Plan();
            return analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
        }
        ScalarPlan Expect(string body, ImmutableArray<GiveModule> modules, int expected)
        {
            var source = File("App", body);
            var tree = SyntaxTree.ParseGiveText(source);
            var package = new GivePackage([source], modules: modules);
            var entry = new EntryRunner(package.Model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception());
            Check(entry.RunChecked([7]).Equals(expected), "Package disagrees.");
            var model = Plan(GiveModule.Link(tree, modules)).Write();
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(model));
            Check(ScalarRunner.RunChecked(plan, 7).Equals(expected) && ScalarRunner.Run(plan, 7).Equals(expected), body);
            Check(model == Plan(GiveModule.Link(package.SourceTree(source.Path)!, [.. modules.Reverse()])).Write(), "Order changed layout.");
            foreach (var module in modules)
                Check(model == Plan(module.LinkWithImports(tree, [.. modules.Where(m => m != module)], new())).Write(),
                    "Direct link changed layout.");
            return plan;
        }
        void Invalid(string body, ImmutableArray<GiveModule> modules, string reason)
        {
            string diagnostic;
            try { diagnostic = string.Join("\n", GiveModule.Link(Tree(body), modules).Diagnostics.Select(d => d.Code)); }
            catch (InvalidDataException error) { diagnostic = error.Message; }
            Check(diagnostic.Contains(reason, StringComparison.Ordinal), $"Expected {reason} for {body}, got {diagnostic}.");
        }

        var store = Load("Store", series);
        // Both digests were generated before record partners could be linked.
        var original = Load("Tickets", "public record Ticket{int amount;}public Ticket Issue(int n){return Ticket(n);}public int Value(Ticket x){return x.amount;}");
        Check(Pin(store.Write()) == "22e63b370ed6afa5062c6d46612cbdcfed03cbd5d00b26c04352798ee10898d4", "Changed Series pin.");
        Check(Pin(original.Write()) == "e6eb3ecd8bc2a4d330bf29b1ebb784f0f8540a848689263a2d57b4a5eff0cc79", "Changed record pin.");
        Expect(imports + main, [store, original], 7);
        var tickets = Load("Tickets", partner);
        var checkedPlan = Expect(imports + "private bool Valid(int n){return true;}" + main, [store, tickets], 7);
        try { ScalarRunner.Run(checkedPlan, 0); throw new Exception("Lost the defining validator."); }
        catch (ContractException) { checks++; }
        Expect(imports + """
            private record Row{int x;}
            public int main(int n){
                var x=Issue(n);
                var ys=Push<Row>(Start<Row>(),Row(Value(x)));
                return Read<Row>(ys,0,Row(0)).x;
            }
            """, [store, tickets], 7);
        var identity = Load("Store", "public T Id<T>(T x){return x;}");
        Expect(imports + "public int main(int n){return Id<int>(Value(Issue(n)));}", [identity, tickets], 7);
        Invalid(imports + "public int main(int n){return Value(Id<Ticket>(Issue(n)));}", [identity, tickets], "GV2084");
        Invalid(imports + "private int Bad(Ticket x){return Value(Id<Ticket>(x));}" + idle, [identity, tickets], "GV2084");
        Invalid(imports + "private record Box{Ticket x;}" + idle, [identity, tickets], "GV4004");
        Invalid(imports + "private int Bad(Series<Ticket> xs){return 0;}" + idle, [store, tickets], "GV2084");
        Invalid(imports + "private int Bad(Ticket[] xs){return 0;}" + idle, [store, tickets], "GV2084");
        Invalid(imports + "public int main(int n){var xs=Ticket[]();return n;}", [store, tickets], "GV2084");
        Invalid(imports + "public int main(int n){var xs=Start<Ticket>();return n;}", [store, tickets], "GV2084");
        Invalid(imports + "private record Ticket{int x;}" + idle, [store, tickets], "Ambiguous");
        var pair = Load("Store", "public X Pick<X,Y>(X x,Y y){return x;}");
        Invalid(imports + "public int main(int n){return Pick<int, /*...*/ Ticket>(n,Issue(n));}", [pair, tickets], "GV2084");
        Invalid(imports + "public int main(int n){return Value(Pick<Ticket,int>(Issue(n),n));}", [pair, tickets], "GV2084");
        // No stored arrays anywhere. Both the type arguments on invocations
        // and the closed signatures on dormant helpers still need an owner.
        var box = Load("Store", "public record Box<T>{T value;}public T Unbox<T>(Box<T> v){return v.value;}");
        Invalid(imports + "private int Bad(Box<Ticket> b){return 0;}" + idle, [box, tickets], "GV2084");
        Invalid(imports + "private int Bad(){Box<Ticket> b=Box<Ticket>(Issue(1));return 0;}" + idle, [box, tickets], "GV2084");
        Invalid(imports + "private int Bad(){var b=Box<Box<Ticket>>(Box<Ticket>(Issue(1)));return 0;}" + idle,
            [box, tickets], "GV2084");
        Expect(imports + "public int main(int n){return Unbox<int>(Box<int>(Value(Issue(n))));}", [box, tickets], 7);

        // Hidden records stay local even when a spelling collides with a
        // caller declaration or with the first fresh relocation label.
        var hidden = Load("Tickets", """
            private record Ticket{int amount;}
            private Ticket Issue(int n){return Ticket(n+1);}
            public int Value(int n){return Issue(n).amount;}
            """);
        var fresh = Load("Store", "public T GivePrivate1<T>(T x){return x;}public T Id<T>(T x){return x;}");
        Expect(imports + "public int main(int n){return Id<int>(Value(n));}", [fresh, hidden], 8);
        Expect(imports + "private record Ticket{int x;}public int main(int n){return Id<Ticket>(Ticket(Value(n))).x;}",
            [identity, hidden], 8);
        Invalid(imports + "public int main(int n){return Id<Ticket>(Ticket(n)).amount;}", [identity, hidden], "GV2084");
        Invalid(imports + "public int main(int n){return Id<GivePrivate1>(GivePrivate1(n)).amount;}", [identity, hidden], "GV2084");
        Invalid(imports + "public int main(int n){return Issue(n).amount;}", [identity, hidden], "MS5106");
        Invalid(imports + "public int main(int n){return Id<int>(Value(Issue(n)));}", [identity, hidden], "MS5106");

        foreach (string name in new[] { "T", "string", "uint" })
        {
            var renamed = Load("Tickets", partner.Replace("Ticket", name));
            Expect(imports + main, [store, renamed], 7);
            Invalid(imports + $"public int main(int n){{return Value(Id<{name}>(Issue(n)));}}", [identity, renamed], "GV2084");
        }

        // A prior package tree grants no access to a superseded implementation.
        var app = File("App", imports + main);
        var prior = new GivePackage([app], modules: [store, original]).SourceTree(app.Path)!;
        var changed = Load("Tickets", partner.Replace("x.amount", "x.amount+2"));
        Check(ScalarRunner.Run(Plan(GiveModule.Link(prior, [store, changed])), 7) is 9, "Stale accessor.");
        Check(ScalarRunner.Run(Plan(GiveModule.Link(prior, [store, original])), 7) is 7, "Contaminated snapshot.");
        try { GiveModule.Read(changed.Write(), Pin(original.Write())); throw new Exception("Stale digest."); }
        catch (InvalidDataException) { checks++; }

        var contract = Load("Tickets", "private shape Payload{int data;}" + partner);
        Invalid(imports + main, [store, contract], "package");
        Expect(imports + "private record TicketItem{int x;}public int main(int n){return Id<TicketItem>(TicketItem(Value(Issue(n)))).x;}",
            [identity, tickets], 7);
        var localTemplate = imports + "private U Local<U>(U x){return x;}public int main(int n){return Value(Local<Ticket>(Issue(n)));}";
        Invalid(localTemplate, [identity, tickets], "GV2084");
        var privateStorage = Load("Tickets", partner + "private int Extra(){return Count(int[]());}");
        var privateTemplate = Load("Tickets", partner + "private U Echo<U>(U x){return x;}");
        Invalid(imports + main, [store, privateStorage], "package");
        Expect(imports + main, [store, privateTemplate], 7);
        Invalid("import Store;" + idle, [store, tickets], "one import");
        Invalid(imports + idle, [store, tickets, tickets], "distinct");
        // A retained reader may import a template. Even a dormant read
        // declaration still disqualifies the file as a pure scalar main.
        const string reader = imports + "read int External();" + idle;
        var retained = new GivePackage([File("App", reader)], modules: [store, tickets]);
        var link = retained.Model.Link(["App.main"], [])["App.main"];
        var unused = new EntryRunner(link, (_, _) => throw new Exception("Unused hook was invoked."));
        Check(unused.Run([7]).Equals(7) && unused.RunChecked([7]).Equals(7), "Dormant hook changed result.");
        Invalid(reader, [store, tickets], "pure public main");
        Invalid(imports + "ordered log int External();" + idle, [store, tickets], "GV2085");
        Invalid(imports + idle, [store, Load("Tickets", "public record Series{int x;}")], "Ambiguous");
        var via = GiveModule.CreateWithImports("Via", [File("Via", "import Tickets;public int Tax(int n){return Value(Issue(n));}")],
            [tickets], new());
        Expect(imports + "import Via;" + main.Replace("Value(Issue(n))", "Tax(n)"), [store, via, tickets], 7);
        var indirect = Tree("import Store;import Via;" + main.Replace("Value(Issue(n))", "Tax(n)"));
        var tax = Plan(via.LinkWithImports(indirect, [store, tickets], new()));
        Check(ScalarRunner.Run(tax, 7).Equals(7), "Transitively owned record changed value.");
        try { ScalarRunner.RunChecked(tax, 0); throw new Exception("Lost the indirect validator."); }
        catch (ContractException) { checks++; }
        Invalid("import Store;import Via;" + main, [store, via, tickets], "MS5106");
        // The generic library is hidden from App. The type arguments in
        // each closed use belong to the wrapper, including forwarded calls.
        void Indirect(string library, string declarations, string expression, int expected)
        {
            var data = Load("Data", library);
            var wrapper = GiveModule.CreateWithImports("Wrap", [File("Wrap", "import Data;" + declarations +
                "public int Go(int n){return " + expression + ";}")], [data], new());
            var app = File("App", "import Wrap;private record string{int x;}private record byte{int x;}" +
                "private record Row{int y;}public int main(int n){return Go(n);}");
            var tree = SyntaxTree.ParseGiveText(app);
            var package = new GivePackage([app], modules: [wrapper, data]);
            var entry = new EntryRunner(package.Model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception());
            Check(entry.RunChecked([7]).Equals(expected), expression);
            var linked = Plan(wrapper.LinkWithImports(tree, [data], new()));
            Check(ScalarRunner.RunChecked(linked, 7).Equals(expected), expression);
            Check(ScalarRunner.Run(linked, 7).Equals(expected), expression);
            Check(linked.Write() == Plan(GiveModule.Link(tree, [data, wrapper])).Write(), expression);
        }
        const string row = "private record Row{int x;}";
        const string boxSource = "public record Box<T>{T item;}public T Unbox<T>(Box<T> x){return x.item;}";
        const string pick = "public Y Pick<X,Y>(X x,Y y){return y;}";
        Indirect("public T[] Empty<T>(){return T[]();}", row, "n+Count(Empty<Row>())", 7);
        Indirect(series, row, "Read<Row>(Push<Row>(Start<Row>(),Row(n)),0,Row(0)).x", 7);
        Indirect(pick, row, "Pick<int, /* value */ Row>(0,Row(n)).x", 7);
        Indirect(boxSource, "", "Unbox<byte>(Box<byte>((byte)n))", 7);
        Indirect(boxSource, "", "Length(Unbox<string>(Box<string>(\"abcdefg\")))", 7);
        Indirect(pick, "", "Length(Pick<int,string>(n,\"abcdefg\"))", 7);
        Console.WriteLine($"PASS {checks} standalone template partners");
    }
}
