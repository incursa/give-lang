// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Apps;

internal static class AppTests
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static Flow Compile(string program)
    {
        var emit = new Compilation(SyntaxTree.ParseText(program)).Emit();
        Require(emit.Success, string.Join(", ", emit.Diagnostics));
        Verifier.Verify(emit.Graph!);
        return emit.Graph!;
    }

    private static async Task WriteLifetime()
    {
        var manifest = new Manifest("Writes", "Receipt timing", [],
            new() { ["first"] = "First", ["second"] = "Second" });
        const string source = """
            int main(){
                var x=42;
                var a=write(output.first,x);
                var b=write(output.second,x);
                return b;
            }
            """;
        foreach (bool serial in new[] { false, true })
        {
            var graph = Compile((serial ? "serial " : "") + source);
            var first = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new List<string>();
            var events = new List<Transition>();
            Task<int> Write(string name, int value)
            {
                started.Add(name);
                return name == "first" ? first.Task : Task.FromResult(value);
            }
            var run = Runtime.Run(graph, manifest, Package.Load(Cil.Emit(graph)),
                new Dictionary<string,int>(), new(MaxReads:1), events.Add, writer:Write);
            Require(!run.IsCompleted, "A pending write must participate in drain.");
            Require(started.SequenceEqual(serial ? ["first"] : ["first", "second"]),
                "A pending write should block only dependent work.");
            Require(events.Any(e => e.Kind == "publish") == !serial, "Wrong publication before receipt.");
            first.SetException(new IOException("lost receipt"));
            var report = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!report.Success && report.Result == (serial ? null : 42) &&
                report.Events.Count(e => e.Kind == "failed" && e.Resource == "first") == 1 &&
                report.Events[^1].Kind == "drain", "A late failed receipt must remain visible.");
            Require(started.Count == (serial ? 1 : 2), "Unexpected extra write.");
        }
    }

    public static async Task Test()
    {
        await WriteLifetime();
        var source = """
            int main(){
                var n=read(units);
                var remote=read(remote);
                var cost=n*(remote+1);
                var price=Pick(n,cost);
                var shown=write(total,price);
                return shown;
            }
            int Pick(int units,int cost){
                if(units < 10){return units*12;}else{return cost;}
            }
            """;
        var graph = Compile(source);
        var manifest = new Manifest("Order", "Test", [new("units","Units",4),new("remote","Rate",8,100,true)],
            new() { ["total"]="Total" });
        var values = new Dictionary<string,int> { ["units"]=4, ["remote"]=8 };
        var log = new StringWriter();
        var answers = ConsoleLibrary.Prompt(manifest, new StringReader("oops\n\n-7\n"), log);
        Require(answers?["units"] == 4 && answers["remote"] == -7 && log.ToString().Contains("integer"), "Prompt retry");
        Require(ConsoleLibrary.Prompt(manifest, new StringReader("q\n"), log) == null, "Prompt cancellation");
        var eval = Package.Load(Cil.Emit(graph));
        foreach (bool lateFailure in new[] { false, true })
        {
            // The token is actually signaled. The provider deliberately delays acknowledgement.
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken token = default;
            var events = new List<string>();
            var run = Runtime.Run(graph, manifest, eval, values, new(), e => events.Add(e.Kind),
                (spec, v, stop) => {
                    if (spec.Name != "remote") return Task.FromResult(v);
                    token = stop;
                    return gate.Task;
                });
            Require(token.IsCancellationRequested && events.Contains("publish") &&
                !events.Contains("drain") && !run.IsCompleted, "Publication or cancellation incorrectly waited for provider");
            if (lateFailure) gate.SetException(new IOException("late fault"));
            else gate.SetCanceled(token);
            var report = await run;
            Require(report.Result == 48 && report.Success != lateFailure &&
                events.Count(k => k == "cancel-request") == 1 && events[^1] == "drain" &&
                events.Contains(lateFailure ? "failed" : "canceled"), "Lost cancellation or late failure");
        }

        // Adding a live consumer, an observable check, or a serial permission retains
        // the same producer, even if the selected price itself doesn't need it.
        foreach (var extra in new[] { "var audit=check(cost);", "var audit=cost/remote;", "var audit=write(saved,cost);", "serial" })
        {
            var variant = Compile(extra == "serial" ? "serial " + source :
                source.Replace("return shown;", extra + "return shown;"));
            var app = extra.Contains("saved") ? manifest with { Outputs = new() { ["total"]="Total", ["saved"]="Saved" } } : manifest;
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken token = default;
            bool published = false;
            var run = Runtime.Run(variant, app, Package.Load(Cil.Emit(variant)), values, new(),
                e => published |= e.Kind == "publish",
                (spec, v, stop) => {
                    if (spec.Name != "remote") return Task.FromResult(v);
                    token = stop;
                    return gate.Task;
                });
            Require(token.CanBeCanceled && !token.IsCancellationRequested && !run.IsCompleted &&
                published == (extra != "serial"), "Canceled a live dependency or ignored serial permission.");
            gate.SetResult(8);
            var result = await run;
            Require(result is { Result: 48, Success: true } && !result.Events.Any(e => e.Kind == "cancel-request"),
                "Shared producer lost a consumer.");
        }

        // Two concurrent invocations of one artifact must never share cancellation.
        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bulk = Runtime.Run(graph, manifest, eval, new Dictionary<string,int>(values) { ["units"]=10 }, new(),
            provider: (i, v, _) => i.Name == "remote" ? held.Task : Task.FromResult(v));
        var retail = await Runtime.Run(graph, manifest, eval, values, new());
        Require(!bulk.IsCompleted && retail is { Result: 48, Success: true } &&
            retail.Events.Count(e => e.Kind == "canceled") == 1, "Cross-invocation cancellation.");
        held.SetResult(8);
        Require((await bulk) is { Result: 90, Success: true }, "Bulk rate missing.");

        var ordinary = manifest with { Inputs = [manifest.Inputs[0], manifest.Inputs[1] with { Cancelable=false }] };
        var failed = await Runtime.Run(graph, ordinary, eval, values, new("remote"));
        Require(failed is { Result: 48, Success: false } && failed.Events.All(e => e.Kind != "cancel-request"),
            "Ordinary input auto-canceled.");
        Console.WriteLine("PASS console, backward demand, late faults, shared inputs, serial gates and invocation isolation");
    }
}
