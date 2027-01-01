// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Library;
using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

internal static partial class Program
{
    private delegate Task<int> Ordinary(int x, Provider authorize, Provider lookup, Provider publish, CancellationToken token);
    private delegate Task<int> Bound(int x, Provider authorize, Provider publish, CancellationToken token);

    private static Task<int> Allow(int _, CancellationToken token) => Task.FromResult(1);
    private static Task<int> Deny(int _, CancellationToken token) => Task.FromResult(0);
    private static Task<int> Echo(int x, CancellationToken token) => Task.FromResult(x);
    private static Task<int> Unexpected(int x, CancellationToken token) => throw new Exception("Inactive callback ran");

    private static async Task CheckSequence(string? destination)
    {
        var project = LibraryProject.Load(Path.Combine(AppContext.BaseDirectory, "Rules", "Quote.msproj.json"));
        var quote = DataCompiler.AnalyzeLibrary(project.Tree, project.Exports, project.ClrImports).Functions.Single();
        var rate = Compile("Rate", "int Rate(int x) { return x * 3 + 1; }");
        var slot = quote.Graph.Nodes.Single(n => n.Resource == "Lookup").Id;
        const string pin = "a989ea8be2d53627a4ac3f937565207552820cebf2a20a5cad1bee38659ded57";
        Check(slot == 3 && Cil.ReadRevision(quote, rate) == pin, "Review the changed Quote or Rate plan");
        var bytes = Cil.EmitWithBoundRead(project.Assembly, project.Type, quote, slot, "Lookup", rate, pin);
        Check(!bytes.SequenceEqual(Cil.Emit(project.Assembly, project.Type, [quote])), "Missing companion");
        Check(bytes.SequenceEqual(Cil.EmitWithBoundRead(project.Assembly, project.Type, quote, slot, "Lookup", rate, pin)), "Unstable image");
        var image = Assembly.Load(bytes);
        var ordinary = image.GetType(project.Type, true)!.GetMethod("Quote")!.CreateDelegate<Ordinary>();
        var companion = image.GetType(project.Type + "Bound", true)!;
        var bound = companion.GetMethod("Quote")!.CreateDelegate<Bound>();
        var closed = companion.GetMethod("<Read>", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Provider>();
        var core = companion.GetNestedType("<ClosedSequence>", BindingFlags.NonPublic)!;
        Evidence.Verify(bound.Method, closed.Method, ordinary.Method, core.GetMethod("Quote")!);
        Check(bound.Method.GetParameters().Select(p => p.Name).SequenceEqual(
            ["request", "Authorize", "Publish", "cancellationToken"]), "Bound ABI");
        Check(ordinary.Method.GetParameters().Select(p => p.Name).SequenceEqual(
            ["request", "Authorize", "Lookup", "Publish", "cancellationToken"]), "Ordinary ABI");

        foreach (int x in new[] { -42, 0, 1, 5, 11, int.MinValue, int.MaxValue })
        {
            int amount = unchecked(12000 / (x * 3 + 1) + x);
            Check(await bound(x, Allow, Echo, default) == amount &&
                await ordinary(x, Allow, closed, Echo, default) == amount, "Different result");
            Check(await bound(x, Deny, Unexpected, default) == -1 &&
                await ordinary(x, Deny, Unexpected, Unexpected, default) == -1, "Denied");
        }
        Check(await ordinary(5, Allow, Echo, Echo, default) == 2405 &&
              await ordinary(5, Allow, Allow, Echo, default) == 12005 &&
              await bound(5, Allow, Echo, default) == 755, "Dynamic provider was captured");
        await Failure<InvalidDataException>(ordinary(5, Allow, (_, _) => null!, Unexpected, default));
        await Failure<InvalidDataException>(bound(5, Allow, (_, _) => null!, default));
        // x * 3 + 1 wraps to zero, exposing a downstream, guarded division fault.
        await Failure<InvalidDataException>(bound(1431655765, Allow, Unexpected, default));
        await Failure<InvalidDataException>(ordinary(1431655765, Allow, closed, Unexpected, default));
        Check(await bound(1431655765, Deny, Unexpected, default) == -1, "Inactive arithmetic");
        foreach (bool observed in new[] { false, true })
        {
            CheckNulls(bound, observed);
            await Capture(bound, observed);
        }
        await Held(bound);
        await Settlement(bound);
        await Tracing(bound, ordinary, closed);
        await Revisions(quote, rate, slot, pin);
        await Predicate(rate);
        if (destination != null)
        {
            using var file = File.Open(destination, FileMode.CreateNew, FileAccess.Write);
            file.Write(bytes);
        }
        Console.WriteLine("PASS Quote guarded provider, ordered admission and publication, dynamic ABI, traces and revisions");
    }

    private static async Task Failure<T>(Task<int> task) where T : Exception
    {
        try { await task; }
        catch (T) when (task.IsFaulted) { return; }
        throw new Exception("Expected fault " + typeof(T).Name);
    }

    private static void CheckNulls(Bound bound, bool observed)
    {
        using var trace = observed ? CallbackTrace.Begin() : null;
        foreach (bool first in new[] { true, false })
        {
            try { _ = bound(1, first ? null! : Unexpected, null!, default); }
            catch (ArgumentNullException ex) when (ex.ParamName == (first ? "Authorize" : "Publish"))
            {
                Check(trace == null || trace.Snapshot().Length == 0, "Admitted work before null validation");
                continue;
            }
            throw new Exception("Expected synchronous null guard");
        }
    }

    private static async Task Capture(Bound bound, bool observed)
    {
        var previous = SynchronizationContext.Current;
        var original = new SynchronizationContext();
        var changed = new SynchronizationContext();
        var local = new AsyncLocal<int> { Value = 10 };
        var reply = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var initial = observed ? CallbackTrace.Begin() : null;
        Task<int> task;
        try
        {
            SynchronizationContext.SetSynchronizationContext(original);
            task = bound(5, (x, token) =>
            {
                Check(ProviderObservation.IsEnabled == observed && local.Value == 10 &&
                    SynchronizationContext.Current == original, "Changed context before admission");
                local.Value = 20;
                SynchronizationContext.SetSynchronizationContext(changed);
                using var inner = CallbackTrace.Begin();
                var child = bound(7, Allow, Echo, token);
                Check(child.IsCompletedSuccessfully && child.Result == 552 &&
                    inner.Snapshot().Select(e => e.Slot).SequenceEqual([2, 2, 3, 3, 7, 7]),
                    "Nested entry lost its own recorder");
                return reply.Task;
            }, (amount, token) =>
            {
                Check(local.Value == 10 && SynchronizationContext.Current != changed &&
                    ProviderObservation.IsEnabled == observed, "Provider context leaked into publication");
                return Echo(amount, token);
            }, default);
            Check(local.Value == 10 && SynchronizationContext.Current == original &&
                ProviderObservation.IsEnabled == observed && !task.IsCompleted, "Caller context changed");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }

        // Resume under a different caller scope. Only the initial observer may
        // receive transitions for this invocation, including the original IDs.
        initial?.Dispose();
        using var late = CallbackTrace.Begin();
        reply.SetResult(1);
        Check(await task == 755 && late.Snapshot().Length == 0, "Switched trace on resume");
        Check(initial == null || initial.Snapshot().Select(e => e.Slot).SequenceEqual([2, 2, 3, 3, 7, 7]),
            "Lost the original trace after suspension");
    }

    private static async Task Held(Bound bound)
    {
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receipt = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var local = new AsyncLocal<int> { Value = 2 };
        int admissions = 0, publications = 0;
        var task = bound(5, (x, token) =>
        {
            Check(!token.CanBeCanceled && x == 5, "Authorization input");
            admissions++;
            local.Value = 7;
            return gate.Task;
        }, (amount, token) =>
        {
            publications++;
            started.SetResult(amount);
            Check(local.Value == 2 && !token.CanBeCanceled, "Leaked context");
            local.Value = 9;
            return receipt.Task;
        }, default);
        Check(!task.IsCompleted && admissions == 1 && publications == 0 && local.Value == 2, "Bypassed hold");
        gate.SetResult(1);
        Check(await started.Task.WaitAsync(TimeSpan.FromSeconds(10)) == 755 && !task.IsCompleted, "Publication not held");
        receipt.SetResult(17);
        Check(await task == 17 && admissions == 1 && publications == 1 && local.Value == 2, "Wrong receipt");
        Check(await bound(5, (x, token) =>
        {
            Check(bound(7, Allow, Echo, default).GetAwaiter().GetResult() == 552, "Nested result");
            return Allow(x, token);
        }, Echo, default) == 755, "Reentry overwrote state");
    }

    private static async Task Settlement(Bound bound)
    {
        using var foreign = new CancellationTokenSource();
        foreign.Cancel();
        await Failure<InvalidDataException>(bound(5, (_, _) => Task.FromCanceled<int>(foreign.Token), Unexpected, default));
        await Failure<IOException>(bound(5, (_, _) => throw new IOException(), Unexpected, default));
        foreach (bool fail in new[] { false, true })
        {
            using var caller = new CancellationTokenSource();
            using var trace = CallbackTrace.Begin();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool settled = false;
            async Task<int> Publish(int value, CancellationToken token)
            {
                Check(value == 755 && token == caller.Token, "Publication input");
                try
                {
                    await release.Task;
                    if (fail) throw new IOException();
                    return value;
                }
                finally { settled = true; }
            }
            var task = bound(5, Allow, Publish, caller.Token);
            caller.Cancel();
            Check(!task.IsCompleted && !settled && trace.Snapshot().Last() is { Import: "Publish", Phase: "start" },
                "Abandoned publication");
            release.SetResult();
            if (fail) await Failure<IOException>(task);
            else await Canceled(task, caller.Token);
            Check(settled && trace.Snapshot().Last().Phase == (fail ? "failed" : "ok"), "Wrong settlement");
        }
    }

    private static async Task Tracing(Bound bound, Ordinary ordinary, Provider closed)
    {
        using var source = new CancellationTokenSource();
        foreach (var token in new[] { default, source.Token })
        foreach (bool grant in new[] { true, false })
        {
            Provider policy = grant ? Allow : Deny;
            using var trace = CallbackTrace.Begin();
            int result = await bound(5, policy, Echo, token);
            using var reference = CallbackTrace.Begin();
            Check(await ordinary(5, policy, closed, Echo, token) == result &&
                trace.Snapshot().SequenceEqual(reference.Snapshot()), "Different traced path");
            Check(trace.Snapshot().Select(e => e.Import).SequenceEqual(grant
                ? ["Authorize", "Authorize", "Lookup", "Lookup", "Publish", "Publish"]
                : new[] { "Authorize", "Authorize" }), "Unexpected observer events");
        }
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = bound(5, (_, t) => t == source.Token ? gate.Task : throw new Exception(), Unexpected, source.Token);
        source.Cancel();
        Check(!pending.IsCompleted, "Escaped cleanup");
        gate.SetResult(1);
        await Canceled(pending, source.Token);
        await Canceled(bound(5, Unexpected, Unexpected, source.Token), source.Token);
        try { _ = bound(5, Unexpected, null!, source.Token); }
        catch (ArgumentNullException e) when (e.ParamName == "Publish") { return; }
        throw new Exception("Missing synchronous parameter validation");
    }

    private static async Task Canceled(Task<int> task, CancellationToken token)
    {
        try { await task; }
        catch (OperationCanceledException e) when (task.IsCanceled && e.CancellationToken == token) { return; }
        throw new Exception("Expected matching cancellation");
    }

    // The read itself controls signed guards. Both arms claim the same
    // resource, so the second site must also preserve its skipped predecessor.
    private static async Task Predicate(LibraryFunction rate)
    {
        var service = Compile("Route", """
            int Route(int x) {
                var enabled = Lookup(x);
                if (enabled) { var plus = x + 1; return Save(plus); }
                else { var minus = x - 1; return Save(minus); }
            }
            """);
        foreach (var impl in new[] { rate, Compile("Identity", "int Identity(int x){return x;}"),
                                     Compile("Zero", "int Zero(int x){return 0;}") })
        {
            var bytes = Cil.EmitWithBoundRead(Name, Api, service, 2, "Lookup", impl, Cil.ReadRevision(service, impl));
            var type = Assembly.Load(bytes).GetType(Api + "Bound", true)!;
            var route = type.GetMethod("Route")!.CreateDelegate<Func<int, Provider, CancellationToken, Task<int>>>();
            foreach (int x in new[] { 0, 5, 1431655765 })
            {
                int calls = 0;
                int answer = await route(x, (n, t) => { calls++; return Echo(n, t); }, default);
                bool active = impl == rate ? unchecked(x * 3 + 1) != 0 : impl.Name == "Identity" && x != 0;
                Check(calls == 1 && answer == x + (active ? 1 : -1), "Wrong signed guard or duplicate save");
            }
        }
    }

    private static async Task Revisions(LibraryFunction quote, LibraryFunction rate, int slot, string pin)
    {
        var updated = Compile("Rate", "int Rate(int x) { return x + 1; }");
        void Reject(LibraryFunction service, LibraryFunction implementation, int id, string name, string? revision = null)
        {
            byte[] image = Cil.EmitWithBoundRead(Name, Api, service, id, name, implementation,
                revision ?? Cil.ReadRevision(service, implementation));
            Check(image.SequenceEqual(Cil.Emit(Name, Api, [service])), "Wrong fallback image");
        }
        Reject(quote, updated, slot, "Lookup", pin);
        var literal = quote.Graph.Nodes.Single(n => n.Literal == 12000);
        var changedGraph = quote.Graph with
        {
            Nodes = quote.Graph.Nodes.Replace(literal, literal with { Literal = 12001 })
        };
        Reject(quote with { Graph = changedGraph }, rate, slot, "Lookup", pin);
        Reject(quote, rate, slot - 1, "Authorize");
        Reject(quote, rate, slot, "Other");
        Reject(quote, Compile("Rate", "int Rate(int x) { return 42 / x; }"), slot, "Lookup");
        var twice = Compile("Twice", "int Twice(int x){var a=Lookup(x);var b=Lookup(x);var c=a+b;return Save(c);}");
        Reject(twice, rate, 2, "Lookup");
        var partial = Compile("Rate", "int Rate(int x) { var unused=42/x; return x; }");
        Reject(quote, partial, slot, "Lookup");
        var wrongInput = Compile("Shift", "int Shift(int x){var v=x+1;var a=Lookup(v);return Save(a);}");
        Reject(wrongInput, rate, wrongInput.Graph.Nodes.Single(n => n.Resource == "Lookup").Id, "Lookup");
        var unused = Compile("Unused", "int Unused(int x){var a=Lookup(x);return Save(x);}");
        Reject(unused, rate, 2, "Lookup");
        var independent = Compile("Pair", "int Pair(int x){var a=Lookup(x);var b=Save(x);return a+b;}");
        Reject(independent, rate, 2, "Lookup");
        var reordered = quote with { ClrImports = [.. quote.ClrImports.Reverse()] };
        Reject(reordered, rate, slot, "Lookup", pin);
        var image = Assembly.Load(Cil.EmitWithBoundRead(Name, Api, reordered, slot, "Lookup", updated,
            Cil.ReadRevision(reordered, updated)));
        var changed = image.GetType(Api + "Bound", true)!.GetMethod("Quote")!.CreateDelegate<Bound>();
        Check(await changed(5, Echo, Allow, default) == 2005, "Fresh provider or callback order");
        using var trace = CallbackTrace.Begin();
        Check(await changed(5, Echo, Allow, default) == 2005, "Fresh provider on traced path");
    }
}
