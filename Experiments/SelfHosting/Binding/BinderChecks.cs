// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.MapExecution;

namespace SelfHosting.Binding;

internal static partial class BinderChecks
{
    const string Fixture = "Experiments/SelfHosting/";
    const string Folder = Fixture + "Binding/";
    const string Stack = "examples/collections/Stack.gv";
    const string Positions = "Experiments/TypesBcl/ScalarText/Positions.gv";
    static readonly string[] Frontend = [Stack, Positions, Fixture + "Lexer.gv", Fixture + "Assemble.gv",
        Fixture + "Parser.gv", Fixture + "Frontend.gv", Fixture + "StackChecks.gv", Fixture + "TokenChecks.gv"];
    static readonly string[] Binding = ["BinderModel", "BinderSyntax", "BinderExpressions", "BinderRecovery", "BinderTokens", "Binder",
        "BinderChecks", "BinderBodies", "BinderOperators", "BinderProducts", "BinderGenerics", "BinderNumbers", "BinderBuiltins"];
    static SourceText Load(string path) => new(File.ReadAllText(path), path);
    static readonly Dictionary<string, ParsedFile> Parsed = new(StringComparer.Ordinal);
    static GiveComponent<ParseRequest, ParsedFile> parser = null!;
    static GiveComponent<Document[], Analysis> binder = null!;
    static ImmutableArray<SourceText> BinderModules;

    static void Bootstrap()
    {
        var stages = Binding.Select(n => Load(Folder + n + ".gv")).ToArray();
        var tokens = Frontend.Take(4).Select(Load).ToArray();
        parser = GivePackage.BindComponent<ParseRequest, ParsedFile>("Frontend.Binding.ParseWithContext",
            [.. stages.Take(5), .. tokens]);
        BinderModules = [stages[0], .. stages.Skip(5), tokens[0]];
        binder = GivePackage.BindComponent<Document[], Analysis>("Frontend.Binding.Bind", BinderModules);
        Console.WriteLine("Bootstrap and retained plans: C# GivePackage. Execution: prepared Give components.");
        Console.WriteLine("Candidate: Give Lexer/Assemble, ParseWithContext and Bind. Reference: C# parser and package binder.");
    }

    static ParsedFile Initial(SourceText file)
    {
        if (!Parsed.TryGetValue(file.Text, out var parsed))
            Parsed.Add(file.Text, parsed = parser.RunPrepared(new(file.Text, [])));
        return parsed;
    }

    static FileSyntax Parse(SourceText file) => Initial(file).Syntax;

    // Give decides which headers apply. Cache only the file-local pass,
    // since changing a sibling can change the meaning of an unchanged '<'.
    static Document[] ParseProject(SourceText[] sources, bool pinned = false, bool checkedRun = false, bool parallel = false)
    {
        var files = sources.Select(s => checkedRun ? parser.RunChecked(new(s.Text, [])) : Initial(s)).ToArray();
        var result = new Document[files.Length];
        void ResolveFile(int i)
        {
            var syntax = files[i].Syntax;
            if (files.Length > 1 && syntax is { Owner.Length: > 0, Problems.Length: > 0 })
            {
                var peers = files.Where((_, n) => n != i).Select(f => f.Header).ToArray();
                var request = new ParseRequest(sources[i].Text, peers);
                syntax = (checkedRun ? parser.RunChecked(request) : parser.RunPrepared(request)).Syntax;
            }
            result[i] = new(syntax, i == 1 && pinned);
        }
        if (parallel) Parallel.For(0, files.Length, ParseOptions, ResolveFile);
        else for (int i = 0; i < files.Length; i++) ResolveFile(i);
        return result;
    }

    static void Equal<T>(T expected, T actual, string part)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidDataException($"{part}: expected {expected}, got {actual}");
    }

    // Get the compiler's own visibility sets, including private defaults,
    // in exactly the template environment that bound the working sources.
    static readonly MethodInfo Editable = typeof(GivePackage).GetMethod("EditableDeclarations",
        BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new MissingMethodException("EditableDeclarations");
    static T Property<T>(object unit, string field) =>
        (T)(unit.GetType().GetProperty(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(unit) ?? throw new MissingMemberException(field));

    sealed record Port(SyntaxToken Name, SyntaxToken Type, bool Hidden, bool Writable);
    sealed record Expected(string Owner, string Parent, SyntaxToken Name, string Form, string Access,
        string Generic, SyntaxToken? Result, Port[] Parameters, bool Serial,
        SyntaxToken? Equality = null, SyntaxToken? Ordinal = null);

    static Expected[] Declarations(object? unit, SyntaxTree tree, FileSyntax actual)
    {
        string owner = unit == null ? "" : Property<string>(unit, "Name");
        var visible = unit == null ? ImmutableHashSet<string>.Empty : Property<ImmutableHashSet<string>>(unit, "Public");
        var local = unit == null ? ImmutableHashSet<string>.Empty : Property<ImmutableHashSet<string>>(unit, "Internal");
        string Access(string name) => visible.Contains(name) ? "Public" : local.Contains(name) ? "Internal" : "Private";
        Equal(owner, actual.Owner, tree.SourceText.Path + " namespace");
        var imports = unit == null ? [] : Property<ImmutableArray<string>>(unit, "Imports");
        Equal(string.Join(',', imports), string.Join(',', actual.Imports.Select(i => i.Text)), owner + " imports");
        var result = new List<Expected>();
        Port Field(FieldSyntax f) => new(f.Name, f.Type, f.IsPrivate, false);
        void Function(FunctionSyntax fn, string parent = "")
        {
            string access = parent == "" ? Access(fn.Name.Text) : fn.AccessKeyword?.Text switch
            {
                "private" => "Private", "internal" => "Internal", _ => "Public"
            };
            string kind = parent.Length != 0 ? "Method" : fn.ConstantKeyword != null ? "Constant" : "Function";
            // The reference adds a receiver to member signatures. Give
            // represents it with the containing type, outside the source list.
            var ports = fn.Parameters.Select((n, i) => new Port(n, fn.ParameterTypes[i], false, fn.MutParameter == i));
            result.Add(new(owner, parent, fn.Name, kind, access, fn.TypeParameter?.Text ?? "", fn.ReturnType,
                ports.Skip(parent == "" ? 0 : 1).ToArray(), fn.SerialKeyword != null));
        }
        if (unit != null)
        {
            foreach (var hook in Property<System.Collections.IEnumerable>(unit, "Hooks"))
            {
                var fn = Property<FunctionSyntax>(hook, "Signature");
                string form = Property<object>(hook, "Effect").ToString() == "Read" ? "Reader" : "Ordered";
                var ports = fn.Parameters.Select((n, i) => new Port(n, fn.ParameterTypes[i], false, false));
                result.Add(new(owner, "", fn.Name, form, "Private", "", fn.ReturnType, [.. ports], false));
            }
        }
        foreach (var fn in tree.Root.Functions) Function(fn);
        foreach (var type in tree.Root.Types)
        {
            string name = type.Name.Text;
            result.Add(new(owner, "", type.Name, type.IsUnion ? "Union" : "Record", Access(name),
                type.TypeParameter?.Text ?? "", null, type.Fields.Select(Field).ToArray(), false,
                type.EqualityField, type.OrdinalField));
            foreach (var method in type.Members) Function(method, name);
            foreach (var option in type.Cases)
                result.Add(new(owner, name, option.Name, "Variant", Access(name), "", null,
                    option.Parameters.Select(Field).ToArray(), false));
        }
        return [.. result.OrderBy(e => e.Name.Span.Start)];
    }

    static void CheckSignature(Expected expected, Declaration actual, Symbol symbol, bool pinned)
    {
        string id = $"{expected.Owner}.{expected.Parent}.{expected.Name.Text}";
        Equal((expected.Owner, expected.Parent, expected.Name.Text, expected.Form, expected.Access, pinned),
            (symbol.Owner, symbol.Parent, symbol.Name, symbol.Form.Case, symbol.Access.Case, symbol.Pinned), id + " symbol");
        Equal((expected.Parent, expected.Name.Text, expected.Name.Span, expected.Form, expected.Access, expected.Serial),
            (actual.Parent, actual.Name.Text, actual.Name.Site.Span, actual.Form.Case, actual.Access.Case, actual.IsSerial), id);
        Equal(expected.Generic, string.Join(',', actual.Generics.Select(g => g.Text)), id + " generic parameters");
        void CheckType(SyntaxToken token, TypeUse type, bool callback = false)
        {
            Equal(token.Text, type.Render(callback), id + " type");
            Equal(token.Span, new TextSpan(type.Head.Site.Start, type.Width), id + " type span");
        }
        if (expected.Result is { } token) CheckType(token, actual.Result);
        else Equal(expected.Parent == "" ? expected.Name.Text : expected.Parent, actual.Result.Render(false), id + " constructed type");
        var keys = new[] { (Word: expected.Equality, Ordinal: false), (Word: expected.Ordinal, Ordinal: true) }
            .Where(k => k.Word != null).OrderBy(k => k.Word!.Span.Start).ToArray();
        Equal(keys.Length, actual.Keys.Length, id + " key clauses");
        foreach (var (key, clause) in keys.Zip(actual.Keys))
            Equal((key.Word!.Text, key.Word.Span, key.Ordinal), (clause.Word.Text, clause.Word.Site.Span, clause.Ordinal),
                id + " key field");
        Equal(expected.Parameters.Length, actual.Parameters.Length, id + " arity");
        foreach (var (port, slot) in expected.Parameters.Zip(actual.Parameters))
        {
            Equal((port.Name.Text, port.Name.Span, port.Hidden, port.Writable),
                (slot.Name.Text, slot.Name.Site.Span, slot.Kind.Case == "PrivateField", slot.Kind.Case == "Writable"), id + " parameter or field");
            CheckType(port.Type, slot.Type, slot.Kind.Case == "Callback");
        }
    }

    static Symbol At(Analysis analysis, SymbolId id) => analysis.Symbols.Single(s => s.Id == id);

    // The public semantic API exposes calls directly. For type tokens
    // compare against the declarations in the bound file and VisibleFrom,
    // retaining the referenced declaration's source file and name span.
    static void CompareTypes(GivePackage? package, SourceText[] sources, Expected[][] expected,
        SyntaxTree[] trees, Analysis analysis)
    {
        int count = 0;
        for (int i = 0; i < sources.Length; i++)
        {
            var tree = trees[i];
            var visible = (package?.VisibleFrom(sources[i].Path) ?? [])
                .Where(d => d.Declaration is TypeDeclarationSyntax)
                .Select(d => (d.Source.Path, Type: (TypeDeclarationSyntax)d.Declaration))
                .Concat(tree.Root.Types.Select(t => (sources[i].Path, Type: t))).ToArray();
            for (int j = 0; j < expected[i].Length; j++)
            {
                var declaration = expected[i][j];
                var id = new SymbolId(i, j);
                var uses = analysis.Types.Where(t => t.Source == id).ToDictionary(t => t.Site.Span);
                var types = declaration.Parameters.Select(f => f.Type).Prepend(declaration.Result).OfType<SyntaxToken>();
                foreach (var type in types)
                foreach (var token in tree.Tokens.Where(t => t.Kind == TokenKind.Identifier &&
                    t.Span.Start >= type.Span.Start && t.Span.End <= type.Span.End))
                {
                    count++;
                    var use = uses[token.Span];
                    string part = $"{sources[i].Path}/{declaration.Name.Text}/{token.Text} at {token.Span.Start}";
                    if (declaration.Generic.Split(',').Contains(token.Text))
                    {
                        Equal("Parameter", use.Kind.Case, part);
                        Equal(id, use.Target, part + " parameter owner");
                    }
                    else if (visible.SingleOrDefault(t => t.Type.Name.Text == token.Text) is { Type: { } record } target)
                    {
                        Equal("Nominal", use.Kind.Case, part);
                        Equal(target.Path, sources[use.Target.File].Path, part + " document");
                        Equal(record.Name.Span, expected[use.Target.File][use.Target.Index].Name.Span, part + " definition");
                    }
                    else
                    {
                        Equal("Builtin", use.Kind.Case, part);
                        Equal(new SymbolId(-1, -1), use.Target, part + " built-in");
                    }
                }
            }
        }
        Equal(count, analysis.Types.Length, "type occurrence count");
    }

    static void CompareDeclarations(GivePackage package, SourceText[] sources, Document[] documents,
        Analysis actual, GiveCompilation? compilation = null)
    {
        SyntaxTree[] trees = [.. sources.Select(s => package.SourceTree(s.Path) ??
            throw new InvalidDataException("Missing C# tree " + s.Path))];
        var expected = new Expected[sources.Length][];
        for (int i = 0; i < sources.Length; i++)
        {
            var tree = trees[i];
            var syntax = documents[i].Syntax;
            Equal(sources[i].Text.Length, syntax.End.Start, sources[i].Path + " EOF");
            var unit = Editable.Invoke(package, [sources[i].Path])!;
            var reference = expected[i] = Declarations(unit, tree, syntax);
            Equal(reference.Length, syntax.Declarations.Length, sources[i].Path + " count");
            Equal(reference.Length, syntax.Bodies.Length, sources[i].Path + " body count");
            for (int j = 0; j < reference.Length; j++)
                CheckSignature(reference[j], syntax.Declarations[j], At(actual, new(i, j)), documents[i].Pinned);
            if (compilation == null) continue;
            var semantic = compilation.GetSemanticModel(tree);
            foreach (var fn in tree.Root.Functions.Concat(tree.Root.Types.SelectMany(t => t.Members)))
            {
                var symbol = semantic.GetDeclaredSymbol(fn) ?? throw new InvalidDataException("Absent C# declaration");
                var parent = tree.Root.Types.SingleOrDefault(t => t.Members.Any(m => ReferenceEquals(m, fn)))?.Name.Text;
                Equal((syntax.Owner, parent, sources[i].Path, false),
                    (symbol.Namespace, symbol.DeclaringType, symbol.Document.Path, symbol.Pinned), "declared symbol");
                Equal(true, ReferenceEquals(fn, symbol.Declaration), "C# occurrence");
            }
        }
        Equal(expected.Sum(e => e.Length), actual.Symbols.Length, "symbol count");
        CompareTypes(package, sources, expected, trees, actual);
    }

    static string Canonical(string name) => name == "string" ? "text" : name;

    // Only the comparison boundary renders the reference API's compact
    // spelling. The Give result keeps each namespace and slot separate.
    static string Arguments(BoundArgument[] slots) => string.Join(",", slots.Select(s => s.Name));

    static string DisplayType(BoundType type) => Canonical(type.Name) +
        (type.Arguments.Length == 0 ? "" : "<" + Arguments(type.Arguments) + ">") + (type.Array ? "[]" : "");

    static int CompareCalls(GiveCompilation compilation, Document[] documents, Analysis actual)
    {
        int count = 0;
        for (int i = 0; i < compilation.Documents.Length; i++)
        {
            var tree = compilation.Documents[i];
            var semantic = compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.Root.DescendantNodes().OfType<InvocationSyntax>())
            {
                var reference = semantic.GetCall(invocation);
                if (reference?.Symbol == null) continue;
                var info = reference.Binding;
                var symbol = reference.Symbol;
                var binding = actual.Calls.Single(c => c.Source.File == i && c.Site.Span == invocation.Name.Span);
                var target = At(actual, binding.Target);
                string part = tree.SourceText.Path + "/" + invocation.Name.Text;
                Equal((symbol.Namespace, symbol.DeclaringType ?? "", symbol.Declaration.Name.Text, symbol.Pinned),
                    (target.Owner, target.Parent, target.Name, target.Pinned), part + " call target");
                Equal(symbol.Declaration.Name.Span, documents[target.Id.File].Syntax.Declarations[target.Id.Index].Name.Site.Span,
                    part + " target span");
                Equal((info.TypeArgument ?? "", info.Inferred), (Arguments(binding.Substitutions), binding.Inferred), part + " type argument");
                Equal(Canonical(info.ResultType), DisplayType(binding.Result), part + " result");
                count++;
            }
        }
        Equal(count, actual.Calls.Count(c => At(actual, c.Target).Form.Case != "Record"), "resolved function calls");
        return count;
    }

    static void CheckDiagnostics(SourceText[] sources, GiveCompilation compilation, Analysis actual, string code)
    {
        Equal(code == "" ? 0 : 1, compilation.Diagnostics.Length, $"reference diagnostic count ({string.Join(", ", compilation.Diagnostics.Select(d => d.Diagnostic.Message))})");
        Equal(compilation.Diagnostics.Length, actual.Diagnostics.Length, "candidate diagnostic count");
        foreach (var (reference, issue) in compilation.Diagnostics.Zip(actual.Diagnostics))
        {
            Equal(code, reference.Diagnostic.Code, "independent expected error");
            int file = reference.Document == null ? -1 : Array.FindIndex(sources, f => f.Path == reference.Document.Path);
            Equal((file, reference.Diagnostic.Code, reference.Diagnostic.Span),
                (issue.File, issue.Problem.CodeName, issue.Problem.Site.Span), "diagnostic");
        }
    }

    static GiveModule Pin(SourceText source)
    {
        var bytes = GiveModule.Create(source).Write();
        return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    static int checks, failures, refusals, calls;
    static void Check(string name, Action body)
    {
        int before = failures;
        try { body(); if (before == failures) checks++; }
        catch (Exception error)
        {
            failures++;
            Console.Error.WriteLine($"FAIL {name} | {error.Message}");
        }
    }

    static void Case(string name, string code, string source, string? dependency = null, bool pinned = false,
        int expectedCalls = 0, bool checkedRun = false)
    {
        Check(name, () =>
        {
            SourceText[] sources = dependency == null ? [new(source, "A.gv")] : [new(source, "A.gv"), new(dependency, "B.gv")];
            var trees = sources.Take(pinned ? 1 : sources.Length).Select(SyntaxTree.ParseGiveText).ToImmutableArray();
            var reference = new GiveCompilation(trees, pinned ? [Pin(sources[1])] : []);
            var documents = ParseProject(sources, pinned);
            var actual = binder.RunPrepared(documents);
            CheckDiagnostics(sources, reference, actual, code);
            Equal(0, actual.UnsupportedBodies.Length, "unexpected unsupported body");
            if (checkedRun)
            {
                var detached = ParseProject(sources, pinned, checkedRun: true);
                var verified = binder.RunChecked(detached);
                Equal(System.Text.Json.JsonSerializer.Serialize(actual), System.Text.Json.JsonSerializer.Serialize(verified),
                    name + " checked/prepared");
            }
            if (code == "")
            {
                if (!pinned) CompareDeclarations(reference.Package!, sources, documents, actual, reference);
                int compared = CompareCalls(reference, documents, actual);
                Equal(expectedCalls, compared, "independent call count");
                calls += compared;
            }
            else refusals++;
            Console.WriteLine($"PASS {name} | {reference.Diagnostics.FirstOrDefault()?.Diagnostic.Code ?? "clean"}" +
                (pinned ? " | verified pin" : "") + (checkedRun ? " | checked and prepared" : ""));
        });
    }

    static void Controls()
    {
        const string main = "namespace App; public int main(int n){return ";
        const string consumer = "namespace App; import Lib; public int main(int n){return Price(n);}";
        const string library = "namespace Lib; public int Price(int x){return x + 1;}";
        const string packageOnly = "namespace Lib; internal int Price(int x){return x;} public int Other(int x){return Price(x);}";
        Case("forward helper", "", main + "Price(n);} private int Price(int x){return x+1;}", expectedCalls: 1, checkedRun: true);
        Case("member, grouping and field", "", main + "(Order(n)).Cost();} record Order {int count; operation int Cost(){return self.count;}}", expectedCalls: 1);
        Case("same member, different owners", "", main + "A(n).X()+B(n).X();} record A{int a; operation int X(){return self.a;}} record B{int b; operation int X(){return self.b;}}", expectedCalls: 2);
        Case("inferred identity", "", main + "Id(n);} private T Id<T>(T x){return x;}", expectedCalls: 1);
        Case("explicit identity", "", main + "Id<int>(n);} private T Id<T>(T x){return x;}", expectedCalls: 1);
        Case("generic result as receiver", "", main + "Id(Order(n)).Cost();} record Order{int x; operation int Cost(){return self.x;}} private T Id<T>(T x){return x;}", expectedCalls: 2);
        Case("integer suffix and widening", "", "namespace App; public ulong main(uint n){return Large(n);} ulong Large(ulong x){return 0xFFFF_FFFF_FFFF_FFFFul;}", expectedCalls: 1);
        Case("out of range literal", "MS5116", "namespace App; public ulong main(){return 18446744073709551616UL;}");
        const string rows = "namespace Lib; public record Row{int[] data;} public record Batch{Row first; Row last;}";
        Check("imported array port", () =>
        {
            SourceText[] sources = [new("namespace App; import Lib; public int ReadBatch(Batch b){return 1;} public int main(int n){return n;}", "Client.gv"), new(rows, "Records.gv")];
            var package = GivePackage.BindEditableLibraries([.. sources]);
            var docs = ParseProject(sources);
            var actual = binder.RunPrepared(docs);
            EnsureClean(sources, actual);
            CompareDeclarations(package, sources, docs, actual);
            Equal(0, actual.UnsupportedBodies.Length, "array port bodies");
            Console.WriteLine("PASS imported nested array port | editable libraries");
        });
        const string clientPort = "namespace App; import Lib; public int ReadBatch(Batch b){return 1;} public int main(int n){return n;}";
        foreach (var (label, declaration) in new[]
        {
            ("imported union array", "public union Batch{Tree(int[] nodes);Error(int code);}"),
            ("imported nested union array", "public record Row{int[] nodes;} public union Batch{Error(int code);Tree(Row row);}")
        })
        {
            Check(label, () =>
            {
                SourceText[] sources = [new(clientPort, "Client.gv"), new("namespace Lib; " + declaration, "Lib.gv")];
                var package = GivePackage.BindEditableLibraries([.. sources]);
                var docs = ParseProject(sources);
                var actual = binder.RunPrepared(docs);
                EnsureClean(sources, actual);
                CompareDeclarations(package, sources, docs, actual);
                Equal(0, actual.UnsupportedBodies.Length, label + " body coverage");
            });
        }
        Case("foreign union without array", "GV4011", clientPort, "namespace Lib; public union Batch{Tree(int node);Error(int code);}");
        Case("ordinary foreign port", "GV4011", "namespace App; import Lib; public int ReadBatch(Batch b){return 1;}", rows.Replace("int[]", "int"));
        Case("interpolated call and addition", "", "namespace App; public string main(int n){return $\"{Inc(n)} {n + 1}\";} int Inc(int x){return x + 1;}", expectedCalls: 1, checkedRun: true);
        Case("nested interpolation", "", "namespace App; public string main(int n){return $\"outer { $\"inner {n}\" }\";}");
        Case("unresolved call in second hole", "MS5106", "namespace App; public string main(int n){return $\"🎸 {n} {Missing(n)}\";}");
        Case("unresolved value in hole", "MS5105", "namespace App; public string main(int n){return $\"{absent}\";}");
        Case("unformattable bytes", "GV2029", "namespace App; public string main(bytes b){return $\"{b}\";}");
        Case("typed local", "", "namespace App; public int main(int n){int x=n; var y=x+1; return y;}");
        Case("same namespace private", "", main + "Price(n);}", "namespace App; private int Price(int x){return x;}", expectedCalls: 1);
        Case("editable import", "", consumer, library, expectedCalls: 1);
        Case("pinned import", "", consumer, library, true, 1);
        Case("internal import", "", consumer, packageOnly, expectedCalls: 2);
        Case("private import", "MS5106", consumer, library.Replace("public", "private"));
        Case("internal behind pin", "MS5106", consumer, packageOnly, true);
        Case("changed argument type", "MS5108", consumer, "namespace Lib; public int Price(bool x){return 1;}");
        Case("unresolved call", "MS5106", "// 🎸\r\n" + main + "Absent(n);}", checkedRun: true);
        Case("unresolved outer before argument", "MS5106", main + "Missing(Unknown(n));}");
        Case("unresolved variable", "MS5105", main + "absent;}");
        Case("unresolved type", "GV4002", "namespace App; public int main(Absent n){return 0;}");
        Case("unresolved field type", "GV4004", main + "n;} record Box{Absent x;}");
        Case("missing import", "MS5299", consumer);
        Case("duplicate import", "GV4001", consumer.Replace("import Lib;", "import Lib; import Lib;"), library);
        Case("duplicate function", "MS5103", main + "n;} int F(){return 1;} int F(){return 2;}");
        Case("duplicate public", "GV4001", main + "n;} public int main(int x){return x;}");
        Case("duplicate record", "GV4004", main + "n;} record Box{int x;} record Box{int y;}");
        Case("duplicate field", "GV2004", main + "n;} record Box{int x;int x;}");
        Case("duplicate parameter", "MS5104", "namespace App; public int main(int n,int n){return 0;}");
        Case("duplicate local", "MS5104", "namespace App; public int main(int n){var x=n; var x=n; return x;}");
        Case("use in initializer", "MS5105", "namespace App; public int main(int n){var x=x; return x;}");
        Case("exposed result", "GV4011", "namespace App; record Box{int x;} public Box Make(int x){return Box(x);}");
        Case("exposed parameter", "GV4011", "namespace App; record Box{int x;} public int ReadBox(Box b){return b.x;}");
        Case("internal field in public record", "GV4011", main + "n;} internal record Cell{int x;} public record Pair{Cell cell;}");
        Case("private member", "GV4014", main + "Box(n).Get();} record Box{int x; private operation int Get(){return self.x;}}");
        Case("missing field", "MS5100", main + "Box(n).absent;} record Box{int x;}");
        Case("constructor arity", "MS5107", main + "Box().x;} record Box{int x;}");
        Case("constructor type", "MS5108", main + "Box(true).x;} record Box{int x;}");
        Case("argument count", "MS5107", main + "Price(n,n);} int Price(int x){return x;}");
        Case("argument type", "MS5108", main + "Price(false);} int Price(int x){return x;}");
        Case("return type", "MS5109", main + "false;}");
        Case("missing closing parenthesis", "MS2001", "namespace App; public int main(int n {return n;}");
        Case("missing parameter", "MS2001", "namespace App; public int main(int ){return 1;}");
        Case("missing name", "MS2002", "namespace App; public int (int x){return x;}");
        Case("missing brace", "MS2001", main + "n;");
        Case("missing field terminator", "MS2001", "namespace App; public record Bad{int x}");
        Case("missing initializer", "MS2004", "namespace App; public int main(){var n = ; return n;}");
        Case("incomplete addition", "MS2004", main + "n + ;}");
        Case("unclosed group", "MS2001", main + "(n + 1;}");
        Case("missing return expression", "MS2004", main + ";}");
        Case("missing declaration", "GV4001", "namespace App; public");
    }


    // Bind the buffers as one project on both sides. Parsing a supplied
    // reference tree in isolation would lose the namespace's helper names.
    static void HeaderControls()
    {
        var caller = new SourceText("namespace App; public int main(int n){return Id<int>(n);}", "Caller.gv");
        var sibling = new SourceText("namespace App; private T Id<T>(T x){return x;}", "Helper.gv");
        var imports = new SourceText("namespace App; import Lib; private int Next(int n){return n + 1;}", "Imports.gv");
        var library = new SourceText("namespace Lib; public T Id<T>(T x){return x;}", "Library.gv");

        void Accept(string name, string owner, params SourceText[] files) => Check(name, () =>
        {
            var package = GivePackage.BindEditableLibraries([.. files]);
            var documents = ParseProject(files);
            var result = binder.RunPrepared(documents);
            EnsureClean(files, result);
            Equal(0, result.UnsupportedBodies.Length, name + " bodies");
            CompareDeclarations(package, files, documents, result);
            var target = At(result, result.Calls.Single().Target);
            Equal((owner, "Id"), (target.Owner, target.Name), name + " resolved call");
            Equal((1, 0), CheckPackageCalls(package, files, result), name + " package calls");
            calls++;
            Console.WriteLine($"PASS {name} | {owner}.Id<int>");
        });

        void Reject(string name, SourceText client, params SourceText[] peers) => Check(name, () =>
        {
            SourceText[] files = [client, .. peers];
            var documents = ParseProject(files);
            var result = binder.RunPrepared(documents);
            var problem = result.Diagnostics.Single();
            Equal((0, "MS2001", new TextSpan(client.Text.IndexOf('>'), 1)),
                (problem.File, problem.Problem.CodeName, problem.Problem.Site.Span), name + " angle");
            Equal(0, result.Symbols.Length + result.Types.Length + result.Calls.Length, name + " refused facts");
            try { GivePackage.BindEditableLibraries([.. files]); }
            catch (InvalidDataException error) when (error.InnerException is GiveSourceError reference)
            {
                Equal(client.Path, reference.File.Path, name + " reference file");
                CompareProblems(name, [reference.Issue], documents[0].Syntax.Problems);
                CheckFileIssues(name, [reference.Issue], result);
                refusals++;
                Console.WriteLine($"PASS {name} | {reference.Issue.Code}");
                return;
            }
            throw new InvalidDataException(name + " unexpectedly accepted by C#");
        });

        Accept("private peer declared later", "App", caller, sibling);
        Accept("private peer declared first", "App", sibling, caller);
        Reject("removed peer template", caller, new SourceText("namespace App; private int Id(int x){return x;}", sibling.Path));
        Accept("shared import", "Lib", caller, imports, library);
        Reject("unimported template", caller, library);
        Reject("hidden library helper", caller, imports,
            new SourceText("namespace Lib; private T Id<T>(T x){return x;} public T Other<T>(T x){return x;}", library.Path));
        Reject("unrelated import", caller, imports, new SourceText(library.Text.Replace("Id", "Other"), library.Path));
        Reject("comparison with imports",
            new("namespace App; import Lib; public bool main(int n){return 0 < n > 4;}", caller.Path), library);
        Reject("file-local record template", caller, new SourceText("namespace App; private record Id<T>{T x;}", sibling.Path));
        Accept("restored peer template", "App", caller, sibling);
    }

    static void PredicateSignature()
    {
        const string root = "examples/collections/predicates/";
        SourceText[] sources = [Load(root + "BuildChecks.gv"), Load(root + "Predicates.gv")];
        var package = GivePackage.BindEditableLibraries([.. sources]);
        var docs = ParseProject(sources);
        var result = binder.RunPrepared(docs);
        EnsureClean(sources, result);
        CompareDeclarations(package, sources, docs, result);
        var id = result.Symbols.Single(s => s.Name == "ForAll").Id;
        var slot = docs[id.File].Syntax.Declarations[id.Index].Parameters[1];
        Equal(("Callback", "bool", "int"), (slot.Kind.Case, slot.Type.Head.Text, slot.Type.Arguments.Single().Text),
            "callback type");
        Equal(4, result.Types.Count(t => t.Source == id), "return, element, callback result and input occurrences");
        Equal(true, result.UnsupportedBodies.Contains(id), "callback body outside the expression subset");
        Console.WriteLine("PASS imported predicate with bool(int) callback | signature only");
    }

    // Observe the actual verified block products. This inspection is
    // test-only and supplies no plan, type or signature to the candidate.
    // Inspect the verified registry, including the root and every generated continuation.
    static (string Name, int Width)[] StateFields(object component)
    {
        static T Field<T>(object target, string name) => (T)(target.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target)
            ?? throw new MissingFieldException(name));
        var method = Field<EntryRunner>(component, "method");
        var root = Field<Monad.Computation.EntrySummary>(method, "entry");
        var registry = Field<Monad.Computation.EntryRegistry>(method, "definitions");
        var plans = Field<ImmutableDictionary<string, Monad.Computation.EntrySummary>>(registry, "summaries");
        Equal(true, plans.ContainsKey(root.Name), root.Name + " registered root");
        Console.WriteLine($"{root.Name} | {plans.Count} definitions");
        return plans.Values.SelectMany(plan => plan.Plan.Steps
            .Where(step => step.Activity.Name == "BlockState")
            .Select(step => (plan.Name, step.Activity.Inputs.Length))).ToArray();
    }

    static void SignatureState()
    {
        var widths = StateFields(binder);
        int signature = widths.Single(w => w.Name == "Frontend.Binding.BindSignatures").Width;
        int maximum = widths.Max(w => w.Width);
        var parserLoops = StateFields(parser);
        int parserWidth = parserLoops.Max(w => w.Width);
        foreach (string phase in new[] { "ReadDeclarations", "Methods", "Variants", "ExpandDeclarations" })
        {
            int width = parserLoops.Single(w => w.Name == "Frontend.Binding." + phase).Width;
            Equal(true, width is > 0 and < 64, phase + " loop capacity");
            Console.WriteLine($"Declaration loop {phase} | {width} state fields");
        }
        Console.WriteLine($"Widest loops | binder {widths.MaxBy(w => w.Width)}, parser {parserLoops.MaxBy(w => w.Width)}");
        Equal(true, signature > 0, "signature loop state");
        Equal(true, maximum > 0, "binder loop state");
        Equal(true, parserWidth > 0, "parser loop state");
        Console.WriteLine($"PASS signature loop {signature} state fields, binder maximum {maximum}, " +
            $"parser maximum {parserWidth}");
    }

    static void CandidateEdits()
    {
        const string consumer = "namespace App; import Lib; public int main(int n){return Price(n);}";
        const string library = "namespace Lib; public int Price(int n){return n;}";
        var caller = new SourceText(consumer, "Consumer.gv");
        var provider = new SourceText(library, "Library.gv");
        Document[] original = [new(Parse(caller), false), new(Parse(provider), false)];
        var first = binder.RunPrepared(original);
        Equal(0, first.Diagnostics.Length, "original candidate");
        Equal(new SymbolId(1, 0), first.Calls.Single().Target, "forward dependency");
        var header = original[1].Syntax;
        var declaration = header.Declarations.Single();
        var hidden = declaration with { Access = new PublishedCase("Frontend.Binding.Access", "Private",
            new Dictionary<string, object>()) };
        var reverse = binder.RunPrepared([original[1], original[0]]);
        Equal(new SymbolId(0, 0), reverse.Calls.Single().Target, "reordered dependency");
        Equal("Lib", At(reverse, reverse.Calls.Single().Target).Owner, "reordered owner");
        // Only the Give declaration changes. Neither a fresh C# parse nor a
        // changed source buffer can account for the new consumer diagnostic.
        var changed = binder.RunPrepared([original[0], new(header with { Declarations = [hidden] }, false)]);
        var issue = changed.Diagnostics.Single();
        Equal((0, "MS5106", new TextSpan(consumer.IndexOf("Price", StringComparison.Ordinal), 5)),
            (issue.File, issue.Problem.CodeName, issue.Problem.Site.Span), "candidate visibility edit");
        var slot = declaration.Parameters.Single();
        var type = slot.Type with { Head = slot.Type.Head with { Text = "bool" } };
        var changedSignature = declaration with { Parameters = [slot with { Type = type }] };
        var next = binder.RunPrepared([original[0], new(header with { Declarations = [changedSignature] }, false)]);
        var mismatch = next.Diagnostics.Single();
        Equal((0, "MS5108"), (mismatch.File, mismatch.Problem.CodeName), "candidate signature edit");
        // A late signature refusal must publish neither the preceding
        // declarations nor partial type or call facts from the earlier file.
        var unknown = slot.Type with { Head = slot.Type.Head with { Text = "Absent" } };
        var bad = declaration with { Parameters = [slot with { Type = unknown }] };
        var early = binder.RunPrepared([original[0], new(header with { Declarations = [bad] }, false)]);
        var refusal = early.Diagnostics.Single();
        Equal((1, "GV4002", declaration.Name.Site.Span),
            (refusal.File, refusal.Problem.CodeName, refusal.Problem.Site.Span), "signature exit");
        Equal((0, 0, 0, 0), (early.Symbols.Length, early.Types.Length, early.Calls.Length, early.UnsupportedBodies.Length),
            "unpublished facts after signature exit");
        Equal("Public", At(first, first.Calls.Single().Target).Access.Case, "previous snapshot");
        Equal(0, binder.RunPrepared(original).Diagnostics.Length, "restored candidate");
        Console.WriteLine("PASS Give-only edits to visibility and parameter type, reversed documents and retained snapshot");
    }

    static (int Compared, int Missing) CheckPackageCalls(GivePackage package, SourceText[] sources, Analysis result)
    {
        int compared = 0, missing = 0;
        foreach (var use in result.Calls)
        {
            var target = At(result, use.Target);
            var path = sources[use.Source.File].Path;
            var info = package.CallAt(path, use.Site.Span);
            if (info == null)
            {
                // Constructors and uninstantiated templates can lack a
                // function call fact. Never include them as agreements.
                missing++;
                continue;
            }
            var description = $"{path} at {use.Site.Start}";
            Equal((info.Namespace, info.DeclaringType ?? "", info.Name),
                (target.Owner, target.Parent, target.Name), description + " target");
            Equal(Canonical(info.ResultType), DisplayType(use.Result), description + " result");
            Equal((info.TypeArgument ?? "", info.Inferred),
                (Arguments(use.Substitutions), use.Inferred), description + " substitution");
            compared++;
        }
        return (compared, missing);
    }

    static void Components(bool completeProjectOnly = false)
    {
        string[] paths = [.. Frontend, .. Binding.Select(n => Folder + n + ".gv"), Folder + "Source.gv", Folder + "BrowserBinding.gv"];
        int coreSize = Frontend.Length + Binding.Length;
        var sources = paths.Select(Load).ToArray();
        ParseComponents(sources);
        Console.WriteLine("Large project: Give StartProject and BindNext, one file's bodies per component request.");
        int[] sizes = completeProjectOnly ? [sources.Length] : [2, 3, 4, 5, Frontend.Length, coreSize, sources.Length];
        foreach (int size in sizes)
        {
            var files = sources[..size];
            var inputs = ParseProject(files, parallel: true);
            if (size == sources.Length)
                foreach (var (source, document) in files.Zip(inputs))
                    Console.WriteLine($"{source.Path} | Give parse {document.Syntax.ParseStatus}, {document.Syntax.Declarations.Length} declarations");
            var package = GivePackage.BindEditableLibraries([.. files]);
            var actual = Staged.Bind(inputs);
            if (size < coreSize) Equal(System.Text.Json.JsonSerializer.Serialize(binder.RunPrepared(inputs)),
                System.Text.Json.JsonSerializer.Serialize(actual), "whole and staged component facts");
            EnsureClean(files, actual);
            CompareDeclarations(package, files, inputs, actual);
            var (compared, absent) = CheckPackageCalls(package, files, actual);
            if (size == sources.Length)
            {
                foreach (var group in actual.UnsupportedBodies.GroupBy(id => id.File))
                {
                    int syntax = group.Count(id => !inputs[id.File].Syntax.Bodies[id.Index].Supported);
                    Console.WriteLine($"PARTIAL {files[group.Key].Path} | {syntax} unparsed bodies, " +
                        $"{group.Count() - syntax} outside binding coverage");
                    foreach (var id in group)
                    {
                        var tree = inputs[id.File].Syntax;
                        var name = tree.Declarations[id.Index].Name;
                        string stage = tree.Bodies[id.Index].Supported ? "Bind" : "ParseWithContext";
                        Console.WriteLine($"  {stage} {name.Text} at {name.Site.Start}");
                    }
                }
            }
            Equal(true, actual.Symbols.Length > 0 && actual.Types.Length > 0, "empty component result");
            if (size == sources.Length)
                Equal(true, compared > 0, "missing resolved component calls");
            Console.WriteLine($"PASS through {files[^1].Path} | {size} files, {actual.Symbols.Length} declarations, " +
                $"{actual.Types.Length} type occurrences, {compared} checked calls, {absent} without C# facts, " +
                $"{actual.UnsupportedBodies.Length} unsupported bodies");
        }
    }

    // Load the existing fixture data once. F# only enumerates the same
    // sources as Check.fsx, including its generated lexer-only inputs.
    static (int Lexical, string[] Examples, string[] Valid, string[] Invalid) Corpus()
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            ArgumentList = { "fsi", "--nologo", "--quiet", "--readline-" },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        using var fsi = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Start FSI");
        fsi.StandardInput.WriteLine("""
            #load "Experiments/SelfHosting/Cases.fsx"
            #load "Experiments/SelfHosting/ParserCases.fsx"
            open System.Text.Json
            let files, lexer = Cases.inputs "." |> Seq.toArray |> Array.partition (fun (name,_) -> name.EndsWith(".gv"))
            let paths = files |> Array.map fst |> Array.filter (fun name -> name.StartsWith("examples/"))
            printfn "%s" (JsonSerializer.Serialize([|[|string lexer.Length|];paths;List.toArray ParserCases.valid;List.toArray ParserCases.invalid|]))
            ;;
            #quit;;
            """);
        fsi.StandardInput.Close();
        var output = fsi.StandardOutput.ReadToEnd();
        fsi.WaitForExit();
        Equal(0, fsi.ExitCode, "load fixture");
        var data = System.Text.Json.JsonSerializer.Deserialize<string[][]>(output)!;
        Equal(true, data[1].Contains(Stack, StringComparer.Ordinal), "normalized Stack path");
        Equal(false, data[1].Any(name => name.Contains('\\')), "backslash in example path");
        Equal(data[1].Length, data[1].Distinct(StringComparer.Ordinal).Count(), "unique example paths");
        return (int.Parse(data[0][0]), data[1], data[2], data[3]);
    }

    sealed record Input(SourceText Source, string Owner, ImmutableArray<string> Imports);
    static readonly MethodInfo Header = Editable.ReturnType.GetMethod("Header",
        BindingFlags.Static | BindingFlags.NonPublic) ?? throw new MissingMethodException("GiveUnit.Header");

    // Use only project headers to choose the same source set for each side.
    // Nobody supplies tokens, trees, declarations or type facts to Give.
    static Input InputFile(string path)
    {
        var file = Load(path);
        var tree = SyntaxTree.ParseGiveText(file);
        if (tree.Tokens[0].Text != "namespace") return new(file, "", []);
        var header = ((string Name, ImmutableArray<string> Imports, int Next, TextSpan First))
            Header.Invoke(null, [file, new LexResult(tree.Tokens, [])])!;
        return new(file, header.Name, header.Imports);
    }

    static string DirectoryOf(Input file) => file.Source.Path[..file.Source.Path.LastIndexOf('/')];
    static IEnumerable<Input> Siblings(Input file, Input[] inputs)
    {
        string folder = DirectoryOf(file);
        if (file.Owner is "Prices" or "Handling" or "Incursa.Time" or "Give.Characters" ||
            file.Owner == "Shop" && folder == "examples/pricing" ||
            file.Owner == "Planner" && folder == "examples/periods" ||
            file.Owner == "Readings" && folder == "examples/collections/readings" ||
            file.Owner == "Incursa.Ids" && folder is "examples/fastid" or "examples/fastid/primitives" or "examples/fastid/library")
            return inputs.Where(other => other.Owner == file.Owner && DirectoryOf(other) == folder);
        return [file];
    }

    // Several examples deliberately reuse a namespace for different
    // implementations. Select a provider explicitly for those projects.
    static Input? Provider(Input caller, string name, Input[] inputs)
    {
        var path = caller.Source.Path;
        string? file = name switch
        {
            "Give.Collections" => "examples/collections/Page.gv",
            "Collections" when path.Contains("/grow/") || path.Contains("/readings/") || path.Contains("/array/")
                => "Experiments/ArrayExamples/Series.gv",
            "Collections" => "examples/collections/Dictionary.gv",
            "Incursa.Ids" => "examples/fastid/Codec.gv",
            "Incursa.FastDigits" => "examples/fastid/seventh/Alphabet.gv",
            "Incursa.Parsing" => "Experiments/TypesBcl/Parsing/Integers.gv",
            "Give.Characters" => "Experiments/TypesBcl/Characters/Characters.gv",
            "Give.Binary" when path.Contains("/bitset/") => "Experiments/TypesBcl/Binary/BitOperations.gv",
            "Give.Binary" => "Experiments/TypesBcl/Binary/Endian.gv",
            "Locations" when path.Contains("/sets/") => "examples/collections/inventory/bins/typed/Locations.gv",
            "Locations" when !path.Contains("/typed/") => "examples/collections/inventory/bins/Locations.gv",
            "Stock" when path.Contains("/supply/") => "examples/collections/inventory/bins/frozen/Stock.gv",
            _ => null
        };
        if (file != null) return inputs.Single(f => f.Source.Path == file);
        var providers = inputs.Where(f => f.Owner == name).ToArray();
        if (providers.Length == 1) return providers[0];
        return providers.FirstOrDefault(f => DirectoryOf(f) == DirectoryOf(caller));
    }

    static SourceText[]? Project(Input file, Input[] inputs, out string missing)
    {
        missing = "";
        var chosen = new Dictionary<string, Input>();
        var queue = new Queue<Input>();
        queue.Enqueue(file);
        void Include(string path) => queue.Enqueue(inputs.Single(f => f.Source.Path == path));
        // The collection templates alone have no scalar entry point. Give
        // both sides the same independent library used in the first rung.
        if (file.Source.Path is "examples/collections/Buckets.gv" or "examples/collections/Dictionary.gv" or
            "examples/collections/FrozenDictionary.gv" or "examples/collections/IndexedDictionary.gv" or
            "examples/collections/Page.gv" or "examples/collections/Sequences.gv" or
            "examples/collections/Stack.gv" or "examples/collections/sets/Set.gv" or
            "examples/collections/predicates/Predicates.gv" or
            "examples/collections/inventory/bins/typed/Locations.gv" or
            "examples/collections/inventory/bins/typed/frozen/Locations.gv")
            Include(Positions);
        if (file.Source.Path is "examples/fastid/scalars/Parse.gv" or "examples/fastid/scalars/table/Parse.gv" or
            "examples/fastid/scalars/built/Alphabet.gv" or "examples/fastid/scalars/search/Alphabet.gv" or
            "examples/fastid/seventh/Parse.gv")
        {
            // Only the codec, not the parser variant in the library directory.
            var codec = inputs.Single(f => f.Source.Path == "examples/fastid/library/Codec.gv");
            chosen.Add(codec.Source.Path, codec);
            if (file.Source.Path == "examples/fastid/scalars/Parse.gv") Include("examples/fastid/scalars/Direct.gv");
        }
        while (queue.TryDequeue(out var next))
        {
            foreach (var part in Siblings(next, inputs))
            {
                if (!chosen.TryAdd(part.Source.Path, part)) continue;
                foreach (string name in part.Imports)
                {
                    var library = Provider(part, name, inputs);
                    if (library == null) { missing = name; return null; }
                    queue.Enqueue(library);
                }
            }
        }
        return [.. chosen.Values.Select(p => p.Source)];
    }

    static void Standalone(SourceText source, SyntaxTree tree, FileSyntax candidate, Analysis result)
    {
        var declarations = Declarations(null, tree, candidate);
        Equal(declarations.Length, result.Symbols.Length, source.Path + " standalone count");
        for (int i = 0; i < declarations.Length; i++)
            CheckSignature(declarations[i], candidate.Declarations[i], At(result, new(0, i)), false);
        CompareTypes(null, [source], [declarations], [tree], result);
    }

    // A missing token can be followed by independent recovery or binding
    // errors. Compare all of them in reference order and in file coordinates.
    static void CompareProblems(string label, ImmutableArray<Diagnostic> reference, Problem[] candidate)
    {
        string Display(string code, TextSpan span) => $"{code}@{span.Start}+{span.Length}";
        var left = reference.Select(d => Display(d.Code, d.Span));
        var right = candidate.Select(d => Display(d.CodeName, d.Site.Span));
        Equal(reference.Length, candidate.Length, $"{label} count ({string.Join(", ", left)} vs {string.Join(", ", right)})");
        foreach (var (expected, actual) in reference.Zip(candidate))
            Equal((expected.Code, expected.Span), (actual.CodeName, actual.Site.Span), label);
    }

    static void CheckFileIssues(string label, ImmutableArray<Diagnostic> reference, Analysis result)
    {
        foreach (var issue in result.Diagnostics) Equal(0, issue.File, label + " diagnostic file");
        CompareProblems(label + " bound", reference, result.Diagnostics.Select(i => i.Problem).ToArray());
    }

    static void CheckSyntaxIssues(string label, SyntaxTree tree, FileSyntax syntax, Analysis result)
    {
        CompareProblems(label + " parsed", tree.Diagnostics, syntax.Problems);
        if (tree.Diagnostics.IsEmpty) return;
        Equal((0, 0, 0, 0), (result.Symbols.Length, result.Types.Length, result.Calls.Length,
            result.UnsupportedBodies.Length), label + " recovered syntax published bound facts");
    }

    static void StandaloneControl(string label, string text, params string[] codes) =>
        CompareStandalone(label, text, false, codes);

    static void BodyControl(string label, string text, params string[] codes) =>
        CompareStandalone(label, text, true, codes);

    static void CompareStandalone(string label, string text, bool requireBody, string[] codes)
    {
        Check(label, () =>
        {
            var file = new SourceText(text, label + ".gv");
            var tree = SyntaxTree.ParseGiveText(file);
            var syntax = Parse(file);
            var reference = tree.Diagnostics.IsEmpty ? DataCompiler.BindGive(tree).Diagnostics : tree.Diagnostics;
            Equal(string.Join(",", codes), string.Join(",", reference.Select(d => d.Code)), label + " expected errors");
            var result = binder.RunPrepared([new(syntax, false)]);
            if (requireBody) Equal(0, result.UnsupportedBodies.Length, label + " body coverage");
            CheckSyntaxIssues(label, tree, syntax, result);
            CheckFileIssues(label, reference, result);
            if (reference.IsEmpty) Standalone(file, tree, syntax, result);
            else refusals++;
            Console.WriteLine($"PASS {label} | {codes.Length} diagnostics, {result.UnsupportedBodies.Length} unsupported bodies");
        });
    }

    static void RecoveryControls()
    {
        StandaloneControl("standalone union parameter", "union Flag { Set(); Clear(); } int main(Flag x){return 0;}", "GV2137");
        StandaloneControl("standalone union result", "union Flag { Set(); Clear(); } Flag main(int x){return Flag.Set();}", "GV2137");
        StandaloneControl("union behind a field", "union Flag { Set(); Clear(); } record Wrap { Flag f; } int main(Wrap w){return 1;}", "GV2137");
        StandaloneControl("union stays local", "union Flag { Set(); Clear(); } int main(int x){return x;}");
        StandaloneControl("empty argument", "int main(){return Apply(,2);}", "MS2005");
        StandaloneControl("missing argument across lines", "int main(){return Apply(1,\r\n ,2);}", "MS2005");
        StandaloneControl("missing operand across lines", "int main(){return (1 *\n);}", "MS2004");
        StandaloneControl("empty hole after scalar", "string main(){return $\"🎸 {  }\";}", "GV2026");
        StandaloneControl("empty index", "int main(int n){return n[];}", "GV2030");
        StandaloneControl("missing int starting index", "int main(){for(int k = ; k < 5; k++){} return 0;}", "GV2033");
        StandaloneControl("unknown type before index", "int main(){return Other<bool>[]();}", "MS2001", "MS2004", "GV2030", "MS2011");
        StandaloneControl("forward array constructor", "int main(){var items = Box<int>[](); return Count(items);} record Box<T>{T x;}");
        StandaloneControl("declared array without call", "record Box<T>{T value;} int main(){return Box<int>[];}", "MS2001", "MS2004", "GV2030");
        StandaloneControl("declared array with argument", "record Box<T>{T value;} int main(){return Box<int>[](1);}", "MS2005");
        StandaloneControl("unknown generic call", "int main(){return Foo<int>(3);}", "MS2001");
        StandaloneControl("outer and inner names", "int main(){return Missing(nope, Other(1));}", "MS5106", "MS5105", "MS5106");
        StandaloneControl("two unresolved calls", "int main(){return Missing(1)+Other(2);}", "MS5106", "MS5106");
        StandaloneControl("two bad holes", "string main(){return $\"{Missing(1)} {Other(2)}\";}", "MS5106", "MS5106");
        StandaloneControl("separate argument lists", "int main(){return f(1,,2)+g(,);}", "MS2005", "MS2005", "MS2005");
        StandaloneControl("two missing operands", "int main(){return (1 * ) + (2 * );}", "MS2004", "MS2004");
        StandaloneControl("multiline comment trivia", "int main(){return 1 * /*🎸*/\r\n ;}", "MS2004");
        StandaloneControl("array with argument", "int main(){return string[](1);}", "MS2005");
        StandaloneControl("chained comparisons", "bool main(int n){return 0 < n < 10;}", "MS2001");
        StandaloneControl("independent comparisons", "bool main(int n){return 0 < n && n < 10;}");
        StandaloneControl("legal multiline comma", "int main(){return Id(1,\n);} int Id(int x){return x;}");
    }

    static void BodyControls()
    {
        BranchAndContractChecks();
        ScalarBodyChecks();
        BodyControl("Unicode scalar round trip", "string main(string s){return CodePoint(CodePointAt(s,0));}");
        BodyControl("byte length of text", "int main(string s){return ByteCount(Utf8(s));}");
        BodyControl("concatenated bytes", "int main(){return ByteCount(ConcatBytes(Byte(1),Byte(2)));}");
        BodyControl("bad scalar index", "int main(string s){return CodePointAt(s,false);}", "MS5108");
        BodyControl("bad scalar source", "int main(int n){return CodePointAt(n,0);}", "MS5108");
        BodyControl("bad byte value", "int main(){return ByteCount(Byte(false));}", "MS5108");
        BodyControl("bad byte sequence", "int main(){return ByteCount(ConcatBytes(Byte(1),false));}", "MS5108");
        BodyControl("bad byte offset", "int main(){return ByteCount(ReplaceByte(Byte(2),false,1));}", "MS5108");
        Case("array updates", "", "namespace App; public int main(int x){var a=Append(int[](),x); var b=ReplaceAt(a,0,x+1); return b[0]+Count(a);}");
        Case("foreach array", "", "namespace App; public int main(int n){var a=Append(int[](),n); var total=0; foreach(var x in a){total=total+x;} return total;}");
        Case("foreach text", "", "namespace App; public int main(string s){var total=0; foreach(var c in s){total=total+(int)c;} return total;}");
        Case("text measures", "", "namespace App; public int main(string s){return Length(s)+CodePointCount(s);}");
        BodyControl("bad collection source", "int main(){var total=0;foreach(var item in 1){total=total+item;}return total;}", "GV2034");
        BodyControl("bad array element", "int main(){var a=int[]();return Count(Append(a,false));}", "MS5108");
        BodyControl("bad replacement index", "int main(){var a=int[]();return Count(ReplaceAt(a,true,1));}", "GV2032");
        BodyControl("wrong text argument", "int main(int n){return Length(n);}", "MS5108");
        BodyControl("empty text argument", "int main(){return Length();}", "MS5107");
        BodyControl("nested union arms", "union U{A(int v);B();} int main(int n){return U.A(n) switch {A(x)=>U.A(x) switch {B()=>1,A(y)=>x+y},B()=>0};}");
        const string prefix = "union U { A(int v); B(); } int main(int n){return U.A(n) switch { ";
        BodyControl("bind variant slots", prefix + "A(x)=>x+1, B()=>0 };}");
        BodyControl("missing variant", prefix + "A(x)=>x };}", "GV2136");
        BodyControl("duplicate arm", prefix + "A(x)=>x, A(y)=>y, B()=>0 };}", "GV2135");
        BodyControl("wrong number of slots", prefix + "A()=>0, B()=>1 };}", "GV2135");
        BodyControl("unknown variant", prefix + "C()=>0, B()=>1 };}", "GV2135");
        BodyControl("pattern variable scope", prefix + "A(x)=>x, B()=>x };}", "MS5105");
        BodyControl("inconsistent variant results", prefix + "A(x)=>x, B()=>false };}", "MS5108");
        Case("both returning branches", "", "namespace App; public int main(int n){if(n<0){return -n;}else{return n;}}");
        Case("local names in sibling blocks", "", "namespace App; public int main(int n){if(n<0){var x=-n; return x;}else{var x=n; return x;}}");
        Case("loop and branch scope", "", "namespace App; public int main(int n){var total=0; for(var i=0;i<n;i++){if(i==1){continue;} total=total+i;} return total;}");
        Case("two loop scopes", "", "namespace App; public int main(int n){var total=0; for(var i=0;i<n;i++){for(int j=i;j<n;j++){total=total+j;}} return total;}");
        BodyControl("loop lower bound", "int main(int n){for(var i=false;i<n;i++){} return 1;}", "GV2034");
        BodyControl("loop upper bound", "int main(){for(int i=0;i<false;i++){} return 1;}", "GV2034");
        BodyControl("loop index is read only", "int main(){for(int i=0;i<2;i++){i=42;} return 1;}", "GV2035");
        BodyControl("index out of scope", "int main(){for(var i=0;i<3;i++){} return i;}", "MS5105");
        BodyControl("local out of scope", "int main(){for(var i=0;i<3;i++){var x=i;} return x;}", "MS5105");
        BodyControl("parameter assignment", "int main(int n){n=0;return n;}", "GV2043");
        BodyControl("assignment type", "int main(){int a=1; a=false; return a;}", "MS5109");
        BodyControl("break without loop", "int main(){break; return 0;}", "GV2042");
        BodyControl("continue without loop", "int main(){continue; return 0;}", "GV2042");
        Case("narrow then widen", "", "namespace App; public int main(int n){return 1+(int)(byte)n;}", checkedRun: true);
        Case("conditional inside argument", "", "namespace App; public int main(int n){return Id(if(n>0){n}else{-n});} int Id(int x){return x;}", expectedCalls: 1);
        Case("nested choices", "", "namespace App; public int main(int n){return if(n<0){-n}else{if(n==0){1}else{n}};}");
        Case("string range and index", "", "namespace App; public char main(string a){return a[..^1][0];}");
        BodyControl("index on flag", "int main(bool a){return a[0];}", "GV2031");
        BodyControl("flag distance", "char main(string a){return a[^false];}", "GV2032");
        BodyControl("word index is a bit", "int main(int a){return a[1];}", "MS5109");
        BodyControl("invalid cast", "int main(bool a){return (int)a;}", "GV2071");
        BodyControl("condition type", "int main(string a){return if(a){1}else{2};}", "MS5108");
        BodyControl("mismatched arms", "int main(bool a){return if(a){1}else{false};}", "MS5108");
        BodyControl("unresolved receiver chain", "int main(int n){return a[1].Get(n)[^1].count;}", "MS5105", "GV2011", "MS5100");
        BodyControl("unexpected scalar after declaration", "int main(){ return 0; } /*🎸*/ @", "MS1001");
    }

    static void OperatorControls()
    {
        const string number = "namespace App; public int main(int x){return ";
        const string flag = "namespace App; public bool main(int x){return ";
        Case("precedence and short circuit", "", flag + "x > 1 && x != 2 || x == 0;}", checkedRun: true);
        Case("nested operator argument", "", number + "F(3 * (x - 2), -F(1,x));} int F(int a,int b){return a+b;}", expectedCalls: 2);
        Case("negated member call", "", number + "-Cell(x).Read();} record Cell{int value; operation int Read(){return self.value;}}", expectedCalls: 1);
        Case("boolean equality and negation", "", flag + "!(x < 0) == true;}");
        Case("arithmetic inside interpolation", "", "namespace App; public string main(int n){return $\"{n * (n + 1)} {n > 0}\";}");
        Case("left text concatenation", "", "namespace App; public string main(int n){return \"count: \" + n;}");
        Case("right text requires formatting", "MS5108", "namespace App; public string main(int n){return n + \" units\";}");
        Case("missing operand type", "MS5108", number + "x * true;}");
        Case("left operand type", "MS5108", number + "true - x;}");
        Case("boolean operand type", "MS5108", flag + "x > 1 && x;}");
        Case("unary operand type", "MS5108", flag + "!x;}");
        Case("grouped boolean as number", "MS5108", number + "(x == 3) + 2;}");
        Case("signed int minimum", "", number + "-2147483648;}");
        Case("signed long minimum", "", "namespace App; public long main(){return -9223372036854775808L;}");
        Case("negative unsigned literal", "MS5116", number + "-1u;}");
        Case("negative outside result width", "MS5109", number + "-2147483649;}");
        StandaloneControl("two bad number operands", "int main(){return true + false;}", "MS5108", "MS5108");
        StandaloneControl("two bad boolean operands", "bool main(){return 4 && 2;}", "MS5108", "MS5108");
        Check("operator order", () =>
        {
            var source = new SourceText("int main(int n){return n - 2 - 3 * (n + 1) << 2 | 4 ^ 3 & ~n;}", "Order.gv");
            var tree = SyntaxTree.ParseGiveText(source);
            var syntax = Parse(source);
            var result = binder.RunPrepared([new(syntax, false)]);
            CheckSyntaxIssues("operator order", tree, syntax, result);
            CheckFileIssues("operator order", DataCompiler.BindGive(tree).Diagnostics, result);
            EnsureClean([source], result);
            Equal(0, result.UnsupportedBodies.Length, "operator coverage");
            var operators = syntax.Bodies.Single().Steps.Where(s => s.Kind.Case is "Arithmetic" or "Add" or "UnaryNumber").ToArray();
            Equal("- + * - << ~ & ^ |", string.Join(' ', operators.Select(s => s.Word.Text)), "postorder");
            var expected = tree.Root.Functions.Single().DescendantNodes()
                .Select(n => n switch
                {
                    BinaryExpressionSyntax b => b.Operator,
                    UnaryExpressionSyntax u => u.Operator,
                    _ => null
                }).OfType<SyntaxToken>().OrderBy(t => t.Span.Start).ToArray();
            Equal(expected.Length, operators.Length, "operator count");
            foreach (var (token, step) in expected.Zip(operators.OrderBy(s => s.Site.Start)))
                Equal((token.Text, token.Span), (step.Word.Text, step.Site.Span), "operator occurrence");
            Console.WriteLine("PASS left associativity, grouping and operator occurrences");
        });
    }

    static void SourceControls()
    {
        var modules = Frontend.Take(4).Concat(Binding.Select(name => Folder + name + ".gv"))
            .Append(Folder + "Source.gv").Select(Load);
        var entry = GivePackage.BindComponent<string, Analysis>("Frontend.Binding.BindSource", [.. modules]);
        var widest = StateFields(entry).MaxBy(loop => loop.Width);
        Equal(true, widest.Width > 0,
            "combined loop state");
        Console.WriteLine($"Combined entry widest loop | {widest}");
        var cases = Corpus();
        Console.WriteLine("Single buffer: Give BindSource vs Give ParseWithContext and Bind, with C# reference checks.");
        ParserInputs(cases.Valid, cases.Invalid, entry);
        Console.WriteLine($"PASS single buffer | {cases.Valid.Length + cases.Invalid.Length} typed snapshots");
    }

    static void ParserInputs(string[] valid, string[] invalid, GiveComponent<string, Analysis>? entry = null)
    {
        int clean = 0, diagnostic = 0, partial = 0, unsupported = 0, compared = 0, failed = 0;
        foreach (var (text, index) in valid.Concat(invalid).Select((s, i) => (s, i)))
        {
            string label = $"ParserCases[{index}]";
            try
            {
                var file = new SourceText(text, label + ".gv");
                var tree = SyntaxTree.ParseGiveText(file);
                bool malformed = index >= valid.Length;
                Equal(malformed, !tree.Diagnostics.IsEmpty, label + " C# syntax");
                var syntax = Parse(file);
                var result = binder.RunPrepared([new(syntax, false)]);
                if (entry != null)
                {
                    var combined = entry.RunPrepared(text);
                    Equal(System.Text.Json.JsonSerializer.Serialize(result),
                        System.Text.Json.JsonSerializer.Serialize(combined), label + " single buffer");
                }
                var scoped = syntax.Owner.Length != 0 && !malformed ? new GiveCompilation([tree], []) : null;
                var reference = malformed ? tree.Diagnostics : scoped == null ?
                    DataCompiler.BindGive(tree).Diagnostics : scoped.Diagnostics.Select(i => i.Diagnostic).ToImmutableArray();
                if (syntax.ParseStatus == "Unsupported" ||
                    !reference.IsEmpty && result.Diagnostics.Length == 0 && result.UnsupportedBodies.Length != 0)
                {
                    Console.WriteLine($"UNSUPPORTED {label} | C# {reference.FirstOrDefault()?.Code ?? "clean"}, Give syntax or body outside subset");
                    unsupported++;
                    continue;
                }
                CheckSyntaxIssues(label, tree, syntax, result);
                CheckFileIssues(label, reference, result);
                if (!reference.IsEmpty)
                {
                    Equal(0, result.UnsupportedBodies.Length, label + " partial refusal");
                    diagnostic++;
                    compared += reference.Length;
                    Console.WriteLine($"MATCH {label} | {(malformed ? "syntax" : "binding")} {string.Join(", ", reference.Select(d => d.Code))}");
                    continue;
                }
                EnsureClean([file], result);
                if (scoped == null) Standalone(file, tree, syntax, result);
                else CompareDeclarations(scoped.Package!, [file], [new(syntax, false)], result, scoped);
                clean++;
                if (result.UnsupportedBodies.Length != 0) partial++;
            }
            catch (Exception error)
            {
                failed++;
                Console.Error.WriteLine($"FAIL {label} | {error.Message}");
            }
        }
        Console.WriteLine($"Parser cases: {clean} matching declaration sets ({partial} with unsupported bodies), " +
            $"{diagnostic} matching refusals ({compared} ordered diagnostics), {unsupported} unsupported inputs, {failed} mismatches");
        Equal(valid.Length + invalid.Length, clean + diagnostic + unsupported + failed, "parser case accounting");
        Equal(0, failed, "parser mismatches");
        Equal(0, unsupported, "unsupported parser inputs");
        Equal(0, partial, "parser inputs with unsupported bodies");
        Equal(true, clean >= 23 && diagnostic >= 29 && compared >= 38, "parser coverage floor");
    }

    static void Examples()
    {
        var corpus = Corpus();
        Console.WriteLine($"Fixture: {corpus.Lexical} lexical-only inputs excluded from binding, " +
            $"{corpus.Examples.Length} checkout examples, {corpus.Valid.Length} valid and {corpus.Invalid.Length} malformed parser inputs");
        Check("parser inputs", () => ParserInputs(corpus.Valid, corpus.Invalid));
        string[] additional = [Positions, "Experiments/ArrayExamples/Series.gv", "Experiments/TypesBcl/Parsing/Integers.gv",
            "Experiments/TypesBcl/Characters/Characters.gv", "Experiments/TypesBcl/Characters/Search.gv",
            "Experiments/TypesBcl/Binary/BitOperations.gv",
            "Experiments/TypesBcl/Binary/Endian.gv"];
        var inputs = corpus.Examples.Concat(additional).Select(InputFile).ToArray();
        int matched = 0, unsupported = 0, unbound = 0, declined = 0, partial = 0, rejected = 0, failed = 0;
        foreach (var file in inputs.Take(corpus.Examples.Length))
        {
            string path = file.Source.Path;
            try
            {
                var candidate = Parse(file.Source);
                if (candidate.ParseStatus == "Unsupported")
                {
                    Console.WriteLine($"SYNTAX {path} {candidate.Problems.FirstOrDefault()?.Site.Start}");
                    unsupported++;
                    continue;
                }
                if (file.Owner == "")
                {
                    Equal("Clean", candidate.ParseStatus, $"{path} declaration parse at {candidate.Problems.FirstOrDefault()?.Site.Start}");
                    var tree = SyntaxTree.ParseGiveText(file.Source);
                    var standalone = DataCompiler.BindGive(tree);
                    if (!standalone.Diagnostics.IsEmpty)
                    {
                        Console.WriteLine($"REFERENCE {path} standalone {standalone.Diagnostics[0].Code}");
                        declined++;
                        continue;
                    }
                    var result = binder.RunPrepared([new(candidate, false)]);
                    EnsureClean([file.Source], result);
                    Standalone(file.Source, tree, candidate, result);
                    if (result.UnsupportedBodies.Length != 0) partial++;
                }
                else
                {
                    var project = Project(file, inputs, out string missing);
                    if (project == null)
                    {
                        Console.WriteLine($"CONTEXT {path} needs {missing}");
                        unbound++;
                        continue;
                    }
                    var docs = ParseProject(project);
                    foreach (var doc in docs)
                        if (doc.Syntax.ParseStatus != "Unsupported")
                            Equal("Clean", doc.Syntax.ParseStatus, $"{path} project parse at {doc.Syntax.Problems.FirstOrDefault()?.Site.Start}");
                    if (path is "examples/periods/Intersection.gv" or "examples/periods/Length.gv" or "examples/periods/Window.gv")
                    {
                        var reference = new GiveCompilation([.. project.Select(SyntaxTree.ParseGiveText)]);
                        var refused = binder.RunPrepared(docs);
                        CheckDiagnostics(project, reference, refused, "GV4011");
                        rejected++;
                        continue;
                    }
                    GivePackage package;
                    try { package = GivePackage.BindEditableLibraries([.. project]); }
                    catch (InvalidDataException error)
                    {
                        Console.WriteLine($"REFERENCE {path} {error.Message.Split('\n')[0]}");
                        declined++;
                        continue;
                    }
                    if (docs.Any(d => d.Syntax.ParseStatus == "Unsupported"))
                    {
                        Console.WriteLine($"SYNTAX {path} unsupported dependency");
                        unsupported++;
                        continue;
                    }
                    var result = binder.RunPrepared(docs);
                    EnsureClean(project, result);
                    CompareDeclarations(package,project,docs,result);
                    if (result.UnsupportedBodies.Length != 0) partial++;
                }
                matched++;
            }
            catch (Exception error)
            {
                failed++;
                failures++;
                Console.Error.WriteLine($"FAIL {path} | {error.Message}");
            }
        }
        Console.WriteLine($"Examples: {matched} matched declaration sets ({partial} with unsupported bodies), " +
            $"{rejected} matching refusals, {unsupported} unsupported syntax, {unbound} missing contexts, " +
            $"{declined} reference refusals, {failed} mismatches");
        Equal(corpus.Examples.Length, matched + unsupported + unbound + declined + rejected + failed, "example accounting");
        Equal(true, matched >= 180 && rejected == 3, "example coverage floor");
    }

    static void EnsureClean(SourceText[] project, Analysis actual)
    {
        if (actual.Diagnostics is not [var issue, ..]) return;
        string detail = "";
        if (issue.File >= 0)
        {
            var source = project[issue.File];
            var site = issue.Problem.Site;
            detail = $"{source.Path} {site.Start} '{source.Text.Substring(site.Start, site.Width)}'";
        }
        throw new InvalidDataException("Give " + issue.Problem.CodeName + " " + detail);
    }

    public static int Main(string[] args)
    {
#if BROWSER_TARGET
        if (args is ["--filter", "browser", var frontend, var output])
        {
            Bootstrap();
            return BrowserImages(frontend, output);
        }
#endif
        var filter = args switch
        {
            [] => "all",
            ["--filter", "controls" or "batches" or "products" or "generics" or "components" or "self" or "source" or "report" or "parser" or "recovery" or "operators" or "bodies" or "corpus" or "all"] => args[1],
            _ => throw new ArgumentException("Use --filter controls, batches, products, generics, components, self, source, report, parser, recovery, operators, bodies, corpus or all.")
        };
        Bootstrap();
        if (filter is "controls" or "all")
        {
            Check("signature state", SignatureState);
            Controls();
            HeaderControls();
            Check("predicate signature", PredicateSignature);
            Check("candidate edits", CandidateEdits);
        }
        if (filter is "batches" or "controls" or "all") ProjectControls();
        if (filter is "products" or "controls" or "all") ProductControls();
        if (filter is "generics" or "controls" or "all") GenericControls();
        if (filter is "recovery" or "controls" or "all") RecoveryControls();
        if (filter is "operators" or "controls" or "all") OperatorControls();
        if (filter is "bodies" or "controls" or "all") BodyControls();
        if (filter is "source" or "all") Check("single buffer", SourceControls);
        if (filter is "report" or "all") Check("binding report", ReportControls);
        if (filter == "parser")
        {
            var inputs = Corpus();
            Check("parser inputs", () => ParserInputs(inputs.Valid, inputs.Invalid));
        }
        if (filter is "corpus" or "all") Check("corpus", Examples);
        if (filter is "components" or "all") Check("components", () => Components());
        if (filter == "self") Check("complete project", () => Components(completeProjectOnly: true));
        Console.WriteLine($"Checks: {checks} passed, {failures} failures. Controls: {refusals} expected refusals, {calls} checked calls.");
        Console.WriteLine("Criterion 3: no candidate evaluation, validator, plan or executable comparisons.");
        return failures == 0 ? 0 : 1;
    }
}

// CLR shapes for the Give component boundary. Tags stay discriminated
// union cases, including when the host passes a modified tree back to Give.
[GiveRecord("Frontend.Binding.Site")]
public sealed record Site(int Start, int Width)
{
    internal TextSpan Span => new(Start, Width);
}
[GiveRecord("Frontend.Binding.Spelling")]
public sealed record Spelling(string Text, Site Site);
[GiveRecord("Frontend.Binding.TypeUse")]
public sealed record TypeUse(Spelling Head, Spelling[] Arguments, bool Array, int Width)
{
    internal string Render(bool callback)
    {
        string args = string.Join(',', Arguments.Select(a => a.Text));
        if (callback) return $"{Head.Text}({args})";
        return Head.Text + (Arguments.Length == 0 ? "" : $"<{args}>") + (Array ? "[]" : "");
    }
}
[GiveRecord("Frontend.Binding.Slot")]
public sealed record Slot(Spelling Name, TypeUse Type, PublishedCase Kind);
[GiveRecord("Frontend.Binding.Step")]
public sealed record Step(PublishedCase Kind, Spelling Word, int Count, Spelling TypeArgument, Site Site, Spelling[] Names);
[GiveRecord("Frontend.Binding.Body")]
public sealed record Body(bool Supported, Step[] Steps);
[GiveRecord("Frontend.Binding.RecordKey")]
public sealed record RecordKey(Spelling Word, bool Ordinal);
[GiveRecord("Frontend.Binding.Declaration")]
public sealed record Declaration(PublishedCase Form, string Parent, Spelling Name, PublishedCase Access,
    Spelling[] Generics, TypeUse Result, Slot[] Parameters, bool IsSerial, RecordKey[] Keys);
[GiveRecord("Frontend.Binding.BindingIssue")]
public sealed record Problem(PublishedCase Code, Site Site)
{
    internal string CodeName => Code.Case is "Source" or "Semantic" ? ((PublishedCase)Code.Fields["detail"]).Case : Code.Case;
}
[GiveRecord("Frontend.Binding.FileSyntax")]
public sealed record FileSyntax(string Owner, Spelling[] Imports, Declaration[] Declarations,
    Body[] Bodies, Site End, Problem[] Problems)
{
    internal string ParseStatus => Problems.Length == 0 ? "Clean" : Problems[0].CodeName;
}
[GiveRecord("Frontend.Binding.TemplateName")]
public sealed record TemplateName(string Name, bool RecordType, bool Exposed);
[GiveRecord("Frontend.Binding.ModuleHeaders")]
public sealed record ModuleHeaders(string Owner, Spelling[] Imports, TemplateName[] Templates);
[GiveRecord("Frontend.Binding.ParseRequest")]
public sealed record ParseRequest(string Source, ModuleHeaders[] Peers);
[GiveRecord("Frontend.Binding.ParsedFile")]
public sealed record ParsedFile(FileSyntax Syntax, ModuleHeaders Header);
[GiveRecord("Frontend.Binding.Document")]
public sealed record Document(FileSyntax Syntax, bool Pinned);
[GiveRecord("Frontend.Binding.SymbolId")]
public sealed record SymbolId(int File, int Index);
[GiveRecord("Frontend.Binding.Symbol")]
public sealed record Symbol(SymbolId Id, string Owner, string Parent, string Name,
    PublishedCase Form, PublishedCase Access, bool Pinned);
[GiveRecord("Frontend.Binding.TypeBinding")]
public sealed record TypeBinding(SymbolId Source, Site Site, PublishedCase Kind, SymbolId Target);
[GiveRecord("Frontend.Binding.TypeArgument")]
public sealed record BoundArgument(string Owner, string Name);
[GiveRecord("Frontend.Binding.ValueType")]
public sealed record BoundType(string Owner, string Name, bool Array, BoundArgument[] Arguments);
[GiveRecord("Frontend.Binding.CallBinding")]
public sealed record CallBinding(SymbolId Source, Site Site, SymbolId Target,
    BoundType Result, BoundArgument[] Substitutions, bool Inferred);
[GiveRecord("Frontend.Binding.FileIssue")]
public sealed record Issue(int File, Problem Problem);
[GiveRecord("Frontend.Binding.Analysis")]
public sealed record Analysis(Symbol[] Symbols, TypeBinding[] Types, CallBinding[] Calls,
    Issue[] Diagnostics, SymbolId[] UnsupportedBodies);
