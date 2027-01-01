// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// COMP-01. Every row exercises the same use sites. Leaving one use site
// out for a particular spelling would hide precisely the difference under test.
internal static class Substitutions
{
    private const string Foo = "private record Foo{int value;operation int Get(){return self.value;}}";
    private sealed record Shape(string Name, string Type, string Declarations, string Create, string Read);

    private static readonly Shape[] Shapes =
    [
        new("int", "int", "", "n+0", "x"),
        new("bool", "bool", "", "n>0", "if(x){11}else{17}"),
        new("record", "Foo", Foo, "Foo(n)", "x.Get()"),
        new("box", "Box<Foo>", Foo + "private record Box<T>{T item;}", "Box<Foo>(Foo(n))", "x.item.Get()"),
        new("rows", "Foo[]", Foo, "Append(Foo[](),Foo(n))", "x[0].Get()")
    ];

    public static IEnumerable<Probe> Cases()
    {
        foreach (var shape in Shapes)
        {
            string type = shape.Type;
            // A named slot also allows an array value to be stored inside an
            // array without assuming support for unnamed jagged-array syntax.
            string declarations = "namespace Warehouse;" + shape.Declarations +
                $"private record Slot{{{type} item;operation {type} Take(){{return self.item;}}}}" +
                $"private {type} Make(int n){{return {shape.Create};}}" +
                $"private int Read({type} x){{return {shape.Read};}}" +
                (shape.Name == "rows" ? "private T First<T>(T[] xs){return xs[0];}" :
                    "private T Id<T>(T x){return x;}");
            Sample[] samples = shape.Name == "bool" ? [new(-3, 17), new(0, 17), new(7, 11)] :
                [new(-3, -3), new(0, 0), new(7, 7)];

            bool rows = shape.Name == "rows";
            string helper = rows ? "public T[] Carry<T>(T[] xs){return xs;}" : "public T Carry<T>(T x){return x;}";
            string imported = rows ? "Carry<Foo>(p)" : $"Carry<{type}>(p)";
            List<(string Name, string Expression)> producers =
            [
                ("parameter", "p"),
                ("construct", shape.Create),
                ("local", "saved"),
                ("field", "Slot(p).item"),
                ("index", "Append(Slot[](),Slot(p))[0].item"),
                ("call", "Make(n)"),
                ("member", "Slot(p).Take()"),
                ("choice", "if(n==0){Make(0)}else{p}"),
                ("source", imported),
                ("pin", imported)
            ];
            if (shape.Name is "int" or "bool")
            {
                producers.Add(("literal", shape.Name == "int" ? "7" : "false"));
                producers.Add(("constant", "Fixed"));
            }
            foreach (var (producer, expression) in producers)
            foreach (string form in new[] { "plain", "group" })
            {
                string header = declarations;
                Import? library = null;
                if (producer is "source" or "pin")
                {
                    header = header.Replace("namespace Warehouse;", "namespace Warehouse;import Cargo;");
                    library = new("Cargo", "namespace Cargo;" + helper, producer == "pin", "Warehouse.main");
                }
                if (producer == "constant")
                    header += shape.Name == "int" ? "const int Fixed=3+4;" : "const bool Fixed=3>4;";
                int fixedValue = shape.Name == "int" ? 7 : 17;
                Sample[] expected = producer is "literal" or "constant" ?
                    [new(-3, fixedValue), new(0, fixedValue), new(7, fixedValue)] : samples;
                string value = form == "plain" ? expression : $"(({expression}))";
                string prefix = producer == "local" ? "var saved=p;" : "";
                (string Name, string Body)[] consumers =
                [
                    ("typed", $"{type} v={value};return Read(v);"),
                    ("var", $"var v={value};return Read(v);"),
                    ("argument", $"return Read({value});"),
                    ("return", $"return {value};"),
                    ("field", $"return Read(Slot({value}).item);"),
                    ("replace", $"var old=Append(Slot[](),Slot(Make(31)));return Read(ReplaceAt(old,0,Slot({value}))[0].item);"),
                    ("infer", shape.Name == "rows" ? $"return First({value}).Get();" : $"return Read(Id({value}));")
                ];
                foreach (var (consumer, body) in consumers)
                {
                    string result = consumer == "return" ? type : "int";
                    string call = consumer == "return" ? "Read(Use(Make(n),n))" : "Use(Make(n),n)";
                    string source = header + $"private {result} Use({type} p,int n){{{prefix}{body}}}" +
                        $"public int main(int n){{return {call};}}";
                    string? inferred = consumer == "infer" ? (shape.Name == "rows" ? "Foo" : type) : null;
                    yield return new($"sub/{shape.Name}/{producer}/{consumer}/{form}", source, expected,
                        Inferred: inferred, Library: library);
                }
            }
        }
    }
}
