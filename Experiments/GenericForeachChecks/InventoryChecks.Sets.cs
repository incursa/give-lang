// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;

internal sealed partial class InventoryChecks
{
    private async Task Sets()
    {
        const string entry = "Picking.main";
        var sets = new SourceText(Read("sets.Set.gv"), "Set.gv");
        var ids = new SourceText(Read("typed.Locations.gv"), "Locations.gv");
        var picks = new SourceText(Read("sets.Picking.gv"), "Picking.gv");
        var api = Pin("Give.Sets", sets);
        var locations = Pin("Locations", ids);
        GivePackage Compare(SourceText client)
        {
            var editable = new GivePackage([client, ids, sets], entries: [entry]);
            var pinned = new GivePackage([client], modules: [api, locations], entries: [entry]);
            Check(editable.Model.Write().SequenceEqual(pinned.Model.Write()), "Set changed after pinning.");
            return pinned;
        }

        int[] order = [7, 12, 1];
        object Size(int n) => n <= 0 ? "Contract" : order.Contains(n) ? 3 : 4;
        using var saved = JsonDocument.Parse(Read("sets.Picking.gv.tests.json"));
        foreach (var row in saved.RootElement.GetProperty("cases").EnumerateArray())
        {
            int n = int.Parse(row.GetProperty("input").GetString()!);
            object want = row.TryGetProperty("failure", out var failure) ? failure.GetString()! :
                int.Parse(row.GetProperty("value").GetString()!);
            Check(want.Equals(Size(n)), "Incorrect saved distinct count.");
        }
        int[] picksToTry = [int.MinValue, -1, 0, 1, 2, 7, 8, 12, int.MaxValue];
        await Exercise("distinct bins", Compare(picks).Model, picksToTry, Size, entry);

        var prefix = picks.Text[..picks.Text.IndexOf("public int main", StringComparison.Ordinal)];
        SourceText Query(string body) => Caller(prefix + "public int main(int n){" + body + "}");
        await Exercise("membership", Compare(Query("return if(Contains(Morning,BinId(n))){1}else{0};")).Model,
            picksToTry, n => n <= 0 ? "Contract" : order.Contains(n) ? 1 : 0, entry,
            n => n <= 0 || n == 7 ? 1 : n == 12 ? 2 : 3);
        await Exercise("first appearance", Compare(Query("return MemberAt(Morning,n).number;")).Model,
            [-1, 0, 1, 2, 3], n => n is >= 0 and < 3 ? order[n] : "Bounds", entry);
        await Exercise("unchanged earlier set", Compare(Query(
            "var more=Insert(Morning,BinId(5));return SetSize(Morning)*100+SetSize(more)*10+MemberAt(more,3).number;")).Model,
            [0], _ => 345, entry);
        await Exercise("empty scan", Compare(Query(
            "return if(Contains(EmptySet<BinId>(),BinId(n))){1}else{0};")).Model,
            [0, 1], _ => 0, entry, _ => 0);
        await Exercise("first insertion", Compare(Query("return SetSize(Insert(EmptySet<BinId>(),BinId(n)));")).Model,
            [0, 1], n => n <= 0 ? "Contract" : 1, entry, _ => 0);
        await Exercise("duplicate still validates", Compare(Query(
            "return SetSize(Insert(Morning,BinId(Require(n>0,7))));")).Model,
            [0, 1], n => n == 0 ? "Contract" : 3, entry);
        await Exercise("first bad pick", Compare(Query(
            "var first=Append(BinId[](),BinId(n));var both=Append(first,BinId(1/(n-n)));return SetSize(ToSet(both));")).Model,
            [0, 1], n => n == 0 ? "Contract" : "DivisionByZero", entry);
        await Exercise("plain int", Compare(Query("return SetSize(ToSet(Append(Append(int[](),7),n)));")).Model,
            [int.MinValue, 0, 7, 8], n => n == 7 ? 1 : 2, entry);

        var zones = new SourceText("namespace Zones;public record Zone{int number;equality(number);}", "Zones.gv");
        var zone = Pin("Zones", zones);
        foreach (var (body, error, token) in new[]
        {
            ("return Count(Morning.items);", "GV2090", "items"),
            ("return SetSize(Set<BinId>(BinId[]()));", "GV2090", "Set"),
            ("return if(Contains(EmptySet<ShelfId>(),ShelfId(n))){1}else{0};", "GV2089", "Contains"),
            ("return SetSize(Insert<BinId>(Morning,Zone(n)));", "MS3058", "Zone(n)")
        })
        {
            var client = Caller(Query(body).Text.Replace("import Locations;", "import Locations;import Zones;"));
            Reject(() => new GivePackage([client, ids, sets, zones], entries: [entry]), error, token);
            Reject(() => new GivePackage([client], modules: [api, locations, zone], entries: [entry]), error, token);
        }
    }
}
