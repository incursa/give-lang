// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TemplateDiagnosticChecks
{
    private static void Reject(ImmutableArray<SourceText> files, ImmutableArray<GiveModule> pins,
        SourceText owner, string token, string code = "GV2085")
    {
        try { _ = new GivePackage(files, modules: pins, entries: ["App.main"]); }
        catch (InvalidDataException e) when (e.InnerException is GiveSourceError error)
        {
            int start = owner.Text.IndexOf(token, StringComparison.Ordinal);
            if (start >= 0 && error.Issue.Code == code && error.File.Path == owner.Path &&
                error.File.Text == owner.Text && error.Issue.Span == new TextSpan(start, token.Length))
                return;
            throw new Exception($"Expected {code} at {owner.Path} on {token}.", e);
        }
        throw new Exception($"Unexpectedly accepted the declaration in {owner.Path}.");
    }

    public static int Run()
    {
        int count = 0;
        foreach (var (name, body, pin, call, hook) in new[]
        {
            ("Pure", "public T Keep<T>(T x){return x;}",
                "3812b11f8a1487e4db00bf6bc57bc0409bfa4529fdf5966b442a1c0e5ea28b87",
                "Keep<int>(n)", ""),
            ("Vault", "public record Table<K,V>{private K[] keys;private V[] values;} " +
                "public Table<K,V> New<K,V>(K k,V v){return Table<K,V>(Append(K[](),k),Append(V[](),v));}" +
                "public V At<K,V>(Table<K,V> t,int i){return t.values[i];}",
                "5e1fbe2bd11628bf981dbf42a3fba6fe5d8dcaa91c68d5d0abdb5922f17e0527",
                "At<int,int>(New<int,int>(0,n),0)", "Examine"),
            ("Slots", "public T[] Updated<T>(T x,T v){return ReplaceAt(Append(T[](),x),0,v);}",
                "11eebbbefc80daab02683d0d36dc3bbbee3044c579449431db037bb23eafa72a",
                "Updated<int>(n,n)[0]", "ReplaceAt"),
            ("Walk", "public T[] Seed<T>(T x){return Append(T[](),x);}" +
                "public T WalkTo<T>(T[] xs,T v){var z=v;foreach(T x in xs){z=ReplaceAt(Append(T[](),v),0,x)[0];}return z;}",
                "3e2bb440476fbea0e07f86d8a03aa8681328211e7e1a97cbde3c7bc9f2a916ef",
                "WalkTo<int>(Seed<int>(n),0)", "Append")
        })
        {
            var library = new SourceText($"namespace {name};" + body, name + ".gv");
            var wire = GiveModule.Create(name, [library]).Write();
            if (Convert.ToHexStringLower(SHA256.HashData(wire)) != pin)
                throw new Exception("Template pin changed for " + name);
            var module = GiveModule.Read(wire, pin);
            string header = $"namespace App;import {name};";
            // A second file alone is legal. Instantiate the actual helper
            // and consume a private sibling from the importing namespace.
            var valid = new SourceText(header + $"public int main(int n){{return {call}+Other(n);}}", "Consumer.gv");
            var peer = new SourceText("namespace App;private int Other(int n){return n+4;}", "Other.gv");
            const string entry = "App.main";
            var source = new GivePackage([valid, peer, library], entries: [entry]).Model.Write();
            var pinned = new GivePackage([peer, valid], modules: [module], entries: [entry]).Model.Write();
            if (!source.SequenceEqual(pinned)) throw new Exception("Split template pin changed the package.");
            var runner = new EntryRunner(EntryPackage.Read(pinned).Link([entry], [])[entry],
                (_, _) => throw new Exception("Unexpected provider"));
            if (!runner.Run([4]).Equals(12) || !runner.RunChecked([4]).Equals(12))
                throw new Exception("Split template lost the peer helper.");
            count += 2;

            // Neither a merged unit span nor a location in a pinned library
            // identifies a valid declaration in the importing source.
            if (hook.Length == 0) continue;
            // An unused read, even one named Append or ReplaceAt, must not
            // capture the intrinsic used by the imported template.
            var reader = new SourceText(header + $"read int {hook}(int n);public int main(int n){{return {call};}}", "Single.gv");
            var original = new GivePackage([reader, library], entries: [entry]).Model.Write();
            var reopened = new GivePackage([reader], modules: [module], entries: [entry]).Model.Write();
            if (!original.SequenceEqual(reopened)) throw new Exception("Read hook changed template binding.");
            var unused = new EntryRunner(EntryPackage.Read(reopened).Link([entry], [])[entry],
                (_, _) => throw new Exception("Unexpected read in template"));
            if (!unused.Run([4]).Equals(4) || !unused.RunChecked([4]).Equals(4))
                throw new Exception("Read hook captured a template intrinsic.");
            count += 2;

            var single = new SourceText(reader.Text.Replace("read int", "ordered ledger int"), "Single.gv");
            Reject([single, library], [], single, hook);
            Reject([single], [module], single, hook);
            count += 2;

            // The import sorts before the unused hook in the same namespace.
            // File-local offsets include the surrogate pair and CRLF.
            var root = new SourceText(header + "public int main(int n){return n;}", "Consumer.gv");
            var hidden = new SourceText("namespace App;ordered ledger int /*🔹*/\r\nUnrelated(int n);" +
                "private int Never(int n){return n;}", "Hooks.gv");
            if (string.CompareOrdinal(root.Text, hidden.Text) >= 0) throw new Exception("Expected hook last");
            Reject([root, hidden, library], [], hidden, "Unrelated");
            Reject([library, hidden, root], [], hidden, "Unrelated");
            Reject([hidden, root], [module], hidden, "Unrelated");
            Reject([root, hidden], [module], hidden, "Unrelated");
            count += 4;
        }

        var first = new SourceText("namespace App;public int main(int n){return n;}", "App.gv");
        var borrowed = new SourceText("namespace App;read int Read(view bytes);" +
            "private int Unused(int x){return x;}", "Reader.gv");
        Reject([first, borrowed], [], borrowed, "view", "GV4002");
        Reject([borrowed, first], [], borrowed, "view", "GV4002");
        return count + 2;
    }
}
