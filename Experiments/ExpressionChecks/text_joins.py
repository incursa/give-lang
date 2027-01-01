# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Invariant text plus int has the same executable model as explicit FormatInt."""
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import compile_give
from indexing import LIBRARY, check, run, source
from primitives import RUNNER, call, rejected

LIMITS = (-2147483648, -17, -1, 0, 1, 17, 2147483647)


def suite(folder):
    checked = 0

    def compare(name, expression, explicit, expected):
        nonlocal checked

        def program(term):
            return source(folder, name, 'namespace Demo; public string main(int n){return ' + term + ';}')

        for scalar in (True, False):
            cmd = "project-plan" if scalar else "package"
            original = compile_give(cmd, program(explicit))
            target = program(expression)
            check(compile_give(cmd, target) == original, (name, cmd, "different wire"))
            # Explicit requests for historical source modes stay strict.
            for prior in (["--legacy-text"], ["--rebuild-original"]) if scalar else (["--legacy-text"],):
                rejected("dotnet", LIBRARY, cmd, *prior, target)
            output = folder / f"{name}-{cmd}.json"
            output.write_bytes(original)
            rows = []
            for n in LIMITS:
                result = expected(n)
                failure = result if result in ("Overflow", "DivisionByZero") else None
                rows.append(("Demo.main", [str(n)], None if failure else result, failure))
            call(output, rows, scalar=scalar)
            checked += 2 * len(rows)

    compare("One", '"n=" + n', '"n=" + FormatInt(n)', lambda n: f"n={n}")
    compare("Two", '"n=" + n + 2', '"n=" + FormatInt(n) + FormatInt(2)', lambda n: f"n={n}2")
    compare("Group", '"n=" + (n+2)', '"n=" + FormatInt(n+2)',
            lambda n: "Overflow" if n > 2147483645 else f"n={n+2}")
    compare("Math", '"n=" + n*2', '"n=" + FormatInt(n*2)',
            lambda n: "Overflow" if not -2147483648 <= n*2 <= 2147483647 else f"n={n*2}")
    compare("Failure", '"n=" + (34/n)', '"n=" + FormatInt(34/n)',
            lambda n: "DivisionByZero" if not n else f"n={int(34/n)}")
    compare("Branch", 'if(n==0){"empty"}else{"n=" + (34/n)}',
            'if(n==0){"empty"}else{"n=" + FormatInt(34/n)}',
            lambda n: "empty" if not n else f"n={int(34/n)}")
    compare("Unicode", '"🪁" + n + \'🦋\'', '"🪁" + FormatInt(n) + \'🦋\'', lambda n: f"🪁{n}🦋")

    for i, expression in enumerate(('n + "x"', '"x" + true', '"x" + (long)n', '"x" + (byte)7',
                                    '"x" + int[]()', '"x" + Box(n)', 'n')):
        path = source(folder, "Bad"+str(i), 'namespace Demo; private record Box{int n;} '
                     'public string main(int n){return '+expression+';}')
        for cmd in ("project-plan", "package"):
            rejected("dotnet", LIBRARY, cmd, path)

    header = "namespace Lesson; import Give.Console; public serial int main(){"
    tail = "Console.WriteLine(Console.Read());return 0;}"
    explicit = source(folder, "Ordered", header+'Console.Write("A="+FormatInt(Console.Read()));'+tail)
    baseline = compile_give("project-plan", explicit)
    short = source(folder, "Ordered", header+'Console.Write("A="+Console.Read());'+tail)
    check(compile_give("project-plan", short) == baseline, "read order or duplication")
    model = folder / "ordered.json"
    model.write_bytes(baseline)
    check(run("dotnet", RUNNER, model, "-", data=b"AZ") == b"A=6590\n", "ordered reads")
    print(f"PASS {checked} checked and guided text results or faults, grouping, guards and two ordered reads")
    print("PASS text + int and explicit FormatInt emit identical executable bytes")


if __name__ == "__main__":
    with TemporaryDirectory() as temporary:
        suite(Path(temporary))
