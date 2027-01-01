// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using Monad.Compiler;

internal static class HostPathChecks
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("HostPath: " + name);
            checks++;
        }
        static SourceText Source(string name, string text) => new(text, name);
        static int[] Slots(GivePackage package, string body, string provider) => package.Model.Definitions
            .Single(d => d.Name == body).Plan.Steps.Where(s => s.Activity.Name == provider)
            .Select(s => s.Activity.Id).ToArray();
        static ImmutableArray<CallSourceSite> Path(GivePackage package, string entry, string provider, int slot)
        {
            var method = typeof(GivePackage).GetMethod("HostPath", BindingFlags.Instance | BindingFlags.NonPublic,
                null, [typeof(string), typeof(string), typeof(int)], null);
            if (method == null) throw new Exception("Expected the internal compiler query HostPath");
            return (ImmutableArray<CallSourceSite>)method.Invoke(package, [entry, provider, slot])!;
        }
        void Exact(CallSourceSite site, string method, int slot, SourceText source, string call)
        {
            int start = source.Text.IndexOf(call, StringComparison.Ordinal);
            Check(start >= 0 && site.Method == method && site.Slot == slot &&
                site.Source.Path == source.Path && site.Source.Text == source.Text &&
                site.Span == new TextSpan(start, call.Length), method + " direct span or local slot");
        }

        const string hostD = "host.D.R";
        var direct = Source("D.gv", "namespace D;read int R(int n);public int A(int n){return R(n);}");
        var directPackage = new GivePackage([direct], entries: ["D.A"]);
        int directSlot = Slots(directPackage, "D.A", hostD).Single();
        var directPath = Path(directPackage, "D.A", hostD, directSlot);
        Check(directPath.Length == 1, "direct path count");
        Exact(directPath[0], "D.A", directSlot, direct, "R(n)");
        Check(directPackage.HostSite(hostD, directSlot)?.Span == directPath[0].Span,
            "original direct HostSite changed");
        Check(Path(directPackage, "D.A", hostD, 0).IsEmpty &&
            Path(directPackage, "D.A", "host.D.Other", directSlot).IsEmpty &&
            Path(directPackage, "D.Missing", hostD, directSlot).IsEmpty, "invalid query mapped");

        var roots = Source("Roots.gv", "namespace D;read int R(int n);" +
            "public int A(int n){return R(n);}public int B(int n){return R(n);}");
        var rootPackage = new GivePackage([roots], entries: ["D.A", "D.B"]);
        int rootSlot = Slots(rootPackage, "D.A", hostD).Single();
        Check(rootSlot == Slots(rootPackage, "D.B", hostD).Single() &&
            rootPackage.HostSite(hostD, rootSlot) == null, "root collision control");
        var rootOnly = new GivePackage([roots], entries: ["D.A"]);
        Check(Path(rootOnly, "D.B", hostD, rootSlot).IsEmpty,
            "unselected existing root mapped");
        var aPath = Path(rootPackage, "D.A", hostD, rootSlot);
        var bPath = Path(rootPackage, "D.B", hostD, rootSlot);
        Check(aPath.Length == 1 && bPath.Length == 1 && aPath[0].Span != bPath[0].Span,
            "root-qualified collision still ambiguous");
        Exact(aPath[0], "D.A", rootSlot, roots, "R(n)");
        int second = roots.Text.LastIndexOf("R(n)", StringComparison.Ordinal);
        Check(bPath[0].Method == "D.B" && bPath[0].Slot == rootSlot &&
            bPath[0].Span == new TextSpan(second, 4), "second root call span");

        var mixed = Source("Mixed.gv", "namespace D;read int R(int n);" +
            "private int H(int n){return R(n);}" +
            "public int A(int n){return R(n)+H(n);}");
        var mixedPackage = new GivePackage([mixed], entries: ["D.A"]);
        int[] mixedSlots = Slots(mixedPackage, "D.A", hostD);
        Check(mixedSlots.Length == 2 && mixedPackage.HostSite(hostD, mixedSlots[0]) == null,
            "direct plus expanded baseline");
        var firstPath = Path(mixedPackage, "D.A", hostD, mixedSlots[0]);
        var secondPath = Path(mixedPackage, "D.A", hostD, mixedSlots[1]);
        Check(firstPath.Length == 1 && secondPath.Length == 2, "mixed path counts");
        int directStart = mixed.Text.LastIndexOf("R(n)", StringComparison.Ordinal);
        Check(firstPath[0].Method == "D.A" && firstPath[0].Span == new TextSpan(directStart, 4),
            "direct mixed call");
        Exact(secondPath[0], "D.A", 3, mixed, "H(n)");
        Exact(secondPath[1], "D.H", 2, mixed, "R(n)");
        Check(secondPath[1].Slot != mixedSlots[1], "expanded slot was reused as local slot");

        // The second expansion moves both original Rate calls. A direct
        // read between the expansions keeps its own local slot and span.
        var nested = Source("Nested.gv", "namespace D;read int Rate(int n);" +
            "private int Test(int n){return Rate(n)+Rate(n+1);}" +
            "private int Inc(int x){return Test(x);}" +
            "public int A(int n){return Test(n)+Rate(n)+Inc(n);}");
        var nestedPackage = new GivePackage([nested], entries: ["D.A"]);
        const string rate = "host.D.Rate";
        int[] rateSlots = Slots(nestedPackage, "D.A", rate);
        Check(rateSlots.Length == 5, "expected two nested pairs and a direct read");
        var snapshot = nestedPackage.Model.Write();
        for (int i = 0; i < rateSlots.Length; i++)
        {
            var chain = Path(nestedPackage, "D.A", rate, rateSlots[i]);
            if (i == 2)
            {
                int start = nested.Text.LastIndexOf("Rate(n)", StringComparison.Ordinal);
                Check(chain.Length == 1 && chain[0].Slot == 3 && chain[0].Method == "D.A" &&
                    chain[0].Span == new TextSpan(start, 7), "shifted direct read");
                continue;
            }
            Check(chain.Length == (i < 2 ? 2 : 3), "nested path length");
            if (i < 2) Exact(chain[0], "D.A", 2, nested, "Test(n)");
            else
            {
                Exact(chain[0], "D.A", 5, nested, "Inc(n)");
                Exact(chain[1], "D.Inc", 2, nested, "Test(x)");
            }
            bool first = i is 0 or 3;
            Exact(chain[^1], "D.Test", first ? 2 : 5, nested, first ? "Rate(n)" : "Rate(n+1)");
        }
        Check(snapshot.SequenceEqual(nestedPackage.Model.Write()), "origin query altered executable model");

        const string hostS = "host.S.R";
        var supplier = Source("S.gv", "namespace S;read int R(int n);" +
            "public int Fetch(int n){return R(n);  }");
        var caller = Source("C.gv", "namespace C;import S;" +
            "public int A(int n){return Fetch(n)+Fetch(n);  }");
        var imported = new GivePackage([supplier, caller], entries: ["C.A"]);
        int[] importedSlots = Slots(imported, "C.A", hostS);
        Check(importedSlots.Length == 2, "two imported reads disappeared");
        for (int i = 0; i < 2; i++)
        {
            var path = Path(imported, "C.A", hostS, importedSlots[i]);
            Check(path.Length == 2, "imported caller/leaf path");
            int outer = caller.Text.IndexOf("Fetch(n)", StringComparison.Ordinal);
            if (i == 1) outer = caller.Text.IndexOf("Fetch(n)", outer + 1, StringComparison.Ordinal);
            Check(path[0].Method == "C.A" && path[0].Slot == i + 2 && path[0].Source.Path == caller.Path &&
                path[0].Span == new TextSpan(outer, 8), "imported outer span");
            Exact(path[1], "S.Fetch", 2, supplier, "R(n)");
        }
        var pin = GiveModule.Create("S", [supplier]);
        var sealedReader = new GivePackage([caller], modules: [pin], entries: ["C.A"]);
        Check(sealedReader.Model.Write().SequenceEqual(imported.Model.Write()) &&
            importedSlots.All(slot => Path(sealedReader, "C.A", hostS, slot).IsEmpty),
            "sealed reader exposed source or changed graph");
        var pure = Source("P.gv", "namespace P;public int Shift(int n){return n+1;}");
        var purePin = GiveModule.Create("P", [pure]);
        var supplierWithPure = Source("S.gv", "namespace S;import P;read int R(int n);" +
            "public int Fetch(int n){return R(Shift(n));}");
        var editablePure = new GivePackage([pure, supplierWithPure, caller], entries: ["C.A"]);
        var pinnedPure = new GivePackage([supplierWithPure, caller], modules: [purePin],
            entries: ["C.A"]);
        Check(editablePure.Model.Write().SequenceEqual(pinnedPure.Model.Write()),
            "unrelated pure pin changed the model");
        foreach (var package in new[] { editablePure, pinnedPure })
        {
            int[] slots = Slots(package, "C.A", hostS);
            Check(slots.Length == 2, "pinned pure helper changed host slot count");
            foreach (int slot in slots)
            {
                var path = Path(package, "C.A", hostS, slot);
                Check(path.Length == 2 && path[0].Source.Path == caller.Path,
                    "pinned pure argument entered lexical host path");
                Exact(path[1], "S.Fetch", 3, supplierWithPure, "R(Shift(n))");
            }
        }
        var guarded = Source("Guard.gv", "namespace C;import S;" +
            "public int A(int n){if(n>0){return Fetch(n);}else{return 0;}}");
        var guardedPackage = new GivePackage([guarded, supplier], entries: ["C.A"]);
        int guardSlot = Slots(guardedPackage, "C.A", hostS).Single();
        var guardPath = Path(guardedPackage, "C.A", hostS, guardSlot);
        Check(guardPath.Length == 2, "guarded helper path omitted");
        Exact(guardPath[0], "C.A", guardPath[0].Slot, guarded, "Fetch(n)");
        Exact(guardPath[1], "S.Fetch", 2, supplier, "R(n)");

        var shiftedCaller = Source(caller.Path, caller.Text.Replace("return Fetch", "return  Fetch", StringComparison.Ordinal)
            .Replace("Fetch(n);  }", "Fetch(n); }", StringComparison.Ordinal));
        var shiftedSupplier = Source(supplier.Path, supplier.Text.Replace("return R", "return  R", StringComparison.Ordinal)
            .Replace("R(n);  }", "R(n); }", StringComparison.Ordinal));
        Check(shiftedCaller.Text.Length == caller.Text.Length &&
            shiftedSupplier.Text.Length == supplier.Text.Length, "edits changed length");
        var cold = new GivePackage([shiftedSupplier, shiftedCaller], entries: ["C.A"]);
        var warm = new GivePackage([shiftedSupplier, shiftedCaller], previous: imported, entries: ["C.A"]);
        Check(cold.Model.Write().SequenceEqual(warm.Model.Write()), "warm model differed");
        foreach (var current in new[] { cold, warm })
        {
            int[] slots = Slots(current, "C.A", hostS);
            var path = Path(current, "C.A", hostS, slots[0]);
            Check(path.Length == 2 && path[0].Source.Text == shiftedCaller.Text &&
                path[1].Source.Text == shiftedSupplier.Text, "stale warm source");
            Check(path[0].Span.Start == caller.Text.IndexOf("Fetch(n)", StringComparison.Ordinal) + 1 &&
                path[1].Span.Start == supplier.Text.IndexOf("R(n)", StringComparison.Ordinal) + 1,
                "equal-length move kept old coordinates");
        }
        var unicodeCaller = Source(caller.Path, caller.Text.Replace("public int A",
            "//🙂\r\npublic int A", StringComparison.Ordinal));
        var unicodeSupplier = Source(supplier.Path, supplier.Text.Replace("public int Fetch",
            "//🙂\r\npublic int Fetch", StringComparison.Ordinal));
        var unicodeBefore = new GivePackage([unicodeSupplier, unicodeCaller], entries: ["C.A"]);
        var unicodeMovedCaller = Source(caller.Path, unicodeCaller.Text.Replace("return Fetch",
            "return  Fetch", StringComparison.Ordinal).Replace("Fetch(n);  }", "Fetch(n); }",
            StringComparison.Ordinal));
        var unicodeMovedSupplier = Source(supplier.Path, unicodeSupplier.Text.Replace("return R",
            "return  R", StringComparison.Ordinal).Replace("R(n);  }", "R(n); }",
            StringComparison.Ordinal));
        Check(unicodeCaller.Text.Length == unicodeMovedCaller.Text.Length &&
            unicodeSupplier.Text.Length == unicodeMovedSupplier.Text.Length,
            "UTF16 equal-length edit changed size");
        var unicodeCold = new GivePackage([unicodeMovedSupplier, unicodeMovedCaller], entries: ["C.A"]);
        var unicodeWarm = new GivePackage([unicodeMovedSupplier, unicodeMovedCaller],
            previous: unicodeBefore, entries: ["C.A"]);
        Check(unicodeCold.Model.Write().SequenceEqual(unicodeWarm.Model.Write()),
            "UTF16 warm and cold model mismatch");
        foreach (var current in new[] { unicodeCold, unicodeWarm })
        {
            int slot = Slots(current, "C.A", hostS)[0];
            var path = Path(current, "C.A", hostS, slot);
            Check(path.Length == 2 &&
                path[0].Span.Start == unicodeCaller.Text.IndexOf("Fetch(n)", StringComparison.Ordinal) + 1 &&
                path[1].Span.Start == unicodeSupplier.Text.IndexOf("R(n)", StringComparison.Ordinal) + 1 &&
                path[0].Source.Text == unicodeMovedCaller.Text &&
                path[1].Source.Text == unicodeMovedSupplier.Text,
                "UTF16 warm/cold origin reused old span");
        }
        var oldPath = Path(imported, "C.A", hostS, importedSlots[0]);
        Check(oldPath[0].Source.Text == caller.Text && oldPath[1].Source.Text == supplier.Text,
            "prior package mutated after edit");
        var noPath = new GivePackage([Source("", caller.Text), supplier], entries: ["C.A"]);
        Check(Path(noPath, "C.A", hostS, Slots(noPath, "C.A", hostS)[0]).IsEmpty,
            "pathless caller mapped");
        var noLeafPath = new GivePackage([caller, Source("", supplier.Text)], entries: ["C.A"]);
        Check(Path(noLeafPath, "C.A", hostS, Slots(noLeafPath, "C.A", hostS)[0]).IsEmpty,
            "pathless supplier mapped");
        var duplicated = new GivePackage([Source("Same.gv", caller.Text),
            Source("Same.gv", supplier.Text)], entries: ["C.A"]);
        Check(Path(duplicated, "C.A", hostS, Slots(duplicated, "C.A", hostS)[0]).IsEmpty,
            "ambiguous source label mapped");
        var loop = Source("Loop.gv", "namespace D;read int R(int n);" +
            "public int A(int n){var total=0;for(int i=0;i<n;i++){total+=R(i);}return total;}");
        var loopPackage = new GivePackage([loop], entries: ["D.A"]);
        int loopSlot = Slots(loopPackage, "D.Loop0", hostD).Single();
        Check(Path(loopPackage, "D.A", hostD, loopSlot).IsEmpty,
            "compile-only path claimed a loop visit");
        Console.WriteLine($"PASS {checks} host path checks");
    }
}
