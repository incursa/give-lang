// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int verified = 0;
int failing = 0;
try
{
    switch (args)
    {
        case ["--emit-readers", "--source", var readerSource, "--library", var library]:
            return RecordReaders.Emit(readerSource, library);
        case ["--host-case", var name]:
            return HostStackChecks.Child(name);
        case ["--filter", "host-stack"]:
            (verified, failing) = HostStackChecks.Run();
            break;
        case ["--filter", "identifiers"]:
            verified += IdentifierChecks.Run();
            break;
        case ["--filter", "streams", "--source", var streamRoot]:
            Streams(streamRoot);
            break;
        case ["--filter", "projection"]:
            foreach (int depth in new[] { 31, 32 }) Projection(depth);
            break;
        case ["--filter", "visits"]:
            Visits();
            break;
        case ["--filter", "profiles"]:
            Profiles();
            break;
        case ["--filter", "tokens", "--source", var root]:
            Tokens(root);
            break;
        case ["--filter", "text", "--source", var source]:
            Text(source);
            break;
        default:
            Console.Error.WriteLine("Expected --filter host-stack|identifiers|projection|visits|profiles or --filter streams|tokens|text --source <repository>.");
            return 2;
    }
}
catch (Exception error)
{
    Console.Error.WriteLine($"Failing {string.Join(' ', args)} {error}");
    failing++;
}
Console.WriteLine($"Verified {verified}, failing {failing}");
return failing == 0 ? 0 : 1;

void Exercise(string fixture, SourceText[] files, Call[] calls, ImmutableArray<GiveModule> modules = default)
{
    Console.WriteLine($"Checking {fixture}");
    var entries = calls.Select(c => c.Entry).Distinct(StringComparer.Ordinal).ToImmutableArray();
    var package = new GivePackage([.. files], entries: entries, modules: modules.IsDefault ? [] : modules);
    byte[] bytes = package.Model.Write();
    var model = EntryPackage.Read(bytes);
    if (!model.Write().SequenceEqual(bytes)) throw new InvalidDataException($"{fixture} changed after reload.");
    var linked = model.Link(entries, []);
    foreach (var group in calls.GroupBy(c => c.Entry))
    {
        var runner = new EntryRunner(linked[group.Key], (_, _) => throw new Exception("Unexpected host dispatch."));
        foreach (var call in group)
        foreach (bool reference in new[] { true, false })
        {
            object Run(int? visits)
            {
                IterationOptions? budget = visits is int n ? new(n) : null;
                return reference ? runner.RunChecked(call.Input, default, budget) : runner.Run(call.Input, default, budget);
            }
            try
            {
                object got;
                try { got = Run(call.Visits); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { got = fault; }
                if (call.Observe != null) got = call.Observe((string)got);
                if (!Equals(got, call.Expected))
                    throw new Exception($"Expected {call.Expected}, got {got}.");
                if (call.Visits is > 0)
                {
                    int shortLimit = call.Visits.Value - 1;
                    try { Run(shortLimit); throw new Exception($"Accepted a limit of {shortLimit}."); }
                    catch (IterationLimitException e) when (e.Limit == shortLimit) { }
                }
                verified++;
            }
            catch (Exception e)
            {
                failing++;
                string mode = reference ? "checked" : "prepared";
                Console.Error.WriteLine($"Failing {fixture} {mode} {group.Key}({string.Join(", ", call.Input)}) {e}");
            }
        }
    }
}

void Projection(int depth)
{
    var s = new StringBuilder("namespace Sheets;private record Page1{int mark;int held;}");
    for (int i = 2; i <= depth; i++) s.Append($"private record Page{i}{{Page{i - 1} inner;}}");
    s.Append($"private Page{depth} Make(int x){{var p1=Page1(53+x,40/x);");
    for (int i = 2; i <= depth; i++) s.Append($"var p{i}=Page{i}(p{i - 1});");
    string path = string.Concat(Enumerable.Repeat(".inner", depth - 1)) + ".mark";
    s.Append($"return p{depth};}}public int Inspect(int n){{return Attempt(Make(n)).value{path};}}");
    s.Append($"public int Direct(int n){{return Make(n){path};}}");
    // Attempt settles the whole value. Direct projection leaves the sibling dormant.
    Exercise($"projection/{depth}", [new(s.ToString(), "Sheets.gv")], [
        new("Sheets.Inspect", [2], 55), new("Sheets.Inspect", [-3], 50),
        new("Sheets.Inspect", [0], ScalarFailure.Contract), new("Sheets.Direct", [0], 53)
    ]);
}

void Visits()
{
    Exercise("visits", [new("""
        namespace Parcel;
        public int Total(int n){
            var sum=0;var hits=0;
            for(var row=0;row<n;row++){
                for(var col=0;col<3;col++){sum+=row+col;hits++;}
            }
            return sum+hits;
        }
        public int Last(int n){
            var p=19;
            for(var i=0;i<n;i++){
                for(var j=0;j<3;j++){p=if(j==1){1/(j-1)}else{i+j};}
            }
            return p;
        }
        public int Pair(int n){
            var p=19;var hits=0;
            for(var i=0;i<n;i++){
                for(var j=0;j<3;j++){p=if(j==1){1/(j-1)}else{i+j};hits++;}
            }
            return if(hits<0){0}else{p};
        }
        """, "Parcel.gv")], [
        // Each row contributes three additions and three hits in four visits.
        new("Parcel.Total", [0], 0, 0), new("Parcel.Total", [1], 6, 4),
        new("Parcel.Total", [3], 27, 12), new("Parcel.Total", [1025], 3 * 1025 * 1024 / 2 + 6 * 1025, 4100),
        new("Parcel.Last", [0], 19, 0), new("Parcel.Last", [1], ScalarFailure.DivisionByZero),
        new("Parcel.Last", [1025], ScalarFailure.DivisionByZero),
        new("Parcel.Pair", [0], 19, 0), new("Parcel.Pair", [1], 2, 4), new("Parcel.Pair", [1025], 1026, 4100)
    ]);
}

void Profiles()
{
    var owner = new SourceText("namespace Gauge;public record Tick{int value;}", "Gauge.gv");
    var gauge = GiveModule.Create("Gauge", [owner]);
    var changed = GiveModule.Create("Gauge", [new(owner.Text + "public int Extra(int n){return n;}", owner.Path)]);
    var caller = new SourceText("namespace Board;import Dial;public int main(int n){return Show(n);}", "Board.gv");
    Call[] samples = [
        new("Board.main", [-7], -5), new("Board.main", [0], 2), new("Board.main", [int.MaxValue], ScalarFailure.Overflow)
    ];
    // Echo needs imported element permission when its type argument is Tick.
    // A call on the projected integer only needs inferred call permission.
    foreach (var (id, expression, profile) in new[]
    {
        ("scalar", "Echo((Tick(n+2)).value)", "give.module.v32"),
        ("record", "Echo(((Tick(n+2)))).value", "give.module.v37"),
        ("nested", "Echo(Echo(Tick(n+2)).value)", "give.module.v37")
    })
    {
        var source = new SourceText("namespace Dial;import Gauge;private T Echo<T>(T x){return x;}" +
            $"public int Show(int n){{return {expression};}}", "Dial.gv");
        Exercise($"profiles/{id}/source", [owner, source, caller], samples);
        var dial = GiveModule.CreateWithImports("Dial", [source], [gauge], new());
        using var document = JsonDocument.Parse(dial.Write());
        string? actual = document.RootElement.GetProperty("schema").GetString();
        if (!dial.UsesInferredCalls || dial.Dependencies is not [{ Name: "Gauge" }] || actual != profile)
            throw new InvalidDataException($"profiles/{id} expected {profile} with inferred calls and Gauge, got {actual}.");
        Exercise($"profiles/{id}/modules", [caller], samples, [dial, gauge]);
        try
        {
            _ = new GivePackage([caller], entries: ["Board.main"], modules: [dial, changed]);
            throw new InvalidDataException($"profiles/{id} accepted a changed dependency.");
        }
        catch (InvalidDataException e) when (e.Message.Contains(
            $"'Dial' requires pinned module 'Gauge' at SHA-256 {dial.Dependencies[0].Sha256}", StringComparison.Ordinal))
        {
            verified++;
        }
    }
}

static SourceText Read(string root, string path) => new(File.ReadAllText(Path.Combine(root, path)), path);

void Streams(string root)
{
    SourceText[] providers = [
        Read(root, "examples/collections/Stack.gv"), Read(root, "Experiments/TypesBcl/ScalarText/Positions.gv"),
        Read(root, "Experiments/SelfHosting/Lexer.gv"), Read(root, "Experiments/SelfHosting/Assemble.gv")
    ];
    const string imports = "namespace Reader;import Frontend.Assemble;";
    const string direct = imports + "import Frontend.Lexer;";
    const string signature = "public int Size(string s)";
    const string project = "{return Count(Tokens(s).tokens);}";
    const string stored = "{var stream=Tokens(s);return Count(stream.tokens);}";
    const string old = "{var rows=Tokens(s);return Count(rows);}";
    Call[] sizes = [
        new("Reader.Size", [""], 1), new("Reader.Size", ["// \U0001F30D\r\n"], 1),
        new("Reader.Size", ["a+b"], 4), new("Reader.Size", ["let x = 42;"], 6)
    ];

    void Refuse(string label, string source, string code, string anchor)
    {
        try { _ = new GivePackage([.. providers, new(source, "Reader.gv")], entries: ["Reader.Size"]); }
        catch (InvalidDataException e) when (e.InnerException is GiveSourceError issue &&
            issue.File.Path == "Reader.gv" && issue.Issue.Code == code &&
            issue.Issue.Span.Start == source.LastIndexOf(anchor, StringComparison.Ordinal))
        {
            Console.WriteLine($"Rejected {label} {issue.Message}");
            verified++;
            return;
        }
        throw new InvalidDataException($"Accepted {label}.");
    }

    // The end token is present even if there is only trivia.
    Exercise("streams/project", [.. providers, new(direct + signature + project, "Reader.gv")], sizes);
    Refuse("streams/missing-import", imports + signature + project, "GV4011", "Frontend.Assemble");
    Refuse("streams/old-shape", direct + signature + old, "MS5108", "rows");
    Exercise("streams/stored", [.. providers, new(direct + signature + stored, "Reader.gv")], sizes);
}

void Tokens(string root)
{
    string[] files = [
        "examples/collections/Stack.gv", "Experiments/TypesBcl/ScalarText/Positions.gv",
        "Experiments/SelfHosting/Lexer.gv", "Experiments/SelfHosting/Assemble.gv",
        "Experiments/SelfHosting/Parser.gv", "Experiments/SelfHosting/Frontend.gv",
        "Experiments/SelfHosting/TokenChecks.gv"
    ];
    static object Binary(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var binary = doc.RootElement.GetProperty("nodes").EnumerateArray().Single(node => node[0].GetString() == "Binary");
        return (binary[1].GetInt32(), binary[2].GetInt32(), binary[3].GetInt32());
    }
    static object Diagnostic(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var issue = doc.RootElement;
        return (issue.GetProperty("error").GetString(), issue.GetProperty("token").GetInt32(),
            issue.GetProperty("start").GetInt32(), issue.GetProperty("width").GetInt32());
    }
    var offsets = new SourceText("""
        namespace Offsets;
        import Frontend.Lexer;
        import Frontend.Assemble;
        public int Start(string text,int index){return Tokens(text).tokens[index].start;}
        public int Width(string text,int index){return Tokens(text).tokens[index].width;}
        """, "Offsets.gv");
    // The astral symbol occupies two UTF-16 units. CRLF adds two more.
    const string crlf = "// \U0001f3b8\r\nlet x ";
    const string lf = "// \U0001f3b8\nlet x ";
    // Tokens 6 through 8 in the return expression are the two operands and
    // their operator. The edited token retains the spelling of the old number.
    Exercise("tokens", [.. files.Select(path => Read(root, path)), offsets], [
        new("Offsets.Start", [crlf, 0], 7), new("Offsets.Start", [lf, 0], 6),
        new("Offsets.Start", [crlf, 2], 13), new("Offsets.Start", [lf, 2], 12),
        new("Offsets.Width", [crlf, 0], 3), new("Offsets.Width", [lf, 2], 0),
        new("TokenChecks.Spans", [crlf], true), new("TokenChecks.Spans", [lf], false),
        new("TokenChecks.Replace", [false], (6, 9, 2), Observe: Binary),
        new("TokenChecks.Replace", [true], ("atom", 8, 70003, 1), Observe: Diagnostic),
        new("TokenChecks.Replace", [false], (6, 9, 2), Observe: Binary),
        new("Frontend.main", ["int main(){return 8-2;}"], (6, 9, 2), Observe: Binary)
    ]);
}

void Text(string root)
{
    var files = new List<SourceText>();
    foreach (string directory in new[] { "Characters", "ScalarText" })
    {
        var area = Path.Combine(root, "Experiments", "TypesBcl", directory);
        foreach (string file in Directory.EnumerateFiles(area, "*.gv").Order(StringComparer.Ordinal))
            files.Add(Read(root, Path.GetRelativePath(root, file)));
    }
    files.Add(Read(root, "Experiments/TypesBcl/ScalarText/checks/TextUse.gv"));
    foreach (string file in new[] { "Buffer", "Endian", "Unicode" })
        files.Add(Read(root, $"Experiments/TypesBcl/Binary/{file}.gv"));
    files.Add(new("""
        namespace Note;import Give.Binary;
        public int Rune(string s,int p){return (int)ReadUtf8Scalar(Utf8(s),p);}
        public string Extract(string s,int p,int k){return DecodeUtf8(ByteSlice(Utf8(s),p,k));}
        public string Save(string s,int maximum){return DecodeUtf8(AppendBytes(Utf8(s),Utf8("!"),maximum));}
        public string Changed(string s,int p){return DecodeUtf8(WriteBytesAt(Utf8(s),p,Utf8("zz")));}
        public string FromLE(string s){return DecodeUtf16LE(Utf8(s));}
        public string FromBE(string s){return DecodeUtf16BE(Utf8(s));}
        """, "Note.gv"));
    const string note = "a\U0001F680\r\nb";
    Exercise("text", [.. files], [
        new("TextUse.Offset", [note, 1, 0], 5), new("TextUse.Offset", [note, 0, 2], ScalarFailure.Contract),
        new("TextUse.Row", [note, 0], "a\U0001F680"), new("TextUse.Row", [note, 1], "b"),
        new("TextUse.Edit", [note, 1, 2, "X"], "aX\r\nb"), new("TextUse.Edit", [note, 1, 1, "X"], ScalarFailure.Contract),
        new("TextUse.Has", ["abcd", 0, 2, 2], false), new("TextUse.Has", ["abcd", 0, 2, 1], true),
        new("Note.Rune", [note, 1], 128640), new("Note.Rune", [note, 2], ScalarFailure.InvalidValue),
        new("Note.Extract", [note, 1, 4], "\U0001F680"), new("Note.Extract", [note, 1, 3], ScalarFailure.InvalidValue),
        new("Note.Extract", ["abc", 3, 0], ""), new("Note.Extract", ["abc", 3, 1], ScalarFailure.Contract),
        new("Note.Save", ["abc", 4], "abc!"), new("Note.Save", ["abc", 3], ScalarFailure.Contract),
        new("Note.Changed", ["abcd", 1], "azzd"), new("Note.Changed", ["abcd", 3], ScalarFailure.Contract),
        new("Note.FromLE", ["AB"], "\u4241"), new("Note.FromBE", ["AB"], "\u4142"),
        new("Note.FromLE", ["A"], ScalarFailure.Contract)
    ]);
}

internal sealed record Call(string Entry, object[] Input, object Expected, int? Visits = null,
    Func<string, object>? Observe = null);
