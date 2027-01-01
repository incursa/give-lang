// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using System.Text;

// Public source through the compiler, normalized wire and two execution modes.
// Keep a complete minimal program on failure so a failing combination is reproducible.
const string Header = "namespace Greeting; ";
const string ConsoleHeader = Header + "import Give.Console; ";
const string Record = """
    record Label {
        text value;
        operation text Read() { return self.value; }
    }
    """;
const string Helper = "text Echo(text s) { return s; }";
const string Static = "static class Words { text Get(text s) { return Echo(s); } }";
const string Factory = "Label Make(text s) { return Label(s); }";
const string Setup = "var local = name; var label = Label(name); ";
const string Definitions = Record + Helper + Static + Factory;
var terms = new (string Expression, string Expected)[] {
    ("\"A\"", "A"), ("name","Z"), ("local","Z"), ("label.value","Z"),
    ("Echo(\"B\")","B"), ("Words.Get(\"C\")","C"), ("label.Read()","Z"),
    ("Label(\"D\").Read()","D"), ("Make(\"E\").value","E"),
    ("(if (true) { \"F\" } else { \"G\" })","F"),
    ("Echo(Words.Get(\"H\"))","H"), ("(\"I\" + \"J\")","IJ")
};
int checks = 0;
var failures = new Dictionary<string, (int Count,string Sample)>();
void Test(string group, string source, string expected, bool console)
{
    checks++;
    try
    {
        var syntax = SyntaxTree.ParseGiveText(new SourceText(source, "Unrelated.gv"));
        var analysis = DataCompiler.AnalyzeGive(syntax);
        if (!analysis.Diagnostics.IsEmpty)
            throw new Exception(string.Join(" ",analysis.Diagnostics.Select(d => d.Code + " " + d.Message)));
        if (console)
        {
            var app = EntryPackage.Read(analysis.Entries!.Write());
            var output = new List<string>();
            var binding = new HostBinding(new("host.Greeting.Console.WriteLine", ["text"], "int",
                Effect.Ordered, "stdout"), "stdout");
            var run = new EntryRunner(app.Link(["Greeting.main"], [binding])["Greeting.main"],
                (_, args) => { output.Add((string)args[0]); return 0; });
            foreach (bool guided in new[] {false,true})
            {
                output.Clear();
                object code = guided ? run.Run(["Z"]) : run.RunChecked(["Z"]);
                if (!code.Equals(0) || !output.SequenceEqual([expected]))
                    throw new Exception($"exit={code}, output={string.Join(",",output)}");
            }
        }
        else
        {
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar!.Write()));
            if (!ScalarRunner.Run(plan, "Z").Equals(expected) ||
                !ScalarRunner.RunChecked(plan, "Z").Equals(expected))
                throw new Exception($"unexpected result, expected {expected}");
        }
    }
    catch (Exception e)
    {
        string key = group + " " + e.Message;
        var (count,sample) = failures.GetValueOrDefault(key);
        failures[key] = (count+1, sample ?? source);
    }
}

foreach (var (left,a) in terms)
foreach (var (right,b) in terms)
{
    var expression = left + " + " + right;
    Test("scalar", Header + "public text main(text name) {" + Setup +
        "return " + expression + ";}" + Definitions, a+b, false);
    Test("console", ConsoleHeader + "public int main(text name) {" + Setup +
        "Console.WriteLine(" + expression + ");return 0;}" + Definitions, a+b, true);
}

static IEnumerable<string> Orders(string[] parts)
{
    if (parts.Length == 0) yield return "";
    for (int i=0; i<parts.Length; i++)
        foreach (var suffix in Orders([..parts.Take(i), ..parts.Skip(i+1)]))
            yield return parts[i] + "\n" + suffix;
}

const string Message = "\"Hello, \" + Make(Words.Get(name)).Read()";
foreach (bool console in new[] {false,true})
{
    string entry = console ? "public int main(text name){Console.WriteLine(" + Message + ");return 0;}" :
                             "public text main(text name){return " + Message + ";}";
    foreach (string body in Orders([entry,Record,Helper,Static,Factory]))
        Test("declarations", (console ? ConsoleHeader : Header) + body, "Hello, Z", console);
}
foreach (string body in Orders(["text value;", "operation text Read(){return self.value;}", "requires Valid;"]))
    Test("members", Header+"public text main(text name){return Label(name).Read();} record Label{"+body+
        "} bool Valid(text s){return Length(s)>0;}", "Z", false);

// Reuse the same producer and consumer positions across scalar types. A wrong
// spelling, value, descriptor or eager evaluation of the other arm is a failure.
foreach (var (type, literal, expected) in new (string, string, object)[] {
    ("int", "7", 7), ("long", "Widen(7)", 7L), ("bool", "true", true),
    ("string", "\"Give\"", "Give"), ("text", "\"Give\"", "Give"), ("bytes", "Byte(7)", new byte[]{7}),
    ("lines", "SplitLines(\"A\\r\\nB\")", new[] { "A", "B" }) })
{
    string definitions = $$"""
        record Box { operation {{type}} Get(){return self.item;} {{type}} item; }
        {{type}} Id({{type}} x){ return x; }
        static class Helpers { {{type}} Read({{type}} x){return x;} }
        """;
    foreach (var value in new[] { literal, "n", "local", "box.item", "Id(n)", "Helpers.Read(n)",
        "Box(n).Get()", "box.Get()", "(n)", "(if (true) { n } else { Id(n) })" })
    foreach (var place in new[] { "?", "Id(?)", "Box(?).item", "if (true) { ? } else { n }",
        "if (false) { n } else { ? }", "Helpers.Read(?)", "Box(?).Get()" })
    {
        string source = $"{type} main({type} n){{var local=n;var box=Box(n);return {place.Replace("?",value)};}}" + definitions;
        Check(source, () => {
            var analysis = DataCompiler.AnalyzeGive(Parse(source));
            if (analysis.Scalar == null) throw new Exception(string.Join(", ", analysis.Diagnostics.Select(d => d.Message)));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
            foreach (object actual in new[] {ScalarRunner.Run(plan,expected), ScalarRunner.RunChecked(plan,expected)})
                if (!System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(actual,expected))
                    throw new Exception($"Wrong {type} result for {value} in {place}");
        });
    }
}

static SyntaxTree Parse(string source) => SyntaxTree.ParseGiveText(new SourceText(source, "Unrelated.gv"));
void Check(string source, Action action)
{
    checks++;
    try { action(); }
    catch (Exception e)
    {
        var (count, sample) = failures.GetValueOrDefault(e.Message);
        failures[e.Message] = (count+1, sample ?? source);
    }
}

// Substitute integer producers into the same text and console callers.
// Every expression below has an independently specified decimal result.
const string quantity = "record Line { int units; operation int Units(){return self.units;} } " +
    "int Id(int x){return x;} static class Rates{int Next(int n){return n+1;}}";
const string locals = "int x=5;var line=Line(x);";
foreach (var (tail,digits) in new[]{
    ("5","5"), ("-5","-5"), ("x","5"), ("line.units","5"), ("line.Units()","5"),
    ("Line(9).Units()","9"), ("Rates.Next(x)","6"), ("Id(line.Units())","5"),
    ("(if (true) { x } else { 1/0 })","5"), ("(x+10)","15"), ("x*2","10"), ("x + 2","52"),
    ("-2147483648","-2147483648"), ("2147483647","2147483647")})
{
    foreach (var (prefix,expected) in new[]{("name","Z"), ("Echo(\"B\")","B"), ("\"🪁\"","🪁")})
    {
        var join = prefix + " + " + tail;
        Test("integer expression", Header + "public string main(string name){" + locals +
            "return "+join+";}" + Helper + quantity, expected+digits, false);
        Test("integer argument", ConsoleHeader + "public int main(string name){" + locals +
            "Console.WriteLine("+join+");return 0;}" + Helper + quantity, expected+digits, true);
        Test("integer initializer", Header + "public string main(string name){" + locals +
            "string t="+join+";return Echo(t);}" + Helper + quantity, expected+digits, false);
    }
}

// Three former rejections now have defined results. Check the original
// literal, dormant arm and call, as well as the opposite operator order.
foreach (var (expression, expected) in new[]{
    ("\"x\" + 42","x42"), ("if (true) { \"ok\" } else { \"x\" + 42 }","ok"), ("\"x\" + Id(42)","x42")})
{
    var source = "string main(){return " + expression + ";} int Id(int x){return x;}";
    Check(source, () => {
        var binding = DataCompiler.BindGive(Parse(source));
        if (!binding.Diagnostics.IsEmpty)
            throw new Exception(string.Join(" ", binding.Diagnostics.Select(d => d.Message)));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(binding.Plan().Scalar!.Write()));
        if (!ScalarRunner.RunChecked(plan).Equals(expected) || !ScalarRunner.Run(plan).Equals(expected))
            throw new Exception($"Unexpected mixed addition result, expected {expected}");
    });
}
foreach (var (expression, bad) in new[]{("42 + \"x\"","42"), ("Id(42) + \"x\"","Id(42)"),
    ("if (true) { \"ok\" } else { 42 + \"x\" }","42")})
{
    var source = "string main(){return " + expression + ";} int Id(int x){return x;}";
    Check(source, () => {
        var d = DataCompiler.BindGive(Parse(source)).Diagnostics;
        if (!d.Any(x=>x.Code=="MS5108" && x.Message.Contains("FormatInt") &&
            x.Span == new TextSpan(source.IndexOf(bad, StringComparison.Ordinal),bad.Length)))
            throw new Exception("Missing diagnostic at the incompatible operand");
    });
}
foreach (var (source, code) in new[]{
    ("string main(){return \"a\" - \"b\";}", "MS5108"),
    ("string main(){var a=b; var b=\"ok\";return a;}","MS5105"),
    ("string main(){return \"ok\";} record string {int n;}","MS5109"),
    ("int main(){return 1;} string Bad(){return 0;}","MS5109")})
    Check(source, () => {
        if (!DataCompiler.BindGive(Parse(source)).Diagnostics.Any(d=>d.Code==code))
            throw new Exception("Expected "+code);
    });

Test("mixed", ConsoleHeader + "public int main(string name){Console.WriteLine(\"\"+Echo(name)+\" 😀\");return 0;}" + Helper, "Z 😀", true);
Test("mixed", Header + "public string main(text name){return Label(name).Read();} record Label{string value;requires Valid;operation text Read(){return self.value;}}bool Valid(text s){return Length(s)>0;}", "Z", false);

foreach (bool scoped in new[]{false,true})
{
    string library = (scoped ? "namespace Greetings; public " : "")+"string Greet(text x){return x+\"!\";}";
    Check(library, () => {
        var tree = Parse(library);
        if (tree.ToFullString()!=library || tree.Root.Functions[0].ReturnType!.Text!="string")
            throw new Exception("Lost original source spelling");
        var bytes = GiveModule.Create("Greetings",tree).Write();
        var module = GiveModule.Read(bytes,Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        var consumer = (scoped ? "namespace Client; import Greetings; public " : "")+"text main(string n){return Greet(n);}";
        var plan = module.Link(Parse(consumer)).Plan().Scalar!;
        if (plan.Input!="text" || plan.Output!="text" || !ScalarRunner.Run(plan,"Z").Equals("Z!"))
            throw new Exception("Module changed the string ABI");
    });
}
const string Hook = "namespace App; read string Echo(string s); public text Test(string s){return Echo(s);}";
Check(Hook, () => {
    var app = EntryPackage.Read(new GivePackage([new SourceText(Hook,"App.gv")]).Model.Write());
    var binding = new HostBinding(new("host.App.Echo", ["text"], "text", Effect.Read));
    var runner = new EntryRunner(app.Link(["App.Test"],[binding])["App.Test"],(_, args)=>args[0]);
    if (!runner.Run(["string"]).Equals("string")) throw new Exception("Hook changed the string ABI");
});

GuestListChecks.Test();
StringNameChecks.Test();

foreach (var (issue, detail) in failures.Take(6))
    Console.Error.WriteLine($"{detail.Count} × {issue}\n{detail.Sample}");
Console.WriteLine($"{checks} source programs, {failures.Values.Sum(v=>v.Count)} failures");
return failures.Count == 0 ? 0 : 1;
