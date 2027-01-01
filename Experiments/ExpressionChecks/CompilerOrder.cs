// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Change only the spelling of a single producer. Check against an independent
// result, since a pair of compilers can agree on the same wrong answer.
internal static partial class CompilerOrder
{
    private const string Types = """
        namespace Walk;
        record Item { int value; int spare; }
        record Pair { Item part; }
        Item Make(int n) { return Item(n, 1/0); }
        int Echo(int x) { return x; }
        int Missing() { return -10; }
        int ErrorCode(int code) { return -77; }
        int AddStep(int state, int delta) { return state + delta; }
        """;

    private static SyntaxTree Parse(string source) => SyntaxTree.ParseGiveText(new SourceText(source, "Walk.gv"));

    private static ScalarPlan Plan(SyntaxTree tree)
    {
        var result = DataCompiler.AnalyzeGive(tree);
        if (result.Scalar == null || !result.Diagnostics.IsEmpty)
            throw new Exception(tree.SourceText.Text + "\n" + string.Join("\n", result.Diagnostics.Select(tree.SourceText.Format)));
        Coverage.Observe(tree);
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
    }

    private static void Expect(Func<object> evaluate, object expected, string description)
    {
        object result;
        try { result = evaluate(); }
        catch (Exception ex) when (expected is Type type && ex.GetType() == type) { return; }
        if (!Equals(result, expected)) throw new Exception($"{description}: expected {expected}, saw {result}");
    }

    private static IEnumerable<(string Setup, string Value)> Spellings(string producer)
    {
        yield return ("", producer);
        yield return ("", "((" + producer + "))");
        yield return ("var saved = " + producer + ";", "saved");
    }

    private static void Positions()
    {
        (string Body, Func<int, object> Oracle)[] uses = [
            ("return @;", n => n),
            ("var a=0; { a=@; } return a;", n => n),
            ("return Echo(@);", n => n),
            ("return Item(@, 1/0).value;", n => n),
            ("return Offer.Amount(@) switch {Amount(v)=>v, Absent()=>1/0};", n => n),
            ("return Offer.Absent() switch {Amount(v)=>1/0, Absent()=>@};", n => n),
            ("return Offer.Amount(n) switch {Amount(v)=>Make(@), Absent()=>Make(1/0)}.value;", n => n),
            ("return if (@ == 0) { 3 } else { 7 };", n => n==0 ? 3 : 7),
            ("return if (0 < @) { 7 } else { 3 };", n => n==0 ? 3 : 7),
            ("return if (false) { 1/0 } else { @ };", n => n),
            ("return Require(@, 7);", n => n==0 ? typeof(ContractException) : 7),
            ("return Require(true, @);", n => n),
            ("return Recover(12 / @, -2);", n => n==0 ? -2 : 12/n),
            ("return Recover(1/0, @);", n => n),
            ("return Resolve(Optional(@, 12/n), Echo, Missing);", n => n==0 ? -10 : 12/n),
            ("return Resolve(Optional(true, @), Echo, Missing);", n => n),
            ("return Resolve(Attempt(12/@), Echo, ErrorCode);", n => n==0 ? -77 : 12/n),
            ("return Utf8(\"abc\")[@];", n => 97+n),
            ("return ByteCount(Utf8(\"abc\")[@..]);", n => 3-n),
            ("return ByteCount(Utf8(\"abc\")[..^@]);", n => 3-n),
            ("return CodePointAt($\"{@}!\",0);", n => 48+n),
            ("return 1 << @;", n => 1<<n),
            ("var x=0; x[@]=1; return x;", n => 1<<n),
            ("var x=0; x[1]=(bit)(@ & 1); return x;", n => (n&1)<<1),
            ("return (int)((uint)@).WithBit(3, 1);", n => n|8),
            ("return (int)0b101U[@];", n => (5>>n)&1),
            ("return Narrow(Widen(@));", n => n),
            ("return Fold(@, 3, AddStep);", n => 3 + n*(n-1)/2),
            ("return Fold(3, @, AddStep);", n => n+3),
            ("return FoldBytes(Byte(5), @, AddStep);", n => n+5),
            ("return RotateLeft(3,@);", n => 3<<n),
            ("var i=0; while(i<3 && i<@){i++;} return i;", n => n),
            ("var i=0; var a=0; while (i<2){a=a+@;i++;} return a;", n => n*2),
            ("var a=0; for (var i=0;i<@;i++){a=a+3;} return a;", n => n*3),
            ("var a=0; for (var i=@;i<3;i++){a=a+3;} return a;", n => (3-n)*3),
            ("for (int i=@;i<3;i++){if (i>0) { return i; }} return -1;", n => Math.Max(1,n)),
            ("var a=0; foreach (var b in Byte(@)){a=a+b;} return a;", n => n)
        ];
        string[] producers = ["n", "Echo(n)", "Make(n).value", "pair.part.value",
            "(if (n==0) { Make(0) } else { pair.part }).value", "keep(n)", "n+0",
            "Offer.Amount(n) switch {Absent()=>1/0,Amount(supplied)=>supplied}"];
        static string Source(string setup, string body) =>
            Types + " union Offer {Amount(int units); Absent();} public int main(int n){ var pair=Pair(Make(n)); var keep=(int x)=>x;" + setup + body + "}";
        int count = 0, invalid = 0;
        foreach (var (body, oracle) in uses)
            foreach (var producer in producers)
                foreach (var (setup, value) in Spellings(producer))
                {
                    var text = Source(setup, body.Replace("@", value));
                    try
                    {
                        var tree = Parse(text);
                        var plan = Plan(tree);
                        foreach (int n in new[] { 0, 1, 2 })
                        {
                            Expect(() => ScalarRunner.RunChecked(plan, n), oracle(n), text);
                            Expect(() => ScalarRunner.Run(plan, n), oracle(n), text);
                        }
                        var project = new GivePackage([tree.SourceText]);
                        if (setup.Length > 0)
                        {
                            var declaration = tree.Root.DescendantNodes().OfType<LetSyntax>().Single(l => l.Name.Text == "saved");
                            if (project.LocalTypeAt(tree.SourceText.Path, declaration.Name.Span) != "int")
                                throw new Exception("Lost bound local type");
                        }
                        var package = EntryPackage.Read(project.Model.Write());
                        var runner = new EntryRunner(package.Link(["Walk.main"], [])["Walk.main"], (_, _) => throw new Exception("Effect"));
                        foreach (int n in new[] { 0, 1, 2 })
                        {
                            var expected = oracle(n);
                            Expect(() => runner.RunChecked([n]), expected, text);
                            Expect(() => runner.Run([n]), expected, text);
                        }
                    }
                    catch (Exception ex) { throw new Exception(text, ex); }
                    count++;
                }
        foreach (var (body, _) in uses)
        {
            string? code = null;
            foreach (var (setup, value) in Spellings("Byte(n)"))
            {
                string text = Source(setup, body.Replace("@", value));
                var tree = Parse(text);
                var issues = DataCompiler.BindGive(tree).Diagnostics;
                if (!tree.Diagnostics.IsEmpty || issues.IsEmpty || issues[0].Code != (code ??= issues[0].Code))
                    throw new Exception($"Inconsistent wrong type in {text}: {string.Join(", ", issues)}");
                try { _ = new GivePackage([tree.SourceText]).Model; }
                catch (InvalidDataException ex) when (ex.Message.Contains(code)) { invalid++; continue; }
                throw new Exception("Package accepted wrong type in " + text);
            }
        }
        Console.WriteLine($"PASS binding order · {count} source forms × 3 inputs × 4 paths, " +
            $"{invalid} wrong-type neighbors");
    }

    private const string Contracts = """
        shape Nonzero { int value; requires Check; operation Inverse; }
        record Item { int value; int spare; }
        int Check(int value){ return value; }
        int Inverse(Nonzero item){ return 12/item.value; }
        Item Make(int x){ return Item(x, 1/0); }
        bool Test(bool ok){ return ok; }
        int Number(bool ok){ return if (ok) { 1 } else { 0 }; }
        """;

    private static void TypeTests()
    {
        static string Source(string body) => Contracts + " int main(int n){var a=Make(n); " + body + "}";
        int cases = 0;
        string[] consumers = [
            "if (@){return 1;}else{return 0;}",
            "return Number(@);",
            "return Number(@ == true);",
            "return Number(false != @);",
            "return Number(!(!(@)));",
            "return Number(false || @ && true);",
            "return Number(if(true){ @ }else{false});",
            "return Number(Test(@));",
            "var choice=false; {choice=@;} return Number(choice);",
            "return if (@){1}else{0};",
            "return Recover(Require(@,1),0);",
            "return 5-CodePointCount($\"{@}\");"
        ];
        foreach (var operand in new[] { "a", "Make(n)", "(if(n==0){Make(0)}else{a})" })
            foreach (var (setup, value) in Spellings(operand + " is Nonzero"))
                foreach (var consumer in consumers)
                {
                    var source = Source(setup + consumer.Replace("@", value));
                    var tree = Parse(source);
                    if (tree.ToFullString() != source) throw new Exception("Lost syntax: " + source);
                    var plan = Plan(tree);
                    foreach (int n in new[] { -2, 0, 3 })
                    {
                        int expected = n == 0 ? 0 : 1;
                        Expect(() => ScalarRunner.RunChecked(plan, n), expected, source);
                        Expect(() => ScalarRunner.Run(plan, n), expected, source);
                    }
                    cases++;
                }

        // Positive tests establish a fact about this receiver only. A false
        // arm, reassignment, or a new object must still validate the receiver.
        foreach (var (setup, value) in Spellings("a is Nonzero"))
        {
            var valid = Plan(Parse(Source(setup + $"if({value}){{return a.Inverse();}}else{{return 8;}}")));
            if (valid.Body.Steps.Any(s => s.Activity.Name == "Require"))
                throw new Exception("Rechecked valid projection " + value);
            Expect(() => ScalarRunner.RunChecked(valid, 3), 4, value);
            Expect(() => ScalarRunner.Run(valid, 0), 8, value);
            Check(Source(setup + $"if({value}){{return Make(0).Inverse();}}else{{return 8;}}"), 1, typeof(ContractException));
            Check(Source(setup + $"if({value}){{return 8;}}else{{return a.Inverse();}}"), 0, typeof(ContractException));
            Check(Source(setup + $"if({value}){{a=Make(0); return a.Inverse();}}return 8;"), 1, typeof(ContractException));
            var faulting = Source(setup + $"return Number(n!=0 && {value});").Replace("return value;", "return 1/value;");
            Check(faulting, 0, 0);
            Check(faulting.Replace("n!=0 && ", "true == "), 0, typeof(DivideByZeroException));
        }

        static void Check(string source, int n, object expected)
        {
            var plan = Plan(Parse(source));
            Expect(() => ScalarRunner.RunChecked(plan, n), expected, source);
            Expect(() => ScalarRunner.Run(plan, n), expected, source);
        }
        Check(Source("var f=(Item x)=>x is Nonzero;return Number(f(a));"), 2, 1);
        Check(Source("return Number(a is Nonzero);").Replace("shape", "interface")
            .Replace("record Item", "record Item implements Nonzero"), 0, 0);
        Check(Source("var is=n;return is;"), 12, 12);
        Check(Source("var f=(int is)=>is;return f(n);"), 12, 12);
        Check(Source("var f=(int is,int b)=>is+b;return f(n,1);"), 12, 13);
        foreach (var (setup, value) in Spellings("a is Nonzero"))
        foreach (string expression in new[] { value, "(" + value + ")", "(" + value + ") == true" })
        {
            // Initializers must choose between grouping and a lambda before
            // the binder sees the expression. Exercise each opening token.
            string source = Source(setup + $"var ok={expression};return Number(ok);");
            Check(source, 0, 0);
            Check(source, 7, 1);
        }
        Check(Source("return Number(a is Nonzero && a.Inverse()>0);"), 0, 0);
        Check(Source("return Number(a is Nonzero || 1/0>0);"), 1, 1);
        foreach (string source in new[] { Source("return Number(n is Nonzero);"),
            Source("return Number(a is Nonzero);").Replace("shape","interface"),
            Source("return Number(a is Missing);"), Source("return Number(a is Item);") })
        {
            var diagnostics = DataCompiler.BindGive(Parse(source)).Diagnostics;
            if (!diagnostics.Any(d => d.Code == "GV2011" && d.Span.Start == source.LastIndexOf(" is ", StringComparison.Ordinal) + 4))
                throw new Exception("Expected a diagnostic on the target: " + source);
        }
        var editable = Source("var ok=(a is Nonzero) == true; return Number(ok);");
        for (int end = 0; end <= editable.Length; end++)
        {
            var tree = Parse(editable[..end]);
            if (tree.ToFullString() != editable[..end]) throw new Exception($"Lost syntax at {end}");
            _ = DataCompiler.BindGive(tree).Diagnostics;
        }
        var original = Source("if(a is Nonzero){return 1;}else{return 0;}");
        if (Plan(Parse(original)).Write() != Plan(SyntaxTree.ParseText(original)).Write())
            throw new Exception("Old condition changed.");
        Console.WriteLine($"PASS type tests · {cases} value positions plus demand, proof and identity controls");
    }

    // Test-only inspection of the compiler's syntax classes. New expression
    // forms and operand positions must be exercised by successfully bound Give
    // programs. This adds no metadata or reflection to Give or its runtimes.
    private sealed class Inventory
    {
        private readonly HashSet<Type> producers = [];
        private readonly Dictionary<Type, List<System.Reflection.PropertyInfo>> positions = [];
        private int total;

        public Inventory()
        {
            foreach (var type in typeof(SyntaxNode).Assembly.GetExportedTypes())
            {
                if (type.IsAbstract || !type.IsSubclassOf(typeof(SyntaxNode))) continue;
                // Legacy named control regions and named output ports have no
                // Give v3 value position. The ordinary branch is BranchSyntax.
                if (type == typeof(IfSyntax) || type == typeof(PortSyntax)) continue;
                if (type.IsSubclassOf(typeof(ExpressionSyntax))) producers.Add(type);
                foreach (var property in type.GetProperties())
                {
                    var value = property.PropertyType;
                    if (value.IsGenericType && value.GetGenericTypeDefinition() == typeof(System.Collections.Immutable.ImmutableArray<>))
                        value = value.GenericTypeArguments[0];
                    if (!typeof(ExpressionSyntax).IsAssignableFrom(value) && !typeof(ArgumentSyntax).IsAssignableFrom(value)
                        && value != typeof(ConditionSyntax)) continue;
                    if (!positions.ContainsKey(type)) positions[type] = [];
                    positions[type].Add(property);
                    total++;
                }
            }
        }

        public void Observe(SyntaxTree tree)
        {
            foreach (var node in tree.Root.DescendantNodes())
            {
                var type = node.GetType();
                producers.Remove(type);
                if (!positions.TryGetValue(type, out var fields)) continue;
                fields.RemoveAll(p => p.GetValue(node) switch
                {
                    SyntaxNode => true,
                    IEnumerable<SyntaxNode> children => children.Any(),
                    _ => false
                });
                if (fields.Count == 0) positions.Remove(type);
            }
        }

        public void Verify()
        {
            var missing = producers.Select(t => t.Name).Concat(positions.SelectMany(t => t.Value.Select(p => t.Key.Name + "." + p.Name)));
            if (missing.Any()) throw new Exception("Add binding-order cases for " + string.Join(", ", missing));
            Console.WriteLine($"PASS syntax inventory · all expression forms and {total} operand positions exercised");
        }
    }

    private static readonly Inventory Coverage = new();

    private static void Boundaries()
    {
        string source = """
            namespace Walk;
            import Give.Console;
            public int main(int n) {
                var a=Checked(n);
                Console.WriteLine($"Value {a}");
                if (0 < n) { return a; } else { return 0; }
            }
            int Checked(int n) requires(n < 8) ensures(result < n+1) { return n; }
            """;
        var tree = Parse(source);
        var binding = DataCompiler.BindGive(tree);
        if (!binding.Diagnostics.IsEmpty || binding.Plan().Entries == null)
            throw new Exception("Console binding failed: " + string.Join(", ", binding.Diagnostics));
        Coverage.Observe(tree);
        var simple = Plan(Parse("""
            int main(int n) {
                var a=0;
                for(var i=0;i<n;i++){
                    if(i==2){break;}
                    a=a+1;
                }
                return a;
            }
            """));
        Expect(() => ScalarRunner.RunChecked(simple, 4), 2, "step condition");
        var nested = Plan(Parse("""
            int main(int n) {
                var limit=n;
                var a=0;
                for(var i=0;i<n;i++){
                    if(i==2){break;}
                    a=a+1;
                }
                for(var j=0;j<n;j++){
                    { if(limit<j) {return 7;} }
                    a=a+3;
                }
                return a;
            }
            """));
        Expect(() => ScalarRunner.Run(nested, 4), 14, "nested scope");
    }

    // Every pair of regions must admit the same binding. The spare fields
    // fault on demand, so eagerly materializing either record fails the test.
    private static void NestedCaptures()
    {
        const string types = """
            record Price { int rate; bool active; int spare; requires Good; }
            bool Good(int rate, bool active, int spare) { return rate != -2; }
            record Sheet { Price price; int other; }
            int Get(Price p) { return p.rate; }
            int GetSheet(Sheet p) { return Get(p.price); }
            """;
        const string setup = """
            var sheet=Sheet(Price(n,n>0,1/0),1/0);
            var alias=sheet;
            var rate=sheet.price.rate;
            var read=(Price p)=>p.rate;
            var fee=()=>read(alias.price);
            var total=0;
            """;
        (string Code, int Count)[] regions = [
            ("@", 1), ("{ @ }", 1), ("if(true){ @ }else{total=99;}", 1),
            ("for(var i#=0;i#<2;i#++){ @ }", 2), ("foreach(var j# in Utf8(\"XY\")){ @ }", 2)
        ];
        int cases = 0;
        foreach (string use in new[] { "rate", "sheet.price.rate", "((alias.price)).rate", "Get(sheet.price)",
            "GetSheet(alias)", "read(sheet.price)", "fee()", "(if(true){alias.price}else{Price(42,false,0)}).rate",
            "(if(false){Sheet(Price(42,false,0),0)}else{sheet}).price.rate" })
        foreach (var (outer, a) in regions)
        foreach (var (inner, b) in regions)
        foreach (bool guarded in new[] { false, true })
        {
            string update = $"total=total+{use};";
            if (guarded) update = "if(n>0 && sheet.price.active){" + update + "}";
            string body = outer.Replace("#", "1").Replace("@", inner.Replace("#", "2").Replace("@", update));
            BlockChecks.Compare(setup + body + "return total;", [-2, -1, 0, 1, 4, int.MaxValue],
                n => guarded && n <= 0 ? 0 : n == -2 ? typeof(ContractException) :
                    n == int.MaxValue && a * b > 1 ? typeof(OverflowException) : n * a * b, definitions: types);
            cases++;
        }
        Console.WriteLine($"PASS {cases} nested capture forms × 6 inputs × 4 paths");
    }

    // An extra statement in a serial region creates a completion edge.
    // A callback log records invocation even if the enclosing request fails.
    private static void SerialCompletion()
    {
        const string declarations = """
            namespace Ship;
            ordered ledger int Write(int value);
            record Line { int cost; }
            record Order { Line line; }
            int Ignore(Line item) { return 4; }
            int Cost(Line item) { return item.cost; }
            """;
        var writer = new HostBinding(new("host.Ship.Write", ["int"], "int", Effect.Ordered, "ledger"), "ledger");
        int cases = 0;
        foreach (var (expression, needsCost) in new[] {
            ("Ignore(order.line)", false), ("order.line.cost", true), ("Cost(order.line)", true)
        })
        foreach (var (setup, argument) in Spellings(expression))
        foreach (bool serial in new[] { false, true })
        foreach (bool loop in new[] { false, true })
        {
            string region = serial ? "serial send" : "";
            string body = $"{region} {{ {setup} result = Write({argument}); }}";
            if (loop) body = $"for (var i=0; i<1; i++) {{ {body} }}";
            string source = declarations + $$"""

                public int main(int n) {
                    var order = Order(Line(1 / n));
                    var result = 0;
                    {{body}}
                    return result;
                }
                """;
            var package = EntryPackage.Read(new GivePackage([new SourceText(source, "Ship.gv")]).Model.Write());
            var route = package.Link(["Ship.main"], [writer])["Ship.main"];
            if (serial && !loop && !needsCost)
            {
                var steps = package.Analyze("Ship.main").Plan.Steps;
                var line = steps.Single(s => s.Activity.Name == "Field.0").Activity;
                var write = steps.Single(s => s.Activity.Name == "host.Ship.Write").Activity;
                if (write.After.Contains(line.Id) != (setup.Length != 0))
                    throw new Exception("Wrong serial predecessor for the callback: " + body);
            }
            var writes = new List<int>();
            var runner = new EntryRunner(route, (_, args) => { writes.Add((int)args.Single()); return writes[^1]; });
            foreach (bool guided in new[] { false, true })
            foreach (int n in new[] { 0, 1, -1 })
            {
                writes.Clear();
                bool fails = n == 0 && (needsCost || serial);
                bool waitsForField = needsCost || (serial && setup.Length != 0);
                int result = needsCost && n != 0 ? 1 / n : 4;
                string context = $"{body}, n={n}, guided={guided}";
                Expect(() => guided ? runner.Run([n]) : runner.RunChecked([n]),
                    fails ? typeof(DivideByZeroException) : result, context);
                int[] expectedWrites = n == 0 && waitsForField ? [] : [result];
                if (!writes.SequenceEqual(expectedWrites))
                    throw new Exception($"Unexpected callback trace [{string.Join(',', writes)}] for {context}");
                cases++;
            }
        }
        Console.WriteLine($"PASS {cases} serial and ordinary observations, data demand and ordered callback boundaries");
    }

    public static void Run()
    {
        TypeTests();
        SerialCompletion();
        Positions();
        Boundaries();
        ProofPositions();
        UpdatePositions();
        Coverage.Verify();
        NestedCaptures();
    }
}
