# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run the isolated proposal against the unchanged compiler, codec and checked hosts."""
from itertools import permutations, product
import json
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory

LAB = Path(__file__).resolve().parent
ROOT = LAB.parents[1]
SAMPLES = LAB / "examples"
GIVE = ROOT / "give"
TOOL = LAB / "bin/Release/net10.0/LanguageLab.dll"
COMPILER = LAB.parent / "Library/bin/Release/net10.0/Monad.Library.dll"
RUNNER = LAB.parent / "RecordRunner/bin/Release/net10.0/RecordRunner.dll"
HOST = LAB.parent / "RequestHost/bin/Release/net10.0/RequestHost.dll"
CODEC = LAB.parent / "ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"
MIN, MAX = -2**31, 2**31-1
VALUES = (MIN, -1, 0, 1, 2, 3, 5, 8, 125, MAX//125, MAX//125+1, MAX-1, MAX)


def require(ok, message):
    if not ok:
        raise AssertionError(message)


def run(*args, data=b"", reject=None):
    result = subprocess.run(args, input=data, cwd=ROOT, capture_output=True, timeout=120)
    if reject:
        require(result.returncode == 1 and not result.stdout and reject.encode() in result.stderr,
                (args, reject, result.returncode, result.stdout[:90], result.stderr[:900]))
        return result.stderr.decode()
    require(result.returncode == 0, (args, result.returncode, result.stderr[:900], result.stdout[:120]))
    return result.stdout


def sample(name):
    return SAMPLES / (name + ".gvx")


def lab(mode, name, *units, **kwargs):
    return run("dotnet", TOOL, mode, name, *units, **kwargs)


def trial(folder, app, *files, console=False, literals=False):
    normal = lab("plan", app, *files)
    for order in permutations(files):
        if order != files:
            require(normal == lab("plan", app, *order), (app, order))
    generated = folder / (app + ".gv")
    generated.write_bytes(lab("v3", app, *files))
    if console:
        generated.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=generated.name)))
    compiled = run(GIVE, "plan" if console else "package", generated)
    require(compiled.rstrip(b"\r\n") == normal, (app, "released compiler disagrees"))
    original, listing, machine, saved = (folder / (app + suffix) for suffix in
                                        (".json", ".gasm", ".gmb", "-saved.json"))
    original.write_bytes(normal)
    package = json.loads(normal)
    schema, profile = ("give.entries.v4", "text") if literals else ("give.entries.v3", "owned")
    require(package["schema"] == schema, (app, schema, package["schema"]))
    for source, target in ((original, listing), (listing, machine), (machine, saved)):
        run("dotnet", CODEC, profile, source, target)
    require(saved.read_bytes() == normal, (app, "text/compact round trip"))
    info = json.loads(lab("explain", app, *files))
    require(info["schema"] == schema and info["entries"] == package["exports"], info)
    require(("ordered stdout" in listing.read_text()) == console, app)
    return saved, info["bindings"]


def console(folder):
    invoice = sample("Invoice")
    design = (ROOT / "LANGUAGE_DESIGN.md").read_text().split("```csharp\n", 1)[1].split("\n```", 1)[0]
    require(invoice.read_text().rstrip() == design, "Keep the design and actual trial identical")
    name = "Store"
    require(b"Store.main" in run(LAB / "lab", "check", name, invoice), "lab launcher")
    saved, _ = trial(folder, name, invoice, console=True, literals=True)
    require(run(GIVE, "run-plan", saved, "-") == b"Invoice 375 cents\n", "console")
    letter, _ = trial(folder, "Letter", sample("Pricing"), sample("Letter"), console=True, literals=True)
    for quantity in VALUES:
        expected = "Contract" if quantity < 0 else "Overflow" if quantity*125 > MAX else None
        options = ["--expect-console-failure", expected] if expected else []
        observed = run("dotnet", RUNNER, *options, letter, "-", data=str(quantity).encode())
        require(observed == (b"" if expected else f"Invoice {quantity*125} cents\n".encode()), (quantity, observed))
    print("PASS design invoice, checked failures without stdout and shared console pricing")


def as_value(value):
    return str(value) if type(value) is int else value


def serve(name, path, rows):
    calls = []
    expected = {}
    for i, (function, args, value) in enumerate(rows):
        key = str(i)
        calls.append(json.dumps(dict(id=key, entry=f"{name}.{function}", args=list(map(as_value, args)))))
        error = value if value in ("Contract", "Overflow", "DivisionByZero") else None
        expected[key] = dict(id=key, value=None if error else as_value(value), failure=error, calls=[], publication=None)
    data = ("\n".join(calls) + "\n").encode()
    for options in (["--checked"], []):
        result = run("dotnet", HOST, "--serve", path, "--workers", "4", *options, data=data)
        seen = set()
        for line in result.splitlines():
            actual = json.loads(line)
            key = actual["id"]
            require(key in expected and key not in seen and actual == expected[key],
                    (path.name, options, calls[int(key)], expected.get(key), actual))
            seen.add(key)
        require(seen == set(expected), (name, len(expected), len(seen)))
    print(f"PASS {path.stem} · {len(calls)} requests per mode, exact values, causes, calls and publication")


def counter_rows():
    for n in VALUES:
        bad = "Contract" if n < 0 else "Overflow" if n*125 > MAX else None
        yield "Receipt", [n], bad or f"{n*125} cents"
        yield "Shipping", [n], "Contract" if n < 0 else f"{n} cents"
        yield "Tentative", [n], n
        yield "Complimentary", [n], bad or (n == 0)
    for n, old, new in product(VALUES, repeat=3):
        if min(n, old, new) < 0:
            expected = "Contract"
        elif n*old > MAX or n*new > MAX:
            expected = "Overflow"
        else:
            expected = n * (new - old)
        yield "Reprice", [n, old, new], expected


def receivers():
    for n in VALUES:
        for method in ("Stored", "Helper", "Getter"):
            yield method, [n], n if n > 0 else "Contract"
        yield "Guarded", [n], 9 if n == 0 else n if n > 0 else "Contract"
        yield "Constant", [n], 7 if n > 0 else "Contract"
        yield "Twice", [n], "Contract" if n <= 0 else "Overflow" if 2*n > MAX else 2*n
        yield "Fault", [n], "DivisionByZero" if n > 0 else "Contract"
        yield "Replace", [n], 7 if n > 0 else "Contract"
        for new in VALUES:
            yield "Change", [n, new], "Contract" if min(n, new) <= 0 else "Overflow" if n+new > MAX else n+new
    for start, end, new in product(VALUES, repeat=3):
        moved = new + (end - start)
        yield "Move", [start, end, new], ("Contract" if not 0 <= start <= end or new < 0
                                         else "Overflow" if moved > MAX else moved)


def evidence(folder):
    counter, bindings = trial(folder, "Counter", sample("Counter"), sample("Pricing"), sample("Offers"), literals=True)
    witnesses = {(b["receiver"], b["resolution"], b["constraint"]) for b in bindings
                 if b.get("property") == "Total" and b["constraint"]}
    require(witnesses == {("Pricing.Line", "getter", "Pricing.Priced"),
                          ("Pricing.Fee", "stored", "Pricing.Priced"),
                          ("Pricing.Estimate", "stored", "Pricing.HasTotal")}, witnesses)
    require({b["inferred"] for b in bindings if b.get("generic") == "Pricing.Describe"} == {True, False}, bindings)
    require({b["record"] for b in bindings if b.get("record", "").startswith("Pricing.Box")} ==
            {"Pricing.Box<Pricing.Line>", "Pricing.Box<Pricing.Box<Pricing.Line>>"}, bindings)
    free, = [b for b in bindings if b.get("property") == "IsFree"]
    require(free["resolution"] == "extension" and free["origin"] == "Offers" and
            free["declaration"]["file"] == str(sample("Offers")), free)
    serve("Counter", counter, counter_rows())

    review, _ = trial(folder, "Review", sample("Receivers"))
    serve("Review", review, receivers())
    for method in ("Getter", "Constant", "Helper", "Fault", "Change", "Replace"):
        route = json.loads(run("dotnet", COMPILER, "inspect-route", review, "Review." + method))
        divides = [s for s in route["steps"] if "Div" in s["name"]]
        require(len(divides) == 1 and divides[0]["possible"] == (method == "Fault"), (method, divides))
        if method in ("Change", "Replace"):
            require(sum("_replace" in s["name"] for s in route["steps"]) == 1, method)

    strict = folder / "Strict.gvx"
    strict.write_text(sample("Receivers").read_text().replace("requires First > 0;", "requires First > 0 && Spare > 0;"))
    strict_plan = folder / "strict.json"
    strict_plan.write_bytes(lab("plan", "Review", strict))
    serve("Review", strict_plan, ((method, [n], "DivisionByZero" if n > 0 else "Contract")
                                 for method in ("Stored", "Helper", "Getter", "Constant", "Replace", "Fault")
                                 for n in VALUES))


def substitutions(folder):
    source = folder / "Substitutions.gvx"
    app = "Examples"
    source.write_text("""namespace Examples;
import Pricing;
T Id<T>(T x) { return x; }
T First<T>(T a, T b) { return a; }
string Forward<T>(T item) where T : Priced { return Describe(item); }
public int Nested(int x) { return Open(Box<Box<int>>(Box(x))).Value >> 2; }
public long Convert(int x) { return First<long>(x, Widen(1 / 0)); }
public int Guard(bool take, int x) { return (if (take) { Line(1, x) } else { Line(3, 1 / 0) }).Total; }
public long Large(int x) { return (if (x > 1) { Widen(x) } else { 0 }) + Id(x); }
public text Charge(int x) { return Forward(Id(Line(2, x))); }
public text Choose(bool take) { return (if (take) { Box("On") } else { Box<string>("Off") }).Value; }
public int Update(int n) { return (Box(n) with { Value = 3 }).Value + n; }
public long OpenWide(int n) { return Open(Box<long>(n)); }
""")
    plan = folder / "substitutions.json"
    plan.write_bytes(lab("plan", app, source, sample("Pricing")))

    def rows():
        for n in VALUES:
            yield "Nested", [n], n >> 2
            yield "Convert", [n], n
            yield "Guard", [True, n], n if n >= 0 else "Contract"
            yield "Guard", [False, n], "DivisionByZero"
            yield "Large", [n], n*2 if n > 1 else n
            yield "Charge", [n], "Contract" if n < 0 else "Overflow" if 2*n > MAX else f"{n*2} cents"
            yield "Update", [n], n+3 if n+3 <= MAX else "Overflow"
            yield "OpenWide", [n], n
        for take in (True, False):
            yield "Choose", [take], "On" if take else "Off"
    serve(app, plan, rows())

    # A lexical import selects an extension in the defining scope. Injecting
    # another visible extension in a caller never redirects an existing read.
    presenter = folder / "Presenter.gvx"
    presenter.write_text("""namespace Presenter;
import Pricing;
import Offers;
public bool Free(Line item) { return item.IsFree; }
""")
    other = folder / "Other.gvx"
    other.write_text("""namespace Other;
import Pricing;
extension (Line order) {
    public bool IsFree { get { return true; } }
    public int Total { get { return 500; } }
    private int Internal { get { return 0; } }
}
""")
    files = [sample("Pricing"), sample("Offers"), presenter, other]
    caller = folder / "Client.gvx"
    caller.write_text("""namespace Client;
import Pricing;
import Other;
import Offers;
import Presenter;
public int Get() { return Line(1, 125).Total; }
public bool Existing() { return Free(Line(1, 125)); }
public bool Old() { return Offers.IsFree(Line(1, 125)); }
public bool Alternative() { return Other.IsFree(Line(1, 125)); }
""")
    choices = folder / "choices.json"
    choices.write_bytes(lab("plan", "Client", caller, *files))
    require(choices.read_bytes() == lab("plan", "Client", *reversed(files), caller), "changed extension binding")
    serve("Client", choices, [("Get", [], 125), ("Existing", [], False), ("Old", [], False), ("Alternative", [], True)])
    for member, error in (("IsFree", "LAB233"), ("Internal", "LAB231")):
        caller.write_text(f"namespace Client; import Pricing; import Other; import Offers;\n"
                          f"public bool Get() {{ return Line(1, 125).{member}; }}")
        message = lab("check", "Client", caller, *files, reject=error)
        if member == "IsFree":
            require("Offers.IsFree(receiver) or Other.IsFree(receiver)" in message, message)

    # The Unicode alias is contextual even here. An old record called
    # string shadows the alias without changing another namespace's meaning.
    old = folder / "Old.gvx"
    old.write_text("""namespace Old;
public record string { public int Size { get; init; } }
public string New(int n) { return string(n); }
""")
    caller.write_text("""namespace Client; import Old; import Pricing;
public text Use(int n) { return Describe(Fee(New(n).Size)); }
""")
    other.write_text("""namespace Other;
public string Label() { return "Unicode"; }
""")
    choices.write_bytes(lab("plan", "Client", old, caller, other, sample("Pricing")))
    serve("Client", choices, [("Use", [8], "8 cents"), ("Use", [-1], "Contract")])


def products(folder):
    path, _ = trial(folder, "Mail", sample("Parcel"))

    def mail():
        for revision, number in product(VALUES, repeat=2):
            ok = revision > 0 and number >= 0
            yield "Read", [revision, number], number if ok else "Contract"
            yield "DefaultNumber", [revision, number], 42 if revision > 0 else "Contract"
            yield "ReadBackup", [revision, number], "DivisionByZero" if ok else "Contract"
    serve("Mail", path, mail())

    # Same generic body and update for every owned primitive. Read the old
    # and the new value independently, check both, and retain input widths.
    values = {"int": [MIN, MAX], "long": [-2**63, 2**63-1], "bool": [False, True],
              "string": ["é", "🚲"], "text": ["", "a\nb"], "bytes": ["AAE=", "/w=="],
              "lines": [[], ["Ada", "", "🚲"]]}
    code = """namespace Owned;
record Cell<T> {
    public int Version { get; init; }
    public T Value { get; init; }
    requires Version > 0;
    public T Current { get { return Value; } }
}
T Read<T>(Cell<T> item) { return item.Current; }
"""
    rows = []
    for kind, (a, b) in values.items():
        method = "Pick" + kind.capitalize()
        code += f"""public {kind} {method}(int version, {kind} first, {kind} second, bool fresh) {{
    var previous = Cell(version, first);
    var current = previous with {{ Value = second }};
    return if (fresh) {{ Read(current) }} else {{ previous.Current }};
}}
"""
        for version, first, second, fresh in product([0, 1], [a, b], [a, b], [False, True]):
            rows.append((method, [version, first, second, fresh],
                         "Contract" if not version else second if fresh else first))
    source = folder / "Owned.gvx"
    source.write_text(code)
    path, _ = trial(folder, "Owned", source)
    serve("Owned", path, rows)


def buffers():
    def inspect(documents, cursor=None):
        request = json.dumps(dict(documents=documents, cursor=cursor)).encode()
        return json.loads(run("dotnet", TOOL, "buffers", data=request))

    def doc(name, text=None):
        return dict(file="untitled:" + name, text=text if text is not None else sample(name).read_text())

    docs = [doc("Counter"), doc("Pricing"), doc("Offers")]
    result = inspect(docs)
    require(result["app"] == "Counter", result)
    binding, = [b for b in result["bindings"] if b.get("property") == "IsFree"]
    require(binding["declaration"]["file"] == "untitled:Offers", binding)
    text = docs[0]["text"]
    docs.append(doc("Also", """namespace Also; import Pricing;
extension (Line item) { public bool IsFree { get { return true; } } }
"""))
    require(inspect(docs) == result, "Unimported extension redirected an existing read")
    source = docs[0]
    source["text"] = text.replace("import Offers;", "import Offers; import Also;")
    require(inspect(docs)["diagnostic"]["code"] == "LAB233", "Extension collision")
    at = source["text"].index("IsFree")
    options = inspect(docs, dict(file=source["file"], offset=at))
    require(options["suggestions"] == ["Quantity", "Total", "UnitPrice"], options)
    docs[1]["text"] = docs[1]["text"].replace("public int UnitPrice", "private int UnitPrice")
    # Use a parameter to avoid calling a now-private constructor.
    source["text"] = ("namespace Counter; import Pricing; import Offers;\r\n"
                      "private int Cost(Line item) { return item.UnitPrice; }\r\n"
                      "public int Test() { return 1; }")
    at = source["text"].index("UnitPrice")
    require(inspect(docs)["diagnostic"]["code"] == "LAB232", "Private getter")
    options = inspect(docs, dict(file=source["file"], offset=at))
    require(options["suggestions"] == ["IsFree", "Quantity", "Total"], options)
    for corrupt in ([], [docs[0]]*2, [None], [dict(file="", text="")]):
        run("dotnet", TOOL, "buffers", data=json.dumps(dict(documents=corrupt)).encode(),
            reject="unique source buffers")
    print("PASS memory-only trial buffers, private access, extension collision, diagnostics and completion")


def rejects(folder):
    # Put most mistakes in unused declarations. A compiler which checks
    # only emitted specializations must not pass this table.
    samples = [
        ("LAB201", "int A(int a, int a) { return a; }"),
        ("LAB201", "int Identity<int>(int a) { return a; }"),
        ("LAB201", "record A { public int Id { get; init; } public int Id { get; init; } }"),
        ("LAB201", "record A : Priced, Priced { public int Total { get; init; } }"),
        ("LAB202", "int Bad() { return Free(0); }"),
        ("LAB203", "record X { int X { get { return 1; } } }"),
        ("LAB205", "int Bad(Priced p) { return p.Total; }"),
        ("LAB206", "Box Make() { return Box(3); }"),
        ("LAB206", "int X() { return Fee<int>(5).Total; }"),
        ("LAB207", "record Tag { public int Id { get; init; } } public Box<Tag> Leak() { return Box(Tag(0)); }"),
        ("LAB207", "record Tag { int Id { get; init; } } public int Leak(Tag t) { return 0; }"),
        ("LAB207", "shape Hidden { int A { get; } } public int Leak<T>(T x) where T : Hidden { return x.A; }"),
        ("LAB207", "record Hidden { int X { get; init; } } public record Leak { public Hidden X { get; init; } }"),
        ("LAB207", "record Hidden { int X { get; init; } } extension (Hidden x) { public int X { get { return 1; } } }"),
        ("LAB210", "string NotAnInvoice() { return Describe(Estimate(4)); }"),
        ("LAB210", "string Escape<T>(T x) where T : HasTotal { return Describe(x); }"),
        ("LAB211", "record Bad : Priced { public long Total { get; init; } }"),
        ("LAB211", "record Bad : Priced { private int Total { get; init; } }"),
        ("LAB211", "record Bad : Priced { public int X { get; init; } } "
                   "extension (Bad item) { int Total { get { return item.X; } } }"),
        ("LAB211", "record Bad { public int X { get; init; } } "
                   "extension (Bad item) { int Total { get { return item.X; } } } int F() { return Preview(Bad(1)); }"),
        ("LAB220", 'int F() { Console.WriteLine("x"); return 0; }'),
        ("LAB220", 'int F() { return Console.WriteLine("x"); }'),
        ("LAB220", 'record R { int X { get; init; } int Y { get { Console.WriteLine("x"); return X; } } }'),
        ("LAB221", "int F() { return if (false) { true } else { 0 }; }"),
        ("LAB221", "int F() { return Line(2, true).Total; }"),
        ("LAB221", "int F(Line x) { return (x with { UnitPrice = false }).Total; }"),
        ("LAB221", "int F(Box<long> x) { return 0; } int G() { return F(Box(2)); }"),
        ("LAB221", "record A { public int X { get; init; } requires X; }"),
        ("LAB221", "int F() { return if (true) { Fee(1) } else { Estimate(2) }.Total; }"),
        ("LAB222", "int F() { return 2147483648; }"),
        ("LAB223", "int F() { var a = b; var b = 2; return a; }"),
        ("LAB224", 'text F() { return "a" + 1; }'),
        ("LAB225", "int F(int Fee) { return Fee(1).Total; }"),
        ("LAB230", "int F<T>(T item) where T : Priced { return item.UnitPrice; }"),
        ("LAB230", "int F<T>(T value) { return value.Total; }"),
        ("LAB231", "bool F() { return Line(2, 0).IsFree; }"),
        ("LAB232", "record A { int Id { get; init; } } int F(A x) { return x.Id; }"),
        ("LAB232", "record A { int Id { get; init; } } int F(A x) { return (x with { Id = 1 }).Id; }"),
        ("LAB232", "record A { int Id { get; init; } } int F() { var a = A(1); return 0; }"),
        ("LAB232", "record A { int Id { get; init; } } extension (A a) { int Key { get { return a.Id; } } }"),
        ("LAB234", "int F() { return Line(1, 125, 125).Total; }"),
        ("LAB235", "T Left<T>(T a, T b) { return a; } long F() { return Left(2, Widen(3)); }"),
        ("LAB235", "int Zero<T>() { return 0; } int F() { return Zero(); }"),
        ("LAB240", "int F(Line x) { return (x with { Total = 1 }).Total; }"),
        ("LAB240", "int F(Line x) { return (x with { Missing = 1 }).Total; }"),
        ("LAB241", "int F(Line x) { return (x with { Quantity = 1, Quantity = 2 }).Total; }"),
        ("LAB300", "record A { public A Next { get; init; } }"),
        ("LAB300", "record A { public Box<A> Next { get; init; } }"),
        ("LAB300", "record A { public int X { get; init; } int Y { get { return Z; } } int Z { get { return Y; } } }"),
        ("LAB300", "int A() { return B(); } int B() { return A(); }"),
        ("LAB300", "T Id<T>(T x) { return Id(x); }"),
        ("LAB102", "int X() { return " + "(" * 49 + "1" + ")" * 49 + "; }"),
        ("LAB102", "int X() { return " + "1 + " * 128 + "1; }"),
        ("LAB100", "int Bad(Line a) { a.Quantity = 0; return 0; }"),
    ]
    source = folder / "Problem.gvx"
    for code, fragment in samples:
        source.write_text("namespace Problem; import Pricing;\npublic int Valid() { return 0; }\n" + fragment)
        message = lab("check", "Problem", source, sample("Pricing"), reject=code)
        require("Problem.gvx(3," in message and "error " + code in message, (fragment, message))
    # A wrong quantity in the proposed program must point to the caller.
    text = sample("Invoice").read_text()
    source.write_text(text.replace("3, 125", "false, 125"))
    message = lab("plan", "Store", source, reject="LAB221")
    require("Problem.gvx(5,21)" in message and "Expected int, got bool" in message, message)
    source.write_text(text.replace("import Give.Console;", ""))
    lab("plan", "Store", source, reject="LAB220")
    source.write_text(text.replace("return 0;", "return main();"))
    lab("plan", "Store", source, reject="LAB220")
    print(f"PASS {len(samples)+3} trial rejections including uncalled definitions, cycles and effect boundaries")


def main():
    for project in ("Library", "ModelLanguage/Tool", "RecordRunner", "RequestHost"):
        run("dotnet", "build", LAB.parent / project, "-c", "Release", "-nr:false", "-v:q", "-m:2")
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    with TemporaryDirectory(prefix="lab.", dir=scratch) as tmp:
        folder = Path(tmp)
        console(folder)
        evidence(folder)
        substitutions(folder)
        products(folder)
        buffers()
        rejects(folder)


if __name__ == "__main__":
    main()
