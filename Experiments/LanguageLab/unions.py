# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check private, generic discriminated unions on both Give service runners."""
from pathlib import Path
from tempfile import TemporaryDirectory

from check import LAB, MAX, VALUES, lab, require, run, sample, serve, trial


def checkout(folder):
    files = sample("Checkout"), sample("Payments")
    path, bindings = trial(folder, "Checkout", *files, literals=True)
    rows = []
    for n in VALUES:
        receipt = "Receipt A17" if n == 0 else "Declined: expired" if n < 0 else f"Retry in {n}s"
        rows += [("Receipt", [n], receipt), ("Quantity", [n], n if n >= 0 else -(12 // -n)),
                 ("HasValue", [n], True)]
    serve("Checkout", path, rows)
    roles = {(b["constructor"], b["role"]) for b in bindings if "role" in b}
    for name in ("Accepted", "Pending", "Declined"):
        for role in ("constructor", "pattern"):
            require(("Payments.PaymentResult." + name, role) in roles, roles)
    lowered = lab("v3", "Checkout", *files).decode()
    require(lowered.count("_Decide(v_status)") == 1, lowered)
    # Adding a case must flag previously exhaustive consumers at the switch.
    source = files[1].read_text().replace("Pending(long retryAfter);", "Pending(long retryAfter);\n    Refunded();")
    changed = folder / "Extra.gvx"
    changed.write_text(source)
    error = lab("check", "Checkout", files[0], changed, reject="LAB255")
    require("Checkout.gvx" in error and "Missing cases: Refunded" in error, error)


def orders(folder):
    path, _ = trial(folder, "Orders", sample("OrderCases"), sample("Payments"), sample("Pricing"))
    rows = []
    for n in (*VALUES, MAX // 125, MAX // 125 + 1):
        rows += [("Original", [n], 5 if n < 0 else n),
                 ("Total", [n], 0 if n < 0 else "Overflow" if n * 125 > MAX else n * 125),
                 ("Nested", [n], -1 if n < 0 else -2 if n == 0 else n)]
    serve("Orders", path, rows)


def demand(folder):
    source = folder / "Demand.gvx"
    source.write_text("""namespace Demand;
import Payments;
union Single { One(int value); }
Single Choose(int n) {
    return if (1 / n == 1) { Single.One(1) } else { Single.One(2) };
}
public int SingleCase(int n) {
    return Choose(n) switch { One(v) => 7 };
}
public int Active(int n) {
    return Option.Some(1 / n) switch { Some(v) => v, None() => 1 / 0 };
}
public int Order(int n) {
    return Option.Some(n) switch { None() => 1 / 0, Some(v) => v };
}
public int Reuse(int n) {
    return Decide(n) switch { Accepted(value) => 1, Declined(value) => 2, Pending(value) => 3 };
}
public int Outer(int n) {
    return if (n == 0) { 99 } else { Choose(n) switch { One(v) => v } };
}
public long Widened(int n) {
    return Decide(n) switch { Accepted(x) => 1, Declined(y) => -1, Pending(z) => z };
}
""")
    path, _ = trial(folder, "Demand", source, sample("Payments"), literals=True)
    rows = []
    for n in VALUES:
        rows += [("SingleCase", [n], "DivisionByZero" if n == 0 else 7),
                 ("Active", [n], "DivisionByZero" if n == 0 else int(1 / n)),
                 ("Order", [n], n), ("Reuse", [n], 1 if n == 0 else 2 if n < 0 else 3),
                 ("Outer", [n], 99 if n == 0 else 1 if n == 1 else 2),
                 ("Widened", [n], -1 if n < 0 else n or 1)]
    serve("Demand", path, rows)


def wide(folder):
    # Each value is constructed by a different case. Reverse the arm order
    # so an implementation that relies on source order fails visibly.
    unit = folder / "Wide.gvx"
    names = range(32)
    definition = "union Menu { " + " ".join(f"C{i}();" for i in names) + " }"
    arms = ", ".join(f"C{i}() => {i}" for i in reversed(names))
    use = "int Name(Menu m) { return m switch { " + arms + " }; }"
    entries = [f"public int Check{i}() {{ return Name(Menu.C{i}()); }}" for i in names]
    unit.write_text("\n".join(["namespace Wide;", definition, use, *entries]))
    path, _ = trial(folder, "Wide", unit)
    serve("Wide", path, [(f"Check{i}", [], i) for i in names])


def rejections(folder):
    bad = [
        ("LAB250", "union A { }"),
        ("LAB250", "union A { Ok(); Ok(int n); }"),
        ("LAB250", "union A { Ok(int n, bool n); }"),
        ("LAB207", "record Hidden { public int X { get; init; } } public union A { Ok(Hidden x); }"),
        ("LAB300", "union A { Ok(A a); }"),
        ("LAB300", "union A { Ok(Option<A> a); }"),
        ("LAB251", "PaymentResult F() { return PaymentResult.Created(); }"),
        ("LAB221", 'PaymentResult F() { return PaymentResult.Pending("not a number"); }'),
        ("LAB234", "PaymentResult F() { return PaymentResult.Pending(); }"),
        ("LAB235", "Option<int> F() { return Option.None(); }"),
        ("LAB221", "Option<int> F() { return Option.Some(true); }"),
        ("LAB231", "int F(PaymentResult p) { return p.tag; }"),
        ("LAB231", "int F(Option<int> p) { return p.arm0item0; }"),
        ("LAB252", "int F(int p) { return p switch { None() => 1 }; }"),
        ("LAB255", "int F(Option<int> p) { return p switch { Some(x) => x }; }"),
        ("LAB255", "int F(Option<int> p) { return p switch { }; }"),
        ("LAB253", "int F(Option<int> p) { return p switch { Some(x) => x, Some(y) => y }; }"),
        ("LAB251", "int F(Option<int> p) { return p switch { Accepted(x) => 0 }; }"),
        ("LAB254", "int F(Option<int> p) { return p switch { Some() => 0, None() => 1 }; }"),
        ("LAB201", "int F(Option<int> p) { return p switch { Some(p) => 0, None() => 1 }; }"),
        ("LAB223", "int F(Option<int> p) { return p switch { Some(x) => x, None() => x }; }"),
        ("LAB223", "int F(Option<int> p) { var a = p switch { Some(x) => x, None() => 0 }; return x; }"),
        ("LAB221", "int F() { return Option.Some(3) switch { Some(x) => x, None() => false }; }"),
        ("LAB221", "union Other { None(); } Option<int> F() { return Other.None(); }"),
        ("LAB100", "int F(Option<int> p) { return p switch { Some(a) = > a }; }"),
    ]
    source = folder / "Invalid.gvx"
    for code, content in bad:
        source.write_text("namespace Invalid; import Payments;\npublic int Run() { return 0; }\n" + content)
        error = lab("check", "Invalid", source, sample("Payments"), reject=code)
        require("Invalid.gvx(3," in error, error)
    print(f"PASS {len(bad)} rejected programs and new-case diagnostic")


def main():
    for project in ("LanguageLab", "Library", "ModelLanguage/Tool", "RequestHost"):
        run("dotnet", "build", LAB.parent / project, "-c", "Release", "-nr:false", "-v:q",
            "-m:2", "-p:NuGetAudit=false")
    with TemporaryDirectory() as tmp:
        folder = Path(tmp)
        checkout(folder)
        orders(folder)
        demand(folder)
        wide(folder)
        rejections(folder)


if __name__ == "__main__":
    main()
