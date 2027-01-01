// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Contracts here are independent grants. Deriving them from a candidate plan
// would hide a change to receiver identity, groups, or the argument order.
static class Program
{
    const string Read = "Client.Read";
    static readonly HostBinding Http = new(new("host.Lib.Call", ["text"], "bytes", Effect.Ordered, "http"), "server");
    static readonly HostBinding Write = new(new("host.Log.Put", ["int"], "int", Effect.Ordered, "audit"), "ledger");
    static readonly HostBinding Peek = new(new("host.Log.Peek", ["int"], "int", Effect.Read));
    static int checks;

    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception(detail);
        checks++;
    }

    static void Reject(Action action, string reason, string? context = null)
    {
        try { action(); }
        catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.Ordinal))
        {
            checks++;
            return;
        }
        throw new Exception($"Expected rejection containing {reason} {context}".TrimEnd());
    }

    static EntryPackage RoundTrip(GivePackage build)
    {
        var payload = build.Model.Write();
        var model = EntryPackage.Read(payload);
        Check(model.Write().SequenceEqual(payload), "Package changed on replay");
        return model;
    }

    static object Run(EntryRunner runner, bool guided, object[] args, CancellationToken token = default) =>
        guided ? runner.Run(args, token) : runner.RunChecked(args, token);

    // Also usable with the previous reader and no access to the source files.
    static void Replay(EntryPackage model)
    {
        Check(model.Exports is [Read], "Unrequested helper entry");
        Reject(() => model.Link(["Lib.Get"], [Http]), "Lib.Get");
        Reject(() => model.Link([Read], []), Http.Contract.Name);
        foreach (var wrong in new[] {
            Http.Contract with { Inputs = ["int"] }, Http.Contract with { Output = "text" },
            Http.Contract with { Resource = "other" }, Http.Contract with { Groups = ["group"] }
        })
            Reject(() => model.Link([Read], [Http with { Contract = wrong }]), Http.Contract.Name);
        Reject(() => model.Link([Read], [new(new(Http.Contract.Name, ["text"], "bytes", Effect.Read))]), Http.Contract.Name);
        Reject(() => model.Link([Read], [Http with { Scope = null }]), "receiver");
        var link = model.Link([Read], [Http, Write])[Read];
        Check(link.Bindings.Count == 1 && link.Bindings.ContainsKey(Http.Contract.Name), "Extra grant");
        Reject(() => new EntryRunner(link with { Bindings = link.Bindings.Clear() }, (_, _) => 0), Http.Contract.Name);
        foreach (bool guided in new[] { false, true })
        {
            int attempts = 0;
            byte[] response = [0, 255, 42];
            var runner = new EntryRunner(link, (binding, args) =>
            {
                Check(binding == Http && args is ["source"], "Wrong endpoint");
                attempts++;
                return response;
            });
            Reject(() => Run(new EntryRunner(link, (_, _) => "not bytes"), guided, []), "bytes");
            var result = (byte[])Run(runner, guided, []);
            Check(attempts == 1 && result.SequenceEqual(response) && !ReferenceEquals(result, response), "Response ownership");
        }
    }

    static void Observe(LinkedEntry route, int n, object expected, params string[] events)
    {
        foreach (bool guided in new[] { false, true })
        {
            var seen = new List<string>();
            var runner = new EntryRunner(route, (binding, args) =>
            {
                int x = (int)args.Single();
                seen.Add($"{binding.Contract.Name.Split('.')[^1]}({x})");
                return x;
            });
            object value;
            try { value = Run(runner, guided, [n]); }
            catch (Exception e) when (expected is Type type && e.GetType() == type) { value = e.GetType(); }
            string context = $"{route.Entry.Name}({n}) guided={guided}: {value}, [{string.Join(", ", seen)}]";
            Check(value.Equals(expected) && seen.SequenceEqual(events), context);
        }
    }

    static void Local()
    {
        const string source = """
            namespace Log;
            ordered audit int Put(int x);
            read int Peek(int x);
            int Save(int x){return Put(x);}
            int First(int x,int unused){return Save(x);}
            int Twice(int x){return Save(x)+x;}
            record Pair{int value;int unused;}
            int Store(Pair p){return Save(p.value);}
            int Flag(int x){return if(x){Save(1)}else{Save(2)};}
            public serial int Guard(int n){var prior=10/n;return Flag(Peek(n));}
            int Batch(int n){
                var sum=0;
                for(var i=0;i<n;i++){var written=Save(i);sum=sum+i;}
                return sum;
            }
            public int Loop(int n){var ignored=Batch(n);return Save(-1);}
            public int Lazy(int n){return First(n,1/n);}
            public int Alias(int n){var x=Save(n);return x+x;}
            public int Separate(int n){return Save(n)+Save(n);}
            public int Shared(int n){return Twice(Peek(n));}
            public int Ignored(int n){var ignored=Save(n);return 9;}
            public int Product(int n){return Store(Pair(n,1/n));}
            public int Choice(int n){
                var head=Save(1);
                var body=if(n>0){Save(2)}else{Save(3)};
                var last=Save(4);
                return body;
            }
            public int Failed(int n){
                var first=Save(10/n);
                var maybe=if(n>0){Save(2)}else{0};
                return Save(3);
            }
            public serial int Gate(int n){var prior=10/n;return Save(7);}
            int WithFault(int n){var post=Save(5);return 10/n;}
            public int Partial(int n){var ignored=WithFault(n);return 20;}
            public int TwoFailures(int n){var post=Save(2147483647+n);return 1/(n-1);}
            public int Drain(int n){var post=Save(8);return 12/n;}
            """;
        var model = RoundTrip(new GivePackage([new(source, "Log.gv")]));
        var links = model.Link(model.Exports, [Write, Peek]);
        Observe(links["Log.Guard"], 0, typeof(DivideByZeroException));
        Observe(links["Log.Guard"], 1, 1, "Peek(1)", "Put(1)");
        Observe(links["Log.Loop"], 0, -1, "Put(-1)");
        Observe(links["Log.Loop"], 3, -1, "Put(0)", "Put(1)", "Put(2)", "Put(-1)");
        Observe(links["Log.Lazy"], 0, 0, "Put(0)");
        Observe(links["Log.Alias"], 7, 14, "Put(7)");
        Observe(links["Log.Separate"], 7, 14, "Put(7)", "Put(7)");
        Observe(links["Log.Shared"], 3, 6, "Peek(3)", "Put(3)");
        Observe(links["Log.Ignored"], 4, 9, "Put(4)");
        Observe(links["Log.Product"], 0, 0, "Put(0)");
        Observe(links["Log.Choice"], 1, 2, "Put(1)", "Put(2)", "Put(4)");
        Observe(links["Log.Choice"], 0, 3, "Put(1)", "Put(3)", "Put(4)");
        Observe(links["Log.Failed"], 0, typeof(DivideByZeroException));
        Observe(links["Log.Failed"], 2, 3, "Put(5)", "Put(2)", "Put(3)");
        Observe(links["Log.Gate"], 0, typeof(DivideByZeroException));
        Observe(links["Log.Gate"], 1, 7, "Put(7)");
        Observe(links["Log.Drain"], 0, typeof(DivideByZeroException), "Put(8)");
        Observe(links["Log.Partial"], 0, 20, "Put(5)");
        Observe(links["Log.TwoFailures"], 1, typeof(DivideByZeroException));
        Failures(links["Log.Choice"]);
    }

    static void Failures(LinkedEntry link)
    {
        foreach (bool guided in new[] { false, true })
        foreach (string mode in new[] { "before", "during", "fault" })
        {
            using var stop = new CancellationTokenSource();
            if (mode == "before") stop.Cancel();
            var failure = new IOException("ordered provider refused");
            var seen = new List<int>();
            var runner = new EntryRunner(link, (_, args) =>
            {
                seen.Add((int)args[0]);
                if (mode == "fault") throw failure;
                stop.Cancel();
                return args[0];
            });
            try { Run(runner, guided, [1], stop.Token); }
            catch (Exception error) when (mode == "fault" ? ReferenceEquals(failure, error) :
                       error is OperationCanceledException canceled && canceled.CancellationToken == stop.Token)
            {
                Check(mode == "before" ? seen.Count == 0 : seen is [1], $"Successor admitted after {mode}");
                continue;
            }
            throw new Exception($"Expected {mode} to stop the request");
        }
    }

    static void ProjectedArgument()
    {
        // An unused field fault must stay lazy even when the selected arm's
        // effect is required solely by resource order, without a value use.
        const string store = """
            namespace Store;
            ordered audit int Put(int n);
            public record Message{int id;int spare;}
            public int Post(Message m){return Put(m.id);}
            """;
        const string caller = """
            namespace Sender; import Store;
            ordered audit int Local(int n);
            public int Send(int n){
                var first=Local(1);
                var unused=if(n>0){Post(Message(n,1/(n-1)))}else{Post(Message(8,1/n))};
                return Local(3);
            }
            """;
        const string name = "Sender.Send";
        var model = RoundTrip(new GivePackage([new(store, "Store.gv"), new(caller, "Sender.gv")], entries: [name]));
        var imported = Write with { Contract = Write.Contract with { Name = "host.Store.Put" } };
        var local = Write with { Contract = Write.Contract with { Name = "host.Sender.Local" } };
        Reject(() => model.Link([name], [local]), imported.Contract.Name);
        Reject(() => model.Link([name], [local, imported with { Scope = "another" }]), "identity");
        var link = model.Link([name], [local, imported])[name];
        Observe(link, 1, 3, "Local(1)", "Put(1)", "Local(3)");
        Observe(link, 0, 3, "Local(1)", "Put(8)", "Local(3)");
    }

    static void Completion()
    {
        // The helper returns a valid value even when its independent ordered
        // obligation fails. Only a serial caller joins that obligation before
        // admitting work on a different resource.
        const string unit = """
            namespace Log;
            ordered audit int Put(int n);
            ordered queue int Send(int n);
            int Start(int n){var ignored=Put(8/n);return 4;}
            public serial int Serial(int n){var first=Start(n);return Send(first);}
            public int Ordinary(int n){var first=Start(n);return Send(first);}
            """;
        var model = RoundTrip(new GivePackage([new(unit, "Log.gv")]));
        var send = new HostBinding(new("host.Log.Send", ["int"], "int", Effect.Ordered, "queue"), "outbox");
        var routes = model.Link(model.Exports, [Write, send]);
        Observe(routes["Log.Serial"], 2, 4, "Put(4)", "Send(4)");
        Observe(routes["Log.Serial"], 0, typeof(DivideByZeroException));
        Observe(routes["Log.Ordinary"], 0, typeof(DivideByZeroException), "Send(4)");
    }

    static void Groups()
    {
        const string trace = """
            namespace Trace;
            ordered file(left) int Left(int n);
            ordered file(right) int Right(int n);
            ordered file(right,left) int Flush(int n);
            ordered other int Aside(int n);
            public int A(int n){return Left(n);}
            public int B(int n){return Right(n);}
            public int Both(int n){return Flush(n);}
            public int Separate(int n){return Aside(n);}
            """;
        const string client = """
            namespace User; import Trace;
            public int Run(int n){
                var one=A(20/n);
                var two=B(2);
                var spare=Separate(3);
                return Both(4);
            }
            """;
        const string id = "User.Run";
        var model = RoundTrip(new GivePackage([new(trace, "Trace.gv"), new(client, "User.gv")], entries: [id]));
        HostBinding Group(string op, params string[] names) =>
            new(new("host.Trace." + op, ["int"], "int", Effect.Ordered, "file", [.. names]), "outer");
        var left = Group("Left", "left");
        var right = Group("Right", "right");
        var flush = Group("Flush", "left", "right");
        var aside = new HostBinding(new("host.Trace.Aside", ["int"], "int", Effect.Ordered, "other"), "inner");
        Reject(() => model.Link([id], [left, right, Group("Flush", "left"), aside]), "host.Trace.Flush");
        Reject(() => model.Link([id], [left, right, flush, aside with { Scope = "outer" }]), "identity");
        var route = model.Link([id], [left, right, flush, aside])[id];
        var steps = route.Entry.Plan.Steps.Where(s => s.Activity.Effect == Effect.Ordered)
            .ToDictionary(s => s.Activity.Name);
        var a = steps[left.Contract.Name];
        var b = steps[right.Contract.Name];
        var join = steps[flush.Contract.Name];
        Check(a.Predecessors.IsEmpty && b.Predecessors.IsEmpty &&
              join.Predecessors.ToHashSet().SetEquals([a.Activity.Id, b.Activity.Id]), "Incorrect group join");
        // Independent resources can drain in either order. Only the
        // shared file groups impose a partial order on these observations.
        foreach (bool guided in new[] { false, true })
        foreach (int n in new[] { 0, 2 })
        {
            var seen = new List<int>();
            var runner = new EntryRunner(route, (_, args) => { seen.Add((int)args[0]); return args[0]; });
            try { Check(Run(runner, guided, [n]).Equals(4) && n == 2, "Expected successful flush"); }
            catch (DivideByZeroException) when (n == 0) { }
            Check(n == 0 ? seen.Order().SequenceEqual([2, 3]) :
                seen.Order().SequenceEqual([2, 3, 4, 10]) && seen.IndexOf(4) > Math.Max(seen.IndexOf(2), seen.IndexOf(10)),
                $"Group trace [{string.Join(',', seen)}]");
        }
    }

    static void Rebuild()
    {
        // Signature and selected application entry remain stable as a private
        // body, receiver contract, and middle namespace guard change in turn.
        const string id = "App.Entry";
        const string leaf = """
            namespace Log; ordered audit int Put(int n);
            private int Adjust(int n){return n+1;}
            public int Save(int n){return Put(Adjust(n));}
            """;
        const string middle = """
            namespace Mid; import Log;
            public int Relay(int n){return if(n>0){Save(n)}else{0};}
            """;
        var app = new SourceText("namespace App; import Mid; public int Entry(int n){return Relay(n);}", "App.gv");
        GivePackage Build(string body, string guard, GivePackage? prior = null)
        {
            ImmutableArray<SourceText> files = [app, new(guard, "Mid.gv"), new(body, "Log.gv")];
            var update = new GivePackage(files, prior, entries: [id]);
            Check(update.Model.Write().SequenceEqual(new GivePackage(files, entries: [id]).Model.Write()), "Stale plan");
            return update;
        }
        LinkedEntry Link(GivePackage package, HostBinding grant) => RoundTrip(package).Link([id], [grant])[id];
        var initial = Build(leaf, middle);
        var reuse = Build(leaf, middle, initial);
        Check(reuse.Rebound.IsEmpty, "Unchanged units rebound");
        Observe(Link(reuse, Write), 2, 3, "Put(3)");
        Observe(Link(reuse, Write), 0, 0);
        var edited = leaf.Replace("n+1", "n+6");
        var body = Build(edited, middle, reuse);
        Observe(Link(body, Write), 2, 8, "Put(8)");
        // A signature-compatible edit to a read cannot reuse admission as
        // an ordered call, even though both are host-backed operations.
        var read = Build(edited.Replace("ordered audit", "read"), middle, body);
        Reject(() => Link(read, Write), Write.Contract.Name);
        var supplier = new HostBinding(new(Write.Contract.Name, ["int"], "int", Effect.Read));
        Observe(Link(read, supplier), 2, 8, "Put(8)");
        Observe(Link(read, supplier), 0, 0);
        var restored = Build(edited, middle, read);
        Reject(() => Link(restored, supplier), supplier.Contract.Name);
        Observe(Link(restored, Write), 2, 8, "Put(8)");
        var header = edited.Replace("audit", "journal");
        var moved = Build(header, middle, body);
        Reject(() => Link(moved, Write), Write.Contract.Name);
        var updated = Write with { Contract = Write.Contract with { Resource = "journal" }, Scope = "book" };
        Observe(Link(moved, updated), 2, 8, "Put(8)");
        var guarded = Build(header, middle.Replace("n>0", "n<0"), moved);
        Observe(Link(guarded, updated), 2, 0);
        Observe(Link(guarded, updated), -2, 4, "Put(4)");
        Observe(Link(initial, Write), 2, 3, "Put(3)");
    }

    // One argument and 127 (host, result copy) pairs leave one slot.
    // A literal fits exactly. Replacing it by n+1 adds one more operation.
    static void Capacity()
    {
        string body = "namespace Log; ordered audit int Put(int n); int Save(int n){return Put(n);}" +
            "public int Full(int n){" + string.Concat(Enumerable.Range(0, 127).Select(i => $"var v{i}=Save(n);")) +
            "return ";
        GivePackage Build(string expression) => new([new(body + expression + ";}", "Full.gv")]);
        var model = RoundTrip(Build("1"));
        var link = model.Link(["Log.Full"], [Write])["Log.Full"];
        Check(link.Entry.Plan.Steps.Length == Plan.MaxActivities, "Unexpected expansion at capacity");
        Observe(link, 7, 1, [.. Enumerable.Repeat("Put(7)", 127)]);
        var wide = RoundTrip(Build("n+1")).Link(["Log.Full"], [Write])["Log.Full"];
        Check(wide.Entry.Plan.Steps.Length == Plan.MaxActivities + 1, "Lost an ordered operation");
        Observe(wide, 7, 8, [.. Enumerable.Repeat("Put(7)", 127)]);
    }

    static void PrivateOperands()
    {
        // The lambda owns a call to an ordinary helper. Its inlined copy
        // must inherit the use site's private operand boundary.
        const string signature = "ordered ledger int Write(int n); ";
        const string helper = "int Do(int n){return Write(n);} ";
        const string entry = "App.Main";
        var hooks = new SourceText("namespace Hooks; " + signature + "public " + helper, "Hooks.gv");
        foreach (bool imported in new[] { false, true })
        foreach (string locals in new[] { "var f=(int x)=>Do(x);", "var g=(int y)=>Do(y);var f=(int x)=>g(x);" })
        {
            var prefix = "namespace App; " + (imported ? "import Hooks; " : signature + "private " + helper);
            GivePackage Build(string expression, string setup = "")
            {
                var app = new SourceText(prefix + "public int Main(int n){" + locals + setup + "return " + expression + ";}", "App.gv");
                return new GivePackage(imported ? [app, hooks] : [app], entries: [entry]);
            }

            string name = imported ? "host.Hooks.Write" : "host.App.Write";
            var grant = new HostBinding(new(name, ["int"], "int", Effect.Ordered, "ledger"), "log");
            Observe(RoundTrip(Build("f(n)")).Link([entry], [grant])[entry], 5, 5, "Write(5)");
            // A previously computed receipt can be referenced here without
            // moving the ordered operation into the private fallback.
            var saved = RoundTrip(Build("Recover(7,saved)", "var saved=f(n);"));
            Observe(saved.Link([entry], [grant])[entry], 5, 7, "Write(5)");
            foreach (string expression in new[] {
                "Recover(7,f(n))", "Recover(f(n),7)", "Require(0,f(n))",
                "Attempt(f(n)).value", "Optional(false,f(n)).value"
            })
                Reject(() => Build(expression), "GV4003", $"{prefix}{locals}{expression}");
        }
    }

    static void Boundaries()
    {
        const string prefix = "namespace Bad; ordered log int Put(int n); int Save(int n){return Put(n);} ";
        void Refuse(string code, string reason = "GV4003") =>
            Reject(() => new GivePackage([new(prefix + code, "Bad.gv")]), reason);
        Refuse("public int Test(int n){return Recover(Save(n),0);}");
        Refuse("public int Test(int n){return Recover(0,Save(n));}");
        Refuse("public int Test(int n){return Attempt(Save(n)).error;}");
        Refuse("public int Test(int n) requires (Save(n)>0) {return n;}");
        Refuse("private const int Fixed=Save(1);public int Test(){return Fixed;}", "GV2015");
        var read = RoundTrip(new GivePackage([new("namespace Log; read int Peek(int n); int Fetch(int n){return Peek(n);}" +
            "public int Test(int n){return Fetch(n);}", "Log.gv")]));
        Observe(read.Link(["Log.Test"], [Peek])["Log.Test"], 17, 17, "Peek(17)");
        var both = RoundTrip(new GivePackage([new("namespace Bad; read int Peek(); ordered log int Put(int n);" +
            "int Fetch(){return Peek();} public int Test(){return Put(Fetch());}", "Both.gv")]));
        var peek = new HostBinding(new("host.Bad.Peek", [], "int", Effect.Read));
        var put = new HostBinding(new("host.Bad.Put", ["int"], "int", Effect.Ordered, "log"), "receiver");
        Reject(() => both.Link(["Bad.Test"], [put]), peek.Contract.Name);
        Reject(() => both.Link(["Bad.Test"], [peek]), put.Contract.Name);
        var test = both.Link(["Bad.Test"], [peek, put])["Bad.Test"];
        foreach (bool guided in new[] { false, true })
        {
            var events = new List<string>();
            var runner = new EntryRunner(test, (binding, args) =>
            {
                events.Add(binding.Contract.Name);
                if (binding == peek && args.Length == 0) return 41;
                if (binding == put && args is [41]) return 42;
                throw new Exception("Unexpected effect or input.");
            });
            Check(Run(runner, guided, []).Equals(42) &&
                events.SequenceEqual([peek.Contract.Name, put.Contract.Name]), "Read result must reach the ordered call.");
        }
        Reject(() => new GivePackage([new("namespace Bad; read int Peek(); ordered log int Put(int n);" +
            "int Fetch(){var ignored=Peek();return Put(1);} public int Test(){return Fetch();}", "Mixed.gv")]), "GV4003");
        Reject(() => new GivePackage(GiveTextMode.LegacyExpansion,
            [new(prefix + "public int Test(int n){return Save(n);}", "Bad.gv")]), "GV4003");
        Reject(() => new GivePackage(GiveTextMode.LegacyExpansion,
            [new(prefix + "public int Test(int n){return Save(n);}", "Bad.gv")], entries: ["Bad.Test"]), "GV4003");
        var console = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(
            "namespace Demo; import Give.Console; public int main(){return 0;} text Other(){return Console.ReadLine();}",
            "Demo.gv")));
        Check(!console.Diagnostics.IsEmpty && console.Entries == null, "Console off main");
    }

    public static async Task Main(string[] args)
    {
        if (args is ["--batch", var file, var source, var module, var pin])
        {
            await BatchChecks.Run(file, source, module, pin);
            return;
        }
        if (args is [var path]) Replay(EntryPackage.Read(File.ReadAllBytes(path)));
        else if (args.Length == 0)
        {
            Boundaries();
            await ReadThenStoreChecks.Run();
            Replay(RoundTrip(new GivePackage([
                new("namespace Lib; ordered http bytes Call(string endpoint); public bytes Get(string endpoint){return Call(endpoint);}", "Lib.gv"),
                new("namespace Client; import Lib; public bytes Read(){return Get(\"source\");}", "Client.gv")
            ], entries: [Read])));
            Local();
            ProjectedArgument();
            Completion();
            Groups();
            Rebuild();
            Capacity();
            PrivateOperands();
        }
        else throw new ArgumentException("Expected no arguments, a Client.Read package path or --batch PACKAGE SOURCE MODULE PIN.");
        Console.WriteLine($"PASS {checks} ordered helper checks");
    }
}
