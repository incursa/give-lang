// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Runtime;
using Operation = Monad.Runtime.ResourceMethod<System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>>;

namespace Monad.Library;

internal static partial class AsyncTests
{
    public static async Task Test()
    {
        await Sequences();
        await NestedArguments();
        await Grouped();
        ClrImport probe = new("Probe", TextKind.Int, TextKind.Int, ClrEffect.Read);
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText("""
            bytes Keep(int key, bytes left, bytes right) {
                var flag = Probe(key);
                if (flag) { return left; } else { return right; }
            }
            lines Labels(lines source) {
                var key = 1;
                var flag = Probe(key);
                if (flag) { return source; }
                else { var sorted = Sort(source); return sorted; }
            }
            int Mapped(int key) { var v = Probe(key); return v; }
            int Plain(int input) { return input; }
            int Dormant(int key) { var pending = Probe(key); return key; }
            """), ["Keep", "Labels", "Mapped", "Plain", "Dormant"], [probe]);
        if (!analysis.Diagnostics.IsEmpty)
            throw new Exception(string.Join(Environment.NewLine, analysis.Diagnostics));

        var functions = analysis.Functions;
        var image = Cil.Emit("AsyncTests", "Test.Exports", functions);
        Check(image.SequenceEqual(Cil.Emit("AsyncTests", "Test.Exports", functions)));
        var api = Assembly.Load(image).GetType("Test.Exports", true)!;
        CilTests.CheckBodies(api, functions);
        var keep = api.GetMethod("Keep")!.CreateDelegate<Func<int, byte[], byte[],
            Func<int, CancellationToken, Task<int>>, CancellationToken, Task<byte[]>>>();
        var labels = api.GetMethod("Labels")!.CreateDelegate<Func<string[],
            Func<int, CancellationToken, Task<int>>, CancellationToken, Task<string[]>>>();

        var dormant = api.GetMethod("Dormant")!.CreateDelegate<Func<int,
            Func<int, CancellationToken, Task<int>>, CancellationToken, Task<int>>>();
        Check(await dormant(42, (_, _) => throw new Exception("Unused read ran."), default) == 42);
        try { await dormant(0, null!, default); throw new Exception("Unused read lost its contract."); }
        catch (ArgumentNullException e) when (e.ParamName == "Probe") { }

        // Both calls suspend after entry. Changes to a caller's arrays must not
        // affect the chosen branch, including when it just forwards a parameter.
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        Task<int> Wait(int key, CancellationToken token)
        {
            Check(key == 1 && token == default);
            reads++;
            return release.Task;
        }
        byte[] bytes = [42];
        string[] rows = ["z", "a"];
        var pendingBytes = keep(1, bytes, [], Wait, default);
        var pendingLines = labels(rows, Wait, default);
        Check(!pendingBytes.IsCompleted && !pendingLines.IsCompleted && reads == 2);
        bytes[0] = 0;
        rows[0] = "changed";
        release.SetResult(1);
        Check((await pendingBytes).Single() == 42);
        Check((await pendingLines).SequenceEqual(["z", "a"]));
        Check((await labels(rows, (_, _) => Task.FromResult(0), default)).SequenceEqual(["a", "changed"]));

        // These graphs are individually legal but disagree on the project ABI.
        var plain = functions[3];
        Reject(plain with { Name = "Probe" });
        Reject(plain with { ParameterNames = ["Probe"] });
        Reject(functions[2] with { ClrImports = [probe with { Effect = ClrEffect.Pure }] });
        void Reject(LibraryFunction other)
        {
            DataVerifier.VerifyLibrary(other);
            try { Cil.Emit("Bad", "Test.Bad", [functions[0], other]); }
            catch (InvalidDataException) { return; }
            throw new Exception("Inconsistent assembly contracts were accepted.");
        }
    }

    private static async Task NestedArguments()
    {
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText("""
            int First(int a, int b) { return a; }
            int Twice(int a) { return a+a; }
            int Deferred(int n) { return First(Twice(Read(n+2)), Read(0)); }
            int Log(int n) {
                if (n) { return First(Record(Record(1)), Record(3)); }
                else { return Record(4); }
            }
            serial int Serial(int n) { var checked = 10/n; return First(Record(3), Record(4)); }
            int Calc(int n) { return Twice(Twice(n*2+3)+1); }
            int Mixed(int n) { return Read(n) * 3 + Twice(Read(n+1)); }
            int Ordered(int n) { return Record(n) + Record(n+1) * Record(n+2); }
            """), ["Deferred", "Log", "Serial", "Calc", "Mixed", "Ordered"],
            [new("Read", TextKind.Int, TextKind.Int, ClrEffect.Read),
             new("Record", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "db" }]);
        Check(analysis.Diagnostics.IsEmpty);
        var image = Cil.Emit("Nested", "Nested.Exports", analysis.Functions);
        var api = Assembly.Load(image).GetType("Nested.Exports", true)!;
        var seen = new List<int>();
        Task<int> Host(int n, CancellationToken token)
        {
            seen.Add(n);
            return Task.FromResult(n + 1);
        }
        Task<int> Invoke(string name, int n)
        {
            seen.Clear();
            var call = api.GetMethod(name)!.CreateDelegate<Func<int, Func<int, CancellationToken, Task<int>>,
                CancellationToken, Task<int>>>();
            return call(n, Host, default);
        }

        Check(await Invoke("Deferred", 4) == 14 && seen.SequenceEqual([6]));
        Check(await Invoke("Log", 1) == 3 && seen.SequenceEqual([1, 2, 3]));
        Check(await Invoke("Log", 0) == 5 && seen.SequenceEqual([4]));
        Check(await Invoke("Serial", 2) == 4 && seen.SequenceEqual([3, 4]));
        try { await Invoke("Serial", 0); throw new Exception("Missing permission failure"); }
        catch (InvalidDataException e) when (e.Message == "division by zero") { Check(seen.Count == 0); }

        Check(await Invoke("Ordered", 1) == 14 && seen.SequenceEqual([1, 2, 3]));
        var mixed = api.GetMethod("Mixed")!.CreateDelegate<Func<int, Func<int, CancellationToken, Task<int>>,
            CancellationToken, Task<int>>>();
        var pending = Enumerable.Range(0, 2).Select(_ =>
            new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var job = mixed(0, (n, _) =>
        {
            if (Interlocked.Increment(ref calls) == 2) both.TrySetResult();
            return pending[n].Task;
        }, default);
        await both.Task.WaitAsync(TimeSpan.FromSeconds(10));
        pending[1].SetResult(9);
        Check(!job.IsCompleted);
        pending[0].SetResult(5);
        Check(await job.WaitAsync(TimeSpan.FromSeconds(10)) == 33 && calls == 2);

        var calc = api.GetMethod("Calc")!.CreateDelegate<Func<int, int>>();
        foreach (int i in Enumerable.Range(-128, 257).Append(int.MaxValue).Append(int.MinValue))
            Check(calc(i) == unchecked(((i * 2 + 3) * 2 + 1) * 2));
    }

    private static async Task Grouped()
    {
        ClrImport operation = new("First", TextKind.Int, TextKind.Int, ClrEffect.Ordered)
            { Resource = "one", Groups = ["x", "y"] };
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText("""
            int Combine(int n) {
                var a = First(n);
                var b = Second(n);
                return a+b;
            }
            int Only(int n) { var a = First(n); return a; }
            """), ["Combine", "Only"], [operation, operation with { Name = "Second", Resource = "two" }]);
        Check(analysis.Diagnostics.IsEmpty);
        Check(Cil.ChooseBody(LibraryPlanning.Create(analysis.Functions[0])).Reason == "grouped-resource");
        var other = analysis.Functions[1] with { ClrImports = [operation with { Groups = ["y", "x"] }] };
        var dll = Cil.Emit("Grouped", "Test.Grouped", [analysis.Functions[0], other]);
        var combine = Assembly.Load(dll).GetType("Test.Grouped")!.GetMethod("Combine")!
            .CreateDelegate<Func<int, Operation, Operation, CancellationToken, Task<int>>>();
        int calls = 0;
        Operation Bind(ResourceScope receiver) => receiver.Bind<int, int>(["y", "x"], (n, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(n);
        });
        var one = new ResourceScope();
        try
        {
            await combine(1, Bind(one), Bind(one), default);
            throw new Exception("An alias of statically independent receivers was accepted.");
        }
        catch (ArgumentException) { Check(calls == 0); }
        Check(await combine(4, Bind(one), Bind(new()), default) == 8 && calls == 2);
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Exception("Async export contract mismatch.");
    }
}
