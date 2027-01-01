// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

/// <summary>Test the observable mapping from positional constructors to named scalar fields.</summary>
public static class ViewStressTests
{
    private const string Sample = """
        /* 📬 */
        shape Contact { int Email; }
        interface IContact { int Email; }
        record Customer implements IContact { int Id; int Email; }
        record Employee { int Email; }
        int main(){var a=1;var b=7;var c=Customer(a,b);var x=Send(c);return x;}
        int Send(Contact p){return p.Email;}
        """;

    public static void Test()
    {
        Permutations();
        Conformance();
        MixedParameters();
        BoundariesAndNavigation();
        NominalFields();
        Edits();
        Effects();
    }

    private static void Permutations()
    {
        // Keep constructor arguments fixed. Looking up each projected field separately
        // catches swaps that a commutative expression such as add(p.Id,p.Email) hides.
        int[] values = [11, 37, 83];
        string[] names = ["Id", "Email", "Extra"];
        foreach (string first in names)
        foreach (string second in names.Where(n => n != first))
        {
            string[] layout = [first, second, names.Single(n => n != first && n != second)];
            string fields = string.Concat(layout.Select(n => $"int {n};"));
            foreach (string view in new[] { "int Id; int Email;", "int Email; int Id;" })
            foreach (bool explicitlyImplemented in new[] { false, true })
            foreach (string selected in new[] { "Id", "Email" })
            {
                string kind = explicitlyImplemented ? "interface" : "shape";
                string clause = explicitlyImplemented ? " implements Contact" : "";
                string text = $$"""
                    {{kind}} Contact { {{view}} }
                    record Person{{clause}} { {{fields}} }
                    int main(){var a=11;var b=37;var c=83;var person=Person(a,b,c);var x=Get(person);return x;}
                    int Get(Contact p){return p.{{selected}};}
                    """;
                Value(SyntaxTree.ParseText(text), values[Array.IndexOf(layout, selected)]);
            }
        }
    }

    private static void Conformance()
    {
        string employee = Sample.Replace("Customer(a,b)", "Employee(b)");
        foreach (string parameter in new[] { "Contact", "IContact", "Customer" })
            Value(SyntaxTree.ParseText(Sample.Replace("Send(Contact", $"Send({parameter}")), 7);
        Value(SyntaxTree.ParseText(employee), 7);
        string contract = employee.Replace("Send(Contact", "Send(IContact");
        Reject(SyntaxTree.ParseText(contract));
        Value(SyntaxTree.ParseText(contract.Replace("record Employee", "record Employee implements IContact")), 7);

        string identical = Sample.Replace("record Employee { int Email;", "record Employee { int Id; int Email;");
        Reject(SyntaxTree.ParseText(identical.Replace("Send(Contact", "Send(Customer").Replace("Customer(a,b)", "Employee(a,b)")));
        Reject(SyntaxTree.ParseText(identical.Replace("Send(Contact", "Send(IContact").Replace("Customer(a,b)", "Employee(a,b)")));
        Reject(SyntaxTree.ParseText(Sample.Replace("p.Email", "p.Id")));
        Reject(SyntaxTree.ParseText(Sample.Replace("shape Contact { int Email;", "shape Contact { int email;")
            .Replace("p.Email", "p.email")));
        Reject(SyntaxTree.ParseText(Sample.Replace("implements IContact", "implements Contact")));
        Reject(SyntaxTree.ParseText(Sample.Replace("interface IContact { int Email;", "interface IContact { int Missing;")));
        Reject(SyntaxTree.ParseText(Sample.Replace("Customer(a,b)", "Customer(a)")));
        Reject(SyntaxTree.ParseText(Sample.Replace("Customer(a,b)", "Customer(a,b,b)")));
        Reject(SyntaxTree.ParseText(Sample.Replace("Customer(a,b)", "Contact(b)")));
        Reject(SyntaxTree.ParseText(Sample.Replace("Customer(a,b)", "IContact(b)")));
        Reject(SyntaxTree.ParseText(Sample + " Customer Make(Customer p){return p;}"));
        foreach (string kind in new[] { "record", "shape", "interface" })
        foreach (string fields in new[] { "", "int A; int A;", "Employee A;", "Contact A;", "IContact A;" })
            Reject(SyntaxTree.ParseText(Sample.Replace("int main", $"{kind} Invalid {{ {fields} }}\nint main")));
    }

    private static void MixedParameters()
    {
        // Interleave projected and scalar arguments. User identifiers may resemble lowered field slots.
        const string text = """
            shape Pair { int Email; int Id; }
            interface IContact { int Email; }
            record Person implements IContact { int Id; int Email; }
            int main(){
                var __field0=3;var b=5;var c=11;var d=17;
                var first=Person(__field0,b);var second=Person(c,d);
                var x=Join(first,b,second);return x;
            }
            int Join(Pair p,int __field1,IContact q){
                var subtotal=add(p.Id,__field1);var total=add(subtotal,q.Email);return total;
            }
            """;
        Value(SyntaxTree.ParseText(text), 25);
        Value(SyntaxTree.ParseText(text.Replace("Join(first,b,second)", "Join(second,b,first)")), 21);
        Reject(SyntaxTree.ParseText(text.Replace("Join(first,b,second)", "Join(first,second,b)")));

        // An unresolved contextual identifier must never be dispatched as a record constructor.
        Reject(SyntaxTree.ParseText("int main(){var x=record();return x;}"));
        Reject(SyntaxTree.ParseText("fn main(){let x=record();return{v=x};}"));
        Value(SyntaxTree.ParseText("fn main(){let x=call record();return{result=x.v};} fn record(){let y=5;return{v=y};}"), 5);
    }

    private static void BoundariesAndNavigation()
    {
        foreach (int n in new[] { 64, 65 })
        {
            var fields = string.Concat(Enumerable.Range(0, n).Select(i => $"int F{i};"));
            var wide = SyntaxTree.ParseText($"record Wide {{ {fields} }} " + Sample);
            Value(wide, 7);
        }

        const string source = """
            record Client implements INamed, IId { int Id; int Name; }
            interface INamed { int Name; }
            interface IId { int Id; }
            shape Key { int Id; }
            int main(){var __field0_Id=3;var n=7;var c=Client(__field0_Id,n);var x=Get(c);return x;}
            int Get(IId client){var x=Field(client);return x;}
            int Field(Key k){return k.Id;}
            """;
        var tree = SyntaxTree.ParseText(source);
        Value(tree, 3);
        var field = tree.Root.Types.Last().Fields.Single();
        var model = SemanticModel.Create(tree);
        var symbol = model.GetSymbolInfo(source.LastIndexOf(".Id", StringComparison.Ordinal) + 1);
        Require(symbol?.Kind == SymbolKind.Field && symbol.Definition == field.Name.Span &&
            tree.FindNode(field.Name.Span.Start) == field, "wrong projected definition");
        Reject(SyntaxTree.ParseText(source.Replace("INamed, IId", "IId, IId")));
        Reject(SyntaxTree.ParseText(source.Replace("int Field(Key", "int Field(Client")));
        Reject(SyntaxTree.ParseText(source.Replace("int Field(Key", "int Field(INamed")));
        foreach (string keyword in new[] { "record", "interface", "shape", "implements" })
            Value(SyntaxTree.ParseText($"type {keyword}(int); {keyword} main(){{var a=1;var n={keyword}(a);return n;}}"), 1);
    }

    private static void NominalFields()
    {
        const string text = """
            type EmailId(int);
            type UserId(int);
            shape Contact { EmailId Email; }
            record Person { UserId Id; EmailId Email; }
            int main(){var x=3;var y=19;var id=UserId(x);var mail=EmailId(y);var p=Person(id,mail);var n=Get(p);return n;}
            int Get(Contact p){var raw=value(p.Email);return raw;}
            """;
        Value(SyntaxTree.ParseText(text), 19);
        Reject(SyntaxTree.ParseText(text.Replace("Person(id,mail)", "Person(mail,id)")));
        Reject(SyntaxTree.ParseText(text.Replace("Person(id,mail)", "Person(id,y)")));
        Reject(SyntaxTree.ParseText(text.Replace("Contact { EmailId", "Contact { UserId")));
        Reject(SyntaxTree.ParseText(text.Replace("var raw=value(p.Email);return raw;", "return p.Email;")));
    }

    private static void Edits()
    {
        var original = SyntaxTree.ParseText(Sample, "views.msf");
        var baseline = Value(original, 7);
        foreach (var (from, to) in new (string, string)[]
        {
            ("Email;", "Email"), ("int Id;", "int ;"), ("implements IContact", "implements"),
            ("Id; int Email; }", "Id; int Email;"), ("Customer(a,b)", "Customer(a,,b)"),
            ("p.Email", "p."), ("p.Email", "p.\ud800"), ("int Email;", "int Missing;")
        })
        {
            int start = Sample.IndexOf(from, StringComparison.Ordinal);
            var broken = original.WithChanges([new(new(start, from.Length), to)]);
            Reject(broken);
            var repaired = broken.WithChanges([new(new(start, to.Length), from)]);
            Require(repaired.ToFullString() == Sample && Validation.SameGraph(Value(repaired, 7), baseline),
                "repair did not restore the original graph");
        }

        // No proper prefix has both the required entry point and a complete Send declaration.
        for (int end = 0; end < Sample.Length; end++)
            Reject(original.WithChanges([new(new(end, Sample.Length - end), "")]));

        int fields = Sample.IndexOf("int Id; int Email;", StringComparison.Ordinal);
        var reordered = original.WithChanges([new(new(fields, "int Id; int Email;".Length), "int Email; int Id;")]);
        Value(reordered, 1);
        Require(original.ToFullString() == Sample && Validation.SameGraph(Value(original, 7), baseline),
            "edit changed the original snapshot");
    }

    private static void Effects()
    {
        const string text = """
            shape Contact { int Email; }
            record Person { int Unused; int Email; }
            int main(){var id=read(directory);var mail=7;var c=Person(id,mail);var x=Send(c);return x;}
            int Send(Contact p){var save=write(audit,p.Email);return save;}
            """;
        foreach (bool serial in new[] { false, true })
        {
            var tree = SyntaxTree.ParseText(serial ? text.Replace("int main", "serial int main") : text);
            var emit = Compile(tree);
            var graph = emit.Graph!;
            foreach (var faults in Validation.FaultSets(graph, graph.Nodes.Length))
            {
                var expected = Reference.Evaluate(emit.Source!, faults);
                bool blocked = serial && faults.Contains("main/id");
                bool published = !blocked && !faults.Contains("main/x/save");
                Require(expected.Effects.Length == (blocked ? 1 : 2) &&
                    expected.Values.Count == (published ? 1 : 0) && expected.World.Count == (published ? 1 : 0),
                    "wrong permission or attempts after projecting a record");
                if (published) Require(expected.Values["result"] == 7 && expected.World["audit"] == 7,
                    "projected write used the wrong field");
                bool earlyWrite = false;
                bool complete = Simulator.Visit(graph, faults, 10000, run =>
                {
                    Require(Compare.Equal(expected, run.Observation), "view schedule disagrees with source");
                    if (faults.Length == 0)
                        earlyWrite |= Array.FindIndex(run.Trace, f => f.Id == "main/x/save") <
                            Array.FindIndex(run.Trace, f => f.Id == "main/id");
                    return true;
                });
                Require(complete, "view schedule exploration truncated");
                if (faults.Length == 0)
                    Require(earlyWrite == !serial, "unexpected ordering of independent fields");
            }
        }
    }

    private static EmitResult Compile(SyntaxTree tree)
    {
        var result = new Compilation(tree).Emit();
        if (!result.Success)
            throw new InvalidOperationException($"Rejected {tree.ToFullString()} with {string.Join(", ", result.Diagnostics)}");
        Validation.CheckTranslation(result.Source!, result.Graph!);
        return result;
    }

    private static Flow Value(SyntaxTree tree, int value)
    {
        var emit = Compile(tree);
        var expected = new Observation(new() { ["result"] = value }, [], [], []);
        if (!Compare.Equal(expected, Reference.Evaluate(emit.Source!, [])) ||
            !Compare.Equal(expected, Simulator.Execute(emit.Graph!, []).Observation))
            throw new InvalidOperationException($"Expected only result={value} for {tree.ToFullString()}");
        return emit.Graph!;
    }

    private static void Reject(SyntaxTree tree)
    {
        var result = new Compilation(tree).Emit();
        string text = tree.SourceText.Text;
        if (result.Source != null || result.Graph != null || result.Diagnostics.IsEmpty ||
            !SemanticModel.Create(tree).Diagnostics.SequenceEqual(result.Diagnostics))
            throw new InvalidOperationException($"Expected rejection for {text}");
        Require(tree.ToFullString() == text && result.Diagnostics.All(d => d.Span.End <= text.Length) &&
            tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 && t.Span.Start <= text.Length),
            "lossy recovery or invalid diagnostic location");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
