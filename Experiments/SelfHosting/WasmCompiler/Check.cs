// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Targets;

// Only the test driver uses the C# compiler to compile the input examples.
// File mode passes the caller's original text to the Give entry, then writes
// the returned bytes unmodified. No reference frontend supplies it with facts.
static partial class Check
{
    static string? comparison;
    static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    static EntryRunner Runner(EntryPackage package, string name)
    {
        // Revalidate accepts at most 1,023 dependencies on a managed link.
        // Keep the original package for every browser backend and compare
        // its output with a separately verified, compact managed closure.
        if (package.Analyze(name).Dependencies.Length > 1023)
            package = ManagedClosure(package);
        return new(package.Link([name], [])[name], (_, _) => throw new InvalidOperationException("Unexpected host call"));
    }

    static EntryPackage ManagedClosure(EntryPackage package)
    {
        var plans = package.Definitions.ToDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
        var calls = from d in package.Definitions
                    from s in d.Plan.Steps
                    let target = EntryRegistry.DefinitionTarget(s.Activity.Name)
                    where target != null
                    group (d.Name, s.Activity) by target;
        // Only inline a private, single-use ordinary call. Leave iteration
        // edges, observations, explicit ordering and host authority intact.
        foreach (var group in calls.OrderBy(g => plans[g.Key].Steps.Length))
        {
            if (group.Count() != 1 || package.Exports.Contains(group.Key)) continue;
            var (owner, site) = group.Single();
            if (site.Name != "call." + group.Key || !plans.TryGetValue(owner, out var outer)) continue;
            var inner = plans[group.Key];
            if (outer.Steps.Length + inner.Steps.Length - site.Inputs.Length - 1 > Plan.MaxActivities ||
                inner.Roots.Length != 1 || !Simple(inner) || !Simple(outer)) continue;
            List<Activity> result = [];
            int[] slots = new int[outer.Steps.Length + 1];
            foreach (var step in outer.Steps)
            {
                var op = step.Activity;
                if (op.Name != site.Name) slots[op.Id] = Emit(op, slots, []);
                else
                {
                    int[] local = new int[inner.Steps.Length + 1];
                    int[] guards = [.. op.Guards.Select(g => Map(slots, g))];
                    foreach (var child in inner.Steps)
                    {
                        var a = child.Activity;
                        local[a.Id] = a.Form == Form.Argument ? slots[op.Inputs[a.Literal!.Value]] : Emit(a, local, guards);
                    }
                    slots[op.Id] = local[inner.Result];
                }
            }
            plans[owner] = Plan.Create([.. result], slots[outer.Result]);
            plans.Remove(group.Key);

            static int Map(int[] ids, int guard) => Math.Sign(guard) * ids[Math.Abs(guard)];
            int Emit(Activity op, int[] ids, int[] prefix)
            {
                result.Add(op with { Id = result.Count + 1, Inputs = [.. op.Inputs.Select(i => ids[i])],
                    Guards = [.. prefix, .. op.Guards.Select(g => Map(ids, g))] });
                return result.Count;
            }
        }
        return new([.. plans.Select(p => new NamedPlan(p.Key, p.Value))], package.Exports,
            null, package.Library, [.. package.RecordResults.Values]);

        static bool Simple(Plan plan) => plan.Steps.All(s => s.Activity is { Effect: Effect.Pure, After.IsEmpty: true } a &&
            !EntryRegistry.IsObservation(a.Name) && !a.Name.StartsWith("host.", StringComparison.Ordinal));
    }

    static EntryPackage Build(string root, string adapter, params string[] entries)
    {
        string home = Path.Combine(root, "Experiments/SelfHosting");
        string here = Path.Combine(home, "WasmCompiler");
        List<SourceText> sources = [];
        void Add(string path) => sources.Add(new(File.ReadAllText(path), path));
        if (adapter != "DigitProbe")
        {
            Add(Path.Combine(root, "examples/collections/Stack.gv"));
            Add(Path.Combine(root, "Experiments/TypesBcl/ScalarText/Positions.gv"));
            foreach (var stem in new[] { "Lexer", "Assemble", "Parser" }) Add(Path.Combine(home, stem + ".gv"));
        }
        if (adapter != "TreeProbe") Add(Path.Combine(here, "Digit.gv"));
        if (adapter is "Browser" or "SizeProbe")
        {
            Add(Path.Combine(here, "Wasm.gv"));
            Add(Path.Combine(here, "Compiler.gv"));
        }
        Add(Path.Combine(here, adapter + ".gv"));
        return new GivePackage([.. sources], entries: [.. entries]).Model;
    }

    static EntryPackage Reference(string source, string entry = "Sample.main") =>
        new GivePackage([new SourceText(source, "Sample.gv")], entries: [entry]).Model;

    static int Main(string[] args)
    {
        try
        {
            if (args is ["--comparison", "StandardLibrary" or "Generics" or "Records", ..])
            {
                comparison = args[1];
                args = args[2..];
            }
            if (args is [var root, var work, var file])
            {
                string source = File.ReadAllText(file, new System.Text.UTF8Encoding(false, true));
                var package = Build(root, "Browser", "Browser.main", "Playground.ErrorOffset");
                var bytes = (byte[])Runner(package, "Browser.main").Run([source]);
                if (bytes.Length == 0)
                {
                    int offset = (int)Runner(package, "Playground.ErrorOffset").Run([source]);
                    throw new InvalidDataException($"{file}: invalid or unsupported Give at UTF-16 offset {offset}.");
                }
                File.WriteAllBytes(Path.Combine(work, "output.wasm"), bytes);
            }
            else if (args is [var checkout, var folder])
            {
                Compare(checkout, folder);
                ProbeBackends(checkout, folder);
            }
            else throw new ArgumentException("Run check.ps1 with both -Source and -OutFile, or neither.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    const string Header = "namespace Sample; ";
    static readonly int[] Edges = [int.MinValue, -8193, -65, -64, -7, -1, 0, 1, 7, 63, 64, 8192, int.MaxValue];

    sealed record Example(string Id, string Source, int[][] Arguments, string Entry = "Sample.main");
    sealed record Observation(string File, int[] Arguments, int Status, int Expected);

    static Example Unary(string id, string expression) =>
        new(id, Header + "public int main(int x){return " + expression + ";}", Edges.Select(x => new[] { x }).ToArray());

    static IEnumerable<Example> Modules(string root)
    {
        yield return new("operation-fares", File.ReadAllText(Path.Combine(root, "examples/learn/Fares.gv")),
            [[0], [1], [4], [5], [7], [int.MaxValue]], "Tickets.main");
        int[][] quotients = [[-2], [0], [1], [4]];
        yield return Sample("optional-scoped", "public int main(int n){var o=Optional(n!=0,36/n);var read=()=>o.value;return read();}", quotients);
        yield return Sample("optional-body", "public int main(int n){var read=(int x)=>Optional(x!=0,36/x).value;return read(n);}", quotients);
        yield return Sample("lambda-snapshot", "public int main(int n){var x=n;var before=()=>x;x=9;return before()*10+x;}");
        yield return Sample("lambda-nested-call", "public int main(int n){var sub=(int x,int y)=>x-y;return sub(n,sub(4,n));}");
        yield return new("qualified-text", """
            namespace Give.Text;
            public int main(int n) { return CodePointAt("a🎸b", n); }
            """, [[-1], [0], [1], [2], [3]], "Give.Text.main");
        yield return new("qualified-forward", """
            /*📦*/ namespace Store /* region */ . _West2 . Labels;
            public int main(int n) { return Price(Item(n)); }
            internal int Price(Item item) { return AddTax(item.amount); }
            private int AddTax(int amount) { return amount + 7; }
            internal record Item { int amount; }
            """, [[-7], [11], [int.MaxValue]], "Store._West2.Labels.main");

        // Submit the library file verbatim with a caller in the same unit.
        // No imports are resolved by the test harness or the browser.
        var search = File.ReadAllText(Path.Combine(root, "Experiments/TypesBcl/Characters/Search.gv"));
        yield return new("library-search", search + """

            public int main(int n) {
                var key = if (n < 0) { 'x' } else { '🎸' };
                return IndexOf("🎻ab🎸",key);
            }
            """, [[-1], [0]], "Give.Characters.main");
    }

    static string RecordChain(int levels, bool pair)
    {
        var source = new System.Text.StringBuilder();
        for (var i = 0; i < levels; i++)
        {
            var inner = i == 0 ? "int" : $"R{i - 1}";
            source.Append($"record R{i}{{{inner} x;");
            if (pair) source.Append($"{inner} y;");
            source.Append("} ");
        }
        return source.Append("public int main(int n){return n;}").ToString();
    }

    static Example Sample(string id, string body, int[][]? inputs = null) =>
        new(id, Header + body, inputs ?? [[-2], [0], [1], [2], [3], [5], [9]]);

    static IEnumerable<Example> Outcomes()
    {
        yield return Sample("operation-generic", "private T Id<T>(T x){return x;} private record Token{int end;operation int Width(){return self.end-2;}} public int main(int n){return Id(Token(n).Width());}");
        yield return Sample("operation-local", "record Span{int start;operation int Width(int scale){return (self.end-self.start)*scale;} int end;} public int main(int n){var s=Span(2,n);return s.Width(3);}");
        yield return Sample("outcome-presence", "public int main(int n){var x=Optional(n>0,8/n);return x.hasValue;}");
        yield return Sample("outcome-value", "public int main(int n){var x=Optional(n>0,8/n);return x.value;}");
        yield return Sample("outcome-integer-test", "public int main(int n){var x=Optional(n,8/n);return x.value;}");
        yield return Sample("outcome-dormant", "public int main(int n){return Optional(n>0,1/0).hasValue;}");
        yield return Sample("outcome-predicate", "public int main(int n){return if(Optional(n>0,n).hasValue){1}else{0};}");
        yield return Sample("outcome-ok", "public int main(int n){var x=Attempt(8/n);return x.ok;}");
        yield return Sample("outcome-error", "public int main(int n){var x=Attempt(8/n);return x.error;}");
        yield return Sample("outcome-default", "public int main(int n){var x=Attempt(8/n);return x.value;}");
        yield return Sample("outcome-overflow", "public int main(int n){return Attempt(2147483647+n).error;}");
        yield return Sample("outcome-bounds", "public int main(int n){return Attempt(\"ab\"[n]).error;}");
        yield return Sample("outcome-fallback", "public int main(int n){return Recover(8/n,7);}");
        yield return Sample("outcome-require", "public int main(int n){return Require(n>0,n);}");
        yield return Sample("outcome-recovered-contract", "public int main(int n){return Recover(Require(n>0,n),-7);}");
        yield return Sample("outcome-captured-contract", "public int main(int n){return Attempt(Require(n>0,n)).error;}");
        yield return Sample("outcome-lazy-fallback", "public int main(int n){return Recover(8/n,1/0);}");
        yield return Sample("outcome-parameter", "int Unwrap(IntOption x){return if(x.hasValue){x.value}else{7};} public int main(int n){return Unwrap(Optional(n>0,8/n));}");
        yield return Sample("outcome-return", "IntOption Get(int n){return Optional(n>0,8/n);} public int main(int n){return Get(n).value;}");
        yield return Sample("outcome-text", "public int main(int n){return Length(Optional(n>0,\"ab\").value);}");
        yield return Sample("outcome-recovered-text", "public int main(int n){return Length(Recover(Require(n>0,\"ab\"),\"👋!\"));}");
        yield return Sample("outcome-bool-presence", "public int main(int n){return Optional(true,false).hasValue;}");
        yield return Sample("outcome-failed-test", "public int main(int n){return Optional(1/n>0,8).value;}");
        yield return Sample("outcome-integer-require", "public int main(int n){return Require(n,n);}");
        yield return Sample("outcome-overflow-default", "public int main(int n){return Attempt(2147483647+n).value;}");
        yield return Sample("outcome-bool-default", "public int main(int n){return if(Optional(n>0,true).value){20}else{30};}");
        yield return Sample("outcome-predicate-failure", "public int main(int n){return Attempt(1/n>0).error;}");
        yield return Sample("outcome-bool-attempt", "public int main(int n){return if(Attempt(1/n>0).value){9}else{7};}");
        yield return Sample("outcome-result-length", "public int main(int n){return Length(Attempt(Require(n>0,\"test\")).value);}");
        yield return Sample("outcome-result-text", "public int main(int n){return Attempt(Require(n>0,\"abc\")).error;}");
        yield return Sample("outcome-unicode-index", "public int main(int n){return Attempt((int)\"🎸\"[n]).error;}");
        yield return Sample("outcome-char-default", "public int main(int n){return (int)Optional(n>0,'x').value;}");
        yield return Sample("outcome-required-char", "public int main(int n){return (int)Require(n>0,'x');}");
        yield return Sample("outcome-required-bool", "public int main(int n){return if(Require(n>0,n>1)){1}else{2};}");
        yield return Sample("outcome-recovered-bool", "public int main(int n){return if(Recover(1/n>0,true)){1}else{0};}");
        yield return Sample("outcome-guard-precedence", "public int main(int n){return Attempt(Require(n,1/0)).error;}");
        yield return Sample("outcome-guard-error", "public int main(int n){return Attempt(Require(1/n>0,8/n)).error;}");
        yield return Sample("outcome-test-value", "public int main(int n){return Attempt(Optional(1/n>0,8/n).value).error;}");
        yield return Sample("outcome-test-presence", "public int main(int n){return Attempt(Optional(1/n>0,8/n).hasValue).error;}");
        yield return Sample("outcome-unread", "public int main(int n){return Optional(n,1/0).hasValue;}");
        yield return Sample("outcome-demanded", "public int main(int n){return Optional(n,1/0).value;}");
        yield return Sample("outcome-payload-error", "public int main(int n){return Attempt(Optional(n,1/0).value).error;}");
        yield return Sample("outcome-remainder", "public int main(int n){return Attempt(8%n).error;}");
        yield return Sample("outcome-default-success", "public int main(int n){return Recover(Attempt(1/n).value,3);}");
        yield return Sample("outcome-fallback-error", "public int main(int n){return Recover(1/0,8/n);}");
        yield return Sample("outcome-payload-contract", "public int main(int n){return Require(n,1/0);}");
        yield return Sample("outcome-shift", "public int main(int n){return Attempt(1<<n).error;}");
        yield return Sample("outcome-composition", "public int main(int n){return Attempt(1/(n-1)).value+Attempt(1/n).error;}");
        yield return Sample("outcome-char-attempt", "public int main(int n){return (int)Attempt(\"ab\"[n]).value;}");
        yield return Sample("outcome-presence-fault", "public int main(int n){return Optional(1/0,7).hasValue;}");
        yield return Sample("outcome-record-ok", "record R{int x;int y;} public int main(int n){return Attempt(R(1/n,1)).ok;}");
        yield return Sample("outcome-record-test", "record R{int x;int y;} public int main(int n){return Require(n,R(1/n,1)).y;}");
        yield return Sample("outcome-record-fallback", "record R{int x;int y;} public int main(int n){return Recover(R(1/n,1),R(8,3)).y;}");
        yield return Sample("outcome-empty-option", "public int main(int n){return if(Optional(n,\"a\").value==\"\"){1}else{n};}");
        yield return Sample("outcome-empty-result", "public int main(int n){return if(Attempt(Require(n,\"x\")).value==\"\"){1}else{n};}");
        yield return Sample("outcome-char-option-port", "CharOption Get(int n){return Optional(n,'x');} public int main(int n){return (int)Get(n).value;}");
        yield return Sample("outcome-char-result-port", "CharResult Get(int n){return Attempt(\"hi\"[n]);} public int main(int n){return (int)Get(n).value;}");
        yield return Sample("outcome-mask", "record R{int a;int b;} public int main(int n){return Attempt(R(8/n,5)).value.b;}");
        yield return Sample("outcome-field-failure", "record R{int a;int b;} public int main(int n){return Attempt(R(8/n,2147483647+n)).error;}");
        yield return Sample("outcome-left-first", "record R{int a;int b;} public int main(int n){return Attempt(R(1/0,2147483647+1)).error;}");
        yield return Sample("outcome-right-last", "record R{int a;int b;} public int main(int n){return Attempt(R(2147483647+1,1/0)).error;}");
        yield return Sample("outcome-sibling-mask", "record R{int a;int b;} public int main(int n){return Attempt(R(n,1/0)).value.a;}");
        yield return Sample("outcome-result-port", "record R{int a;int b;} RResult Get(int n){return Attempt(R(1/n,n));} public int main(int n){return Get(n).value.b;}");
        yield return Sample("outcome-result-error-port", "record R{int a;int b;} RResult Get(int n){return Attempt(R(1/n,n));} public int main(int n){return Get(n).error;}");
        yield return Sample("outcome-whole-record", "record R{int a;int b;} public int main(int n){return Recover(R(n,1/0),R(4,5)).a;}");
        yield return Sample("outcome-fallback-gate", "record R{int a;int b;} public int main(int n){return Recover(R(n,1/n),R(1/n,7)).b;}");
        yield return Sample("outcome-require-lazy", "record R{int a;int b;} public int main(int n){return Require(true,R(1/n,6)).b;}");
        yield return Sample("outcome-nested-mask", "record Row{int a;int b;} record R{Row r;int c;} public int main(int n){return Attempt(R(Row(n,1/n),5)).value.c;}");
        yield return Sample("outcome-record-contract", "record R{int a;int b;} public int main(int n){return Attempt(Require(n>0,R(1/n,6))).error;}");
        yield return Sample("outcome-nested-recover", "record R{int a;int b;} public int main(int n){return Attempt(Recover(R(n,1/n),R(8,1))).value.b;}");
        yield return Sample("outcome-result-return", "IntResult Get(int n){return Attempt(1/n);} public int main(int n){return Get(n).error;}");
        yield return Sample("outcome-result-parameter", "int Get(IntResult r){return r.value+r.error;} public int main(int n){return Get(Attempt(1/n));}");
        yield return Sample("outcome-shadow-record", "record CharOption{int n;} public int main(int n){return CharOption(n).n;}");
        yield return Sample("outcome-shadow-helper", "int CharOption(int n){return n;} public int main(int n){return CharOption(n);}");
        yield return Sample("outcome-shadow-local", "public int main(int n){var CharOption=n;return CharOption;}");
        yield return Sample("outcome-generic-payload", "record Box<T>{T x;} public int main(int n){return Attempt(Box<int>(n)).value.x;}");
        yield return Sample("outcome-generic-error", "record Box<T>{T x;} public int main(int n){return Attempt(Box<int>(1/n)).error;}");
        yield return Sample("outcome-generic-distinct", "record Box<T>{T x;} public int main(int n){return Attempt(Box<int>(1/n)).ok+Attempt(Box<bool>(n>0)).error;}");
        yield return Sample("outcome-generic-recover", "record Box<T>{T x;} public int main(int n){return Recover(Box<int>(1/n),Box<int>(3)).x;}");
        yield return Sample("outcome-require-failed-test", "public int main(int n){return Require(1/0,n);}");
        yield return Sample("outcome-fallback-contract", "public int main(int n){return Recover(Require(n,5),Require(n>0,8));}");
        yield return Sample("outcome-recovered-char", "public int main(int n){return (int)Recover(\"x\"[n],'a');}");
        yield return Sample("outcome-text-default", "public int main(int n){return Length(Attempt(Require(n>0,\"🎸\")).value);}");
        yield return Sample("outcome-option-choice", "IntOption F(int n){return if(n>0){Optional(true,n)}else{Optional(false,n)};} public int main(int n){return F(n).value;}");
        yield return Sample("outcome-option-assign", "public int main(int n){var x=Optional(n,n);x=Optional(n>0,8/n);return x.value;}");
        yield return Sample("outcome-skip-payload", "public int main(int n){return Attempt(Require(false,8/n)).error;}");
        yield return Sample("outcome-sum", "public int main(int n){return Optional(1,n).value+Recover(1/n,123);}");
        yield return Sample("outcome-int-port", "IntResult F(int x){return Attempt(x);} public int main(int n){return F(n).value;}");
        yield return Sample("outcome-text-port", "TextResult Get(int n){return Attempt(Require(n>0,\"🎸\"));} public int main(int n){var v=Get(n);return v.error+Length(v.value);}");
        yield return Sample("outcome-bool-port", "BoolResult Get(int n){return Attempt(1/n>0);} public int main(int n){return if(Get(n).value){1}else{0};}");
        yield return Sample("outcome-bool-option-port", "BoolOption M(int n){return Optional(n,n>0);} public int main(int n){return M(n).hasValue;}");
        yield return Sample("outcome-text-option-port", "TextOption Get(int n){return Optional(n,\"🎸\");} public int main(int n){return Length(Get(n).value);}");
        yield return Sample("outcome-record-guard", "record R{int a;int b;} public int main(int n){var y=Attempt(R(n,1/n));return if(y.ok){y.value.a}else{y.error};}");
        yield return Sample("outcome-fallback-failure", "record R{int a;int b;} public int main(int n){return Recover(R(n,1/n),R(7,1/0)).a;}");
        yield return Sample("outcome-overflow-recover", "public int main(int n){return Recover(2147483647+n,42);}");
        yield return Sample("outcome-divide-default", "public int main(int n){return Attempt(1/0).value;}");
    }

    static IEnumerable<Example> Collections()
    {
        yield return Sample("array-empty", "public int main(int n){return Count(int[]());}");
        yield return Sample("array-empty-index", "public int main(int n){var a=int[]();return a[n];}");
        yield return Sample("array-first", "public int main(int n){var a=Append(int[](),n);return a[0];}");
        yield return Sample("array-bounds", "public int main(int n){var a=Append(int[](),n);return a[n];}");
        yield return Sample("array-last", "public int main(int n){var a=Append(int[](),n);return a[^1];}");
        yield return Sample("array-relative", "public int main(int n){var a=Append(int[](),n);return a[^n];}");
        yield return Sample("array-zero-distance", "public int main(int n){var a=Append(int[](),n);return a[^0];}");
        yield return Sample("array-snapshot", "public int main(int n){var a=Append(int[](),n);var b=ReplaceAt(a,0,n+3);return a[0]+b[0];}");
        yield return Sample("array-replacement-bound", "public int main(int n){var a=Append(int[](),n);var b=ReplaceAt(a,n,n+3);return Count(b);}");
        yield return Sample("array-scalar-count", "public int main(int n){var a=Append(int[](),1/n);return Count(a);}");
        yield return Sample("array-scalar-dead", "public int main(int n){var a=Append(int[](),1/n);return 42;}");
        yield return Sample("array-prior-value", "public int main(int n){var a=Append(int[](),7);a=Append(a,1/n);return a[0];}");
        yield return Sample("array-later-value", "public int main(int n){var a=Append(int[](),1/n);a=Append(a,7);return a[1];}");
        yield return Sample("array-failed-replace", "public int main(int n){var a=Append(int[](),1/n);a=ReplaceAt(a,0,7);return a[0];}");
        yield return Sample("array-item-before-bounds", "public int main(int n){var a=Append(int[](),7);a=ReplaceAt(a,n,1/0);return a[0];}");
        yield return Sample("array-first-error", "public int main(int n){return Attempt(Append(int[](),1/n)[5]).error;}");
        yield return Sample("array-grow", "public int main(int n){var a=int[]();for(var i=0;i<n;i++){a=Append(a,i);}return Count(a);}");
        yield return Sample("array-foreach", "public int main(int n){var a=Append(int[](),n);var x=0;foreach(var k in a){x+=k;}return x;}");
        yield return Sample("array-snapshot-loop", "public int main(int n){var a=Append(int[](),n);foreach(var k in a){a=Append(a,k+1);}return Count(a);}");
        yield return Sample("array-ports", "int[] Make(int n){return Append(int[](),n);} int Get(int[] v){return v[0];} public int main(int n){return Get(Make(n));}");
        yield return Sample("array-annotated", "public int main(int n){int[] a=int[]();a=Append(a,n);return a[0];}");
        yield return Sample("array-bool", "public int main(int n){var a=Append(bool[](),n>0);return if(a[0]){1}else{0};}");
        yield return Sample("array-text", "public int main(int n){var a=Append(string[](),\"🎸\");return Length(a[0]);}");
        yield return Sample("array-char", "public int main(int n){var a=Append(char[](),'Z');return (int)a[0];}");
        yield return Sample("array-row", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return a[0].x;}");
        yield return Sample("array-row-validator", "record Row{int x;requires Valid;} bool Valid(int x){return x>0;} public int main(int n){var a=Row[]();return Row(n).x;}");
        yield return Sample("array-row-count", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return Count(a);}");
        yield return Sample("array-row-fault", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return a[0].y;}");
        yield return Sample("array-field", "record R{int[] a;} public int main(int n){return R(Append(int[](),n)).a[0];}");
        yield return Sample("array-empty-replace", "public int main(int n){return ReplaceAt(int[](),0,1)[0];}");
        yield return Sample("array-empty-write", "public int main(int n){var a=int[]();return Count(ReplaceAt(a,0,n));}");
        yield return Sample("array-typed-loop", "public int main(int n){var a=Append(int[](),n);var b=0;foreach(int x in a){b=x;}return b;}");
        yield return Sample("array-attempt", "public int main(int n){var a=int[]();return Attempt(a).ok;}");
        yield return Sample("array-require", "public int main(int n){var a=int[]();return Count(Require(true,a));}");
        yield return Sample("array-recover", "public int main(int n){var a=int[]();return Count(Recover(a,a));}");
        yield return Sample("array-text-alias", "public int main(int n){var a=Append(text[](),\"a\");return Length(a[0]);}");
        yield return Sample("array-text-last", "public int main(int n){var a=Append(int[](),n);return (int)\"hi\"[^1];}");
        yield return Sample("array-append-helper", "int Append(int a,int b){return a+b;} public int main(int n){return Append(n,7);}");
        yield return Sample("array-replace-helper", "int ReplaceAt(int a,int b,int c){return a+b+c;} public int main(int n){return ReplaceAt(n,7,2);}");
        yield return Sample("array-append-local", "public int main(int n){var Append=n;return Count(Append(int[](),n));}");
        yield return Sample("array-count-error", "public int main(int n){var a=Append(int[](),1/n);return Attempt(Count(a)).error;}");
        yield return Sample("array-attempt-error", "public int main(int n){var a=Append(int[](),1/n);return Attempt(a).error;}");
        yield return Sample("array-attempt-value", "public int main(int n){var a=Append(int[](),1/n);return Count(Attempt(a).value);}");
        yield return Sample("array-fallback", "public int main(int n){var a=Append(int[](),1/n);return Count(Recover(a,int[]()));}");
        yield return Sample("array-checked", "public int main(int n){var a=Append(int[](),n);return Count(Require(n>0,a));}");
        yield return Sample("array-alias", "public int main(int n){var a=Append(int[](),n);var b=Append(a,n*2);return a[0]+b[^1];}");
        yield return Sample("array-fold", "public int main(int n){var a=int[]();for(var i=0;i<n;i++){a=Append(a,i);}var total=0;foreach(var v in a){total+=v;}return total;}");
        yield return Sample("array-snapshot-append", "public int main(int n){var a=Append(Append(int[](),n),-1);var sum=0;foreach(var x in a){a=Append(a,x);sum+=x;}return sum+Count(a);}");
        yield return Sample("array-transfers", "public int main(int n){var a=Append(Append(int[](),n),-1);var sum=0;foreach(var x in a){if(x<0){continue;}if(x==0){break;}sum+=x;}return sum;}");
        yield return Sample("array-select", "public int main(int n){var x=Append(int[](),n);var y=Append(int[](),2);return (if(n>0){x}else{y})[0];}");
        yield return Sample("array-newest", "public int main(int n){var a=Append(Append(int[](),n),1);return ReplaceAt(a,1,n+4)[^1];}");
        yield return Sample("array-far", "public int main(int n){var a=Append(Append(int[](),n),1);return a[^2147483647];}");
        yield return Sample("array-minimum", "public int main(int n){var a=Append(Append(int[](),n),1);return a[^-2147483648];}");
        yield return Sample("array-text-distance", "public int main(int n){return (int)\"a🎸b\"[^n];}");
        yield return Sample("array-record-port", "record R{int[] values;int bias;} int Total(R r){return Count(r.values)+r.bias+r.values[0];} public int main(int n){return Total(R(Append(int[](),n),4));}");
        yield return Sample("array-multiple-strings", "public int main(int n){var a=Append(string[](),\"x\");a=Append(a,\"🎸\");return Length(a[n]);}");
        yield return Sample("array-char-loop", "public int main(int n){var a=Append(char[](),'x');var v=0;foreach(var t in a){v+=(int)t;}return v;}");
        yield return Sample("array-bool-last", "public int main(int n){var a=Append(bool[](),n==0);return if(a[^1]){42}else{3};}");
        yield return Sample("array-loop-result", "public int main(int n){var a=int[]();for(var i=0;i<n;i++){a=Append(a,i*2);}return if(Count(a)>0){a[^1]}else{0};}");
        yield return Sample("array-index-first", "public int main(int n){return Attempt(ReplaceAt(Append(int[](),n),1/n,2147483647+n)[0]).error;}");
        yield return Sample("array-array-first", "public int main(int n){return Attempt(ReplaceAt(Append(int[](),1/n),1/0,2147483647+n)[0]).error;}");
        yield return Sample("array-count-fault", "public int main(int n){return Count(Append(int[](),1/n));}");
        yield return Sample("array-closed-local", "public int main(int n){int[] a=Append(int[](),n);return a[^1];}");
        yield return Sample("array-indexed-error", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return Attempt(a[n].y).error;}");
        yield return Sample("array-row-before-field", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return Attempt(a[2].y).error;}");
        yield return Sample("array-row-before-load", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return Attempt(a[2].x).error;}");
        yield return Sample("array-earlier-column", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(1,2));a=Append(a,R(n,1/n));return a[0].y;}");
        yield return Sample("array-other-column", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(1,2));a=Append(a,R(n,1/n));return a[0].x;}");
        yield return Sample("array-replaced-column", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));a=ReplaceAt(a,0,R(1,42));return a[0].y;}");
        yield return Sample("array-replace-count", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));a=ReplaceAt(a,0,R(1,42));return Count(a);}");
        yield return Sample("array-replace-before-lazy", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return Attempt(Count(ReplaceAt(a,2,R(1/0,4)))).error;}");
        yield return Sample("array-replacement-first", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return Attempt(ReplaceAt(a,2,R(1/0,4))[0].x).error;}");
        yield return Sample("array-row-count-check", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return Attempt(Count(Append(a,a[2]))).error;}");
        yield return Sample("array-bound-row", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));var x=a[2];return Attempt(Count(Append(a,x))).error;}");
        yield return Sample("array-require-element", "record R{int x;int y;} public int main(int n){var a=Append(R[](),Require(n>0,R(1,2)));return Attempt(Count(a)).error;}");
        yield return Sample("array-attempt-element", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return Attempt(a).error;}");
        yield return Sample("array-row-loop", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));var total=0;foreach(var r in a){total+=r.x;}return total;}");
        yield return Sample("array-loop-fault", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));var total=0;foreach(var r in a){total+=r.y;}return total;}");
        yield return Sample("array-copied-row", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,1/n));return Count(Append(a,a[0]));}");
        yield return Sample("array-nested-projection", "record Inner{int x;int y;} record Outer{Inner p;int z;} public int main(int n){var a=Append(Outer[](),Outer(Inner(n,1/n),3));return a[^1].p.x;}");
        yield return Sample("array-generic-row", "record Box<T>{T value;} public int main(int n){var a=Append(Box<int>[](),Box<int>(n));return a[0].value;}");
        yield return Sample("array-column-field", "record R{int[] x;int i;} public int main(int n){var a=Append(R[](),R(Append(int[](),n),3));return a[0].x[0];}");
        yield return Sample("array-row-return", "record R{int x;int y;} R[] Make(int x){return Append(R[](),R(x,1/x));} public int main(int n){return Make(n)[0].x;}");
        yield return Sample("array-replace-row", "record R{int x;int y;} public int main(int n){var a=Append(R[](),R(n,2));return Count(ReplaceAt(a,n,R(2,4)));}");
        yield return Sample("array-nested-storage", "record R{int[] list;} public int main(int n){return Count(Append(R[](),R(int[]())));}");
        yield return Sample("array-bad-source", "public int main(int n){return Attempt(Append(int[](),1/0)[2147483647+1]).error;}");
        yield return Sample("array-bad-source-bounds", "public int main(int n){return Attempt(Append(int[](),1/0)[-1]).error;}");
        yield return Sample("array-empty-product", "record R{int n;} public int main(int n){return Count(R[]());}");
        yield return Sample("array-constructed", "record R<T>{T n;} public int main(int n){return Count(R<int>[]());}");
        yield return Sample("array-empty-text", "public int main(int n){return Count(string[]());}");
        yield return Sample("array-page", "public int main(){var v=int[]();for(var i=0;i<4097;i++){v=Append(v,i);}return v[0]+v[^1]+Count(v);}", [[]]);
        yield return Sample("array-updated-page", "public int main(){var a=Append(string[](),\"🎸\");for(var i=0;i<4097;i++){a=ReplaceAt(a,0,\"ab\");}return Length(a[0]);}", [[]]);
        yield return Sample("array-two-pages", "public int main(){var a=int[]();for(var i=0;i<8200;i++){a=Append(a,i);}return a[4095]+a[8199];}", [[]]);
        yield return Sample("array-repeated", "public int main(int n){var v=int[]();for(var i=0;i<n;i++){v=Append(v,i);}return if(Count(v)>0){v[0]+v[^1]+Count(v)}else{Count(v)};}", [[-2],[0],[1],[4095],[4096],[4097],[8193],[1],[0],[4096]]);
        yield return Sample("array-annotated-boxes", "record Box<T>{T x;} public int main(int n){Box<int>[] a=Box<int>[]();return Count(a);}");
        yield return Sample("array-annotated-box", "record Box<T>{T x;} public int main(int n){Box<int> a=Box<int>(n);return a.x;}");
        yield return Sample("array-annotated-offset", "public int main(int n){var a=Append(int[](),1);var x=3;return a[n]+x;}");
        yield return Sample("array-writeback", "public int main(int n){var items=int[]();items=Append(items,n);return items[0];}");
        yield return Sample("array-promoted", "public int main(int x){var items=int[]();items=Append(items,x);return items[0];}");
        yield return Sample("array-local-nested", "record Box<T>{T x;} public int main(int n){Box<Box<int>> b=Box<Box<int>>(Box<int>(n));return b.x.x;}");
        yield return Sample("array-local-nested-items", "record Box<T>{T x;} public int main(int n){Box<Box<int>>[] a=Box<Box<int>>[]();a=Append(a,Box<Box<int>>(Box<int>(n)));return a[0].x.x;}");
        yield return Sample("array-local-change", "record Box<T>{T x;} public int main(int n){Box<int> b=Box<int>(n);b=Box<int>(b.x*2);return b.x;}");
        yield return Sample("array-local-two", "record Pair<A,B>{A a;B b;} public int main(int n){Pair<string,int> data=Pair<string,int>(\"🎸\",n);return Length(data.a)+data.b;}");
        yield return Sample("array-disambiguate", "public int main(int n){var x=if(n<2){1}else{0};return x;}");
        yield return Sample("array-comparisons", "public int main(int n){var x=if(n<2&&n>0){3}else{1};return x;}");
        yield return Sample("array-generic-loop", "record Box<T>{T x;} public int main(int n){var a=Box<int>[]();a=Append(a,Box<int>(n));var z=0;foreach(var b in a){z+=b.x;}return z;}");
    }

    static IEnumerable<Example> GenericFields()
    {
        yield return Sample("field-data", "record Group<T>{T[] a;} public int main(int n){return n;}");
        yield return Sample("field-open", "record Box<T>{T x;} record Group<T>{Box<T> x;} public int main(int n){return n;}");
        yield return Sample("field-rows-open", "record Box<T>{T x;} record Group<T>{Box<T>[] x;} public int main(int n){return n;}");
        yield return Sample("field-metadata-open", "record Group<T>{int[] a;T b;} public int main(int n){return n;}");
        yield return Sample("field-metadata-data", "record Group<T>{T[] a;int n;} public int main(int n){return n;}");
        yield return Sample("field-partial-right", "record Pair<A,B>{A x;B y;} record Group<T>{Pair<T,int> x;} public int main(int n){return n;}");
        yield return Sample("field-partial-left", "record Pair<A,B>{A x;B y;} record Group<T>{Pair<int,T> x;} public int main(int n){return n;}");
        yield return Sample("field-forwarded", "record Pair<A,B>{A x;B y;} record Group<T,U>{Pair<T,U> x;} public int main(int n){return n;}");
        yield return Sample("field-paired-arrays", "record Group<T,U>{T[] x;U[] y;} public int main(int n){return n;}");
        yield return Sample("field-product", "record Row<T>{T x;} record Box<T>{Row<T> item;} public int main(int n){return Box<int>(Row<int>(n)).item.x;}");
        yield return Sample("field-array", "record Group<T>{T[] rows;} public int main(int n){return Group<int>(Append(int[](),n)).rows[0];}");
        yield return Sample("field-worker-immutable", "public int main(int n){int[] a=Append(int[](),n);var b=ReplaceAt(a,0,42);return a[^1]+b[0];}");
        yield return Sample("field-worker-from-end", "public int main(int n){return Append(int[](),1)[^n];}");
        yield return Sample("field-dual", "record Group<T>{T[] rows;} public int main(int n){var a=Group<int>(Append(int[](),n));var b=Group<bool>(Append(bool[](),n>0));return if(b.rows[0]){a.rows[0]}else{0};}");
        yield return Sample("field-typed", "record Group<T>{T[] rows;} public int main(int n){Group<string> a=Group<string>(Append(string[](),\"🎸\"));return CodePointAt(a.rows[0],0);}");
        yield return Sample("field-named", "record Group<T>{T[] rows;} record R{int v;bool flag;} public int main(int n){var a=Append(R[](),R(n,n>0));return Group<R>(a).rows[^1].v;}");
        yield return Sample("field-rows", "record Row<T>{T x;} record Shelf<T>{Row<T>[] entries;} public int main(int n){var a=Append(Row<int>[](),Row<int>(n));return Shelf<int>(a).entries[0].x;}");
        yield return Sample("field-rows-absent", "record Row<T>{T x;} record Shelf<T>{Row<T>[] entries;} public int main(int n){var a=Row<bool>[]();return if(Shelf<bool>(a).entries[n].x){1}else{0};}");
        yield return Sample("field-multilevel", "record Row<T>{T x;} record Box<T>{Row<T> item;} record Outer<T>{Box<T> b;} public int main(int n){return Outer<int>(Box<int>(Row<int>(n))).b.item.x;}");
        yield return Sample("field-chain-forward", "record Outer<T>{Box<T> b;} record Box<T>{Row<T> item;} record Row<T>{T x;} public int main(int n){return Outer<int>(Box<int>(Row<int>(n))).b.item.x;}");
        yield return Sample("field-nested-payload", "record Row<T>{T x;} record Group<T>{T[] rows;} public int main(int n){var a=Append(Row<int>[](),Row<int>(n));return Group<Row<int>>(a).rows[0].x;}");
        yield return Sample("field-stack", "record Stack<T>{T[] items;int size;} public int main(int n){var s=Stack<int>(int[](),0);for(var i=0;i<n;i++){s=Stack<int>(Append(s.items,i),s.size+1);}return Count(s.items)+s.size;}");
        yield return Sample("field-stack-helper", "record Stack<T>{T[] items;int size;} Stack<int> Push(Stack<int> s,int n){return Stack<int>(Append(s.items,n),s.size+1);} public int main(int n){var s=Push(Stack<int>(int[](),0),n);return s.items[0]+s.size;}");
        yield return Sample("field-left", "record Pair<A,B>{A x;B y;} record L<T>{Pair<T,int> p;} public int main(int n){return L<bool>(Pair<bool,int>(true,n)).p.y;}");
        yield return Sample("field-right", "record Pair<A,B>{A x;B y;} record R<T>{Pair<bool,T> p;} public int main(int n){return R<int>(Pair<bool,int>(true,n)).p.y;}");
        yield return Sample("field-dual-fields", "record Pair<A,B>{A x;B y;} record Both<T,U>{Pair<T,U> p;} public int main(int n){return Both<int,bool>(Pair<int,bool>(n,true)).p.x;}");
        yield return Sample("field-pair-arrays", "record Z<A,B>{A[] left;B[] right;} public int main(int n){return Z<int,bool>(Append(int[](),n),bool[]()).left[0];}");
        yield return Sample("field-dual-array", "record Pair<A,B>{A x;B y;} record Buckets<T,U>{Pair<T,U>[] ps;} public int main(int n){var p=Append(Pair<int,bool>[](),Pair<int,bool>(n,true));return Buckets<int,bool>(p).ps[0].x;}");
        yield return Sample("field-metadata", "record Set<T>{T[] items;int[] numbers;} public int main(int n){var s=Set<bool>(bool[](),Append(int[](),n));return s.numbers[0];}");
        yield return Sample("field-names", "record Row<T>{T x;} record Box<U>{Row<U> item;} record M<T>{Box<T> item;} public int main(int n){return M<int>(Box<int>(Row<int>(n))).item.item.x;}");
        yield return Sample("field-unused-child", "record Row<T>{T x;} record Box<U>{Row<U> item;} int F(Box<int> b){return b.item.x;} public int main(int n){return n;}");
        yield return Sample("field-implicit-child", "record Row<T>{T x;} record Box<U>{Row<U> item;} public int main(int n){var a=Box<int>[]();return a[n].item.x;}");
        yield return Sample("field-implicit-array", "record Group<T>{T[] rows;} public int main(int n){var a=Group<int>[]();return Count(a[n].rows);}");
        yield return Sample("field-implicit-array-of-rows", "record Row<T>{T x;} record Shelf<U>{Row<U>[] values;} public int main(int n){var a=Shelf<int>[]();return Count(a[n].values);}");
        yield return Sample("field-loop", "record Group<T>{T[] rows;} public int main(int n){var v=0;foreach(var x in Group<int>(Append(int[](),n)).rows){v+=x;}return v;}");
        yield return Sample("field-text-alias", "record Pair<A,B>{A x;B y;} record Box<U>{Pair<U,string> item;} public int main(int n){return Box<int>(Pair<int,string>(n,\"ab\")).item.x;}");
        yield return Sample("field-text-fixed", "record Pair<A,B>{A x;B y;} record Box<U>{Pair<U,text> item;} public int main(int n){return Box<int>(Pair<int,text>(n,\"ab\")).item.x;}");
        yield return Sample("field-pair-int", "record Split<A,B>{int[] x;A y;B z;} public int main(int n){return n;}");
        yield return Sample("field-pair-omitted", "record Split<A,B>{int[] x;} public int main(int n){return n;}");
    }

    static IEnumerable<Example> Examples()
    {
        yield return Sample("union-generic-text", """
            record Label { string name; }
            union Result { Empty(); Found(Label item); }
            private T Id<T>(T item){return item;}
            int Width(Result r){return r switch { Empty()=>0, Found(label)=>Length(label.name) };}
            public int main(int n) {
                if (n < 0) { return Width(Result.Empty()); }
                return Width(Result.Found(Id(Label("x" + FormatInt(n)))));
            }
            """, [[-1], [0], [100], [2147483647]]);
        yield return Sample("generic-text-storage", """
            private T Id<T>(T x){return x;}
            public int main(int n) {
                var words=Append(string[](),Id("hi" + CodePoint(n)));
                return ByteCount(Utf8(words[0][1..]));
            }
            """, [[-1], [65], [55296], [127928]]);
        foreach (var item in GenericFields()) yield return item;
        yield return Sample("generic-guard", "T Pick<T>(int b,T a,T x){return if(b){a}else{x};} public int main(int n){return Pick(n,n,3);}");
        yield return Sample("generic-literal-test", "T C<T>(T x){if(true){return x;}return x;} public int main(int n){return C(n);}");
        yield return Sample("generic-literal-choice", "T Echo<T>(T x){return if(true){x}else{x};} public int main(int n){return Echo(n);}");
        yield return Sample("generic-bool-test", "T Echo<T>(T x){if(true){return x;}else{return x;}} public int main(int n){return Echo(n);}");
        yield return Unary("format-length", "Length(FormatInt(x))");
        yield return Unary("format-fault", "Length(FormatInt(1/x))");
        yield return Unary("format-last", "(int)FormatInt(x)[^1]");
        yield return Unary("format-literal", "if(FormatInt(x)==\"-2147483648\"){1}else{0}");
        yield return Unary("format-equal", "if(FormatInt(x)!=FormatInt(x)){0}else{1}");
        yield return Sample("format-array", "string Show(int n){return FormatInt(n);} public int main(int x){var a=Append(string[](),Show(x));return Length(a[0]);}");
        foreach (var item in Collections()) yield return item;
        foreach (var item in Outcomes()) yield return item;
        yield return new("generic-explicit", Header +
            "T Id<T>(T x){return x;} public int main(int n){return Id<int>(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-infer", Header +
            "T Id<T>(T x){return x;} public int main(int n){return Id(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-choose", Header +
            "T Pick<T>(bool ok,T a,T b){return if(ok){a}else{b};} public int main(int n){return Pick(n>0,n,7);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-two-types", Header +
            "T Id<T>(T x){return x;} public int main(int n){return Length(Id(\"🎸\"))+Id(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-record", Header +
            "record Q{int x; int y;} T Id<T>(T x){return x;} public int main(int n){return Id(Q(n,7)).x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-copy", Header +
            "T C<T>(T x){var y=x;return y;} public int main(int n){return C(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-forward", Header +
            "T C<T>(T x){return x;} T D<T>(T x){return C<T>(x);} public int main(int n){return D(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-comparison", Header +
            "T Pick<T>(int x,T a,T b){return if(x>0){a}else{b};} public int main(int n){return Pick(n,n,3);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-lazy", Header +
            "T First<T>(T a,T b){return a;} public int main(int n){return First(n,1/0);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-assign", Header +
            "T F<T>(T x){var y=x;y=x;return y;} public int main(int n){return F(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-nested", Header +
            "T Echo<T>(T x){return x;} public int main(int n){return Echo(Echo(n));}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-demand", Header +
            "T Echo<T>(T x){return x;} public int main(int n){return Echo(10/n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-character", Header +
            "T Echo<T>(T x){return x;} public int main(int n){return (int)Echo('A');}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-product", Header +
            "record Box<T>{T value;} public int main(int n){return Box<int>(n).value;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-pair", Header +
            "record Pair<T>{T a;T b;} public int main(int n){var p=Pair<int>(n,2);return p.b-p.a;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-parameter", Header +
            "record Pair<T>{T a;T b;} int Sub(Pair<int> p){return p.b-p.a;} public int main(int n){return Sub(Pair<int>(n,2));}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-nested-box", Header +
            "record Box<T>{T item;} public int main(int n){var x=Box<Box<int>>(Box<int>(n));return x.item.item;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-nominal", Header +
            "record Box<T>{T item;} record P{int x;int y;} public int main(int n){return Box<P>(P(n,7)).item.x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-two-arguments", Header +
            "record Pair<A,B>{A a;B b;} public int main(int n){return Pair<string,int>(\"a\",n).b;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-record-field", Header +
            "record Box<T>{T a;} record Pair{Box<int> first;int y;} public int main(int n){return Pair(Box<int>(n),3).first.a;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-private", Header +
            "record Box<T>{T a;} private int Read(Box<int> x){return x.a;} public int main(int n){return Read(Box<int>(n));}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-result", Header +
            "record Box<T>{T a;} Box<int> Wrap(int n){return Box<int>(n);} public int main(int n){return Wrap(n).a;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-different-types", Header +
            "record Box<T>{T a;} public int main(int n){return Box<int>(n).a+Length(Box<string>(\"y\").a);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-shared-arguments", Header +
            "record Pair<A,B>{A x;B y;} public int main(int n){return Pair<int,int>(n,n).y;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-fixed-boolean", Header +
            "record Generic<T>{T x;bool y;} public int main(int n){return Generic<int>(n,true).x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-named-explicit", Header +
            "record Box<T>{T item;} T Copy<T>(T x){return x;} public int main(int n){return Copy<Box<int>>(Box<int>(n)).item;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-named-inferred", Header +
            "record Box<T>{T item;} T Copy<T>(T x){return x;} public int main(int n){return Copy(Box<int>(n)).item;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-unused-second", Header +
            "record Pair<A,B>{A x;A y;} public int main(int n){return n;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-deep-param", Header +
            "record Box<T>{T x;} int F(Box<Box<int>> x){return x.x.x;} public int main(int n){return F(Box<Box<int>>(Box<int>(n)));}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-join", Header +
            "record Box<T>{T x;} public int main(int n){var x=if(n>0){Box<int>(n)}else{Box<int>(0)};return x.x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-char-field", Header +
            "record Box<T>{T x;} public int main(int n){return (int)Box<char>('X').x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-unicode", Header +
            "T Id<T>(T x){return x;} public int main(int n){return Id(n)+Length(Id(\"é🎸\"));}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-typed-local", Header +
            "T Echo<T>(T x){T y=x;return y;} public int main(int n){return Echo(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-if", Header +
            "T Pick<T>(bool ok,T x,T y){if(ok){return x;}else{return y;}} public int main(int n){return Pick(n>0,n,3);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-early-return", Header +
            "T Echo<T>(bool b,T x){if(b){return x;}return x;} public int main(int n){return Echo(true,n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-literal", Header +
            "T Echo<T>(T x){var b=true;return x;} public int main(int n){return Echo(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-number", Header +
            "T Echo<T>(T x){var i=0;return x;} public int main(int n){return Echo(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-group", Header +
            "T Echo<T>(T x){return (x);} public int main(int n){return Echo(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-comparison-test", Header +
            "T Echo<T>(T x){return if(1<2){x}else{x};} public int main(int n){return Echo(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-loop", Header +
            "T Echo<T>(T x){var y=x;for(var i=0;i<2;i++){y=x;}return y;} public int main(int n){return Echo(n);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-fixed-string", Header +
            "T Echo<T>(T x,string y){return x;} public int main(int n){return Echo(n,\"x\");}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-fixed-character", Header +
            "T Echo<T>(T x,char y){return x;} public int main(int n){return Echo(n,'y');}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-pair-int", Header +
            "record Pair<A,B>{int n;} public int main(int n){return Pair<int,bool>(n).n;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-pair-first", Header +
            "record Pair<A,B>{A x;A y;} public int main(int n){return Pair<int,string>(n,9).x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-pair-bool", Header +
            "record Pair<A,B>{A x;B y;} public int main(int n){return Pair<int,bool>(n,true).x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-closed-explicit", Header +
            "record Box<T>{T x;} T Copy<T>(T x){return x;} public int main(int n){return Copy<Box<int>>(Box<int>(n)).x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("generic-closed-inference", Header +
            "record Box<T>{T x;} T Id<T>(T x){return x;} public int main(int n){return Id(Box<int>(n)).x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("empty-arguments", Header + "public int main(){return 42;}", [[]]);
        yield return Unary("identity", "x");
        yield return new("case-sensitive-name", Header +
            "int sum(int a,int b){return a+b;} public int main(){return sum(7,3);}", [[]]);
        yield return new("field-namespace", Header +
            "record P{int Sum;} public int main(int x){var value=P(x);return value.Sum;}", [[-1],[0],[42]]);
        yield return new("contextual-local", Header +
            "public int main(int text){var int=text;return int;}", [[-3],[0],[5]]);
        yield return new("tail-down", Header +
            "int Total(int n,int a){if(n<=0){return a;}return Total(n-1,a+n);} public int main(int n){return Total(n,0);}",
            [[-5],[0],[1],[3],[42],[512]]);
        yield return new("tail-choice", Header +
            "int Total(int n,int a){return if(n<=0){a}else{Total(n-1,a+n)};} public int main(int n){return Total(n,0);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-else", Header +
            "int Total(int n,int a){if(n>0){return Total(n-1,a+n);}else{return a;}} public int main(int n){return Total(n,0);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-cap", Header +
            "int Total(int n,int a){if(n<=0 || a>3){return a;}return Total(n-1,a+n);} public int main(int n){return Total(n,0);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-stride", Header +
            "int Walk(int i,int end,int acc){if(i<end && acc<22){return Walk(i+2,end,acc+i);}return acc;} public int main(int n){return Walk(0,n,11);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-swap", Header +
            "int Turn(int x,int n,int y){if(n<=0){return x;}return Turn(y,n-1,x);} public int main(int n){return Turn(7,n,9);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-flag", Header +
            "bool Flip(int n,bool b){if(n<=0){return b;}return Flip(n-1,!b);} public int main(int n){return if(Flip(n,false)){3}else{4};}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-text", Header +
            "string F(int n,string s){if(n<=0){return s;}return F(n-1,\"🎸\");} public int main(int n){return Length(F(n,\"A\"));}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-dormant", Header +
            "int F(int n,int x){if(n<=0){return 1;}return F(n-1,x/0);} public int main(int n){return F(n,0);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-overflow", Header +
            "int F(int n){if(n>=2147483647){return 7;}return F(n+2);} public int main(int n){return F(2147483646);}",
            [[0]]);
        yield return new("tail-entry", Header +
            "public int main(int n){return if(n>0){main(n-1)}else{19};}",
            [[0],[1],[10],[12000]]);
        yield return new("tail-group", Header +
            "int F(int n){if(n<=0 || n==1){return 7;}return F((n)-(1));} public int main(int n){return F(n);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-demand", Header +
            "int F(int n,int x){if(n<=0){return x;}return F(n-1,1/n);} public int main(int n){return F(n,1/n);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-parentheses", Header +
            "int F(int n){if(n<=0){return 1;}return (F(n-1));} public int main(int n){return F(n);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-guard", Header +
            "int F(int n){if(n>0 && 10/n>1){return F(n-1);}return n;} public int main(int n){return F(n);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-dependency", Header +
            "int F(int n,int b){if(n<=0){return b;}return F(n-1,AddTwo(b));} int AddTwo(int x){return x+2;} public int main(int n){return F(n,7);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-checked", Header +
            "int F(int n,int b){if(n<=0){return b;}return F(n-1,b+2);} public int main(int n){return F(n,2147483646);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-negative-bound", Header +
            "int F(int n,int b){if(n<=-2){return b;}return F(n-2,b+n);} public int main(int n){return F(n,1);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-extra", Header +
            "int F(int n,int b){if(n>0 && b<3 && n<5){return F(n-1,b+1);}return b;} public int main(int n){return F(n,0);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("tail-bound-fault", Header +
            "int F(int n){if(n<=0){return 7;}return F(n-1);} public int main(int n){return F(10/n);}",
            [[-2],[0],[1],[2],[5],[9]]);
        yield return new("assignment", Header +
            "public int main(int x){var y = x; y = y + 1; return y;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("updates", Header +
            "public int main(int n){var y=n;var z=y;y*=3;y++;y-=1;return z+y;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("bool-update", Header +
            "public int main(int n){var y=n>2;y=!y;return if(y){2}else{1};}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("replaced-fault", Header +
            "public int main(int n){var y=1/n;y=7;return y;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("saved-fault", Header +
            "public int main(int n){var y=1/n;var z=y;y=7;return z;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("depth-limit", Header + RecordChain(RecordLayout.MaxDepth, false), [[3]]);
        yield return new("width-256", Header + RecordChain(8, true), [[5]]);
        yield return new("width-512", Header + RecordChain(9, true), [[5]]);
        yield return new("nested-envelope", Header +
            "record Row{int x;} record Envelope{Row row;} public int main(int x){return Envelope(Row(x)).row.x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-scalars", Header +
            "record Pair{int left; int right;} record Label{string text; Pair pair; bool active;} public int main(int n){var item=Label(\"🎸\",Pair(n,2),true);return item.pair.left+item.pair.right+Length(item.text);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-flip", Header +
            "record Pair{int left; int right;} record Nest{int a; Pair p; int b;} Nest Flip(Nest v){return Nest(v.b,Pair(v.p.right,v.p.left),v.a);} public int main(int n){var x=Flip(Nest(9,Pair(1,n),4));return x.a*10+x.p.left-x.p.right+x.b;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-forward", Header +
            "record Frame{Pair pair;int bias;} record Pair{int a;int b;} Pair TakePair(Frame f){return f.pair;} public int main(int n){return TakePair(Frame(Pair(n,2),1)).a;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-dormant", Header +
            "record Row{int x;int y;} record Box{Row row;int z;} public int main(int n){return Box(Row(7,10/n),1/n).row.x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-fault", Header +
            "record Row{int x;int y;} record Box{Row row;int z;} Box Build(int x){return Box(Row(7,10/x),1/x);} public int main(int n){return Build(n).row.y;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-assignment", Header +
            "record Row{int x;int y;} record Box{Row row;int z;} public int main(int n){var v=Box(Row(1,n),3);v=Box(Row(v.z,v.row.x),v.row.y);return v.row.x+v.row.y+v.z;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-two-fields", Header +
            "record Span{int lo;int hi;} record Pair{Span a;Span b;} int Difference(Span p){return p.hi-p.lo;} public int main(int n){var p=Pair(Span(n,4),Span(2,n));return Difference(p.a)-Difference(p.b);}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-loop", Header +
            "record Item{int x;int y;} record Pair{Item a;Item b;} public int main(int n){var v=Pair(Item(1,n),Item(4,3));for(var i=0;i<n;i++){v=Pair(v.b,v.a);}return v.a.x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-deep", Header +
            "record Leaf{int x;} record B{Leaf l;} record C{B b;} record D{C c;} public int main(int n){return D(C(B(Leaf(n)))).c.b.l.x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-choice", Header +
            "record Span{int lo;int hi;} record Leaf{Span s;bool ok;} Leaf ChooseLeaf(int n){return if(n>0){Leaf(Span(1,n),true)}else{Leaf(Span(n,3),false)};} public int main(int n){var leaf=ChooseLeaf(n);return if(leaf.ok){leaf.s.hi}else{leaf.s.lo};}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-unicode", Header +
            "record Code{int n;string word;} record Ticket{Code code;char mark;} public int main(int n){var t=Ticket(Code(n,\"🎸\"),'!');return Length(t.code.word)+(int)t.mark+t.code.n;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-extract", Header +
            "record Row{int x;} record Envelope{Row row;} public int main(int x){var b=Envelope(Row(x));var r=b.row;return r.x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-unused", Header +
            "record Row{int x;} record Envelope{Row row;} public int main(int n){var a=Envelope(Row(1/n));return 2;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-record-branch", Header +
            "record Leaf{int x;} record Box{int z;Leaf leaf;} public int main(int n){var p=Box(n,Leaf(3));if(n>0){p=Box(1,Leaf(n));}return p.leaf.x;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("nested-sibling-choice", Header +
            "record V{int x;int y;} record R{V a;V b;} public int main(int n){var x=R(V(1,n),V(7,6));var y=if(n){x.a}else{x.b};return y.y;}",
            [[-2],[0],[1],[3],[5]]);
        yield return new("record-result", Header +
            "record Row {int amount;} Row Wrap(int x){return Row(x);} public int main(int n){return Wrap(n).amount;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("swap-fields", Header +
            "record P{int a;int b;} public int main(int n){var p=P(n,7);p=P(p.b,p.a);return p.a-p.b;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("record-unused", Header +
            "record P{int a;int b;} P Wrap(int x){return P(1/x,7);} public int main(int n){return Wrap(n).b;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("record-used", Header +
            "record P{int a;int b;} P Wrap(int x){return P(1/x,7);} public int main(int n){return Wrap(n).a;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("record-rotation", Header +
            "record P{int a;int b;} P Flip(P x){return P(x.b,x.a);} public int main(int n){var p=Flip(P(4,n));return p.a-p.b;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("chosen-record", Header +
            "record P{int a;int b;} P Wrap(int x){return if(x){P(1/x,7)}else{P(3,42)};} public int main(int n){return Wrap(n).a;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("assignment-multiply", Header +
            "public int main(int n){var x=n; x=x*2; return x;}",
            [[-3], [0], [1], [5], [int.MinValue], [int.MaxValue]]);
        yield return new("counted", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){y+=i;}return y;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("negative-start", Header +
            "public int main(int n){var y=0;for(var i=-2;i<n;i++){y+=i;}return y;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("typed-index", Header +
            "public int main(int n){var y=0;for(int i=1;i<n;i++){var d=i*2;y+=d;}return y;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("nested-loops", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){for(var j=0;j<i;j++){y+=i+j;}}return y;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("branch-loop", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i%2==0){y+=i;}else{y--;}}return y;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("dormant-bound", Header +
            "public int main(int n){var a=1;for(var i=0;i<1/n;i++){a=a+i;}return if(n){a}else{5};}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("failed-bound", Header +
            "public int main(int n){var a=1;for(var i=0;i<1/n;i++){a=a+i;}return a;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("reset-after-loop", Header +
            "public int main(int n){var y=1;for(var i=0;i<n;i++){y=1/0;} y=3;return y;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("update-branch", Header +
            "public int main(int n){var x=7;if(n==0){x=0;}else{x=9;}return x;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("terminal-branch", Header +
            "public int main(int x){if (x < 0) {return -x;} else {return x;}}",
            [[int.MinValue], [-7], [0], [5], [int.MaxValue]]);
        yield return new("test-fault", Header +
            "public int main(int n){if(1/n>0){return n;}else{return 3;}}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("write-fault", Header +
            "public int main(int n){var x=7;if(1/n>0){x=0;}else{x=9;}return x;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("dormant-write", Header +
            "public int main(int n){var x=7;if(1/n>0){x=0;}else{x=9;}return 7;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("arm-scope", Header +
            "public int main(int n){var x=7;if(n==0){var y=2;x=y;}else{var y=3;x=y;}return x;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("fibonacci", Header +
            "public int main(int n){var a=1;var b=0;for(var i=0;i<n;i++){var old=a;a=a+b;b=old;}return b;}",
            [[-1], [0], [1], [2], [5], [10], [46], [47]]);
        yield return new("loop-helper", Header +
            "int Squares(int n){var total=0;for(var i=1;i<n;i++){total+=i*i;}return total;} public int main(int n){return Squares(n)+1;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("explicit-range", Header +
            "public int main(int n){var v=1;for(var i=n-2;i<n;i++){v+=i;}return v;}",
            [[int.MinValue], [-1], [0], [5], [int.MaxValue]]);
        yield return new("condition-local", Header +
            "public int main(int n){if(n>0){var x=n+1;return x;}else{var x=42;return x;}}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("early-terminal", Header +
            "public int main(int n){if(n>0)return n;else return -n;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("loop-update-overflow", Header +
            "public int main(int n){var x=2147483646;for(var i=0;i<n;i++){x++;}return x;}",
            [[-2], [0], [1], [3], [8]]);
        yield return new("short-range", Header +
            "public int main(){var v=0;for(var i=2147483646;i<2147483647;i++){v=i;}return v;}",
            [[]]);
        yield return new("text-length", Header +
            "public int main(int x){return Length(\"hello\") + x;}",
            [[0], [-1], [int.MaxValue]]);
        yield return new("empty-text", Header +
            "public int main(){return Length(\"\");}",
            [[]]);
        yield return new("scalar-count", Header +
            "public int main(){return CodePointCount(\"a🎸é\");}",
            [[]]);
        yield return new("scalar-at", Header +
            "public int main(int n){return CodePointAt(\"a🎸e\",n);}",
            [[int.MinValue], [-1], [0], [1], [2], [3], [int.MaxValue]]);
        yield return new("char-index", Header +
            "public int main(int n){return (int)\"a🎸e\"[n];}",
            [[int.MinValue], [-1], [0], [1], [2], [3], [int.MaxValue]]);
        yield return new("char-literal", Header +
            "public int main(){return (int)'🎸';}",
            [[]]);
        yield return new("char-escape", Header +
            "public int main(){return (int)'\\u00e9';}",
            [[]]);
        yield return new("supplementary-escape", Header +
            "public int main(){return (int)'\\U0001F3B8';}",
            [[]]);
        yield return new("newline-char", Header +
            "public int main(){return (int)'\\n';}",
            [[]]);
        yield return new("surrogate-pair", Header +
            "public int main(){return CodePointAt(\"\\uD83C\\uDFB8\",0);}",
            [[]]);
        yield return new("json-escapes", Header +
            "public int main(){return Length(\"ab\\r\\n\\\\\\\"{}\");}",
            [[]]);
        yield return new("chosen-text", Header +
            "public int main(int n){string s=if(n){\"hello\"}else{\"🎸\"};return Length(s)*10+CodePointCount(s);}",
            [[-2], [0], [1], [3]]);
        yield return new("rebound-text", Header +
            "public int main(int n){var s=\"abc\";var t=s;s=\"🎸\";return Length(t)+Length(s);}",
            [[-2], [0], [1], [3]]);
        yield return new("function-text", Header +
            "string Pick(int n){return if(n){\"a🎸\"}else{\"hello\"};} int Size(string s){return Length(s);} public int main(int n){return Size(Pick(n));}",
            [[-2], [0], [1], [3]]);
        yield return new("text-equivalent", Header +
            "public int main(int n){var s=if(n){\"🎸\"}else{\"a\"};return if(s==\"\\uD83C\\uDFB8\"){4}else{0};}",
            [[-2], [0], [1], [3]]);
        yield return new("text-inequality", Header +
            "public int main(int n){var s=if(n){\"🎸\"}else{\"a\"};return if(s!=\"a\"){2}else{1};}",
            [[-2], [0], [1], [3]]);
        yield return new("text-traversal", Header +
            "public int main(int n){var total=0;foreach(var c in \"a🎸b\"){total+=(int)c;}return total;}",
            [[-2], [0], [1], [3]]);
        yield return new("typed-traversal", Header +
            "public int main(int n){var total=0;foreach(char c in \"abc\"){if(c!='b'){total++;}}return total;}",
            [[-2], [0], [1], [3]]);
        yield return new("empty-traversal", Header +
            "public int main(int n){var total=0;foreach(var c in \"\"){total++;}return total;}",
            [[-2], [0], [1], [3]]);
        yield return new("stable-traversal", Header +
            "public int main(int n){var s=\"abc\";var total=0;foreach(var c in s){s=\"\";total++;}return total;}",
            [[-2], [0], [1], [3]]);
        yield return new("scalar-sum", Header +
            "public int main(int n){var s=\"a🎸e\";var total=0;for(var i=0;i<CodePointCount(s);i++){total+=(int)s[i];}return total;}",
            [[-2], [0], [1], [3]]);
        yield return new("text-field", Header +
            "record Item{string name;int count;} public int main(int n){return Length(Item(\"🎸\",n).name);}",
            [[-2], [0], [1], [3]]);
        yield return new("char-result", Header +
            "char Letter(string s,int i){return s[i];} public int main(int n){return (int)Letter(\"abc\",n);}",
            [[int.MinValue], [-1], [0], [1], [2], [3], [int.MaxValue]]);
        yield return new("chosen-point", Header +
            "public int main(int n){return if(n){CodePointAt(\"a\",n)}else{8};}",
            [[int.MinValue], [-1], [0], [1], [2], [3], [int.MaxValue]]);
        yield return new("empty-point", Header +
            "public int main(int n){return if(n){Length(\"hi\")}else{CodePointAt(\"\",n)};}",
            [[-2], [0], [1], [3]]);
        yield return new("return-guard", Header +
            "public int main(int n){if(n<0){return -n;}return n;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("demanded-guard", Header +
            "public int main(int n){if(1/n==1){return 5;}return 5;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("fallthrough-arm", Header +
            "public int main(int n){if(n>0){var x=1;return x;}else{var y=2;}return 5;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("loop-search", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i==3){return 99;}y+=i;}return y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("failed-search-bound", Header +
            "public int main(int n){var y=0;for(var i=0;i<1/n;i++){return 2;}return 5;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("loop-break", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i==1){break;}y++;}return y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("loop-continue", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i%2==0){continue;}y+=i;}return y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("failed-continue", Header +
            "public int main(int n){var y=0;for(var i=0;i<4;i++){if(1/n>0){continue;}y+=i;}return y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("dormant-continue", Header +
            "public int main(int n){var y=0;for(var i=0;i<4;i++){if(1/n>0){continue;}y+=i;}return 7;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("failed-break", Header +
            "public int main(int n){var y=0;for(var i=0;i<4;i++){if(1/n>0){break;}y+=i;}return y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("both-jumps", Header +
            "public int main(int n){var y=0;for(var i=0;i<4;i++){if(i%2==0){continue;}if(i>2){break;}y+=i;}return y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("reused-block-name", Header +
            "public int main(int n){var x=2;{var y=n;x+=y;}var y=3;return x+y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("block-return", Header +
            "public int main(int n){{return n;}}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("immediate-return", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){return 42;}return 23;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("loop-return-arms", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i>0)return 1;else return -1;}return 9;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("inner-break", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){for(var j=0;j<n;j++){if(j==1){break;}y++;}}return y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("foreach-continue", Header +
            "public int main(int n){var y=0;foreach(var c in \"a🎸b\"){if(c=='🎸'){continue;}y+=(int)c;}return y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("nested-break", Header +
            "public int main(int n){var y=0;for(var i=0;i<n;i++){if(i>1){if(i>2){break;}}y++;}return y;}",
            [[-2], [0], [1], [3], [6]]);
        yield return new("multiple-guards", Header +
            "public int main(int n){if(n==0){return 5;}if(n==1){return 9;}return 2;}",
            [[-2], [0], [1], [3], [6]]);
        yield return Unary("precedence", "x + 2 * 3 - 6");
        yield return Unary("group", "(x + 2) * 3 - 6");
        yield return Unary("right-group", "x - (4 - 3)");
        yield return Unary("checked-intermediate", "(x + 1) - 1");
        yield return Unary("signed-remainder", "x % -1");
        yield return Unary("division", "x / -1");
        yield return Unary("zero-divisor", "64 / x");
        yield return Unary("zero-remainder", "64 % x");
        yield return Unary("unary", "if (x < 0) { -x } else { +x }");
        yield return Unary("branch", "if (x == 0) { 27 } else { 99 / x }");
        yield return Unary("nested-branch", "if (x <= -7) { x } else { if (x >= 7) { 7 } else { x * x } }");
        yield return Unary("and", "if (x != 0 && 21 / x > 0) { 1 } else { 0 }");
        yield return Unary("or", "if (x == 0 || 21 / x < 0) { 1 } else { 0 }");
        yield return Unary("not", "if (!(x < 7)) { x } else { 7 }");
        yield return Unary("boolean-choice", "if (if (x == 0) { true } else { x < 5 }) { 1 } else { 0 }");
        yield return Unary("integer-test", "if (x) { 2 } else { 3 }");
        yield return Unary("left-shift", "x << 31");
        yield return Unary("unsigned-shift", "x >>> 1");
        yield return Unary("signed-shift", "x >> 1");
        yield return Unary("shift-bounds", "1 << x");
        yield return Unary("left-fault", "(x / 0) + (x + 1)");
        yield return Unary("right-fault", "(x + 1) + (x / 0)");
        yield return new("unused-argument", Header + "int F(int a,int b){return a;} " +
            "public int main(int n){return F(42,1/n);}", [[0], [2]]);
        yield return new("demand", Header + "int F(int a,int b){return if (a) {b} else {0};} " +
            "public int main(int n){return F(n,1/n);}", [[0], [1], [2]]);
        yield return new("unused-field", Header + "record P {int a; int b;} " +
            "public int main(int n){return P(1/n,2).b;}", [[0], [2]]);
        yield return new("dormant-local", Header + "public int main(int n){var bad=1/n;return if(n){bad}else{7};}",
            [[0], [1], [7]]);
        yield return new("record-argument", Header +
            "record P { int a; int b; } int Combine(P p){return p.a+p.b;} public int main(int n){return Combine(P(n,1));}",
            [[0], [-5], [12], [int.MinValue]]);
        yield return new("record-forward", Header +
            "public int main(int n){return Combine(P(n,1));} int Combine(P p){return p.a+p.b;} record P { int a; int b; }",
            [[0], [-5], [12], [int.MinValue]]);
        yield return new("typed-fields", Header +
            "record P { int a; bool b; } int Pick(P p, int n){return if(p.b){p.a}else{n};} public int main(int n){return Pick(P(n,n<0),1);}",
            [[0], [-5], [12], [int.MinValue]]);
        yield return new("predicate-result", Header +
            "bool Signed(int n){return n < 0;} public int main(int n){return if (Signed(n)) {-n} else {n};}",
            [[0], [-5], [12], [int.MinValue]]);
        yield return new("predicate-local", Header +
            "public int main(int n){var isNeg=n<0; return if(isNeg){-n}else{n};}",
            [[0], [-5], [12], [int.MinValue]]);
        yield return new("predicate-argument", Header +
            "int F(bool x, int y){return if(x){y}else{0};} public int main(int n){return F(n<0,n);}",
            [[0], [-5], [12], [int.MinValue]]);
        yield return new("named-local", Header +
            "record Q{int n;} public int main(int n){Q q=Q(n);return q.n;}",
            [[0], [-5], [12], [int.MinValue]]);
        yield return new("forward-multiple", Header +
            "record V { int a; int b; } int F(V v, int x, V w){return v.b*w.a + x;} public int main(int n) { return F(V(n,2),n,V(7,2)); }",
            [[0], [-5], [12], [int.MinValue]]);
        yield return new("bad-field-dormant", Header +
            "record P {int a; int b;} int Pick(P p){return p.b;} public int main(int n){var p=P(1/n,4);return Pick(p);}",
            [[0], [-5], [12], [int.MinValue]]);
        yield return Unary("bits", "((~x & 255) | 256) ^ 63");
        yield return new("two-parameters", Header + "public int main(int x, int y){return x / y;}",
            [[5, 2], [-5, 2], [5, -2], [0, 0], [int.MinValue, -1]]);
        yield return new("locals", Header + "public int main(int x){int y = x + 1; var twice = y + y; return twice;}",
            [[-1], [0], [12], [int.MaxValue]]);
        yield return new("record", Header + "record Pair { int left; int right; } " +
            "public int main(int n){var p = Pair(n,3);return p.right - p.left;}", [[2], [-7], [int.MinValue]]);
        yield return new("projection", Header + "record V { int x; int y; } " +
            "public int main(int n){return V(2,n * n).y;}", [[2], [-8], [50000]]);
        yield return new("forward", Header + "public int main(int x){return Shift(Scale(x,3),1);} " +
            "int Shift(int x, int n){return x + n;} int Scale(int x, int y){return x * y;}", [[1], [3], [int.MaxValue]]);
        yield return new("mixed", Header + "record Point { int x; int y; } " +
            "int Diff(int a, int b){return a - b;} public int main(int n) { " +
            "var p = Point(n,7); return if (p.x > p.y) { Diff(p.x,p.y) } else { Diff(p.y,p.x) }; }", [[-7], [7], [19]]);
        yield return new("trivia", "/*🎸*/\r\n" + Header + "public int main(int x){ // 💡\nreturn x * 2; } /*end*/", [[5]]);
        yield return Unary("large-body", "x" + string.Concat(Enumerable.Repeat(" + 1", 14)));
        foreach (var n in new[] { int.MinValue, -8193, -8192, -65, -64, -1, 0, 63, 64, 127, 128, 8191, 8192, int.MaxValue })
            yield return new($"signed-{n}", Header + $"public int main(){{return {n};}}", [[]]);
    }

    static (string Id, string Code, string Body)[] InvalidOutcomes() => [
        ("outcome-bool-return", "MS5109", "public int main(int n){return Attempt(n>0).value;}"),
        ("outcome-result-field", "MS5100", "public int main(int n){return Attempt(1/n).missing;}"),
        ("outcome-option-field", "MS5100", "public int main(int n){return Optional(n>0,n).error;}"),
        ("outcome-recovery-type", "MS5108", "public int main(int n){return Recover(n,true);}"),
        ("outcome-attempt-arity", "MS5107", "public int main(int n){return Attempt(1/n,1).ok;}"),
        ("outcome-attempt-nested", "MS5108", "public int main(int n){return Attempt(Attempt(1/n)).error;}"),
        ("outcome-attempt-option", "MS5108", "public int main(int n){return Attempt(Optional(true,n)).error;}"),
        ("outcome-option-nested", "MS5108", "public int main(int n){return Optional(true,Optional(true,n)).hasValue;}"),
        ("outcome-recover-option", "MS5108", "public int main(int n){return Recover(Optional(true,n),Optional(false,n)).value;}"),
        ("outcome-require-option", "MS5108", "public int main(int n){return Require(true,Optional(true,n)).value;}"),
        ("outcome-bad-option-test", "MS5108", "public int main(int n){return Optional(\"x\",n).hasValue;}"),
        ("outcome-bad-require-test", "MS5108", "public int main(int n){return Require(\"x\",n);}"),
        ("outcome-option-arity", "MS5107", "public int main(int n){return Optional(n).value;}"),
        ("outcome-recover-arity", "MS5107", "public int main(int n){return Recover(n);}"),
        ("outcome-require-arity", "MS5107", "public int main(int n){return Require(n);}"),
        ("outcome-bad-result", "MS5100", "public int main(int n){return Attempt(n).hasValue;}"),
        ("outcome-bad-option", "MS5100", "public int main(int n){return Optional(1,n).ok;}"),
        ("outcome-option-ctor", "GV2004", "public int main(int n){return IntOption(n,1).value;}"),
        ("outcome-result-ctor", "GV2004", "public int main(int n){return IntResult(n,1,2).value;}"),
        ("outcome-option-record", "MS5108", "record R{int x;int y;} public int main(int n){return Optional(n,R(1/n,1)).value.y;}"),
        ("outcome-flag-type", "MS5108", "public int main(int n){return if(Optional(n,1).hasValue==true){2}else{1};}"),
        ("outcome-ok-type", "MS5108", "public int main(int n){return if(Attempt(n).ok==true){2}else{1};}"),
        ("outcome-shadow-result", "MS5108", "record R{int a;int b;} record RResult{int a;} public int main(int n){return Attempt(R(1/n,1)).ok;}"),
        ("outcome-record-mismatch", "MS5108", "record R{int a;int b;} record S{int a;int b;} public int main(int n){return Recover(R(n,1/n),S(8,1)).b;}"),
        ("outcome-fallback-scalar", "MS5108", "record R{int a;int b;} public int main(int n){return Recover(R(n,1/n),2).b;}"),
        ("outcome-record-field", "GV4004", "record Holder{IntOption x;IntResult y;} public int main(int n){return Holder(Optional(n,1/n),Attempt(1/n)).y.error;}"),
        ("outcome-unknown-closed-result", "GV4002", "record Box<T>{T x;} BoxResult Get(int n){return Attempt(Box<int>(n));} public int main(int n){return Get(n).ok;}"),
        ("outcome-recovery-option", "MS5108", "public int main(int n){return Recover(n,Optional(n,1));}"),
        ("outcome-option-recovery", "MS5108", "public int main(int n){return Recover(Optional(n,1),8);}"),
        ("outcome-require-result", "MS5108", "public int main(int n){return Require(n,Attempt(n)).ok;}"),
        ("outcome-wrong-return", "MS5109", "public int main(int n){return Attempt(Require(n>0,\"s\")).value[n];}"),
        ("outcome-require-record-result", "MS5108", "record R{int x;} public int main(int n){return Require(false,Attempt(R(n))).ok;}"),
        ("outcome-attempt-record-result", "MS5108", "record R{int x;} public int main(int n){return Attempt(Attempt(R(n))).ok;}"),
        ("outcome-unknown-return", "GV4002", "Unknown Get(int x){return x;} public int main(int n){return n;}"),
        ("outcome-unknown-port", "GV4002", "int Get(Unknown p){return 1;} public int main(int n){return n;}"),
        ("outcome-function-port", "GV4002", "int Get(Other p){return 1;} int Other(){return 1;} public int main(int n){return n;}"),
        ("outcome-open-result", "GV4002", "record Box<T>{T x;} Box Get(int n){return Box<int>(n);} public int main(int n){return n;}"),
        ("outcome-open-port", "GV4002", "record Box<T>{T x;} int Get(Box x){return x.x;} public int main(int n){return n;}"),
        ("outcome-open-field", "GV4004", "record Box<T>{T x;} record R{Box x;} public int main(int n){return n;}"),
        ("outcome-open-local", "GV2003", "record Box<T>{T x;} public int main(int n){Box b=Box<int>(n);return b.x;}"),
    ];

    static (string Id, string Code, string Body)[] InvalidCollections() => [
        ("array-constructor-list", "MS2005", "public int main(int n){return Count(int[](n,2,3));}"),
        ("array-constructor-nonempty", "MS2005", "public int main(int n){return Count(int[](n));}"),
        ("array-range", "GV2031", "public int main(int n){var a=Append(int[](),n);return a[0..1][0];}"),
        ("array-range-empty", "GV2031", "public int main(int n){var a=Append(int[](),n);return Count(a[..]);}"),
        ("array-slice", "MS5108", "public int main(int n){var a=Append(int[](),n);return Count(Slice(a,0,1));}"),
        ("array-wrong-item", "MS5108", "public int main(int n){return Count(Append(int[](),true));}"),
        ("array-count-number", "MS5108", "public int main(int n){return Count(n);}"),
        ("array-count-text", "MS5108", "public int main(int n){return Count(\"abc\");}"),
        ("array-count-arity", "MS5107", "public int main(int n){return Count(int[](),n);}"),
        ("array-append-target", "MS5106", "public int main(int n){return Count(Append(n,n));}"),
        ("array-append-arity", "MS5107", "public int main(int n){return Count(Append(int[]()));}"),
        ("array-index-type", "GV2032", "public int main(int n){return Count(ReplaceAt(int[](),true,n));}"),
        ("array-replace-type", "MS5108", "public int main(int n){return Count(ReplaceAt(int[](),0,true));}"),
        ("array-replace-arity", "MS5107", "public int main(int n){return Count(ReplaceAt(int[](),0));}"),
        ("array-unknown", "GV2084", "public int main(int n){return Count(Unknown[]());}"),
        ("array-unknown-type", "MS2001", "public int main(int n){return Count(Unknown<int>[]());}"),
        ("array-index-bool", "GV2032", "public int main(int n){var a=int[]();return a[true];}"),
        ("array-distance-bool", "GV2032", "public int main(int n){var a=int[]();return a[^true];}"),
        ("array-replace-distance", "MS2005", "public int main(int n){var a=int[]();return Count(ReplaceAt(a,^1,n));}"),
        ("array-append-distance", "MS2005", "public int main(int n){var a=int[]();return Count(Append(a,^n));}"),
        ("array-equality", "MS5108", "public int main(int n){return if(int[]()==int[]()){1}else{0};}"),
        ("array-typed-mismatch", "MS3058", "public int main(int n){int[] a=bool[]();return 0;}"),
        ("array-mismatch", "MS3058", "public int main(int n){var a=int[]();a=bool[]();return 0;}"),
        ("array-mutable", "GV2075", "public int main(int n){var a=int[]();a[0]=n;return a[0];}"),
        ("array-foreach-type", "GV2034", "public int main(int n){var a=int[]();foreach(bool b in a){return n;}return 0;}"),
        ("array-foreach-index", "GV2035", "public int main(int n){var a=int[]();foreach(int i in a){i=3;}return 0;}"),
        ("array-length", "MS5108", "public int main(int n){var a=int[]();return Length(a);}"),
        ("array-optional", "MS5108", "public int main(int n){var a=int[]();return Optional(true,a).hasValue;}"),
        ("array-nested", "GV2030", "public int main(int n){return Count(int[][]());}"),
        ("array-parameter-type", "MS3058", "int F(int[] x){return x[0];} public int main(int n){return F(bool[]());}"),
        ("array-return-type", "MS3058", "int[] F(int n){return bool[]();} public int main(int n){return Count(F(n));}"),
        ("array-open-right", "GV2031", "public int main(int n){var x=Append(int[](),n);return x[0..];}"),
        ("array-open-left", "GV2031", "public int main(int n){var x=Append(int[](),n);return x[..1];}"),
        ("array-count-range", "GV2031", "public int main(int n){var x=Append(int[](),n);return Count(x[0..1]);}"),
        ("array-ctor-two", "MS2005", "public int main(int n){return Count(int[](1,2));}"),
        ("array-bit-return", "MS5109", "public int main(int n){return n[1];}"),
        ("array-dot", "MS2001", "public int main(int n){var x=Append(int[](),n);return x.[0];}"),
        ("array-recursive", "GV2087", "record R{R[] list;} public int main(int n){return n;}"),
        ("array-unknown-pair", "MS2004", "public int main(int n){return Count(Unknown<int,bool>[]());}"),
        ("array-unknown-nested", "MS2001", "public int main(int n){return Count(Unknown<Box<int>>[]());}"),
        ("array-unknown-call", "MS2001", "public int main(int n){return Unknown<int>(n);}"),
        ("array-unknown-args", "MS2001", "public int main(int n){return Unknown<int,bool>(n);}"),
        ("array-scalar-angle", "MS2001", "public int main(int n){return Count(int<bool>[]());}"),
        ("array-ordinary-angle", "MS2001", "int F(int n){return n;} public int main(int n){return F<int>(n);}"),
        ("array-helper-angle", "MS2001", "int F(int n){return n;} public int main(int n){return Count(F<int>[]());}"),
        ("array-record-angle", "MS2001", "record R{int n;} public int main(int n){return Count(R<int>[]());}"),
        ("array-ctor-angle", "MS2001", "record R{int n;} public int main(int n){return R<int>(n).n;}"),
        ("array-open", "GV2084", "record R<T>{T n;} public int main(int n){return Count(R[]());}"),
        ("array-unknown-payload", "GV2084", "record R<T>{T n;} public int main(int n){return Count(R<Unknown>[]());}"),
        ("array-generic-arity", "GV2084", "record R<T>{T n;} public int main(int n){return Count(R<int,bool>[]());}"),
        ("array-unbound-local", "MS2003", "public int main(int n){Unknown<int>[] v=int[]();return n;}"),
        ("array-unknown-local", "GV2084", "public int main(int n){Unknown[] v=int[]();return n;}"),
        ("array-unknown-result", "MS2002", "Unknown<int>[] M(int n){return int[]();} public int main(int n){return n;}"),
        ("array-unknown-parameter", "MS2001", "int F(Unknown<int> x){return 0;} public int main(int n){return n;}"),
        ("array-not-callable", "MS2001", "public int main(int n){return n<int>(2);}"),
        ("array-annotated-unknown", "MS2003", "public int main(int n){Unknown<int> a=3;return a;}"),
        ("array-annotated-unknown-items", "MS2003", "public int main(int n){Unknown<int>[] a=int[]();return Count(a);}"),
        ("array-annotated-unknown-args", "MS2003", "public int main(int n){Unknown<int,bool>[] a=int[]();return Count(a);}"),
        ("array-annotated-unknown-outer", "MS2003", "public int main(int n){Unknown<Box<int>>[] a=int[]();return Count(a);}"),
        ("array-annotated-after-local", "MS2003", "public int main(int n){var t=1;Unknown<int>[] a=int[]();return Count(a);}"),
        ("array-annotated-conflict", "MS3058", "record Box<T>{T x;} public int main(int n){Box<int> a=Box<bool>(false);return a.x;}"),
        ("array-annotated-field", "MS2001", "record R{Unknown<int> x;} public int main(int n){return n;}"),
        ("array-annotated-column", "MS2001", "record R{Unknown<int>[] x;} public int main(int n){return n;}"),
        ("array-annotated-helper", "MS2002", "Unknown<int> F(int n){return n;} public int main(int n){return n;}"),
        ("array-annotated-argument", "MS2001", "int F(Unknown<int>[] a){return 1;} public int main(int n){return n;}"),
        ("array-annotated-closed", "MS2001", "record Box{int a;} int F(Box<int>[] a){return 1;} public int main(int n){return n;}"),
        ("array-local-type", "MS3058", "record Box<T>{T x;} public int main(int n){Box<bool>[] a=Box<int>[]();return Count(a);}"),
        ("array-local-utf16", "MS5100", "record Pair<T>{T v;} public int main(int n){Pair<string> a=Pair<string>(\"😀\");Pair<int> b=Pair<int>(n);return b.missing;}"),
    ];

    static (string Id, string Code, string Body)[] InvalidGenericFields() => [
        ("field-closed", "GV2085", "record Box<T>{T x;} record Group<T>{Box<int> x;} public int main(int n){return n;}"),
        ("field-closed-extra", "GV2085", "record Box<T>{T x;} record Group<T>{Box<int> x;T v;} public int main(int n){return n;}"),
        ("field-inner", "GV2085", "record Box<T>{T x;} record Group<T>{Box<Box<T>> x;} public int main(int n){return n;}"),
        ("field-metadata-bool", "GV2085", "record Group<T>{bool[] a;T b;} public int main(int n){return n;}"),
        ("field-metadata-string", "GV2085", "record Group<T>{string s;T b;} public int main(int n){return n;}"),
        ("field-self", "GV2085", "record Group<T>{Group<T> next;} public int main(int n){return n;}"),
        ("field-self-array", "GV2085", "record Group<T>{Group<T>[] next;} public int main(int n){return n;}"),
        ("field-missing-second", "GV2085", "record Box<T>{T x;} record Group<T,U>{Box<T> x;U y;} public int main(int n){return n;}"),
        ("field-both-same", "GV2085", "record Pair<A,B>{A x;B y;} record Group<T>{Pair<T,T> x;} public int main(int n){return n;}"),
        ("field-swapped", "GV2085", "record Pair<A,B>{A x;B y;} record Group<T,U>{Pair<U,T> x;} public int main(int n){return n;}"),
        ("field-undeclared", "MS2001", "record Group<T>{Missing<T> x;} public int main(int n){return n;}"),
        ("field-unknown-type", "GV2085", "record Box<T>{T x;} record Group<T>{Box<Missing> x;} public int main(int n){return n;}"),
        ("field-array-fallback", "GV2084", "T Id<T>(T x){return x;} public int main(int n){return Id(Append(int[](),n))[0];}"),
        ("field-array-explicit", "GV2030", "T Id<T>(T x){return x;} public int main(int n){return Id<int[]>(Append(int[](),n))[0];}"),
        ("field-ignore-parameter", "GV2085", "record Row<T>{T x;} record Box<T>{Row<int> item;T other;} public int main(int n){return Box<int>(Row<int>(n),7).item.x;}"),
        ("field-bare-array", "GV2084", "T C<T>(T x){return x;} int F(int[] a){return Count(a);} public int main(int n){return F(C(Append(int[](),n)));}"),
        ("field-loop-type", "GV2033", "record Box<T>{T item;} public int main(int n){var a=Append(Box<int>[](),Box<int>(n));var s=0;foreach(Box<int> b in a){s+=b.item;}return s;}"),
        ("field-loop-type-mismatch", "GV2033", "record Box<T>{T item;} public int main(int n){var a=Append(Box<int>[](),Box<int>(n));var s=0;foreach(Box<bool> b in a){s+=1;}return s;}"),
        ("field-loop-type-unknown", "GV2033", "record Box<T>{T item;} public int main(int n){var a=Append(Box<int>[](),Box<int>(n));var s=0;foreach(Unknown<int> b in a){s+=1;}return s;}"),
        ("field-cross", "MS3058", "record Group<T>{T[] rows;} public int main(int n){var a=Group<int>(int[]());a=Group<bool>(bool[]());return Count(a.rows);}"),
        ("field-wrong", "MS5108", "record Group<T>{T[] rows;} public int main(int n){return Count(Group<int>(bool[]()).rows);}"),
        ("field-cycle", "GV2085", "record A<T>{B<T> b;} record B<T>{A<T> a;} public int main(int n){return n;}"),
        ("field-cycle-array", "GV2085", "record A<T>{B<T>[] b;} record B<T>{A<T> a;} public int main(int n){return n;}"),
        ("field-unknown", "MS5100", "record Row<T>{T x;} record Box<U>{Row<U> item;} public int main(int n){return Box<int>(Row<int>(n)).item.no;}"),
        ("field-wrong-child", "MS5108", "record Row<T>{T x;} record Box<U>{Row<U> item;} public int main(int n){return Box<int>(Row<bool>(true)).item.x;}"),
        ("field-unknown-parameter", "MS2001", "record Box<T>{Missing<T> x;} public int main(int n){return n;}"),
        ("field-reverse-missing", "GV2085", "record R<X>{X a;} record Box<T>{R<bool> x;T b;} public int main(int n){return n;}"),
        ("field-loop-3", "GV2085", "record A<T>{B<T> x;} record B<T>{C<T> x;} record C<T>{A<T> x;} public int main(int n){return n;}"),
        ("field-loop-names", "GV2085", "record A<T>{int a;B<T> x;} record B<U>{A<U> x;} public int main(int n){return n;}"),
        ("field-loop-parent", "GV2085", "record A<T>{B<T> x;} record B<T>{C<T> x;} record C<T>{B<T> x;} public int main(int n){return n;}"),
        ("field-loop-branch", "GV2085", "record Short<T>{T item;} record A<T>{Short<T> f;B<T> x;} record B<T>{A<T> x;} public int main(int n){return n;}"),
        ("field-loop-right", "GV2085", "record A<T>{B<T> x;} record B<T>{A<T>[] x;} public int main(int n){return n;}"),
        ("field-loop-both", "GV2085", "record A<T>{B<T>[] x;} record B<U>{A<U>[] x;} public int main(int n){return n;}"),
        ("field-loop-pair", "GV2085", "record A<T,U>{B<T,U> x;} record B<V,W>{A<V,W> x;} public int main(int n){return n;}"),
        ("field-loop-order", "GV2085", "record R{int x;} record A<T>{B<T> x;} record B<T>{A<T> x;} public int main(int n){return n;}"),
        ("field-shadow", "GV2085", "record Row<T>{T item;} record Group<U>{Row<T> x;} public int main(int n){return n;}"),
        ("field-nested-fixed", "GV2085", "record Row<T>{T item;} record Group<U>{Row<Row<U>> x;} public int main(int n){return n;}"),
        ("field-pair-flag", "GV2085", "record Split<A,B>{bool[] x;A y;B z;} public int main(int n){return n;}"),
    ];

    static readonly (string Id, string Code, string Body)[] Malformed = [
        ("lambda-arity", "MS5107", "public int main(int n){var read=(int x)=>x;return read();}"),
        ("lambda-type", "MS5108", "public int main(int n){var read=(int x)=>x;return read(true);}"),
        ("lambda-escape", "GV2037", "public int main(int n){var o=Optional(n!=0,36/n);var read=()=>o.value;return read;}"),
        ("lambda-scope", "MS5105", "public int main(int n){var read=(int x)=>x;return x;}"),
        ("operation-wrong-owner", "GV2011", "record R{int x;operation int F(){return self.x;}} record S{int x;} public int main(int n){return S(n).F();}"),
        ("operation-duplicate", "MS5103", "record R{int x;operation int F(){return self.x;}operation int F(){return 1;}} public int main(int n){return n;}"),
        ("generic-text-argument", "MS5108", "private T Id<T>(T x){return x;} public int main(int n){return Length(Concat(Id(FormatInt(n)),false));}"),
        .. InvalidGenericFields(),
        .. InvalidCollections(),
        ("format-argument", "MS5108", "public int main(){return Length(FormatInt(true));}"),
        ("generic-local-unknown", "GV2084", "record Box<T>{T x;} public int main(int n){/*🎸*/ Box<Missing> a=Box<int>(n);return n;}"),
        ("generic-parameter-arity", "GV2084", "record Box<T>{T x;} int F(Box<int,int> a){return 1;} public int main(){return 0;}"),
        ("generic-field-nested", "GV2084", "record Box<T>{T x;} record R{Box<Box<Missing>> a;} public int main(){return 0;}"),
        ("generic-result-unknown", "GV2084", "record Box<T>{T x;} Box<Missing> F(int n){return Box<int>(n);} public int main(){return 0;}"),
        ("generic-empty-parameter", "MS2001", "record Box<T>{T x;} int F(Box<> a){return 0;} public int main(){return 0;}"),
        ("generic-field-comma", "MS2001", "record Box<T>{T x;} record R{Box<int,> a;} public int main(){return 0;}"),
        ("generic-result-open", "MS2002", "record Box<T>{T x;} Box<int F(int n){return Box<int>(n);} public int main(){return 0;}"),
        ("generic-local-empty", "MS2003", "record Box<T>{T x;} public int main(){Box<> a=Box<int>(1);return 0;}"),
        ("generic-local-comma", "MS2003", "record Box<T>{T x;} public int main(){Box<int,> a=Box<int>(1);return 0;}"),
        .. InvalidOutcomes(),
        ("generic-operator", "GV2082", "T Id<T>(T x){return x+1;} public int main(int n){return Id(n);}"),
        ("generic-unused", "GV2082", "T Id<T>(T x){return x+1;} public int main(int n){return n;}"),
        ("generic-conflict", "GV2084", "T Pick<T>(bool ok,T a,T b){return if(ok){a}else{b};} public int main(int n){return Pick(n>0,n,true);}"),
        ("generic-constant", "GV2085", "int F<T>(T x){return 3;} public int main(int n){return F(n);}"),
        ("generic-wrong-argument", "MS5108", "T Copy<T>(T x){return x;} public int main(int n){return Copy<int>(true);}"),
        ("generic-wrong-last", "MS5108", "T Pick<T>(bool b,T a,T x){return if(b){a}else{x};} public int main(int n){return Pick<int>(n>0,n,true);}"),
        ("generic-unknown", "GV2084", "T Alias<T>(T x){return x;} public int main(int n){return Alias<T>(n);}"),
        ("generic-wrong-count", "GV2084", "T A<T>(T x){return x;} public int main(int n){return A<int,bool>(n);}"),
        ("generic-public", "GV2085", "public T A<T>(T x){return x;} public int main(int n){return A(n);}"),
        ("generic-return", "GV2082", "T A<T>(T x){return 1;} public int main(int n){return A(n);}"),
        ("generic-select", "GV2082", "T F<T>(T x){return x.value;} public int main(int n){return n;}"),
        ("generic-abstract-test", "GV2082", "T F<T>(T x){return if(x){x}else{x};} public int main(int n){return F(n);}"),
        ("generic-cycle", "GV2083", "T F<T>(T x){return F<T>(x);} public int main(int n){return n;}"),
        ("generic-constructor-inference", "GV2084", "record Box<T>{T value;} public int main(int n){return Box(n).value;}"),
        ("generic-product-type", "MS5108", "record Box<T>{T value;} public int main(int n){return Box<int>(true).value;}"),
        ("generic-product-field", "MS5100", "record Box<T>{T item;} public int main(int n){return Box<int>(n).missing;}"),
        ("generic-arity", "MS5107", "record Pair<T>{T first;T second;} public int main(int n){return Pair<int>(n).second;}"),
        ("generic-unused-parameter", "GV2085", "record Box<T>{int a;} public int main(int n){return Box<int>(n).a;}"),
        ("generic-unknown-type", "GV2084", "record Box<T>{T a;} public int main(int n){return Box<Missing>(n).a;}"),
        ("generic-extra-type", "GV2084", "record Box<T>{T a;} public int main(int n){return Box<int,int>(n).a;}"),
        ("generic-fixed-field", "GV2085", "record Generic<T>{T x;string y;} public int main(int n){return Generic<int>(n,\"a\").x;}"),
        ("generic-fixed-char", "GV2085", "record Generic<T>{T x;char y;} public int main(int n){return Generic<int>(n,'a').x;}"),
        ("generic-public-type", "GV2085", "public record Generic<T>{T x;} public int main(int n){return Generic<int>(n).x;}"),
        ("generic-fixed-pair", "GV2085", "record Pair<A,B>{A x;B y;bool flag;} public int main(int n){return Pair<int,int>(n,n,true).x;}"),
        ("generic-same-variables", "GV2085", "record Pair<A,A>{A x;A y;} public int main(int n){return n;}"),
        ("generic-nominal-port", "MS3058", "record Box<T>{T x;} int F(Box<int> x){return x.x;} public int main(int n){return F(Box<bool>(true));}"),
        ("generic-branch-type", "MS5108", "record Box<T>{T x;} public int main(int n){var x=if(n>0){Box<int>(n)}else{Box<bool>(true)};return x.x;}"),
        ("generic-infer-many", "GV2084", "T Id<T>(T x){return x;} public int main(int n){return Id(1,2);}"),
        ("generic-infer-zero", "GV2084", "T Id<T>(T x){return x;} public int main(int n){return Id();}"),
        ("generic-explicit-zero", "MS5107", "T Id<T>(T x){return x;} public int main(int n){return Id<int>();}"),
        ("generic-unknown-argument", "GV2084", "T Id<T>(T x){return x;} public int main(int n){return Id<Missing>(n);}"),
        ("generic-assignment", "MS3058", "record Box<T>{T x;} public int main(int n){var a=Box<int>(n);a=Box<bool>(true);return a.x;}"),
        ("generic-field-utf16", "MS5100", "record Box<T>{T x;} public int main(int n){return Box<int>(n).x+Box<string>(\"🎸\").missing;}"),
        ("generic-fresh", "GV2085", "record R{int x;} record Box<R>{R a;} public int main(int n){return Box<int>(n).a;}"),
        ("generic-fixed-record", "GV2085", "record P{int a;} T Echo<T>(T x,P y){return x;} public int main(int n){return Echo(n,P(n));}"),
        ("generic-nested-port", "MS5108", "record Box<T>{T x;} public int main(int n){return Box<Box<int>>(Box<bool>(true)).x.x;}"),
        ("generic-explicit-mismatch", "MS3058", "record Box<T>{T x;} T Copy<T>(T x){return x;} public int main(int n){return Copy<Box<int>>(Box<bool>(true)).x;}"),
        ("generic-same-layout", "MS3058", "record A{int x;} record B{int x;} record Box<T>{T item;} int F(Box<A> a){return a.item.x;} public int main(int n){return F(Box<B>(B(n)));}"),
        ("missing-expression", "MS2004", "public int main(){return 1 + ;}"),
        ("missing-brace", "MS2001", "public int main(){return 2;"),
        ("comment-edit", "MS2001", "/*🎸*/ public int main(){return (3 + 4;}"),
        ("bad-character", "MS1001", "public int main(){return @;}"),
        ("missing-call-argument", "MS2005", "public int main(){return F(1,,2);} int F(int x,int y){return x+y;}"),
        ("unclosed-comment", "MS1002", "public int main(){return 1;} /*unfinished"),
        ("wrong-record", "MS3058", "record A { int x; } record B {int x;} int F(A a){return a.x;} public int main(int n){return F(B(n));}"),
        ("wrong-update", "MS5108", "public int main(int n){var y=n;y+=true;return y;}"),
        ("readonly-parameter", "GV2043", "public int main(int n){n=n+1;return n;}"),
        ("wrong-assignment", "MS5109", "public int main(int n){var y=n;y=true;return y;}"),
        ("record-result-type", "MS3058", "record P{int a;int b;} record Q{int a;int b;} P Wrap(int x){return Q(x,7);} public int main(int n){return Wrap(n).b;}"),
        ("unknown-write", "GV2043", "public int main(int n){x=3;return n;}"),
        ("escaped-index", "MS5105", "public int main(int n){var y=0;for(var i=0;i<n;i++){y+=1;}return i;}"),
        ("changed-bound", "GV2034", "public int main(int n){var y=n;for(var i=0;i<y;i++){y+=i;}return y;}"),
        ("wrong-increment", "GV2033", "public int main(int n){var y=0;for(var i=0;i<n;j++){y+=1;}return y;}"),
        ("wrong-test", "GV2033", "public int main(int n){var y=0;for(var i=0;j<n;i++){y+=1;}return y;}"),
        ("boolean-bound", "GV2034", "public int main(int n){var y=0;for(var i=0;i<true;i++){y+=1;}return y;}"),
        ("assigned-index", "GV2043", "public int main(int n){var y=0;for(var i=0;i<n;i++){y+=i;i++;}return y;}"),
        ("escaped-arm", "MS5105", "public int main(int n){var x=7;if(n==0){var y=2;x=y;}return y;}"),
        ("loop-type", "GV2033", "public int main(int n){var s=0;for(bool i=0;i<n;i++){s++;}return s;}"),
        ("unreachable-branch", "GV2041", "public int main(int n){if(n){return 7;}else{return 1;}return 2;}"),
        ("illegal-escape", "GV2020", "public int main(){return Length(\"bad\\q\");}"),
        ("high-surrogate", "GV2020", "public int main(){return Length(\"bad\\uD83C\");}"),
        ("low-surrogate", "GV2020", "public int main(){return Length(\"bad\\uDFB8\");}"),
        ("nonpair-surrogate", "GV2020", "public int main(){return Length(\"bad\\uD83C\\u0042\");}"),
        ("length-kind", "MS5108", "public int main(){return Length(4);}"),
        ("point-kind", "MS5108", "public int main(){return CodePointAt(\"a\",false);}"),
        ("point-arity", "MS5107", "public int main(){return CodePointAt(\"a\");}"),
        ("wrong-string-result", "MS5109", "public int main(){return \"wrong\";}"),
        ("wrong-char-result", "MS5109", "public int main(){return \"abc\"[0];}"),
        ("foreach-kind", "GV2034", "public int main(){var v=0;foreach(int c in \"ab\"){v++;}return v;}"),
        ("foreach-input", "GV2034", "public int main(){var v=0;foreach(var c in 4){v++;}return v;}"),
        ("foreach-write", "GV2043", "public int main(){var v=0;foreach(var c in \"ab\"){c='b';v++;}return v;}"),
        ("wrong-text-rebind", "MS5109", "public int main(){string s=\"abc\";s=1;return Length(s);}"),
        ("escaped-block", "MS5105", "public int main(int n){{var y=n;}return y;}"),
        ("shadowed-binding", "MS5104", "public int main(int n){var x=0;{var x=3;}return x;}"),
        ("partial-return", "GV2040", "public int main(int n){if(n==0){return 1;}}"),
        ("unbound-break", "GV2042", "public int main(int n){break;return 1;}"),
        ("unbound-continue", "GV2042", "public int main(int n){continue;return 1;}"),
        ("after-break", "GV2041", "public int main(int n){var y=0;for(var i=0;i<n;i++){break;y++;}return y;}"),
        ("after-continue", "GV2041", "public int main(int n){var y=0;for(var i=0;i<n;i++){continue;y++;}return y;}"),
        ("type-mismatch", "MS5109", "public int main(int x){bool ok=x;return 1;}"),
        ("not-a-record", "MS5100", "public int main(int x){return x.missing;}"),
        ("unknown", "MS5105", "public int main(int n){return n + missing;}"),
        ("integer-not", "MS5108", "public int main(int n){return if (!n) { 2 } else { 3 };}"),
        ("integer-and", "MS5108", "public int main(int n){return if (n && 1) { 2 } else { 3 };}"),
        ("trailing-parameter", "MS2005", "int F(int n,){return n;} public int main(){return F(2);}"),
        ("trailing-argument", "MS2005", "int F(int n){return n;} public int main(){return F(2,);}"),
        ("unreachable", "GV2041", "public int main(){return 1;return 2;}"),
        ("reserved-sum", "MS5103", "int Sum(int a,int b){return a+b;} public int main(){return Sum(7,3);}"),
        ("reserved-unreached", "MS5103", "/*🎸*/ int Widen(int x){return x;} public int main(){return 1;}"),
        ("reserved-length", "MS5103", "int Length(){return 3;} public int main(){return 0;}"),
        ("reserved-write", "MS5103", "int write(){return 0;} public int main(){return 1;}"),
        ("reserved-parameter", "MS5104", "public int main(int Sum){return Sum;}"),
        ("reserved-binding", "MS5104", "public int main(){var Sum=1;return Sum;}"),
        ("reserved-record", "GV2004", "record Sum{int x;} public int main(){return 1;}"),
        ("reserved-local", "MS5104", "public int main(){var main=1;return main;}"),
        ("bad-branch", "MS5108", "public int main(int n){return if (n > 0) { 2 } else { false };}"),
        ("bad-return", "MS5109", "public int main(int n){return n == 0;}"),
        ("bad-argument", "MS5108", "int F(int x){return x;} public int main(){return F(true);}"),
        ("arity", "MS5107", "int F(int x){return x;} public int main(){return F(1,2);}"),
        ("nested-depth", "GV2004", RecordChain(RecordLayout.MaxDepth + 1, false)),
        ("nested-leading-cycle", "GV2004", "record C{A a;} record A{B b;} record B{A a;} public int main(int n){return n;}"),
        ("duplicate-field", "GV2004", "record A{int x;int x;} public int main(int n){return n;}"),
        ("binary-right", "MS5108", "public int main(int n){return n+true;}"),
        ("binary-left", "MS5108", "public int main(int n){return true+n;}"),
        ("logical-right", "MS5108", "public int main(int n){return if(true&&1){7}else{8};}"),
        ("nested-unknown-field", "MS5100", "record Row{int x;} record Envelope{Row row;} public int main(int x){return Envelope(Row(x)).row.missing;}"),
        ("nested-wrong-type", "MS5108", "record Row{int x;} record Envelope{Row row;} public int main(int x){return Envelope(x).row.x;}"),
        ("nested-wrong-record", "MS5108", "record Row{int x;} record Col{int x;} record Envelope{Row row;} public int main(int x){return Envelope(Col(x)).row.x;}"),
        ("nested-cycle", "GV2004", "record A{B b;} record B{A a;} public int main(int n){return n;}"),
        ("nested-self", "GV2004", "record A{A a;} public int main(int n){return n;}"),
        ("nested-missing-type", "GV4004", "record A{Unknown x;} public int main(int n){return n;}"),
        ("nested-return-type", "MS5109", "record A{bool x;int y;} record B{A field;} public int main(int n){var v=B(A(true,n));return v.field;}"),
        ("projection-crlf", "MS5100", "record Box{int x;}\r\npublic int main(int n){\r\nreturn Box(n). /*🎸*/ missing;}"),
        ("escape-utf16", "GV2020", "public int main(){return Length(\"🎸bad\\q\");}"),
        ("escape-crlf", "GV2020", "/*🎸*/\r\npublic int main(){return Length(\"🎸x\\uD800\");}"),
        ("box-field", "MS5100", "record Box{int item;} public int main(int n){return Box(n).missing;}"),
        ("box-utf16", "MS5100", "/*🎸*/ record Box{int item;} public int main(int n){return Box(n). /*🎸*/ missing;}"),
        ("box-local", "MS5100", "record Box{int item;} public int main(int n){var b=Box(n);return b.missing;}"),
        ("field", "MS5100", "record P { int x; } public int main(){return P(1).y;}"),
        ("field-arity", "MS5107", "record P { int x; int y; } public int main(){return P(1).x;}"),
        ("duplicate-parameter", "MS5104", "public int main(int x,int x){return x;}"),
        ("duplicate-local", "MS5104", "public int main(){var x=1; var x=2; return x;}"),
        ("duplicate-procedure", "MS5103", "int F(){return 1;} int F(){return 2;} public int main(){return F();}"),
        ("tail-wrong-way", "MS5110", "int F(int n){if(n<=0){return 7;}return F(n+1);} public int main(int n){return F(n);}"),
        ("tail-post", "MS5110", "int F(int n){if(n<=0){return 7;}return 1+F(n-1);} public int main(int n){return F(n);}"),
        ("tail-no-step", "MS5110", "int F(int n){if(n<=0){return 1;}return F(n-0);} public int main(int n){return F(n);}"),
        ("tail-variable-step", "MS5110", "int F(int n,int step){if(n<=0){return 1;}return F(n-step,step);} public int main(int n){return F(n,1);}"),
        ("tail-moving-end", "MS5110", "int F(int n,int end){if(n>=end){return 1;}return F(n+1,end+1);} public int main(int n){return F(0,n);}"),
        ("tail-disjunct", "MS5110", "int F(int n){if(n>0 || n==0){return F(n-1);}return 1;} public int main(int n){return F(n);}"),
        ("tail-double", "MS5110", "int F(int n){if(n<=0){return F(n-1);}return F(n-1);} public int main(int n){return F(n);}"),
        ("tail-record", "MS5110", "record P{int x;} int F(int n,P x){if(n<=0){return x.x;}return F(n-1,x);} public int main(int n){return F(n,P(1));}"),
        ("tail-reversed", "MS5110", "int F(int n){if(0>=n){return 1;}return F(n-1);} public int main(int n){return F(n);}"),
        ("tail-wrong-test", "MS5110", "int F(int n){if(n<1){return 1;}return F(n-1);} public int main(int n){return F(n);}"),
        ("recursive", "MS5110", "int F(int x){return F(x);} public int main(){return F(3);}"),
        ("cycle", "MS5110", "int F(int x){return G(x);} int G(int x){return F(x);} public int main(){return F(3);}"),
        ("upper-limit", "MS5109", "public int main(){return 2147483648;}"),
        ("lower-limit", "MS5109", "public int main(){return -2147483649;}")
    ];

    static Observation Execute(EntryRunner oracle, string file, int[] arguments)
    {
        object[] inputs = [.. arguments.Cast<object>()];
        Observation Run(bool prepared)
        {
            try
            {
                var result = (int)(prepared ? oracle.Run(inputs) : oracle.RunChecked(inputs));
                return new(file, arguments, 0, result);
            }
            catch (Exception error) when (ScalarRunner.Classify(error) is { } failure)
            {
                return new(file, arguments, (int)failure + 1, 0);
            }
        }
        var expected = Run(false);
        Require(expected == Run(true), $"Reference modes disagree in {file}({string.Join(", ", arguments)})");
        return expected;
    }

    static void Compare(string root, string work)
    {
        var model = Build(root, "Browser", "Browser.main", "Playground.ErrorOffset", "Playground.DiagnosticBytes");
        var reopened = EntryPackage.Read(model.Write());
        var emit = Runner(reopened, "Browser.main");
        var offset = Runner(reopened, "Playground.ErrorOffset");
        File.WriteAllBytes(Path.Combine(work, "browser.json"), reopened.Write());
        List<Observation> tests = [];
        List<object> sources = [];
        int accepted = 0;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var examples = comparison switch
        {
            "StandardLibrary" => StandardLibrary.Examples().Concat(StandardLibrary.Modules(root))
                .Concat(StandardLibrary.ComputedText(root)).Concat(StandardLibrary.Collections(root)),
            "Records" => new[] { Sample("union-selection", "union Choice{None();Some(int item);} public int main(int n){return Choice.Some(n) switch{None()=>0,Some(x)=>x};}") },
            "Generics" => new[] { Sample("generic-relay", "private T Id<T>(T x){return x;} private U Relay<U>(U x){return Id<U>(x);} public int main(int n){return Relay(n);}") },
            _ => Examples().Concat(Modules(root))
        };
        if (comparison is "Records" or "Generics")
            examples = examples.Concat(new[] { Unary("identity", "x"), Unary("overflow", "x+1"),
                Unary("divide", "42/x"), Unary("bounds", "CodePointAt(\"ab\",x)"), Unary("require", "Require(x>0,x)") });
        foreach (var example in examples)
        {
            Require(names.Add(example.Id), $"Duplicate program image name {example.Id}");
            byte[] image = (byte[])emit.Run([example.Source]);
            int at = (int)offset.Run([example.Source]);
            Require(image.Length != 0 && at == -1, $"Give rejected {example.Id} at {at}");
            Require(image.SequenceEqual((byte[])emit.RunChecked([example.Source])),
                $"Prepared and checked byte emission differ for {example.Id}");
            string file = example.Id + ".wasm";
            File.WriteAllBytes(Path.Combine(work, file), image);
            sources.Add(new { source = example.Source, file, offset = -1 });
            var oracle = Runner(Reference(example.Source, example.Entry), example.Entry);
            foreach (var args in example.Arguments) tests.Add(Execute(oracle, file, args));
            accepted++;
        }
        File.WriteAllText(Path.Combine(work, "cases.json"), JsonSerializer.Serialize(tests));

        int Refusal(string source, string id)
        {
            var image = (byte[])emit.Run([source]);
            int at = (int)offset.Run([source]);
            Require(image.Length == 0 && at >= 0 && at <= source.Length, $"Invalid refusal for {id} at {at}");
            sources.Add(new { source, file = (string?)null, offset = at });
            return at;
        }

        const string main = "public int main(int n){return n;}";
        (string Marked, string Problem)[] headers = [
            ("namespace Give.#; " + main, "error GV4001: Expected Identifier."),
            ("namespace Give#..Text; " + main, "error GV4001: Expected Semicolon."),
            ("namespace Give.#if; " + main, "error GV4001: Expected Identifier."),
            ("namespace Give.Text #" + main, "error GV4001: Expected Semicolon."),
            ("namespace A." + new string('x', 197) + "#; " + main, "error GV4001: Namespace exceeds"),
            ("namespace Give.Text; /*📦*/ #namespace B; " + main, "error MS2002:"),
            ("namespace Give.Text; #import Missing.Library; " + main, "Missing import 'Missing.Library'"),
            ("namespace Give.Text; internal int #main(int n){return n;}", "Unknown or inaccessible application entry"),
            ("namespace Give.Text; int #main(int n){return n;}", "Unknown or inaccessible application entry")
        ];
        // The records experiment predates qualified namespace support.
        if (comparison == "Records") headers = [("namespace #; " + main, "error GV4001: Expected Identifier.")];
        int locations = 0;
        foreach (var (marked, problem) in headers)
        {
            int at = marked.IndexOf('#');
            string source = marked.Remove(at, 1);
            Require(Refusal(source, marked) == at, $"Wrong refusal location in {marked}");
            try { Reference(source, "Give.Text.main"); }
            catch (InvalidDataException error) when (error.Message.Contains(problem, StringComparison.Ordinal))
            {
                if (problem.StartsWith("error ", StringComparison.Ordinal))
                {
                    Require(error.Message.Contains($"Sample.gv(1,{at + 1})", StringComparison.Ordinal),
                        $"Give offset {at} differs from {error.Message}");
                    locations++;
                }
                continue;
            }
            throw new InvalidDataException($"Reference accepted {source}, expected {problem}.");
        }
        var invalid = comparison switch
        {
            "StandardLibrary" => StandardLibrary.Malformed,
            null => Malformed,
            _ => []
        };
        foreach (var (id, code, body) in invalid)
        {
            string source = Header + body;
            int at = Refusal(source, id);
            try { Reference(source); }
            catch (InvalidDataException error) when (error.Message.Contains($"error {code}:", StringComparison.Ordinal))
            {
                // The browser returns a UTF-16 offset. Compare it with the exact
                // diagnostic, including CRLF and supplementary text on that line.
                var (line, column) = new SourceText(source).GetLinePosition(at);
                string expected = $"Sample.gv({line + 1},{column + 1}): error {code}:";
                Require(error.Message.Contains(expected, StringComparison.Ordinal),
                    $"{id}: Give offset {at} expected {expected}, got {error.Message}");
                locations++;
                continue;
            }
            throw new InvalidDataException($"Reference accepted {id}, expected {code}.");
        }
        if (comparison == null)
        {
            const string loop = "namespace Test; public int main(int n){var x=0;for(var i=0;i<n;i++){x=x*";
            foreach (string bad in new[] { "0.1", ")", "missing", "true" })
                Require(Refusal(loop + bad + ";}return x;}", bad) == loop.Length, $"Wrong loop body location for {bad}");
        }
        Require(Refusal("", "empty") == 0, "Expected empty input at offset zero");
        const string comment = "/*🎸*/\r\n";
        Require(Refusal(comment, "comment") == comment.Length, "Expected EOF after supplementary trivia");
        File.WriteAllText(Path.Combine(work, "sources.json"), JsonSerializer.Serialize(sources));
        Console.WriteLine($"Give compiled {accepted} programs in both execution modes. " +
            $"C# evaluated {tests.Count} calls including {tests.Count(t => t.Status != 0)} faults.");
        Console.WriteLine($"Both rejected {invalid.Length + headers.Length} invalid programs, matching {locations} UTF-16 offsets. " +
            $"Give also refused two empty edits.");
    }


    static void Tool(string? expected, params string[] arguments)
    {
        var info = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(info) ?? throw new IOException("Couldn't start dotnet");
        string error = process.StandardError.ReadToEnd().Trim();
        process.WaitForExit();
        if (expected == null)
            Require(process.ExitCode == 0, $"Backend control failed: {error}");
        else
        {
            Require(process.ExitCode == 1 && error.Contains(expected, StringComparison.Ordinal),
                $"Expected backend refusal '{expected}', exit {process.ExitCode}, stderr '{error}'");
            Console.WriteLine(error);
        }
    }

    static void CheckTools(string root, string work)
    {
        string bin = Path.Combine(root, "Experiments/Library/bin/Release/net10.0");
        string library = Path.Combine(bin, "Monad.Library.dll");
        string runtime = Path.Combine(bin, "Monad.Library.runtimeconfig.json");
        string plan = Path.Combine(AppContext.BaseDirectory, "PlanWasm.dll");
        void Plan(string name, string? expected)
        {
            string output = Path.Combine(work, (expected == null ? name : "refused-" + name) + ".wasm");
            Tool(expected, "exec", "--runtimeconfig", runtime, plan, "build",
                Path.Combine(work, name + ".json"), output);
            Require(File.Exists(output) == (expected == null), $"Unexpected PlanWasm output for {name}");
        }

        Plan("add", null);
        Plan("integers", null);
        Plan("compiler", "Monad.Computation.PlanDocument+Export. Path: $.exports[0]");
        Plan("body", "Invalid or unsupported operation 'call.Playground.Compile' at Browser.main.2 (text) -> bytes.");
        foreach (string name in new[] { "compiler", "SizeProbe", "TreeProbe" })
        {
            string output = Path.Combine(work, name);
            string failure = name == "compiler" ? "MS5299 Entry packages require a host." :
                $"MS5299 Cannot compile {name}.main to Wasm. Compiled Console does not support type 'bytes'. No image was published.";
            Tool(failure, library, "compile-plan", "--target", "wasm", Path.Combine(work, name + ".json"), output);
            Require(!Directory.Exists(output), $"Failed {name} deployment published an output directory");
        }
    }

    static void ProbeBackends(string root, string work)
    {
        string here = Path.Combine(root, "Experiments/SelfHosting/WasmCompiler");
        var compiler = Build(root, "Browser", "Browser.main");
        File.WriteAllBytes(Path.Combine(work, "compiler.json"), compiler.Write());
        // PlanWasm emits one integer operation per occurrence. Reuse its
        // scalar kernels for this closed package, with range checks in the host.
        NamedPlan Kernel(string name) => new(name, Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Argument, "Parameter", "int", [], [], [], Literal: 1),
            new(3, Form.Apply, name, "int", [1, 2], [], [])
        ], 3));
        File.WriteAllText(Path.Combine(work, "integers.json"), PlanDocument.Write([
            Kernel("Add"), Kernel("Sub"), Kernel("Mul"), Kernel("Mod"), Kernel("Less")
        ]));
        // PlanWasm can also try the entry body's computation document alone.
        var body = compiler.Analyze("Browser.main").Plan;
        File.WriteAllText(Path.Combine(work, "body.json"), PlanDocument.Write([new("Browser.main", body)]));
        var add = Reference(Header + "public int main(int n){return n + 3;}").Analyze("Sample.main").Plan;
        File.WriteAllText(Path.Combine(work, "add.json"), PlanDocument.Write([new("Increment", add)]));

        void Refuse(string id, EntryPackage package, string reason)
        {
            try { ConsoleWasm.Emit(package); }
            catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.Ordinal))
            {
                Console.WriteLine($"ConsoleWasm {id}: {error.Message}");
                return;
            }
            throw new InvalidDataException($"ConsoleWasm now emits {id}. Check the generated image and update GAPS.md.");
        }
        Refuse("compiler", compiler, "Invalid console entry signature.");
        foreach (string adapter in new[] { "SizeProbe", "TreeProbe" })
        {
            var package = Build(root, adapter, adapter + ".main");
            // Ensure the control exercises real work before checking deployment.
            var size = (int)Runner(package, adapter + ".main").Run([17]);
            Require(size > 0, $"{adapter} didn't consume source");
            File.WriteAllBytes(Path.Combine(work, adapter + ".json"), package.Write());
            Refuse(adapter, package, "type 'bytes'");
        }
        var digit = Build(root, "DigitProbe", "DigitProbe.main");
        File.WriteAllBytes(Path.Combine(work, "digit.wasm"), ConsoleWasm.Emit(digit));
        File.WriteAllBytes(Path.Combine(work, "digit.json"), digit.Write());

        // This is the input route of Targets/Program.cs, Kernel.Compile.
        // WasmEmitter itself only accepts a verified Flow.
        foreach (string unit in new[] { "Browser.gv", "Compiler.gv" })
        {
            var syntax = SyntaxTree.ParseText(File.ReadAllText(Path.Combine(here, unit)));
            var result = new Compilation(syntax).Emit();
            Require(!result.Success && result.Graph is null && result.Diagnostics[0].Code == "MS2002" &&
                result.Diagnostics[0].Span.Start == 0, $"Review the Flow frontend result for {unit}");
            Console.WriteLine($"WasmEmitter input {unit}: {syntax.SourceText.Format(result.Diagnostics[0]).Split('\n')[0]}");
        }
        var control = SyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, "examples/typed/contacts.msf")));
        var graph = new Compilation(control).Emit().Graph ?? throw new InvalidDataException("Missing control graph");
        Monad.Verifier.Verify(graph);
        File.WriteAllBytes(Path.Combine(work, "contacts.wasm"), WasmEmitter.Emit(graph, -1));
        CheckTools(root, work);
    }
}
