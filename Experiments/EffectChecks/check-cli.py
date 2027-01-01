# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the registered Give command and its actual package reader offline."""

import hashlib
import json
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
GIVE = [str(ROOT / "give")]
DLL = ["dotnet", str(ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll")]
SOURCE = """namespace Shop;
read int Quote(int n);
read int Backup(int n);
ordered bank(post,audit) int Charge(int n);
ordered journal int Log(int n);
private int Keep(int n, int spare) { return n+1; }
public int Pay(int n) {
    var value=Keep(Quote(n), Backup(n));
    var posted=Charge(value);
    return value;
}
public int Clean(int n) { return n; }
"""


def invoke(*args, launcher=DLL, error=None):
    p = subprocess.run([*launcher, *args], cwd=work, capture_output=True)
    if error is None:
        assert p.returncode == 0 and not p.stderr, (args, p.stderr[:500])
    else:
        assert p.returncode == 1 and not p.stdout, (args, p.returncode, p.stdout[:100], p.stderr[:500])
        assert b"MS5299" in p.stderr and error.encode() in p.stderr, (args, p.stderr[:500])
    return p.stdout


def package(source, launcher=DLL):
    (work / "Shop.gv").write_text(source, encoding="utf-8")
    data = invoke("package", "Shop.gv", launcher=launcher)
    (work / "shop.json").write_bytes(data)
    return data


def pin(data):
    return hashlib.sha256(data).hexdigest().upper()


def compact(obj):
    return json.dumps(obj, separators=(",", ":")).encode()


with TemporaryDirectory(prefix="give-effects-") as folder:
    work = Path(folder)
    inspect = ("inspect-effects", "shop.json", "Shop.Pay")
    prior = work / "prior.json"
    checked = (*inspect, "--ceiling", prior.name)
    data = package(SOURCE, launcher=GIVE)
    raw = invoke(*inspect, launcher=GIVE)
    assert raw.endswith(b"\n") and raw.count(b"\n") == 1, "Expected one inspection line"
    report = json.loads(raw)
    contract = report["contract"]
    assert set(report) == {"schema", "packageSha256", "contractSha256", "contract", "evidence"}
    assert report["schema"] == "give.inspect-effects.v1"
    assert report["packageSha256"] == pin(data)
    assert report["contractSha256"] == pin(compact(contract))
    assert contract["schema"] == "give.effects.v1" and contract["export"] == "Shop.Pay"
    backup, charge, quote = contract["operations"]
    assert [op["name"] for op in (backup, charge, quote)] == [
        "host.Shop.Backup", "host.Shop.Charge", "host.Shop.Quote"]
    assert charge["groups"] == ["audit", "post"] and charge["resource"] == "bank"
    assert len(report["evidence"]) == 3
    for op, evidence in zip(contract["operations"], report["evidence"]):
        assert evidence["name"] == op["name"]
        site, = evidence["sites"]
        step = next(b["exports"][0] for b in json.loads(data)["bodies"]
                    if b["exports"][0]["name"] == site["body"])["plan"]["steps"][site["slot"]-1]
        assert step["activity"]["name"] == op["name"]
        assert site["possible"] == op["possible"] == (op is not backup)
        assert site["guards"] == step["activity"]["guards"]
    clean = json.loads(invoke("inspect-effects", "shop.json", "Shop.Clean"))
    assert clean["contract"]["operations"] == clean["evidence"] == []
    prior.write_bytes(compact(contract))
    assert invoke(*checked, launcher=GIVE) == raw == invoke(*inspect)
    # Pin the canonical package rather than the input file's whitespace.
    (work / "shop.json").write_bytes(data + b"\n")
    assert invoke(*inspect) == raw
    package(SOURCE.replace("n+1", "n+2"))
    arithmetic = json.loads(invoke(*checked))
    assert arithmetic["contractSha256"] == report["contractSha256"]
    assert arithmetic["packageSha256"] != report["packageSha256"]
    package(SOURCE.replace("Backup(n)", "0"))
    assert len(json.loads(invoke(*checked))["contract"]["operations"]) == 2
    package(SOURCE.replace("n+1", "n+spare"))
    invoke(*checked, error="Previously dormant")
    package(SOURCE.replace("return value;", "var logged=Log(posted); return value;"))
    invoke(*checked, error="host.Shop.Log")
    package(SOURCE.replace("post,audit", "post,other"))
    invoke(*checked, error="host.Shop.Charge")
    package(SOURCE)
    invoke("inspect-effects", "shop.json", "Shop.Keep", error="private")
    invoke("inspect-effects", "shop.json", "Shop.Clean", "--ceiling", prior.name, error="signature")
    invoke(*inspect, "--other", prior.name, error="Expected inspect-effects")
    invoke(*inspect, "--ceiling", error="Expected inspect-effects")
    invoke(*checked, "--ceiling", prior.name, error="Expected inspect-effects")

    # No additions, including an ignored callback, against a smaller ceiling.
    prior.write_bytes(compact(dict(contract, operations=[quote, charge])))
    invoke(*checked, error="host.Shop.Backup")
    prior.write_bytes(compact(dict(contract, operations=[quote, dict(charge, groups=["post", "audit"]), backup])))
    assert invoke(*checked) == raw
    encoded = compact(contract)
    bad = [
        raw, b"null", b"{}", encoded + b"{}",
        encoded.replace(b'"schema":', b'"schema":"give.effects.v1","schema":'),
        encoded.replace(b'"possible":false', b'"possible":true,"possible":false'),
        encoded.replace(b"Shop.Pay", b"Shop.\xff"),
        encoded.replace(b'"groups":null,', b''),
        encoded.replace(b'"resource":null,', b''),
        encoded.replace(b'"possible":false', b'"possible":null'),
        encoded.replace(b',"possible":false', b''),
    ]
    for change in (dict(schema="give.effects.v2"), dict(grants=[]), dict(inputs=["long"]),
                   dict(output="text"), dict(operations=None), dict(operations=[None]),
                   dict(operations=[backup, charge, quote, quote]), dict(operations=[quote] * 1025)):
        bad.append(compact(dict(contract, **change)))
    for change in (dict(effect="Read"), dict(effect="pure"), dict(effect=1), dict(inputs=None),
                   dict(inputs=[None]), dict(groups=[]), dict(resource="other"), dict(possible="true"),
                   dict(output="long"), dict(scope="untrusted"), dict(name="host.Shop.quote")):
        bad.append(compact(dict(contract, operations=[backup, charge, dict(quote, **change)])))
    # An invalid unused allowance must fail even when everything demanded fits.
    for extra in (dict(charge, name="host.Other.Post", groups=["post", "post"]),
                  dict(charge, name="host.Other.Post", groups=None),
                  dict(quote, name="host.Other.Quote", inputs=["view"])):
        bad.append(compact(dict(contract, operations=[backup, charge, quote, extra])))
    for value in bad:
        prior.write_bytes(value)
        invoke(*checked, error="MS5299")
    for file, args in [(prior, checked), (work / "shop.json", inspect)]:
        with file.open("wb") as f:
            f.truncate((16 << 20) + 1)
        invoke(*args, error="Malformed give.effects.v1 contract" if file == prior else "Malformed entry package")
    (work / "shop.json").write_bytes(data[:-1])
    invoke(*inspect, error="Malformed entry package")
    print(f"PASS inspect-effects CLI, canonical pins, relinks, ceilings, {len(bad)} rejected documents and input limits")
