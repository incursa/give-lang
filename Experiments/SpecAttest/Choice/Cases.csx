// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

internal sealed record Attempt(string Id, string Resource, string Op, int? Value, string? Error);
internal sealed record Failure(string Id, string Error);
internal sealed record Expected(Dictionary<string,int> Values, Attempt[] Effects, Failure[] Failures, Dictionary<string,int> World);
internal sealed record Probe(int Rule, string Name, string Text, Expected? Observation,
    string Command = "run", string? Argument = null, string? Frame = null, string? State = null)
{
    public const string Read = "main/second";
    private const string Check = "main/answer/validated";
    private static readonly Attempt Zero = new(Read, "remote", "read", 0, null);
    private static readonly Attempt Fault = new(Read, "remote", "read", null, "injected");
    private static readonly Failure Upstream = new(Read, "injected");

    public static Expected Result(int? n, Attempt[]? attempts = null, Failure[]? failures = null) =>
        new(n.HasValue ? new() { ["result"] = n.Value } : [], attempts ?? [], failures ?? [], []);

    private static string Sample(int number) => $$"""
        int main(){var number={{number}};var second=read(remote);var answer=Decide(number,second);return answer;}
        int Decide(int number,int second){if (number < 10) { return 1; } else { var validated=check(second); return validated; } }
        """;

    public static IEnumerable<Probe> Cases()
    {
        foreach (var n in new[] { 1, 9, 10, 11 })
        {
            bool early = n is 1 or 9;
            yield return new(1, $"threshold-{n}", Sample(n),
                early ? Result(1, [Zero]) : Result(null, [Zero], [new(Check, "validation")]),
                Frame: Check, State: early ? "skipped" : "failed");
            yield return new(2, $"held-{n}", Sample(n), Result(early ? 1 : null), "pause", Read);
            yield return new(3, $"failed-{n}", Sample(n), Result(early ? 1 : null, [Fault], [Upstream]),
                "run", Read, Check, early ? "skipped" : "blocked");
        }

        foreach (var (a, b, answer) in new[] { (int.MinValue, int.MaxValue, 1), (int.MaxValue, int.MinValue, 0), (-1, -1, 0) })
        {
            string source = JsonSerializer.Serialize(new { functions = new[] { new {
                name = "main", parameters = Array.Empty<string>(), body = new object[] {
                    new { id = "a", op = "const", value = a }, new { id = "b", op = "const", value = b },
                    new { id = "cmp", op = "less", args = new[] { "a", "b" } }
                }, returns = new { result = "cmp" }
            } } });
            yield return new(1, $"less-{answer}-{(a < 0 ? "negative" : "positive")}", source, Result(answer));
        }

        // The other operand is a direct producer here, not a skipped check.
        const string forward = """
            int main(){var flag=-1;var second=read(remote);if (flag) {return flag;} else {return second;}}
            """;
        yield return new(2, "held-forward", forward, Result(-1), "pause", Read);
        yield return new(2, "held-else-forward",
            forward.Replace("flag=-1", "flag=0").Replace("return flag;} else {return second;", "return second;} else {return flag;"),
            Result(0), "pause", Read);
        yield return new(3, "failed-forward", forward, Result(-1, [Fault], [Upstream]), "run", Read);

        string serial = "serial " + Sample(1);
        yield return new(4, "serial-held", serial, Result(null), "pause", Read);
        yield return new(4, "serial-failed", serial, Result(null, [Fault], [Upstream]), "run", Read);
        yield return new(4, "serial-released", serial, Result(1, [Zero]));
        yield return new(4, "selected-work-failed", """
            serial int main(){var flag=1;var answer=Pick(flag);var saved=write(log,answer);return answer;}
            int Pick(int flag){if (flag) {var zero=0;var bad=check(zero);return flag;} else {return flag;}}
            """, Result(1, [], [new("main/answer/bad", "validation")]), Frame: "main/saved", State: "blocked");

        foreach (bool yes in new[] { true, false })
        {
            string taken = yes ? "yes" : "no", dormant = yes ? "no" : "yes";
            string source = $$"""
                int main(){var flag={{(yes ? -1 : 0)}};var n=7;
                    if (flag) {var yes=write(left,n);return yes;}
                    else {var no=write(right,n);return no;} }
                """;
            string resource = yes ? "left" : "right";
            var expected = Result(7, [new($"main/{taken}", resource, "write", 7, null)]);
            expected.World.Add(resource, 7);
            yield return new(5, $"guard-{taken}", source, expected, "run", $"main/{dormant}", $"main/{dormant}", "skipped");
        }
        yield return new(5, "failed-condition", """
            int main(){var second=read(remote);var n=7;
                if (second) {var yes=write(left,n);return yes;}
                else {var no=write(right,n);return no;}}
            """, Result(null, [Fault], [Upstream]), "run", Read);

        const string choice = """
            {"functions":[{"name":"main","parameters":[],"body":[
              {"id":"flag","op":"const","value":1},
              {"id":"pick","op":"choose","args":["flag","first","other"],
               "body":[{"id":"first","op":"const","value":7}],
               "else":[{"id":"other","op":"const","value":9}]}
            ],"returns":{"result":"pick"}}]}
            """;
        yield return new(6, "valid-scopes", choice, Result(7));
        yield return new(6, "invalid-dormant", choice.Replace("\"first\",\"other\"", "\"first\",\"first\""), null, "check");
        yield return new(6, "invalid-then", choice.Replace("\"first\",\"other\"", "\"other\",\"other\""), null, "check");
        yield return new(6, "escaped-local", choice.Replace("\"result\":\"pick\"", "\"result\":\"first\""), null, "check");
        yield return new(7, "select-layout", choice, null, "compile");
        const string nested = """
            {"functions":[{"name":"main","parameters":[],"body":[
              {"id":"outer","op":"const","value":0},
              {"id":"flag","op":"const","value":1},
              {"id":"region","op":"if","args":["outer"],"body":[
                {"id":"pick","op":"choose","args":["flag","flag","outer"],"body":[],"else":[]},
                {"id":"save","op":"write","args":["pick"],"resource":"log"}
              ]}
            ],"returns":{"result":"outer"}}]}
            """;
        yield return new(7, "outer-prefix", nested, null, "compile");
        yield return new(5, "outer-disabled", nested, Result(0), Frame: "main/region/save", State: "skipped");
    }
}
