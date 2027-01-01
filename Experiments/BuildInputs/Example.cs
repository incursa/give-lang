// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class Example
{
    // Trusted closed templates. Substitutions have alphabets [0-9a-f]
    // and -?[0-9]+. The adapter hashes metadata before including it as a comment.
    public static GivePackage Build(Snapshot inputs, GivePackage? previous = null,
        GiveConstantLimits? limits = null, bool edit = false)
    {
        var countries = new SourceText($$"""
            namespace Atlas;
            // dependency {{inputs.Countries.Pin.Dependency()}}
            private string LoadCountries(bytes captured) {
                var text = DecodeUtf8(captured);
                var length = 0;
                foreach (var c in text) {
                    length = Require((int)c != 0, length + 1);
                }
                var rows = NonEmpty(TrimLines(SplitLines(text)));
                return Require(length > 0 && Count(rows) > 0, JoinLines(Sort(Distinct(rows))));
            }
            private const string Names = LoadCountries(Unhex("{{inputs.Countries.Hex}}"));
            public string ListNames() { return Names; }
            """, "Countries.gv");
        var stamp = new SourceText($$"""
            namespace Stamp;
            // dependency {{inputs.Clock.Pin.Dependency()}}
            private long CapturedTicks() { return {{inputs.Clock.Decimal}}L; }
            private long BuildStamp(long value) { return Require(value >= 0L, value); }
            private const long Created = BuildStamp(CapturedTicks());
            private const long Witness = BuildStamp(CapturedTicks());
            public long Ticks() { return Created; }
            public bool Agrees() { return Created == Witness; }
            """, "Stamp.gv");
        var other = new SourceText("namespace Other; public int Code(){return 3;}" +
            (edit ? " // unrelated edit" : ""), "Other.gv");
        return new([countries, stamp, other], previous,
            entries:["Atlas.ListNames", "Stamp.Ticks", "Stamp.Agrees", "Other.Code"],
            budget:new() { Constants = limits ?? new() });
    }

    public static string Verify(GivePackage app, string names, long ticks)
    {
        var bytes = app.Model.Write();
        var model = EntryPackage.Read(bytes);
        string[] retained = ["Atlas.ListNames", "Atlas.Names", "Stamp.Created", "Stamp.Witness",
            "Stamp.Ticks", "Stamp.Agrees", "Other.Code"];
        var actual = model.Definitions.Select(d => d.Name).ToHashSet();
        if (!actual.SetEquals(retained)) throw new Exception("retained " + string.Join(", ", actual));
        foreach (var body in model.Definitions)
        {
            foreach (var step in body.Plan.Steps)
            {
                var op = step.Activity.Name;
                if (op is not ("Text" or "Const" or "Const64" or "Same" or
                    "call.Atlas.Names" or "call.Stamp.Created" or "call.Stamp.Witness"))
                    throw new Exception("unexpected retained operation " + op);
            }
        }

        void Run(string name, object expected)
        {
            var entry = model.Link([name], [])[name];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("unexpected provider"));
            var result = runner.RunChecked([], default, new IterationOptions(maxIterations:0));
            if (!expected.Equals(result)) throw new Exception($"{name} returned {result}");
        }
        Run("Atlas.ListNames", names);
        Run("Stamp.Ticks", ticks);
        Run("Stamp.Agrees", true);
        Run("Other.Code", 3);
        return Pin.Digest(bytes);
    }
}
