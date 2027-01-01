# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the distributed VSIX against the checkout without installing or running it."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile

EDITOR = Path(__file__).resolve().parent
ROOT = EDITOR.parents[1]
CLIENT = EDITOR / "client"
UNICODE = ROOT / "Experiments/ConsolePortable/Unicode-LICENSE.txt"
PROJECT = {
    "LICENSE.txt": ROOT / "LICENSE",
    "NOTICE.txt": ROOT / "NOTICE",
    "icon.png": CLIENT / "icon.png",
    "server/Unicode-LICENSE.txt": UNICODE,
    "server/tools/Unicode-LICENSE.txt": UNICODE,
}

# The Workbench assembler can verify the extension without a local npm install.
# Review the files in each locked package before changing its expected hashes.
MICROSOFT = "ec9ee83580841e8eb687aca9867f221503809ba6426c7f876ede17d91b9fcfd0"
NOTICES = "a89123562fe364dc8e969e85614eb6c1f8452afe131d6e42bd1314bb2d092b04"
PACKAGES = {
    "balanced-match": {"LICENSE.md": "a1bd5deadb6a06dd74efa852c1b8b23f63b67f2214fbe9c8bd591da51da69268"},
    "brace-expansion": {"LICENSE": "68f12f6e2c33688699249c01d8f9623c534da20aa71989c57b061b7bc1676d14"},
    "minimatch": {"LICENSE": "d11323827fa4edeaafc437cc5b91b6971b335f0127efeeb42bf5122fe8657e8f"},
    "semver": {"LICENSE": "4ec3d4c66cd87f5c8d8ad911b10f99bf27cb00cdfcff82621956e379186b016b"},
    "vscode-jsonrpc": {"License.txt": MICROSOFT, "thirdpartynotices.txt": NOTICES},
    "vscode-languageclient": {"License.txt": MICROSOFT},
    "vscode-languageserver-protocol": {
        "License.txt": MICROSOFT,
        "thirdpartynotices.txt": "9265d27cf75775aa5ae19c5ba01846fb70ecd5121f8c39c81bef7e03f007072c",
    },
    "vscode-languageserver-types": {"License.txt": MICROSOFT, "thirdpartynotices.txt": NOTICES},
}


def verify(archive):
    names = set(archive.namelist())
    if len(names) != len(archive.infolist()):
        raise ValueError("Duplicate VSIX member")

    def read(name):
        if name not in names:
            raise ValueError("Missing VSIX member " + name)
        return archive.read(name)

    manifest = ElementTree.fromstring(read("extension.vsixmanifest"))
    license_path = "extension/LICENSE.txt"
    assets = [e.get("Path") for e in manifest.iterfind(".//{*}Asset")
              if e.get("Type") == "Microsoft.VisualStudio.Services.Content.License"]
    if manifest.findtext(".//{*}License") != license_path or assets != [license_path]:
        raise ValueError("Expected the VSIX manifest to reference " + license_path)
    meta = json.loads(read("extension/package.json"))
    if meta.get("license") != "Apache-2.0" or meta.get("icon") != "icon.png":
        raise ValueError("Unexpected editor license or publisher icon")
    for path, source in PROJECT.items():
        if read("extension/" + path) != source.read_bytes():
            raise ValueError("Mismatched VSIX member " + path)

    lock = json.loads((CLIENT / "package-lock.json").read_bytes())["packages"]
    shipped = {name.split("/")[2] for name in names if name.startswith("extension/node_modules/")}
    expected = {key.removeprefix("node_modules/") for key, item in lock.items() if key and not item.get("dev")}
    if shipped != expected or expected != PACKAGES.keys():
        raise ValueError("Review the VSIX dependency list and notices against package-lock.json")
    for name, notices in PACKAGES.items():
        package = "node_modules/" + name
        prefix = "extension/" + package + "/"
        info = json.loads(read(prefix + "package.json"))
        if info.get("name") != name or any(info.get(key) != lock[package][key] for key in ("version", "license")):
            raise ValueError("Unexpected VSIX package version or license for " + name)
        for path, digest in notices.items():
            if sha256(read(prefix + path)).hexdigest() != digest:
                raise ValueError("Mismatched npm notice " + prefix + path)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("vsix", type=Path)
    with ZipFile(parser.parse_args().vsix) as package:
        verify(package)
    print(f"PASS VSIX manifest, project notices, icon, Unicode and {len(PACKAGES)} npm dependencies")
