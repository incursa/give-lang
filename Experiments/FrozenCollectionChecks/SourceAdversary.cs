// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation.Frozen;
using Monad.MapExecution;

public static class SourceAdversary
{
    private const string Header = """
        namespace Audit;
        private const FrozenArray Rows = FreezeArray(2, Row);
        private int Row(int i) { return i + 1; }
        """;

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }
        static GiveCollectionResult Freeze(string text, Stream output) =>
            DataCompiler.FreezeCollections(SyntaxTree.ParseGiveText(new(text, "Audit.gv")), output);
        void Reject(string text, string code)
        {
            using var output = new MemoryStream();
            var result = Freeze(text, output);
            Check(result.Query == null && result.Index == null &&
                result.Diagnostics.Any(d => d.Code == code), "Expected " + code + " from " + text +
                "; actual " + string.Join(";", result.Diagnostics));
            Check(output.Length == 0, "Invalid source published a table");
        }
        void RejectAny(string text)
        {
            using var output = new MemoryStream();
            var result = Freeze(text, output);
            Check(result.Query == null && result.Index == null && !result.Diagnostics.IsEmpty,
                "Accepted hidden collection value from " + text);
            Check(output.Length == 0, "Published hidden collection value");
        }
        (GiveCollectionResult Result, MemoryStream Output) Build(string text)
        {
            var output = new MemoryStream();
            var result = Freeze(text, output);
            if (!result.Diagnostics.IsEmpty)
                throw new Exception("Source failed: " + string.Join(";", result.Diagnostics));
            Check(result.Index != null && result.Query != null, "Incomplete frozen source");
            return (result, output);
        }
        object Run(GiveCollectionResult result, MemoryStream output, int input, bool guided = false)
        {
            output.Position = 0;
            var table = FrozenTable.Load(output, result.Index!.Pin, new());
            var runner = new FrozenQueryRunner(result.Query!, table, result.Query!.Pin);
            return guided ? runner.Run([input]) : runner.RunChecked([input]);
        }

        var plain = Build(Header + "public int main(int i){return Rows[i];}");
        Check(Equals(Run(plain.Result, plain.Output, 0), 1) &&
            Equals(Run(plain.Result, plain.Output, 1, true), 2), "Direct lookup");
        var helper = Build(Header +
            "private int Get(int i){return Rows[i];} public int main(int i){return Get(i);}");
        Check(Equals(Run(helper.Result, helper.Output, 1), 2), "Nested helper lookup");
        Check(plain.Result.Query!.Pin != helper.Result.Query!.Pin, "Demand graph identity");

        Reject(Header + "public int main(int i){return Rows;}", "GV2088");
        Reject(Header + "public int main(int i){return Rows+1;}", "GV2088");
        Reject(Header + "private int Dormant(int i){return Rows;} public int main(int i){return Rows[i];}", "GV2088");
        RejectAny(Header + "public int main(int i){var hidden=Rows;return hidden;}");
        RejectAny(Header + "private int Hidden(){return Rows;} public int main(int i){return Rows[i];}");
        RejectAny(Header + "private int See(int n){return n;} public int main(int i){return See(Rows);}");
        RejectAny(Header + "public int main(int i){return Rows.Count;}");
        RejectAny(Header + "private int Count(int n){return n;} public int main(int i){return Count(Rows);}");
        Reject(Header + "private const FrozenArray Alias=Rows; public int main(int i){return Rows[i];}", "GV2088");
        Reject(Header + "private int FreezeArray(int n,int f){return n;} public int main(int i){return Rows[i];}", "GV2088");
        Reject("namespace Audit; import Other; " + Header["namespace Audit;".Length..] +
            "public int main(int i){return Rows[i];}", "GV2088");
        Reject(Header + "read int Outside(); public int main(int i){return Rows[i];}", "MS2002");
        Reject("namespace Audit; read int Outside(); " + Header["namespace Audit;".Length..] +
            "public int main(int i){return Rows[i];}", "GV2088");
        RejectAny(Header +
            "private const FrozenBytes Raw=FreezePages(1,Page); private bytes Page(int i){return Utf8(\"x\");}" +
            "public int main(int i){return Rows[i];}");

        const string valued = """
            namespace Audit;
            private record Cell { int amount; requires Valid; }
            private bool Valid(int amount) { return amount >= 0; }
            private Cell Row(int i) { return Cell(i + 1); }
            private const FrozenArray Rows = FreezeArray(2, Row);
            public int main(int i) { return Rows[i].amount; }
            """;
        var validated = Build(valued);
        Check(Equals(Run(validated.Result, validated.Output, 1), 2), "Validated record projection");
        var revised = Build(valued.Replace("amount >= 0", "amount > 0", StringComparison.Ordinal));
        Check(validated.Result.Query!.Pin != revised.Result.Query!.Pin,
            "Changed validator reused a sealed query pin");
        RejectAny(valued.Replace("amount >= 0", "amount > 2", StringComparison.Ordinal));

        var changed = Build(Header.Replace("i + 1", "i + 2", StringComparison.Ordinal) +
            "public int main(int i){return Rows[i];}");
        Check(!plain.Result.Index!.Pin.Equals(changed.Result.Index!.Pin, StringComparison.Ordinal) &&
            !plain.Result.Query.Pin.Equals(changed.Result.Query!.Pin, StringComparison.Ordinal), "Changed producer pin");
        Check(Equals(Run(plain.Result, plain.Output, 0), 1) &&
            Equals(Run(changed.Result, changed.Output, 0), 2), "Rebuild retained old producer");
        changed.Output.Position = 0;
        bool staleRejected = false;
        try { _ = FrozenTable.Load(changed.Output, plain.Result.Index.Pin, new()); }
        catch (InvalidDataException) { staleRejected = true; }
        Check(staleRejected, "Accepted stale table pin");

        using var badOutput = new MemoryStream();
        var failure = Freeze(Header.Replace("i + 1", "1 / (1 - i)", StringComparison.Ordinal) +
            "public int main(int i){return Rows[i];}", badOutput);
        Check(failure.Query == null && failure.Diagnostics.Any(), "Producer failure accepted");
        Check(badOutput.Length == 0, "Producer failure published partial table");
        Check(Equals(Run(plain.Result, plain.Output, 1), 2), "Failure poisoned prior query");
        return checks;
    }
}
