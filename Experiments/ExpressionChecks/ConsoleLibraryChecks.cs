// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Binding is deliberately separate from a Console session. Every rejection
// here must happen before a caller can open input or output streams.
internal static class ConsoleLibraryChecks
{
    private const string Steps = "namespace Steps; private int Hidden(int n){return n+1;} public int Twice(int n){return Hidden(n)+n;}";
    private const string Caller = "namespace Show;import Give.Console;import Steps;public int main(int n){Console.WriteLine(FormatInt(Twice(n)));return 0;}";
    private static SourceText S(string code, string path) => new(code, path);
    private static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void Check(bool yes, string what)
    {
        if (!yes) throw new Exception("Console library: " + what);
    }
    private static void Reject(Action action, string what)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Console library accepted " + what);
    }
    private static GiveModule Seal(string name, string code)
    {
        byte[] bytes = GiveModule.Create(name, [S(code, name + ".gv")]).Write();
        return GiveModule.Read(bytes, Pin(bytes));
    }
    private static byte[] Bound(string caller, params SourceText[] libs) =>
        GivePackage.BindConsole(S(caller, "Show.gv"), [.. libs]).Model.Write();
    private static byte[] Bound(string caller, params GiveModule[] pins) =>
        GivePackage.BindConsole(S(caller, "Show.gv"), modules: [.. pins]).Model.Write();

    public static void Run()
    {
        var steps = S(Steps, "Steps.gv");
        var pin = Seal("Steps", Steps);
        byte[] inline = Bound(Caller, steps), sealedPlan = Bound(Caller, pin);
        Check(inline.SequenceEqual(sealedPlan), "source/pin plan bytes");
        Check(sealedPlan.SequenceEqual(EntryPackage.Read(sealedPlan).Write()), "plan round trip");
        Check(!ConsoleHost.Link(EntryPackage.Read(sealedPlan)).ReadsInput, "binding requested input");
        Check(Bound(Caller.Replace("Twice(n)", "Twice(n)+1"), steps)
            .SequenceEqual(Bound(Caller.Replace("Twice(n)", "Twice(n)+1"), pin)), "edited caller parity");
        Check(!Bound(Caller, S(Steps.Replace("n+1", "n+2"), "Steps.gv"))
            .SequenceEqual(sealedPlan), "private helper edit retained old plan");
        Reject(() => Bound(Caller, Array.Empty<SourceText>()), "missing library");
        Reject(() => Bound(Caller.Replace("Twice(n)", "Hidden(n)"), pin), "private helper exposed");
        Reject(() => Bound(Caller.Replace("Twice(n)", "Hidden(n)"), steps), "private helper exposed from source");

        var baseCode = "namespace Base;public int Inc(int n){return n+1;}";
        var dependentCode = "namespace Steps;import Base;private int Hidden(int n){return Inc(n);}" +
            "public int Twice(int n){return Hidden(n)+n;}";
        var basis = Seal("Base", baseCode);
        byte[] depBytes = GiveModule.CreateWithImports("Steps", [S(dependentCode, "Steps.gv")],
            [basis], new()).Write();
        var dependent = GiveModule.ReadMany([(depBytes, Pin(depBytes)), (basis.Write(), Pin(basis.Write()))], new())[0];
        byte[] sourceDep = Bound(Caller, S(baseCode, "Base.gv"), S(dependentCode, "Steps.gv"));
        Check(sourceDep.SequenceEqual(Bound(Caller, dependent, basis)), "closed dependency parity");
        Reject(() => Bound(Caller, dependent), "missing dependent pin");
        Reject(() => Bound(Caller, dependent, Seal("Base", baseCode.Replace("n+1", "n+2"))),
            "stale dependency pin");

        // A read hook declaration is not a Console grant, even in a dormant
        // helper and even when the client only calls a pure export.
        var readCode = "namespace Steps; read int Fetch(int n);" + Steps.Replace("namespace Steps;", "") +
            " private int Dormant(int n){return Fetch(n);}";
        Reject(() => Bound(Caller, S(readCode, "Steps.gv")), "dormant read source");
        var readPin = Seal("Steps", readCode);
        Reject(() => Bound(Caller, readPin), "dormant read pin");
        var orderedCode = "namespace Steps; ordered audit int Save(int n);" + Steps.Replace("namespace Steps;", "");
        Reject(() => Bound(Caller, S(orderedCode, "Steps.gv")), "dormant ordered source");
        Reject(() => Seal("Steps", orderedCode), "ordered module publication");

        string digest = Pin(pin.Write());
        string wrongDigest = (digest[0] == 'a' ? "b" : "a") + digest[1..];
        Reject(() => GiveModule.Read(pin.Write(), wrongDigest),
            "counterfeit module digest");
        Reject(() => Bound(Caller, S("namespace Give.Console;public int Fake(int n){return n;}", "Fake.gv"), steps),
            "counterfeit Console namespace");
        Reject(() => Bound(Caller, S("namespace Other;import Give.Console;public int Fake(int n){return n;}", "Other.gv"), steps),
            "library imports Console authority");
        Reject(() => Bound("namespace Show;import Steps;public int main(int n){return Twice(n);}", steps),
            "non-Console caller");
        Reject(() => ConsoleHost.Link(EntryPackage.Read(Bound(
            "namespace Show;import Give.Console;import Steps;public text main(){return \"x\";}", steps))),
            "invalid Console entry");
        Reject(() => Bound(Caller, S("namespace Steps;public int Twice(int n){return n;} namespace Steps;", "Malformed.gv")),
            "malformed sibling");
        Console.WriteLine("PASS Console library source/pin, dependency, visibility and effect refusals");
    }
}
