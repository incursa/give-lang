# Debug a local Give HTTP service

To write a service, use the [length lesson](../../examples/learn/Units.md). The folder kit includes the first part as `Start.md`. Begin with **Open Give.command** on macOS. Only the person preparing the kit needs the Give checkout.

## What runs

The [launcher](open_folder.py) unpacks the selected VSIX after comparing its SHA-256 digest with the adjacent file. Use a kit you trust and keep all five files together. The digest detects mismatched files. It does not establish who made them. The launcher opens a temporary VS Code profile with the extension, language server, compiler and HTTP debugger. It resolves the installed `dotnet` separately. It leaves the existing VS Code profile and installed extensions alone. Projects remain in the chosen folder after the private profile closes.

Use a single local folder, separate from the tools. Keep Workspace Trust enabled. In Restricted Mode the debugger cannot start. Selecting a project creates an adjacent `.gv.json`. For the HTTP debugger, bind two open, saved `.gv` documents. The caller needs a v3 project. If the library has an adjacent project it must also match. The private session does not use a checkout tool, workspace task or workspace-selected executable.

**Give: Debug Local HTTP** explicitly starts one debug host. A self-contained pure library can use records and constants internally. Its caller must link to one pure `int main(int)` scalar body. The current route excludes loops, additional step bodies, module files, external bindings and Console I/O. The [compiler](../../Compiler/GiveModule.Replay.cs) records the original document and span for every emitted operation and its containing calls. The host and editor check the two sources and projects, including the absence of an optional project, before allowing the host to listen. A binding change, editor change, closed document or detected file replacement retires the session. Restore, save and rebind to start another one. There is no automatic save or restart.

## What a stop means

The [debug host](HttpDebug/Program.cs) reuses the [loopback transport](../Web/Loopback.cs). It opens an assigned IPv4 loopback port, accepts `GET /health` and accepts one integer in a JSON `POST /run`. An overlapping valid POST receives 409 without starting a second calculation. The active POST is held until the pending debugger operation is released. No debugger commands are available over HTTP.

The [checked runner](../MapExecution/ScalarTrace.cs) reports the settlement of each demanded operation to the editor over private pipes. The callbacks wait on the request number and settlement number. Only the matching release advances the worker. [Variables](DEBUGGING.md#debug-an-incoming-http-request) read earlier settlements. A step never asks the application to compute an extra value. A line breakpoint can catch multiple operations. Skipped work and propagated failures have no independent stop. A failed operation can be caught later, so only the final checked result selects HTTP 200 or 422. Control failures bypass Give recovery.

An HTTP client disconnect abandons that request. A late Continue from it cannot step a new one. **Stop**, detach, loss of the editor pipe and closing the window end the session and shut down the owned listener. The host has no deployment to clean up. A [published service](../Web/README.md) has a separate lifecycle and executes generated CIL.

## Test the saved pair

With the caller selected, choose **Give: Test Bound Cases**. The command reads [the adjacent test file](../../examples/learn/Units.md#save-the-six-predictions) from disk. A missing file produces an example and leaves the folder alone. Keep the project and test files separate.

The bundled [case runner](../LocalRequests/SourceCases.cs) tests the retained package in checked and prepared modes. **Output → Give** shows the package digest. If the same saved pair links for replay, it also shows the separate scalar plan digest. Tests start no listener, interactive program or replay. Even an unused read declaration rules out this workflow. A malformed file, tool error or cancellation cannot satisfy a predicted Give failure.

Use `give.tests.v1` with 1 to 256 rows in a regular file of at most 1 MiB. Each `input` and `value` is a signed 32-bit integer written as a decimal string. Use a `failure` name in place of `value` for a predicted failure. Duplicate rows keep their positions. The first mismatch names the one-based case number, mode, input and both outcomes. **Output → Give** keeps the summary. Save changes before testing. Changing the selected inputs during a test discards its result.

## Test several libraries

In a kit built with these changes, **Give: Bind Library Consumer** accepts a saved caller and 1–15 editable library files. Select every direct and transitive import. Each file declares a distinct namespace. The caller must define a pure `public int main(int ...)`. Other public library functions are fine. Keep pins, hosts, Console and grants out of this selection. A file outside that import chain is refused. Every source must be inside the chosen folder and fit in 1 MiB. The compiler's package limits still apply.

The [inventory exercise](Inventory.md) uses a [typed frozen rack](../../examples/collections/inventory/bins/typed/frozen/Stock.gv) and two alternative callers. With the checkout, reproduce the two selections in a terminal from the repository root.

```sh
c=examples/collections
b="$c/inventory/bins"
f="$b/typed/frozen"
./give test --package --entry Desk.main \
  --source "$f/Stock.gv" --source "$f/Locations.gv" \
  --source "$c/FrozenDictionary.gv" --source "$c/inventory/Length.gv" "$b/Desk.gv"
./give test --package --entry Counter.main \
  --source "$f/Stock.gv" --source "$f/Locations.gv" \
  --source "$c/FrozenDictionary.gv" --source "$c/inventory/Length.gv" "$b/typed/Counter.gv"
```

Expect 11 Desk cases and 5 Counter cases. A multi-library test, a loop or a private record containing an imported unit may require the retained package. **Replay Linked Scalar** and **Debug Local HTTP** keep their own two-file scalar checks. To test a read through a reviewed local table, use the [pinned package workflow](../../examples/collections/inventory/bins/supply/README.md).

## Run one input

With the same pure files selected, choose **Give: Run With Input** on the caller. Type a signed decimal integer and press Enter. An input suggestion, when supplied, is editable and always needs confirmation. Escape cancels. The extension runs the saved package once in prepared mode, using its bundled runner. No `.tests.json` file is needed. **Output → Give** records the package digest, caller path, entry, input and result or named failure. Changing a selected source, project or binding invalidates a pending response.

In Desk, try `7` for 3302, `1` for zero and `12` for Overflow. In Counter, try `12` for position 2. From the checkout terminal, use the same source selection and pipe one signed decimal number into the final `-`. To load it from a small input file, replace that last argument with the file path.

```sh
s=examples/collections/sets
ids=examples/collections/inventory/bins/typed/Locations.gv
printf '7\n' | ./give run --package --entry Picking.main \
  --source "$s/Set.gv" --source "$ids" "$s/Picking.gv" -
```

Expect `"3"`. With input 8, expect `"4"`. This [set example](../../examples/collections/sets/README.md) uses its own equality declaration.

## Build the folder kit

On a Mac with VS Code in `/Applications`, Python 3.10 or later, the .NET 10 SDK, Node and npm, follow [Verify and package](README.md#verify-and-package) to produce the VSIX. From the repository root, run the builder against that same tree and a new destination.

```sh
ed=Experiments/Editor
vsix="$ed/monadsharp-research.vsix"
python3 -IB "$ed/folder_kit.py" "$vsix" "$HOME/Give Folder Kit"
```

The default kit contains five files. To include the [Inventory and Picking examples](Inventory.md)
and their saved cases, use the same VSIX with a separate destination.

```sh
python3 -IB "$ed/folder_kit.py" --workbench "$vsix" "$HOME/Give Workbench"
```

Start with `README.md` in Give Workbench. Keep the two example folders separate.
Each has its own `Locations.gv`. Use `Verification.md` to check the package and try both exercises.

The builder checks the packaged files against the local client, server and stamped tool set. Start over with a fresh package after changing the client or tools. It refuses to replace an existing kit. For a terminal launch with that kit, run `python3 -IB "$HOME/Give Folder Kit/open_folder.py" "$HOME/Give Inches"`. Leave Terminal open, save your work and quit the private Code app with **⌘Q** when done.

## Verify the workflow

The [editor build](build.sh) runs the host and adapter checks. After packaging, run these checks in order on macOS from the same terminal.

```sh
python3 -IB "$ed/tests/folder_kit.py" "$vsix"
python3 -IB "$ed/tests/folder.py" "$vsix"
python3 -IB "$ed/tests/folder.py" "$vsix" --inventory-only
python3 -IB "$ed/tests/folder.py" "$vsix" --close
```

The first test relocates the kit, compiles the picker script and simulates the picker and Code launch. The desktop tests use a real disposable window, supply file choices and test trust states, and compare the served HTTP result with a separate saved-source recording and compiled program. They set a native source breakpoint through VS Code’s API when the window is in the background. They exercise the workbench Step Over and Continue actions. They neither synthesize F9 keystrokes nor overwrite the user's clipboard. The close test keeps an independent HTTP client alive until the test window closes at a breakpoint. See [the release checks](../LanguageChecks/README.md#live-http-checks) for the required outcomes.
