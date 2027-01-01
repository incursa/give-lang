// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Give.Compiler;
using Give.Computation;
using Give.MapExecution;

internal static class TextConstantChecks
{
    private const GiveTextMode Old = GiveTextMode.LegacyExpansion;
    private static SyntaxTree Parse(string source) => SyntaxTree.ParseGiveText(new SourceText(source, "Words.gv"));
    private static GiveBinding Bind(string source, GiveTextMode mode = GiveTextMode.Inline) =>
        DataCompiler.BindGive(Parse(source), mode);

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("String constant failure. " + reason);
    }

    private static ScalarPlan Plan(GiveBinding binding)
    {
        var result = binding.Plan();
        var scalar = result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
        var bytes = scalar.Write();
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(bytes));
        Check(plan.Write() == bytes, "Unstable scalar bytes");
        return plan;
    }

    private static void Expect(ScalarPlan plan, object? input, object value)
    {
        Check(ScalarRunner.RunChecked(plan, input).Equals(value), "Checked result");
        Check(ScalarRunner.Run(plan, input).Equals(value), "Prepared result");
    }

    private static void Reject(string source, string code, GiveTextMode mode = GiveTextMode.Inline)
    {
        var issues = Bind(source, mode).Diagnostics;
        Check(issues.Any(d => d.Code == code), $"Expected {code}. {string.Join(", ", issues)}");
    }

    public static void Test()
    {
        const string code = """
            string main(){return Title;}
            const string Title = Decorate(Prefix + CodePoint(128161));
            const text Prefix = "e\u0301\u0000";
            string Decorate(text x){return if(true){x + FormatInt(-4)}else{CodePoint(-1)};}
            """;
        var folded = Plan(Bind(code));
        Expect(folded, null, "e\u0301\0💡-4");
        Check(folded.Body.Steps is [{ Activity: { Name: "Text", Type: "text", Form: Form.Constant,
            Literal: null, Text: "e\u0301\0💡-4" } }] && folded.TextBytes == 10, "One folded occurrence");
        Reject(code, "GV2015", Old);
        Reject(code.Replace("if(true)", "if(false)"), "GV2015");
        Reject(code.Replace("Title;", "Title();"), "GV2015");
        const string namedRecord = "record string { int n; } const string X = string(1); int main(){return X.n;}";
        Expect(Plan(Bind(namedRecord)), null, 1);
        Reject(namedRecord.Replace("string(1)", "\"wrong\""), "MS5109");
        Reject(namedRecord, "GV2015", Old);
        Reject("const text X=Y;const text Y=X;int main(){return 1;}", "MS5110");
        Reject("""const string Unused=CodePoint(55296);int main(){return 0;}""", "GV2015");
        Reject("""string Unused(){return "\uDA00";}int main(){return 0;}""", "GV2020");
        Reject("""string main(){return if(false){"\uDC00"}else{"ok"};}""", "GV2020");
        Reject("string main(){return \"\ud800\";}", "MS5114");
        Reject("namespace A; public int main(){return 0;} //\ud800", "MS5114");

        const string empty = "string main(){return \"\";}";
        var zero = Plan(Bind(empty));
        Check(zero.HasTextConstants && zero.TextBytes == 0 && zero.Version == ScalarPlan.TextSchema, "Empty string omitted");
        Expect(zero, null, "");
        Expect(Plan(Bind(empty, Old)), null, "");
        const string sizes = """
            const text A = "\uD83D\uDCA1e\u0301";
            const int ScalarCount = CodePointCount(A);
            const int Units = Length(A);
            const int Accent = CodePointAt(A,2);
            int main(){return ScalarCount * 10000 + Units * 1000 + Accent;}
            """;
        var ints = Plan(Bind(sizes));
        Expect(ints, null, 34769);
        Check(!ints.HasTextConstants && ints.Version == ScalarPlan.Schema && Bind(sizes).UsesInlineText,
            "Folded number must preserve the old scalar schema and the new source check");
        var trim = Plan(Bind("""
            const string Message = Trim("\uFEFF\u0085Give\u00A0");
            string main(){return Message + Trim("\uFEFF\u0085Give\u00A0");}
            """));
        Expect(trim, null, "\u0085Give\u0085Give");
        Expect(Plan(Bind("""const int N = ParseInt("-2147483648"); int main(){return N;}""")), null, int.MinValue);
        foreach (var n in new[] { "-0", "+1", "00", "2147483648", "1\\u0000" })
            Reject("const int Bad=ParseInt(\"" + n + "\");int main(){return 0;}", "GV2015");

        var repeated = Plan(Bind("""string main(){return "é" + "e\u0301" + "é";}"""));
        Check(repeated.TextBytes == 7 && repeated.Body.Steps.Count(s => s.Activity.Text != null) == 3,
            "Duplicate occurrences or normalization");
        Expect(repeated, null, "ée\u0301é");
        var nested = Plan(Bind("""
            string main(int n){return Fold(n,"💡",Append);}
            string Append(string prior,int i){return prior + "!";}
            """));
        Expect(nested, 0, "💡");
        Expect(nested, 3, "💡!!!");
        Check(nested.TextBytes == 5, "Step literal charged once per definition");
        const string bound = """
            const int Limit = CodePointCount("💡.");
            long main(lines input){return Sum(Take(Decode(input,Numbers.Int32),Limit));}
            """;
        Check(Bind(bound).Plan().Pipeline?.Take == 2, "Closed Unicode bound");
        Check(!Bind(bound, Old).Plan().Diagnostics.IsEmpty, "Legacy collection rules");
        Check(!Bind(bound.Replace(",Limit)", ",CodePointCount(\"💡.\"))")).Plan().Diagnostics.IsEmpty,
            "Streaming bounds still require integer and Boolean operations");
        var unused = Bind("int main(){return 1;} string Unused(){return \"" + new string('x', 500) + "\";}");
        Check(unused.UsesInlineText && Plan(unused).Write() == Plan(Bind("int main(){return 1;}")).Write(),
            "Uncalled definitions checked without changing the scalar bytes");
        CheckLimits();
        CheckModules();
        Console.WriteLine("PASS Unicode constants, demand, aliases, byte limits, old pins, mixed modules and incremental lowering");
    }

    private static void CheckLimits()
    {
        string Literal(int n) => "string main(){return \"" + string.Concat(Enumerable.Repeat("💡", n)) + "\";}";
        Check(Plan(Bind(Literal(85), Old)).Body.Steps.Length == 254, "Legacy 85-scalar boundary");
        Reject(Literal(86), "MS5111", Old);
        Check(Plan(Bind(Literal(86))).TextBytes == 344, "UTF-8 cost of 86 supplementary scalars");

        // Two calls expand to two occurrences in a scalar body even when
        // runtime demand would skip both. Retained calls pay for one body.
        var payload = new string('x', TextConstants.MaxBodyBytes / 2);
        string Source(string text) => "namespace Test; private string Part(){return \"" + text +
            "\";} public string main(){return if(false){Part()+Part()}else{\"\"};}";
        var atLimit = Plan(Bind(Source(payload)));
        Check(atLimit.TextBytes == TextConstants.MaxBodyBytes, "Exact body limit");
        Expect(atLimit, null, "");
        var excess = Source(payload).Replace("else{\"\"}", "else{\"x\"}");
        Check(Bind(excess).Diagnostics.Any(e => e.Code == "GV2024" && e.Message.Contains("1048577")),
            "One byte over the body limit");
        var tooBig = Source(payload + "x");
        var issue = Bind(tooBig).Diagnostics.First(x => x.Code == "GV2024");
        Check(issue.Message.Contains("1048578") && issue.Message.Contains("1048576") &&
            issue.Span.Start == tooBig.LastIndexOf("Part()", StringComparison.Ordinal), "Byte budget and location");
        var retained = new GivePackage([new SourceText(tooBig, "Part.gv")]);
        Check(retained.Model.TextBytes == payload.Length + 1, "Retained definition paid once");
    }

    private static void CheckModules()
    {
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static GiveModule Read(string name, string source, string? pin = null)
        {
            var bytes = GiveModule.Create(name, [new SourceText(source, name + ".gv")]).Write();
            return GiveModule.Read(bytes, pin ?? Pin(bytes));
        }
        static void CheckEntry(EntryPackage model, string expected)
        {
            var read = EntryPackage.Read(model.Write());
            var route = read.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(route, (_,_) => throw new Exception("Unexpected provider"));
            Check(runner.Run(["Z"]).Equals(expected) && runner.RunChecked(["Z"]).Equals(expected), "Entry values");
        }
        // Fixtures from 22deb05 with the Give computation schema. Pin API bytes without a CLI newline.
        const string original = """namespace Words; public string Label(string name){return "Hi, " + name + "💡";}""";
        const string client = "namespace App; import Words; public string main(string name){return Label(name);}";
        const string pin = "21da2a9259fab799e5df7fe8276a05d3d1fe9e4aa1b85c74e391e65b8fe781d0";
        var words = Read("Words", original, pin);
        Check(Pin(words.Write()) == pin, "Changed source module");
        bool stale = false;
        try { Read("Words", original.Replace("Hi", "Yo"), pin); }
        catch (InvalidDataException) { stale = true; }
        Check(stale, "Accepted stale module pin");
        var before = Plan(words.Link(Parse(client), Old));
        var after = Plan(words.Link(Parse(client)));
        Check(Pin(Encoding.UTF8.GetBytes(before.Write())) ==
            "b77977c4badc8c5e8b1e048355f21b452a2cc9de2e3a11887e49a51cb40ea41d", "Earlier linked plan");
        Check(before.Version == ScalarPlan.ValueSchema && after.Version == ScalarPlan.TextSchema &&
            before.Write() != after.Write(), "Versioned link");
        Expect(before, "Z", "Hi, Z💡");
        Expect(after, "Z", "Hi, Z💡");

        ImmutableArray<SourceText> inputs = [new(client, "Client.gv")];
        var package = new GivePackage(Old, inputs, modules: [words]);
        Check(Pin(package.Model.Write()) == "ec8e44f42dfc83159cf7df66c9bbc42c8d41bbb5b54eff479aef9aff172deb6a",
            "Earlier package");
        var changed = new GivePackage(inputs, package, modules: [words]);
        var again = new GivePackage(inputs, changed, modules: [words]);
        var reset = new GivePackage(Old, inputs, again, modules: [words]);
        Check(changed.Model.Version == EntryPackage.TextSchema && changed.Model.TextBytes == 8 &&
            changed.Rebound.Length == 2 && again.Rebound.IsEmpty && reset.Rebound.Length == 2 &&
            reset.Model.Write().SequenceEqual(package.Model.Write()), "Wrong incremental mode");
        CheckEntry(package.Model, "Hi, Z💡");
        CheckEntry(again.Model, "Hi, Z💡");

        var tags = Read("Tags", """namespace Tags; public const string End = " ✅";""");
        const string combined = "namespace App; import Words; import Tags; public string main(string name){return Label(name)+End;}";
        foreach (var modules in new ImmutableArray<GiveModule>[] { [words,tags], [tags,words] })
        {
            Expect(Plan(GiveModule.Link(Parse(combined), modules)), "Z", "Hi, Z💡 ✅");
            Check(!GiveModule.Link(Parse(combined), modules, Old).Diagnostics.IsEmpty, "No silent fallback");
            var mixed = new GivePackage([new(combined, "Client.gv")], modules: modules);
            CheckEntry(mixed.Model, "Hi, Z💡 ✅");
        }
        const string plain = "int main(int n){return n+1;}";
        Check(Plan(Bind(plain)).Write() == Plan(Bind(plain, Old)).Write(), "Literal-free parity");
    }
}
