# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Test structural forwarding in the isolated language lab, including unused generic bodies."""
from pathlib import Path
from tempfile import TemporaryDirectory

from check import LAB, MAX, MIN, lab, require, run, sample, serve, trial


def main():
    for project in ("LanguageLab", "Library", "ModelLanguage/Tool", "RequestHost"):
        run("dotnet", "build", LAB.parent / project, "-c", "Release", "-nr:false", "-v:q",
            "-m:2", "-p:NuGetAudit=false")
    with TemporaryDirectory() as tmp:
        folder = Path(tmp)
        path, evidence = trial(folder, "Forward", sample("Forward"), sample("Pricing"))
        observed = {(b["receiver"], b["resolution"]) for b in evidence
                    if b.get("property") == "Total" and b["constraint"] == "Pricing.HasTotal"}
        require(observed == {("Pricing.Line", "getter"), ("Pricing.Fee", "stored"),
                             ("Pricing.Estimate", "stored")}, observed)
        calls = {(b["argument"], b["inferred"]) for b in evidence if b.get("function") == "Pricing.Preview"}
        require(calls == {("Pricing.Line", True), ("Pricing.Line", False),
                          ("Pricing.Fee", True), ("Pricing.Estimate", True)}, calls)
        rows = []
        for n in (MIN, -1, 0, 1, 3, MAX // 125, MAX // 125 + 1, MAX):
            amount = "Contract" if n < 0 else "Overflow" if n * 125 > MAX else n * 125
            rows.extend([("Invoice", [n], amount), ("Display", [n], amount),
                         ("Charge", [n], "Contract" if n < 0 else n), ("EstimateOnly", [n], n)])
        serve("Forward", path, rows)

        # No use site can supply a missing proof. Check even uninstantiated code.
        edits = [
            ("LAB210", "Pricing.Priced", "string F<T>(T x) where T : HasTotal { return Describe(x); }"),
            ("LAB210", "Pricing.Priced", "interface Other { int Total { get; } } "
             "string F<T>(T x) where T : Other { return Describe(x); }"),
            ("LAB210", "Pricing.HasTotal", "int F<T>(T x) { return Preview(x); }"),
            ("LAB211", "int Total", "shape Other { int Quantity { get; } } "
             "int F<T>(T x) where T : Other { return Preview(x); }"),
            ("LAB211", "int Total", "shape Other { long Total { get; } } "
             "int F<T>(T x) where T : Other { return Preview(x); }"),
            ("LAB211", "Quantity", "shape Both { int Total { get; } int Quantity { get; } } "
             "int G<T>(T x) where T : Both { return x.Total; } "
             "int F<T>(T x) where T : Priced { return G(x); }"),
            ("LAB211", "Value", "shape A { Box<Line> Value { get; } } shape B { Box<Fee> Value { get; } } "
             "int G<T>(T x) where T : A { return 1; } int F<T>(T x) where T : B { return G(x); }"),
        ]
        invalid = folder / "Invalid.gvx"
        for code, reason, source in edits:
            invalid.write_text("namespace Invalid; import Pricing;\npublic int Run() { return 0; }\n" +
                               source, encoding="utf-8")
            error = lab("check", "Invalid", invalid, sample("Pricing"), reject=code)
            require("Invalid.gvx(3," in error and reason in error.splitlines()[0], error)
        print(f"PASS stored and computed properties, inferred and explicit arguments, {len(edits)} rejected bodies")


if __name__ == "__main__":
    main()
