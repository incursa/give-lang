// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class TypedBinderTests
{
    public static void Test()
    {
        ScalarsAndSymbols();
        ProfilesAndNames();
        TypeErrors();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static (BindResult Binding, SemanticModel Model) Bind(string text)
    {
        var tree = SyntaxTree.ParseText(text);
        Require(tree.Diagnostics.IsEmpty, $"Invalid binder fixture: {text}\n{string.Join(", ", tree.Diagnostics)}");
        var binding = Binder.Bind(tree.Root);
        var model = SemanticModel.Create(tree);
        Require(model.Diagnostics.SequenceEqual(binding.Diagnostics), $"Semantic diagnostics differ: {text}");
        return (binding, model);
    }

    private static Source Accept(BindResult binding) =>
        binding.Diagnostics.IsEmpty && binding.Source is { } source ? source :
            throw new InvalidOperationException($"Binding failed: {string.Join(", ", binding.Diagnostics)}");

    private static void Reject(string code, string marked)
    {
        int start = marked.IndexOf('[');
        int end = marked.IndexOf(']');
        var expected = new TextSpan(start, end - start - 1);
        var (binding, model) = Bind(marked.Remove(end, 1).Remove(start, 1));
        Require(binding.Source is null && binding.Diagnostics is [var error] && error.Code == code &&
            error.Span == expected && model.GetSymbolInfo(start) is null,
            $"Expected {code} at {marked}, got {string.Join(", ", binding.Diagnostics)}");
    }

    private static void ScalarsAndSymbols()
    {
        const string text = """
            /* 🌍 */ type OrderId(int);
            int main() {
                var raw = 7;
                par group { var order = OrderId(raw); }
                var first = Echo(order);
                var next = Echo(first);
                var result = Save(next);
                if route(result) { var log = write(order, result); }
                return result;
            }
            OrderId Echo(OrderId x) { return x; }
            serial int Save(OrderId input) {
                var number = value(input);
                var gate = check(number);
                var stored = write(audit, number);
                return stored;
            }
            """;
        var (binding, model) = Bind(text);
        var functions = Accept(binding).Functions;
        var main = functions[0];
        Require(!main.Serial && !functions[1].Serial && functions[2].Serial, "Serial modifier leaked");
        Require(main.Body[1] is { Op: "par", Body: [{ Op: "copy", Args: ["raw"], Resource: null }] }
            && main.Body[2] is { Op: "call", Function: "Echo", Args: ["order"] }
            && main.Body[3] is { Op: "call", Function: "Echo", Args: ["first.result"] }
            && main.Body[4] is { Op: "call", Function: "Save", Args: ["next.result"] }
            && main.Body[5] is { Args: ["result.result"], Body: [{ Resource: "order", Args: ["result.result"] }] },
            "Lost scalar alias or changed resource identity");
        Require(main.Returns.Single() is { Key: "result", Value: "result.result" } &&
            functions[1].Returns["result"] == "x" && functions[2].Returns["result"] == "stored" &&
            functions[2].Body is [{ Op: "copy", Args: ["input"] }, { Op: "check" }, { Op: "write" }],
            "Incorrect typed returns or extra steps in a serial function");

        void Location(string path, string spelling)
        {
            var span = binding.Locations[path];
            Require(text[span.Start..span.End] == spelling, $"Incorrect location for {path}");
        }
        Location("/functions/0/body/1/body/0/op", "OrderId");
        Location("/functions/0/body/2/function", "Echo");
        Location("/functions/0/body/3/args/0", "first");
        Location("/functions/0/returns/result", "result");
        Location("/functions/2/serial", "serial");
        Location("/functions/2/body/0/op", "value");

        var type = new SymbolInfo("OrderId", SymbolKind.Type, new(text.IndexOf("OrderId", StringComparison.Ordinal), 7));
        foreach (var token in model.SyntaxTree.Tokens.Where(t => t.Text == "OrderId"))
            Require(model.GetSymbolInfo(token.Span.End - 1) == type, $"Wrong type definition at {token.Span}");
        Require(model.GetSymbolInfo(text.IndexOf("Echo", StringComparison.Ordinal)) is
            { Kind: SymbolKind.Function, Definition: var definition } &&
            definition.Start == text.LastIndexOf("Echo", StringComparison.Ordinal), "Missing forward callee");
        Require(model.GetSymbolInfo(text.IndexOf("first)", StringComparison.Ordinal))?.Kind == SymbolKind.Local &&
            model.GetSymbolInfo(text.IndexOf("order,", StringComparison.Ordinal)) is null &&
            model.GetSymbolInfo(text.IndexOf("int", StringComparison.Ordinal)) is null &&
            model.GetSymbolInfo(text.IndexOf("value", StringComparison.Ordinal)) is null,
            "Invented a definition for a resource or intrinsic, or lost a local");
    }

    private static void ProfilesAndNames()
    {
        var legacy = Accept(Bind("""
            serial fn main() { let value=1; let p=call read(value); return {z=p.x}; }
            fn read(value) { return {x=value}; }
            """).Binding);
        Require(legacy.Functions[0].Serial && !legacy.Functions[1].Serial &&
            legacy.Functions[0].Returns["z"] == "p.x", "Changed legacy port or serial semantics");
        const string main = "int main(){var n=1; return n;} ";
        Accept(Bind(main + "int Id(int value){return value;}").Binding);
        Accept(Bind("fn main(){let type=1; let var=check(type); return {type=var};}").Binding);
        foreach (string name in new[] { "type", "var" })
        {
            Reject("MS3034", $"type [{name}](int); " + main);
            Reject("MS3034", $"type [{name}](int); serial " + main);
        }
        Reject("MS3030", main + "fn [legacy]() {return {};}");
        Reject("MS3030", "fn main(){return {};} [int] Id(int x){return x;}");
        Reject("MS3030", "type Id(int); fn [main](){return {};}");
        Reject("MS3031", "type A(int); type [A](int); " + main);
        Reject("MS3032", "type A(int); type B([A]); " + main);
        Reject("MS3033", main + "[Missing] Id(int n){return n;}");
        Reject("MS3033", main + "int Id([Missing] n){return n;}");
        Reject("MS3034", "type Id(int); " + main + "int [Id](int n){return n;}");
        foreach (string name in new[] { "int", "read", "write", "add", "check", "fail", "opaque", "value" })
        {
            Reject("MS3034", $"type [{name}](int); " + main);
            Reject("MS3034", main + $"int [{name}](int n){{return n;}}");
        }
        Reject("MS3035", "type Id(int); int main(){var [Id]=0; return Id;}");
        Reject("MS3035", main + "int Id(int [main]){return main;}");
        Reject("MS3035", main + "int F(int check){var y=[check](check); return y;}");
        Reject("MS3006", main + "int F(int n){if b(n){var [n]=1;} return n;}");
        Reject("MS3015", main + "int F(int x){var r=[F](x); return r;}");
        Reject("MS3011", "int main(){var x=[copy](); return x;}");
        Reject("MS3022", "int main(){var n=check([x]); var x=1; return n;}");
        Reject("MS3023", "int main(){var n=1; if b(n){var x=2;} return [x];}");
    }

    private static void TypeErrors()
    {
        const string types = "type OrderId(int); type CustomerId(int); ";
        const string open = types + "int main(){var raw=1; var o=OrderId(raw); var c=CustomerId(raw); ";
        const string echo = "OrderId Echo(OrderId x){return x;}";
        Reject("MS3040", open + "var y=Echo([c]); return raw;}" + echo);
        Reject("MS3040", open + "var y=Select(c,[c]); return raw;} OrderId Select(CustomerId a,OrderId b){return b;}");
        Reject("MS3040", open + "var y=Echo(o); var z=check([y]); return raw;}" + echo);
        Reject("MS3040", open + "var y=Echo([raw]); return raw;}" + echo);
        Reject("MS3040", open + "var y=Echo(o); return [y];}" + echo);
        Reject("MS3040", open + "return raw;} OrderId F(CustomerId x){return [x];}");
        Reject("MS3040", open + "return raw;} OrderId F(int x){return [x];}");
        Reject("MS3040", open + "if route([o]){} return raw;}");
        Reject("MS3040", open + "var y=OrderId([o]); return raw;}");
        Reject("MS3040", open + "var y=CustomerId([o]); return raw;}");
        foreach (string expression in new[] { "check([o])", "add(raw,[o])", "opaque([o])", "write(audit,[o])" })
            Reject("MS3040", open + "var y=" + expression + "; return raw;}");
        Reject("MS3041", open + "var y=value([raw]); return raw;}");
        Reject("MS3042", open + "var y=Echo(o); return y.[result];}" + echo);
        Reject("MS3013", open + "var y=[OrderId](); return raw;}");
        Reject("MS3013", open + "var y=[value](o,c); return raw;}");
        Reject("MS3013", open + "var y=[Echo](o,o); return raw;}" + echo);
        Reject("MS3014", open + "var y=read(o.[field]); return raw;}");
    }
}
