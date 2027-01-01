// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// COMP-03. Grow a single spine. Both off-path children reuse an empty
// value so width, depth and declaration order can be varied independently.
internal static class Families
{
    private sealed record Family(string Owner, string Leaf, string Level, int Depth, bool Reverse)
    {
        private string Type(int n) => n == 0 ? Leaf : Level + n;
        private string Top => Type(Depth);
        private string Path => string.Concat(Enumerable.Repeat(".children[1]", Depth));

        public string Library(bool single = false)
        {
            var source = new StringBuilder($"namespace {Owner};\n");
            var order = Enumerable.Range(0, Depth + 1);
            foreach (int i in Reverse ? order.Reverse() : order)
                source.Append(i == 0
                    ? $"public record {Leaf}{{bool valid;int value;requires Allowed;}}\n"
                    : $"public record {Type(i)}{{string label;{Type(i-1)}[] children;}}\n");
            source.Append("private bool Allowed(bool valid,int value){return valid;}\n");
            source.Append($"private {Leaf} Make0(int n){{return {Leaf}(n>=0,84/n);}}\n");
            for (int i = 1; i <= Depth; i++)
            {
                string child = Type(i-1);
                source.Append($"private {Type(i)} Make{i}(int n){{");
                string rows = $"{child}[]()";
                if (!single)
                {
                    string side = i == 1 ? $"{Leaf}(true,37)" : $"{child}(\"side\",{Type(i-2)}[]())";
                    source.Append($"var side={side};");
                    rows = $"Append({rows},side)";
                }
                rows = $"Append({rows},Make{i-1}(n))";
                if (!single) rows = $"Append({rows},side)";
                source.Append($"return {Type(i)}(\"level{i}\",{rows});}}\n");
            }
            source.Append("private T Keep<T>(T x){return x;}\n");
            source.Append($"private {Top} Forward({Top} x){{return Keep<{Top}>(x);}}\n");
            source.Append($"public {Top} Build(int n){{return Forward(Make{Depth}(n));}}\n");
            return source.ToString();
        }

        public string Client(string body) =>
            $"namespace Reader;import {Owner};public int main(int n){{{body}}}";

        public string Access(bool named, int index)
        {
            string current = "Build(n)";
            var body = new StringBuilder();
            for (int i = 0; i < Depth; i++)
            {
                if (named)
                {
                    body.Append($"var r{i}={current};");
                    current = $"r{i}";
                }
                current += $".children[{index}]";
            }
            return Client(body + $"return {current}.value;");
        }

        public string Change()
        {
            var text = new StringBuilder($"namespace Reader;import {Owner};\n");
            text.Append($"private {Leaf} Edit0({Leaf} x){{return {Leaf}(x.valid,x.value+5);}}\n");
            for (int i = 1; i <= Depth; i++)
                text.Append($"private {Type(i)} Edit{i}({Type(i)} x){{var a=x.children;" +
                    $"return {Type(i)}(x.label,ReplaceAt(a,1,Edit{i-1}(a[1])));}}\n");
            // Keep the old value and its alias live. A reversed index or an in-place
            // update cannot produce the expected ordered pair of payloads.
            text.Append($"public {Top} Revised({Top} original){{return Edit{Depth}(original);}}\n");
            text.Append("public int main(int n){var old=Build(n);var alias=old;");
            text.Append($"var after=Edit{Depth}(alias);");
            text.Append($"return old{Path}.value*100+after{Path}.value;}}");
            return text.ToString();
        }

        private void Inspect(PublishedRecord row, int expected)
        {
            for (int level = Depth; level > 0; level--)
            {
                if (row.Type != Owner + "." + Level + level || !row.Fields["label"].Equals("level" + level) ||
                    row.Fields["children"] is not PublishedRecord[] { Length: 3 } children)
                    throw new Exception($"Wrong type, label or child count at level {level}.");
                foreach (int index in new[] { 0, 2 })
                {
                    var side = children[index];
                    if (level == 1) InspectLeaf(side, 37);
                    else if (side.Type != Owner + "." + Level + (level-1) || !side.Fields["label"].Equals("side") ||
                        side.Fields["children"] is not PublishedRecord[] { Length: 0 })
                        throw new Exception($"Changed sibling {index} at level {level}.");
                }
                row = children[1];
            }
            InspectLeaf(row, expected);
        }

        private void InspectLeaf(PublishedRecord leaf, int value)
        {
            if (leaf.Type != Owner + "." + Leaf || !leaf.Fields["valid"].Equals(true) ||
                !leaf.Fields["value"].Equals(value))
                throw new Exception($"Expected valid {Owner}.{Leaf} with value {value}.");
        }

        public void Publish(SourceText consumer, Import library)
        {
            var owner = new SourceText(library.Source, Owner + ".gv");
            var build = GivePackage.BindDataComponent(Owner + ".Build", owner);
            var revise = library.Pinned
                ? GivePackage.BindDataComponent("Reader.Revised", consumer, modules: [library.ReadPin()])
                : GivePackage.BindDataComponent("Reader.Revised", consumer, [owner]);
            foreach (bool check in new[] { true, false })
            {
                var original = (PublishedRecord)(check ? build.RunChecked(4) : build.Run(4));
                var edited = (PublishedRecord)(check ? revise.RunChecked(original) : revise.Run(original));
                Inspect(original, 21);
                Inspect(edited, 26);
                // Host-owned storage can change after publication. The old value and a
                // new invocation must still expose the original sibling and payload.
                var children = (PublishedRecord[])edited.Fields["children"];
                children[0] = children[1];
                Inspect(original, 21);
                Inspect((PublishedRecord)(check ? build.RunChecked(7) : build.Run(7)), 12);
                if (build.TryRun(0, check) is not ScalarResult<object>.Failure { Kind: ScalarFailure.DivisionByZero } ||
                    build.TryRun(-1, check) is not ScalarResult<object>.Failure { Kind: ScalarFailure.Contract })
                    throw new Exception("Whole-value publication must report both payload and validator failures.");
            }
        }

        public string Empty(bool read)
        {
            string observation = !read ? "Count(blank.children)" :
                Depth == 1 ? "blank.children[0].value" : "Count(blank.children[0].children)";
            return Client($"var blank={Top}(\"none\",{Type(Depth-1)}[]());return {observation};");
        }
    }

    // Each array introduces a length column, even with no elements.
    // Keep the expression shallow so storage and syntax vary separately.
    public static IEnumerable<Probe> Layouts()
    {
        const string head = "namespace Rows;";
        const string main = "public int main(int n){return Count(";
        foreach (int width in new[] { 1, 249, 250, 251, 252, 253, 254, 255, 256, 257, 512 })
        {
            string fields = string.Concat(Enumerable.Range(0, width).Select(i => $"int f{i};"));
            string source = head + $"private record Item{{{fields}}}private record Batch{{Item[] rows;}}" +
                main + "Batch(Item[]()).rows);}";
            yield return new($"layout/fields/{width}", source, [new(0, 0)]);
        }
        string mixed = string.Concat(Enumerable.Range(0, 256)
            .Select(i => ((i % 3) switch { 0 => "bool", 1 => "int", _ => "string" }) + $" c{i};"));
        string header = head + $"private record Entry{{{mixed}}}";
        yield return new("layout/fields/mixed", header +
            "private int Size(Entry[] entries){return Count(entries);}" +
            "public int main(int n){return n+Size(Entry[]());}", [new(17, 17), new(-3, -3)]);
        string wider = head + $"private record Entry{{{mixed}int extra;}}" +
            main + "Entry[]());}";
        yield return new("layout/fields/mixed-257", wider, [new(0, 0)]);
        foreach (int depth in new[] { 1, 31, 32, 33 })
        {
            var source = new StringBuilder(head + "private record Row0{int value;}");
            for (int i = 1; i <= depth; i++)
                source.Append($"private record Row{i}{{Row{i-1}[] children;}}");
            source.Append(main + $"Row{depth}(Row{depth-1}[]()).children);}}");
            yield return new($"layout/depth/{depth}", source.ToString(), [new(0, 0)]);
        }
    }

    public static IEnumerable<Probe> Cases()
    {
        Sample[] values = [new(4, 21), new(7, 12), new(0, ScalarFailure.DivisionByZero), new(-1, ScalarFailure.Contract)];
        foreach (int depth in new[] { 1, 2, 3, 10 })
        foreach (bool reverse in new[] { false, true })
        foreach (bool pinned in new[] { false, true })
        {
            var family = new Family("Syntax", "Trivia", "Tokens", depth, reverse);
            var library = new Import(family.Owner, family.Library(), pinned, "Reader.main");
            string id = $"family/{depth}/{(reverse ? "reverse" : "forward")}/{(pinned ? "pin" : "source")}";
            yield return new(id + "/direct", family.Access(false, 1), values, Library: library);
            yield return new(id + "/locals", family.Access(true, 1), values, Library: library);
            yield return new(id + "/count", family.Client("return Count(Build(n).children);"),
                [new(4, 3), new(0, 3), new(-1, depth == 1 ? ScalarFailure.Contract : 3)], Library: library);
            yield return new Probe(id + "/replace", family.Change(),
                [new(4, 2126), new(7, 1217), new(0, ScalarFailure.DivisionByZero)], Library: library)
                { CheckPublication = family.Publish };
        }

        foreach (int depth in new[] { 1, 2, 3, 10, 31, 32 })
        {
            var family = new Family("Support", "Note", "Queue", depth, true);
            var library = new Import(family.Owner, family.Library(single: true), false, "Reader.main");
            string id = $"access/{depth}";
            if (depth <= 10)
            {
                yield return new(id + "/empty", family.Empty(false), [new(4, 0)], Library: library);
                yield return new(id + "/bad-index", family.Empty(true), [new(4, ScalarFailure.Bounds)], Library: library);
            }
            yield return new(id + "/direct", family.Access(false, 0), values, Library: library);
            yield return new(id + "/locals", family.Access(true, 0), values, Library: library);
        }
    }
}
