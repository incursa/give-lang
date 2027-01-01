// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Generic iteration, an independent library caller and the constraints
// that must survive a substitution. Each pin is reopened from its bytes.
internal static class Imports
{
    public static IEnumerable<Probe> Cases()
    {
        foreach (bool pinned in new[] { false, true })
        {
            string path = pinned ? "pin" : "source";
            const string kit = "namespace Kit;";
            const string app = "namespace Transit;import Kit;";
            const string main = "public int main(int n){";
            const string next = "namespace Kit;public int Next(int n){return n+1;}";
            yield return new Probe($"header/{path}", app + main + "return Next(n);}",
                [new(7, 8)], Library: new("Kit", next, pinned, "Transit.main")) { ExpectedNamespace = "Transit" };
            const string ticket = "private record Ticket{int seat;}";
            const string series = "public record Series<T>{T[] rows;}";
            const string copy = "public T[] Copy<T>(T[] xs){T[] r=T[]();" +
                "foreach(T item in xs){r=Append(r,item);}return r;}";
            foreach (var (name, extra, parameter, setup, expression) in new[]
            {
                ("direct", "", "T[] xs", "", "xs"),
                ("group", "", "T[] xs", "", "((xs))"),
                ("alias", "", "T[] xs", "var saved=xs;", "(saved)"),
                ("field", series, "Series<T> xs", "", "((xs).rows)"),
                ("helper", copy, "T[] xs", "", "Copy<T>((xs))")
            })
            {
                string source = kit + extra + $"public T Last<T>({parameter},T seed){{T result=seed;" +
                    setup + $"foreach(T item in {expression}){{result=item;}}return result;}}";
                foreach (bool empty in new[] { false, true })
                {
                    string rows = empty ? "Ticket[]()" : "Append(Append(Ticket[](),Ticket(31)),Ticket(n))";
                    string values = name == "field" ? $"Series<Ticket>({rows})" : rows;
                    string client = app + ticket + main + $"return Last<Ticket>({values},Ticket(47)).seat;}}";
                    yield return new($"iterate/{path}/{name}/{(empty ? "empty" : "two")}", client,
                        empty ? [new(0, 47), new(7, 47)] : [new(-3, -3), new(0, 0), new(7, 7)],
                        Library: new("Kit", source, pinned, "Transit.main"), Visits: empty ? 0 : name == "helper" ? 4 : 2);
                }
            }

            var owner = new Import("Kit", kit +
                "public record Distance{int value;}" +
                "public Distance Measure(int n){return Distance(n+3);}" +
                "public int Size(Distance d){return d.value;}", pinned, "Transit.main");
            const string relay = "private T Id<T>(T v){return v;}";
            foreach (var (form, value) in new[] { ("direct", "Measure(n)"), ("group", "((Measure(n)))") })
                yield return new($"import/{path}/{form}", app + relay + main + $"return Size(Id({value}));}}",
                    [new(-3, 0), new(0, 3), new(7, 10)], Inferred: "Distance", Library: owner);

            yield return Refusals.Reject($"reject/owner/{path}",
                app + "private record Duration{int value;}" + main + "return Size(@Duration(n)@);}",
                "MS3058", "package") with { Library = owner };

            var storage = new Import("Kit", kit +
                "public record Pocket<T>{private T value;}" +
                "public Pocket<T> Save<T>(T x){return Pocket<T>(x);}" +
                "public T Load<T>(Pocket<T> p){return p.value;}", pinned, "Transit.main");
            yield return new($"import/{path}/accessor", app + main + "return Load<int>((Save<int>(n)));}",
                [new(-3, -3), new(0, 0), new(7, 7)], Library: storage);
            yield return Refusals.Reject($"reject/private/{path}",
                app + main + "return (Save<int>(n)).@value@;}", "GV2090", "package") with { Library = storage };
        }
    }
}
