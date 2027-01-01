// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// A serial caller waits for each helper's result, including results it does
// not use. That wait must not reach the private operands of the helper.
internal static class SerialRecoveryChecks
{
    private const string Root = "Study.main";
    private const string Try = "private int Try(int n){return Recover(8/n,9);}";
    private const string Pair = "private record Pair{int x;int y;}";
    private const string Id = "private int Id(int x){return x;}";

    internal static void Run()
    {
        PriorModel();
        Compare(Try, "return Try(n);", 9, 4);
        Compare(Try, "var saved=Try(n);return saved+1;", 10, 5);
        Compare(Pair + "private PairResult Try(int n){return Attempt(Pair(7,8/n));}",
            "var r=Try(n);return r.error*100+r.ok*10+Attempt(r.value.x).error;", 204, 10);
        Compare(Pair + "private Pair Pick(int n){return Recover(Pair(7,8/n),Pair(9,4));}",
            "return Pick(n).x;", 9, 7);
        Compare(Pair + "private int First(int n){return Pair(7,8/n).x;}", "return First(n);", 7, 7);
        Compare(Try + Id + "private int Relay(int n){return Id(Try(n));}", "return Id(Relay(n));", 9, 4);

        // A real sibling still commits. Its failure may follow a handled
        // failure or precede a successful forwarded value.
        Compare(Try, "var a=Try(n);var b=2147483647+1;return a;", typeof(OverflowException), typeof(OverflowException));
        Compare(Try, "var a=8/n;var b=Try(n);return b;", typeof(DivideByZeroException), 4);
        Compare(Id + "private serial int Force(int x){var saved=Id(x);return 3;}" +
            "private int Hide(int n){return Force(8/n);}", "return Hide(n);", typeof(DivideByZeroException), 3);
        Compare(Pair + "private Pair Make(int n){return Pair(7,8/n);}",
            "var row=Make(n);return row.x;", typeof(DivideByZeroException), 7);
        Compare(Try, "if(n==0){return 6;}return Try(n);", 6, 4);
        Cancellation();
        Console.WriteLine("PASS serial recovery boundaries, forwarding, cancellation and prior model");
    }

    private delegate object Execute(int input, CancellationToken token = default, IterationOptions? options = null);

    private static IEnumerable<(string Path, Execute Run)> Programs(string helpers, string body)
    {
        var file = new SourceText($"namespace Study;{helpers} public serial int main(int n){{{body}}}", "Study.gv");
        var plan = DataCompiler.BindGive(SyntaxTree.ParseGiveText(file)).Plan().Scalar
            ?? throw new Exception("Missing scalar control for " + body);
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        yield return ("checked scalar", (n, token, options) => ScalarRunner.RunChecked(scalar, n, token, options));
        yield return ("guided scalar", (n, token, options) => ScalarRunner.Run(scalar, n, token, options));
        var package = new GivePackage([file], entries: [Root]).Model;
        foreach (bool specialize in new[] { false, true })
        {
            var app = EntryPackage.Read((specialize ? GiveSpecialization.Apply(package) : package).Write());
            var runner = new EntryRunner(app.Link([Root], [])[Root], (_, _) => throw new Exception("Unexpected host"));
            string label = specialize ? "specialized" : "original";
            yield return (label + " checked", (n, token, options) => runner.RunChecked([n], token, options));
            yield return (label + " prepared", (n, token, options) => runner.Run([n], token, options));
        }
    }

    private static void Compare(string helpers, string body, object zero, object two)
    {
        foreach (var (path, run) in Programs(helpers, body))
        foreach (var (n, expected) in new[] { (0, zero), (2, two) })
        {
            object actual;
            try { actual = run(n); }
            catch (Exception e) when (ScalarRunner.Classify(e) != null) { actual = e.GetType(); }
            if (!actual.Equals(expected))
                throw new Exception($"{path} input {n} expected {expected}, got {actual} for {helpers} {body}");
        }
    }

    private static void Cancellation()
    {
        const string helpers = """
            private int Walk(int n) {
                var total=0;
                for (var i=0; i<n; i++) { total=total+1; }
                return total;
            }
            private int Try(int n){return Recover(8/n,Walk(3));}
            """;
        foreach (var (path, run) in Programs(helpers, "return Try(n);"))
        {
            using var stop = new CancellationTokenSource();
            int visits = 0;
            var options = new IterationOptions(observe: e =>
            {
                if (e.Phase != IterationPhase.Visit) return;
                visits++;
                stop.Cancel();
            });
            if (!run(2, stop.Token, options).Equals(4) || visits != 0)
                throw new Exception("Admitted dormant fallback on " + path);
            if (!run(0).Equals(3)) throw new Exception("Missing fallback on " + path);
            try { run(0, stop.Token, options); }
            catch (OperationCanceledException e) when (stop.IsCancellationRequested && e.CancellationToken == stop.Token && visits == 1) { continue; }
            throw new Exception("Lost fallback cancellation on " + path);
        }
    }

    private static void PriorModel()
    {
        // Signed b100aeb put an explicit success edge on the raw division.
        // Its archived scalar plan must retain that edge and its behavior.
        var plan = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 8),
            new(3, Form.Apply, "Div", "int", [2,1], [], []),
            new(4, Form.Constant, "Const", "int", [], [], [], Literal: 9),
            new(5, Form.Apply, "Recover", "int", [3,4], [], []),
            new(6, Form.Apply, "Copy", "int", [5], [], [2,3,4,5])
        ], 6));
        var wire = Encoding.UTF8.GetBytes(plan.Write() + "\n");
        if (Convert.ToHexStringLower(SHA256.HashData(wire)) !=
            "e007fbbbb2a37f4dfdb1e435bbc115b9bb6dda99034d6c330448a6fb7ad9e1f8")
            throw new Exception("Changed historical serial wire");
        var old = ScalarPlan.Read(wire);
        foreach (bool guided in new[] { false, true })
        {
            try { _ = guided ? ScalarRunner.Run(old, 0) : ScalarRunner.RunChecked(old, 0); }
            catch (DivideByZeroException) { continue; }
            throw new Exception("Ignored explicit historical division edge");
        }
    }
}
