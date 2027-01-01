// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class BinderTests
{
    public static void Test()
    {
        CheckSourceAndLocations();
        CheckDiagnostics();
        CheckCalls();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static BindResult Bind(string text)
    {
        var lex = Lexer.Lex(text);
        var parse = Parser.Parse(lex);
        Require(lex.Diagnostics.IsEmpty && parse.Diagnostics.IsEmpty, $"Invalid binder fixture: {text}");
        return Binder.Bind(parse.Root);
    }

    private static Source Accept(BindResult result) =>
        result.Diagnostics.IsEmpty && result.Source is { } source ? source :
            throw new InvalidOperationException($"Binding failed: {string.Join(", ", result.Diagnostics)}");

    // Brackets mark the exact token or insertion point. They do not reach the lexer.
    private static void Reject(string code, string marked)
    {
        int start = marked.IndexOf('[');
        int end = marked.IndexOf(']');
        var expected = new TextSpan(start, end - start - 1);
        var result = Bind(marked.Remove(end, 1).Remove(start, 1));
        Require(result.Source is null && result.Diagnostics.Length == 1 &&
            result.Diagnostics[0].Code == code && result.Diagnostics[0].Span == expected,
            $"Expected {code} at {marked}, got {string.Join(", ", result.Diagnostics)}");
    }

    private static void CheckSourceAndLocations()
    {
        const string text = """
            /* 🌿 */ fn main() {
                let read = - /* sign */ 2147483648;
                par p {
                    let delay = read(db);
                    serial s { let pair = call read(read, delay); }
                }
                if route (pair.late) { let gate = check(pair.early); }
                else { par alt { let save = write(read, pair.early); } }
                if empty (read) {} else {}
                if absent (read) {}
                return { z = pair.early, a = pair.late };
            }
            fn read(x, X) {
                let max = 002147483647;
                let twice = add(x, x);
                let log = opaque(twice);
                let error = fail();
                return { late = X, early = twice };
            }
            """;
        var result = Bind(text);
        var source = Accept(result);
        var main = source.Functions[0];
        var helper = source.Functions[1];
        Require(main.Name == "main" && helper.Name == "read" && helper.Parameters.SequenceEqual(["x", "X"]),
            "Function order, parameter order or case changed");
        Require(main.Returns.Keys.SequenceEqual(["z", "a"]) && main.Returns.Values.SequenceEqual(["pair.early", "pair.late"])
            && helper.Returns.Keys.SequenceEqual(["late", "early"]) && helper.Returns["late"] == "X",
            "Result aliases or declaration order changed");
        Require(main.Body[0] is { Op: "const", Value: int.MinValue } &&
            helper.Body is [{ Value: int.MaxValue }, { Op: "add", Args: ["x", "x"] },
                { Op: "opaque", Args: ["twice"], Resource: null }, { Op: "fail", Args: null }],
            "Constants or primitive inputs changed");
        Require(main.Body[1] is { Op: "par", Body: [
            { Op: "read", Resource: "db", Args: null },
            { Op: "serial", Body: [{ Id: "pair", Op: "call", Function: "read", Args: ["read", "delay"], Resource: null }] }] },
            "Contextual builtin, nested region, or call changed");
        Require(main.Body[2] is { Op: "if", Args: ["pair.late"], Body: [{ Op: "check", Args: ["pair.early"] }],
            Else: [{ Body: [{ Op: "write", Resource: "read", Args: ["pair.early"] }] }] }
            && main.Body[3].Else is [] && main.Body[4].Else is null, "Condition or arm presence changed");

        void Location(string path, string expected)
        {
            var span = result.Locations[path];
            Require(text[span.Start..span.End] == expected, $"Wrong span for {path}");
        }
        Location("/functions/0", text[text.IndexOf("fn main", StringComparison.Ordinal)..text.IndexOf("fn read", StringComparison.Ordinal)].TrimEnd());
        Location("/functions/1/parameters/1", "X");
        Location("/functions/0/body/0/value", "- /* sign */ 2147483648");
        Location("/functions/0/body/1/body/1/body/0", "let pair = call read(read, delay);");
        Location("/functions/0/body/2/else/0/body/0", "let save = write(read, pair.early);");
        Location("/functions/0/body/2/else/0/body/0/args/0", "pair.early");
        Location("/functions/0/body/2/else/0/body/0/resource", "read");
        Location("/functions/0/returns/z", "pair.early");
    }

    private static void CheckDiagnostics()
    {
        const string main = "fn main() { return {}; } ";
        Reject("MS3001", main + "fn [main]() { return {}; }");
        Reject("MS3002", "fn main() { let x=1; return {p=x,[p]=x}; }");
        Reject("MS3003", "[]fn Main() { return {}; }");
        Reject("MS3004", "fn main([x]) { return {}; }");
        Reject("MS3005", main + "fn f(x,[x]) { return {}; }");
        Reject("MS3006", main + "fn f(x) { serial s { let [x]=1; } return {}; }");
        Reject("MS3006", "fn main() { let a=1; if b(a) { let x=1; } else { par [x] {} } return {}; }");
        Reject("MS3010", "fn main() { let x=call [read](); return {a=x.y}; }");
        Reject("MS3011", "fn main() { let x=[copy](); return {}; }");
        Reject("MS3012", "fn main() { let x=[f](); return {r=x.p}; } fn f() { let y=1; return {p=y}; }");
        Reject("MS3013", "fn main() { let x=call [f](); return {}; } fn f(x) { return {}; }");
        foreach (string call in new[] { "[read]()", "[write](db)", "[add]()", "[opaque]()", "[check]()", "[fail](x)" })
            Reject("MS3013", $"fn main() {{ let x=0; let y={call}; return {{}}; }}");
        Reject("MS3014", "fn main() { let x=read(db.[port]); return {}; }");
        Reject("MS3014", "fn main() { let x=1; let y=write(x.[key],x); return {}; }");
        Reject("MS3016", "fn main() { let x=[2147483648]; return {}; }");
        Reject("MS3016", "fn main() { let x=- /* 🌿 */ [2147483649]; return {}; }");
        Reject("MS3016", "fn main() { let x=[" + new string('9', 4096) + "]; return {}; }");
        Reject("MS3020", main + "fn unused() { let x=0; if b(x) { let z=write(db,[bad]); } return {}; }");
        Reject("MS3020", "fn main() { let x=1; return {y=x,z=[y]}; }");
        Reject("MS3021", "fn main() { serial s {} return {x=[s]}; }");
        Reject("MS3022", "fn main() { let y=check([later]); par p {let later=1;} return {}; }");
        Reject("MS3022", "fn main() { let x=check([x]); return {}; }");
        Reject("MS3023", "fn main() { let x=1; if b(x) { par p { let a=1; } } else { let y=check([a]); } return {}; }");
        Reject("MS3023", "fn main() { let x=1; if b(x) { let y=check([a]); } else { let a=1; } return {}; }");
        Reject("MS3023", "fn main() { let x=1; if b(x) {} else { let a=1; } return {y=[a]}; }");
        const string helper = "fn f(x) { return {out=x}; }";
        Reject("MS3024", "fn main() { let x=call f(); return {r=[x]}; } fn f() { return {}; }");
        Reject("MS3024", "fn main() { let x=1; let y=call f(x); return {r=[y]}; }" + helper);
        Reject("MS3025", "fn main() { let x=1; let y=call f(x); return {r=y.[Out]}; }" + helper);
        Reject("MS3026", main + "fn f(x) { return {y=x.[field]}; }");

        var errors = Bind("fn main() { let x=add(bad,x); let x=0; return {r=no,r=x}; }");
        Require(errors.Source is null && errors.Diagnostics.Select(d => d.Code)
            .SequenceEqual(["MS3020", "MS3022", "MS3006", "MS3020", "MS3002"]),
            "Independent errors should survive all passes in source order");
    }

    private static void CheckCalls()
    {
        Reject("MS3015", "fn main() { let x=call [main](); return {}; }");
        Reject("MS3015", """
            fn main() { return {}; }
            fn a() { let b1=call b(); return {}; }
            fn b() { let x=0; if branch(x) {} else { let a1=call [a](); } return {}; }
            """);
        Accept(Bind("""
            fn main() {
                let x=1;
                if outer(x) {
                    serial s { let y=call f(x); }
                    if inner(y.ok) { let z=check(y.ok); } else { let w=add(x,y.ok); }
                    let t=add(y.ok,x);
                }
                return {x=x};
            }
            fn f(a) { return {ok=a}; }
            """));
        Accept(Bind("""
            fn main() { let x=call a(); let y=call b(); return {u=x.port,v=y.port}; }
            fn a() { let y=call b(); return {port=y.port}; }
            fn b() { let x=1; return {port=x}; }
            """));
    }
}
