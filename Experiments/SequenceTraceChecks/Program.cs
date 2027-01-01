// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Library;
using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;
using Pair = System.Func<int, int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

namespace SequenceTraceChecks;

internal static partial class Program
{
    private delegate Task<int> Chain(int x, Provider first, Provider second, Provider third, CancellationToken token);
    private delegate Task<int> Binary(int x, Provider first, Pair second, CancellationToken token);

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidDataException(detail);
    }

    private static Type Generate()
    {
        static string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file));
        static ClrImport Import(string name) => new(name, TextKind.Int, TextKind.Int, ClrEffect.Read);
        var source = Read("Quote.msf") + "\n" + Read("Flows.msf") +
            "\nint Binary(int n) { return Mix(n,Resolve(n)); }";
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(source),
            ["Quote", "Directory", "Balance", "Binary"],
            [new("Authorize", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "policy" },
             Import("Lookup"), new("Publish", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "ledger" },
             Import("Resolve"), Import("Fetch"), Import("Badge"), Import("Asset"), Import("Offset"),
             new("Mix", TextKind.Int, TextKind.Int, ClrEffect.Read, TextKind.Int)]);
        Require(analysis.Diagnostics.IsEmpty, string.Join("\n", analysis.Diagnostics));
        byte[] Emit() => Cil.Emit("SequenceTrace", "Generated.Service", analysis.Functions);
        var image = Emit();
        Require(image.SequenceEqual(Emit()), "unstable emission");
        var api = Assembly.Load(image).GetType("Generated.Service", true)!;
        Require(api.Assembly.GetExportedTypes().SequenceEqual([api]) &&
            api.GetMethods(BindingFlags.Public | BindingFlags.Static).Length == 4, "extra public API");
        Require(Decode(api.GetMethod("Balance")!).Count(instruction =>
            instruction.Call?.DeclaringType == typeof(AsyncIndependent) &&
            instruction.Call.Name == nameof(AsyncIndependent.RunDescriptor)) == 1,
            "independent reads lost their two-admission scheduler");
        Inspect(api, "Quote", ["Authorize", "Lookup", "Publish"], [2, 3, 7]);
        Inspect(api, "Directory", ["Resolve", "Fetch", "Badge"], [2, 3, 4]);
        Inspect(api, "Binary", ["Resolve", "Mix"], [2, 3]);
        return api;
    }

    // The service's rare and dense requests. Check every argument, publication
    // and receipt, switching tracing on the same generated delegate.
    private static async Task Quotes(Chain quote, bool dense, bool tracing)
    {
        int published = 0;
        for (int id = 1; id <= 2048; id++)
        {
            bool allow = (id % 16 != 0) == dense;
            int stage = 0, factor = id % 19 + 10, amount = 12000 / factor + id;
            Provider At(int index, int expected, int result) => (arg, _) =>
            {
                Require(++stage == index && arg == expected, $"quote {id} stage {index}");
                if (index == 3) published++;
                return Task.FromResult(result);
            };
            using var trace = tracing ? CallbackTrace.Begin() : null;
            var task = quote(id, At(1, id, allow ? 1 : 0), At(2, id, factor), At(3, amount, amount + 7), default);
            Require(task.IsCompletedSuccessfully && await task == (allow ? amount + 7 : -1) &&
                stage == (allow ? 3 : 1), "wrong receipt or callback count");
            if (trace != null)
            {
                CallbackEvent[] expected = [new(1, "Quote", 2, "Authorize", "start"), new(2, "Quote", 2, "Authorize", "ok"),
                    new(3, "Quote", 3, "Lookup", "start"), new(4, "Quote", 3, "Lookup", "ok"),
                    new(5, "Quote", 7, "Publish", "start"), new(6, "Quote", 7, "Publish", "ok")];
                Require(trace.Snapshot().SequenceEqual(expected.Take(stage * 2)), "wrong quote trace");
            }
        }
        Require(published == (dense ? 1920 : 128), "wrong publication count");
    }

    // A callback may change the observer and immediately re-enter this export.
    // The suspended outer call belongs to its original recorder even if its
    // scope is disposed and a different recorder is active on release.
    private static async Task Reenter(Chain directory, bool tracing)
    {
        static Task<int> Next(int x, CancellationToken _) => Task.FromResult(x + 1);
        using var outer = tracing ? CallbackTrace.Begin() : null;
        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        Task<int> First(int x, CancellationToken token)
        {
            outer?.Dispose();
            using var inner = tracing ? null : CallbackTrace.Begin();
            var nested = directory(x + 10, Next, Next, Next, token);
            Require(nested.IsCompletedSuccessfully && nested.Result == 14, "reentry");
            if (inner != null) CheckDirectory(inner);
            return pending.Task;
        }
        Task<int> Later(int x, CancellationToken token) { calls++; return Next(x, token); }
        var work = directory(1, First, Later, Later, default);
        Require(!work.IsCompleted && calls == 0 && (outer == null || outer.Snapshot() is [{ Phase: "start" }]),
            "admitted during suspension");
        outer?.Dispose();
        using var unrelated = CallbackTrace.Begin();
        pending.SetResult(20);
        Require(await work == 22 && calls == 2 && unrelated.Snapshot().Length == 0, "crossed invocation");
        if (outer != null) CheckDirectory(outer);

        static void CheckDirectory(CallbackTrace trace) =>
            Require(trace.Snapshot().SequenceEqual(new CallbackEvent[] {
                new(1, "Directory", 2, "Resolve", "start"), new(2, "Directory", 2, "Resolve", "ok"),
                new(3, "Directory", 3, "Fetch", "start"), new(4, "Directory", 3, "Fetch", "ok"),
                new(5, "Directory", 4, "Badge", "start"), new(6, "Directory", 4, "Badge", "ok") }), "directory trace");
    }

    private static async Task Interrupt(Binary binary, bool tracing, bool fail)
    {
        using var trace = tracing ? CallbackTrace.Begin() : null;
        using var caller = new CancellationTokenSource();
        var reply = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fault = new IOException("late");
        var local = new AsyncLocal<int> { Value = 4 };
        var task = binary(8, (x, _) => { local.Value = 5; return Task.FromResult(x + 3); }, (x, y, token) =>
        {
            Require(x == 8 && y == 11 && local.Value == 4 && token == caller.Token, "binary callback");
            local.Value = 6;
            return reply.Task;
        }, caller.Token);
        caller.Cancel();
        Require(local.Value == 4 && !task.IsCompleted, "lost provider boundary");
        if (fail) reply.SetException(fault);
        else reply.SetCanceled(caller.Token);
        try { await task; throw new InvalidDataException("lost interruption"); }
        catch (IOException error) when (fail && ReferenceEquals(error, fault)) { }
        catch (OperationCanceledException error) when (!fail && task.IsCanceled && error.CancellationToken == caller.Token) { }
        if (trace != null)
            Require(trace.Snapshot() is [_, _, { Import: "Mix", Phase: "start" }, { Import: "Mix" } last] &&
                last.Phase == (fail ? "failed" : "canceled"), "wrong terminal phase");
    }

    public static async Task Main()
    {
        var api = Generate();
        await GuardChecks(api);
        var quote = api.GetMethod("Quote")!.CreateDelegate<Chain>();
        var directory = api.GetMethod("Directory")!.CreateDelegate<Chain>();
        var binary = api.GetMethod("Binary")!.CreateDelegate<Binary>();
        foreach (bool tracing in new[] { false, true })
        {
            await Quotes(quote, false, tracing);
            await Quotes(quote, true, tracing);
            await Reenter(directory, tracing);
            await Interrupt(binary, tracing, false);
            await Interrupt(binary, tracing, true);
        }
        Console.WriteLine("8192 quotes, directory reentry and pending binary fault/cancellation passed");
    }
}
