# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Maintainer-only packaging for one pinned Mac arm64 Native AOT profile."""
from pathlib import Path
import shutil
import subprocess
import sys
from assemble import EXAMPLES, PROJECT, check_notices, require

HERE = Path(__file__).resolve().parent
VERSION = "10.0.1"
STATIC = ("libSystem.Native.a libSystem.IO.Compression.Native.a libSystem.Net.Security.Native.a "
          "libSystem.Security.Cryptography.Native.Apple.a libbootstrapper.o libRuntime.WorkstationGC.a "
          "libeventpipe-disabled.a libstandalonegc-disabled.a libaotminipal.a libstdc++compat.a "
          "libz.a libbrotlienc.a libbrotlidec.a libbrotlicommon.a").split()


def prepare(kit, obj, packages, output, console_obj):
    check_notices(kit)
    runtime = packages / "microsoft.netcore.app.runtime.nativeaot.osx-arm64" / VERSION
    rid = runtime / "runtimes/osx-arm64"
    compiler = packages / "runtime.osx-arm64.microsoft.dotnet.ilcompiler" / VERSION
    folder = obj / "obj/NumericHost/release_osx-arm64"
    profile = (folder / "native/GiveApp.ilc.rsp").read_text(encoding="utf-8-sig").splitlines()
    require(Path(profile[0]) == folder / "GiveApp.dll" and profile[1].startswith("-o:") and
            profile[2].startswith("-r:") and profile[2].endswith("/GiveNumeric.dll"), "Unexpected ILC command")
    for flag in ("--targetos:osx", "--targetarch:arm64", "--parallelism:1", "--feature:System.Globalization.Invariant=true"):
        require(flag in profile, f"Missing {flag}")
    shutil.copytree(kit / "libexec", output / "libexec")
    for name in ("give", *PROJECT):
        shutil.copy2(kit / name, output / name)
    for example in EXAMPLES:
        shutil.copytree(kit / example, output / example)
    tools = output / "native-tools"
    tools.mkdir()
    shutil.copy2(HERE / "native.sh", tools / "compile")
    (tools / "compile").chmod(0o755)
    shutil.copy2(folder / "GiveApp.dll", tools)
    # No customer kernel, project, NuGet paths or absolute host paths survive.
    options = ["profile/GiveApp.dll", "-o:app.o", "-r:GiveNumeric.dll"]
    for option in profile[3:]:
        if option.startswith("-r:"):
            dll = Path(option[3:])
            require(dll.parent in (rid / "lib/net10.0", rid / "native") and dll.suffix == ".dll",
                    f"Unexpected input {dll}")
            shutil.copy2(dll, tools)
            option = "-r:profile/" + dll.name
        elif option.startswith("--exportsfile:"):
            option = "--exportsfile:app.exports"
        else:
            require(option.startswith("-") and "/" not in option and "\\" not in option, f"Bad option {option}")
        options.append(option)
    (tools / "compile.rsp").write_text("\n".join(options) + "\n")
    app = ["GiveConsole.dll", "-o:app.o", "-r:Monad.Runtime.dll", *options[3:]]
    (tools / "application.rsp").write_text("\n".join(app) + "\n")
    for name in STATIC:
        shutil.copy2(rid / "native" / name, tools)
    flags = ["app.o", "-o", "app", "-exported_symbols_list", "app.exports", "-dead_strip",
             "-dead_strip_dylibs", *("profile/" + name for name in STATIC),
             "-ldl", "-lobjc", "-lswiftCore", "-lswiftFoundation",
             "-licucore", "-lm", "-framework", "CoreFoundation", "-framework", "CryptoKit",
             "-framework", "Foundation", "-framework", "Network", "-framework", "Security", "-framework", "GSS"]
    (tools / "link.rsp").write_text("\n".join(flags) + "\n")
    console = console_obj / "obj/ConsolePlayer/release_osx-arm64/native"
    config = (console / "GiveConsole.ilc.rsp").read_text(encoding="utf-8-sig").splitlines()
    for flag in ("--targetos:osx", "--targetarch:arm64", "--parallelism:1", "--feature:System.Globalization.Invariant=true"):
        require(flag in config, f"Unexpected Console profile, missing {flag}")
    require(f"-r:{rid}/lib/net10.0/System.Private.CoreLib.dll" in config or
            f"-r:{rid}/native/System.Private.CoreLib.dll" in config, "Console player runtime mismatch")
    for name in ("GiveConsole.o", "GiveConsole.exports"):
        shutil.copy2(console / name, tools)
    console_flags = ["profile/GiveConsole.o", "-o", "app", "-exported_symbols_list", "profile/GiveConsole.exports",
                     "-sectcreate", "__TEXT", "__give_plan", "program.json", *flags[5:]]
    (tools / "console.rsp").write_text("\n".join(console_flags) + "\n")
    for name in ("ilc", "libclrjit_universal_arm64_arm64.dylib", "libjitinterface_arm64.dylib"):
        image = tools / name
        shutil.copy2(compiler / "tools" / name, image)
        for line in subprocess.check_output(["otool", "-L", image], text=True).splitlines()[1:]:
            dep = line.split()[0]
            require(dep.startswith(("/System/Library/", "/usr/lib/")) or dep == "@rpath/" + name, dep)
    # This pinned runtime and ILCompiler share the .NET MIT license.
    shutil.copy2(runtime / "LICENSE.TXT", tools)
    shutil.copy2(runtime / "THIRD-PARTY-NOTICES.TXT", tools)
    shutil.copy2(compiler / "THIRD-PARTY-NOTICES.TXT", tools / "ILC-NOTICES.TXT")
    shutil.copy2(HERE / "Native.md", output)
    (output / "Start.md").write_text("For optional single-file output, see [Native.md](Native.md).\n\n" +
        (kit / "Start.md").read_text().replace("**Give Mac**", "**Give Native**")
        .replace("This kit doesn't install or run a native\nlinker.", "Only the optional native command uses Apple Command Line Tools."))
    check_notices(output, native=True)


if __name__ == "__main__":
    prepare(*(Path(p).resolve() for p in sys.argv[1:]))
