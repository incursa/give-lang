# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise structural composition and derived record layouts in the Give lab."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import LAB, MAX, VALUES, lab, require, run, sample, serve, trial


def fields(package, label):
    model = json.loads(package.read_bytes())
    layouts = {s["activity"]["type"].split("@")[0] for body in model["bodies"]
               for f in body["exports"] for s in f["plan"]["steps"]
               if s["activity"]["type"].startswith(f"record.{label}.")}
    require(len(layouts) == 1, layouts)
    return layouts.pop().split(".")[2:]


def receipts(folder):
    files = sample("Receipts"), sample("Billing"), sample("Projections")
    saved, evidence = trial(folder, "Receipts", *files, literals=True)
    records = {b["record"]: b for b in evidence if "record" in b}
    for key, extra in [("Receipt", []), ("AddressedReceipt", ["p_Name", "text"])]:
        record = records["Receipts." + key]
        require(fields(saved, record["target"]) == ["live", "int", "p_Number", "text", "p_Total", "int", *extra], record)
    readers = {(b["receiver"], b["resolution"]) for b in evidence
               if b.get("constraint") == "Receipts.Printable" and b.get("property") == "Total"}
    require(readers == {("Billing.Invoice", "getter"), ("Receipts.Receipt", "stored"),
                        ("Receipts.AddressedReceipt", "stored")}, readers)
    generated = lab("v3", "Receipts", *files).decode()
    require(generated.count("_Order(v_quantity)") == 4, generated)
    rows = []
    for n in (*VALUES, MAX // 125, MAX // 125 + 1):
        problem = "Contract" if n < 0 else "Overflow" if n * 125 > MAX else None
        label = f"A17 / {125 * n} cents"
        rows.extend([("Original", [n], problem or label), ("Summary", [n], problem or label),
                     ("Addressed", [n], problem or "Ada: " + label),
                     ("NumberOnly", [n], "Contract" if n < 0 else "A17")])
    serve("Receipts", saved, rows)

    # Changing the source layout must never add an unrequested property.
    changed = folder / "More.gvx"
    changed.write_text(files[1].read_text().replace("public string StaffNote", "public int Extra { get; init; } public string StaffNote"))
    client = folder / "Client.gvx"
    client.write_text(files[0].read_text().replace("quantity, 125,", "quantity, 125, 1 / 0,"))
    (folder / "added").mkdir()
    after, evidence = trial(folder / "added", "Receipts", client, changed, files[2], literals=True)
    record = next(b for b in evidence if b.get("record") == "Receipts.Receipt")
    require(fields(after, record["target"]) == ["live", "int", "p_Number", "text", "p_Total", "int"], record)
    serve("Receipts", after, rows)


def other(folder):
    payment, _ = trial(folder, "PaymentViews", sample("PaymentViews"), sample("Payments"), sample("Projections"), literals=True)
    serve("PaymentViews", payment, [("Message", [True], "Receipt A17"), ("Message", [False], "Declined: A17")])
    unit = folder / "MoreViews.gvx"
    unit.write_text("""namespace MoreViews;
import Pricing;
import Projections;
shape All = Together & HasTotal;
shape Together = HasTotal & HasQuantity;
shape HasQuantity { int Quantity { get; } }
int Render<T>(T value) where T : All { return Preview(value) + value.Quantity; }
record Small = Pick<Line, Total, Quantity>;
record Price = Pick<Box<Small>, Value>;
record Amount = Pick<Box<int>, Current>;
public int Cost(int n) { return Render(Price.From(Box(Small.From(Line(n, 2)))).Value); }
public int Generic(int n) { return Amount.From(Box(n)).Current; }
public int Chained(int n) { return Child.From(Parent.From(Fee(n))).Total; }
record Child = Pick<Parent, Total>;
record Parent = Pick<Fee, Total>;
""")
    path, _ = trial(folder, "MoreViews", unit, sample("Pricing"), sample("Projections"))
    rows = []
    for n in (*VALUES, MAX // 3, MAX // 3 + 1):
        rows.extend([("Cost", [n], "Contract" if n < 0 else "Overflow" if n * 3 > MAX else n * 3),
                     ("Generic", [n], n), ("Chained", [n], "Contract" if n < 0 else n)])
    serve("MoreViews", path, rows)


def library(folder):
    shop, billing, rules = map(sample, ("PrintShop", "Billing", "Projections"))
    files = shop, billing, rules
    path, evidence = trial(folder, "PrintShop", *files, literals=True)
    require({b["target"] for b in evidence if b.get("role") == "projection-rule"} ==
            {"PrintShop.PickV2", "Projections.Omit"}, evidence)
    ticket = ["live", "int", "p_Number", "text", "p_Total", "int"]
    copy = ticket[:4] + ["p_Quantity", "int", "p_UnitPrice", "int", "p_Total", "int"]

    def layouts(package, bindings, working):
        outputs = {b["record"]: b["target"] for b in bindings if "record" in b}
        for name, expected in (("Ticket", ticket), ("WorkingCopy", working)):
            actual = fields(package, outputs["PrintShop." + name])
            require(actual == expected, (name, actual))

    layouts(path, evidence, copy)
    rows = []
    for n in VALUES:
        text = "Contract" if n < 0 else "Overflow" if n * 125 > MAX else f"A17 / {n * 125}"
        rows.extend([("Preview", [n], text), ("Copies", [n], "Contract" if n < 0 else n),
                     ("Final", [n], f"A17 / {n}")])
    serve("PrintShop", path, rows)

    # "projection" remains contextual. A generic function can return a
    # record with that name. A normal claim can add a further requirement.
    contextual = folder / "Contextual.gvx"
    contextual.write_text("""namespace Contextual;
record projection : Verified {
    public int Id { get; init; }
    public int Stamp { get; init; }
}
interface Verified : Identified { int Stamp { get; } }
shape Identified { int Id { get; } }
projection Make<T>(T item) { return projection(1, 2); }
int Read<T>(T item) where T : Verified { return item.Id + item.Stamp; }
public int Both(int n) { return Read(Make(n)); }
""")
    built = folder / "contextual.json"
    built.write_bytes(lab("plan", "Contextual", contextual))
    serve("Contextual", built, [("Both", [1], 3)])

    # A different library and no built-in Pick. Only the selected fields
    # survive in the executable, in the same order as the first program.
    replacement = folder / "Custom.gvx"
    replacement.write_text("""namespace Custom;
public projection Include<Row, Names> = Row { Names };
public projection CopyExcept<Row, Names> = Row { * - Names };
""")
    edited = folder / "Client.gvx"
    source = shop.read_text()
    edited.write_text(source.replace("import Projections;", "import Custom;")
                      .replace("PickV2<Invoice, Total>", "Include<Invoice, Number, Total>")
                      .replace("Omit<Invoice", "CopyExcept<Invoice"))
    require(lab("plan", "PrintShop", edited, billing, replacement) == path.read_bytes(), "recipe identity leaked")

    # Adding an unrequested public getter widens a complement. Private
    # getters and extensions must never appear. Both bad getters stay dormant.
    extra = folder / "Extra.gvx"
    extra.write_text(billing.read_text().replace("    requires", """
    public int Extra { get { return 1 / 0; } }
    private int Hidden { get { return 1 / 0; } }
    requires""") + """
extension (Invoice item) {
    public int More { get { return 7; } }
}
""")
    changed = folder / "widened.json"
    changed.write_bytes(lab("plan", "PrintShop", shop, extra, rules))
    details = json.loads(lab("explain", "PrintShop", shop, extra, rules))
    layouts(changed, details["bindings"], copy[:-2] + ["p_Extra", "int"] + copy[-2:])
    serve("PrintShop", changed, rows)

    for code, before, after in [
        ("LAB210", "SignedInvoice : Approved", "SignedInvoice"),
        ("LAB210", "Print(Ticket.From", "Release(Ticket.From"),
        ("LAB211", "Approved : Printable {}", "Approved : Printable { int Stamp { get; } }"),
        ("LAB263", "Approved : Printable {}", "Approved : Printable { long Total { get; } }"),
        ("LAB202", "import Projections;", ""),
        ("LAB265", "PickV2<Invoice, Total>", "PickV2<Invoice, Number>"),
        ("LAB264", "Omit<Invoice, StaffNote>", "Omit<Invoice, StaffNotes>"),
    ]:
        require(before in source, before)
        edited.write_text(source.replace(before, after))
        lab("check", "PrintShop", edited, billing, rules, reject=code)

    for prefix, code in [("private", "LAB202"), ("public", "LAB204")]:
        replacement.write_text(f"namespace Custom; {prefix} projection Pick<X, Y> = X {{ Y }};")
        imports = "import Custom;" + (" import Projections;" if prefix == "public" else "")
        edited.write_text("namespace Client; import Billing; " + imports + " record R = Pick<Invoice, Number>;")
        lab("check", "Client", edited, billing, replacement, rules, reject=code)
    edited.write_text("namespace Client; import Billing; record R = Pick<Invoice, Number>;")
    lab("check", "Client", edited, billing, rules, reject="LAB202")
    print("PASS interchangeable libraries, layout growth, ten invalid claims, selectors and imports")


def snapshots(folder):
    # Project decoded facts. No network, transport implementation or timing.
    app, rules = sample("Delivery"), sample("FrameFacts")
    path, evidence = trial(folder, "Delivery", app, rules)
    notice = next(b for b in evidence if b.get("record") == "Delivery.Notice")
    keys = ["StreamId", "IsFin", "StreamDataLength", "ConsumedLength"]
    require(notice["fields"] == keys, notice)
    require(fields(path, notice["target"]) == ["live", "int", "p_StreamId", "long", "p_IsFin", "bool",
                                              "p_StreamDataLength", "int", "p_ConsumedLength", "int"], notice)
    rows = []
    for n in (*VALUES, MAX - 3, MAX - 2):
        for payload in ("", "AAE=", "/w=="):
            result = "Contract" if n < 0 else "Overflow" if n > MAX - 3 else n + 3
            rows.append(("Advance", [n, payload], result))
            rows.append(("FinishedStream", [n, payload], "Contract" if n < 0 else 9))
    serve("Delivery", path, rows)

    # If advancing must always be valid, state that as a source obligation.
    # A selector asking only for IsFin must still honor the stronger check.
    guarded = folder / "Guarded.gvx"
    guarded.write_text(app.read_text().replace("StreamId >= 0;", "StreamId >= 0 && StreamDataLength <= 2147483647 - PrefixLength;"))
    strict = folder / "guarded.json"
    strict.write_bytes(lab("plan", "Delivery", guarded, rules))
    serve("Delivery", strict, [(fn, args, "Contract" if args[0] > MAX - 3 else result)
                               for fn, args, result in rows])

    # An explicit member list yields the same package. A second Summary
    # visible at the call site must never replace the library's contract.
    edit = folder / "Alternative.gvx"
    source = app.read_text()
    edit.write_text(source.replace("import FrameFacts;", "import Projections;")
                    .replace("Snapshot<Frame>", "Pick<Frame, " + ", ".join(keys) + ">"))
    require(lab("plan", "Delivery", edit, sample("Projections")) == path.read_bytes(), "different selection")
    edit.write_text(source + "\nshape Summary { int PrefixLength { get; } }")
    require(lab("plan", "Delivery", edit, rules) == path.read_bytes(), "contract rebound at use")

    for code, before, after in [
        ("LAB211", "public long StreamId", "public int StreamId"),
        ("LAB211", "public bool IsFin", "private bool IsFin"),
        ("LAB211", "public int ConsumedLength", "public int Other"),
        ("LAB267", "Snapshot<Frame>", "Snapshot<Frame, IsFin>"),
        ("LAB231", "return Capture(size, data).ConsumedLength", "return Capture(size, data).PrefixLength"),
    ]:
        require(before in source, before)
        edit.write_text(source.replace(before, after))
        lab("check", "Delivery", edit, rules, reject=code)
    print("PASS shape selection, stable package, five invalid substitutions")


def rejected(folder):
    source = folder / "Bad.gvx"
    cases = [
        ("LAB260", "record R = Pick<Line>;"),
        ("LAB262", "projection Rule<T> = T.Select<Priced>();"),
        ("LAB202", "projection Rule<T> = T.Select<Missing>();"),
        ("LAB207", "shape S { int Id { get; } } public projection Rule<T> = T.Select<S>();"),
        ("LAB205", "projection Rule<T> = T.Select<Fee>();"),
        ("LAB266", "record R = Line<Line, Total>;"),
        ("LAB266", "projection Use<X, K> = X { Total };"),
        ("LAB201", "projection Use<X, X> = X { X };"),
        ("LAB265", "projection Use<X, K> = X { K, K };"),
        ("LAB100", "projection Use<X, K> = Line { K };"),
        ("LAB260", "record R = Omit<Fee, Total>;"),
        ("LAB264", "record A { int X { get; init; } } record R = Omit<A, X>;"),
        ("LAB262", "interface A : Priced {}"),
        ("LAB207", "shape A { int Id { get; } } public interface B : A {}"),
        ("LAB211", "interface A : HasTotal {} record B : A { public int Other { get; init; } }"),
        ("LAB266", "int X() { return Pick(1); }"),
        ("LAB260", "record R = Pick<Line, >;"),
        ("LAB260", "record R = Pick<int, Total>;"),
        ("LAB261", "record A = Pick<B, X>; record B = Pick<A, X>;"),
        ("LAB261", "shape A = HasTotal & B; shape B = A & HasTotal;"),
        ("LAB262", "shape A = HasTotal & Priced;"),
        ("LAB263", "shape B { long Total { get; } } shape A = HasTotal & B;"),
        ("LAB263", "shape A { Line X { get; } } shape B { Fee X { get; } } shape C = A & B;"),
        ("LAB264", "record R = Pick<Line, Unknown>;"),
        ("LAB264", "record A { int X { get; init; } } record R = Pick<A, X>;"),
        ("LAB265", "record R = Pick<Line, Total> & Pick<Fee, Total>;"),
        ("LAB265", "record R = Pick<Line, Total, Total>;"),
        ("LAB207", "shape A { int Id { get; } } public shape B = A & HasTotal;"),
        ("LAB207", "record A { public int X { get; init; } } public record R = Pick<A, X>;"),
        ("LAB231", "record R = Pick<Line, Total>; int X(R r) { return r.Quantity; }"),
        ("LAB210", "record R = Pick<Line, Total>; string X(R r) { return Describe(r); }"),
        ("LAB221", "record R = Pick<Line, Total>; R X(Fee f) { return R.From(f); }"),
        ("LAB221", "record R = Pick<Line, Total>; Fee X(R r) { return r; }"),
        ("LAB234", "record R = Pick<Line, Total>; R X() { return R.From(); }"),
        ("LAB211", "shape Q { int Quantity { get; } } shape Both = HasTotal & Q; "
         "int Show<T>(T x) where T : Both { return x.Quantity; } int X(Fee f) { return Show(f); }"),
    ]
    for code, fragment in cases:
        source.write_text("namespace Bad; import Pricing; import Projections;\npublic int Run() { return 0; }\n" + fragment)
        error = lab("check", "Bad", source, sample("Pricing"), sample("Projections"), reject=code)
        require("Bad.gvx(3," in error, error)
    print(f"PASS {len(cases)} rejected derivations and invalid uses")


def main():
    for project in ("LanguageLab", "Library", "ModelLanguage/Tool", "RequestHost"):
        run("dotnet", "build", LAB.parent / project, "-c", "Release", "-nr:false", "-v:q",
            "-m:2", "-p:NuGetAudit=false")
    with TemporaryDirectory() as tmp:
        folder = Path(tmp)
        receipts(folder)
        other(folder)
        library(folder)
        snapshots(folder)
        rejected(folder)


if __name__ == "__main__":
    main()
