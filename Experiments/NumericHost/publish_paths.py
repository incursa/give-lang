# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the publisher with a fake dotnet and no host library lookups."""
from contextlib import redirect_stderr, redirect_stdout
from hashlib import sha256
from io import BytesIO, TextIOWrapper
import json
import os
from pathlib import Path
import platform
import runpy
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

publisher = Path(__file__).with_name("publish.py")
arm = "/opt/homebrew/opt/"
intel = "/usr/local/opt/"
ssl = "openssl@3/lib"
brotli = "brotli/lib"
app = "GiveApp.exe" if os.name == "nt" else "GiveApp"


def replace_api(folder, **changes):
    path = folder / "api.json"
    api = json.loads(path.read_bytes())
    api.update(changes)
    path.write_text(json.dumps(api))


class PublishPaths(unittest.TestCase):
    def publish(self, *, target="aot", host="darwin", machine="arm64", present=(),
                explicit=None, error=b"", output=b"build log\n", frozen=False, arrays=False,
                prepare=None, installed=None, refusal=None):
        env = {"GIVE_NUGET_SOURCE": "empty feed", "GIVE_RUNTIME_VERSION": "10.0.10"}
        if explicit is not None:
            env["LIBRARY_PATH"] = explicit
        real_dir = Path.is_dir
        probes = []

        def is_dir(path):
            if path.as_posix().startswith((arm, intel)):
                probes.append(path.as_posix())
                return path.as_posix() in present
            return real_dir(path)

        children = []

        def dotnet(cmd, **kw):
            self.assertEqual(cmd[0], "dotnet")
            children.append(dict(kw.get("env", os.environ)))
            if len(children) == 1:
                if arrays:
                    self.assertEqual(cmd[2], "build-arrays")
                    self.assertEqual(cmd[-2:], ["--cpu-catalog", Path("targets file.json")])
                    lib = cmd[4]
                    lib.mkdir()
                    (lib / "GiveArrays.dll").touch()
                    (lib / "api.json").write_text('{"inputs":4,"output":"int"}')
                else:
                    self.assertEqual(cmd[2], "build-frozen" if frozen else "compile-plan")
                    if not frozen:
                        self.assertEqual(cmd[3:5], ["--target", "cil,wasm"])
                    lib = cmd[-1]
                    lib.mkdir()
                    (lib / "GiveNumeric.dll").write_bytes(b"cil")
                    (lib / "GiveNumeric.wasm").write_bytes(b"wasm")
                    (lib / "api.json").write_text(json.dumps(dict(
                        schema="give.numeric.v1", assembly="GiveNumeric", type="Give.Generated.Numeric",
                        method="Run", wasmExport="run", leaves=[], output="int",
                        planSha256=sha256(b"normalized" if frozen else b"plan").hexdigest(),
                        assemblySha256=sha256(b"cil").hexdigest(), wasmSha256=sha256(b"wasm").hexdigest())))
                    if prepare:
                        prepare(lib)
                return subprocess.CompletedProcess(cmd, 0)
            self.assertEqual(cmd[1], "publish")
            self.assertEqual(cmd[2].name, "ArrayHost.fsproj" if arrays else "NumericHost.csproj")
            self.assertEqual(cmd[cmd.index("--source") + 1], "empty feed")
            self.assertIn("-p:RuntimeFrameworkVersion=10.0.10", cmd)
            self.assertIn("-p:PublishAot=" + str(target == "aot").lower(), cmd)
            stage = cmd[cmd.index("-o") + 1]
            stage.mkdir()
            if not arrays:
                (stage / app).write_bytes(b"app")
                if target == "jit":
                    (stage / "GiveNumeric.dll").write_bytes(b"cil")
                    (stage / "GiveApp.dll").write_bytes(b"host")
                    (stage / "GiveApp.runtimeconfig.json").write_text("{}")
                    (stage / "GiveApp.deps.json").write_text('{"libraries":{"GiveNumeric/1.0.0.0":{}}}')
                if installed:
                    installed(stage)
            return subprocess.CompletedProcess(cmd, 7 if error else 0, output, error)

        with TemporaryDirectory() as directory:
            dest = Path(directory) / "new"
            plan = Path(directory) / "plan.json"
            plan.write_bytes(b"plan")
            args = [str(publisher), str(plan), target, str(dest)]
            if arrays:
                args.extend(["--arrays", "--cpu-catalog", "targets file.json"])
            if frozen:
                args.extend(["--reader-pin", "pin"])
            out, err = TextIOWrapper(BytesIO()), TextIOWrapper(BytesIO())
            with (patch.dict(os.environ, env, clear=True), patch.object(sys, "argv", args),
                  patch.object(sys, "platform", host), patch.object(platform, "machine", return_value=machine),
                  patch.object(Path, "is_dir", is_dir), patch.object(subprocess, "run", dotnet),
                  redirect_stdout(out), redirect_stderr(err)):
                if refusal:
                    with self.assertRaisesRegex(SystemExit, refusal):
                        runpy.run_path(str(publisher))
                    self.assertEqual(list(dest.parent.iterdir()), [plan])
                    self.assertEqual(len(children), 2 if installed else 1)
                    return
                if error:
                    with self.assertRaises(SystemExit) as raised:
                        runpy.run_path(str(publisher))
                    self.assertEqual(raised.exception.code, 7)
                    err.flush()
                    self.assertIn(f"Target '{target}' failed during dotnet publish".encode(), err.buffer.getvalue())
                else:
                    runpy.run_path(str(publisher))
                self.assertEqual(dict(os.environ), env)
            self.assertCountEqual(dest.parent.iterdir(), [plan] if error else [plan, dest])
            self.assertEqual(children[0], env)
            self.assertEqual(len(children), 1 if target == "wasm" else 2)
            if target != "aot" or host != "darwin":
                self.assertEqual(probes, [])
                self.assertEqual(children[-1], env)
            else:
                self.assertEqual({k: v for k, v in children[-1].items() if k != "LIBRARY_PATH"},
                                 {k: v for k, v in env.items() if k != "LIBRARY_PATH"})
                out.flush()
                err.flush()
                self.assertIn(output, out.buffer.getvalue())
                self.assertIn(error, err.buffer.getvalue())
            return children[-1].get("LIBRARY_PATH"), err.buffer.getvalue()

    def test_joint_manifest(self):
        for target, change, diagnostic in [
            ("jit", lambda d: (d / "GiveNumeric.wasm").unlink(), "GiveNumeric.wasm"),
            ("aot", lambda d: (d / "GiveNumeric.dll").write_bytes(b"other"), "different digest"),
            ("wasm", lambda d: (d / "GiveNumeric.dll").unlink(), "GiveNumeric.dll"),
            ("jit", lambda d: (d / "GiveNumeric.wasm").write_bytes(b"other"), "different digest"),
            ("jit", lambda d: (d / "api.json").unlink(), "readable compiler api.json"),
            ("aot", lambda d: (d / "api.json").write_text("broken"), "readable compiler api.json"),
            ("jit", lambda d: (d / "api.json").write_text("[]"), "manifest object"),
            ("jit", lambda d: replace_api(d, planSha256=""), "plan digest"),
            ("jit", lambda d: replace_api(d, planSha256="a" * 64), "plan.json with a different digest"),
            ("jit", lambda d: replace_api(d, method="Other"), "Give.Generated.Numeric.Run"),
            ("jit", lambda d: replace_api(d, schema="give.numeric.v3"), "Give.Generated.Numeric.Run"),
            ("jit", lambda d: replace_api(d, leaves=["int"] * 65), "64 numeric input cells"),
            ("aot", lambda d: replace_api(d, leaves=["text"]), "64 numeric input cells"),
            ("aot", lambda d: replace_api(d, output="ulong"), "64 numeric input cells")
        ]:
            with self.subTest(target=target, diagnostic=diagnostic):
                self.publish(target=target, prepare=change, refusal=diagnostic)
        self.publish(target="jit", prepare=lambda d: replace_api(
            d, schema="give.numeric.v2", output="ulong", leaves=["bit", "int", "ulong"]))

    def test_wrong_deployment(self):
        def stale(folder):
            (folder / "lib").mkdir()
            (folder / "lib/monad.compiler.dll").touch()

        for target, change, diagnostic in [
            ("jit", lambda d: (d / "GiveNumeric.dll").write_bytes(b"wrong"), "different digest"),
            ("jit", lambda d: (d / "Monad.MapExecution.dll").touch(), "Monad.MapExecution.dll"),
            ("jit", stale, "monad.compiler.dll"),
            ("jit", lambda d: (d / "GiveNumeric.wasm").touch(), "GiveNumeric.wasm"),
            ("jit", lambda d: (d / app).unlink(), "GiveApp"),
            ("jit", lambda d: (d / "GiveApp.dll").unlink(), "GiveApp.dll"),
            ("jit", lambda d: (d / "GiveApp.runtimeconfig.json").unlink(), "GiveApp.runtimeconfig.json"),
            ("jit", lambda d: (d / "GiveApp.deps.json").write_text("broken"), "library list"),
            ("jit", lambda d: (d / "GiveApp.deps.json").write_text('{"libraries":{}}'), "requires GiveNumeric"),
            ("jit", lambda d: (d / "GiveApp.deps.json").write_text(
                '{"libraries":{"GiveNumeric/1":{},"Monad.Computation/1":{}}}'), "Monad.Computation"),
            ("aot", lambda d: (d / "program.json").touch(), "program.json"),
            ("aot", lambda d: (d / app).unlink(), "did not produce GiveApp"),
            ("aot", lambda d: (d / app).write_bytes(b""), "did not produce GiveApp"),
            ("aot", lambda d: (d / "GiveApp.dll").touch(), "managed host"),
            ("aot", lambda d: (d / "GiveApp.runtimeconfig.json").touch(), "managed host"),
            ("aot", lambda d: (d / "GiveNumeric.dll").touch(), "managed host"),
        ]:
            with self.subTest(target=target, diagnostic=diagnostic):
                self.publish(target=target, installed=change, refusal=diagnostic)

    def test_sdk_link_refusals(self):
        sdk = runpy.run_path(str(publisher.parent.parent / "OfflineKit/sdk_aot.py"))
        for program, change, diagnostic in [
            ("numeric", lambda d: replace_api(d, input="long"), "int main"),
            ("numeric", lambda d: replace_api(d, planSha256="a" * 64), "plan.json with a different digest"),
            ("numeric", lambda d: replace_api(d, target="wasm"), "matching CIL manifest"),
            ("numeric", lambda d: replace_api(d, file="Other.dll"), "matching CIL manifest"),
            ("numeric", lambda d: replace_api(d, imageSha256="0" * 64), "matching CIL manifest"),
            ("numeric", lambda d: (d / "GiveNumeric.dll").write_bytes(b"wrong"), "different digest"),
            ("console", lambda d: (d / "GiveConsole.dll").unlink(), "GiveConsole.dll"),
            ("console", lambda d: (d / "Monad.Runtime.dll").unlink(), "Monad.Runtime.dll"),
            ("console", lambda d: (d / "Monad.Runtime.dll").write_bytes(b""), "Monad.Runtime.dll"),
            ("console", lambda d: replace_api(d, output="text"), "closed Console main"),
        ]:
            with self.subTest(program=program, diagnostic=diagnostic), TemporaryDirectory() as directory:
                plan = Path(directory) / "plan.json"
                plan.write_bytes(b"plan")

                def compile_cil(cmd, **kwargs):
                    self.assertEqual(cmd[2:5], ["compile-plan", "--target", "cil"])
                    image = cmd[-1]
                    image.mkdir()
                    name = "GiveNumeric.dll" if program == "numeric" else "GiveConsole.dll"
                    (image / name).write_bytes(b"cil")
                    if program == "console":
                        (image / "Monad.Runtime.dll").write_bytes(b"runtime")
                    digest = sha256(b"cil").hexdigest()
                    (image / "api.json").write_text(json.dumps(dict(
                        schema="give.compilation.v1", program=program, target="cil", file=name, input="int",
                        output="int", planSha256=sha256(b"plan").hexdigest(), imageSha256=digest, cilSha256=digest)))
                    change(image)
                    return subprocess.CompletedProcess(cmd, 0, b"", b"")

                with patch.object(subprocess, "run", side_effect=compile_cil) as invoke:
                    with self.assertRaisesRegex(SystemExit, diagnostic):
                        sdk["main"]("driver", "compile-plan", plan, Path(directory) / "native")
                    self.assertEqual(invoke.call_count, 1)
                    self.assertEqual(list(Path(directory).iterdir()), [plan])

    def test_sdk_console_staging(self):
        sdk = runpy.run_path(str(publisher.parent.parent / "OfflineKit/sdk_aot.py"))
        cil = sha256(b"cil").hexdigest()
        plan = sha256(b"generated from source").hexdigest()

        def dotnet(cmd, **kwargs):
            if cmd[1] == "publish":
                self.assertIn("-p:PublishAot=true", cmd)
                self.assertEqual(cmd[2].name, "Console.csproj")
                output = cmd[cmd.index("-o") + 1]
                output.mkdir()
                if outcome != "missing":
                    (output / app.replace("GiveApp", "GiveConsole")).write_bytes(b"native")
                if outcome == "managed":
                    (output / "GiveConsole.dll").write_bytes(b"cil")
            else:
                self.assertEqual(cmd[2:5], ["compile", "--target", "cil"])
                image = cmd[-1]
                image.mkdir()
                (image / "GiveConsole.dll").write_bytes(b"cil")
                (image / "Monad.Runtime.dll").write_bytes(b"runtime")
                (image / "api.json").write_text(json.dumps(dict(
                    schema="give.compilation.v1", program="console", target="cil", file="GiveConsole.dll",
                    input=None, output="int", planSha256=plan, imageSha256=cil, cilSha256=cil)))
            return subprocess.CompletedProcess(cmd, 0, b"", b"")

        for outcome, diagnostic in [("missing", "did not produce GiveConsole"), ("managed", "managed host"),
                                    ("native", None)]:
            with (self.subTest(outcome=outcome), TemporaryDirectory() as directory,
                  patch.object(subprocess, "run", side_effect=dotnet) as invoke,
                  patch.object(sys, "platform", "linux"), redirect_stdout(TextIOWrapper(BytesIO()))):
                root = Path(directory)
                source = root / "app.gv"
                source.write_text("source")
                target = root / "native"
                if diagnostic:
                    with self.assertRaisesRegex(SystemExit, diagnostic):
                        sdk["main"]("driver", "compile", source, target)
                    self.assertEqual(list(root.iterdir()), [source])
                else:
                    sdk["main"]("driver", "compile", source, target)
                    self.assertCountEqual(target.iterdir(), [target / app, target / "api.json"])
                    api = json.loads((target / "api.json").read_bytes())
                    self.assertEqual((api["planSha256"], api["cilSha256"], api["imageSha256"]),
                                     (plan, cil, sha256(b"native").hexdigest()))
                    with self.assertRaisesRegex(SystemExit, "new directory"):
                        sdk["main"]("driver", "compile", source, target)
                    self.assertEqual((target / app).read_bytes(), b"native")
                self.assertEqual(invoke.call_count, 2)

    def test_array_targets(self):
        self.publish(target="jit", arrays=True)
        self.publish(target="aot", arrays=True, present=[arm + ssl])
        self.publish(target="aot", arrays=True, error=b"failed publication")

    def test_explicit_first_and_no_duplicate(self):
        supplied = os.pathsep.join(["custom path", "", arm + ssl, "another"])
        result, _ = self.publish(present=[arm + ssl, arm + brotli], explicit=supplied, frozen=True)
        self.assertEqual(result, supplied + os.pathsep + arm + brotli)

    def test_architecture_order(self):
        for machine, first, second in [("arm64", arm, intel), ("x86_64", intel, arm)]:
            paths = [first + ssl, first + brotli, second + ssl, second + brotli]
            result, _ = self.publish(machine=machine, present=paths)
            self.assertEqual(result, os.pathsep.join(paths))

    def test_optional_directories(self):
        self.assertIsNone(self.publish()[0])
        self.assertEqual(self.publish(explicit="custom")[0], "custom")
        self.assertEqual(self.publish(explicit="", present=[intel + ssl])[0], intel + ssl)

    def test_unchanged(self):
        self.publish(target="jit", explicit="jit")
        self.publish(target="wasm")
        self.publish(host="linux", explicit="linux")

    def test_failed_sdk(self):
        for target in ("jit", "aot"):
            with self.subTest(target=target):
                self.publish(target=target, host="linux", error=b"SDK failure")

    def test_linker_hint(self):
        missing = b"ld: library 'ssl' not found\n"
        self.assertIn(b"LIBRARY_PATH", self.publish(error=missing)[1])
        self.assertIn(b"LIBRARY_PATH", self.publish(error=b"ld: library 'crypto' not found")[1])
        log = b"ld: library not found for -lbrotlidec\n"
        self.assertIn(b"LIBRARY_PATH", self.publish(output=log, error=b"publish failed\n")[1])
        self.assertNotIn(b"LIBRARY_PATH", self.publish(error=b"ld: library 'foo' not found\n")[1])
        self.assertNotIn(b"LIBRARY_PATH", self.publish(output=missing)[1])


if __name__ == "__main__":
    unittest.main()
