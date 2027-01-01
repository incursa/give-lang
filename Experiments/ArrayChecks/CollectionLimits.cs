// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

/// <summary>Isolate the expression, logical host and physical collection bounds.
/// In particular, parsing one huge chain is not a layout test.</summary>
internal static class CollectionLimits
{
    private static SourceText Levels(int count, bool reverse = false, bool outerArray = false)
    {
        var source = new StringBuilder("""
            namespace Sizes;
            public record Node0 { bool valid; int value; }
            """).AppendLine();
        var levels = Enumerable.Range(1, count);
        foreach (int i in reverse ? levels.Reverse() : levels)
            source.AppendLine($"public record Node{i} {{ string name; Node{i-1}[] children; }}");
        source.AppendLine("private Node0 Layer0(int n) { return Node0(true, n); }");
        foreach (int i in levels)
            source.AppendLine($"private Node{i} Layer{i}(int n) {{ return Node{i}(\"a\", Append(Node{i-1}[](), Layer{i-1}(n))); }}");
        string type = $"Node{count}";
        string result = $"Layer{count}(n)";
        source.AppendLine(outerArray ?
            $"public {type}[] Build(int n) {{ return Append({type}[](), {result}); }}" :
            $"public {type} Build(int n) {{ return {result}; }}");
        return new(source.ToString(), "Sizes.gv");
    }

    private static SourceText Client(int count, bool chain)
    {
        var path = new StringBuilder();
        if (chain)
        {
            path.Append("return Build(n)");
            for (int i = 0; i < count; i++) path.Append(".children[0]");
            path.Append(".value;");
        }
        else
        {
            path.AppendLine("var row0 = Build(n);");
            for (int i = 0; i < count; i++) path.AppendLine($"var row{i+1} = row{i}.children[0];");
            path.AppendLine($"return row{count}.value;");
        }
        return new($"namespace Probe; import Sizes; public int Amount(int n) {{ {path} }}", "Probe.gv");
    }

    // Vary the expression independently of the stored record and array depth.
    private static SourceText IdentityClient(int calls, bool chain)
    {
        var path = new StringBuilder();
        if (chain)
        {
            path.Append("return ");
            for (int i = 0; i < calls; i++) path.Append("Keep(");
            path.Append("Build(23)").Append(')', calls);
        }
        else
        {
            path.AppendLine("var row0 = Build(23);");
            for (int i = 0; i < calls; i++) path.AppendLine($"var row{i+1} = Keep(row{i});");
            path.Append($"return row{calls}");
        }
        return new($$"""
            namespace Reader;
            import Sizes;
            private Node1 Keep(Node1 item) { return item; }
            public int At(int index) { {{path}}.children[index].value; }
            """, "Reader.gv");
    }

    private static SourceText Wide(int width, bool array)
    {
        var fields = string.Concat(Enumerable.Range(0, width).Select(i => $"int c{i}; "));
        var use = array ? "public record Box { Row[] rows; } public int Read(Box b) { return Count(b.rows); }"
                        : "public int Read(Row b) { return b.c0; }";
        return new($"namespace Width; public record Row {{ {fields} }} {use}", "Width.gv");
    }

    internal static void Run()
    {
        int checks = 0;
        void Check(bool success, string detail)
        {
            if (!success) throw new Exception(detail);
            checks++;
        }
        void Reject(Action run, string reason)
        {
            try { run(); }
            catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception("Expected a diagnostic containing " + reason);
        }

        // Host depth counts the record and the array, then the leaf record.
        int deep = RecordLayout.MaxDepth / 2;
        var exact = GivePackage.BindDataComponent("Sizes.Build", Levels(deep - 1, outerArray: true));
        object row = ((PublishedRecord[])exact.Run(17)).Single();
        for (int i = 1; i < deep; i++) row = ((PublishedRecord[])((PublishedRecord)row).Fields["children"]).Single();
        Check(((PublishedRecord)row).Fields["value"].Equals(17), "Host depth at the exact limit");
        Reject(() => GivePackage.BindDataComponent("Sizes.Build", Levels(deep)), "Each record and each array");

        // The source program can still project the leaf without exposing
        // the whole graph as a component parameter or result.
        int max = RecordLayout.MaxDepth;
        foreach (bool reverse in new[] { false, true })
        {
            var owner = Levels(max, reverse);
            var projected = GivePackage.BindComponent<int, int>("Probe.Amount", [Client(max, false), owner]);
            Check(projected.RunChecked(19) == 19 && projected.Run(42) == 42, "Deep Give projection");
            var direct = GivePackage.BindComponent<int, int>("Probe.Amount", [Client(max, true), owner]);
            Check(direct.RunChecked(19) == 19 && direct.Run(42) == 42, "Deep single-expression projection");
            Reject(() => GiveModule.Create("Sizes", [Levels(max + 1, reverse)]), $"{max} nested arrays");
        }
        var prior = GivePackage.BindComponent<int, int>("Probe.Amount", [Client(max - 1, true), Levels(max - 1)]);
        Check(prior.Run(23) == 23, "Single expression below the layout boundary");
        var named = GivePackage.BindComponent<int, int>("Probe.Amount", [Client(max - 1, false), Levels(max - 1)]);
        Check(named.RunChecked(23) == 23 && named.RunPrepared(23) == 23, "Named projection below the layout boundary");

        var shallow = Levels(1);
        foreach (int calls in new[] { 1, 63, 64, 65, 129 })
        foreach (bool chain in new[] { false, true })
        {
            var read = GivePackage.BindComponent<int, int>("Reader.At", [IdentityClient(calls, chain), shallow]);
            string detail = $"{calls} identity calls, chain={chain}";
            foreach (bool reference in new[] { true, false })
            {
                Check(read.TryRun(0, reference) is ScalarResult<int>.Success { Value: 23 }, detail);
                foreach (int index in new[] { -1, 1 })
                    Check(read.TryRun(index, reference) is ScalarResult<int>.Failure { Kind: ScalarFailure.Bounds },
                        $"{detail}, index {index} must fail with Bounds");
            }
        }

        Reject(() => GiveModule.Create("Sizes", [new SourceText(
            "namespace Sizes; public record Row { Row[] rows; }", "Sizes.gv")]), "contain itself");

        // An array with an independent length consumes a column even if
        // every one of its fields is the same type.
        PublishedRecord Record(int n) => new("Width.Row", Enumerable.Range(0, n)
            .ToDictionary(i => "c" + i, i => (object)(i + 1)));
        foreach (int width in new[] { 255, 256, 257, 512 })
        {
            var raw = GivePackage.BindDataComponent("Width.Read", Wide(width, false));
            Check(raw.Run(Record(width)).Equals(1), $"Scalar record with {width} fields");
            var wrapped = GivePackage.BindDataComponent("Width.Read", Wide(width, true));
            var box = new PublishedRecord("Width.Box", new Dictionary<string, object> { ["rows"] = new[] { Record(width) } });
            Check(wrapped.RunChecked(box).Equals(1) && wrapped.Run(box).Equals(1), $"Length after {width} columns");
        }
        // Only 31 levels and 62 fields in source, but the expanded
        // descriptor would exceed the host string representation.
        var shared = new StringBuilder("namespace Width;public record R0{int a;int b;}");
        for (int i = 1; i < 31; i++)
            shared.Append($"public record R{i}{{R{i-1} a;R{i-1} b;}}");
        foreach (bool array in new[] { false, true })
        {
            string input = array ? "public record Box{R30[] rows;}" : "";
            var source = new SourceText(shared.ToString() + input + "public int Read(int n){return n;}", "Width.gv");
            Reject(() => GiveModule.Create("Width", [source]), array ? "GV2087" : "GV2004");
        }
        Console.WriteLine($"PASS {checks} independent collection depth and width limits");
    }
}
