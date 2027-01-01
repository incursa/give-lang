# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run the generic collection design exercise. This lab uses the proposed .gvx surface."""
from itertools import product
from pathlib import Path
from tempfile import TemporaryDirectory

from check import LAB, MAX, MIN, lab, require, run, sample, serve, trial


def cases():
    inputs = (MIN, -1, 0, 1, 2, 3, (MAX-50)//125, (MAX-50)//125+1, MAX//125+1, MAX-50, MAX-49, MAX)
    for n in inputs:
        for name, multiplier in (("Cost", 125), ("Fees", 1)):
            total = n * multiplier + 50
            yield name, [n], "Contract" if n < 0 else "Overflow" if total > MAX else total
        yield "Pick", [n], 0 if n == 0 else "DivisionByZero" if n == 1 else 99
        yield "Name", [n], {0: "Ada", 1: "Lin"}.get(n, "Guest")
        yield "Fallback", [n], {0: 7, 1: 11}.get(n, "DivisionByZero")
        yield "CountOnly", [n], 2
    for row, col in product(inputs, repeat=2):
        value = 10 * (2 * row + col + 1) if 0 <= row <= 1 and 0 <= col <= 1 else -1
        yield "Grid", [row, col], value


def main():
    for project in ("LanguageLab", "Library", "ModelLanguage/Tool", "RequestHost"):
        run("dotnet", "build", LAB.parent / project, "-c", "Release", "-nr:false", "-v:q",
            "-m:2", "-p:NuGetAudit=false")
    changes = [
        ("Fee(cents), Fee(50)", "Estimate(cents), Estimate(50)", "LAB210"),
        ("Fee(cents), Fee(50)", "Fee(cents), Line(1, 50)", "LAB235"),
        ("items.First.Total", "items.First.Quantity", "LAB230"),
        ("AtOr<int>", "AtOr<long>", "LAB221"),
        ('index, "Guest"', "index, 42", "LAB235"),
    ]
    with TemporaryDirectory() as tmp:
        folder = Path(tmp)
        cart = sample("Cart")
        libraries = sample("Pairs"), sample("Pricing")
        package, _ = trial(folder, "Cart", cart, *libraries, literals=True)
        rows = list(cases())
        serve("Cart", package, rows)
        source = cart.read_text(encoding="utf-8")
        for before, after, diagnostic in changes:
            require(source.count(before) == 1, before)
            edited = folder / "Edit.gvx"
            edited.write_text(source.replace(before, after), encoding="utf-8")
            message = lab("plan", "Cart", edited, *libraries, reject=diagnostic)
            require("Edit.gvx(" in message and after in message, message)
        print(f"PASS {len(rows)} requests per mode, all file orders, model round trip, {len(changes)} bad edits")


if __name__ == "__main__":
    main()
