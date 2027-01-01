// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class IndexChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Indexing: " + message);
    }

    private static void Invalid(Action action, string scenario)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + scenario);
    }

    private static EntryPackage Package(string source)
    {
        var package = new GivePackage([new(source, "Windows.gv")]).Model;
        byte[] data = package.Write();
        var restored = EntryPackage.Read(data);
        Check(restored.Write().SequenceEqual(data), "unstable package");
        return restored;
    }

    private static SyntaxTree Parse(string text) =>
        SyntaxTree.ParseGiveText(new SourceText(text, "Windows.gv"));

    public static void Run()
    {
        Contracts();
        CharacterChecks.Run();
        Substitution();
        Modules();
        CheckRanges();
        Reads();
        Rejections();
        Versions();
        Editing();
    }

    private static void Contracts()
    {
        var bytes = GiveCollection.Describe(TextKind.Bytes)!;
        var view = GiveCollection.Describe(TextKind.View)!;
        var lines = GiveCollection.Describe(TextKind.Lines)!;
        Check(bytes.Storage == CollectionStorage.Owned && bytes.Supports(CollectionAccess.UpdateCopy) &&
            !bytes.Supports(CollectionAccess.Lookup), "byte ownership");
        Check(view.Storage == CollectionStorage.Borrowed &&
            view.Supports(CollectionAccess.Retain | CollectionAccess.Index | CollectionAccess.Slice | CollectionAccess.Replay) &&
            !view.Supports(CollectionAccess.UpdateCopy), "borrowed view capability");
        Check(lines.Supports(CollectionAccess.Count) && !lines.Supports(CollectionAccess.Index), "count without index");
        foreach (var kind in new[] { TextKind.Ints, TextKind.Longs, TextKind.Slices })
        {
            var sequence = GiveCollection.Describe(kind)!;
            Check(sequence.Storage == CollectionStorage.Cursor && sequence.Access == CollectionAccess.Iterate,
                "implicit second traversal");
        }
        var text = GiveCollection.Describe(TextKind.Text)!;
        Check(text.Element == TextKind.Char && text.Supports(CollectionAccess.Count | CollectionAccess.Index) &&
            text.Supports(CollectionAccess.Slice) && !text.Supports(CollectionAccess.UpdateCopy), "text positions");
        const string updates = """
            namespace Windows;
            public bytes Change(bytes b) {
                var piece = Retain(b[1..^1]);
                return ReplaceByte(ReplaceByte(piece, 0, 7), 1, 9);
            }
            """;
        var entry = Package(updates).Link(["Windows.Change"], [])["Windows.Change"];
        var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host"));
        var scalar = DataCompiler.AnalyzeGive(Parse(updates.Replace("Change(", "main("))).Scalar!;
        byte[] original = [0, 1, 2, 3];
        foreach (var updated in new[] { runner.Run([original]), runner.RunChecked([original]),
            ScalarRunner.Run(scalar, original), ScalarRunner.RunChecked(scalar, original) })
            Check(updated is byte[] and [7, 9] && original is [0, 1, 2, 3], "owned update or caller mutation");
        var bad = DataCompiler.BindGive(Parse("bytes main(bytes b) { return b[1..]; }")).Diagnostics;
        Check(bad.Any(d => d.Code == "MS5109" && d.Message.Contains("Retain(view)")), "missing ownership hint");
    }

    private static void Substitution()
    {
        const string declarations = """
            record Frame {
                bytes data;
                int start;
                operation bytes Data() { return self.data; }
                operation int Start() { return self.start; }
            }
            bytes Identity(bytes xs) { return xs; }
            int Next(int i) { return i + 1; }
            """;
        int passed = 0;
        foreach (string receiver in new[] { "xs", "Identity(xs)", "frame.data", "(frame).Data()",
            "xs[..]", "if(n == 1){xs}else{Byte(500)}" })
        foreach (string endpoint in new[] { "1", "n", "n+0", "Next(0)", "(frame).start", "frame.Start()",
            "if(n == 1){n}else{1/0}", "n ^ 0", "Narrow(Widen(n))" })
        foreach (string selection in new[] { "[i]", "[^i]", "[i..^i][^1]", "[^((i) + 1)..][0]" })
        {
            string access = receiver + selection.Replace("i", endpoint);
            var tree = Parse("namespace Windows; public int main(int n){var xs=Unhex(\"10203040\"); " +
                "var frame=Frame(xs,n); return " + access + ";}" + declarations);
            var result = DataCompiler.AnalyzeGive(tree);
            var plan = result.Scalar ?? throw new Exception(access + "\n" + string.Join("\n", result.Diagnostics));
            var runner = new EntryRunner(Package(tree.SourceText.Text).Link(["Windows.main"], [])["Windows.main"],
                (_, _) => throw new Exception("Unexpected host"));
            int wanted = selection switch { "[i]" => 32, "[^i]" => 64, _ => 48 };
            Check(new[] { ScalarRunner.Run(plan, 1), ScalarRunner.RunChecked(plan, 1),
                runner.Run([1]), runner.RunChecked([1]) }.All(x => x.Equals(wanted)), access);
            passed++;
        }
        Console.WriteLine($"PASS {passed} receiver, endpoint and selection substitutions on four paths");
    }

    private static void Modules()
    {
        foreach (bool scoped in new[] { false, true })
        {
            var code = (scoped ? "namespace Frames; public " : "") +
                "int Head(bytes data){return data[Skip()..][0];} int Skip(){return 1;}";
            var bytes = GiveModule.Create("Frames", Parse(code)).Write();
            var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            Check(module.Write().SequenceEqual(bytes), "changed source bytes");
            var use = Parse((scoped ? "namespace Windows; import Frames; public " : "") +
                "int main(bytes data){return Head(data);}" + (scoped ? "int Skip(){return 0;}" : ""));
            var result = module.Link(use).Plan();
            var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            byte[] data = [3, 12];
            Check(ScalarRunner.Run(plan, data).Equals(12), "pinned endpoint shadowing");
            if (!scoped) continue;
            var entries = new GivePackage([use.SourceText], modules: [module]).Model;
            var runner = new EntryRunner(entries.Link(["Windows.main"], [])["Windows.main"], (_, _) => throw new Exception());
            Check(runner.Run([data]).Equals(12) && runner.RunChecked([data]).Equals(12), "scoped range module");
        }
        Console.WriteLine("PASS ranges in flat and scoped pinned modules, private endpoint and retained caller");
    }

    private static void CheckRanges()
    {
        int ranges = 0, elements = 0;
        foreach (bool fromStart in new[] { false, true })
        foreach (bool fromEnd in new[] { false, true })
        {
            string a = fromStart ? "^a" : "a", b = fromEnd ? "^b" : "b";
            const string prefix = "namespace Windows; ";
            var entries = Package(prefix +
                $"public bytes Cut(bytes data, int a, int b) {{ return Retain(data[{a}..{b}]); }}" +
                $"public int Read(bytes data, int a) {{ return data[{a}]; }}");
            var linked = entries.Link(["Windows.Cut", "Windows.Read"], []);
            var cut = new EntryRunner(linked["Windows.Cut"], (_, _) => throw new Exception());
            var read = new EntryRunner(linked["Windows.Read"], (_, _) => throw new Exception());
            for (int n = 0; n <= 8; n++)
            {
                byte[] source = [.. Enumerable.Range(0, n).Select(i => (byte)(100 + i))];
                int[] positions = [int.MinValue, -1, .. Enumerable.Range(0, n + 2), int.MaxValue];
                foreach (int i in positions)
                {
                    long first = fromStart ? n - (long)i : i;
                    if (!fromEnd)
                    {
                        Expect(read, [source, i], first >= 0 && first < n ? (int)source[first] : null);
                        elements++;
                    }
                    foreach (int j in positions)
                    {
                        long last = fromEnd ? n - (long)j : j;
                        Expect(cut, [source, i, j], first >= 0 && first <= last && last <= n
                            ? source[(int)first..(int)last] : null);
                        ranges++;
                    }
                }
                Check(source.Select((v, i) => v == 100 + i).All(x => x), "retained alias");
            }
        }
        Check(ranges == 3156 && elements == 162, "missing positions");
        Console.WriteLine($"PASS retained windows · {ranges} ranges and {elements} elements per mode including signed limits");

        static void Expect(EntryRunner runner, object[] args, object? expected)
        {
            foreach (bool guided in new[] { false, true })
            {
                object value;
                try { value = guided ? runner.Run(args) : runner.RunChecked(args); }
                catch (Exception e) when (expected == null && ScalarRunner.Classify(e) == ScalarFailure.Bounds)
                { continue; }
                if (expected is byte[] bytes && value is byte[] owned)
                {
                    Check(bytes.SequenceEqual(owned), "wrong range");
                    Array.Fill(owned, (byte)0);
                }
                else Check(value.Equals(expected), $"expected {expected ?? "Bounds"}, got {value}");
            }
        }
    }

    private static void Reads()
    {
        const string source = """
            namespace Windows;
            read bytes Data(int id);
            read int Position(int id);
            ordered log int Mark(int id);
            public int Pick(int mode) {
                var first = Mark(1);
                var unused = Data(99)[^Position(99)];
                var shared = Position(8);
                var last = Mark(2);
                if (mode == 0) { return 12; }
                else if (mode == 1) { return Data(7)[shared..^shared][^1]; }
                else { return Data(7)[Position(1)..^Position(2)][0]; }
            }
            """;
        var selected = Package(source).Link(["Windows.Pick"], [
            new HostBinding(new("host.Windows.Data", ["int"], "bytes", Effect.Read)),
            new HostBinding(new("host.Windows.Position", ["int"], "int", Effect.Read)),
            new HostBinding(new("host.Windows.Mark", ["int"], "int", Effect.Ordered, "log"), "log")
        ])["Windows.Pick"];
        foreach (bool guided in new[] { false, true })
        foreach (var (mode, result, expected) in new (int, object, int[])[] {
            (0, 12, []), (1, 33, [7, 8]), (2, 22, [7, 1, 2]), (3, "bad 1", [7, 1, 2]),
            (4, "bad 7", [7, 1, 2])
        })
        {
            List<int> calls = [], marks = [];
            var runner = new EntryRunner(selected, (binding, args) =>
            {
                int id = (int)args[0];
                if (binding.Contract.Effect == Effect.Ordered) { marks.Add(id); return id; }
                calls.Add(id);
                if (id == 99 || mode == 4 || mode == 3 && id != 7) throw new IOException("bad " + id);
                return id == 7 ? new byte[] { 11, 22, 33, 44 } : 1;
            });
            object actual;
            try { actual = guided ? runner.Run([mode]) : runner.RunChecked([mode]); }
            catch (IOException error) { actual = error.Message; }
            Check(result.Equals(actual) && calls.SequenceEqual(expected) && marks.SequenceEqual([1, 2]),
                $"mode {mode} returned {actual}, reads {string.Join(",", calls)}, marks {string.Join(",", marks)}");
        }
        Console.WriteLine("PASS index receiver and computed endpoints, shared and dormant reads, faults and ordered drain");
    }

    private static void Rejections()
    {
        foreach (var (text, code) in new[] {
            ("int main(bytes b){return b[];}", "GV2030"),
            ("int main(bytes b){return b[^];}", "GV2030"),
            ("bytes main(bytes b){return Retain(b[..^]);}", "GV2030"),
            ("int main(string t){return t[0];}", "MS5109"),
            ("char main(string t){return t[..];}", "MS5109"),
            ("char main(string t){return t[^false];}", "GV2032"),
            ("char main(string t){return t[Widen(1)];}", "GV2032"),
            ("char main(string t){var x=t; x[0]='x'; return x[0];}", "GV2075"),
            ("int main(lines t){return t[^1];}", "GV2031"),
            ("int main(bytes t){return Segments(t, 1)[^1];}", "GV2031"),
            ("int main(bytes t){return t[false];}", "GV2032"),
            ("int main(bytes t){return ByteCount(t[0..Widen(1)]);}", "GV2032"),
            ("int main(bytes t){return t[^\"1\"];}", "GV2032"),
            ("int main(bytes t){return if(true){1}else{t[false]};}", "GV2032"),
            ("view main(bytes t){return t[..][..];}", "GV2005"),
            ("record Box{view data;} int main(bytes t){return 0;}", "GV2004")
        })
        {
            var parsed = Parse(text);
            var issues = DataCompiler.BindGive(parsed).Diagnostics;
            Check(issues.Any(d => d.Code == code), $"{text} should receive {code}, got {string.Join("\n", issues)}");
        }

        foreach (string code in new[] {
            "public view Bad(bytes data){return data[..];}",
            "view Bad(bytes data){return data[..];} public int Good(){return 0;}",
            "read int Save(view v); public int Bad(bytes data){return Save(data[..]);}",
            "public int Bad(view v){return v[^1];}",
            "record Box {view v;} public int Bad(bytes b){return Box(b[..]).v[0];}"
        })
            Invalid(() => Package("namespace Windows; " + code), code);

        // Independently authored packages have no source checker. Include
        // dormant host calls, a private escape and an unused borrowed argument.
        var valid = Package("namespace Windows; public int SizeOf(bytes b){return ByteCount(b[..]);}");
        var body = valid.Definitions.Single().Plan;
        int view = body.Steps.Single(s => s.Activity.Name == "Slice").Activity.Id;
        Activity[] original = [.. body.Steps.Select(s => s.Activity)];
        void Hidden(Plan malformed) => Invalid(() => new EntryPackage(
            [.. valid.Definitions, new("Windows.Hidden", malformed)], valid.Exports), "dormant view escape");
        Hidden(Plan.Create([.. original], view));
        Hidden(Plan.Create([new(1, Form.Argument, "Parameter", "view", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0)], 2));
        Hidden(Plan.Create([.. original,
            new(original.Length + 1, Form.Apply, "host.Windows.Save", "int", [view], [], [], Effect.Read)], body.Result));
        Hidden(Plan.Create([.. original,
            new(original.Length + 1, Form.Apply, "host.Windows.Get", "view", [], [], [], Effect.Read)], body.Result));
        Console.WriteLine("PASS invalid endpoints, stream and text range rejection, source and dormant model borrow boundaries");
    }

    private static void Versions()
    {
        var direct = Package("namespace Windows; public int Read(bytes b){return ByteAt(b, 0);}");
        var local = Package("namespace Windows; public int Read(bytes b){return b[0];}");
        var lowered = Package("namespace Windows; public int Read(bytes b){return ByteAt(Slice(b, 0, 1), 0);}");
        Check(local.Version == EntryPackage.ViewSchema && lowered.Version == local.Version &&
            direct.Version == "give.entries.v1", "entry version");
        static byte[] Relabel(EntryPackage p, string schema) =>
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(p.Write()).Replace(p.Version, schema));
        for (int i = 1; i <= 5; i++)
            Invalid(() => EntryPackage.Read(Relabel(local, $"give.entries.v{i}")), "view in old package");
        Invalid(() => EntryPackage.Read(Relabel(direct, EntryPackage.ViewSchema)), "unnecessary profile");
        var scalar = DataCompiler.AnalyzeGive(Parse("bytes main(bytes b){return Retain(b[..]);}")).Scalar!;
        var library = ScalarComposition.Create([new("Bytes", scalar)], [new("Windows.Copy", ["Bytes"])]);
        Check(new EntryPackage(direct.Definitions, direct.Exports, library: library).Version == "give.entries.v2",
            "changed schema of a preexisting linked view");
        var mixed = new EntryPackage(local.Definitions, local.Exports, library: library);
        Check(EntryPackage.Read(mixed.Write()).Version == local.Version, "mixed linked/local views");
        Console.WriteLine("PASS local view version and exact older linked scalar boundary");
    }

    private static void Editing()
    {
        const string correct = "int main(bytes b, int i) { return b[i + 1..^i][^1]; }";
        var tree = Parse(correct);
        Check(tree.Diagnostics.IsEmpty && tree.Root.DescendantNodes().OfType<IndexExpressionSyntax>().Count() == 2,
            "postfix nodes");
        foreach (int pos in Enumerable.Range(0, correct.Length))
        foreach (string change in new[] { "", "[", "]", "^", ".", "..", "(", ")", ",", "$\"", "if" })
        {
            string text = correct.Remove(pos, 1).Insert(pos, change);
            var edited = Parse(text);
            Check(edited.ToFullString() == text && edited.Diagnostics.All(d => d.Span.End <= text.Length) &&
                edited.Root.DescendantNodes().All(n => n.Span.End <= text.Length), "lost edit at " + pos);
        }
        foreach (var text in new[] { "b" + string.Concat(Enumerable.Repeat("[0]", 16384)),
            string.Concat(Enumerable.Repeat("b[", 16384)) + "0" + new string(']', 16384) })
        {
            var deep = Parse("int main(bytes b){return " + text + ";}");
            Check(deep.Diagnostics.IsEmpty && deep.Root.DescendantNodes().OfType<IndexExpressionSyntax>()
                .Count() == 16384, "lost indexed expressions");
        }
    }
}
