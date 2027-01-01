// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.MapExecution;

if (args is [] or ["--row-placement"]) RowPlacementChecks.Run();
if (args is ["--row-placement"]) return;
if (args is ["--policy-oracle"]) { ShiftChecks.PolicyOracle(); return; }
if (args is [] or ["--block-state"]) BlockLifetimeChecks.Run();
if (args is [] or ["--block-state"]) BlockLifetimeChecks.Measure();
if (args is [] or ["--loop-stress"] or ["--block-state"]) BlockLifetimeChecks.Stress();
if (args is [] or ["--saved-fields"] or ["--block-state"]) BlockLifetimeChecks.SavedFields();
if (args is ["--saved-fields"] or ["--loop-stress"] or ["--block-state"]) return;
if (args is ["--frontend-requests", var frontend]) { CompilerRequestChecks.Run(frontend, false); return; }
if (args is ["--compiler-requests", var compiler]) { CompilerRequestChecks.Run(compiler, true); return; }
if (args is [] or ["--text-loops"] or ["--text"]) TextLoopChecks.Run();
if (args is ["--text-loops"]) return;
if (args is [] or ["--source-state"] or ["--text"]) SourceStateChecks.Run();
if (args is ["--source-state"]) return;
if (args is [] or ["--text"]) TextIndexChecks.Run();
if (args is ["--text"]) return;
if (args is [] or ["--build-bytes"]) ByteBuildChecks.Run();
if (args is ["--build-bytes"]) return;
if (args is [] or ["--build-text"]) TextBuildChecks.Run();
if (args is ["--build-text"]) return;
LoopChecks.Run();
if (args is ["--fare-loop"]) return;
ShiftChecks.Run();
if (args is ["--shifts"]) return;

var syntax = SyntaxTree.ParseGiveText(new SourceText("""
    int main(int n) {
        var sum=0;
        for(var i=0;i<n;i++){
            for(var j=0;j<2;j++){sum=sum+1;}
        }
        return sum;
    }
    """, "Visits.gv"));
var program = DataCompiler.AnalyzeGive(syntax).Scalar ?? throw new Exception("Expected scalar plan.");
using var stop = new CancellationTokenSource();
int visits = 0;
var phases = new List<IterationPhase>();
var watch = new IterationOptions(observe: e =>
{
    phases.Add(e.Phase);
    if (e.Phase == IterationPhase.Visit && ++visits == 3) stop.Cancel();
});
void Cancel()
{
    try { ScalarRunner.TraceWithActivations(program, 2, stop.Token, watch); }
    catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { return; }
    throw new Exception("Canceled trace returned.");
}
Cancel();
int count = phases.Count;
Cancel();
if (visits != 3 || phases.Count != count || phases.Count(p => p == IterationPhase.Open) !=
    phases.Count(p => p == IterationPhase.Close)) throw new Exception("Leaked cursor or restarted canceled trace.");

var error = new DivideByZeroException();
try
{
    ScalarRunner.TraceWithActivations(program, 2, iterations: new(observe: e =>
    {
        if (e.Phase == IterationPhase.Visit) throw error;
    }));
    throw new Exception("Host fault became a scalar event.");
}
catch (DivideByZeroException observed) when (ReferenceEquals(observed, error)) { }
try
{
    ScalarRunner.TraceWithActivations(program, 2, iterations: new(1));
    throw new Exception("Exceeded shared visit quota.");
}
catch (IterationLimitException) { }

var fresh = ScalarRunner.TraceWithActivations(program, 2);
if (fresh.Activations.Length != 7 || fresh.Activations[0] != new ScalarActivation("main", null, null, null)
    || fresh.Replay.Events.Last().Value != "4") throw new Exception("Recording state crossed invocations.");
Console.WriteLine("PASS scalar activation cancellation, cursor release, observer fault, quota and fresh run");

var single = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(
    "int main(int n){ var x=14/n; return Recover(x + 1, 7); }", "Recover.gv"))).Scalar!;
var history = ScalarRunner.TraceWithActivations(single, 0);
// All of these are legitimate Give failures if raised by the expression.
// None may enter the recovery arm when the debugger raised it.
foreach (var failure in new Exception[] { new OverflowException(), new InvalidDataException(),
    new ArgumentOutOfRangeException(), new DivideByZeroException(), new ContractException(),
    new OperationCanceledException() })
foreach (var n in new[] { 0, 2 })
{
    bool failed = false;
    try
    {
        ScalarRunner.DebugChecked(single, n, (row, _) =>
        {
            if (failed) throw new Exception("Evaluator continued after a debugger fault.");
            if (row.Operation == "Div") { failed = true; throw failure; }
        });
        throw new Exception("A failed debugger produced an application result.");
    }
    catch (Exception observed) when (ReferenceEquals(failure, observed)) { }
}
var rows = new List<(ScalarEvent Row, int? Origin)>();
var recovered = ScalarRunner.DebugChecked(single, 0, (row, origin) => rows.Add((row, origin)));
var faults = rows.Where(r => r.Row.Phase == "fault").ToArray();
if (recovered is not ScalarResult<int>.Success { Value: 7 } || faults.Length != 2 ||
    faults[0].Row.Operation != "Div" || faults[1].Row.Operation != "Add" ||
    faults.Any(r => r.Origin != faults[0].Row.Slot) ||
    rows.Last().Row.Caught != "DivisionByZero" || rows.Any(r => r.Row.Proven) ||
    !history.Replay.Events.SequenceEqual(ScalarRunner.TraceWithActivations(single, 0).Replay.Events))
    throw new Exception("Debug settlement lost fault origin, recovery or recording isolation.");
Console.WriteLine("PASS one-body checked debug settlement, fault origin, recovery and host fault isolation");
