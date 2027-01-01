// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;

// The build recorder runs during binding. It must never execute main or grant
// access to a host simply because a caller imports a library.
internal static class ImportedBuildChecks
{
    private const string Helper = "namespace Helpers;private int Inner(int n){return n*n;} public int Square(int n){return Inner(n);}";
    private const string Caller = "namespace App;import Helpers;private const int Baseline=Square(5);public int main(int n){return Baseline+Square(n);}";
    private static SourceText S(string source, string path) => new(source, path);
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("Imported build trace: " + reason);
    }
    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Imported build trace accepted " + reason);
    }
    private static GiveModule Pin(SourceText source)
    {
        byte[] bytes = GiveModule.Create("Helpers", [source]).Write();
        return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }
    private static void Site(GiveLinkedBuild trace, GiveBuildObservation observation,
        int document, string token)
    {
        Check(observation.Site is { } site && site.Document == document,
            "wrong document for " + observation.Event.Operation);
        var span = observation.Site!.Value.Span;
        Check(trace.Sources[document].Text.Substring(span.Start, span.Length) == token,
            "wrong token for " + observation.Event.Operation);
        var (line, column) = trace.Sources[document].GetLinePosition(span.Start);
        Check(observation.Event.Line == line + 1 && observation.Event.Column == column + 1,
            "wrong line/column for " + observation.Event.Operation);
    }
    private static void Equal(GiveLinkedBuild a, GiveLinkedBuild b, string reason)
    {
        Check(a.Events.SequenceEqual(b.Events) && a.Truncated == b.Truncated &&
            a.Diagnostic == b.Diagnostic && a.DiagnosticSite == b.DiagnosticSite &&
            a.Sources.Select(s => s.Text).SequenceEqual(b.Sources.Select(s => s.Text)), reason);
    }

    public static void Run()
    {
        var library = S(Helper, "Helpers.gv");
        var pin = Pin(library);
        var caller = S(Caller, "App.gv");
        var source = GivePackage.TraceBuild(caller, library);
        var sealedTrace = GivePackage.TraceBuild(caller, pin);
        Equal(source, sealedTrace, "source/pin success");
        Check(source.Success && !source.Truncated && source.DiagnosticSite == null &&
            !source.Events.Any(e => e.Event.Function == "main"), "normal build verdict or main execution");
        Site(source, source.Events.Single(e => e.Event.Operation == "Mul"), 1, "n*n");
        Site(source, source.Events.Single(e => e.Event.Operation == "call.Helpers.Inner"), 1, "Inner(n)");
        Site(source, source.Events.Single(e => e.Event.Operation == "call.Helpers.Square"), 0, "Square(5)");
        Check(source.Events.All(e => e.InitializerSite is { Document: 0 }), "initializer ownership");
        Check(source.Events.Last().Event.Operation == "Freeze" &&
            source.Events.Last().Event.Value == "25", "frozen value");
        for (int limit = 1; limit <= source.Events.Length + 1; ++limit)
        {
            var a = GivePackage.TraceBuild(caller, library, limit);
            var b = GivePackage.TraceBuild(caller, pin, limit);
            Equal(a, b, "source/pin cutoff");
            Check(a.Events.SequenceEqual(source.Events.Take(limit)) &&
                a.Truncated == (limit < source.Events.Length) && a.Success,
                "cutoff changed successful build");
        }

        var overflow = S(Caller.Replace("Square(5)", "Square(50000)"), "App.gv");
        var failed = GivePackage.TraceBuild(overflow, library);
        Equal(failed, GivePackage.TraceBuild(overflow, pin), "source/pin fault");
        Check(!failed.Success && !failed.Truncated && failed.Diagnostic?.Code == "GV2015" &&
            failed.DiagnosticSite is { Document: 0 } site &&
            overflow.Text.Substring(site.Span.Start, site.Span.Length) == "Square(50000)",
            "fault propagation location");
        var fault = failed.Events.Single(e => e.Event.Operation == "Mul");
        Site(failed, fault, 1, "n*n");
        Check(fault.Event.Phase == "fault" && fault.Event.Value == "Overflow" &&
            failed.Events.All(e => e.Event.Operation != "Freeze"), "fault event or frozen failed value");
        foreach (int limit in new[] { 1, failed.Events.Length - 1, failed.Events.Length, failed.Events.Length + 1 })
        {
            var trace = GivePackage.TraceBuild(overflow, library, limit);
            Check(trace.Events.SequenceEqual(failed.Events.Take(limit)) &&
                trace.Truncated == (limit < failed.Events.Length) &&
                trace.Diagnostic == failed.Diagnostic && trace.DiagnosticSite == failed.DiagnosticSite,
                "cutoff changed failed build or diagnostic");
        }
        var noEntry = S("namespace App;import Helpers;private const int Baseline=Square(50000);", "App.gv");
        Check(GivePackage.TraceBuild(noEntry, library).Diagnostic?.Code == "GV2015", "failed build without main");
        var skipped = S(Caller.Replace("Square(5)",
            "if(false){Square(50000)}else{Square(5)}"), "App.gv");
        var lazy = GivePackage.TraceBuild(skipped, library);
        Equal(lazy, GivePackage.TraceBuild(skipped, pin), "source/pin skipped arm");
        Check(lazy.Success && lazy.Events.Any(e => e.Event.Operation == "Mul") &&
            lazy.Events.All(e => e.Event.Value != "50000" && e.Event.Value != "Overflow" &&
                !(e.Site is { Document: 0 } p && skipped.Text.Substring(p.Span.Start, p.Span.Length) == "Square(50000)")),
            "unused failing branch evaluated");
        var console = S(Caller.Replace("import Helpers;", "import Give.Console;import Helpers;")
            .Replace("return Baseline+Square(n);", "Console.WriteLine(FormatInt(Baseline+Square(n)));return 0;"), "Console.gv");
        var consoleTrace = GivePackage.TraceBuild(console, library);
        Equal(consoleTrace, GivePackage.TraceBuild(console, pin), "Console source/pin trace");
        Check(consoleTrace.Success && !consoleTrace.Truncated &&
            !consoleTrace.Events.Any(e => e.Event.Function == "main"), "Console build ran main");

        // The same UTF-16 offset can denote a caller call and a different
        // library operation. File identity must accompany every site.
        var simple = S("namespace Helpers;public int Square(int n){return n*n;}", "Helpers.gv");
        var overlap = S("namespace App;import Helpers;  const int Baseline=Square(5);public int main(int n){return Baseline+Square(n);}", "App.gv");
        var collision = GivePackage.TraceBuild(overlap, simple);
        var multiply = collision.Events.Single(e => e.Event.Operation == "Mul");
        var call = collision.Events.Single(e => e.Event.Operation == "call.Helpers.Square");
        Site(collision, multiply, 1, "n*n");
        Site(collision, call, 0, "Square(5)");
        Check(multiply.Site!.Value.Span.Start == call.Site!.Value.Span.Start &&
            multiply.Site.Value.Document != call.Site.Value.Document, "colliding offsets merged");

        var old = DataCompiler.TraceBuild(SyntaxTree.ParseGiveText(S(
            "int Square(int n){return n*n;} const int Baseline=Square(5);int main(){return Baseline;}",
            "Local.gv")));
        Check(old.Success && old.Events.Any(e => e.Operation == "Mul"), "standalone trace changed");
        var readHelper = S(
            "namespace Helpers;read int Fetch(int n);public int Square(int n){return Fetch(n);}", "Helpers.gv");
        Reject(() => GivePackage.TraceBuild(caller, readHelper), "host read helper");
        Reject(() => GivePackage.TraceBuild(caller, Pin(readHelper)), "pinned host read helper");
        byte[] bytes = pin.Write();
        Reject(() => GiveModule.Read(bytes, new string('0', 64)), "wrong pin digest");
        var budget = new GiveBuildBudget { Constants = new(Slots: 0) };
        var limited = GivePackage.TraceBuild(caller, library, budget: budget);
        Check(limited.Diagnostic?.Code == "GV2080", "budget verdict");
        Check(GivePackage.TraceBuild(caller, library, 1, budget).Diagnostic == limited.Diagnostic,
            "recording limit altered budget verdict");
        Console.WriteLine("PASS imported build trace sites, laziness, cutoffs, faults and pin parity");
    }
}
