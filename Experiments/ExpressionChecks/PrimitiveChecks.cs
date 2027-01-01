// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PrimitiveChecks
{
    // Derive expected values directly from a fixed-width bit string. Do not
    // use the Give runtime's width, cast, mask or shift implementation.
    private static readonly (string Type, int Width, bool Signed)[] Words =
    [
        ("sbyte", 8, true), ("byte", 8, false), ("short", 16, true), ("ushort", 16, false),
        ("int", 32, true), ("uint", 32, false), ("long", 64, true), ("ulong", 64, false)
    ];

    private static object Box(string type, Int128 n) => type switch
    {
        "sbyte" => (object)checked((sbyte)n), "byte" => checked((byte)n),
        "short" => checked((short)n), "ushort" => checked((ushort)n),
        "int" => checked((int)n), "uint" => checked((uint)n),
        "long" => checked((long)n), "ulong" => checked((ulong)n),
        _ => throw new ArgumentException(type)
    };

    private static SourceText Source(string body) => new("namespace WordTests;\n" + body, "WordTests.gv");
    private static int observations;

    private static Action<object, object> Compile(string body)
    {
        var source = Source(body);
        var tree = SyntaxTree.ParseGiveText(source);
        var result = DataCompiler.AnalyzeGive(tree);
        if (tree.ToFullString() != source.Text || result.Scalar == null || !result.Diagnostics.IsEmpty)
            throw new Exception(body + "\n" + string.Join("\n", result.Diagnostics.Select(source.Format)));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
        var package = EntryPackage.Read(new GivePackage([source]).Model.Write());
        var entry = new EntryRunner(package.Link(["WordTests.main"], [])["WordTests.main"],
            (_, _) => throw new Exception("Unexpected effect"));
        return (input, expected) =>
        {
            Check(() => ScalarRunner.RunChecked(plan, input));
            Check(() => ScalarRunner.Run(plan, input));
            Check(() => entry.RunChecked([input]));
            Check(() => entry.Run([input]));

            void Check(Func<object> run)
            {
                object actual;
                try { actual = run(); }
                catch (Exception ex) when (ScalarRunner.Classify(ex) is { } fault) { actual = fault; }
                if (!Equals(actual, expected))
                    throw new Exception($"{body}\n{input} gave {actual} ({actual.GetType()}), expected {expected} ({expected.GetType()})");
                observations++;
            }
        };
    }

    private static void Reject(string body)
    {
        var source = Source(body);
        var tree = SyntaxTree.ParseGiveText(source);
        if (tree.ToFullString() != source.Text || DataCompiler.AnalyzeGive(tree).Diagnostics.IsEmpty)
            throw new Exception("Expected a source diagnostic for " + body);
        try { _ = new GivePackage([source]).Model; }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected a retained source diagnostic for " + body);
    }

    private static void Widths()
    {
        foreach (var (type, width, signed) in Words)
        {
            Int128 limit = (Int128)1 << width, sign = limit / 2, mask = limit - 1;
            Int128 min = signed ? -sign : 0, max = signed ? sign - 1 : mask;
            object Bits(Int128 raw) => Box(type, signed && raw >= sign ? raw - limit : raw);
            var toggle = Compile($$"""
                public {{type}} main({{type}} n) {
                    var answer = n;
                    for (var i=0; i<{{width}}; i++) { answer[i] = ~n[i]; }
                    return answer;
                }
                """);
            var set = Compile($"public {type} main(int i){{ var x=({type})0; x[i]=1; return x; }}");
            var clear = Compile($"public {type} main(int i){{return (~({type})0).WithBit(^{width}-i,0);}}");
            var guard = Compile($"public int main({type} n){{return if(n){{7}}else{{0}};}}");
            foreach (var n in new[] { min, max, 0 }) guard(Box(type, n), n == 0 ? 0 : 7);
            var top = Compile($"public bit main({type} n){{return n[^1];}}");
            var shr = Compile($"public {type} main({type} n){{return n >> 1;}}");
            var ushr = Compile($"public {type} main({type} n){{return n >>> 1;}}");
            var rotate = Compile($"public {type} main({type} n){{return RotateLeft(n,1);}}");
            var all = new HashSet<Int128> { 0, mask, sign, sign - 1 };
            for (int i = 0; i < width; i++)
            {
                Int128 one = (Int128)1 << i;
                all.Add(one);
                all.Add(mask ^ one);
                set(i, Bits(one));
                clear(i, Bits(mask ^ one));
            }
            foreach (Int128 raw in all)
            {
                var boxed = Bits(raw);
                toggle(boxed, Bits(mask ^ raw));
                top(boxed, new Bit(raw >= sign ? 1 : 0));
                shr(boxed, Bits((raw >> 1) | (signed && raw >= sign ? sign : 0)));
                ushr(boxed, Bits(raw >> 1));
                rotate(boxed, Bits((raw * 2 & mask) | (raw >= sign ? 1 : 0)));
            }
            foreach (int bad in new[] { -1, int.MinValue, width, width + 1, int.MaxValue })
                set(bad, ScalarFailure.Bounds);

            var add = Compile($"public {type} main({type} n){{return n+1;}}");
            var sub = Compile($"public {type} main({type} n){{return n-1;}}");
            var mul = Compile($"public {type} main({type} n){{return n*n;}}");
            var div = Compile($"public {type} main({type} n){{return n/({type})0;}}");
            add(Box(type, max), ScalarFailure.Overflow);
            add(Box(type, max-1), Box(type, max));
            sub(Box(type, min), ScalarFailure.Overflow);
            mul(Box(type, max), ScalarFailure.Overflow);
            div(Box(type, min), ScalarFailure.DivisionByZero);
            if (signed)
            {
                Compile($"public {type} main({type} n){{return n/(-1);}}")(Box(type,min), ScalarFailure.Overflow);
                Compile($"public {type} main({type} n){{return n%(-1);}}")(Box(type,min), Box(type,0));
            }
            Compile($"public {type} main(int n){{return {min};}}")(0, Box(type, min));
            Compile($"public {type} main(int n){{return {max};}}")(0, Box(type, max));
            Reject($"public {type} main(int n){{return {min - 1};}}");
            Reject($"public {type} main(int n){{return {max + 1};}}");

            foreach (var (to, bits, negative) in Words)
            {
                Int128 upper = (Int128)1 << (negative ? bits - 1 : bits);
                Int128 lower = negative ? -upper : 0;
                var cast = Compile($"public {to} main({type} n){{return ({to})n;}}");
                bool implicitOk = lower <= min && max < upper;
                var body = $"public {to} main({type} n){{return n;}}";
                var convert = implicitOk ? Compile(body) : null;
                if (!implicitOk) Reject(body);
                foreach (Int128 n in new[] { min, max, 0, 1, lower, lower-1, upper, upper-1 })
                {
                    if (n < min || n > max) continue;
                    object expect = n < lower || n >= upper ? ScalarFailure.Overflow : Box(to, n);
                    cast(Box(type, n), expect);
                    convert?.Invoke(Box(type, n), expect);
                }
            }
        }
    }

    private static void LongConditions()
    {
        const string optional = "public int main(long n){return Optional(n,7).value;}";
        const string required = "public int main(long n){return Require(n,7);}";
        var option = Compile(optional);
        var require = Compile(required);
        foreach (long n in new[] { 1L, -1L, 1L << 32, long.MinValue, long.MaxValue })
        {
            option(n, 7);
            require(n, 7);
        }
        option(0L, 0);
        require(0L, ScalarFailure.Contract);

        var optionalFault = Compile("public int main(long n){return Optional(n,1/0).value;}");
        var requiredFault = Compile("public int main(long n){return Require(n,1/0);}");
        optionalFault(0L, 0);
        requiredFault(0L, ScalarFailure.Contract);
        optionalFault(1L << 32, ScalarFailure.DivisionByZero);
        requiredFault(1L << 32, ScalarFailure.DivisionByZero);

        foreach (var body in new[] { optional, required })
        {
            Reject(body.Replace("long n", "char n"));
            Reject(body.Replace("long n", "bit n"));
            var tree = SyntaxTree.ParseGiveText(Source(body));
            foreach (var (mode, replay) in new[] { (GiveTextMode.LegacyExpansion, false), (GiveTextMode.Inline, true) })
                if (!DataCompiler.BindGive(tree, mode, replay).Diagnostics.Any(d => d.Code == "MS5108"))
                    throw new Exception("Expected the original predicate type check for " + body);
        }
    }

    private static void Scalars()
    {
        var point = Compile("public char main(int n){return (char)n;}");
        var code = Compile("public int main(char c){return (int)c;}");
        var display = Compile("public string main(char c){return $\"[{c}]\";}");
        foreach (int n in new[] {0, 39, 92, 127, 0xd7ff, 0xe000, 0xffff, 0x10000, 0x1f3b8, 0x10ffff})
        {
            var rune = new Rune(n);
            point(n, rune);
            code(rune, n);
            display(rune, "[" + rune + "]");
        }
        foreach (int n in new[] {-1, int.MinValue, 0xd800, 0xdfff, 0x110000, int.MaxValue})
            point(n, ScalarFailure.InvalidValue);
        Compile(@"public bool main(int n){return '\U0001F3B8'=='🎸' && '\U00010000'>'\uFFFF';}")(0, true);
        Compile(@"public bool main(int n){return '\''!='\\' && '\n'>'\0';}")(0, true);
        Compile("public ulong main(int n){return 18_446_744_073_709_551_615lU;}")(0, ulong.MaxValue);
        Compile("public uint main(int n){return 0x_FFFF_FFFFu ^ 0B0011_0000U;}")(0, uint.MaxValue ^ 48u);
        Compile("public long main(int n){return -9_223_372_036_854_775_808L;}")(0, long.MinValue);
        Compile("public uint main(int n){return 0x80000000U >> 31;}")(0, 1U);
        Compile("public bool main(int n){return 0xFFFF_FFFF_FFFF_FFFFUL > 0UL;}")(0, true);
        Compile("public byte main(byte n){return if(n==0){255}else{n};}")((byte)0, (byte)255);
        Compile("public int main(int bit){return (bit)-1;}")(3, 2);
        Compile("public int main(int n){var byte=n;var x=(int i)=>(byte)+i;return x(3);}")(4, 7);
        Compile("public int main(int n){var a=0;for(var bit=0;bit<3;bit++){a=a+(bit)-1;}return a;}")(1, 0);
        Compile("public int main(int n){return Byte(n)[0];}")(127, 127);
        Compile("const ulong X=18446744073709551615UL; public ulong main(int n){return X;}")(0, ulong.MaxValue);
        Compile("const char C='🚀'; const bit B=~((bit)1); const string V=$\"{C} {B}\"; public string main(int n){return V;}")(0, "🚀 0");
        Compile("const uint V=if(false){0U-1U}else{(1U << 31).WithBit(0,1)}; public uint main(int n){return V;}")(0, 2147483649U);
        foreach (string text in new[] { "''", "'aa'", "'e\u0301'", @"'\uD800'", @"'\uDFFF'", @"'\U00110000'",
            @"'\uD83C\uDFB8'", @"'\x'", "'x", "'\n'", "'\ud800'" })
            Reject("public char main(int n){return " + text + ";}");
        foreach (string number in new[] { "0x", "0b2", "2_", "1__2", "1uu", "1llu", "-1U", "0x10000000000000000ul",
            "18446744073709551616u", "999999999999999999999999999999999999999999999999999999999999" })
            Reject("public ulong main(int n){return " + number + ";}");
    }

    private static void Uses()
    {
        var get = Compile("public bit main(ulong i){return 1u[^i];}");
        get(0UL, ScalarFailure.Bounds);
        get(32UL, new Bit(1));
        get(ulong.MaxValue, ScalarFailure.Bounds);
        var write = Compile("public uint main(int i){var x=3u;x[^i]=1;return x;}");
        write(1, 2147483651U);
        foreach (var n in new[] { int.MinValue, -1, 0, 33, int.MaxValue }) write(n, ScalarFailure.Bounds);
        var dormant = Compile("public bit main(int i){return if (i<0){0}else{1UL[i]};}");
        dormant(-1, new Bit(0));
        dormant(64, ScalarFailure.Bounds);
        var stale = Compile("""
            public uint main(uint n){
                var x=n;
                var before=x;
                var saved=(int p)=>x[p];
                x[0]=~x[0];
                return if(before[0]==saved(0) && x[0]!=saved(0)){x}else{(uint)(1/0)};
            }
            """);
        stale(1U, 0U);
        stale(14U, 15U);
        // Indexed field access stays lazy. A real member invocation owes
        // its receiver under the current Give profile, including spare.
        const string nested = """
            record Part {
                ushort value; int spare;
                operation bit At(int i) { return self.value[i]; }
            }
            record Box { Part part; }
            public ushort main(ushort n) {
                var b=Box(Part(n,1/0));
                var x=(ushort)0;
                var high=(int p)=>b.part.At(p);
                for (var i=0;i<2;i++){
                    for (var j=0;j<8;j++){
                        x[i*8+j]=high(i*8+j);
                    }
                }
                return x;
            }
            """;
        Compile(nested)((ushort)0x8123, ScalarFailure.DivisionByZero);
        Compile(nested.Replace("1/0", "0"))((ushort)0x8123, (ushort)0x8123);
        Compile(nested.Replace("b.part.At(p)", "b.part.value[p]"))((ushort)0x8123, (ushort)0x8123);
        Compile("public bit main(bit b){return ~(b & 1) ^ (b | 0);}")(new Bit(1), new Bit(1));
        Compile("public bit main(int n){return (bit)n;}")(2, ScalarFailure.Overflow);
        Compile("public int main(bit b){return (int)b;}")(new Bit(1), 1);
        Compile("public int main(char c){return (int)c;}")(new Rune(0x10ffff), 0x10ffff);
        foreach (string body in new[]
        {
            "bit main(int n){return 2;}", "bit main(int n){return n;}", "bit main(int n){var a=1;return a;}",
            "bit main(int n){var a=0;a=1;return a;}", "bool main(bit b){return b;}", "bit main(bool b){return b;}",
            "bit main(bool b){return (bit)b;}", "bool main(bit b){return (bool)b;}", "int main(bit b){return b+1;}",
            "int main(char c){return c+1;}", "char main(int n){return (char)0xd800;}", "char main(int n){return (char)1114112;}",
            "int main(bit b){if(b){return 1;}return 2;}", "int main(int n){n[0]=1;return n;}",
            "int main(char n){return if(n){1}else{0};}", "bool main(char n){return n && true;}",
            "int main(int n){var x=n; x[^1]=true;return x;}", "int main(int n){var x=n;x[1..3]=1;return x;}",
            "int main(int n){var x=n;var f=(int p)=>{x[p]=1;return x;};return f(1);}",
            "int main(int n){var x=Byte(n);x[0]=1;return 1;}", "int main(int n){return n.WithBit(0,n);}",
            "bit main(int n){return n[true];}", "bit main(int n){return n[(bit)0];}", "bit main(bit n){return n[0];}",
            "uint main(int n){return -1;}", "byte main(int n){return 256;}", "ulong main(long n){return n+1UL;}",
            "int main(int n){return n.WithBit(0,1,0);}", "int main(int n){return n.WithBit();}"
        }) Reject("public " + body);
        Reject("const byte X=(byte)255 + (byte)1; public byte main(int n){return X;}");
    }

    private static void Effects()
    {
        foreach (string update in new[] { "x[Offset()] = Digit();", "x = x.WithBit(Offset(), Digit());" })
        {
            var text = Source($$"""
                read ushort Base();
                read int Offset();
                read bit Digit();
                ordered journal ushort Save(ushort word);
                public ushort main(int enabled) {
                    var x=Base();
                    var prior=x;
                    {{update}}
                    if (enabled==0) {return 0;}
                    var stored=Save(x);
                    return prior ^ (x & stored);
                }
                """);
            var package = EntryPackage.Read(new GivePackage([text]).Model.Write());
            var entry = package.Link(["WordTests.main"], [
                new(new("host.WordTests.Base", [], "ushort", Effect.Read)),
                new(new("host.WordTests.Offset", [], "int", Effect.Read)),
                new(new("host.WordTests.Digit", [], "bit", Effect.Read)),
                new(new("host.WordTests.Save", ["ushort"], "ushort", Effect.Ordered, "journal"), "journal")
            ])["WordTests.main"];
            foreach (var guided in new[] { false, true })
            foreach (var (enabled, index, bad, expected) in new (int, int, bool, object)[] {
                (0, -1, true, (ushort)0), (1, 15, false, (ushort)32768),
                (1, 16, false, ScalarFailure.Bounds), (1, 0, true, typeof(IOException))
            })
            {
                int bases=0, offsets=0, digits=0, saves=0;
                var runner = new EntryRunner(entry, (host, args) =>
                {
                    switch (host.Contract.Name)
                    {
                        case "host.WordTests.Base": bases++; return (ushort)3;
                        case "host.WordTests.Offset": offsets++; return index;
                        case "host.WordTests.Digit":
                            digits++;
                            return bad ? throw new IOException("no digit") : new Bit(1);
                        case "host.WordTests.Save":
                            saves++;
                            if (args is not [ushort n] || n != 32771) throw new Exception("Stale or untyped word");
                            return n;
                        default: throw new Exception("Unexpected callback");
                    }
                });
                object actual;
                try { actual = guided ? runner.Run([enabled]) : runner.RunChecked([enabled]); }
                catch (IOException e) when (e.Message == "no digit") { actual = typeof(IOException); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
                if (!Equals(actual,expected) || bases != enabled || offsets != enabled || digits != enabled ||
                    saves != (enabled != 0 && expected is ushort ? 1 : 0))
                    throw new Exception($"{update} got {actual}, reads {bases}/{offsets}/{digits}, saves {saves}");
                observations++;
            }
        }
    }

    public static void Run()
    {
        Widths();
        LongConditions();
        Scalars();
        Uses();
        Effects();
        Console.WriteLine($"PASS width, conversion, Unicode scalar, bit, alias and choice controls across {observations} observations");
    }
}
