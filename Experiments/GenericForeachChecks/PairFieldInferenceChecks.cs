// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PairFieldInferenceChecks
{
    public static void Run()
    {
        var source = new SourceText("""
            namespace Pairs;
            public record Envelope<Key,Value>{
                Value right; private Key hidden; Key left;
                Value[] values; Key[] keys; int number; int[] indices;
            }
            public Envelope<A,B> Wrap<A,B>(A a,B b){
                return Envelope<A,B>(b,a,a,Append(B[](),b),Append(A[](),a),3,Append(int[](),4));
            }
            public A ReadHidden<A,B>(Envelope<A,B> d){return d.hidden;}
            public B Choose<A,B>(A a,B b){return b;}
            public B Pick<A,B>(A[] a,B[] b){return b[0];}
            """, "Pairs.gv");
        int checks = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new Exception(reason);
            checks++;
        }
        static GiveModule Pin(SourceText file)
        {
            var wire = GiveModule.Create("Pairs", [file]).Write();
            return GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        }
        static SourceText Client(string body) => new("namespace Client;import Pairs;" +
            "public int main(int n){var d=Wrap<text,int>(\"a\",n);" + body + "}", "Client.gv");
        static TextSpan At(SourceText file, string name) =>
            new(file.Text.IndexOf(name + "(", StringComparison.Ordinal), name.Length);
        void Retained(GivePackage package, int expected)
        {
            var entry = package.Model.Link(["Client.main"], [])["Client.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected provider."));
            Check(runner.Run([7]).Equals(expected) && runner.RunChecked([7]).Equals(expected), "Wrong retained value.");
        }
        string Scalar(GiveBinding binding, int expected)
        {
            var analysis = binding.Plan();
            var plan = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            Check(ScalarRunner.Run(plan, 7).Equals(expected) && ScalarRunner.RunChecked(plan, 7).Equals(expected),
                "Wrong scalar value.");
            return plan.Write();
        }
        var module = Pin(source);
        void Compare(string call, string types, int expected)
        {
            var file = Client("return " + call + ";");
            int open = call.IndexOf('(');
            var annotated = Client("return " + call.Insert(open, "<" + types + ">") + ";");
            var span = At(file, call[..open]);
            var package = new GivePackage([file], modules: [module]);
            var direct = new GivePackage([source, file]);
            var original = new GivePackage([annotated], modules: [module]);
            var image = original.Model.Write();
            Check(image.SequenceEqual(package.Model.Write()) && image.SequenceEqual(direct.Model.Write()), call);
            Retained(package, expected);
            var tree = package.SourceTree(file.Path)!;
            var binding = module.Link(tree);
            Check(Scalar(binding, expected) == Scalar(module.Link(original.SourceTree(file.Path)!), expected), call);
            Check(tree.ToFullString() == file.Text && binding.InferredArguments.GetValueOrDefault(span) == types &&
                package.InferredArgumentAt(file.Path, span) == types && direct.InferredArgumentAt(file.Path, span) == types &&
                package.InferredArgumentAt(file.Path, new(span.Start, span.Length + 1)) == null,
                "Wrong inference range or type for " + call);
        }
        Compare("Choose(d.left,d.right)", "text,int", 7);
        Compare("Choose(ReadHidden<text,int>(d),d.right)", "text,int", 7);
        Compare("Choose(d.keys[0],d.number)", "text,int", 3);
        Compare("Pick(d.keys,d.values)", "text,int", 7);
        Compare("Pick(d.keys,d.indices)", "text,int", 4);
        Compare("Choose(d.left,Wrap<text,int>(\"b\",3).right)", "text,int", 3);

        void Reject(SourceText file, GiveModule pin, string code, GivePackage? previous = null)
        {
            try { _ = new GivePackage([file], previous, modules: [pin]); }
            catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
            {
                var binding = pin.Link(SyntaxTree.ParseGiveText(file));
                Check(binding.Diagnostics.Any(d => d.Code == code) && binding.InferredArguments.IsEmpty,
                    "Invalid field supplied inference evidence.");
                return;
            }
            throw new Exception("Accepted an invalid field use.");
        }
        Reject(Client("return Choose(d.hidden,d.right);"), module, "GV2090");
        Reject(Client("return Choose<text,int>(d.hidden,d.right);"), module, "GV2090");
        Reject(Client("return Choose(d.unknown,d.right);"), module, "MS5100");

        // Change only the library. Caller text and invocation offsets stay fixed.
        var use = Client("var x=Choose(d.left,d.right);return n;");
        var before = new GivePackage([use], modules: [module]);
        var swapped = Pin(new(source.Text.Replace("Value right; private Key hidden; Key left;",
            "Key right; private Key hidden; Value left;", StringComparison.Ordinal)
            .Replace("(b,a,a,Append", "(a,a,b,Append", StringComparison.Ordinal), source.Path));
        var after = new GivePackage([use], before, modules: [swapped]);
        var location = At(use, "Choose");
        Check(before.InferredArgumentAt(use.Path, location) == "text,int" &&
            after.InferredArgumentAt(use.Path, location) == "int,text", "Stale field declaration.");
        Check(after.Model.Write().SequenceEqual(new GivePackage([use], modules: [swapped]).Model.Write()), "Stale plan.");
        var sealedLeft = Pin(new(source.Text.Replace(" Key left;", " private Key left;", StringComparison.Ordinal), source.Path));
        Reject(use, sealedLeft, "GV2090", before);

        // A second record has the same field spellings in the opposite roles.
        var other = new SourceText("namespace Other;public record Mirror<X,Y>{Y left;X right;}" +
            "public Mirror<X,Y> Flip<X,Y>(X x,Y y){return Mirror<X,Y>(y,x);}", "Other.gv");
        var mix = new SourceText("namespace Client;import Pairs;import Other;public int main(int n){" +
            "var a=Wrap<text,int>(\"a\",0);var b=Flip<text,int>(\"b\",n);return Choose(a.left,b.left);}", "Mix.gv");
        var mixed = new GivePackage([mix, other], modules: [module]);
        Check(mixed.InferredArgumentAt(mix.Path, At(mix, "Choose")) == "text,int", "Field owners conflated.");
        Retained(mixed, 7);
        var mirror = GiveModule.Create("Other", [other]);
        Scalar(GiveModule.Link(mixed.SourceTree(mix.Path)!, [mirror, module]), 7);
        var duplicate = new SourceText("namespace Clash;public record Envelope<X,Y>{Y left;X right;}", "Clash.gv");
        var ambiguous = new SourceText(mix.Text.Replace("import Other;", "import Other;import Clash;",
            StringComparison.Ordinal), mix.Path);
        try
        {
            _ = new GivePackage([ambiguous, other, duplicate], mixed, modules: [module]);
            throw new Exception("Ambiguous product declaration accepted.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("GV2086", StringComparison.Ordinal)) { checks++; }

        // Client-owned labels collide with the product's formal names. The
        // projected argument keeps the client's nominal identity in both slots.
        var nominal = new SourceText("namespace Client;import Pairs;private record Key{int x;}" +
            "private record Value{int y;}public int main(int n){var d=Wrap<Key,Value>(Key(1),Value(n));" +
            "var v=Choose(d.left,d.right);return v.y;}", "Client.gv");
        var owned = new GivePackage([nominal], modules: [module]);
        Check(owned.InferredArgumentAt(nominal.Path, At(nominal, "Choose")) == "Key,Value",
            "Record parameter captured a local type.");
        Retained(owned, 7);
        Scalar(module.Link(owned.SourceTree(nominal.Path)!), 7);
        Console.WriteLine($"Pair field inference passed {checks} checks.");
    }
}
