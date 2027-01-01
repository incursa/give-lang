// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Keep the exercised clients identical to the files in the inventory lesson.
internal sealed partial class InventoryChecks
{
    private const string Entry = "Stock.main";
    private const string LocalPredicate = "private bool Valid(int amount){return true;}";
    private static readonly int[] Cuts = [12, 0, 10, 8454660, 8454661, 3, 7, 18];
    private static readonly int[] Indices = [int.MinValue, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, int.MaxValue, 4];
    private readonly SourceText length = new(Read("Length.gv"), "Length.gv");
    private readonly SourceText stock = Caller(Read("Stock.gv"));
    private readonly SourceText page = new(Read("Page.gv"), "Page.gv");
    private int checks, outcomes;

    private static string Read(string name)
    {
        using var file = typeof(InventoryChecks).Assembly.GetManifestResourceStream(name)
            ?? throw new Exception("Missing lesson file " + name);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private static SourceText Caller(string body) => new(body, "Stock.gv");
    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static GiveModule Pin(string name, SourceText file)
    {
        var wire = GiveModule.Create(name, [file]).Write();
        return GiveModule.Read(wire, Hash(wire));
    }

    private void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Inventory: " + detail);
        checks++;
    }

    private void Reject(Action action, string code, string? token = null)
    {
        try { action(); }
        catch (InvalidDataException ex) when (ex.Message.Contains(code, StringComparison.Ordinal))
        {
            if (token != null)
            {
                var error = ex.InnerException as GiveSourceError ?? throw new Exception("No source diagnostic.", ex);
                var span = error.Issue.Span;
                Check(error.Issue.Code == code && error.File.Path == stock.Path &&
                    error.File.Text.Substring(span.Start, span.Length) == token, ex.Message);
            }
            checks++;
            return;
        }
        throw new Exception($"Inventory: expected {code} at {token}.");
    }

    private SourceText Rule(string predicate, int factor = 254) =>
        new(length.Text.Replace("Inches { int amount; }",
            "Inches { int amount; requires Valid; }\nprivate bool Valid(int amount){return " + predicate + ";}")
            .Replace("= 254;", "= " + factor + ";"), length.Path);

    private async Task Exercise(string label, EntryPackage model, IEnumerable<int> inputs, Func<int, object> expected,
        string entry = Entry, Func<int, int>? visits = null)
    {
        var reduced = GiveSpecialization.Apply(model);
        Check(GiveSpecialization.Apply(reduced).Write().SequenceEqual(reduced.Write()), label + " specialization drift");
        foreach (var package in new[] { model, reduced })
        {
            byte[] wire = package.Write();
            var restored = EntryPackage.Read(wire);
            Check(restored.Write().SequenceEqual(wire), label + " noncanonical image");
            var link = restored.Link([entry], [])[entry];
            var sync = new EntryRunner(link, (_, _) => throw new Exception("Unexpected host call."));
            var asyncRunner = new AsyncEntryRunner(link, (_, _, _) => throw new Exception("Unexpected host call."));
            foreach (int n in inputs)
            {
                object want = expected(n);
                for (int mode = 0; mode < 4; mode++)
                {
                    int seen = 0;
                    int? limit = visits?.Invoke(n);
                    IterationOptions? options = limit == null ? null : new(limit, e =>
                    {
                        if (e.Phase == IterationPhase.Visit) seen++;
                    });
                    object actual;
                    try
                    {
                        actual = mode switch
                        {
                            0 => sync.RunChecked([n], default, options),
                            1 => sync.Run([n], default, options),
                            2 => await asyncRunner.RunCheckedAsync([n], default, options),
                            _ => await asyncRunner.RunAsync([n], default, options)
                        };
                    }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure.ToString(); }
                    Check(want.Equals(actual), $"{label}({n}), mode {mode}, expected {want}, got {actual}");
                    if (limit != null) Check(seen == limit, $"{label}({n}) mode {mode}, {seen} visits, expected {limit}");
                    outcomes++;
                }
            }
        }
    }

    internal static async Task Run()
    {
        var suite = new InventoryChecks();
        await suite.Pages();
        await suite.Validators();
        await suite.Constants();
        await suite.ArgumentOwnership();
        await suite.Specialization();
        suite.Boundaries();
        await suite.Modules();
        await suite.GrowingArrays();
        await suite.Bins();
        await suite.Ordinals();
        await suite.Sets();
        foreach (bool typed in new[] { false, true })
        {
            await suite.FrozenBins(typed);
            await suite.Supplier(typed);
        }
        Console.WriteLine($"PASS {suite.checks} inventory checks including {suite.outcomes} execution results");
    }

    private async Task Pages()
    {
        var units = Pin("Length", length);
        var pages = Pin("Give.Collections", page);
        Check(Hash(units.Write()) == "8d2f6d20c7731c8cfe278a28de8a36b7dcd83d480f7856fe0782c835c1739a4c",
            "Existing Length module changed.");
        Check(Hash(pages.Write()) == "8f4d8a3282b6fe8b110ccec41ffa3bf550458a291fd47718b352858f77cb883a",
            "Existing Page module changed.");
        var source = new GivePackage([stock, page, length], entries: [Entry]);
        byte[] original = source.Model.Write();
        Check(source.Model.Version == "give.entries.v19" && source.Model.UsesForeignFields,
            "Missing field ownership.");
        foreach (var candidate in new[]
        {
            new GivePackage([length, page, stock], source, entries: [Entry]),
            new GivePackage([stock, page], modules: [units], entries: [Entry]),
            new GivePackage([stock, length], modules: [pages], entries: [Entry]),
            new GivePackage([stock], modules: [pages, units], entries: [Entry]),
            new GivePackage([stock], modules: [units, pages], entries: [Entry]),
            new GivePackage([Caller(stock.Text.Replace("At(Cuts", "At<Inches>(Cuts"))],
                modules: [units, pages], entries: [Entry])
        }) Check(candidate.Model.Write().SequenceEqual(original), "Source, pin or explicit argument changed the model.");

        using var saved = JsonDocument.Parse(Read("Stock.gv.tests.json"));
        foreach (var test in saved.RootElement.GetProperty("cases").EnumerateArray())
        {
            int input = int.Parse(test.GetProperty("input").GetString()!);
            object answer = test.TryGetProperty("failure", out var failure) ? failure.GetString()! :
                int.Parse(test.GetProperty("value").GetString()!);
            Check(answer.Equals(ConvertLength(input is >= 0 and < 8 ? Cuts[input] : -1, 254)), "Bad saved answer.");
        }
        await Exercise("original", source.Model, Indices, n => ConvertLength(n is >= 0 and < 8 ? Cuts[n] : -1, 254));

        // Storing an int and constructing the unit at the call site stays on the older profile.
        var plain = Caller("""
            namespace Stock;
            import Give.Collections;
            import Length;
            private const Page<int> Cuts = Page<int>(12, 0, 10, 8454660, 8454661, 3, 7, 18);
            public int main(int n) {return ToTenths(Inches(At(Cuts,n,-1)));}
            """);
        var earlier = new GivePackage([plain], source, modules: [units, pages], entries: [Entry]);
        Check(earlier.Model.Version == "give.entries.v3" &&
            Hash(earlier.Model.Write()) == "4691be1c3b522c9e85c8faa524b8ce9972b9ffa45ec8cccc7924f0aabfb81465",
            "Earlier integer page image changed.");

        foreach (bool wrapped in new[] { false, true })
            await Replacements(wrapped, pages);
        Check(source.Model.Write().SequenceEqual(original), "Later edits changed the first snapshot.");
    }

    private static object ConvertLength(int inches, int scale)
    {
        if (inches < 0) return "Contract";
        long result = (long)inches * scale;
        return result > int.MaxValue ? "Overflow" : (int)result;
    }

    private async Task Replacements(bool wrapped, GiveModule pages)
    {
        string element = wrapped ? "Offcut" : "Inches";
        string suffix = wrapped ? ".length" : "";
        string Make(int value) => wrapped ? $"Offcut(Inches({value}))" : $"Inches({value})";
        string prefix = "namespace Stock; import Length; import Give.Collections;" + LocalPredicate +
            (wrapped ? "private record Offcut{Inches length;}" : "") +
            $"private const Page<{element}> Cuts=Page<{element}>(" + string.Join(",", Cuts.Select(Make)) + ");";
        string At(string pageName) => $"At({pageName},n,{Make(-1)}){suffix}";
        string old = At("Cuts"), next = At("edited");
        foreach (var (name, slot, value, result) in new[]
        {
            ("repair", 4, 12, $"ToTenths({next})"),
            ("replace", 4, 13, $"ToTenths({next})"),
            ("ignore", 10, 13, $"ToTenths({next})"),
            ("compare", 4, 12, $"{old}.amount - {next}.amount"),
            ("guard", 4, 12, $"if(n<0){{42}}else{{ToTenths({next})}}"),
            ("project", 4, 12, $"{old}.amount")
        })
        {
            string test = prefix + $"public int main(int n){{var edited=With(Cuts,{slot},{Make(value)});return {result};}}";
            var client = Caller(test);
            GivePackage? previous = null;
            foreach (var (unit, scale, validated) in new[]
            {
                (length, 254, false), (Rule("amount>=0 && amount!=13"), 254, true),
                (Rule("amount>=0 && amount!=13", 250), 250, true)
            })
            {
                var pkg = new GivePackage([client, page, unit], previous, entries: [Entry]);
                previous = pkg;
                var pin = Pin("Length", unit);
                var explicitCall = Caller(test.Replace("At(", $"At<{element}>(").Replace("With(", $"With<{element}>("));
                foreach (var text in new[] { client, explicitCall })
                {
                    var cold = new GivePackage([text], modules: [pin, pages], entries: [Entry]);
                    Check(pkg.Model.Write().SequenceEqual(cold.Model.Write()), "Stale or differently inferred " + name);
                }
                await Exercise($"{element}/{name}/{scale}", pkg.Model, Indices, n =>
                {
                    if (name == "guard" && n < 0) return 42;
                    int before = n is >= 0 and < 8 ? Cuts[n] : -1;
                    int after = n == slot && before >= 0 ? value : before;
                    if (validated && (after < 0 || after == 13)) return "Contract";
                    if (name == "project") return before;
                    if (name == "compare") return before - after;
                    return ConvertLength(after, scale);
                });
            }
        }
    }
}
