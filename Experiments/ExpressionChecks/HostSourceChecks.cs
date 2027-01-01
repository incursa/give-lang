// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;

internal static class HostSourceChecks
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool condition, string label)
        {
            if (!condition) throw new Exception(label);
            checks++;
        }

        static SourceText File(string name, string text) => new(text, name);
        static string Read(string path)
        {
            for (DirectoryInfo? directory = new(Directory.GetCurrentDirectory()); directory != null;
                directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, path);
                if (System.IO.File.Exists(candidate)) return System.IO.File.ReadAllText(candidate, Encoding.UTF8);
            }
            throw new FileNotFoundException(path);
        }
        static int Slot(GivePackage package, string method, string provider)
        {
            var body = package.Model.Definitions.Single(d => d.Name == method);
            return body.Plan.Steps.Single(s => s.Activity.Name == provider).Activity.Id;
        }
        void Exact(GivePackage package, string provider, int slot, SourceText source, string expression,
            int occurrence = 0)
        {
            var site = package.HostSite(provider, slot);
            Check(site != null, $"Missing {provider} slot {slot}");
            if (site == null) return;
            int offset = -1;
            for (int i = 0; i <= occurrence; i++)
                offset = source.Text.IndexOf(expression, offset + 1, StringComparison.Ordinal);
            Check(offset >= 0 && site.Source.Path == source.Path && site.Source.Text == source.Text &&
                site.Span == new TextSpan(offset, expression.Length) &&
                site.Source.Text.Substring(site.Span.Start, site.Span.Length) == expression,
                $"Incorrect source for {provider} slot {slot}: {site.Source.Path} {site.Span}");
            Check(site.Method == package.Model.Definitions.Single(d =>
                d.Plan.Steps.Any(s => s.Activity.Id == slot && s.Activity.Name == provider)).Name &&
                site.Slot == slot, $"Incorrect method or slot for {provider}");
        }

        var binary = File("Endian.gv", Read("Experiments/TypesBcl/Binary/Endian.gv"));
        var orders = File("Orders.gv", Read("Experiments/Fulfillment/Orders.gv"));
        var api = File("Api.gv", Read("Experiments/Fulfillment/Api.gv"));
        var fulfillment = new GivePackage([binary, orders, api], entries: ["Fulfillment.Api.Submit"]);
        Exact(fulfillment, "host.Fulfillment.Api.Available", 4, api, "Available(order.sku)");
        Exact(fulfillment, "host.Fulfillment.Api.UnitPrice", 6, api, "UnitPrice(order.sku)");
        Exact(fulfillment, "host.Fulfillment.Api.Publish", 22, api,
            "Publish(order.id, order.sku, order.units, charge)");
        Check(fulfillment.HostSite("host.Fulfillment.Api.Publish", 0) == null, "Zero slot mapped");
        Check(fulfillment.HostSite("host.Fulfillment.Api.Publish", 21) == null, "Wrong slot mapped");
        Check(fulfillment.HostSite("Fulfillment.Api.Publish", 22) == null, "Unqualified provider mapped");
        Check(fulfillment.HostSite("host.Other.Publish", 22) == null, "Wrong provider mapped");

        const string method = "Example.main";
        const string provider = "host.Example.Rate";
        const string text = "namespace Example;read int Rate(int n);public int main(int n){return Rate(n);}";
        var source = File("Example.gv", text);
        var first = new GivePackage([source], entries: [method]);
        int firstSlot = Slot(first, method, provider);
        Exact(first, provider, firstSlot, source, "Rate(n)");
        var moved = File(source.Path, text.Replace("return Rate(n);", "return  Rate(n);", StringComparison.Ordinal));
        var movedCold = new GivePackage([moved], entries: [method]);
        var movedWarm = new GivePackage([moved], previous: first, entries: [method]);
        Exact(movedCold, provider, Slot(movedCold, method, provider), moved, "Rate(n)");
        Exact(movedWarm, provider, Slot(movedWarm, method, provider), moved, "Rate(n)");
        Check(movedCold.Model.Write().SequenceEqual(movedWarm.Model.Write()), "Warm source shift changed model");
        Check(first.HostSite(provider, firstSlot)?.Span.Start == text.IndexOf("Rate(n)", StringComparison.Ordinal),
            "Earlier snapshot was mutated");

        var sameLength = File(source.Path, text.Replace("return Rate(n);", "return Rate( n);", StringComparison.Ordinal));
        var equalCold = new GivePackage([sameLength], entries: [method]);
        var equalWarm = new GivePackage([sameLength], previous: first, entries: [method]);
        Exact(equalCold, provider, Slot(equalCold, method, provider), sameLength, "Rate( n)");
        Exact(equalWarm, provider, Slot(equalWarm, method, provider), sameLength, "Rate( n)");
        Check(equalCold.Model.Write().SequenceEqual(equalWarm.Model.Write()), "Warm equal-length edit changed model");

        var unicode = File(source.Path, text.Replace("public int main", "// \ud83d\ude42\r\npublic int main", StringComparison.Ordinal));
        var unicodeCold = new GivePackage([unicode], entries: [method]);
        var unicodeWarm = new GivePackage([unicode], previous: first, entries: [method]);
        Exact(unicodeCold, provider, Slot(unicodeCold, method, provider), unicode, "Rate(n)");
        Exact(unicodeWarm, provider, Slot(unicodeWarm, method, provider), unicode, "Rate(n)");
        Check(unicodeCold.Model.Write().SequenceEqual(unicodeWarm.Model.Write()), "Warm UTF16 edit changed model");

        var unlabelled = new GivePackage([File("", text)], entries: [method]);
        Check(unlabelled.HostSite(provider, Slot(unlabelled, method, provider)) == null,
            "Unlabelled source acquired editable coordinates");
        var ambiguous = new GivePackage([File("Both.gv", "namespace Example;read int Rate(int n);" +
            "public int left(int n){return Rate(n);}public int right(int n){return Rate(n);}")],
            entries: ["Example.left", "Example.right"]);
        int collision = Slot(ambiguous, "Example.left", provider);
        Check(collision == Slot(ambiguous, "Example.right", provider) &&
            ambiguous.HostSite(provider, collision) == null, "Ambiguous provider occurrence mapped");

        var library = File("Library.gv", "namespace Library;" +
            "public int AddOne(int n){return n+1;}");
        var pin = GiveModule.Create("Library", [library]);
        var client = File("Client.gv", "namespace Client;import Library;read int Rate(int n);" +
            "public int main(int n){return Rate(AddOne(n));}");
        var sealedPackage = new GivePackage([client], modules: [pin], entries: ["Client.main"]);
        var direct = new GivePackage([client, library], entries: ["Client.main"]);
        Exact(sealedPackage, "host.Client.Rate", Slot(sealedPackage, "Client.main", "host.Client.Rate"),
            client, "Rate(AddOne(n))");
        Exact(direct, "host.Client.Rate", Slot(direct, "Client.main", "host.Client.Rate"),
            client, "Rate(AddOne(n))");
        Check(direct.Model.Write().SequenceEqual(sealedPackage.Model.Write()),
            "Pinned pure helper changed provider model");
        Check(sealedPackage.HostSite("host.Library.Rate", 1) == null,
            "Invented provider in pure sealed library mapped");
        var editedLibrary = File(library.Path, library.Text.Replace("n+1", "n+2", StringComparison.Ordinal));
        var changedPin = GiveModule.Create("Library", [editedLibrary]);
        var changedCold = new GivePackage([client], modules: [changedPin], entries: ["Client.main"]);
        var changedWarm = new GivePackage([client], previous: sealedPackage, modules: [changedPin],
            entries: ["Client.main"]);
        Exact(changedCold, "host.Client.Rate", Slot(changedCold, "Client.main", "host.Client.Rate"),
            client, "Rate(AddOne(n))");
        Exact(changedWarm, "host.Client.Rate", Slot(changedWarm, "Client.main", "host.Client.Rate"),
            client, "Rate(AddOne(n))");
        Check(changedCold.Model.Write().SequenceEqual(changedWarm.Model.Write()) &&
            !changedWarm.Model.Write().SequenceEqual(sealedPackage.Model.Write()),
            "Changed pin reused stale model");
        var movedClient = File(client.Path, client.Text.Replace("return Rate", "return  Rate", StringComparison.Ordinal));
        var mixedCold = new GivePackage([movedClient], modules: [changedPin], entries: ["Client.main"]);
        var mixedWarm = new GivePackage([movedClient], previous: sealedPackage, modules: [changedPin],
            entries: ["Client.main"]);
        Exact(mixedCold, "host.Client.Rate", Slot(mixedCold, "Client.main", "host.Client.Rate"),
            movedClient, "Rate(AddOne(n))");
        Exact(mixedWarm, "host.Client.Rate", Slot(mixedWarm, "Client.main", "host.Client.Rate"),
            movedClient, "Rate(AddOne(n))");
        Check(mixedCold.Model.Write().SequenceEqual(mixedWarm.Model.Write()),
            "Combined source and pin edit reused stale model");

        var visits = File("Visits.gv", "namespace Example;read int Rate(int n);" +
            "public int main(int n){var first=Rate(n);return Rate(first);}");
        var twice = new GivePackage([visits], entries: [method]);
        int[] slots = twice.Model.Definitions.Single(d => d.Name == method).Plan.Steps
            .Where(s => s.Activity.Name == provider).Select(s => s.Activity.Id).ToArray();
        Check(slots.Length == 2 && slots[0] != slots[1], "Distinct host slots collapsed");
        Exact(twice, provider, slots[0], visits, "Rate(n)");
        Exact(twice, provider, slots[1], visits, "Rate(first)");
        var helper = File("Helper.gv", "namespace Example;ordered ledger int Rate(int n);" +
            "private int Supply(int n){return Rate(n);}" +
            "public int main(int n){return Supply(n);}");
        var expanded = new GivePackage([helper], entries: [method]);
        int expandedSlot = Slot(expanded, method, provider);
        Check(expanded.HostSite(provider, expandedSlot) == null,
            "Expanded helper inferred a direct source site from relocated plan");
        var duplicateA = File("Same.gv", "namespace Example;read int Rate(int n);" +
            "public int main(int n){return Rate(n);}");
        var duplicateB = File("Same.gv", "namespace Example;private int Spare(int n){return n;}");
        var duplicatePath = new GivePackage([duplicateA, duplicateB], entries: [method]);
        Check(duplicatePath.HostSite(provider, Slot(duplicatePath, method, provider)) == null,
            "Ambiguous editable path mapped");

        Console.WriteLine($"PASS {checks} host source checks");
    }
}
