// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Library;
using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

internal static partial class Program
{
    private delegate Task<int> Dynamic(int value, Provider provider, CancellationToken token);
    private const string Name = "BoundChecks";
    private const string Api = "Demo.Service";

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static LibraryFunction Compile(string name, string body)
    {
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(body), [name],
            [new("Lookup", TextKind.Int, TextKind.Int, ClrEffect.Read),
             new("Save", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "journal" }]);
        Check(analysis.Diagnostics.IsEmpty, string.Join(", ", analysis.Diagnostics));
        return analysis.Functions.Single();
    }

    private static async Task Main(string[] args)
    {
        var query = Compile("Query", "int Query(int id) { return Lookup(id); }");
        var rate = Compile("Rate", "int Rate(int x) { return x * 3 + 1; }");
        string revision = Cil.ReadRevision(query, rate);
        byte[] Emit(LibraryFunction impl, string pin) =>
            Cil.EmitWithBoundRead(Name, Api, query, 2, "Lookup", impl, pin);
        var image = Emit(rate, revision);
        Check(image.SequenceEqual(Emit(rate, revision)), "Nondeterministic emission");
        var dll = Assembly.Load(image);
        var service = dll.GetType(Api, true)!.GetMethod("Query")!.CreateDelegate<Dynamic>();
        var type = dll.GetType(Api + "Bound", true)!;
        var bound = type.GetMethod("Query")!.CreateDelegate<Provider>();
        var generated = type.GetMethod("<Read>", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Provider>();
        Evidence.Verify(bound.Method, generated.Method, service.Method);
        foreach (int x in new[] { 0, 1, -3, 42, int.MinValue, int.MaxValue })
        {
            int expected = unchecked(x * 3 + 1);
            Check(await bound(x, default) == expected && await service(x, generated, default) == expected,
                "Wrong calculation");
        }

        var changed = Compile("Rate", "int Rate(int x) { return x * 3 + 2; }");
        string fresh = Cil.ReadRevision(query, changed);
        Check(fresh != revision, "Changed body retained its revision");
        var updated = Assembly.Load(Emit(changed, fresh)).GetType(Api + "Bound", true)!
            .GetMethod("Query")!.CreateDelegate<Provider>();
        Check(await updated(8, default) == 26 && await bound(8, default) == 25, "Stale implementation reused");
        RejectBindings(query, rate, changed, revision);
        await Observe(bound, generated, service);
        await ArbitraryCallbacks(service);
        await CheckSequence(args switch
        {
            [] => null,
            ["--emit-quote", var path] => path,
            _ => throw new ArgumentException("Expected [--emit-quote NEW_FILE].")
        });
        Console.WriteLine("PASS emitted closed read, stale revisions, unsupported bindings, observation and dynamic failures");
    }

    private static void RejectBindings(LibraryFunction query, LibraryFunction rate, LibraryFunction changed, string revision)
    {
        // A fresh digest is deliberately supplied for unsupported shapes.
        // Their code still has to satisfy the proof.
        void Reject(LibraryFunction service, LibraryFunction impl, int slot = 2, string import = "Lookup",
            string? pin = null)
        {
            var bytes = Cil.EmitWithBoundRead(Name, Api, service, slot, import, impl, pin ?? Cil.ReadRevision(service, impl));
            Check(bytes.SequenceEqual(Cil.Emit(Name, Api, [service])), "Expected exact ordinary image");
        }
        Reject(query, changed, pin: revision);
        Reject(query, rate, slot: 1);
        Reject(query, rate, import: "Other");
        Reject(query, Compile("Rate", "int Rate(int x) { return 32 / x; }"));
        Reject(query, Compile("Rate", "int Rate(int x) { return Lookup(x); }"));
        Reject(query, Compile("Rate", "int Rate(int x) { var ignored = Save(x); return x; }"));
        Reject(query, Compile("Rate", "int Rate(int x) { var ignored = Lookup(x); return x; }"));
        Reject(query, Compile("Rate", "int Rate(int x, int y) { return x + y; }"));
        Reject(query, Compile("Rate", "text Rate(text x) { return x; }"));
        Reject(Compile("Query", "int Query(int id) { return Save(id); }"), rate, import: "Save");
        Reject(Compile("Query", "int Query(int id) { var x = Lookup(id); return x + 1; }"), rate);
        Reject(Compile("Query", "int Query(int id) { if (id) { return Lookup(id); } else { return id; } }"), rate);
        var bad = rate with { Graph = rate.Graph with { Result = 0 } };
        try { _ = Cil.EmitWithBoundRead(Name, Api, query, 2, "Lookup", bad, revision); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid provider graph bypassed verification");
    }

    private static async Task Observe(Provider bound, Provider generated, Dynamic service)
    {
        using var active = new CancellationTokenSource();
        Check(await bound(7, active.Token) == 22, "Cancelable invocation");
        foreach (var token in new[] { default, active.Token })
        {
            using var trace = CallbackTrace.Begin();
            Check(await bound(7, token) == 22, "Bound observed invocation");
            var events = trace.Snapshot();
            Check(events is [{ Slot: 2, Export: "Query", Import: "Lookup", Phase: "start" },
                { Slot: 2, Export: "Query", Import: "Lookup", Phase: "ok" }], "Missing events");
            using var reference = CallbackTrace.Begin();
            Check(await service(7, generated, token) == 22 &&
                events.SequenceEqual(reference.Snapshot()), "Observed fallback differs");
        }
        active.Cancel();
        using var stopped = CallbackTrace.Begin();
        var task = bound(7, active.Token);
        try { await task; }
        catch (OperationCanceledException e) when (e.CancellationToken == active.Token && task.IsCanceled)
        {
            Check(stopped.Snapshot().Length == 0, "Pre-cancel admitted work");
            return;
        }
        throw new InvalidOperationException("Bound cancellation lost");
    }

    private static async Task ArbitraryCallbacks(Dynamic service)
    {
        Check(await service(9, (_, _) => Task.FromResult(-43), default) == -43, "Dynamic replacement ignored");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        bool rejected = false;
        try { _ = service(4, null!, canceled.Token); }
        catch (ArgumentNullException ex) when (ex.ParamName == "Lookup") { rejected = true; }
        Check(rejected, "Dynamic null binding must fail synchronously before cancellation");

        var cause = new IOException("provider");
        (Provider Callback, Func<Exception, bool> Matches)[] failures =
        [
            ((_, _) => throw cause, e => ReferenceEquals(e, cause)),
            ((_, _) => Task.FromException<int>(cause), e => ReferenceEquals(e, cause)),
            ((_, _) => null!, e => e is InvalidDataException && e.Message.Contains("null task")),
            ((_, _) => Task.FromCanceled<int>(canceled.Token),
                e => e is InvalidDataException { InnerException: OperationCanceledException foreign } &&
                    foreign.CancellationToken == canceled.Token)
        ];
        foreach (var (callback, matches) in failures)
        {
            using var trace = CallbackTrace.Begin();
            var task = service(2, callback, default);
            try { await task; }
            catch (Exception ex) when (matches(ex))
            {
                Check(task.IsFaulted && trace.Snapshot() is [{ Phase: "start" }, { Phase: "failed" }],
                    "Failure classification");
                continue;
            }
            throw new InvalidOperationException("Dynamic provider failure lost");
        }

        foreach (bool fail in new[] { false, true })
        {
            using var caller = new CancellationTokenSource();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool cleaned = false;
            async Task<int> Pending(int value, CancellationToken token)
            {
                try
                {
                    await release.Task;
                    if (fail) throw cause;
                    token.ThrowIfCancellationRequested();
                    return value;
                }
                finally { cleaned = true; }
            }
            using var trace = CallbackTrace.Begin();
            var job = service(1, Pending, caller.Token);
            caller.Cancel();
            Check(!job.IsCompleted && !cleaned, "Premature settlement");
            release.SetResult();
            try { await job; }
            catch (Exception error) when (fail ? ReferenceEquals(error, cause) :
                error is OperationCanceledException oce && oce.CancellationToken == caller.Token)
            {
                Check(cleaned && job.IsCanceled == !fail &&
                    trace.Snapshot().Last().Phase == (fail ? "failed" : "canceled"), "Late cleanup or outcome");
                continue;
            }
            throw new InvalidOperationException("Lost late outcome");
        }
    }
}
