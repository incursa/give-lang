// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

static partial class Check
{
    static class StandardLibrary
    {
        internal static IEnumerable<Example> Modules(string root)
        {
            yield return new("qualified-text", """
                namespace Give.Text;
                public int main(int n) { return CodePointAt("a🎸b", n); }
                """, [[-1], [0], [1], [2], [3]], "Give.Text.main");
            yield return new("qualified-forward", """
                /*📦*/ namespace Store /* region */ . _West2 . Labels;
                public int main(int n) { return Price(Item(n)); }
                internal int Price(Item item) { return AddTax(item.amount); }
                private int AddTax(int amount) { return amount + 7; }
                internal record Item { int amount; }
                """, [[-7], [11], [int.MaxValue]], "Store._West2.Labels.main");

            yield return new("qualified-public-record", """
                namespace Store.Inventory;
                public int main(int n) { return Total(Price(n)); }
                public Item Price(int n) { return Item(n + 1); }
                internal int Total(Item item) { return item.amount; }
                public record Item { int amount; }
                """, [[-7], [11], [int.MaxValue]], "Store.Inventory.main");

            // Submit the library file verbatim with a caller in the same unit.
            // No imports are resolved by the test harness or the browser.
            string Library(string file) => File.ReadAllText(Path.Combine(root, "Experiments/TypesBcl", file)) + "\n";
            yield return new("library-search", Library("Characters/Search.gv") + """

                public int main(int n) {
                    var key = if (n < 0) { 'x' } else { '🎸' };
                    return IndexOf("🎻ab🎸",key);
                }
                """, [[-1], [0]], "Give.Characters.main");
            yield return new("library-scalars", Library("Characters/Scalars.gv") + """
                public int main(int n) { return if (IsUnicodeScalar(n)) { 1 } else { 0 }; }
                """, [[-1], [0], [0xd7ff], [0xd800], [0xdfff], [0xe000], [0x10ffff], [0x110000]], "Give.Characters.main");
            yield return new("library-ascii", Library("Characters/Characters.gv") + """
                public int main(int n) { return AsciiDigitValue((char)n); }
                """, [[-1], [48], [65], [90], [97], [122], [0xd800], [0x1f3b8], [0x110000]], "Give.Characters.main");
            yield return new("library-positions", Library("ScalarText/Positions.gv") + """
                public int main(int n) {
                    if (StartsWithAt("a🎸c🎸","🎸c",n)) { return Utf16Width('🎸'); }
                    return IndexOfCharFrom("a🎸c🎸",'🎸',n);
                }
                """, [[-1], [0], [1], [2], [3], [4], [5], [int.MaxValue]], "Give.Text.main");
            yield return new("library-units", Library("ScalarText/Units.gv") + """
                public int main(int n) {
                    var text = "a🎸中";
                    if (n == -1) { return Utf8ByteCount(text); }
                    if (n <= 4) { return Utf16ToScalarOffset(text,n); }
                    return Utf8ToScalarOffset(text,n);
                }
                """, [[-2], [-1], [0], [1], [2], [3], [4], [5], [6], [8], [9]], "Give.Text.main");
            yield return new("require-guard", """
                namespace Limits.Tickets;
                public int main(int n) requires (Allowed(n)) { return Require(n != 1, 12 / (n - 1)); }
                private bool Allowed(int n) { return 12 / n > 0; }
                """, [[-1], [0], [1], [2], [3], [13]], "Limits.Tickets.main");
            yield return new("guarded-result", Header + """
                record Ticket { int cost; int quantity; }
                Ticket Quote(int n) requires (n > 0) { return Ticket(10/(n-1), n); }
                public int main(int n) { return Quote(n).quantity; }
                """, [[-1], [0], [1], [5]]);
            yield return new("module-constants", """
                namespace Fixtures.Prices;
                public int main(int n) { return Offset + n; }
                internal const int Offset = Scale(Seed) + Scale(Seed - 1);
                private int Scale(int n) requires (n > 0) { return Square(n) - 3; }
                private int Square(int n) { return n * n; }
                public const int Seed = 0b_0100;
                """, [[0], [1], [int.MaxValue]], "Fixtures.Prices.main");
            yield return new("constant-record", Header + """
                record Label { string name; char first; int size; }
                const Label Title = Label(Word,Word[0],Length(Word));
                const string Word = "🎸ok";
                const int Letter = CodePointAt(Title.name,1);
                public int main(int n) {
                    if (n == 0) { return (int)Title.first; }
                    return if (n == 1) { Title.size } else { Letter };
                }
                """, [[0], [1], [2]]);
            yield return new("constant-demand", Header + """
                record Price { int quantity; int cost; }
                const bool Ready = true || 1/0 == 0;
                const int Cost = if (Ready) { Price(1 / 0,42).cost } else { 0x7fff_ffff + 1 };
                const int First = Pick(Cost, 1 / 0);
                int Pick(int x, int y) { return x; }
                public int main(int n) { return First + n; }
                """, [[-2], [1], [int.MaxValue]]);
            yield return new("constant-nested-demand", Header + """
                record Item { int price; int tax; }
                record Line { Item item; }
                const int Price = Line(Item(42,1/0)).item.price;
                const Line Saved = if (true) { Line(Item(Price,7)) } else { Line(Item(0,1/0)) };
                public int main(int n) { return Saved.item.price + Saved.item.tax + n; }
                """, [[-1], [0], [int.MaxValue]]);
            yield return new("constant-validators", Header + """
                shape Positive { int low; requires AboveZero; }
                record Range extends Positive { int high; requires Ordered; }
                bool AboveZero(int low) { return low > 0; }
                bool Ordered(int low, int high) { return low < high; }
                const Range Saved = if (true) { Range(2,7) } else { Range(0,1) };
                public int main(int n) { return Saved.high - Saved.low + n; }
                """, [[0], [1], [int.MaxValue]]);
            yield return new("constant-validator-demand", Header + """
                record Unit { int size; requires Valid; }
                record Pair { Unit first; Unit second; }
                int Valid(int size) { return 10 / size; }
                const int Size = Pair(Unit(2),Unit(0)).first.size;
                public int main(int n) { return Size + n; }
                """, [[-2], [1]]);
            foreach (var (id, records) in new[]
            {
                ("first", "record R{int x;} record Pad{int x;}"),
                ("last", "record Pad{int x;} record R{int x;}")
            })
                yield return new("constant-empty-rows-" + id, Header + records + """
                    const int K = if (Count(R[]()) == 0) { 42 } else { 1/0 };
                    public int main(int n) { return K + n; }
                    """, [[-1], [0]]);
            yield return new("constant-empty-generic", Header + """
                record Pad { int x; }
                record Box<T> { T x; }
                const int K = if (Count(Box<int>[]()) == 0) { 42 } else { 1/0 };
                public int main(int n) { return K + n; }
                """, [[-1], [0]]);
            yield return new("constant-empty-validated", Header + """
                record Row { int x; requires Valid; }
                bool Valid(int x) { return x > 0; }
                const Row[] Rows = Row[]();
                public int main(int n) {
                    if (n == 0) { return Count(Rows); }
                    return Append(Rows,Row(n))[0].x;
                }
                """, [[-1], [0], [1]]);
            yield return new("array-validator-dependency", Header + """
                record Row { int x; requires Valid; }
                bool Valid(int x) { return x > Count(Row[]()); }
                public int main(int n) { return Row(n).x; }
                """, [[0], [1]]);
            foreach (var access in new[] { "internal", "public" })
                yield return new("array-concrete-" + access, Header + $$"""
                    {{access}} record Row { int x; }
                    public int main(int n) { return Append(Row[](),Row(n))[0].x; }
                    """, [[0], [1]]);
            yield return new("constant-number-key", Header + """
                record Code { int n; equality(n); ordinal(n); }
                const Code Saved = Code(41);
                int Read(Code code) { return (int)code; }
                const int Value = if (Saved != Code(7) && Read(Saved) == 41) { Read(Saved) } else { 1/0 };
                public int main(int n) { return Value + n; }
                """, [[-41], [1], [int.MaxValue]]);
            yield return new("constant-text-key", Header + """
                record Label { string word; equality(word); }
                const Label Saved = Label("ab");
                const bool Same = Saved == Label("a" + "b");
                const int Value = if (Same && Label("ab") != Label("ac")) { 42 } else { 1/0 };
                public int main(int n) { return Value + n; }
                """, [[-1], [0]]);
            yield return new("constant-key-demand", Header + """
                record Code { char x; equality(x); ordinal(x); }
                record Pair { Code first; Code second; }
                const bool Ready = true || Code((char)(0xD800 + 0)) == Code('a');
                const int Value = if (Ready) { (int)Pair(Code('a'),Code((char)(1/0))).first } else { 1/0 };
                public int main(int n) { return Value + n; }
                """, [[-97], [0]]);
            yield return new("constant-arithmetic", Header + """
                const int Mask = ((-1 >>> 1) & 0xff) ^ (3 << 4);
                const int Limit = -2147483648 % -1;
                const bool Negative = ~Mask < 0 && (Mask >> 1) >= 0;
                public int main(int n) { return if (Negative) { Mask + Limit } else { n }; }
                """, [[-1], [42]]);
            yield return new("constant-char-demand", Header + """
                record Point { int scalar; }
                const Point Value = Point(0xD800);
                const int Safe = if (false) { (int)(char)(0xD800 + 0) } else { 11 };
                public int main(int n) { return if (n < 0) { Safe } else { (int)(char)Value.scalar }; }
                """, [[-1], [0]]);
            yield return new("grouped-char-demand", Header + """
                const int Limit = (int)(char)((0x10_ffff));
                const int Safe = if (true) { Limit } else { (int)(char)((0xD800 + 0)) };
                public int main(int n) { return if (n == 0) { Safe } else { (int)(char)((n + 0xD800)) }; }
                """, [[-1], [0], [1], [2048]]);
            yield return Unary("word-mask", "(x & 0b_0110_1100) | 0X_1A0");
            yield return Unary("signed-hex", "x - -0x8000_0000");
            yield return Unary("decimal-separator", "x + 2_147_483_647");
            yield return Unary("wide-hex", "(int)(x + 0X_8000_0000)");
            yield return Unary("wide-binary", "(int)(x - 0b1000_0000_0000_0000_0000_0000_0000_0000)");
            yield return Unary("wide-negative-hex", "(int)(x + -0x8000_0001)");
            yield return Unary("wide-hex-minimum", "(int)(-0x8000_0000_0000_0000 + 0x7fff_ffff_ffff_ffff + x)");
            yield return new("wide-demanded-cast", Header + """
                const int K = if (true) { 7 } else { (int)(2147483648 + 0) };
                public int main(int n) { return if (n == 0) { K } else { (int)(2147483648 + n) }; }
                """, [[-1], [0], [1]]);
            foreach (var (name, expression) in new[]
            {
                ("hex", "0X_8000_0000 - 1"),
                ("decimal", "2147483648 - 1"),
                ("binary", "1 - 0b1000_0000_0000_0000_0000_0000_0000_0000"),
                ("negative", "-2147483649 + 1"),
                ("borrow", "0x1_0000_0000 - 0xffff_ffff"),
                ("carry", "0xffff_ffff_ffff + 1 - 0x1_0000_0000_0000"),
                ("extremes", "-9223372036854775808 + 9223372036854775807"),
                ("nested", "(int)(0x8000_0000 - 1) - 2147483648"),
                ("skipped-overflow", "(if (true) { 2147483647 } else { 9223372036854775807 + 1 }) + 1 - 1"),
                ("skipped-division", "(if (false) { 1 / 0 + 2147483648 } else { -2147483648 }) - 1 + 1")
            })
                yield return new("constant-wide-" + name, Header +
                    $"const int K=(int)({expression}); public int main(int n){{return K+n;}}", [[-1], [0], [1]]);
            yield return new("tail-binary", Header +
                "int F(int n){if(n<=0x1){return n;}return F(n-0b10);} public int main(int n){return F(n);}",
                [[0], [1], [7], [12]]);
        }

        internal static IEnumerable<Example> ComputedText(string root)
        {
            string assembly = File.ReadAllText(Path.Combine(root, "Experiments/TypesBcl/ScalarText/Assembly.gv")) + "\n";
            yield return new("library-repeat-text", assembly + """
                public int main(int n) { return Length(RepeatText("x🎸",n)); }
                """, [[-1], [0], [1], [2], [3], [7], [16], [33]], "Give.Text.main");
            yield return new("library-replace-char", assembly + """
                public int main(int n) { return CodePointAt(ReplaceChar("🎸a🎸b🎸",'🎸',"aa"),n); }
                """, [[-1], [0], [1], [2], [3], [4], [5], [6], [7], [8]], "Give.Text.main");
            yield return new("formatted-length", Header + "public int main(int x){return Length(FormatInt(x));}",
                [[int.MinValue], [-9999], [-10], [-1], [0], [1], [10], [9999], [int.MaxValue]]);
            yield return new("formatted-digits", Header + """
                public int main(int n) {
                    var text = FormatInt(n);
                    var sum = 0;
                    foreach (char c in text) { sum += (int)c; }
                    return sum + (int)text[^1];
                }
                """, [[int.MinValue], [-3000], [-1], [0], [1], [1234], [int.MaxValue]]);
            yield return new("scalar-construction", Header + """
                public int main(int n) {
                    var value = CodePoint(n);
                    return 10 * Length(value) + ByteCount(Utf8(value));
                }
                """, [[-1], [0], [127], [128], [2047], [2048], [0xd7ff], [0xd800], [0xdfff],
                    [0xe000], [0xffff], [0x10000], [0x10ffff], [0x110000]]);
            yield return new("text-ranges", Header + """
                public int main(int n) {
                    var source = "a🎸中";
                    var a = source[..n];
                    var b = source[n..];
                    var result = Concat(a,b);
                    if (result != source) { return -1; }
                    return 10 * Length(a) + CodePointCount(source[^n..]);
                }
                """, [[int.MinValue], [-1], [0], [1], [2], [3], [4], [int.MaxValue]]);
            yield return new("text-tail", Header + """
                string Build(int n, string text) {
                    if (n <= 0) { return text; }
                    return Build(n-1,text + '🎸');
                }
                public int main(int n) { return Length(Build(n,"a")); }
                """, [[-1], [0], [1], [2], [31]]);
            yield return new("text-carry", Header + """
                public int main(int n) {
                    var text = "🎸a";
                    foreach (var c in text) { text += c; }
                    text += n;
                    return if (text == '🎸' + "a🎸a" + FormatInt(n)) { Length(text) } else { -1 };
                }
                """, [[int.MinValue], [-1], [0], [1], [1234], [int.MaxValue]]);
            yield return new("text-failure-order", Header + """
                public int main(int n) { return Length(CodePoint(n) + FormatInt(1/n)); }
                """, [[-1], [0], [1], [0xd800], [0x1f3b8], [int.MaxValue]]);
            yield return new("text-record-choice", Header + """
                record Label { string value; string unused; }
                Label Make(int n) requires (n >= 0) { return Label("x"+n,CodePoint(-1)); }
                public int main(int n) {
                    var label = if (n == -1) { Label("",CodePoint(-1)) } else { Make(n) };
                    return Length(label.value);
                }
                """, [[-2], [-1], [0], [1], [10], [int.MaxValue]]);
            yield return new("text-constant", Header + """
                const string Word = CodePoint(0x1f3b8) + FormatInt(-123);
                const string Middle = Word[1..^1];
                const string K = if (Middle == "-12") { "x" + Word } else { CodePoint(-1) };
                public int main(int n) { return CodePointAt(K,n); }
                """, [[-1], [0], [1], [2], [3], [4], [5], [6]]);
            yield return new("text-column", Header + """
                const string[] Words = Append(Append(Append(string[](),"ab"),""),"中🎸");
                const string[] Saved = ReplaceAt(Words,2,Words[0] + '🎸');
                string[] Change(string[] old, int n) {
                    return Append(ReplaceAt(old,n,FormatInt(n)),"done");
                }
                public int main(int n) {
                    var items = Change(Saved,n);
                    var total = 0;
                    foreach (string item in items) { total = 7 * total + Length(item); }
                    return total + Count(items) + Length(Saved[n]) + (int)items[^1][0];
                }
                """, [[-1], [0], [1], [2], [3], [int.MaxValue]]);
        }

        internal static IEnumerable<Example> Collections(string root)
        {
            var samples = File.ReadAllText(Path.Combine(root, "Experiments/ArrayExamples/Samples.gv")) + "\n";
            yield return new("library-saved-arrays", samples + """
                public int main(int n) {
                    if (n < 0) { return Difference(n); }
                    if (n > 3) { return SavedSize(n); }
                    return FromEnd(n);
                }
                """, [[int.MinValue], [-2], [-1], [0], [1], [2], [3], [4]], "Samples.main");
            var warehouse = File.ReadAllText(Path.Combine(root, "Experiments/CollectionContracts/WarehouseBins.gv")) + "\n";
            yield return new("library-stock-change", warehouse + """
                public int main(int n) {
                    var result = Change(Starting,0,n);
                    return result[0] - Starting[0];
                }
                """, [[int.MinValue], [-9], [-8], [-1], [0], [10], [int.MaxValue]], "Warehouse.main");
            yield return new("constant-byte-window", Header + """
                const bytes Data = ConcatBytes(Utf8("ab🎸"),Unhex("Ff00"));
                public const bytes Window = Retain(Data[1..^1]);
                const bytes Edit = ReplaceByte(Window,0,255);
                const int Last = Edit[^1];
                public int main(int n) { return Window[n] + Edit[n] + Last; }
                """, [[-1], [0], [1], [2], [3], [4], [5], [6]]);
            yield return new("constant-text-columns", Header + """
                const string[] Words = Append(Append(string[](),"🎸"),"abc");
                const char[] Letters = Append(char[](),Words[0][0]);
                const bool[] Flags = Append(bool[](),Length(Words[0]) == 2);
                public int main(int n) {
                    return if (Flags[0]) { (int)Letters[0] + Length(Words[n]) } else { -1 };
                }
                """, [[-1], [0], [1], [2]]);
            yield return new("constant-array-record", Header + """
                public record Row { int[] data; bytes stamp; }
                public const Row Saved = Row(Append(int[](),-2147483648),Byte(7));
                const int First = Saved.data[0];
                public int main(int n) {
                    var current = ReplaceAt(Saved.data,0,n);
                    return if (n < 0) { First } else { current[0] + Saved.stamp[0] };
                }
                """, [[-1], [0], [9], [int.MaxValue]]);
            // Cross the emitter's chunk boundary and check both sides of it.
            string digits = string.Concat(Enumerable.Range(0, 257).Select(i => (i % 256).ToString("x2")));
            yield return new("constant-large-bytes", Header +
                $"const bytes K=Unhex(\"{digits}\"); public int main(int n){{return K[n];}}",
                [[0], [1], [126], [127], [128], [129], [254], [255], [256], [257]]);
            var buffer = File.ReadAllText(Path.Combine(root, "Experiments/TypesBcl/Binary/Buffer.gv")) + "\n";
            yield return new("library-byte-window", buffer + """
                public int main(int n) {
                    var data = AppendBytes(Utf8("é🎸"),Byte(255),7);
                    return ByteAt(ByteSlice(data,n,2),1);
                }
                """, [[int.MinValue], [-1], [0], [1], [2], [3], [4], [5], [6], [int.MaxValue]], "Give.Binary.main");
            yield return new("library-byte-patch", buffer + """
                public int main(int n) {
                    var original = Unhex("10203040506070");
                    var value = if (n == 0) { Utf8("") } else {
                        if (n == 7) { original } else {
                            if (n < 4) { Unhex("aBcdEF90") } else { Unhex("aBcd") }
                        }
                    };
                    var offset = if (n == 7) { 0 } else { n };
                    var result = WriteBytesAt(original,offset,value);
                    return original[4] + result[4];
                }
                """, [[-1], [0], [1], [2], [3], [4], [5], [6], [7], [8]], "Give.Binary.main");
            yield return new("byte-utf8", Header + """
                public int main(int n) {
                    return Utf8("\u0000\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF")[n];
                }
                """, Enumerable.Range(-1, 22).Select(i => new[] { i }).ToArray());
            yield return new("byte-hex", Header + """
                string Data(int n) {
                    if (n == -1) { return "0"; }
                    if (n == -2) { return "xx"; }
                    return if (n < 0) { "00 FF" } else { "00ff1A2b3c4d5e6f" };
                }
                public int main(int n) { return ByteAt(Unhex(Data(n)),n); }
                """, Enumerable.Range(-3, 13).Select(i => new[] { i }).ToArray());
            yield return new("byte-record", Header + """
                public record Packet { int size; bytes contents; }
                internal Packet Make(int n) requires (n >= 0) { return Packet(n,Byte(n)); }
                public int main(int n) {
                    var data = Make(n);
                    if (n > 500) { return data.size; }
                    return data.contents[0];
                }
                """, [[-1], [0], [42], [255], [256], [501]]);
            yield return new("byte-read", Header + """
                public int main(int n) {
                    var data = Unhex("00FEff");
                    if (n < 0) { return ByteAt(data,n); }
                    return data[n];
                }
                """, [[-1], [0], [1], [2], [3]]);
            yield return new("byte-range", Header + """
                public int main(int n) {
                    var data = ConcatBytes(Utf8("abc"),Byte(255));
                    view window = data[^n..^0];
                    var sum = 0;
                    foreach (var x in window) { sum += x; }
                    return sum + ByteCount(Retain(window));
                }
                """, [[int.MinValue], [-1], [0], [1], [2], [4], [5], [int.MaxValue]]);
            yield return Unary("byte-check", "ByteAt(ReplaceByte(Utf8(\"ab\"),1,x),1)");
            yield return Unary("byte-index-fault", "ByteCount(ReplaceByte(Utf8(\"ab\"),-1,12/x))");
            yield return Unary("array-first", "Append(int[](),x)[0]");
            yield return Unary("array-construction-fault", "Count(Append(int[](),1/x))");
            yield return Unary("array-replace-fault", "Count(ReplaceAt(Append(int[](),0),-1,12/x))");
            yield return new("array-snapshot", Header + """
                int[] Build(int n) {
                    int[] items = int[]();
                    for (var i = 0; i < n; i++) { items = Append(items,i + 1); }
                    return items;
                }
                public int main(int n) {
                    var items = Build(n);
                    var original = items;
                    foreach (var item in items) { items = Append(items,item + 10); }
                    items = ReplaceAt(items,0,42);
                    return original[0] + items[0] + items[^1] + Count(items);
                }
                """, [[-1], [0], [1], [2], [5], [35]]);
            yield return new("array-choices", Header + """
                public record Row { int[] data; int index; }
                public Row Start(int n) { return Row(Append(int[](),n),0); }
                public int main(int n) {
                    var row = Start(n);
                    var a = if (n < 0) { int[]() } else { row.data };
                    if (12 / n > 2) { a = Append(a,42); }
                    return a[^1];
                }
                """, [[-1], [0], [1], [2], [5], [7]]);
            yield return new("array-elements", Header + """
                public int main(int n) {
                    var flags = Append(bool[](),n > 0);
                    var letters = Append(char[](),(char)n);
                    var words = Append(Append(string[](),"🎸"),"word");
                    var total = 0;
                    foreach (var word in words) { total += Length(word); }
                    return if (flags[0]) { total + (int)letters[0] } else { total };
                }
                """, [[-1], [0], [48], [0xd800], [0x1f3b8]]);
            yield return new("array-call-name", Header +
                "int Append(int n){return n+1;} public int main(int n){return Append(n);}", [[-1], [0], [1]]);
            yield return new("text-reverse-index", Header +
                "public int main(int n){return (int)\"x🎸y\"[^n];}", [[-1], [0], [1], [2], [3], [4], [int.MinValue]]);
        }

        internal static IEnumerable<Example> Examples()
        {
            yield return new("empty-arguments", Header + "public int main(){return 42;}", [[]]);
            yield return Unary("identity", "x");
            yield return new("case-sensitive-name", Header +
                "int sum(int a,int b){return a+b;} public int main(){return sum(7,3);}", [[]]);
            yield return new("field-namespace", Header +
                "record P{int Sum;} public int main(int x){var value=P(x);return value.Sum;}", [[-1],[0],[42]]);
            yield return new("contextual-local", Header +
                "public int main(int text){var int=text;return int;}", [[-3],[0],[5]]);
            yield return new("tail-down", Header +
                "int Total(int n,int a){if(n<=0){return a;}return Total(n-1,a+n);} public int main(int n){return Total(n,0);}",
                [[-5],[0],[1],[3],[42],[512]]);
            yield return new("tail-choice", Header +
                "int Total(int n,int a){return if(n<=0){a}else{Total(n-1,a+n)};} public int main(int n){return Total(n,0);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-else", Header +
                "int Total(int n,int a){if(n>0){return Total(n-1,a+n);}else{return a;}} public int main(int n){return Total(n,0);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-cap", Header +
                "int Total(int n,int a){if(n<=0 || a>3){return a;}return Total(n-1,a+n);} public int main(int n){return Total(n,0);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-stride", Header +
                "int Walk(int i,int end,int acc){if(i<end && acc<22){return Walk(i+2,end,acc+i);}return acc;} public int main(int n){return Walk(0,n,11);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-swap", Header +
                "int Turn(int x,int n,int y){if(n<=0){return x;}return Turn(y,n-1,x);} public int main(int n){return Turn(7,n,9);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-flag", Header +
                "bool Flip(int n,bool b){if(n<=0){return b;}return Flip(n-1,!b);} public int main(int n){return if(Flip(n,false)){3}else{4};}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-text", Header +
                "string F(int n,string s){if(n<=0){return s;}return F(n-1,\"🎸\");} public int main(int n){return Length(F(n,\"A\"));}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-dormant", Header +
                "int F(int n,int x){if(n<=0){return 1;}return F(n-1,x/0);} public int main(int n){return F(n,0);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-overflow", Header +
                "int F(int n){if(n>=2147483647){return 7;}return F(n+2);} public int main(int n){return F(2147483646);}",
                [[0]]);
            yield return new("tail-entry", Header +
                "public int main(int n){return if(n>0){main(n-1)}else{19};}",
                [[0],[1],[10],[12000]]);
            yield return new("tail-group", Header +
                "int F(int n){if(n<=0 || n==1){return 7;}return F((n)-(1));} public int main(int n){return F(n);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-demand", Header +
                "int F(int n,int x){if(n<=0){return x;}return F(n-1,1/n);} public int main(int n){return F(n,1/n);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-parentheses", Header +
                "int F(int n){if(n<=0){return 1;}return (F(n-1));} public int main(int n){return F(n);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-guard", Header +
                "int F(int n){if(n>0 && 10/n>1){return F(n-1);}return n;} public int main(int n){return F(n);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-dependency", Header +
                "int F(int n,int b){if(n<=0){return b;}return F(n-1,AddTwo(b));} int AddTwo(int x){return x+2;} public int main(int n){return F(n,7);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-checked", Header +
                "int F(int n,int b){if(n<=0){return b;}return F(n-1,b+2);} public int main(int n){return F(n,2147483646);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-negative-bound", Header +
                "int F(int n,int b){if(n<=-2){return b;}return F(n-2,b+n);} public int main(int n){return F(n,1);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-extra", Header +
                "int F(int n,int b){if(n>0 && b<3 && n<5){return F(n-1,b+1);}return b;} public int main(int n){return F(n,0);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("tail-bound-fault", Header +
                "int F(int n){if(n<=0){return 7;}return F(n-1);} public int main(int n){return F(10/n);}",
                [[-2],[0],[1],[2],[5],[9]]);
            yield return new("assignment", Header +
                "public int main(int x){var y = x; y = y + 1; return y;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("updates", Header +
                "public int main(int n){var y=n;var z=y;y*=3;y++;y-=1;return z+y;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("bool-update", Header +
                "public int main(int n){var y=n>2;y=!y;return if(y){2}else{1};}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("replaced-fault", Header +
                "public int main(int n){var y=1/n;y=7;return y;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("saved-fault", Header +
                "public int main(int n){var y=1/n;var z=y;y=7;return z;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("record-result", Header +
                "record Row {int amount;} Row Wrap(int x){return Row(x);} public int main(int n){return Wrap(n).amount;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("swap-fields", Header +
                "record P{int a;int b;} public int main(int n){var p=P(n,7);p=P(p.b,p.a);return p.a-p.b;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("record-unused", Header +
                "record P{int a;int b;} P Wrap(int x){return P(1/x,7);} public int main(int n){return Wrap(n).b;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("record-used", Header +
                "record P{int a;int b;} P Wrap(int x){return P(1/x,7);} public int main(int n){return Wrap(n).a;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("record-rotation", Header +
                "record P{int a;int b;} P Flip(P x){return P(x.b,x.a);} public int main(int n){var p=Flip(P(4,n));return p.a-p.b;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("chosen-record", Header +
                "record P{int a;int b;} P Wrap(int x){return if(x){P(1/x,7)}else{P(3,42)};} public int main(int n){return Wrap(n).a;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("assignment-multiply", Header +
                "public int main(int n){var x=n; x=x*2; return x;}",
                [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
            yield return new("counted", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){y+=i;}return y;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("negative-start", Header +
                "public int main(int n){var y=0;for(var i=-2;i<n;i++){y+=i;}return y;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("typed-index", Header +
                "public int main(int n){var y=0;for(int i=1;i<n;i++){var d=i*2;y+=d;}return y;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("nested-loops", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){for(var j=0;j<i;j++){y+=i+j;}}return y;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("branch-loop", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i%2==0){y+=i;}else{y--;}}return y;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("dormant-bound", Header +
                "public int main(int n){var a=1;for(var i=0;i<1/n;i++){a=a+i;}return if(n){a}else{5};}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("failed-bound", Header +
                "public int main(int n){var a=1;for(var i=0;i<1/n;i++){a=a+i;}return a;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("reset-after-loop", Header +
                "public int main(int n){var y=1;for(var i=0;i<n;i++){y=1/0;} y=3;return y;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("update-branch", Header +
                "public int main(int n){var x=7;if(n==0){x=0;}else{x=9;}return x;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("terminal-branch", Header +
                "public int main(int x){if (x < 0) {return -x;} else {return x;}}",
                [[int.MinValue], [-7], [0], [5], [int.MaxValue]]);
            yield return new("test-fault", Header +
                "public int main(int n){if(1/n>0){return n;}else{return 3;}}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("write-fault", Header +
                "public int main(int n){var x=7;if(1/n>0){x=0;}else{x=9;}return x;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("dormant-write", Header +
                "public int main(int n){var x=7;if(1/n>0){x=0;}else{x=9;}return 7;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("arm-scope", Header +
                "public int main(int n){var x=7;if(n==0){var y=2;x=y;}else{var y=3;x=y;}return x;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("fibonacci", Header +
                "public int main(int n){var a=1;var b=0;for(var i=0;i<n;i++){var old=a;a=a+b;b=old;}return b;}",
                [[-1], [0], [1], [2], [5], [10], [46], [47]]);
            yield return new("loop-helper", Header +
                "int Squares(int n){var total=0;for(var i=1;i<n;i++){total+=i*i;}return total;} public int main(int n){return Squares(n)+1;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("explicit-range", Header +
                "public int main(int n){var v=1;for(var i=n-2;i<n;i++){v+=i;}return v;}",
                [[int.MinValue], [-1], [0], [5], [int.MaxValue]]);
            yield return new("condition-local", Header +
                "public int main(int n){if(n>0){var x=n+1;return x;}else{var x=42;return x;}}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("early-terminal", Header +
                "public int main(int n){if(n>0)return n;else return -n;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("loop-update-overflow", Header +
                "public int main(int n){var x=2147483646;for(var i=0;i<n;i++){x++;}return x;}",
                [[-2], [0], [1], [3], [8]]);
            yield return new("short-range", Header +
                "public int main(){var v=0;for(var i=2147483646;i<2147483647;i++){v=i;}return v;}",
                [[]]);
            yield return new("text-length", Header +
                "public int main(int x){return Length(\"hello\") + x;}",
                [[0], [-1], [int.MaxValue]]);
            yield return new("empty-text", Header +
                "public int main(){return Length(\"\");}",
                [[]]);
            yield return new("scalar-count", Header +
                "public int main(){return CodePointCount(\"a🎸é\");}",
                [[]]);
            yield return new("scalar-at", Header +
                "public int main(int n){return CodePointAt(\"a🎸e\",n);}",
                [[int.MinValue], [-1], [0], [1], [2], [3], [int.MaxValue]]);
            yield return new("char-index", Header +
                "public int main(int n){return (int)\"a🎸e\"[n];}",
                [[int.MinValue], [-1], [0], [1], [2], [3], [int.MaxValue]]);
            yield return new("char-literal", Header +
                "public int main(){return (int)'🎸';}",
                [[]]);
            yield return new("char-escape", Header +
                "public int main(){return (int)'\\u00e9';}",
                [[]]);
            yield return new("supplementary-escape", Header +
                "public int main(){return (int)'\\U0001F3B8';}",
                [[]]);
            yield return new("newline-char", Header +
                "public int main(){return (int)'\\n';}",
                [[]]);
            yield return new("surrogate-pair", Header +
                "public int main(){return CodePointAt(\"\\uD83C\\uDFB8\",0);}",
                [[]]);
            yield return new("json-escapes", Header +
                "public int main(){return Length(\"ab\\r\\n\\\\\\\"{}\");}",
                [[]]);
            yield return new("chosen-text", Header +
                "public int main(int n){string s=if(n){\"hello\"}else{\"🎸\"};return Length(s)*10+CodePointCount(s);}",
                [[-2], [0], [1], [3]]);
            yield return new("rebound-text", Header +
                "public int main(int n){var s=\"abc\";var t=s;s=\"🎸\";return Length(t)+Length(s);}",
                [[-2], [0], [1], [3]]);
            yield return new("function-text", Header +
                "string Pick(int n){return if(n){\"a🎸\"}else{\"hello\"};} int Size(string s){return Length(s);} public int main(int n){return Size(Pick(n));}",
                [[-2], [0], [1], [3]]);
            yield return new("text-equivalent", Header +
                "public int main(int n){var s=if(n){\"🎸\"}else{\"a\"};return if(s==\"\\uD83C\\uDFB8\"){4}else{0};}",
                [[-2], [0], [1], [3]]);
            yield return new("text-inequality", Header +
                "public int main(int n){var s=if(n){\"🎸\"}else{\"a\"};return if(s!=\"a\"){2}else{1};}",
                [[-2], [0], [1], [3]]);
            yield return new("text-traversal", Header +
                "public int main(int n){var total=0;foreach(var c in \"a🎸b\"){total+=(int)c;}return total;}",
                [[-2], [0], [1], [3]]);
            yield return new("typed-traversal", Header +
                "public int main(int n){var total=0;foreach(char c in \"abc\"){if(c!='b'){total++;}}return total;}",
                [[-2], [0], [1], [3]]);
            yield return new("empty-traversal", Header +
                "public int main(int n){var total=0;foreach(var c in \"\"){total++;}return total;}",
                [[-2], [0], [1], [3]]);
            yield return new("stable-traversal", Header +
                "public int main(int n){var s=\"abc\";var total=0;foreach(var c in s){s=\"\";total++;}return total;}",
                [[-2], [0], [1], [3]]);
            yield return new("scalar-sum", Header +
                "public int main(int n){var s=\"a🎸e\";var total=0;for(var i=0;i<CodePointCount(s);i++){total+=(int)s[i];}return total;}",
                [[-2], [0], [1], [3]]);
            yield return new("text-field", Header +
                "record Item{string name;int count;} public int main(int n){return Length(Item(\"🎸\",n).name);}",
                [[-2], [0], [1], [3]]);
            yield return new("char-result", Header +
                "char Letter(string s,int i){return s[i];} public int main(int n){return (int)Letter(\"abc\",n);}",
                [[int.MinValue], [-1], [0], [1], [2], [3], [int.MaxValue]]);
            yield return new("chosen-point", Header +
                "public int main(int n){return if(n){CodePointAt(\"a\",n)}else{8};}",
                [[int.MinValue], [-1], [0], [1], [2], [3], [int.MaxValue]]);
            yield return new("empty-point", Header +
                "public int main(int n){return if(n){Length(\"hi\")}else{CodePointAt(\"\",n)};}",
                [[-2], [0], [1], [3]]);
            yield return new("return-guard", Header +
                "public int main(int n){if(n<0){return -n;}return n;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("demanded-guard", Header +
                "public int main(int n){if(1/n==1){return 5;}return 5;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("fallthrough-arm", Header +
                "public int main(int n){if(n>0){var x=1;return x;}else{var y=2;}return 5;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("loop-search", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i==3){return 99;}y+=i;}return y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("failed-search-bound", Header +
                "public int main(int n){var y=0;for(var i=0;i<1/n;i++){return 2;}return 5;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("loop-break", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i==1){break;}y++;}return y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("loop-continue", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i%2==0){continue;}y+=i;}return y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("failed-continue", Header +
                "public int main(int n){var y=0;for(var i=0;i<4;i++){if(1/n>0){continue;}y+=i;}return y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("dormant-continue", Header +
                "public int main(int n){var y=0;for(var i=0;i<4;i++){if(1/n>0){continue;}y+=i;}return 7;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("failed-break", Header +
                "public int main(int n){var y=0;for(var i=0;i<4;i++){if(1/n>0){break;}y+=i;}return y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("both-jumps", Header +
                "public int main(int n){var y=0;for(var i=0;i<4;i++){if(i%2==0){continue;}if(i>2){break;}y+=i;}return y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("reused-block-name", Header +
                "public int main(int n){var x=2;{var y=n;x+=y;}var y=3;return x+y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("block-return", Header +
                "public int main(int n){{return n;}}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("immediate-return", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){return 42;}return 23;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("loop-return-arms", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i>0)return 1;else return -1;}return 9;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("inner-break", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){for(var j=0;j<n;j++){if(j==1){break;}y++;}}return y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("foreach-continue", Header +
                "public int main(int n){var y=0;foreach(var c in \"a🎸b\"){if(c=='🎸'){continue;}y+=(int)c;}return y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("nested-break", Header +
                "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i>1){if(i>2){break;}}y++;}return y;}",
                [[-2], [0], [1], [3], [6]]);
            yield return new("multiple-guards", Header +
                "public int main(int n){if(n==0){return 5;}if(n==1){return 9;}return 2;}",
                [[-2], [0], [1], [3], [6]]);
            yield return Unary("precedence", "x + 2 * 3 - 6");
            yield return Unary("group", "(x + 2) * 3 - 6");
            yield return Unary("right-group", "x - (4 - 3)");
            yield return Unary("checked-intermediate", "(x + 1) - 1");
            yield return Unary("signed-remainder", "x % -1");
            yield return Unary("division", "x / -1");
            yield return Unary("zero-divisor", "64 / x");
            yield return Unary("zero-remainder", "64 % x");
            yield return Unary("unary", "if (x < 0) { -x } else { +x }");
            yield return Unary("branch", "if (x == 0) { 27 } else { 99 / x }");
            yield return Unary("nested-branch", "if (x <= -7) { x } else { if (x >= 7) { 7 } else { x * x } }");
            yield return Unary("and", "if (x != 0 && 21 / x > 0) { 1 } else { 0 }");
            yield return Unary("or", "if (x == 0 || 21 / x < 0) { 1 } else { 0 }");
            yield return Unary("not", "if (!(x < 7)) { x } else { 7 }");
            yield return Unary("boolean-choice", "if (if (x == 0) { true } else { x < 5 }) { 1 } else { 0 }");
            yield return Unary("integer-test", "if (x) { 2 } else { 3 }");
            yield return Unary("left-shift", "x << 31");
            yield return Unary("unsigned-shift", "x >>> 1");
            yield return Unary("signed-shift", "x >> 1");
            yield return Unary("shift-bounds", "1 << x");
            yield return Unary("left-fault", "(x / 0) + (x + 1)");
            yield return Unary("right-fault", "(x + 1) + (x / 0)");
            yield return new("unused-argument", Header + "int F(int a,int b){return a;} " +
                "public int main(int n){return F(42,1/n);}", [[0], [2]]);
            yield return new("demand", Header + "int F(int a,int b){return if (a) {b} else {0};} " +
                "public int main(int n){return F(n,1/n);}", [[0], [1], [2]]);
            yield return new("unused-field", Header + "record P {int a; int b;} " +
                "public int main(int n){return P(1/n,2).b;}", [[0], [2]]);
            yield return new("dormant-local", Header + "public int main(int n){var bad=1/n;return if(n){bad}else{7};}",
                [[0], [1], [7]]);
            yield return new("record-argument", Header +
                "record P { int a; int b; } int Combine(P p){return p.a+p.b;} public int main(int n){return Combine(P(n,1));}",
                [[0], [-5], [12], [int.MinValue]]);
            yield return new("record-forward", Header +
                "public int main(int n){return Combine(P(n,1));} int Combine(P p){return p.a+p.b;} record P { int a; int b; }",
                [[0], [-5], [12], [int.MinValue]]);
            yield return new("typed-fields", Header +
                "record P { int a; bool b; } int Pick(P p, int n){return if(p.b){p.a}else{n};} public int main(int n){return Pick(P(n,n<0),1);}",
                [[0], [-5], [12], [int.MinValue]]);
            yield return new("predicate-result", Header +
                "bool Signed(int n){return n < 0;} public int main(int n){return if (Signed(n)) {-n} else {n};}",
                [[0], [-5], [12], [int.MinValue]]);
            yield return new("predicate-local", Header +
                "public int main(int n){var isNeg=n<0; return if(isNeg){-n}else{n};}",
                [[0], [-5], [12], [int.MinValue]]);
            yield return new("predicate-argument", Header +
                "int F(bool x, int y){return if(x){y}else{0};} public int main(int n){return F(n<0,n);}",
                [[0], [-5], [12], [int.MinValue]]);
            yield return new("named-local", Header +
                "record Q{int n;} public int main(int n){Q q=Q(n);return q.n;}",
                [[0], [-5], [12], [int.MinValue]]);
            yield return new("forward-multiple", Header +
                "record V { int a; int b; } int F(V v, int x, V w){return v.b*w.a + x;} public int main(int n) { return F(V(n,2),n,V(7,2)); }",
                [[0], [-5], [12], [int.MinValue]]);
            yield return new("bad-field-dormant", Header +
                "record P {int a; int b;} int Pick(P p){return p.b;} public int main(int n){var p=P(1/n,4);return Pick(p);}",
                [[0], [-5], [12], [int.MinValue]]);
            yield return Unary("bits", "((~x & 255) | 256) ^ 63");
            yield return new("two-parameters", Header + "public int main(int x, int y){return x / y;}",
                [[5, 2], [-5, 2], [5, -2], [0, 0], [int.MinValue, -1]]);
            yield return new("locals", Header + "public int main(int x){int y = x + 1; var twice = y + y; return twice;}",
                [[-1], [0], [12], [int.MaxValue]]);
            yield return new("record", Header + "record Pair { int left; int right; } " +
                "public int main(int n){var p = Pair(n,3);return p.right - p.left;}", [[2], [-7], [int.MinValue]]);
            yield return new("projection", Header + "record V { int x; int y; } " +
                "public int main(int n){return V(2,n * n).y;}", [[2], [-8], [50000]]);
            yield return new("forward", Header + "public int main(int x){return Shift(Scale(x,3),1);} " +
                "int Shift(int x, int n){return x + n;} int Scale(int x, int y){return x * y;}", [[1], [3], [int.MaxValue]]);
            yield return new("mixed", Header + "record Point { int x; int y; } " +
                "int Diff(int a, int b){return a - b;} public int main(int n) { " +
                "var p = Point(n,7); return if (p.x > p.y) { Diff(p.x,p.y) } else { Diff(p.y,p.x) }; }", [[-7], [7], [19]]);
            yield return new("trivia", "/*🎸*/\r\n" + Header + "public int main(int x){ // 💡\nreturn x * 2; } /*end*/", [[5]]);
            yield return Unary("large-body", "x" + string.Concat(Enumerable.Repeat(" + 1", 14)));
            foreach (var n in new[] { int.MinValue, -8193, -8192, -65, -64, -1, 0, 63, 64, 127, 128, 8191, 8192, int.MaxValue })
                yield return new($"signed-{n}", Header + $"public int main(){{return {n};}}", [[]]);
        }

        internal static readonly (string Id, string Code, string Body)[] Malformed = [
            ("missing-expression", "MS2004", "public int main(){return 1 + ;}"),
            ("missing-brace", "MS2001", "public int main(){return 2;"),
            ("comment-edit", "MS2001", "/*🎸*/ public int main(){return (3 + 4;}"),
            ("bad-character", "MS1001", "public int main(){return @;}"),
            ("missing-call-argument", "MS2005", "public int main(){return F(1,,2);} int F(int x,int y){return x+y;}"),
            ("unclosed-comment", "MS1002", "public int main(){return 1;} /*unfinished"),
            ("wrong-record", "MS3058", "record A { int x; } record B {int x;} int F(A a){return a.x;} public int main(int n){return F(B(n));}"),
            ("wrong-update", "MS5108", "public int main(int n){var y=n;y+=true;return y;}"),
            ("readonly-parameter", "GV2043", "public int main(int n){n=n+1;return n;}"),
            ("wrong-assignment", "MS5109", "public int main(int n){var y=n;y=true;return y;}"),
            ("record-result-type", "MS3058", "record P{int a;int b;} record Q{int a;int b;} P Wrap(int x){return Q(x,7);} public int main(int n){return Wrap(n).b;}"),
            ("unknown-write", "GV2043", "public int main(int n){x=3;return n;}"),
            ("escaped-index", "MS5105", "public int main(int n){var y=0;for(var i=0;i<n;i++){y+=1;}return i;}"),
            ("changed-bound", "GV2034", "public int main(int n){var y=n;for(var i=0;i<y;i++){y+=i;}return y;}"),
            ("wrong-increment", "GV2033", "public int main(int n){var y=0;for(var i=0;i<n;j++){y+=1;}return y;}"),
            ("wrong-test", "GV2033", "public int main(int n){var y=0;for(var i=0;j<n;i++){y+=1;}return y;}"),
            ("boolean-bound", "GV2034", "public int main(int n){var y=0;for(var i=0;i<true;i++){y+=1;}return y;}"),
            ("assigned-index", "GV2043", "public int main(int n){var y=0;for(var i=0;i<n;i++){y+=i;i++;}return y;}"),
            ("escaped-arm", "MS5105", "public int main(int n){var x=7;if(n==0){var y=2;x=y;}return y;}"),
            ("loop-type", "GV2033", "public int main(int n){var s=0;for(bool i=0;i<n;i++){s++;}return s;}"),
            ("unreachable-branch", "GV2041", "public int main(int n){if(n){return 7;}else{return 1;}return 2;}"),
            ("illegal-escape", "GV2020", "public int main(){return Length(\"bad\\q\");}"),
            ("high-surrogate", "GV2020", "public int main(){return Length(\"bad\\uD83C\");}"),
            ("low-surrogate", "GV2020", "public int main(){return Length(\"bad\\uDFB8\");}"),
            ("nonpair-surrogate", "GV2020", "public int main(){return Length(\"bad\\uD83C\\u0042\");}"),
            ("text-increment", "GV2121", "public int main(){var s=\"x\";s++;return Length(s);}"),
            ("text-add-left", "MS5108", "public int main(){return Length(2+\"x\");}"),
            ("text-add-right", "MS5108", "public int main(){return Length(\"🎸\"+false);}"),
            ("text-concat-type", "MS5108", "public int main(){return Length(Concat(\"x\",1));}"),
            ("text-format-type", "MS5108", "public int main(){return Length(FormatInt('0'));}"),
            ("text-code-point", "MS5108", "public int main(){return Length(CodePoint('a'));}"),
            ("text-range-constant", "GV2015", "const string K=\"🎸\"[1..^1];public int main(){return 1;}"),
            ("text-scalar-constant", "GV2015", "const string K=CodePoint(0xd800);public int main(){return 1;}"),
            ("length-kind", "MS5108", "public int main(){return Length(4);}"),
            ("wide-binary-digit", "MS5116", "public int main(){return (int)(0b100000000000000000000000000000002-1);}"),
            ("wide-hex-trailing", "MS5116", "public int main(){return (int)(0x8000_0000_-1);}"),
            ("literal-empty", "MS5116", "public int main(){return 0x_;}"),
            ("literal-invalid", "MS5116", "public int main(){return 0b102;}"),
            ("literal-separators", "MS5116", "public int main(){return 1__2;}"),
            ("literal-trailing", "MS5116", "public int main(){return 0xff_;}"),
            ("literal-surrogate", "GV2072", "public int main(){return (int)(char)0xD800;}"),
            ("literal-nonscalar", "GV2072", "public int main(){return (int)(char)0x11_0000;}"),
            ("grouped-surrogate", "GV2072", "public int main(){return (int)(char)(0xD800);}"),
            ("grouped-nonscalar", "GV2072", "public int main(){return (int)(char)((0x11_0000));}"),
            ("grouped-negative-char", "GV2072", "public int main(){return (int)(char)((-1));}"),
            ("grouped-skipped-char", "GV2072", "const int K=if(true){1}else{(int)(char)((0xDFFF))}; public int main(){return K;}"),
            ("array-constant-bounds", "GV2015", "const int K=Append(int[](),3)[1]; public int main(){return 1;}"),
            ("array-constant-unused", "GV2015", "const int[] K=Append(int[](),1/0); public int main(){return 1;}"),
            ("array-constant-replace", "GV2015", "const int[] K=ReplaceAt(int[](),0,1); public int main(){return 1;}"),
            ("array-constant-hex", "GV2015", "const bytes K=Unhex(\"G0\"); public int main(){return 1;}"),
            ("array-constant-byte", "GV2015", "const bytes K=Byte(256); public int main(){return 1;}"),
            ("array-constant-access", "GV4011", "public const int[] K=int[](); public int main(){return 1;}"),
            ("array-public", "GV4011", "public int F(int[] xs){return Count(xs);} public int main(){return 1;}"),
            ("array-internal-field", "GV4011", "internal record R{int[] data;} public int main(){return 1;}"),
            ("array-shape", "GV2084", "private shape P{int x;} public int main(){return Count(P[]());}"),
            ("array-interface", "GV2084", "private interface P{int x;} public int main(){return Count(P[]());}"),
            ("array-internal-row", "GV2087", "private shape P{int x;} internal record Row extends P{int y;} public int main(){return Count(Row[]());}"),
            ("array-internal-base", "GV2087", "internal shape P{int x;} private record Row extends P{int y;} public int main(){return Count(Row[]());}"),
            ("array-nested-internal-row", "GV2087", "private shape P{int x;} internal record Row extends P{int y;} record Box{Row r;} public int main(){return Count(Box[]());}"),
            ("array-view-parameter", "GV4002", "int F(view s){return ByteCount(s);} public int main(){return 1;}"),
            ("array-view-return", "GV4002", "view F(bytes s){return Slice(s,0,1);} public int main(){return 1;}"),
            ("array-view-field", "GV4004", "record R{view s;} public int main(){return 1;}"),
            ("array-view-require", "MS5108", "public int main(){return ByteCount(Require(true,Slice(Byte(1),0,1)));}"),
            ("array-constant-end", "GV2015", "const int K=(int)\"abc\"[^0]; public int main(){return K;}"),
            ("array-index", "GV2032", "public int main(){return Append(int[](),1)[false];}"),
            ("array-arg-shadow", "MS5104", "record R{int n;} int F(int[] R){return 1;} public int main(){return 1;}"),
            ("array-element", "MS5108", "public int main(){return Count(Append(int[](),true));}"),
            ("array-mutate", "GV2075", "public int main(){var a=Append(int[](),0);a[0]=1;return a[0];}"),
            ("array-count-bytes", "MS5108", "public int main(){return Count(Byte(1));}"),
            ("array-end-argument", "MS2005", "public int main(){return ByteAt(Byte(2),^1);}"),
            ("array-retain-bytes", "MS5108", "public int main(){return ByteCount(Retain(Byte(1)));}"),
            ("constant-argument", "MS5108", "const int K=F(true); int F(int x){return x;} public int main(){return K;}"),
            ("constant-length", "MS5108", "const int K=Length(4); public int main(){return K;}"),
            ("constant-unknown", "MS5105", "const int K=Missing; public int main(){return 0;}"),
            ("constant-unused", "GV2015", "private const int K=1/0; public int main(){return 0;}"),
            ("constant-overflow", "GV2015", "const int K=-2147483648/-1; public int main(){return K;}"),
            ("constant-wide-early", "GV2015", "const int K=(int)(2147483647+1-2147483648); public int main(){return 1;}"),
            ("constant-wide-recast", "GV2015", "const int K=(int)((int)(2147483648-1)+1-1); public int main(){return 1;}"),
            ("constant-wide-max", "GV2015", "const int K=(int)(9223372036854775807+1-9223372036854775807); public int main(){return 1;}"),
            ("constant-wide-min", "GV2015", "const int K=(int)(-9223372036854775808-1 - -9223372036854775808); public int main(){return 1;}"),
            ("constant-wide-upper", "GV2015", "const int K=(int)(0x8000_0001-1); public int main(){return K;}"),
            ("constant-wide-lower", "GV2015", "const int K=(int)(-2147483650+1); public int main(){return K;}"),
            ("constant-wide-high-word", "GV2015", "const int K=(int)(0x1_0000_0000+1); public int main(){return 1;}"),
            ("constant-wide-literal", "GV2072", "const int K=(int)2147483648; public int main(){return K;}"),
            ("constant-wide-hidden", "GV2072", "const int K=if(true){1}else{(int)2147483648}; public int main(){return K;}"),
            ("constant-wide-group", "GV2072", "const int K=if(true){1}else{(int)((-0x8000_0001))}; public int main(){return K;}"),
            ("wide-literal-body", "GV2072", "public int main(int n){return (int)2147483648;}"),
            ("constant-wide-skipped-cast", "GV2015", "const int K=(if(true){2147483647}else{(int)(9223372036854775807+1)})+1-1; public int main(){return K;}"),
            ("constant-shift", "GV2015", "const int K=2<<32; public int main(){return K;}"),
            ("constant-record-fault", "GV2015", "record R{int x;} const R K=R(1/0); public int main(){return 2;}"),
            ("constant-nested-fault", "GV2015", "record R{int x;} record S{R r;} const S K=S(R(1/0)); public int main(){return 2;}"),
            ("constant-row-fault", "GV2015", "record R{int x;} const R[] K=Append(R[](),R(2147483647+1)); public int main(){return 2;}"),
            ("constant-empty-divisor", "GV2015", "record Pad{int x;} record R{int x;} const int K=1/Count(R[]()); public int main(){return 1;}"),
            ("constant-row-validator", "GV2015", "record R{int x; requires Valid;} bool Valid(int x){return x>0;} const R[] K=Append(R[](),R(0)); public int main(){return 1;}"),
            ("constant-validator-unused", "GV2015", "record R{int x; requires Valid;} bool Valid(int x){return x>0;} const R K=R(0); public int main(){return 1;}"),
            ("constant-validator-field", "GV2015", "record R{int x; requires Valid;} int Valid(int x){return 1/x;} const int K=R(0).x; public int main(){return K;}"),
            ("constant-validator-nested", "GV2015", "record R{int x; requires Valid;} record S{R r;} int Valid(int x){return x;} const S K=S(R(0)); public int main(){return 1;}"),
            ("constant-validator-parent", "GV2015", "shape P{int x; requires Valid;} record R extends P{int y;} bool Valid(int x){return x>0;} const int K=R(0,1).y; public int main(){return K;}"),
            ("constant-validator-second", "GV2015", "shape P{int x; requires Valid;} record R extends P{int y; requires More;} bool Valid(int x){return x>0;} bool More(int x,int y){return y>x;} const R K=R(3,2); public int main(){return 1;}"),
            ("constant-ordinal-fault", "GV2015", "record R{int x; equality(x); ordinal(x);} const int K=(int)R(1/0); public int main(){return 1;}"),
            ("constant-key-choice", "GV2015", "record R{int x; equality(x);} const int K=if(R(1)==R(2)){1}else{1/0}; public int main(){return 1;}"),
            ("constant-key-field", "GV2015", "record R{int x; equality(x);} const bool K=R(0)!=R(1/0); public int main(){return 1;}"),
            ("constant-key-text", "GV2015", "record R{string x; equality(x);} const int K=if(R(\"a\")!=R(\"b\")){1/0}else{1}; public int main(){return K;}"),
            ("constant-key-validator", "GV2015", "record R{int x; equality(x); ordinal(x); requires Valid;} bool Valid(int x){return x>0;} const int K=(int)R(0); public int main(){return 1;}"),
            ("key-array", "GV2131", "record R{int[] x; equality(x);} public int main(){return 1;}"),
            ("key-buffer", "GV2131", "record R{bytes x; equality(x);} public int main(){return 1;}"),
            ("key-ordinal-bool", "GV2132", "record R{bool x; equality(x); ordinal(x);} public int main(){return 1;}"),
            ("key-no-ordinal", "GV2071", "record R{int x; equality(x);} const int K=(int)R(1); public int main(){return K;}"),
            ("key-unrelated", "MS3058", "record R{int x; equality(x);} record S{int x; equality(x);} const bool K=R(1)==S(1); public int main(){return 1;}"),
            ("constant-type", "MS5109", "const int K=true; public int main(){return K;}"),
            ("constant-duplicate", "MS5103", "const int K=1;const int K=2; public int main(){return K;}"),
            ("constant-cycle", "MS5110", "const int K=Other; const int Other=K; public int main(){return K;}"),
            ("constant-self", "MS5110", "const int K=K; public int main(){return 1;}"),
            ("constant-call", "GV2015", "const int K=12; public int main(){return K();}"),
            ("constant-hidden", "MS5104", "const int n=12; public int main(int n){return n;}"),
            ("constant-contract", "GV2015", "const int K=F(0); int F(int i) requires(i>0){return 2;} public int main(){return 1;}"),
            ("visibility-public", "GV4011", "public int F(Item x){return x.id;} record Item{int id;} public int main(){return 1;}"),
            ("visibility-internal", "GV4011", "record Item{int id;} internal int F(Item x){return x.id;} public int main(){return 1;}"),
            ("visibility-result", "GV4011", "public Item F(){return Item(2);} internal record Item{int id;} public int main(){return 1;}"),
            ("precondition-unknown", "MS5105", "public int main(int n) requires (unknown) {return n;}"),
            ("precondition-type", "MS5108", "public int main(int n) requires (\"x\") {return n;}"),
            ("point-kind", "MS5108", "public int main(){return CodePointAt(\"a\",false);}"),
            ("point-arity", "MS5107", "public int main(){return CodePointAt(\"a\");}"),
            ("wrong-string-result", "MS5109", "public int main(){return \"wrong\";}"),
            ("wrong-char-result", "MS5109", "public int main(){return \"abc\"[0];}"),
            ("foreach-kind", "GV2034", "public int main(){var v=0;foreach(int c in \"ab\"){v++;}return v;}"),
            ("foreach-input", "GV2034", "public int main(){var v=0;foreach(var c in 4){v++;}return v;}"),
            ("foreach-write", "GV2043", "public int main(){var v=0;foreach(var c in \"ab\"){c='b';v++;}return v;}"),
            ("wrong-text-rebind", "MS5109", "public int main(){string s=\"abc\";s=1;return Length(s);}"),
            ("escaped-block", "MS5105", "public int main(int n){{var y=n;}return y;}"),
            ("shadowed-binding", "MS5104", "public int main(int n){var x=0;{var x=3;}return x;}"),
            ("partial-return", "GV2040", "public int main(int n){if(n==0){return 1;}}"),
            ("unbound-break", "GV2042", "public int main(int n){break;return 1;}"),
            ("unbound-continue", "GV2042", "public int main(int n){continue;return 1;}"),
            ("after-break", "GV2041", "public int main(int n){var y=0;for(var i=0;i<n;i++){break;y++;}return y;}"),
            ("after-continue", "GV2041", "public int main(int n){var y=0;for(var i=0;i<n;i++){continue;y++;}return y;}"),
            ("type-mismatch", "MS5109", "public int main(int x){bool ok=x;return 1;}"),
            ("not-a-record", "MS5100", "public int main(int x){return x.missing;}"),
            ("unknown", "MS5105", "public int main(int n){return n + missing;}"),
            ("integer-not", "MS5108", "public int main(int n){return if (!n) { 2 } else { 3 };}"),
            ("integer-and", "MS5108", "public int main(int n){return if (n && 1) { 2 } else { 3 };}"),
            ("trailing-parameter", "MS2005", "int F(int n,){return n;} public int main(){return F(2);}"),
            ("trailing-argument", "MS2005", "int F(int n){return n;} public int main(){return F(2,);}"),
            ("unreachable", "GV2041", "public int main(){return 1;return 2;}"),
            ("reserved-sum", "MS5103", "int Sum(int a,int b){return a+b;} public int main(){return Sum(7,3);}"),
            ("reserved-unreached", "MS5103", "/*🎸*/ int Widen(int x){return x;} public int main(){return 1;}"),
            ("reserved-length", "MS5103", "int Length(){return 3;} public int main(){return 0;}"),
            ("reserved-write", "MS5103", "int write(){return 0;} public int main(){return 1;}"),
            ("reserved-parameter", "MS5104", "public int main(int Sum){return Sum;}"),
            ("reserved-binding", "MS5104", "public int main(){var Sum=1;return Sum;}"),
            ("reserved-record", "GV2004", "record Sum{int x;} public int main(){return 1;}"),
            ("reserved-local", "MS5104", "public int main(){var main=1;return main;}"),
            ("bad-branch", "MS5108", "public int main(int n){return if (n > 0) { 2 } else { false };}"),
            ("bad-return", "MS5109", "public int main(int n){return n == 0;}"),
            ("bad-argument", "MS5108", "int F(int x){return x;} public int main(){return F(true);}"),
            ("arity", "MS5107", "int F(int x){return x;} public int main(){return F(1,2);}"),
            ("box-field", "MS5100", "record Box{int item;} public int main(int n){return Box(n).missing;}"),
            ("box-utf16", "MS5100", "/*🎸*/ record Box{int item;} public int main(int n){return Box(n). /*🎸*/ missing;}"),
            ("box-local", "MS5100", "record Box{int item;} public int main(int n){var b=Box(n);return b.missing;}"),
            ("field", "MS5100", "record P { int x; } public int main(){return P(1).y;}"),
            ("field-arity", "MS5107", "record P { int x; int y; } public int main(){return P(1).x;}"),
            ("duplicate-parameter", "MS5104", "public int main(int x,int x){return x;}"),
            ("duplicate-local", "MS5104", "public int main(){var x=1; var x=2; return x;}"),
            ("duplicate-procedure", "MS5103", "int F(){return 1;} int F(){return 2;} public int main(){return F();}"),
            ("tail-wrong-way", "MS5110", "int F(int n){if(n<=0){return 7;}return F(n+1);} public int main(int n){return F(n);}"),
            ("tail-post", "MS5110", "int F(int n){if(n<=0){return 7;}return 1+F(n-1);} public int main(int n){return F(n);}"),
            ("tail-no-step", "MS5110", "int F(int n){if(n<=0){return 1;}return F(n-0);} public int main(int n){return F(n);}"),
            ("tail-variable-step", "MS5110", "int F(int n,int step){if(n<=0){return 1;}return F(n-step,step);} public int main(int n){return F(n,1);}"),
            ("tail-moving-end", "MS5110", "int F(int n,int end){if(n>=end){return 1;}return F(n+1,end+1);} public int main(int n){return F(0,n);}"),
            ("tail-disjunct", "MS5110", "int F(int n){if(n>0 || n==0){return F(n-1);}return 1;} public int main(int n){return F(n);}"),
            ("tail-double", "MS5110", "int F(int n){if(n<=0){return F(n-1);}return F(n-1);} public int main(int n){return F(n);}"),
            ("tail-record", "MS5110", "record P{int x;} int F(int n,P x){if(n<=0){return x.x;}return F(n-1,x);} public int main(int n){return F(n,P(1));}"),
            ("tail-reversed", "MS5110", "int F(int n){if(0>=n){return 1;}return F(n-1);} public int main(int n){return F(n);}"),
            ("tail-wrong-test", "MS5110", "int F(int n){if(n<1){return 1;}return F(n-1);} public int main(int n){return F(n);}"),
            ("recursive", "MS5110", "int F(int x){return F(x);} public int main(){return F(3);}"),
            ("cycle", "MS5110", "int F(int x){return G(x);} int G(int x){return F(x);} public int main(){return F(3);}"),
            ("upper-limit", "MS5109", "public int main(){return 2147483648;}"),
            ("lower-limit", "MS5109", "public int main(){return -2147483649;}")
        ];
    }
}
