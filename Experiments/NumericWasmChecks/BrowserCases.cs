// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;
using Monad.MapExecution;

internal static partial class TypedChecks
{
    private const string BrowserEntry = "Sample.main";

    private static EntryPackage ColumnEntry(string op, string port)
    {
        List<Activity> steps = [new(1, Form.Argument, "Parameter", "bytes", [], [], [], Literal: 0)];
        void Apply(string name, string result, params int[] inputs) =>
            steps.Add(new(steps.Count + 1, Form.Apply, name, result, [.. inputs], [], []));
        if (op != "ColumnAppend") steps.Add(new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0));
        if (op == "ColumnGet")
        {
            Apply(op + "." + port, port, 1, 2);
            if (port == "text") Apply("Utf8", "bytes", 3);
            if (port == "bool") Apply("Flag", "int", 3);
            if (port == "char") Apply("CastChecked", "int", 3);
        }
        else
        {
            int id = steps.Count + 1;
            steps.Add(port switch
            {
                "text" => new(id, Form.Constant, "Text", port, [], [], []) { Text = "more" },
                "bytes" => new(id, Form.Constant, "Bytes", port, [], [], []) { Bytes = new(new byte[]{44}) },
                "char" => new(id, Form.Constant, "Const", port, [], [], [], Literal: 65),
                _ => new(id, Form.Constant, "Const", "int", [], [], [], Literal: 1)
            });
            if (port == "bool") Apply("Truth", "bool", id);
            if (op == "ColumnAppend") Apply(op + "." + port, "bytes", 1, steps.Count);
            else Apply(op + "." + port, "bytes", 1, 2, steps.Count);
        }
        return new([new(BrowserEntry, Plan.Create([.. steps], steps.Count))], [BrowserEntry]);
    }

    internal static void BrowserCases(bool standalone = false)
    {
        static EntryPackage Source(string code) => Package("namespace Sample; " + code, BrowserEntry);
        static EntryPackage Operation(string name, string output, params string[] inputs)
        {
            var args = inputs.Select((type, i) =>
                new Activity(i + 1, Form.Argument, "Parameter", type, [], [], [], Literal: i)).ToList();
            int result = inputs.Length + 1;
            args.Add(new(result, Form.Apply, name, output, [.. Enumerable.Range(1, inputs.Length)], [], []));
            return new([new(BrowserEntry, Plan.Create([.. args], result))], [BrowserEntry]);
        }
        void CheckBrowser(string name, EntryPackage original, object[][] examples, bool arrays = false, ScalarPlan? numeric = null)
        {
            var package = EntryPackage.Read(original.Write());
            string entry = package.Exports.Single();
            var runner = new EntryRunner(package.Link([entry], [])[entry],
                (_, _) => throw new Exception("Unexpected host operation."));
            var signature = package.Analyze(entry);
            if (standalone && (signature.Inputs is not ["text" or "bytes" or "int"] ||
                signature.Output is not ("bytes" or "int")))
            {
                Refuse(() => BrowserWasm.EmitStandalone(package, entry));
                return;
            }
            byte[] Image(EntryPackage model) => standalone
                ? BrowserWasm.EmitStandalone(model, entry) : BrowserWasm.Emit(model, entry);
            byte[] wasm = Image(package);
            if (!wasm.SequenceEqual(Image(original))) throw new Exception($"Unstable {name} image.");
            var reduce = arrays ? Assembly.Load(Cil.EmitArrays(package)).GetType("Give.Generated.Arrays")!
                .GetMethod("Run")!.CreateDelegate<Reduce>() : null;
            var kernel = numeric != null ? Assembly.Load(Cil.EmitNumeric(numeric))
                .GetType("Give.Generated.Numeric")!.GetMethod("Run")!.CreateDelegate<BrowserKernel>() : null;
            var library = standalone && reduce == null && kernel == null ? TextLibrary(signature) : null;
            static object? Wire(object? item) => item is Rune rune ? rune.Value : item;
            var vectors = new List<object>();
            foreach (object[] args in examples)
            {
                int status = 0;
                object? value = null;
                try { value = runner.RunChecked(args); }
                catch (CompositionException e) when (e.InnerException is { } cause &&
                    ScalarRunner.Classify(cause) is { } failure) { status = (int)failure + 1; }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { status = (int)failure + 1; }
                if (library != null) CompareTextLibrary(library, name, args, status, value);
                if (reduce != null)
                {
                    int cil = reduce([(byte[])args[0]], out int result);
                    if (cil != status || result != (int)(value ?? 0)) throw new Exception("CIL disagrees with checked execution.");
                }
                if (kernel != null)
                {
                    int cil = kernel([(int)args[0]], out long result);
                    if (cil != status || result != (int)(value ?? 0))
                        throw new Exception($"{name}({args[0]}) gave CIL {cil}/{result} but checked {status}/{value}.");
                }
                vectors.Add(new { args = args.Select(Wire), status, value = Wire(value) });
            }
            Console.WriteLine(JsonSerializer.Serialize(new { name, wasm, inputs = signature.Inputs, output = signature.Output, cil = arrays || numeric != null || library != null, vectors }));
        }

        object[][] numbers = [[1, 2], [0, 0], [-4, 0], [-12, 5], [-5, -1], [int.MinValue, -1],
            [int.MinValue, 1], [int.MaxValue, 1], [65536, 65536], [-1, 31], [1, 32]];
        foreach (string op in new[] { "Add", "Sub", "Mul", "Div", "Mod", "Shl", "Shr", "Ushr", "RotateLeft", "RotateRight", "BitAnd", "BitOr", "BitXor" })
            CheckBrowser(op, Operation(op, "int", "int", "int"), numbers);
        CheckBrowser("contract", Source("public int main(int n) requires (n > 0) {return 12/n;}"), [[0], [-1], [3]]);
        CheckBrowser("lazy", Source("""
            record Pair { int first; int second; }
            record Item { Pair pair; int extra; }
            int Pick(Item v, bool take) { return if (take) { v.pair.second } else { v.extra }; }
            public int main(int n) { return Pick(Item(Pair(1/n,8/n),11), n>0); }
            """), [[0], [1], [-2], [4]]);
        const string unicode = "\uFEFF\U0001f3b8e\u0301";
        CheckBrowser("slice", Source("public string main(string x,int a,int b){return x[a..b];}"),
            [[unicode, 1, 2], [unicode, 0, 4], [unicode, 4, 4], [unicode, 1, 5], ["", 0, 0], ["a", -1, 1], ["a", 1, 0]]);
        CheckBrowser("char", Source("public char main(string x, int i){return x[i];}"), [[unicode, 1], ["a", 1], ["", 0], ["a", -1]]);
        CheckBrowser("format", Operation("FormatPrimitive", "text", "char"),
            [[new Rune(0)], [new Rune(0x1f3b8)]]);
        CheckBrowser("equal", Source("public bool main(string a,string b){return a==b;}"),
            [[unicode, unicode], ["\u00e9", "e\u0301"], ["", ""]]);
        CheckBrowser("parse", Operation("ParseInt", "int", "text"),
            [[""], ["+1"], ["-0"], ["00"], ["1 "], ["1\0"], ["1e2"], ["0"], ["2147483647"], ["2147483648"], ["-2147483648"]]);
        CheckBrowser("trim", Operation("Trim", "text", "text"), [["\uFEFF \tHi\n"], ["\u0085abc\u0085"], [""]]);
        CheckBrowser("point", Operation("CodePoint", "text", "int"), [[-1], [0xd800], [0x10ffff], [0x110000]]);
        CheckBrowser("cast", Operation("CastChecked", "char", "int"), [[-1], [0xd800], [0x10ffff], [0x110000]]);
        CheckBrowser("utf8", Operation("Utf8", "bytes", "text"), [[unicode], [""], ["a\0b"]]);
        CheckBrowser("source-payload", Source("""
            record Section { int tag; bytes data; }
            bytes Write(Section section) {
                return ConcatBytes(Byte(section.tag),section.data);
            }
            public bytes main(string s) {
                var data = Utf8(s);
                return Write(Section(ByteCount(data)%256,data));
            }
            """), [[""], ["\0\n\r\t"], [unicode], ["\u007f\u0080\u07ff\u0800\ud7ff\ue000\uffff\U00010000\U0010ffff"],
                [new string('x', 255)], [new string('\u0080', 128)]]);
        CheckBrowser("decode", Operation("DecodeUtf8", "text", "bytes"),
            [[Encoding.UTF8.GetBytes(unicode)], [new byte[]{0xed, 0xa0, 0x80}], [new byte[]{0xc0, 0xaf}], [Array.Empty<byte>()]]);
        CheckBrowser("hex", Operation("Hex", "text", "bytes"), [[new byte[]{0, 15, 171, 255}], [Array.Empty<byte>()]]);
        CheckBrowser("unhex", Operation("Unhex", "bytes", "text"), [[""], ["0aFf"], ["abc"], ["xz"]]);
        CheckBrowser("byte", Operation("Byte", "bytes", "int"), [[-1], [0], [255], [256]]);
        CheckBrowser("view", Source("public bytes main(bytes data,int start,int count){return Retain(Slice(data,start,count));}"),
            [[new byte[]{5, 6, 7}, 1, 2], [Array.Empty<byte>(), 0, 0], [new byte[]{1}, 1, 1], [new byte[]{1}, 1, int.MaxValue]]);

        foreach (var (port, value) in new (string, object)[] {
            ("int", -42), ("bool", true), ("char", new Rune(0x1f3b8)), ("text", unicode), ("bytes", new byte[]{7, 255}) })
        {
            byte[] empty = OwnedColumn.Empty(port);
            byte[] one = OwnedColumn.Append(port, empty, value);
            byte[] broken = [.. one, 0];
            CheckBrowser("get-" + port, Operation("ColumnGet." + port, port, "bytes", "int"),
                [[one, 0], [empty, 0], [one, -1], [one, 1], [broken, 0]]);
            CheckBrowser("set-" + port, Operation("ColumnSet." + port, "bytes", "bytes", "int", port),
                [[one, 0, value], [one, -1, value], [empty, 0, value], [broken, 0, value]]);
            byte[] wrong = OwnedColumn.Empty(port == "int" ? "bool" : "int");
            byte[] truncated = [.. empty];
            truncated[40] = 1;
            CheckBrowser("append-" + port, Operation("ColumnAppend." + port, "bytes", "bytes", port),
                [[empty, value], [wrong, value], [truncated, value], [new byte[]{0}, value]]);
        }
        byte[] corrupt = OwnedColumn.Append("text", OwnedColumn.Append("text", OwnedColumn.Empty("text"), "ok"), "x");
        corrupt[^1] = 0xff;
        CheckBrowser("bad-tail", Operation("ColumnGet.text", "text", "bytes", "int"), [[corrupt, 0]]);
        CheckBrowser("bad-count", Operation("ColumnCount.text", "int", "bytes"), [[corrupt]]);
        CheckBrowser("extent", Operation("CountAppend", "int", "int", "int"),
            [[0, 1], [1, 1], [-1, 1], [0, ColumnOperation.MaxCount + 1], [ColumnOperation.MaxCount - 1, ColumnOperation.MaxCount]]);
        var data = Enumerable.Range(0, 67).Select(i => (byte)i).ToArray();
        object[][] encoded = [[""], ["AA=="], ["YQ=="], ["YWI="], ["YWJj"], ["+/8="], ["AA==\n"],
            [" YQ=="], ["A"], ["AAAA="], ["YQ"], ["YR=="], ["YWJ="], ["=AAA"], ["A==="], ["===="], ["AA=A"], ["\u0080AAA"]];
        object[][] octets = [[Array.Empty<byte>()], [new byte[]{0}], [new byte[]{251, 255}], [new byte[]{0, 1, 2}], [data]];
        CheckBrowser("base64", Operation("Base64", "text", "bytes"), octets);
        CheckBrowser("unbase64", Operation("Unbase64", "bytes", "text"), encoded);
        CheckBrowser("encoded-base64", Source("public bytes main(bytes b){return Utf8(Base64(b));}"), octets);
        CheckBrowser("decode-base64", Source("public bytes main(bytes b){return Unbase64(Base64(b));}"), octets);
        CheckBrowser("direct-index", Operation("ByteAt", "int", "bytes", "int"),
            [[data, -1], [data, 0], [data, 67], [Array.Empty<byte>(), 0]]);
        CheckBrowser("replace", Operation("ReplaceByte", "bytes", "bytes", "int", "int"),
            [[data, 1, 255], [data, 2, 256], [data, -1, 256], [data, 67, -1], [Array.Empty<byte>(), 0, 7]]);
        CheckBrowser("replace-alias", Source("""
            public bytes main(bytes b) {
                var original = b;
                var edited = ReplaceByte(b,0,127);
                return ConcatBytes(original,edited);
            }
            """), octets);
        CheckBrowser("replace-order", Source("public bytes main(int n){return ReplaceByte(Byte(0),n,256);}"),
            [[0], [1], [-1]]);
        CheckBrowser("byte-first", Source("public int main(bytes data){return ByteAt(data,0);}"), octets);
        CheckBrowser("fold-index", Source("""
            private int Step(int s,int i){return s+i;}
            public int main(int n){return Fold(n,0,Step);}
            """), [[0], [1], [10], [-1], [65536], [65537]]);
        CheckBrowser("fold-bytes", Source("""
            private int Step(int s,int b){return s*257+b;}
            public int main(bytes data){return FoldBytes(data,0,Step);}
            """), octets);
        CheckBrowser("fold-extent", Source("""
            private int Step(int s,int b){return s+b;}
            public int main(bytes data){return FoldBytes(data,1/0,Step);}
            """), [[Array.Empty<byte>()], [new byte[65536]], [new byte[65537]]]);
        CheckBrowser("fold-carrier", Source("""
            private record State { int a; int b; }
            private State Step(State s,int b){return State(s.b,s.a+b);}
            public int main(bytes data){return FoldBytes(data,State(1,2),Step).b;}
            """), octets);
        CheckBrowser("fold-strict", Source("""
            private record State { int a; int b; }
            private State Step(State s,int b){return State(s.a+b,10/b);}
            public int main(bytes data){return FoldBytes(data,State(0,1),Step).a;}
            """), octets);
        var scale = Example("Scale");
        object[][] samples = [[data], [Array.Empty<byte>()], [new byte[]{0}], [new byte[]{4, 3, 2, 1}]];
        CheckBrowser("scale", Package(scale, "SetOps.main"), samples, true);
        CheckBrowser("divide", Package(scale.Replace("total + values[i]", "total + (100 / values[i])"), "SetOps.main"),
            samples, true);
        CheckBrowser("persistent", Source("""
            public int main(bytes input, int index) {
                var values = int[]();
                for (var i = 0; i < ByteCount(input); i++) { values = Append(values, input[i]); }
                var edited = ReplaceAt(values, index, 123);
                return values[index] + edited[index];
            }
            """), [[data, 0], [data, 31], [data, 32], [data, 66], [data, -1], [data, 67]]);

        if (standalone)
        {
            // Compile the source-level probes as well as constructed models.
            object[][] text = [[""], ["A"], ["\0\n\r\t"], [unicode], ["\u007f\u0080\u07ff\u0800\ud7ff\ue000\uffff\U00010000\U0010ffff"]];
            CheckBrowser("source-utf8", Source("public bytes main(string s){return Utf8(s);}"), text);
            CheckBrowser("source-length", Source("public int main(string s){return Length(s);}"), text);
            CheckBrowser("source-byte", Source("public int main(int n){return ByteCount(Byte(n));}"), [[-1], [17], [255], [256]]);
            CheckBrowser("source-array", Source("public int main(int n){var xs=int[]();xs=Append(xs,n);return xs[0];}"),
                [[int.MinValue], [0], [17], [int.MaxValue]]);
            CheckBrowser("format-int", Source("public bytes main(int n){return Utf8(FormatInt(n));}"),
                [[0], [-1], [int.MinValue], [int.MaxValue]]);
            CheckBrowser("hex-roundtrip", Source("public bytes main(bytes data){return Unhex(Hex(data));}"), samples);
            CheckBrowser("utf8-roundtrip", Source("public bytes main(bytes data){return Utf8(DecodeUtf8(data));}"),
                [[Encoding.UTF8.GetBytes(unicode)], [new byte[]{0xe0, 0x80, 0x80}], [new byte[]{0xf0}], [Array.Empty<byte>()]]);
            CheckBrowser("trim-encoded", Source("public bytes main(string s){return Utf8(Trim(s));}"),
                [[""], ["\uFEFF\tHi \n "], ["\u0085text\u0085"], ["\u3000\u2029"]]);
            CheckBrowser("text-range", Source("public bytes main(string s){return Utf8(s[1..3]);}"), text);
            CheckBrowser("byte-slice", Source("public bytes main(bytes b){return Retain(Slice(b,1,2));}"), samples);
            CheckBrowser("bytes-index", Source("public int main(bytes b){return b[0];}"), samples);
            CheckBrowser("page-alias", Source("""
                public int main(bytes input) {
                    var values = int[]();
                    for (var i = 0; i < ByteCount(input); i++) { values = Append(values, input[i]); }
                    var edited = ReplaceAt(values, 32, 123);
                    return values[32] + edited[32];
                }
                """), samples);
            CheckBrowser("checked-mul", Source("public int main(int n){return n*n;}"), [[-12], [46340], [46341], [int.MinValue]]);
            CheckBrowser("checked-div", Source("public int main(int n){return 10/n;}"), [[0], [-2], [3]]);
            foreach (string port in new[] { "int", "bool", "char", "text", "bytes" })
            {
                object item = port switch
                {
                    "int" => -90, "bool" => false, "char" => new Rune(0x10ffff),
                    "text" => unicode, _ => new byte[] { 1, 2, 255 }
                };
                var empty = OwnedColumn.Empty(port);
                var one = OwnedColumn.Append(port, empty, item);
                var many = one;
                for (int i = 1; i < 66; i++) many = OwnedColumn.Append(port, many, item);
                var malformed = (byte[])one.Clone();
                malformed[40] = 0xff;
                var broken = (byte[])many.Clone();
                switch (port)
                {
                    case "bool": broken[^1] = 2; break;
                    case "char": broken[^1] = 1; break;
                    case "text": broken[^1] = 0xff; break;
                    case "bytes": broken[^4] = 0x7f; break;
                    default: broken[8] ^= 1; break;
                }
                object[][] rows = [[one], [many], [empty], [malformed], [broken], [one[..^1]], [new byte[]{1}]];
                CheckBrowser("count-" + port, Operation("ColumnCount." + port, "int", "bytes"), rows);
                foreach (string op in new[] { "ColumnGet", "ColumnAppend", "ColumnSet" })
                    CheckBrowser(op + "-" + port, ColumnEntry(op, port), rows);
            }
            Refuse(() => BrowserWasm.EmitStandalone(Source("public long main(long x){return x;}"), BrowserEntry));
            Refuse(() => BrowserWasm.EmitStandalone(Operation("host.Callback", "int"), BrowserEntry));
            var failureCode = Operation("FailureCode", "int", "int");
            CheckBrowser("observed-argument", failureCode, [[0], [1], [-1], [int.MinValue], [int.MaxValue]]);
            Refuse(() => BrowserWasm.EmitStandalone(failureCode, BrowserEntry, BrowserEntry));
            Refuse(() => BrowserWasm.EmitStandalone(Source("read int Load(); public int main(int n){var x=Load();return Recover(x,n);}"), BrowserEntry));
            ObservationCases((name, model, inputs) => CheckBrowser(name, model, inputs));
            GenericBrowserCases((name, model, inputs) => CheckBrowser(name, model, inputs));
            LineCases((name, model, inputs) => CheckBrowser(name, model, inputs));
            CompositionCases((name, model, inputs) => CheckBrowser(name, model, inputs));
            ByteSeriesCases((name, model, inputs) => CheckBrowser(name, model, inputs));
            TextSeriesCases((name, model, inputs) => CheckBrowser(name, model, inputs));
            ColumnSeriesCases((name, model, inputs, numeric) => CheckBrowser(name, model, inputs, numeric: numeric));
            object[][] unary = [[int.MinValue], [-42], [-1], [0], [1], [42], [int.MaxValue]];
            CheckBrowser("format-length", Source("public int main(int x){return Length(FormatInt(x));}"), unary);
            const string append = "public int main(int x){var items=int[]();items=Append(items,x);return items[0];}";
            CheckBrowser("append-index", Source(append), unary, numeric: Reopen(Compile(append)));
            // Adjacent leaves span the single-byte LEB boundary. The two
            // branches reuse a layout but retain different delayed fields.
            string fields = string.Join(" ", Enumerable.Range(0, 140).Select(i => $"int f{i};"));
            string values = string.Join(",", Enumerable.Range(0, 140));
            CheckBrowser("wide-fields", Source($$"""
                record Wide { {{fields}} }
                record Nested { Wide data; int tag; }
                int Select(Nested p) { return p.data.f127 + p.data.f128 + p.data.f139 + p.tag; }
                public int main(int n) {
                    var data = Wide({{values}});
                    var a = Nested(data, n);
                    var b = Nested(data, 9 / n);
                    return if (n == 0) { Select(a) } else { Select(b) };
                }
                """), [[0], [1], [-3], [int.MaxValue]]);
            object[][] calls = [[1], [0], [-1], [int.MinValue], [int.MaxValue], [2]];
            CheckBrowser("deep-calls", CallChain(observe: false), calls);
            CheckBrowser("deep-recover", CallChain(observe: true), calls);
            IntegerCases((name, model, inputs, numeric) => CheckBrowser(name, model, inputs,
                numeric: numeric ? new ScalarPlan(model.Analyze(BrowserEntry).Plan) : null));
            WordColumnCases((name, model, inputs, numeric) => CheckBrowser(name, model, inputs, numeric: numeric));
            var identity = Source("public bytes main(string s){return Utf8(s);}");
            Refuse(() => BrowserWasm.EmitStandalone(identity, BrowserEntry, BrowserEntry));
            Refuse(() => BrowserWasm.EmitStandalone(identity, "Sample.missing"));
        }

        Refuse(() => BrowserWasm.Emit(Source("public int main(int x){return x;}"), "Sample.private"));
        Refuse(() => BrowserWasm.Emit(Source("public long main(long x){return x;}"), BrowserEntry));
        Refuse(() => BrowserWasm.Emit(Operation("host.Callback", "int"), BrowserEntry));
        Refuse(() => BrowserWasm.Emit(Operation("FailureCode", "int", "int"), BrowserEntry));
    }
}
