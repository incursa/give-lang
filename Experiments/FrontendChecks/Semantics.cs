// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Monad.Compiler;

internal static partial class FrontendChecks
{
    private static void SemanticViews()
    {
        var tree = Read(Demo);
        var foreign = Read(Demo);
        var compilation = new GiveCompilation([tree]);
        var occurrence = tree.FindOccurrence(Use(tree, "Id").Name.Span.Start);
        var declaration = tree.FindOccurrence(tree.Root.Functions[0].Name.Span.Start);
        var canceled = new CancellationToken(true);
        Reject<OperationCanceledException>(() => compilation.GetSemanticModel(tree, canceled), "Canceled query started");
        Reject<ArgumentException>(() => compilation.GetSemanticModel(foreign), "Foreign tree admitted");
        Reject<OperationCanceledException>(() => new GiveCompilation([tree],
            budget: new GiveBuildBudget { Cancellation = canceled }, previous: compilation), "Canceled compilation");
        var readers = new GiveSemanticModel[32];
        Parallel.For(0, readers.Length, i => readers[i] = compilation.GetSemanticModel(tree));
        var held = readers[0];
        Check(held.HasBinding && held.Diagnostics.IsEmpty && readers.All(x => ReferenceEquals(x, held)),
            "Concurrent readers received different views");
        var call = held.GetCall(occurrence)!;
        Check(call.Binding is { TypeArgument: "int", Inferred: true } &&
            ReferenceEquals(call, held.GetCall(Use(tree, "Id"))) &&
            ReferenceEquals(call.Symbol, held.GetDeclaredSymbol(declaration)) &&
            ReferenceEquals(call.Binding, compilation.Package!.CallAt(tree.SourceText.Path, call.Syntax.Name.Span)),
            "Occurrence query did not use existing facts");
        Check(held.GetCall(foreign.FindOccurrence(call.Syntax.Name.Span.Start)) == null &&
            held.GetDeclaredSymbol(foreign.FindOccurrence(tree.Root.Functions[0].Name.Span.Start)) == null &&
            held.GetCall(call.Syntax with { }) == null && held.GetCall(declaration) == null &&
            held.GetDeclaredSymbol(occurrence) == null, "Forged, ambiguous or foreign evidence");
        Reject<OperationCanceledException>(() => compilation.GetSemanticModel(tree, canceled), "Canceled warm query");
        Check(ReferenceEquals(held, compilation.GetSemanticModel(tree)), "Cancellation evicted a valid view");
        var package = compilation.Package;
        compilation.ReleaseSemanticModels();
        var rebuilt = compilation.GetSemanticModel(tree);
        Check(!ReferenceEquals(held, rebuilt) && ReferenceEquals(package, compilation.Package) &&
            ReferenceEquals(rebuilt.GetCall(occurrence)?.Binding, call.Binding) &&
            ReferenceEquals(held.GetCall(occurrence), call), "Eviction rebound or corrupted an old reader");
        Parallel.For(0, 96, i =>
        {
            if (i % 3 == 0) compilation.ReleaseSemanticModels();
            var view = compilation.GetSemanticModel(tree);
            if (!ReferenceEquals(view.GetCall(occurrence)?.Binding, call.Binding) ||
                !ReferenceEquals(view.GetDeclaredSymbol(declaration), view.GetCall(occurrence)?.Symbol))
                throw new Exception("Partially built view");
        });
        Execute(compilation, 8);

        var invalid = Read(Demo.Replace(".Get()", ".Missing()"));
        var failed = new GiveCompilation([invalid], previous: compilation);
        var missing = failed.GetSemanticModel(invalid);
        Check(!missing.HasBinding && missing.Diagnostics is [{ Code: "GV2011" }] &&
            missing.GetCall(Use(invalid, "Id")) == null && missing.GetDeclaredSymbol(invalid.Root.Functions[0]) == null,
            "A failed compilation must not supply speculative answers");
        failed.ReleaseSemanticModels();
        Check(failed.GetSemanticModel(invalid).Diagnostics.SequenceEqual(missing.Diagnostics), "Diagnostics after eviction");
        var broken = Read("namespace Bad; public int main(){ return ; }");
        var mixed = new GiveCompilation([tree, broken]);
        Check(mixed.GetSemanticModel(broken).Diagnostics.SequenceEqual(broken.Diagnostics) &&
            !mixed.GetSemanticModel(tree).HasBinding && mixed.GetSemanticModel(tree).Diagnostics.IsEmpty,
            "Attributed an issue to the wrong source");
        var legacy = SyntaxTree.ParseText("fn main(){let x=1; return{v=x};}");
        var use = legacy.FindOccurrence(legacy.SourceText.Text.LastIndexOf('x'));
        Reject<OperationCanceledException>(() => SemanticModel.Create(legacy, canceled), "Canceled standalone query");
        var models = new SemanticModel[32];
        Parallel.For(0, models.Length, i => models[i] = SemanticModel.Create(legacy));
        var original = models[0];
        Check(models.All(view => ReferenceEquals(view, original)) &&
            original.GetSymbolInfo(use) is { Name: "x", Kind: SymbolKind.Local } &&
            original.GetSymbolInfo(legacy.WithChanges([]).FindOccurrence(use.Node.Span.Start)) == null,
            "Standalone binding crossed snapshots");
        SemanticModel.Release(legacy);
        var again = SemanticModel.Create(legacy);
        Check(!ReferenceEquals(again, original) && again.GetSymbolInfo(use) == original.GetSymbolInfo(use),
            "Standalone binding after release");
        DependencyChanges();
        OperationDeclarations();
        AdditionalFacts();
        Lifetimes();
    }

    private static void DependencyChanges()
    {
        var app = Read("""
            namespace Shop;
            import Rates;
            private T Id<T>(T x){return x;}
            public long main(int n){return Id(Get(n));}
            """, "Main.gv");
        var get = Use(app, "Get");
        var id = Use(app, "Id");
        var idSlot = app.FindOccurrence(id.Name.Span.Start);
        var first = Read("namespace Rates; public int Get(int n){return n+1;}", "Rates.gv");
        var wide = Read("namespace Rates;\n// moved\npublic long Get(int n){return Widen(n)+2;}", "Rates.gv");
        var bad = Read("namespace Rates; public bool Get(int n){return n>0;}", "Rates.gv");
        var original = new GiveCompilation([app, first], entries: ["Shop.main"]);
        var originalView = original.GetSemanticModel(app);
        var bytes = Execute(original, 8L, "Shop.main");
        Check(originalView.GetCall(idSlot)?.Binding is { Inferred: true, TypeArgument: "int", ResultType: "int" } &&
            originalView.GetCall(get)?.Symbol?.Document == first.SourceText, "Original inferred result");
        var changed = new GiveCompilation([wide, app], entries: ["Shop.main"], previous: original);
        var fresh = new GiveCompilation([app, wide], entries: ["Shop.main"]);
        var newView = changed.GetSemanticModel(app);
        Check(Execute(changed, 9L, "Shop.main").SequenceEqual(Execute(fresh, 9L, "Shop.main")), "Edited signature");
        Check(newView.GetCall(idSlot)?.Binding is { TypeArgument: "long", ResultType: "long" } &&
            newView.GetCall(get)?.Symbol?.Document == wide.SourceText &&
            ReferenceEquals(newView.GetCall(get)?.Symbol, changed.GetSemanticModel(wide).GetDeclaredSymbol(wide.Root.Functions[0])) &&
            changed.Package!.Rebound.ToHashSet().SetEquals(["Rates", "Shop"]), "Stale declaration or inferred type");
        var rejected = new GiveCompilation([app, bad], entries: ["Shop.main"], previous: changed);
        var refusal = new GiveCompilation([bad, app], entries: ["Shop.main"]);
        Check(rejected.Model == null && !rejected.Diagnostics.IsEmpty && rejected.Diagnostics.SequenceEqual(refusal.Diagnostics) &&
            rejected.GetSemanticModel(app).GetCall(idSlot) == null && rejected.GetSemanticModel(app).Diagnostics.Length > 0,
            "Wrong result type survived warm analysis or lost its diagnostic");
        var undo = new GiveCompilation([app, first], entries: ["Shop.main"], previous: changed);
        Check(Execute(undo, 8L, "Shop.main").SequenceEqual(bytes) && undo.GetSemanticModel(app).GetCall(idSlot)?.Binding.TypeArgument == "int" &&
            newView.GetCall(idSlot)?.Binding.TypeArgument == "long" && originalView.GetCall(idSlot)?.Binding.TypeArgument == "int",
            "Undo corrupted a retained answer");

        static GiveModule Pin(SyntaxTree library)
        {
            var data = GiveModule.Create("Rates", [library.SourceText]).Write();
            return GiveModule.Read(data, Convert.ToHexStringLower(SHA256.HashData(data)));
        }
        var pin = Pin(first);
        var pinned = new GiveCompilation([app], [pin], entries: ["Shop.main"]);
        var pinView = pinned.GetSemanticModel(app);
        Check(Execute(pinned, 8L, "Shop.main").SequenceEqual(bytes) &&
            pinView.GetCall(get)?.Symbol is { Pinned: true, Namespace: "Rates" }, "Pinned method origin");
        var newPin = new GiveCompilation([app], [Pin(wide)], entries: ["Shop.main"], previous: pinned);
        Check(Execute(newPin, 9L, "Shop.main").SequenceEqual(Execute(fresh, 9L, "Shop.main")) &&
            newPin.GetSemanticModel(app).GetCall(idSlot)?.Binding.TypeArgument == "long" &&
            pinView.GetCall(idSlot)?.Binding.TypeArgument == "int", "Previous pin answered a new call");
        var restorePin = new GiveCompilation([app], [pin], entries: ["Shop.main"], previous: newPin);
        Check(restorePin.GetSemanticModel(app).GetCall(idSlot)?.Binding.TypeArgument == "int" &&
            Execute(restorePin, 8L, "Shop.main").SequenceEqual(bytes), "Pin undo");
        var noPin = new GiveCompilation([app], entries: ["Shop.main"], previous: restorePin);
        Check(noPin.Package == null && !noPin.Diagnostics.IsEmpty && noPin.GetSemanticModel(app).GetCall(get) == null,
            "Removed pin still supplied a declaration");
        var duplicatePath = Read(first.SourceText.Text, app.SourceText.Path);
        var ambiguous = new GiveCompilation([app, duplicatePath], entries: ["Shop.main"]);
        Check(Execute(ambiguous, 8L, "Shop.main").SequenceEqual(bytes) &&
            ambiguous.GetSemanticModel(app).GetCall(idSlot) == null && ambiguous.GetSemanticModel(app).GetCall(get) == null,
            "An ambiguous document path provided a guessed answer");
        Reject<ArgumentException>(() => new GiveCompilation([app, app]), "Duplicate syntax snapshot");
        Reject<ArgumentException>(() => new GiveCompilation([app, SyntaxTree.ParseGiveText(app.SourceText)]),
            "Duplicate source snapshot");

        var source = Read("namespace Tariff; private int Fee(int n){return n*2;} public int Cost(int n){return Fee(n);}", "Fee.gv");
        var user = Read("namespace Desk; import Tariff; private const int Saved=Cost(4); public int main(int n){return Saved+n;}", "Desk.gv");
        var constant = user.FindOccurrence(user.Root.Functions[0].Name.Span.Start);
        var before = new GiveCompilation([user, source], entries: ["Desk.main"]);
        var cached = before.GetSemanticModel(user);
        var saved = cached.GetConstant(constant);
        Check(saved?.Number == 8 && ReferenceEquals(saved, before.Package!.ConstantAt("Desk.gv", user.Root.Functions[0].Name.Span)),
            "Constant fact not from package");
        var revised = source.WithChanges([new(new(source.SourceText.Text.IndexOf("*2", StringComparison.Ordinal) + 1, 1), "3")]);
        var after = new GiveCompilation([user, revised], entries: ["Desk.main"], previous: before);
        var cold = new GiveCompilation([revised, user], entries: ["Desk.main"]);
        Check(Execute(after, 19, "Desk.main").SequenceEqual(Execute(cold, 19, "Desk.main")) &&
            after.Package!.Rebound.ToHashSet().SetEquals(["Tariff", "Desk"]), "Private body did not invalidate a constant");
        var updated = after.GetSemanticModel(user).GetConstant(constant);
        after.ReleaseSemanticModels();
        Check(updated?.Number == 12 && ReferenceEquals(updated, after.GetSemanticModel(user).GetConstant(constant)) &&
            cached.GetConstant(constant)?.Number == 8, "Wrong value after rebuilding a constant view");
        Execute(before, 15, "Desk.main");
        var restored = new GiveCompilation([source, user], entries: ["Desk.main"], previous: after);
        Check(restored.GetSemanticModel(user).GetConstant(constant)?.Number == 8, "Old constant after undo");
        Execute(restored, 15, "Desk.main");
    }

    private static void OperationDeclarations()
    {
        const string prices = """
            namespace Prices;
            private interface Cost { int x; operation int Price(int y) default Add; }
            private record Plain implements Cost { int x; }
            private int Add(Cost c,int y){return c.x+y;}
            private int Read(Cost c){return c.Price(5);}
            public int Work(int n){return Read(Plain(n));}
            """;
        const string entry = "Client.main";
        var client = Read("namespace Client; import Prices; public int main(int n){return Work(n);}", "Client.gv");
        var library = Read(prices, "Prices.gv");
        var project = new GiveCompilation([client, library], entries: [entry]);
        Execute(project, 12, entry);
        var view = project.GetSemanticModel(library);
        var signature = library.Root.Types[0].Methods.Single().Signature;
        var site = library.FindOccurrence(signature.Name.Span.Start);
        var symbol = view.GetDeclaredSymbol(site);
        Check(symbol is { Namespace: "Prices", DeclaringType: "Cost", Pinned: false } &&
            ReferenceEquals(symbol.Document, library.SourceText) && ReferenceEquals(symbol.Declaration, signature) &&
            ReferenceEquals(symbol, view.GetDeclaredSymbol(signature)), "Missing interface operation declaration");
        var call = Use(library, "Price");
        var span = call.Name.Span;
        Check(project.Package!.OperationContractAt("Prices.gv", span) == "Cost" &&
            view.GetCall(call) is { } use && ReferenceEquals(use.Binding, project.Package.CallAt("Prices.gv", span)) &&
            ReferenceEquals(use.Symbol, symbol), "Lost Cost.Price at c.Price(5)");

        var moved = library.WithChanges([new(new(signature.Span.Start, 0), "/* moved */ ")]);
        var warm = new GiveCompilation([client, moved], entries: [entry], previous: project);
        var cold = new GiveCompilation([moved, client], entries: [entry]);
        var revised = moved.Root.Types[0].Methods.Single().Signature;
        var updated = warm.GetSemanticModel(moved);
        Check(updated.GetDeclaredSymbol(revised) is { DeclaringType: "Cost" } current &&
            ReferenceEquals(current.Declaration, revised) && current == cold.GetSemanticModel(moved).GetDeclaredSymbol(revised) &&
            ReferenceEquals(updated.GetCall(Use(moved, "Price"))?.Symbol, current) && updated.GetCall(call) == null &&
            updated.GetDeclaredSymbol(site) == null && updated.GetDeclaredSymbol(signature) == null &&
            ReferenceEquals(view.GetDeclaredSymbol(site), symbol), "Operation declaration crossed snapshots");
        project.ReleaseSemanticModels();
        var rebuilt = project.GetSemanticModel(library);
        Check(rebuilt.GetCall(library.FindOccurrence(span.Start))?.Symbol is { } restored &&
            ReferenceEquals(restored, rebuilt.GetDeclaredSymbol(site)) && ReferenceEquals(view.GetCall(call)?.Symbol, symbol),
            "Operation reference lost after releasing views");

        var shape = Read(prices.Replace("interface Cost", "shape Cost").Replace(" implements Cost", ""), "Prices.gv");
        var structural = new GiveCompilation([shape, client], entries: [entry]);
        Execute(structural, 12, entry);
        var shapeView = structural.GetSemanticModel(shape);
        Check(shapeView.GetDeclaredSymbol(shape.Root.Types[0].Methods.Single().Signature) is { DeclaringType: "Cost" } shapeSymbol &&
            ReferenceEquals(shapeView.GetCall(Use(shape, "Price"))?.Symbol, shapeSymbol), "Missing shape operation reference");

        var money = Read("namespace Prices; private interface Money { int x; operation Self Plus(Self rhs); }", "Money.gv");
        var amounts = Read("""
            namespace Prices;
            private record Amount implements Money { int x; override Plus=Increase; }
            private Amount Increase(Amount a,Amount b){return Amount(a.x+b.x);}
            public int Work(int n){return Amount(n).Plus(Amount(5)).x;}
            """, "Amounts.gv");
        var concrete = new GiveCompilation([amounts, client, money], entries: [entry]);
        Execute(concrete, 12, entry);
        var plus = concrete.GetSemanticModel(amounts).GetCall(Use(amounts, "Plus"));
        Check(plus is { Binding.ResultType: "Amount", Symbol.DeclaringType: "Money" } &&
            ReferenceEquals(plus.Symbol, concrete.GetSemanticModel(money).GetDeclaredSymbol(money.Root.Types[0].Methods.Single().Signature)),
            "Concrete Self result displaced the contract declaration");

        var invalid = Read(prices.Replace(" default Add", ""), "Prices.gv");
        var rejected = new GiveCompilation([client, invalid], entries: [entry], previous: project);
        Check(rejected.Diagnostics.Any(d => d.Diagnostic.Code == "GV2012") &&
            rejected.GetSemanticModel(invalid).GetDeclaredSymbol(invalid.Root.Types[0].Methods.Single().Signature) == null,
            "Unimplemented operation supplied a declaration");

        const string operation = "operation int Price(int y) default Add;";
        var duplicate = Read(prices.Replace(operation, operation + operation), "Prices.gv");
        var ambiguous = new GiveCompilation([client, duplicate], entries: [entry]);
        Check(ambiguous.Diagnostics.Any(d => d.Diagnostic.Code == "GV2012") &&
            ambiguous.GetSemanticModel(duplicate).GetCall(Use(duplicate, "Price")) == null &&
            duplicate.Root.Types[0].Methods.All(m => ambiguous.GetSemanticModel(duplicate).GetDeclaredSymbol(m.Signature) == null),
            "Duplicate operations supplied a declaration");

        var data = GiveModule.Create("Prices", [library.SourceText]).Write();
        var pin = GiveModule.Read(data, Convert.ToHexStringLower(SHA256.HashData(data)));
        var pinned = new GiveCompilation([client], [pin], entries: [entry], previous: project);
        var caller = pinned.GetSemanticModel(client);
        Check(caller.GetCall(Use(client, "Work"))?.Symbol is { Pinned: true, Namespace: "Prices" } &&
            caller.GetDeclaredSymbol(signature) == null, "Pinned dependency exposed an editable declaration");

        var shorthand = Read("""
            namespace Client;
            import Prices;
            private shape Cost { int x; operation Price; }
            private int Price(Cost item){return item.x+1;}
            private record Tag { int x; operation int Get(){return self.x;} }
            public int main(int n){return Tag(Work(n)).Price()+Tag(n).Get();}
            """, "Client.gv");
        foreach (var combined in new GiveCompilation[] {
            new([library, shorthand], entries: [entry]), new([shorthand], [pin], entries: [entry]) })
        {
            Execute(combined, 20, entry);
            var local = combined.GetSemanticModel(shorthand);
            Check(local.GetCall(Use(shorthand, "Price"))?.Symbol is { Namespace: "Client", DeclaringType: null } provider &&
                ReferenceEquals(provider, local.GetDeclaredSymbol(shorthand.Root.Functions[0])) &&
                local.GetCall(Use(shorthand, "Get"))?.Symbol is { Namespace: "Client", DeclaringType: "Tag" } member &&
                ReferenceEquals(member, local.GetDeclaredSymbol(shorthand.Root.Types[1].Members.Single())),
                "A foreign contract displaced a shorthand provider or ordinary member");
        }
    }

    private static void AdditionalFacts()
    {
        var tree = Read("""
            namespace Demo;
            record Cents {
                int units;
                public static Cents operator +(Cents x, Cents y){return Cents(x.units+y.units);}
            }
            public int main(int n){var total=Cents(n)+Cents(2);return total.units;}
            """);
        var project = new GiveCompilation([tree]);
        Execute(project, 9);
        var view = project.GetSemanticModel(tree);
        var local = tree.Root.Functions.Single().Body.OfType<LetSyntax>().Single();
        var addition = (BinaryExpressionSyntax)local.Expression;
        var plus = tree.FindOccurrence(addition.Operator.Span.Start);
        Check(view.GetOperator(plus) is { Symbol: "+", Owner: "Cents" } selected &&
            ReferenceEquals(selected, project.Package!.OperatorAt(tree.SourceText.Path, addition.Operator.Span)),
            "Checked operator was not exposed");
        var localSlot = tree.FindOccurrence(local.Name.Span.Start);
        Check(view.GetLocalType(localSlot) == "Cents" && view.GetOperator(localSlot) == null &&
            view.GetLocalType(plus) == null, "Local type evidence");
        var array = Read("namespace Demo; public int main(int n){var xs=Append(int[](),n);return xs[0];}");
        var use = new GiveCompilation([array]);
        Execute(use, 7);
        var index = array.Root.DescendantNodes().OfType<IndexExpressionSyntax>().Single();
        var anchor = array.FindOccurrence(index.Open.Span.Start);
        Check(use.GetSemanticModel(array).GetIndexType(anchor) is { } kind &&
            kind == use.Package!.IndexTypeAt(array.SourceText.Path, index.Open.Span) &&
            view.GetIndexType(anchor) == null, "Index evidence");
    }

    private static void Lifetimes()
    {
        var (latest, old) = EditAndRelease();
        var (project, released) = ReleaseView();
        var (tree, standalone) = ReleaseStandalone();
        var (held, closed) = CloseProject();
        var abandoned = AbandonStandalone();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(old.All(item => !item.IsAlive), "Incremental data retained an earlier snapshot");
        Check(!released.IsAlive && !standalone.IsAlive && !abandoned.IsAlive, "Closed view was retained");
        Check(closed.All(item => !item.IsAlive) && held.GetCall(Use(held.Tree, "Id"))?.Binding.TypeArgument == "int",
            "A retained semantic view kept an entire project alive or lost its answers");
        Check(latest.Root.Functions.Length == 100 && project.GetSemanticModel(project.Documents[0]).HasBinding &&
            SemanticModel.Create(tree).Diagnostics.IsEmpty, "Release invalidated a live owner");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (SyntaxTree, WeakReference[]) EditAndRelease()
    {
        string source = ManyFunctions();
        var tree = Read(source);
        int start = source.IndexOf("50;", StringComparison.Ordinal);
        var updated = tree.WithChanges([new(new(start, 2), "50000")]);
        return (updated, [new(tree), new(tree.SourceText), new(tree.Root), new(tree.Root.Functions[90]), new(Use(tree, "M90"))]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (GiveCompilation, WeakReference) ReleaseView()
    {
        var tree = Read(Demo);
        var project = new GiveCompilation([tree]);
        var weak = new WeakReference(project.GetSemanticModel(tree));
        project.ReleaseSemanticModels();
        return (project, weak);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (SyntaxTree, WeakReference) ReleaseStandalone()
    {
        var tree = SyntaxTree.ParseText("fn main(){return{};}");
        var weak = new WeakReference(SemanticModel.Create(tree));
        SemanticModel.Release(tree);
        return (tree, weak);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (GiveSemanticModel, WeakReference[]) CloseProject()
    {
        var tree = Read(Demo);
        var unrelated = Read("namespace Other; public int Rate(int n){return n;}", "Elsewhere.gv");
        var project = new GiveCompilation([tree, unrelated], entries: ["Demo.main"]);
        var held = project.GetSemanticModel(tree);
        return (held, [new(project), new(project.Package!), new(unrelated), new(unrelated.SourceText)]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AbandonStandalone()
    {
        var tree = SyntaxTree.ParseText("fn main(){return{};}");
        _ = SemanticModel.Create(tree);
        return new WeakReference(tree);
    }
}
