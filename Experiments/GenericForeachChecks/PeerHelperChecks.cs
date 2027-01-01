// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PeerHelperChecks
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }
        void Reject(Action attempt, string label, string? code = null)
        {
            try { attempt(); }
            catch (InvalidDataException e) when (code == null || e.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Unexpected acceptance: " + label);
        }
        static SourceText File(string name, string body) => new("namespace Kit;" + body, name + ".gv");
        static SourceText Client(string call) => new(
            "namespace App;import Kit;public int main(int n){return " + call + ";}", "App.gv");
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static string Schema(byte[] bytes)
        {
            using var doc = JsonDocument.Parse(bytes);
            return doc.RootElement.GetProperty("schema").GetString()!;
        }
        static byte[] Retag(byte[] source, string schema) => Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(source).Replace(Schema(source), schema, StringComparison.Ordinal));

        var client = Client("Evaluate(n)");
        var tree = SyntaxTree.ParseGiveText(client);
        void Scalar(GiveBinding binding, int expected)
        {
            var analysis = binding.Plan();
            var model = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(model.Write()));
            Check(ScalarRunner.RunChecked(plan, 7).Equals(expected) &&
                ScalarRunner.Run(plan, 7).Equals(expected), "Wrong scalar result.");
        }
        void Retained(GivePackage package, int expected)
        {
            var model = EntryPackage.Read(package.Model.Write());
            var entry = new EntryRunner(model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception("Host call."));
            Check(entry.RunChecked([7]).Equals(expected) && entry.Run([7]).Equals(expected), "Wrong retained result.");
        }
        static IEnumerable<(string Path, TextSpan Span, string Name)> Definitions(GivePackage package, SourceText file) =>
            package.VisibleFrom(file.Path).Select(p =>
            {
                var name = p.Declaration switch
                {
                    FunctionSyntax f => f.Name,
                    TypeDeclarationSyntax t => t.Name,
                    _ => throw new Exception("Unexpected declaration.")
                };
                return (p.Source.Path, name.Span, name.Text);
            }).OrderBy(d => d.Path, StringComparer.Ordinal).ThenBy(d => d.Span.Start);

        static string[] Visible(GivePackage package, SourceText file) => [.. Definitions(package, file).Select(d => d.Name)];

        // Check original coordinates and syntax as well as the executable
        // model. A stale angle grammar may outlive an unused specialization.
        GivePackage Compare(ImmutableArray<SourceText> files, int expected, GivePackage? previous = null,
            ImmutableArray<GiveModule> pins = default)
        {
            var cold = new GivePackage(files, modules: pins);
            var warm = new GivePackage([.. files.Reverse()], previous ?? cold, modules: pins);
            Check(cold.Model.Write().SequenceEqual(warm.Model.Write()), "Stale package or source order dependence.");
            foreach (var file in files)
            {
                var current = warm.SourceTree(file.Path)!;
                Check(current.Diagnostics.IsEmpty && current.ToFullString() == file.Text, "Changed source: " + file.Path);
                Check(Definitions(cold, file).SequenceEqual(Definitions(warm, file)), "Stale lookup: " + file.Path);
            }
            Retained(cold, expected);
            Retained(warm, expected);
            return warm;
        }
        GivePackage Example(SourceText helpers, SourceText caller, string name, int expected, SourceText? library = null)
        {
            var source = Compare(library == null ? [helpers, caller, client] : [helpers, caller, client, library], expected);
            Check(Visible(source, client) is ["Evaluate"], "Private helper escaped its namespace.");
            var origin = Definitions(source, caller).Single(d => d.Name == name);
            Check(origin.Path == helpers.Path && helpers.Text.Substring(origin.Span.Start, origin.Span.Length) == name,
                "Wrong definition file or span.");
            var call = source.SourceTree(caller.Path)!.Root.DescendantNodes().OfType<InvocationSyntax>()
                .First(i => i.Name.Text == name);
            Check(call.TypeArgument != null && caller.Text.Substring(call.Name.Span.Start, call.Name.Span.Length) == name,
                "Lost explicit call syntax or location.");
            var basis = library == null ? null : GiveModule.Create("Data", [library]);
            byte[] Pack(SourceText a, SourceText b) => (basis == null ? GiveModule.Create("Kit", [a, b]) :
                GiveModule.CreateWithImports("Kit", [a, b], [basis], new())).Write();
            var image = Pack(helpers, caller);
            Check(Pack(caller, helpers).SequenceEqual(image), "Pack order changed pin.");
            Check(Schema(image) == (basis == null ? "give.module.v27" : "give.module.v28"), "Missing peer schema.");
            ImmutableArray<GiveModule> Open(byte[] bytes)
            {
                if (basis == null) return [GiveModule.Read(bytes, Pin(bytes))];
                var dep = basis.Write();
                return GiveModule.ReadMany([(bytes, Pin(bytes)), (dep, Pin(dep))], new());
            }
            var pins = Open(image);
            Check(pins[0].Write().SequenceEqual(image), "Pinned module replay.");
            Reject(() => Open(Retag(image, basis == null ? "give.module.v25" : "give.module.v26")), "wrong schema", "GV2125");
            Scalar(GiveModule.Link(tree, [.. pins.Reverse()]), expected);
            Scalar(pins[0].LinkWithImports(tree, [.. pins.Skip(1)], new()), expected);
            var pinned = Compare([client], expected, pins: pins);
            Check(Visible(pinned, client) is ["Evaluate"], "Pinned private helper escaped.");
            if (basis != null)
            {
                var consumer = Compare([helpers, caller, client], expected, pins: [basis]);
                Check(Visible(consumer, caller).Contains(name), "Imported product hid peer signature.");
                Reject(() => GiveModule.Read(image, Pin(image)), "unclosed peer import");
            }
            return source;
        }

        var id = File("Id", "private T Id<T>(T x){return x;}");
        var use = File("Use", "public int Evaluate(int n){return Id<int>(n);}");
        var initial = Example(id, use, "Id", 7);

        // The file dependencies form a cycle. The function calls stay acyclic.
        var chain = File("Chain", "private U Forward<U>(U x){return End<U>(x);}");
        var end = File("End", "private V End<V>(V y){return y;}public int Evaluate(int n){return Forward<int>(n+1);}");
        Example(chain, end, "Forward", 8);
        const string copyBody = "private T[] Copy<T>(T[] xs){T[] dst=T[]();foreach(T x in xs){dst=Append(dst,x);}return dst;}";
        const string arrayBody = "public int Evaluate(int n){return Copy<int>(Append(int[](),n+2))[0];}";
        var copy = File("Copy", copyBody);
        var arrayUse = File("ArrayUse", arrayBody);
        Example(copy, arrayUse, "Copy", 9);

        var data = new SourceText("namespace Data;public record Series<E>{E[] values;}", "Data.gv");
        var last = File("Last", "import Data;private T Last<T>(Series<T> xs,T seed){var r=seed;foreach(T x in xs.values){r=x;}return r;}");
        var seriesUse = File("SeriesUse", "public int Evaluate(int n){return Last<int>(Series<int>(Append(int[](),n+3)),0);}");
        Example(last, seriesUse, "Last", 10, data);

        // Body changes preserve the header set, while renaming/removing
        // the only definition must revoke a previously parsed call.
        var pick = File("Pick", "private T Pick<T>(T a,T b){return a;}");
        var swap = File("Pick", "/* moved */ private T Pick<T>(T a,T b){return b;}");
        var pickUse = File("Use", "public int Evaluate(int n){return Pick<int>(n,n+4);}");
        var first = Compare([pick, pickUse, client], 7, initial);
        var second = Compare([swap, pickUse, client], 11, first);
        Compare([pick, pickUse, client], 7, second);
        var before = GiveModule.Create("Kit", [pick, pickUse]);
        var after = GiveModule.Create("Kit", [pickUse, swap]);
        var pinned = Compare([client], 7, pins: [before]);
        var changed = Compare([client], 11, pinned, [after]);
        Compare([client], 7, changed, [before]);
        Scalar(after.Link(pinned.SourceTree(client.Path)!), 11);
        Scalar(before.Link(pinned.SourceTree(client.Path)!), 7);
        Retained(first, 7);
        void InvalidEdit(ImmutableArray<SourceText> files)
        {
            string Failure(GivePackage? prior)
            {
                try { _ = new GivePackage(files, prior); }
                catch (InvalidDataException e) { return e.Message; }
                throw new Exception("Stale peer grammar.");
            }
            Check(Failure(initial) == Failure(null), "Warm and cold errors disagree.");
        }
        InvalidEdit([use, client]);
        InvalidEdit([File("Id", "private T Echo<T>(T x){return x;}"), use, client]);
        InvalidEdit([File("Id", "private int Id(int x){return x;}"), use, client]);
        InvalidEdit([File("Id", "private T Id<T>(T x,T y){return x;}"), use, client]);
        InvalidEdit([File("Id", "private record Box<E>{E value;}private Box<T> Id<T>(T x){return Box<T>(x);}"), use, client]);
        Retained(initial, 7);

        // A foreign file cannot call a private peer, even with a pinned
        // module. A same-spelled local must not capture the internal call.
        var foreign = Client("Id<int>(n)");
        var kit = GiveModule.Create("Kit", [use, id]);
        Reject(() => new GivePackage([id, use, foreign], initial), "foreign source");
        Reject(() => new GivePackage([foreign], modules: [kit]), "foreign pin");
        try
        {
            Check(!kit.Link(SyntaxTree.ParseGiveText(foreign)).Diagnostics.IsEmpty, "Private helper linked across namespaces.");
        }
        catch (InvalidDataException) { checks++; }
        var shadow = new SourceText("namespace App;import Kit;private int Id(int x){return x+1;}" +
            "public int main(int n){return Id(Evaluate(n));}", "App.gv");
        Scalar(kit.Link(SyntaxTree.ParseGiveText(shadow)), 8);
        Compare([shadow], 8, pins: [kit]);
        Reject(() => new GivePackage(GiveTextMode.LegacyExpansion, [id, use, client]), "old source mode", "GV2125");
        Reject(() => kit.Link(tree, GiveTextMode.LegacyExpansion), "old link mode", "GV2125");

        // Keep an older module byte-for-byte when only an ordinary
        // function crosses files. This digest is from the pre-peer compiler.
        var later = File("Local", "private int Later(int x){return x;}");
        var own = File("Id", "private T Id<T>(T x){return x;}public int Evaluate(int n){return Id<int>(Later(n));}");
        var old = GiveModule.Create("Kit", [own, later]).Write();
        Check(Pin(old) == "513ffe88acbde725e8d8d56222cea35c81efea3e8e155b6045797f61f325ecb7", "Changed v11 pin.");
        Scalar(GiveModule.Read(old, Pin(old)).Link(tree), 7);
        var ownArray = File("Copy", copyBody + arrayBody);
        var oldArray = GiveModule.Create("Kit", [ownArray, later]).Write();
        Check(Pin(oldArray) == "4737bbbcc953bc7ce9830bdb7b0245e2722688008f7b9997142ced68c21f65c3", "Changed v23 pin.");
        Scalar(GiveModule.Read(oldArray, Pin(oldArray)).Link(tree), 9);
        var forged = Retag(old, "give.module.v27");
        Reject(() => GiveModule.Read(forged, Pin(forged)), "false peer marker", "GV2125");

        // Keep the private product in its own file, even with inferred calls.
        const string products = "private record Box<E>{E value;}" +
            "private Box<T> Make<T>(T n){return Box<T>(n);}private T Unbox<T>(Box<T> b){return b.value;}";
        var boxed = File("Box", products);
        var inside = File("Box", products + "private T Reveal<T>(T x){return Unbox<T>(Make<T>(x));}");
        var outside = File("Use", "public int Evaluate(int n){return Reveal<int>(n);}");
        var opaque = Compare([inside, outside, client], 7);
        Check(Visible(opaque, outside) is ["Reveal"], "Private intermediate escaped.");
        var pair = File("Use", "public int Evaluate(int n){return Unbox<int>(Make<int>(n));}");
        var local = File("Box", products + "public int Evaluate(int n){return Unbox<int>(Make<int>(Later(n)));}");
        var safe = Compare([local, later, client], 7);
        Check(Visible(safe, later) is ["Evaluate"], "Peer can see a private layout or signature.");
        Reject(() => new GivePackage([boxed, pair, client], safe), "inferred signature", "GV2084");
        Reject(() => GiveModule.Create("Kit", [pair, boxed]), "packed signature", "GV2084");
        var constructed = File("Use", "public int Evaluate(int n){var b=Box<int>(n);return b.value;}");
        Reject(() => new GivePackage([boxed, constructed, client]), "private constructor");
        var dormant = File("Use", "private U Leak<U>(U n){return Unbox<U>(Make<U>(n));}public int Evaluate(int n){return n;}");
        Reject(() => new GivePackage([dormant, boxed, client]), "unused product", "GV2084");
        var back = File("End", "private V End<V>(V y){return Forward<V>(y);}public int Evaluate(int n){return n;}");
        Reject(() => new GivePackage([chain, back, client]), "unused cross-file recursion");

        Console.WriteLine($"PASS {checks} peer helpers");
    }
}
