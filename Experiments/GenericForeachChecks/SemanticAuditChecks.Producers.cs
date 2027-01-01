// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;

internal static partial class SemanticAuditChecks
{
    private const string Box = "private record Box<T>{T value;}";
    private const string Wrap = Box + "private Box<T> Wrap<T>(T x){return Box<T>(x);}";
    private const string One = "private T[] One<T>(T x){return Append(T[](),x);}";
    private const string Pair = "private record Pair<A,B>{A left;B right;}";
    private const string Step = "private int Step(int s,int i){return s+1;}";
    private const string Handlers = "private int Echo(int i){return i;}private int Empty(){return 0;}";

    // Omit one argument list at a time. The declaration chosen by binding
    // must also be the one visible at the source occurrence after lowering.
    private static void Compare(string pattern, string type = "int", int expected = 7)
    {
        var inferred = Run(pattern.Replace("@", ""), expected);
        var explicitCall = Run(pattern.Replace("@", "<" + type + ">"), expected);
        var tree = inferred.Documents.Single();
        Check(DataCompiler.UsesInferredCalls(tree.Root), "Missing inference source requirement for " + pattern);
        if (!tree.Root.RequiresRecordSyntax)
            Check(DataCompiler.BindGive(tree, GiveTextMode.LegacyExpansion).Diagnostics is [{ Code: "GV2127" }],
                "A producer changed the legacy inference refusal for " + pattern);
        var call = tree.Root.DescendantNodes().OfType<InvocationSyntax>()
            .Single(c => c.Name.Span.End == pattern.IndexOf('@') + "namespace Demo;".Length);
        var binding = inferred.GetSemanticModel(tree).GetCall(call);
        Check(binding is { Binding.Inferred: true } && binding.Binding.TypeArgument == type &&
            inferred.Package!.InferredArgumentAt(tree.SourceText.Path, call.Name.Span) == type &&
            call.TypeArgument == null, $"Lost {type} at {pattern}");
        Check(inferred.Model!.Write().SequenceEqual(explicitCall.Model!.Write()), "Different model for " + pattern);
    }

    private static void ImportedInputs()
    {
        var units = GiveModule.Create("Units", [new SourceText(
            "namespace Units;public record Reading{int value;}", "Units.gv")]);
        var owner = units.Write();
        static (ReadOnlyMemory<byte>, string) Saved(byte[] data) => (data, Convert.ToHexStringLower(SHA256.HashData(data)));

        foreach (var (input, access, schema) in new[]
        {
            ("Reading(n)", ".value", "give.module.v37"),
            ("((Reading(n)))", ".value", "give.module.v37"),
            ("Reading(n).value", "", "give.module.v32"),
            ("Recover(Reading(n).value,0)", "", "give.module.v32")
        })
        {
            var source = new SourceText("namespace Picks;import Units;" + Identity +
                "public int Choose(int n){return Id(" + input + ")" + access + ";}", "Picks.gv");
            var pin = GiveModule.CreateWithImports("Picks", [source], [units], new());
            byte[] bytes = pin.Write();
            string text = Encoding.UTF8.GetString(bytes);
            Check(pin.UsesInferredCalls && text.Contains(schema, StringComparison.Ordinal),
                "The input selected the wrong module profile for " + input);
            var reopened = GiveModule.ReadMany([Saved(bytes), Saved(owner)], new());
            Check(reopened[0].UsesInferredCalls && reopened[0].Write().SequenceEqual(bytes),
                "Reopening changed the inferred input " + input);
            var caller = Parse("import Picks;" + Return("Choose(n)"));
            Execute(new GiveCompilation([caller], modules: reopened), 7);

            // An inference-only pin cannot grant private storage for a foreign
            // type. Reading its public scalar field needs no such grant.
            if (schema == "give.module.v37")
            {
                RejectProfile("give.module.v32", "GV2127");
                RejectProfile("give.module.v22", "GV2084");
            }
            else RejectProfile("give.module.v22", "GV2127");

            void RejectProfile(string replacement, string expected)
            {
                byte[] relabeled = Encoding.UTF8.GetBytes(text.Replace(schema, replacement));
                try
                {
                    GiveModule.ReadMany([Saved(relabeled), Saved(owner)], new());
                    throw new Exception("Accepted a relabeled module for " + input);
                }
                catch (InvalidDataException error)
                {
                    Check(error.Message.Contains(expected, StringComparison.Ordinal), error.Message);
                }
            }
        }
    }

    private static void WordConditions()
    {
        // Preserve the full width of a condition, even if all its low bits are zero.
        foreach (var (type, value) in new[]
        {
            ("sbyte", "(sbyte)n"), ("byte", "(byte)n"), ("short", "(short)n"), ("ushort", "(ushort)n"),
            ("int", "n"), ("uint", "(uint)n"), ("long", "4294967296L"), ("ulong", "9223372036854775808UL")
        })
        {
            string unary = $"private T Pick<T>(T x,T y,{type} flag)";
            foreach (string body in new[]
            {
                "{return if(((flag))){x}else{y};}",
                "{var r=y;if(flag){r=x;}return r;}"
            })
            {
                Run(Row + unary + body + Return($"Pick(Row(n),Row(0),{value}).Get()"));
                Run(unary + body + Return($"Pick(n,0,({type})0)"), 0);
            }

            string pair = $"private A Pick<A,B>(A x,A y,B other,{type} flag)" +
                "{return if(flag){x}else{y};}";
            Run(pair + Return($"Pick(n,0,true,{value})"));
            Run(pair + Return($"Pick(n,0,true,({type})0)"), 0);
        }

        foreach (string type in new[] { "bit", "char", "text", "int[]", "T" })
        {
            string helper = $"private T Bad<T>(T x,{type} flag)";
            Refuse(helper + "{return if(flag){x}else{x};}" + Return("n"), "GV2082", "flag");
            Refuse(helper + "{var r=x;if(flag){r=x;}return r;}" + Return("n"), "GV2082", "flag");
        }
        Refuse("private T Bad<T>(T x,long flag){return if(flag && true){x}else{x};}" + Return("n"), "GV2082");
    }

    private static void Producers()
    {
        WordConditions();
        ImportedInputs();

        // A named member and an explicit helper application require no inference.
        // Omitting type arguments in a dormant body still requires inference.
        const string member = "private record Item{int v;operation int Id(){return self.v;}}";
        Check(!DataCompiler.UsesInferredCalls(Parse(Identity + member + Return("Id<int>(Item(n).Id())")).Root),
            "Member selection or an explicit call requested inference");
        Check(!DataCompiler.UsesInferredCalls(Parse(Identity + Return("Missing(n)")).Root),
            "An unresolved name supplied a generic declaration");
        var dormant = Parse("private int Dormant(int n){return Id(Recover(n,0));}" + Identity + Return("n"));
        Check(DataCompiler.UsesInferredCalls(dormant.Root) && DataCompiler.BindGive(dormant).Diagnostics.IsEmpty &&
            DataCompiler.BindGive(dormant, GiveTextMode.LegacyExpansion).Diagnostics is [{ Code: "GV2127" }],
            "A dormant forward call lost its inference requirement");

        foreach (bool inferred in new[] { true, false })
        {
            var source = new SourceText("namespace Picks;" + Identity +
                "public int Choose(int n){return Id" + (inferred ? "" : "<int>") + "(Recover(n,0));}", "Picks.gv");
            var wire = GiveModule.Create("Picks", [source]).Write();
            var pin = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
            Check(pin.UsesInferredCalls == inferred && pin.Write().SequenceEqual(wire),
                "The module inferred a different source requirement after reopening");
            var app = Parse("import Picks;" + Return("Choose(n)"));
            Execute(new GivePackage([app.SourceText, source]).Model, 7);
            Execute(new GiveCompilation([app], [pin]), 7);
        }

        const string tools = "static class Tools{int Copy(int m){return m;}}";
        foreach (var (extra, producer) in new[]
        {
            (Row, "Row(n).value"), (Row, "Row(n).Get()"), (tools, "Tools.Copy(n)"),
            ("", "Recover(n,1)"), ("", "Attempt(n).value"), ("", "Optional(true,n).value"),
            (Step, "Fold(n,0,Step)"), (Handlers, "Resolve(Optional(true,n),Echo,Empty)"),
            (Row, "if(n>0){Row(n).Get()}else{1/(n-n)}"), (Row, "Append(Row[](),Row(n))[0].Get()")
        })
        {
            Compare(Identity + extra + Return($"Id@({producer})"));
            Compare(Wrap + extra + Return($"Wrap@((({producer}))).value"));
            Compare(One + extra + Main + $"{{var result={producer};return One@(result)[0];}}");
        }
        Compare(Identity + Main + " requires(Id@(n)>0){return n;}");
        Compare(Identity + Main + " ensures(Id@(result)==n){return n;}");
        Compare(Identity + "static class Tools{int Echo(int m){return Id@(m);}}" + Return("Tools.Echo(n)"));
        Compare(Identity + "record Item{int v;operation int Read(){return Id@(self.v);}}" + Return("Item(n).Read()"));
        Compare(Identity + Main + "{var f=(int m)=>Id@(m);return f(n);}");
        Compare(Identity + Main + "{var f=(int m)=>{return Id@(n+m);};return f(0);}");
        Compare(Identity + Main + "{var f=(int m)=>m;return Id@(f(n));}");
        Compare(Wrap + Main + "{var f=(int m)=>m;return Wrap@(f(n)).value;}");
        const string cost = "record Cost{int v;public static Cost operator +(Cost a,Cost b){return Cost(a.v+b.v);}}";
        Compare(Identity + cost + Return("Id@(Cost(n)+Cost(0)).v"), "Cost");
        Compare(Wrap + cost + Return("Wrap@(Cost(n)+Cost(0)).value.v"), "Cost");

        foreach (var (type, value) in new[] { ("long", "n"), ("byte", "7"), ("bit", "1") })
        {
            string decl = $"private T Choose<T>(T x,{type} tag){{return x;}}";
            Compare(Row + decl + Return($"Choose@(Row(n).Get(),{value})"));
        }
        Refuse("private T Choose<T>(T x,byte tag){return x;}" + Return("Choose(n,n)"), "GV2084", "Choose");
        Refuse("private T Same<T>(T x,T y){return x;}" + Row + Return("Same(Row(n).Get(),1L)"), "GV2084", "Same");
        Refuse(Wrap + Row + Return("Wrap(Row(n).Missing()).value"), "GV2011", "Missing");
        Refuse(Wrap + Row + Return("Wrap(Row(n).Get()).missing"), "MS5100", "missing");
        Refuse(Wrap + Row + Return("Wrap(Row(n).Get()).value.bad"), "MS5100", "bad");
    }

    private static void LayoutDependencies()
    {
        const string helpers = Identity + Wrap + One + Pair + Row;
        foreach (var (type, value, access) in new[]
        {
            ("Box<int>", "Box<int>(n)", ".value"),
            ("Box<Box<int>>", "Box<Box<int>>(Box<int>(n))", ".value.value"),
            ("Pair<int,int>", "Pair<int,int>(n,0)", ".left"),
            ("Box<Pair<int,int>>", "Box<Pair<int,int>>(Pair<int,int>(0,n))", ".value.right"),
            ("Pair<Box<int>,int>", "Pair<Box<int>,int>(Box<int>(n),0)", ".left.value"),
            ("Pair<Pair<int,int>,int>", "Pair<Pair<int,int>,int>(Pair<int,int>(0,n),0)", ".left.right")
        })
        {
            Compare(helpers + Return($"Id@({value}){access}"), type);
            Compare(helpers + Main + $"{{{type} x={value};return Id@(((x))){access};}}", type);
        }
        Compare(helpers + Return("Wrap@(Wrap(Row(n).Get())).value.value"), "Box<int>");
        Compare(helpers + Return("One@(Wrap(Wrap(Row(n).Get())))[0].value.value"), "Box<Box<int>>");
        Compare(helpers + "private Pair<A,B> Make<A,B>(A a,B b){return Pair<A,B>(a,b);}" +
            Return("Make@(Row(n).Get(),true).left"), "int,bool");
        Run(Return("Wrap(Row(n).Get()).value") + helpers);
        Run(helpers + "private Box<int> Unused(int x){return Wrap(x);}" + Return("Wrap(Row(n).Get()).value"));
        Run(helpers + Return("One(Wrap(Row(n).Get()))[0].value+Wrap(Recover(n,0)).value"), 14);
        Refuse(helpers + "private record Other<T>{T value;}private T Pick<T>(T a,T b){return a;}" +
            Return("Pick(Wrap(n),Other<int>(n)).value"), "GV2084", "Pick");

        var app = Parse("import Units;" + Wrap + Return("(int)Wrap(Reading(n).Get()).value"));
        SyntaxTree Library(string type) => Parse("public record Reading{int value;operation " + type +
            " Get(){return self.value;}}", "Units.gv", "Units");
        var original = Library("int");
        var changed = Library("long");
        var first = new GiveCompilation([app, original]);
        var warm = new GiveCompilation([changed, app], previous: first);
        var cold = new GiveCompilation([app, changed]);
        var bytes = GiveModule.Create("Units", [changed.SourceText]).Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var sealedCall = new GiveCompilation([app], [pin]);
        var use = app.Root.DescendantNodes().OfType<InvocationSyntax>().Single(c => c.Name.Text == "Wrap");
        foreach (var compilation in new[] { warm, cold, sealedCall, first })
        {
            Execute(compilation, 7);
            string expected = compilation == first ? "int" : "long";
            Check(compilation.GetSemanticModel(app).GetCall(use)?.Binding.TypeArgument == expected,
                "Reused stale result after changing an imported operation");
        }
        Check(warm.Model!.Write().SequenceEqual(cold.Model!.Write()), "Warm and cold layouts diverged");
    }
}
