// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// A named fold step is an ordinary function. Its state and item are supplied
// by the fold, even when another exported caller always supplies item zero.
internal static class FoldSpecializationChecks
{
    private const string RunFold = "Client.Reduce";
    private const string Direct = "Client.Direct";
    private const string Step = "Engine.Step";
    private const string Branch = "if(i!=0){return 99;}return s+i;";

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Fold specialization failed for " + detail);
    }

    private static SourceText Client(bool bytes)
    {
        string type = bytes ? "bytes" : "int";
        string fold = bytes ? "FoldBytes" : "Fold";
        return new($$"""
            namespace Client;
            import Engine;
            private const int Enabled=1;
            public int Reduce({{type}} n){
                if(Enabled>0){return {{fold}}(n,7,Step);}
                return 1/0;
            }
            public int Direct(int n){return Step(n,0);}
            """, "Client.gv");
    }

    private static void Compare(GivePackage package, bool bytes, bool shared, bool fault = false)
    {
        var before = EntryPackage.Read(package.Model.Write());
        var after = EntryPackage.Read(GiveSpecialization.Apply(before).Write());
        string label = $"{(bytes ? "bytes" : "count")} shared={shared} fault={fault}";
        // A no-op fallback would hide both regressions. The cold division
        // disappears, while the live step must survive with both parameters.
        Check(before.Analyze(RunFold).Plan.Steps.Any(s => s.Activity.Name == "Div") &&
            !after.Analyze(RunFold).Plan.Steps.Any(s => s.Activity.Name == "Div") &&
            after.Write().Length < before.Write().Length, "missing rewrite " + label);
        foreach (var model in new[] { before, after })
        {
            string stage = ReferenceEquals(model, before) ? "original" : "specialized";
            var root = model.Analyze(RunFold);
            string operation = (bytes ? "FoldBytes." : "Fold.") + Step;
            Check(root.Plan.Steps.Any(s => s.Activity.Name == operation) &&
                root.Dependencies.Single(d => d.Name == Step).Inputs is ["int", "int"], "lost step " + label);
            if (shared)
            {
                Check(model.Analyze(Direct).Dependencies.Any(d => d.Name == Step), "lost ordinary call " + label);
                Probe(Direct, 31, 31);
            }
            else Check(!model.Exports.Contains(Direct), "unexpected ordinary root");
            Probe(RunFold, bytes ? Array.Empty<byte>() : 0, 7);
            Probe(RunFold, bytes ? new byte[] { 0 } : 1, 7);
            Probe(RunFold, bytes ? new byte[] { 0, 1 } : 2, fault ? typeof(DivideByZeroException) : 99);
            if (bytes) Probe(RunFold, new byte[] { 255 }, fault ? 0 : 99);
            else Probe(RunFold, -1, typeof(ArgumentOutOfRangeException));

            void Probe(string entry, object input, object expected)
            {
                var runner = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Host"));
                foreach (bool prepared in new[] { false, true })
                {
                    object actual;
                    try { actual = prepared ? runner.Run([input]) : runner.RunChecked([input]); }
                    catch (Exception error) when (ScalarRunner.Classify(error) != null) { actual = error.GetType(); }
                    string sample = input is byte[] data ? Convert.ToHexString(data) : input.ToString()!;
                    Check(expected.Equals(actual),
                        $"{label} {stage} {entry}({sample}) prepared={prepared} expected {expected}, got {actual}");
                }
            }
        }
    }

    internal static void Run()
    {
        foreach (bool bytes in new[] { false, true })
        {
            var client = Client(bytes);
            SourceText engine = new("namespace Engine; public int Step(int s,int i){" + Branch + "}", "Engine.gv");
            // The fold is the only reference to the step in the first package.
            Compare(new([client, engine], entries: [RunFold]), bytes, false);
            Compare(new([client, engine], entries: [RunFold, Direct]), bytes, true);

            SourceText relay = new("namespace Engine; import Rates; public int Step(int s,int i){return Rate(s,i);}",
                "Engine.gv");
            GivePackage Build(string body, GivePackage? previous = null)
            {
                SourceText rates = new("namespace Rates; public int Rate(int s,int i){" + body + "}", "Rates.gv");
                return new([client, relay, rates], previous: previous, entries: [RunFold, Direct]);
            }

            var original = Build(Branch);
            Compare(original, bytes, true);
            const string changed = "if(i!=0){return 8/(1-i);}return s+i;";
            var edited = Build(changed, original);
            Check(edited.Model.Write().SequenceEqual(Build(changed).Model.Write()), "stale transitive step");
            Compare(edited, bytes, true, fault: true);

            // A dead binding compacts away before linking. The same operation
            // in a retained arm must still disqualify the step.
            const string loop = "var total=0;for(var j=0;j<i;j++){total=total+j;}";
            Check(Build(loop + Branch, original).Model.Write().SequenceEqual(original.Model.Write()),
                "unused loop survived");
            try
            {
                _ = Build("if(i<0){" + loop + "return total;}" + Branch, original);
                throw new Exception("Admitted guarded loop after transitive edit");
            }
            catch (InvalidDataException e) when (e.Message.Contains("GV4003", StringComparison.Ordinal)) { }
        }
        Console.WriteLine("PASS retained fold specialization, shared calls and transitive edits");
    }
}
