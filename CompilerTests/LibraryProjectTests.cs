// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Compiler;

public static class LibraryProjectTests
{
    public static void Test()
    {
        string root = Path.GetFullPath(Path.Combine("tmp", $"library-project-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(root);
        try
        {
            Imports(root);
            ClrImports(root);
            ManifestSnapshot();
            Diagnostics(root);
            InvalidProjects(root);
            Limits(root);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static void Reject(Action action, string expected = "")
    {
        try { action(); }
        catch (InvalidDataException error) when (error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        throw new InvalidOperationException($"Accepted invalid project or span. Expected '{expected}'.");
    }

    private static string Project(string[] sources, string[]? imports = null, string[]? exports = null,
        string assembly = "Shipping", string type = "Acme.Shipping") =>
        JsonSerializer.Serialize(new { assembly, type, sources, imports = imports ?? [], exports = exports ?? ["Price"] });

    private static void Imports(string root)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "parts")).FullName;
        const string common = "// common\r\n/*🌍*/ int Rate(int x) { return x; } // no newline";
        const string left = "int Left(int n) { var x = Rate(n); return x; }";
        const string right = "int Right(int n) { return n + 1; }";
        const string price = "int Price(int n) { var x = Left(n); var y = Right(x); return y; }";
        string source = Path.Combine(root, "Rate.msf");
        File.WriteAllText(source, common, new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(dir, "Left.msf"), left);
        File.WriteAllText(Path.Combine(dir, "Right.msf"), right);
        File.WriteAllText(Path.Combine(root, "Price.msf"), price);
        File.WriteAllText(Path.Combine(root, "base.msproj.json"), Project(["Rate.msf"], exports: []));
        File.WriteAllText(Path.Combine(dir, "a.msproj.json"), Project(["Left.msf"], ["../base.msproj.json"], ["Left"]));
        File.WriteAllText(Path.Combine(dir, "b.msproj.json"), Project(["Right.msf", "../Rate.msf"], [".././base.msproj.json"]));
        string project = Path.Combine(root, "ship.msproj.json");
        File.WriteAllText(project, Project(["./Price.msf", "parts/../Price.msf"],
            ["parts/a.msproj.json", "parts/b.msproj.json", "./parts/a.msproj.json"], ["Price", "Rate"]));
        var loaded = LibraryProject.Load(project);
        Require(loaded.Assembly == "Shipping" && loaded.Type == "Acme.Shipping" &&
            loaded.Exports is ["Price", "Rate"] && loaded.ClrImports.IsEmpty, "Only the root controls the public API.");
        Require(loaded.Diagnostics.IsEmpty && loaded.Tree.Diagnostics.IsEmpty &&
            loaded.Tree.ToFullString() == string.Join('\n', common, left, right, price), "Wrong order or duplicate inclusion.");

        var functions = loaded.Tree.Root.Functions;
        Require(loaded.Locate(functions[0].Name.Span) ==
            new LibraryLocation("Rate.msf", common.IndexOf("Rate", StringComparison.Ordinal), 4, 2, 12),
            "CRLF or UTF-16 column is wrong.");
        Require(loaded.Locate(functions[1].Name.Span) == new LibraryLocation("parts/Left.msf", 4, 4, 1, 5),
            "Imported declaration did not map back to its own file.");
        Require(loaded.Locate(new(common.Length, 0)).File == "Rate.msf" &&
            loaded.Locate(new(common.Length + 1, 0)).File == "parts/Left.msf", "Lost source boundary.");
        int end = loaded.Tree.SourceText.Text.Length;
        Require(loaded.Locate(new(end, 0)) == new LibraryLocation("Price.msf", price.Length, 0, 1, price.Length + 1),
            "Lost final EOF.");
        Reject(() => loaded.Locate(new(common.Length, 1))); // The inserted LF belongs to neither file.
        Reject(() => loaded.Locate(new(common.Length - 1, 3)));
        Reject(() => loaded.Locate(new(end + 1, 0)));
        File.WriteAllText(source, "int Changed(){return 0;}");
        Require(loaded.Tree.ToFullString().StartsWith(common, StringComparison.Ordinal) &&
            LibraryProject.Load(project).Tree.Root.Functions[0].Name.Text == "Changed", "Snapshot was not isolated.");
    }

    private static void ClrImports(string root)
    {
        const string pure = """{"name":"JsonRate","input":"text","output":"int","effect":"pure"}""";
        const string read = """{"name":"Fetch","input":"int","output":"text","effect":"read"}""";
        string file = Path.Combine(root, "callbacks.msproj.json");
        string manifest = Project(["Quote.msf"]);
        File.WriteAllText(Path.Combine(root, "Quote.msf"),
            "int Price(int id){var json=Fetch(id); var rate=JsonRate(json); return rate;}");

        static string With(string project, string value) => project.Insert(1, $"\"clrImports\":{value},");
        LibraryProject Load(string value)
        {
            string json = With(manifest, value);
            File.WriteAllText(file, json);
            var loaded = LibraryProject.Load(file);
            Require(LibraryProject.ParseClrImports(json).SequenceEqual(loaded.ClrImports),
                "Editor and disk callback declarations differ.");
            return loaded;
        }

        void Invalid(string value, string expected = "")
        {
            Reject(() => LibraryProject.ParseClrImports(With(manifest, value)), expected);
            File.WriteAllText(file, With(manifest, value));
            Reject(() => LibraryProject.Load(file), expected);
        }

        Require(Load("[]").ClrImports.IsEmpty, "Explicit empty callbacks changed the project.");
        var project = Load($"[{pure},{read}]");
        Require(project.Diagnostics.IsEmpty && project.ClrImports is
            [("JsonRate", TextKind.Text, TextKind.Int, ClrEffect.Pure, null),
             ("Fetch", TextKind.Int, TextKind.Text, ClrEffect.Read, null)], "Lost callback order or signature.");
        Require(Load($"[{read},{read.Replace("Fetch", "fetch")}]").ClrImports.Length == 2,
            "CLR identifiers must be compared ordinally.");

        // Every unary and binary type combination under both effects, in batches of 16.
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };
        TextKind[] kinds = [TextKind.Int, TextKind.Text, TextKind.Bytes, TextKind.Lines];
        foreach (var effect in new[] { ClrEffect.Pure, ClrEffect.Read })
        foreach (var second in kinds.Cast<TextKind?>().Prepend(null))
        {
            var expected = (from input in kinds
                            from output in kinds
                            select new ClrImport($"F{input}{output}", input, output, effect, second)).ToArray();
            string json = JsonSerializer.Serialize(expected, options);
            Require(Load(json).ClrImports.SequenceEqual(expected), $"Lost callback signature for {effect}, {second}.");
        }

        foreach (string value in new[] { "null", "{}", "[null]", "[{}]", $"[{read},{read}]" })
            Invalid(value);
        var malformed = new[]
        {
            """{"name":"Fetch","input":"int","output":"text"}""",
            read.Insert(1, "\"secondInput\":null,"),
            read.Insert(1, "\"secondInput\":1,"),
            read.Insert(1, "\"secondInput\":\"Lines\","),
            read.Insert(1, "\"secondInput\":\"int \","),
            read.Insert(1, "\"secondInput\":\"bytes\",\"secondInput\":\"int\","),
            read.Insert(1, "\"thirdInput\":\"int\","),
            read.Replace("input", "secondInput"),
            read.Insert(1, "\"input\":\"int\","),
            read.Insert(1, "\"path\":\"other.dll\","),
            read.Replace("name", "Name"),
            read.Replace("\"Fetch\"", "null"),
            read.Replace("\"read\"", "1"),
            read.Replace("\"int\"", "null"),
            read.Replace("int", "Int"),
            read.Replace("text", "byte"),
            read.Replace("read", "Read"),
            read.Replace("read", "write")
        };
        foreach (string item in malformed)
            Invalid($"[{item}]");
        foreach (string name in new[] { "", "1A", "Foo.Bar", "Price", "text", "ParseInt", "ReadText",
            "cancellationToken", "if", new string('x', 201) })
            Invalid($"[{read.Replace("Fetch", name)}]");
        var imports = Enumerable.Range(0, 16).Select(i => read.Replace("Fetch", "F" + i)).ToArray();
        imports[0] = read.Replace("Fetch", new string('x', 200));
        Require(Load($"[{string.Join(',', imports)}]").ClrImports.Length == 16, "Rejected at-limit callbacks.");
        Invalid($"[{string.Join(',', imports)},{pure}]", "16");

        // A source dependency can use root callbacks, but cannot declare its own.
        string leaf = Path.Combine(root, "leaf.msproj.json");
        File.WriteAllText(leaf, manifest);
        File.WriteAllText(Path.Combine(root, "middle.msproj.json"), Project([], ["leaf.msproj.json"]));
        var parent = Project([], ["middle.msproj.json"]);
        File.WriteAllText(file, With(parent, $"[{pure},{read}]"));
        Require(LibraryProject.Load(file).ClrImports.SequenceEqual(project.ClrImports),
            "Source imports changed root callbacks.");
        foreach (string value in new[] { "[]", $"[{pure}]" })
        {
            File.WriteAllText(leaf, With(Project(["Quote.msf"]), value));
            Reject(() => LibraryProject.Load(file), "leaf.msproj.json");
        }
    }

    private static void ManifestSnapshot()
    {
        // Unsaved projects can name files that do not exist. Count bytes including any BOM.
        string manifest = "\uFEFF" + Project(["draft.msf"], ["missing.msproj.json"]).Replace("draft", "🌍");
        string full = manifest.PadRight(65536 - (Encoding.UTF8.GetByteCount(manifest) - manifest.Length));
        Require(LibraryProject.ParseClrImports(full).IsEmpty, "Rejected an in-budget unsaved project.");
        Reject(() => LibraryProject.ParseClrImports(full + " "), "bytes");
        Reject(() => LibraryProject.ParseClrImports(null!));
        Reject(() => LibraryProject.ParseClrImports(manifest + "\ud800"));
        Reject(() => LibraryProject.ParseClrImports("{}"));
        Reject(() => LibraryProject.ParseClrImports(Project(["../other.msf"])));
        Reject(() => LibraryProject.ParseClrImports(Project([], ["a/../../other.msproj.json"])));
        Reject(() => LibraryProject.ParseClrImports(Project(["bad.txt"])));
        Reject(() => LibraryProject.ParseClrImports(Project(["draft.msf"], exports: [])));
        var sources = Enumerable.Range(0, 256).Select(i => $"{i}.msf").ToArray();
        var imports = Enumerable.Range(0, 63).Select(i => $"{i}.msproj.json").ToArray();
        Require(LibraryProject.ParseClrImports(Project([.. sources, "./0.msf"], [.. imports, "./0.msproj.json"])).IsEmpty,
            "Aliases consumed the in-memory file budget.");
        Reject(() => LibraryProject.ParseClrImports(Project([.. sources, "extra.msf"])), "256");
        Reject(() => LibraryProject.ParseClrImports(Project([], [.. imports, "extra.msproj.json"])), "64");
    }

    private static void Diagnostics(string root)
    {
        // The joined text happens to parse, but a declaration must not span files.
        string project = Path.Combine(root, "errors.msproj.json");
        File.WriteAllText(project, Project(["first.msf", "last.msf"]));
        const string first = "int Price() { return 1;";
        File.WriteAllText(Path.Combine(root, "first.msf"), first);
        File.WriteAllText(Path.Combine(root, "last.msf"), "}");
        var broken = LibraryProject.Load(project);
        Require(broken.Tree.Diagnostics.IsEmpty && broken.Diagnostics.Any(d =>
            broken.Locate(d.Span) == new LibraryLocation("first.msf", first.Length, 0, 1, first.Length + 1)) &&
            broken.Diagnostics.Any(d => broken.Locate(d.Span).File == "last.msf"), "File-level syntax errors disappeared.");
        File.WriteAllText(Path.Combine(root, "first.msf"), "int Price() { return 1; } /*");
        File.WriteAllText(Path.Combine(root, "last.msf"), "*/ int Next() { return 2; }");
        broken = LibraryProject.Load(project);
        Require(broken.Diagnostics.Any(d => d.Code == "MS1002" && broken.Locate(d.Span).File == "first.msf"),
            "A block comment escaped its file.");
    }

    private static void InvalidProjects(string root)
    {
        string file = Path.Combine(root, "invalid.msproj.json");
        void Bad(string json, string message = "")
        {
            File.WriteAllText(file, json);
            Reject(() => LibraryProject.Load(file), message);
        }

        string valid = Project(["Price.msf"]);
        foreach (string json in new[] { "{", "null", "[]", "{}", valid.Replace("assembly", "Assembly"),
            valid.Replace("\"imports\":[]", "\"imports\":null"), valid.Replace("\"Price.msf\"", "null"),
            valid.Replace("\"Price\"", "null"), valid.Replace("\"Price\"", "1"),
            valid.Insert(1, "\"unknown\":0,"), valid.Insert(1, "\"exports\":[],"), valid.Insert(1, "// comment\n") })
            Bad(json);
        foreach (string name in new[] { "", ".X", "A..B", "A.", "../X", "x y", "1name", "Ã", new string('x', 201) })
        {
            Bad(Project(["Price.msf"], assembly: name), "assembly");
            Bad(Project(["Price.msf"], type: name), "type");
            Bad(Project(["Price.msf"], exports: [name]), "export");
        }
        foreach (string name in new[] { "monad.runtime", "System.Runtime", "SYSTEM.PRIVATE.CORELIB" })
            Bad(Project(["Price.msf"], assembly: name), "reserved");
        Bad(Project(["Price.msf"], exports: []), "export");
        Bad(Project(["Price.msf"], exports: ["Price", "Price"]), "duplicate");
        Bad(Project(["Price.msf"], exports: ["a.b"]), "export");
        Bad(Project([]), "sources");
        foreach (string path in new[] { "", "bad.txt", "x\0.msf", "bad\\path.msf", "C:/x.msf",
            Path.Combine(root, "Price.msf"), "../escape.msf", "sub/../../escape.msf", "missing.msf" })
            Bad(Project([path]));
        Bad(Project(["Price.msf"], ["Price.msf"]), "path");
        Bad(Project(["Price.msf"], ["./invalid.msproj.json"]), "cycle");
        File.WriteAllText(Path.Combine(root, "other.msproj.json"), Project([], ["parts/../invalid.msproj.json"]));
        Bad(Project([], ["other.msproj.json"]), "cycle");
        Reject(() => LibraryProject.Load(Path.Combine(root, "Price.msf")));
        Reject(() => LibraryProject.Load(Path.Combine(root, "missing.msproj.json")));
        File.WriteAllBytes(file, [0xff, 0x00]);
        Reject(() => LibraryProject.Load(file));
        File.WriteAllBytes(Path.Combine(root, "bad.msf"), [0xc0, 0x80]);
        Bad(Project(["bad.msf"]), "bad.msf");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(root, "alias.msf"), "Price.msf");
            Directory.CreateSymbolicLink(Path.Combine(root, "linked"), "parts");
            Bad(Project(["alias.msf"]), "link");
            Bad(Project(["linked/Left.msf"]), "link");
        }
    }

    private static void Limits(string root)
    {
        string file = Path.Combine(root, "bounds.msproj.json");
        var exports = Enumerable.Range(0, 64).Select(i => $"F{i}").ToArray();
        var sources = Enumerable.Range(0, 256).Select(i => $"S{i}.msf").ToArray();
        foreach (string source in sources)
            File.WriteAllText(Path.Combine(root, source), $"int F{source[1..^4]}(){{return 0;}}");
        File.WriteAllText(file, Project(sources, exports: exports, assembly: new string('A', 200)));
        Require(LibraryProject.Load(file).Tree.Root.Functions.Length == 256, "At-limit library failed.");
        File.WriteAllText(file, Project([.. sources, "Price.msf"]));
        Reject(() => LibraryProject.Load(file), "256");
        File.WriteAllText(file, Project(sources, exports: [.. exports, "More"]));
        Reject(() => LibraryProject.Load(file), "64");
        string manifest = Project(["large.msf", "large.msf", "./large.msf", "parts/../large.msf"]);
        File.WriteAllText(file, manifest.PadRight(65536));
        File.WriteAllText(Path.Combine(root, "large.msf"), "int Price(){return 0;}".PadRight(1024 * 1024));
        var atLimit = LibraryProject.Load(file);
        Require(atLimit.Diagnostics.IsEmpty && atLimit.Tree.Root.Functions.Length == 1,
            "Duplicate paths must consume the source budget only once.");
        File.AppendAllText(file, " ");
        Reject(() => LibraryProject.Load(file), "bytes");
        File.WriteAllText(file, Project(["large.msf", "Price.msf"]));
        Reject(() => LibraryProject.Load(file), "bytes");
        for (int i = 64; i >= 0; i--)
            File.WriteAllText(Path.Combine(root, $"p{i}.msproj.json"),
                i == 64 ? Project(["Price.msf"]) : Project([], [$"p{i + 1}.msproj.json"]));
        Require(LibraryProject.Load(Path.Combine(root, "p1.msproj.json")).Diagnostics.IsEmpty, "64 projects rejected.");
        Reject(() => LibraryProject.Load(Path.Combine(root, "p0.msproj.json")), "64");
    }
}
