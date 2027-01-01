// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.MapExecution;

internal static class ModuleChecks
{
    private const string Library = """
        shape Sized { int size; }
        interface Ticket { int size; }
        record Pass implements Ticket { int size; long tag; }
        Pass Make(int n) { return Pass(n, 2147483648); }
        int ByName(Pass p) { return p.size; }
        int ByClaim(Ticket p) { return p.size; }
        int ByFields(Sized p) { return p.size; }
        Ticket Forward(Pass p) { return p; }
        """;

    private static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static void Test()
    {
        var bytes = GiveModule.Create("Tickets", SyntaxTree.ParseText(Library)).Write();
        var module = GiveModule.Read(bytes, Pin(bytes));
        if (!bytes.SequenceEqual(module.Write())) throw new Exception("Unstable module round trip.");

        void Run(string source)
        {
            var analysis = module.Link(SyntaxTree.ParseText(source)).Plan();
            if (analysis.Scalar == null || ScalarRunner.Run(analysis.Scalar) is not 42)
                throw new Exception("Wrong module result: " + string.Join(", ", analysis.Diagnostics));
        }
        Run("int main(){return ByName(Make(42));}");
        Run("int main(){return ByClaim(Forward(Make(42)));} // trailing comment");
        Run("int main(){return if(1){ByClaim(Make(42))}else{ByFields(Make(1/0))};}");
        Run("record Local{int size;} int main(){return ByFields(Local(42));}");
        Run("record Local implements Ticket{int size;} int main(){return ByClaim(Local(42));}");

        void Reject(string source, string? code = null)
        {
            var tree = SyntaxTree.ParseText(source, "consumer.gv");
            var linked = module.Link(tree);
            if (linked.Diagnostics.IsEmpty || code != null && !linked.Diagnostics.Any(d => d.Code == code))
                throw new Exception("Missing link diagnostic: " + source);
            foreach (var d in linked.Diagnostics) _ = module.Format(tree, d);
        }
        const string Other = "record Other{int size; long tag;} ";
        Reject(Other + "int main(){return ByName(Other(1,2));}", "MS3058");
        Reject(Other + "int main(){return ByClaim(Other(1,2));}", "MS3058");
        Reject("record Other{long size;} int main(){return ByFields(Other(1));}", "MS3058");
        Reject("record Pass{int size;} int main(){return 0;}");
        Reject("int Make(int n){return n;} int main(){return 0;}");
        Reject("int main(){return 0;} int Extra(int p){return 0");
        Reject("int main(){return 42;} int p(){return 0;}");

        foreach (string source in new[]
        {
            "int main(){return 42;}", "view Bad(view p){return p;}",
            "int Bad(){return Missing();}", "record Empty{int x;}",
            "record X{int x;} record Y{int x;} X Bad(){return Y(3);}"
        })
            Invalid(() => GiveModule.Create("Tickets", SyntaxTree.ParseText(source)));

        Invalid(() => GiveModule.Read(bytes, Pin(bytes).ToUpperInvariant()));
        Invalid(() => GiveModule.Read(bytes, Pin([1,2])));
        Invalid(() => GiveModule.Create("Bad.Name", SyntaxTree.ParseText(Library)));
        void Forge(Action<JsonNode> mutate)
        {
            var document = JsonNode.Parse(bytes)!;
            mutate(document);
            byte[] forged = Encoding.UTF8.GetBytes(document.ToJsonString());
            Invalid(() => GiveModule.Read(forged, Pin(forged)));
        }
        Forge(d => d["types"]![2]!["implements"] = new JsonArray());
        Forge(d => d["types"]![1]!["kind"] = "shape");
        Forge(d => d["types"]![2]!["fields"]![1]!["type"] = "int");
        Forge(d => d["exports"]![0]!["result"] = "Ticket");
        Forge(d => d["exports"]![1]!["parameters"]![0]!["type"] = "Ticket");
        Forge(d => d["source"] = Library.Replace("Pass Make", "Ticket Make"));
        Forge(d => d["schema"] = "give.module.v999");
        Forge(d => d["extra"] = true);
        foreach (var invalid in new[] { "[]", "{", "{\"name\":2,\"name\":1}", "null" })
        {
            byte[] data = Encoding.UTF8.GetBytes(invalid);
            Invalid(() => GiveModule.Read(data, Pin(data)));
        }
        var refined = GiveModule.Create("Refined", SyntaxTree.ParseText("""
            shape Sized { int size; }
            shape Positive extends Sized { requires Valid; }
            int Valid(int n) { return if(n<1){0}else{1}; }
            int Get(Positive p) { return p.size; }
            """)).Write();
        var shape = JsonNode.Parse(refined)!["types"]![1]!;
        if (shape["extends"]!.ToString() != "Sized" || shape["requires"]![0]!.ToString() != "Valid")
            throw new Exception("Missing refinement declaration.");
        var refinedModule = GiveModule.Read(refined, Pin(refined));
        var plan = refinedModule.Link(SyntaxTree.ParseText(
            "record P{int size;} int main(int n){return Get(P(n));}")).Plan().Scalar;
        if (plan == null || !plan.Body.Steps.Any(s => s.Activity.Name == "Require"))
            throw new Exception("Requirement lost at library boundary.");
        if (ScalarRunner.Run(plan, 42) is not 42 || ScalarRunner.RunChecked(plan, 42) is not 42 ||
            ScalarRunner.TryRun<int>(plan, 0) is not ScalarResult<int>.Failure { Kind: ScalarFailure.Contract })
            throw new Exception("Library and consumer disagree on refinement semantics.");
        try
        {
            ScalarRunner.RunChecked(plan, 0);
            throw new Exception("Reference evaluation bypassed a contract.");
        }
        catch (ContractException) { }
        Console.WriteLine("PASS Give module identity, structural and opt-in conversions, refinements, metadata pins");
    }

    private static void Invalid(Action call)
    {
        try { call(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected invalid module.");
    }
}
