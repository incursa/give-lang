# Offline developer kit for Apple silicon

Start with the [unpacked kit guide](Start.md). The **Give Mac** folder
contains `give`, `libexec`, `Assembly`, `Queues`, `Labels`, `Seats`, `Text`, `Bitsets`, `Kiosk`, `Split`, `Chain`, `Units` and the guide. **Give Native** adds
a [native producer](Native.md) and its profile. Either kit works from any
directory. Keep the supplied folder intact. No global installation, editor,
package download, .NET CLI, C# project, Python or Node is needed to develop
or run a Give program with these tools.

To package **Give for Mac** with the Give Native kit, a private VS Code
launcher and offline browser examples, follow the
[Workbench assembly guide](Workbench/README.md).

| Command | What the developer gets | What the recipient needs |
| --- | --- | --- |
| [Inspect or test a component](Start.md#pass-a-bill-of-parts-between-two-libraries) | Public types, typed input and saved tests for pure functions with multiple libraries | The kit and source or pinned dependencies |
| `give new .` | Editable Console and price programs with v3 projects and saved cases | The kit to edit and compile |
| `give build Price.gv Shop` | A new folder with a launcher, checked Give plan, player and runtime | The whole Shop folder |
| `give cil Price.gv GiveNumeric.dll` | A managed library using the existing [numeric ABI](../NumericHost/README.md) | A compatible .NET consumer |
| `give compile --target cil Hello.gv Greeting` | .NET application with the Give runtime library | A .NET 10 runtime |
| `give compile --target aot --source Rates.gv Kiosk.gv Shop` | Standalone Native AOT app compiled from CIL | The executable on a compatible Mac |
| `give compile --target wasm --source Rates.gv Kiosk.gv Web` | WebAssembly module and Node host | Node with WebAssembly support |
| `give native --player Hello.gv Legacy` | A precompiled checked player with an embedded Console plan | The executable on a compatible Mac |
| `give native Price.gv Price` | One Mach-O executable reading signed integer rows | The executable on a compatible Mac |
| `give targets --source Length.gv Bench.gv Export` | The numeric DLL, Wasm module and api.json | A [.NET or Wasm host](../NumericHost/README.md) |
| `give native --source Length.gv Bench.gv Convert` | A single native program for the same saved pair | The executable on a compatible Mac |
| `give package` and `give run-columns` | A [two-file bitset program](../../examples/bitset/README.md) with in-memory CIL execution | The kit and retained package |

The same [compilation command](#build-the-shop-from-a-checkout) works from a checkout.
The kit launcher resolves tools relative to itself and restricts its utility
search to macOS system directories. The Give compiler and checked player
use C# and their own bundled .NET runtime. The compiled shop runs independently.

## Mac requirements

Use an Apple silicon Mac. The Mach-O load commands for the bundled runtime,
tools and generated executable specify macOS 12.0. That's the linker target.
The tested system was macOS 27.2.1 (26B131), arm64. To produce a Native AOT executable in
the kit, Apple's Command Line Tools provide the SDK and the system linker.
Running the output needs no developer tools. We haven't validated an older
OS or an Intel Mac. The optional editor is separate from these kits.

## What runs

[Tool](Tool/Program.cs) calls `GiveProject.LoadStandalone` and the normal v3
analysis. It honors a present adjacent project and accepts a bare .gv file.
[Test cases](Tool/Cases.cs) use `give.tests.v1` with 1 to 256 cases and a
1 MiB file and captured-output limit. [Session](Session.cs) reopens each
plan through its standard validating reader. A Console entry has only the
built-in Console authority. The same source is linked into [Player](Player/Program.cs)
without a compiler reference. The player reads libexec/program.json relative
to the executable. It doesn't search the working directory. Treat kit and app
folders as executable software.

The builder stages a sibling directory, checks SHA-256 while copying the
prebuilt player inventory, writes the plan and moves the completed folder
to a new name. These hashes catch damaged files. They aren't a signature.
The output carries one copy of the runtime. The compiler, developer commands,
samples, editor and source are absent. Preserve the relative link to
libexec/run when moving the folder.

## Licenses and notices

Give Mac and Give Native include the project [license](../../LICENSE)
and [notice](../../NOTICE). The player inventory covers copies in `libexec`,
the [Unicode notice](../ConsolePortable/Unicode-LICENSE.txt) and the matching
.NET runtime's license and third-party notices. The bitset lesson carries
[Anomaly's MIT notice](../../examples/bitset/LICENSE-Anomaly.txt).

Give Native also carries the Native AOT runtime and compiler notices in
`native-tools`. Keep the [app notices](Native.md#build-a-standalone-console-app)
with a native executable you distribute. The [Workbench](Workbench/README.md)
includes separate notices for the editor and its runtime.

## One editable library

Follow the [split shop](Start.md#put-the-price-calculation-in-a-library).
`check`, `test`, `run`, `build` and `native` accept `--source LIBRARY.gv PROGRAM.gv`.
The shop folders in this checkout are packaging inputs.
[Assembly](assemble.py) copies each Kiosk.gv.json.in to Kiosk.gv.json in
its runnable sample. The caller needs a matching v3 project. The adjacent library project is
optional. The [saved-file reader](../Library/ReplayFiles.cs) checks each
selected file and keeps its absolute path and role for diagnostics.
The parsed caller imports determine the binding. Each command binds once.
A failed binding never falls back to a different route.

For Console, [GivePackage.BindConsole](../../Compiler/GivePackage.Console.cs)
checks both sources, including dormant host declarations. The kit requires
an imported declaration visible from the selected library. The caller owns
all Console effects. `test` reads PROGRAM.gv.tests.json. `build` and `native`
use the same closed package without keeping paths to editable dependencies.
A source edit takes effect on the next command. [Pair checks](split_checks.py)
compare the original package with both handoffs, exercise both revisions,
and distinguish two files with the same name. Input files are read from
disk in sequence. Save both before starting a command.

[Separate layout and pricing](Start.md#give-two-libraries-to-the-shop) with
a Console caller and two pure libraries. All selected library namespaces
must belong to the caller's direct or transitive imports. Pass each as
`--source LIBRARY.gv` or `--module FILE SHA256`. A pinned library needs
its pinned dependencies. A source library can use either. [The tests](chain_checks.py)
compare the checked project with the Console command and generated C across
six binding orders, then edit the leaf, reject a stale import and run the
built programs after removing the kit and all project inputs.

For the [units lesson](../../examples/learn/Units.md), [the launcher](launch.sh)
runs the HTTP publisher's `http-plan --source` binder with the two selected
files. It requires a saved v3 caller, checks the optional library manifest
and accepts one pure library with a pure integer entry. It starts no HTTP
server and grants no providers. `compile-plan --target cil,wasm` opens the exact plan from
a private temporary file, emits both numeric images and publishes them with
the manifest. The `compile` command uses the verified module link
and emits only the requested image. These commands have no access to an
active debugger session.

The Units sample exports WebAssembly `run` with an i64 input. In JavaScript
pass a BigInt. For example, given a WebAssembly instance,
`instance.exports.run(12n)` returns `[0, 3048n]`. The first element is the
numeric status. Ignore the second on failure. This module requires no host
imports.

## Compile a saved model

In the checkout, `compile` accepts a source file or its adjacent Give
project. `compile-plan` reads the saved model alone. Choose `cil`, `wasm`
or `aot` explicitly. For numeric kernels you can request `cil,wasm` to
keep both images and the existing joint API. These commands replace the
checkout's `build` and `build-plan`. In the offline kit `build` still creates
a folder with a verified program and a checked player.

```sh
work=$(mktemp -d)
./give new "$work/shop"
./give plan "$work/shop/Booklet.gv" > "$work/booklet.json"
./give compile-plan --target cil,wasm "$work/booklet.json" "$work/kernels"
```

The output has `GiveNumeric.dll`, `GiveNumeric.wasm` and `api.json`.
The manifest identifies the exact input document and both images.
Requesting both on a record or segment pipeline fails before publication.
Use `cil` for those pipelines. Native AOT currently accepts the numeric
`int main(int)` host and [closed Console programs](Native.md).
The numeric and HTTP deployment hosts continue to prepare both numeric
hashes privately for their [existing manifests](../../docs/decisions/0001-compilation.md#existing-numeric-host-manifests).
Each installs only the selected deployment.

Run [the command checks](target_checks.py) after building the Release tool.
Add `--aot` on a machine with the matching Native AOT packs and linker.
These tests remove the source, run an independently authored model and
exercise the managed and Wasm interfaces, including faults and recovery.

To check the Release launcher from PowerShell without the shell wrapper,
run this from the repository root. It checks the exact UTF-8 output,
diagnostics and exit codes for source and saved model commands. It also
checks how the SDK publisher handles a failed CIL compilation and a
successful compilation with an unsupported native signature. A copy of the
launcher without the native linker must report the missing tool and leave
no partial output for either a saved plan or a Console source file.

```powershell
py -3 -IB Experiments/OfflineKit/target_checks.py --launcher-only
```

Add `--aot` to link and run the Console example through the checkout SDK.
On Windows the launcher and compiled Console programs use Unicode console
handles for interactive input, output and diagnostics. Redirected files and
pipes carry UTF-8 bytes. [The Windows check](windows_terminal.py) exercises
mixed redirection in a private console with a legacy code page and checks
that the code page stays unchanged. On Unix the launcher borrows the
inherited output descriptors so writing a message preserves terminal mode.

## Build the shop from a checkout

In a checkout with .NET 10, use the following commands from the repository
root. Choose any of the three targets. The example builds all three
independently so you can compare them. For Native AOT, install the
matching .NET SDK packs and platform tools. The checkout also uses Python
for the Native AOT publish step. Node runs the Console Wasm example.

```sh
source=Experiments/OfflineKit/Split
out=$(mktemp -d)
shop="$out/shop"
mkdir "$shop"
cp "$source/Rates.gv" "$source/Kiosk.gv" "$source/Kiosk.gv.tests.json" "$shop/"
cp "$source/Kiosk.gv.json.in" "$shop/Kiosk.gv.json"
./give test --source "$shop/Rates.gv" "$shop/Kiosk.gv"
./give compile --target cil --source "$shop/Rates.gv" "$shop/Kiosk.gv" "$out/managed"
./give compile --target aot --source "$shop/Rates.gv" "$shop/Kiosk.gv" "$out/native"
./give compile --target wasm --source "$shop/Rates.gv" "$shop/Kiosk.gv" "$out/web"
printf '13\n' | dotnet "$out/managed/GiveConsole.dll"
printf '13\n' | "$out/native/GiveApp"
printf '13\n' | node "$out/web/GiveConsole.mjs"
```

Each app prompts for the number of labels and prints `Price 160 cents`.
The second line is absent on failure. Try `-1` for Contract, `four` for
InvalidValue and `322122541` for Overflow. Compare the `planSha256`
values in the three `api.json` files, plus `cilSha256` for the managed
and native images. A rejected command must leave no output directory.

## How native compilation works

The [compiler command](Tool/Compilation.cs) binds the saved source and
its selected dependencies once. [Console lowering](../Library/ConsoleTarget.cs)
uses the linked signatures and emits a separate set of locals for each
call. Parameters alias their callers' values. A step settles once per
invocation. Its predecessors, guards, completion dependencies and demanded
inputs follow the checked order. A conditional asks for only its selected
branch. A record check runs before any of its projections. Reading one
field leaves its siblings alone unless a completion edge demands them.
A serial boundary waits for the whole required product. A counted loop
checks its signed bounds and seed in order. Each visit resets its own
values and statuses while captures keep their shared cells. This covers
one scalar carried through a counted loop or signed range, including
nested loops, early exits and the bounded cursor form. Unsupported
multi-value state gets a diagnostic before publication.

[CIL](../Library/Cil.Console.cs) contains the method bodies. The generated
program uses [the runtime library](../Runtime/ConsoleProgram.cs) for
strings, process exit and terminal I/O. The checked reader and compiled
apps share [the UTF-8 input reader](../Runtime/ConsoleInput.cs). No plan
or application-specific C# source is required at run time.

Both Native AOT paths consume this CIL. [The checkout](sdk_aot.py)
uses the SDK with [C# compilation disabled for the prebuilt Console
image](ConsoleAot.proj.in). [The kit](native.sh) runs the packaged
ILCompiler and links its object with the Apple system linker. The
numeric executable includes a fixed row host. The Console executable
has its own entry point. The `--player` packaging option explicitly
embeds a checked Console plan and is separate from compilation.

[Console WebAssembly](../Library/ConsoleWasm.cs) compiles the same
dependencies and arithmetic to Wasm, with one `run` export returning
a status and exit code. Only the requested stream and string functions
are imported from `give`. The [Node adapter](../ConsolePortable/GiveConsole.mjs)
uses `externref` for strings. The program can run repeatedly on one
instance. A host must wait for each synchronous request to finish.

The [former C backend](Tool/NativeC/) is preserved for reference. The
active SDK, compiler, launcher and distribution exclude that backend.

## Rebuild and check as a maintainer

Run `python3 -IB Experiments/OfflineKit/test_notices.py` on any platform
to check the kit and player inventories against missing and stale notices.
The Mac checks below also exercise the extracted archives and handoffs.

These steps are for producing the kit from a disposable checkout. Use a
Mac arm64 installation with Apple command-line tools, Python 3.10+ and the
Microsoft .NET 10 SDK. The local proof used the official 10.0.203 SDK with
the 10.0.7 runtime and host pack. The optional profile also needs the
10.0.101 SDK and matching 10.0.1 Native AOT, ILCompiler and ILLink packs.
Use an existing local NuGet cache. The [producer](produce.sh) directs
restore to an empty feed, isolates temporary files and uses a single
build lane. Choose a fresh short workspace path for each product snapshot.

```sh
export DOTNET_ROOT=/usr/local/share/dotnet
export PATH="$DOTNET_ROOT:/usr/bin:/bin:/usr/sbin:/sbin:$PATH"
work=$(mktemp -d /private/tmp/give-kit.XXXXXXXX)
sh Experiments/OfflineKit/produce.sh base "$work"
sh Experiments/OfflineKit/produce.sh native "$work"
```

The second command is optional. The first generates Give-Mac-arm64.zip.
The second generates Give-Native-arm64.zip including the base commands.
Both run [verify.py](verify.py) on a fresh extraction. To repeat just
verification, supply one ZIP path.

```sh
python3 -B Experiments/OfflineKit/verify.py "$work/Give-Native-arm64.zip"
```

[Assembly](assemble.py) checks the self-contained runtime versions, all
native image dependencies and loader paths, notices and matching shared
files. The Homebrew runtime inspected on this host references its Brotli
installation. The official runtime avoids that requirement.
[Native packaging](native.py) turns the SDK's arm64 ILC response into
relative profiles for the application and the numeric row host. The
[application checks](application_checks.py) cover checked behavior and
compare supported programs across targets. The [chain tests](chain_checks.py)
exercise all six arrangements of two imported libraries and the stale
digest path. [Console checks](console_checks.py) use a pseudo-terminal,
malformed images, invalid input, checked player and relocated executables.
Producing the kits requires Node and a .NET host for these verification
steps. The resulting standalone executables need neither.
