// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace SelfHosting.Binding;

internal static partial class BinderChecks
{
    const string ReportName = "Frontend.Binding.BindingReport";
    const string OffsetName = "Frontend.Binding.BindingOffset";

    static EntryPackage CheckedPackage(string label, IEnumerable<SourceText> sources, params string[] entries)
    {
        var package = new GivePackage([.. sources], entries: [.. entries]).Model;
        var reopened = EntryPackage.Read(package.Write());
        var plans = entries.Select(reopened.Analyze)
            .SelectMany(root => root.Dependencies.Append(root)).DistinctBy(p => p.Name).ToArray();
        int width = plans.SelectMany(p => p.Plan.Steps)
            .Where(s => s.Activity.Name == "BlockState").Max(s => s.Activity.Inputs.Length);
        Equal(true, plans.Length > 0, label + " reachable definitions");
        Equal(true, width > 0, label + " loop state");
        Console.WriteLine($"{label} | {plans.Length} reachable definitions, widest loop {width} fields");
        return reopened;
    }

    static EntryPackage ReportPackage()
    {
        var names = Binding.Append("Source").Append("BrowserBinding");
        var sources = Frontend.Take(4).Concat(names.Select(n => Folder + n + ".gv")).Select(Load);
        return CheckedPackage("Give binding report", sources, ReportName, OffsetName);
    }

    static EntryRunner PureRunner(EntryPackage package, string name) =>
        new(package.Link([name], [])[name], (_, _) => throw new InvalidOperationException("Unexpected host operation"));

    enum Coverage { Accepted, Refused, Unsupported }
    sealed record BrowserCase(string Name, string Body, string Code = "", bool Unsupported = false,
        bool RequireProgram = false, int[]? Arguments = null);
    sealed record BrowserSample(string Name, string Source, byte[] Report, int Offset,
        bool RequireProgram, int[] Arguments, int? Result);

    static readonly BrowserCase[] BrowserCases =
    [
        new("constant", "public int main(){return 42;}", RequireProgram: true),
        new("call", "int Inc(int n){return n+1;} public int main(int x){return Inc(x);}",
            RequireProgram: true, Arguments: [41]),
        new("branch", "public int main(int n){if(n<0){return -n;}return n;}",
            RequireProgram: true, Arguments: [-9]),
        new("record", "record Box{int value;} public int main(int x){return Box(x).value;}",
            RequireProgram: true, Arguments: [73]),
        new("loop", "public int main(int n){var s=0;for(var i=0;i<n;i++){s=s+i;}return s;}",
            RequireProgram: true, Arguments: [7]),
        new("inferred", "T Id<T>(T x){return x;} public int main(int x){return Id(x);}", RequireProgram: true, Arguments: [14]),
        new("pair", "record Pair<K,V>{K key; V value;} public int main(int n){return Pair<bool,int>(true,n).value;}",
            RequireProgram: true, Arguments: [11]),
        new("conflicting", "T Pick<T>(T x,T y){return x;} public int main(int n){return Pick(n,true);}", "GV2084"),
        new("explicit", "T Id<T>(T x){return x;} public int main(){return Id<int>(true);}", "MS5108"),
        new("optional", "public int main(int n){return Optional(n,7).value;}", RequireProgram: true, Arguments: [3]),
        new("ordinal", "record Key{int field; equality(field); ordinal(field);} public int main(int x){return (int)Key(x);}",
            Arguments: [4]),
        new("bad-key", "record Key{long k; equality(k); ordinal(k);} public int main(){return 1;}", "GV2132"),
        new("bad-match", "record Key{int k; equality(k);} public int main(){return if(Key(1)==1){1}else{0};}", "MS3058"),
        new("optional-absent", "public int main(int n){return Optional(n>0,1/n).hasValue;}",
            RequireProgram: true, Arguments: [0]),
        new("optional-default", "public int main(int n){return Optional(n>0,1/n).value;}",
            RequireProgram: true, Arguments: [0]),
        new("recover-guard", "public int main(int n){return Recover(Require(n>0,1/n),42);}",
            RequireProgram: true, Arguments: [0]),
        new("attempt-error", "public int main(int n){return Attempt(1/n).error;}",
            RequireProgram: true, Arguments: [0]),
        new("recover-record", "record Box{int x;} public int main(int n){return Recover(Box(1/n),Box(9)).x;}",
            RequireProgram: true, Arguments: [0]),
        new("char-order", "public int main(){return if('a'<'z'){1}else{0};}", RequireProgram: true),
        new("incompatible-guard", "public int main(){return Require('x',1);}", "MS5108"),
        new("incompatible-values", "public int main(int n){return Recover(n,true);}", "MS5108"),
        new("bad-cast", "public int main(){return (int)(char)55296;}", "GV2072"),
        new("unresolved", "// 🎸\r\npublic int main(int n){return Missing(n);}", "MS5106"),
        new("payload", "public int main(int x){return Optional(x,true).value;}", "MS5109"),
        new("handler", "public int main(){return Resolve(Optional(true,1),Yes,No);}", "GV2013"),
        new("duplicate", "public int main(){return 1;} public int main(){return 2;}", "GV4001"),
        new("malformed", "public int main(){return 4 + ;}", "MS2004"),
        new("contract", "public int main(int x) requires(x>0){return x;}", Arguments: [5]),
        new("postcondition", "public int main(int n) ensures(result==n){return n;}", Arguments: [7]),
        new("contract-scope", "public int main(int x) requires(result>0){return x;}", "MS5105"),
        new("else-if", "public int main(int n){if(n<0){return 1;}else if(n==0){return 0;}else{return 2;}}", RequireProgram: true, Arguments: [0]),
        new("fold", "public int main(int n){return Fold(n,0,Advance);} int Advance(int acc,int i){return acc+i;}",
            Unsupported: true)
    ];

    static IEnumerable<BrowserSample> CheckReports(EntryPackage package)
    {
        var report = PureRunner(package, ReportName);
        var offset = PureRunner(package, OffsetName);
        foreach (var test in BrowserCases)
        {
            string source = "namespace Sample; " + test.Body;
            var file = new SourceText(source, "Sample.gv");
            var reference = new GiveCompilation([SyntaxTree.ParseGiveText(file)], []);
            var inputs = ParseProject([file]);
            var analysis = binder.RunPrepared(inputs);
            CheckDiagnostics([file], reference, analysis, test.Code);
            Equal(test.Unsupported ? 1 : 0, analysis.UnsupportedBodies.Length, test.Name + " body coverage");
            var status = test.Unsupported ? Coverage.Unsupported :
                test.Code.Length > 0 ? Coverage.Refused : Coverage.Accepted;
            var site = status switch
            {
                Coverage.Refused => analysis.Diagnostics[0].Problem.Site,
                Coverage.Unsupported => inputs[0].Syntax.Declarations[analysis.UnsupportedBodies[0].Index].Name.Site,
                _ => new Site(0, 0)
            };
            var bytes = (byte[])report.Run([source]);
            Equal(true, bytes.SequenceEqual((byte[])report.RunChecked([source])), test.Name + " checked report");
            Equal(32 + test.Code.Length, bytes.Length, test.Name + " report size");
            Equal(true, bytes.AsSpan(0, 4).SequenceEqual(new byte[] { 0x47, 0x56, 1, (byte)status }), test.Name + " status");
            int[] fields = [site.Start, site.Width, analysis.Symbols.Length, analysis.Types.Length,
                analysis.Calls.Length, analysis.UnsupportedBodies.Length, analysis.Diagnostics.Length];
            for (int i = 0; i < fields.Length; i++)
                Equal(fields[i], BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4 + 4 * i)), test.Name + " field " + i);
            Equal(test.Code, Encoding.ASCII.GetString(bytes.AsSpan(32)), test.Name + " code");
            int expected = status == Coverage.Accepted ? -1 : site.Start;
            Equal(expected, (int)offset.Run([source]), test.Name + " offset");
            Equal(expected, (int)offset.RunChecked([source]), test.Name + " checked offset");
            int[] args = test.Arguments ?? [];
            int? result = null;
            if (status == Coverage.Accepted)
            {
                var program = new GivePackage([file], entries: ["Sample.main"]).Model;
                result = (int)PureRunner(program, "Sample.main").RunChecked([.. args.Cast<object>()]);
            }
            yield return new BrowserSample(test.Name, source, bytes, expected, test.RequireProgram, args, result);
        }
    }

    static void ReportControls()
    {
        var samples = CheckReports(ReportPackage()).ToArray();
        Equal(BrowserCases.Length, samples.Length, "browser reports");
        Console.WriteLine($"PASS binding report | {samples.Length} typed, prepared and checked snapshots");
    }

#if BROWSER_TARGET
    static int BrowserImages(string frontend, string output)
    {
        var binding = ReportPackage();
        var samples = CheckReports(binding).ToArray();
        var sources = Frontend.Take(5).Concat(new[] { "Digit", "Wasm", "Compiler", "Browser" }
            .Select(name => Path.Combine(frontend, name + ".gv"))).Select(Load);
        var compiler = CheckedPackage("Give browser emitter", sources, "Browser.main", "Playground.ErrorOffset");
        byte[] stage = Monad.Library.BrowserWasm.EmitStandalone(binding, ReportName, OffsetName);
        byte[] emitter = Monad.Library.BrowserWasm.EmitStandalone(compiler, "Browser.main", "Playground.ErrorOffset");
        Directory.CreateDirectory(output);
        void Save(string name, byte[] bytes)
        {
            using var stream = new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write);
            stream.Write(bytes);
        }
        Save("binding.wasm", stage);
        Save("compiler.wasm", emitter);
        Save("inputs.json", JsonSerializer.SerializeToUtf8Bytes(samples));
        Console.WriteLine($"Import-free images | binding {stage.Length} bytes, compiler {emitter.Length} bytes");
        return 0;
    }
#endif
}
