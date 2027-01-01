# Choose where a Give program runs

This is the optional Apple silicon kit. It already contains the regular Give
tools. Start with [Start.md](Start.md) to create your first folder and set
`GIVE`. Choose a compilation target explicitly. Give reports unsupported
programs before creating the output folder. It never substitutes another
target or bundles a checked plan to make a compilation succeed.

| Choice | Output for the print shop | What runs it |
| --- | --- | --- |
| `cil` | `GiveConsole.dll`, its .NET runtime settings and the Give runtime library | .NET 10 |
| `aot` | `GiveApp` built from the same CIL using .NET Native AOT | A compatible Apple silicon Mac |
| `wasm` | `GiveConsole.wasm` and the `GiveConsole.mjs` terminal host | A WebAssembly engine with text and I/O imports. The included host uses Node. |

Choose a new folder each time. Keep the files in each output together.
`api.json` records the requested target, program kind, plan digest and
image digest. For Native AOT it also records the input DLL's digest.

You can also use `give compile-plan --target cil PLAN.json NEW_DIRECTORY`
with a previously saved model. This command needs no source or library
files. Use `cil,wasm` with `compile` or `compile-plan` to get a numeric
DLL, a Wasm module and a joint `api.json`. Console takes one target per
invocation.

## Build a standalone Console app

Run the following from your starter folder. Building an AOT app needs
Apple Command Line Tools or Xcode. The recipient needs no SDK, Give
installation or .NET installation.

```sh
"$GIVE" compile --target aot Hello.gv Greeting
./Greeting/GiveApp
```

The executable runs on its own. When sharing the app, include the Give,
Unicode and .NET Native AOT notices in the accompanying documentation.
For example, run this from the same folder and send the entire Greeting
folder. The two .NET files come from the native profile used for this build.

```sh
kit=$(dirname "$GIVE")
mkdir Greeting/notices
cp "$kit/LICENSE" "$kit/NOTICE" "$kit/libexec/Unicode-LICENSE.txt" Greeting/notices/
cp "$kit/native-tools/LICENSE.TXT" "$kit/native-tools/THIRD-PARTY-NOTICES.TXT" Greeting/notices/
```

The kit also includes `native-tools/ILC-NOTICES.TXT` for the compiler itself.

Now copy a two-file shop into your own folder. Keep each adjacent project
and test file. You can edit the price and run the saved tests yourself.

```sh
cp -R "$(dirname "$GIVE")/Split" MyShop
cd MyShop
"$GIVE" test --source Rates.gv Kiosk.gv
"$GIVE" compile --target aot --source Rates.gv Kiosk.gv Counter
printf '13\n' | ./Counter/GiveApp
```

Expect `How many labels?` followed by `Price 160 cents`. Only
`Counter/GiveApp` is needed to run the app. A negative count reports
`Contract`. A count of 322122541 reports `Overflow`. Both leave the
prompt visible. A word such as `four` produces `InvalidValue`.

## Inspect the generated code

With the same saved sources in MyShop, choose CIL or WebAssembly. The
two build commands use the kit's own tools. The run commands below use
a separate .NET 10 installation and Node respectively.

```sh
"$GIVE" compile --target cil --source Rates.gv Kiosk.gv Managed
"$GIVE" compile --target wasm --source Rates.gv Kiosk.gv Browser
printf '13\n' | dotnet Managed/GiveConsole.dll
printf '13\n' | node Browser/GiveConsole.mjs
cat Managed/api.json Counter/api.json Browser/api.json
```

Compare `cilSha256` between Managed and Counter and `planSha256` across
all three folders. Change 80 to 90 in Rates.gv, save, and run the tests
again. They should catch the change. Rebuild into a new folder to get
180 cents for 13 labels. The previous three builds still return 160.

## Check what the compiler can handle

The first Console profile covers the shop's integer calculations, text
and line I/O, conditions, pure helper calls, contracts and recovery.
It also supports private record fields and integer loops with a single
integer, Boolean or text value carried between visits. A loop may stop
early and may contain another such loop. Several independently deferred
values in one loop and 64-bit masks still need the checked runner.
CIL and Native AOT support Unicode 17 grapheme operations, display width,
style validation and terminal capabilities. The hosted Wasm profile
requires a different host for grapheme operations. The checkout also
offers a standalone WASI command with Unicode support.
Treat an unsupported operation as a compiler limitation. `give run` checks
the original program. `give build` creates a separate checked folder that
includes the runtime. The explicit `native --player` option packages a
checked Console program with a prebuilt Native AOT player. None of the
three compilation choices invokes that player.

## Compile a numeric program to machine code

Return to the starter folder. A pure numeric entry has no Console I/O.
The CIL library exposes `Give.Generated.Numeric.Run`. Its Wasm counterpart
exports `run`. The Native AOT row host reads one integer per line. The
first output column is the status. Use the second column only when the
status is zero.

```sh
"$GIVE" compile --target cil Price.gv Library
"$GIVE" compile --target wasm Price.gv Web
"$GIVE" compile --target aot Price.gv Prices
printf '4\n-1\n2147483647\n' | ./Prices/GiveApp
```

Expect `0,100`, `4,0` and `1,0`. The errors are Contract and Overflow.
A JavaScript caller passes an i64 as a BigInt, for example `run(4n)`.

## Compile the saved units library and caller

Start in a fresh folder with `GIVE` still set. Use the same two files
that you used in the debugger.

```sh
cp -R "$(dirname "$GIVE")/Units" Inches
cd Inches
"$GIVE" test --source Length.gv Bench.gv
"$GIVE" compile --target aot --source Length.gv Bench.gv Convert
printf '12\n-1\n8454661\n12\n' | ./Convert/GiveApp
```

Expect `0,3048`, `4,0`, `1,0`, then `0,3048`. The AOT toolchain is
specific to Apple silicon. Building a different target machine requires
a matching SDK and runtime pack.
