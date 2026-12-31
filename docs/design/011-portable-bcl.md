# What can Give's base class library promise across devices?

## Status

Exploring

## Area

Library contracts, verified host calls, deployment and runtime ownership.
[Delivery](007-delivery.md) · [A01 to A11](../../Experiments/LanguageBreadth/Surface.md#11--failure-effects-and-long-running-applications) · [Execution](../decisions/0003-execution.md)

## Problem

[Welcome](../../Experiments/ConsoleChecks/Welcome.gv) asks for a name in
bold cyan, reads a line, prints it in green and reports characters and cells.
A browser pane can show the colors. A pipe should get a readable transcript.
Both need the same answer for the name. What happens when a host can print
the prompt but can't count the characters?

The [standalone WASI command](../../Experiments/ConsolePortable/README.md#standalone-console-commands)
can compute the answer and emit plain UTF-8. The
[compiled Wasm host](../../Experiments/ConsolePortable/README.md#compiled-console-applications)
lacks those measurement operations. Refusing that build preserves the answer.
Replacing the count with the string length would change it. Both deployments
target Wasm. The target name alone can't tell us whether Welcome will run.

## Direction and options

[confirm] Give should own a small versioned contract for each service in the
base class library (BCL). Put ordinary calculations and policy in Give
libraries where possible. Supply tested default implementations with each
supported deployment and allow a host to bind a narrower set or an equivalent
implementation. Start with Console. The proposal requires no class hierarchy.

### What the calculator author writes

Give the arithmetic library a public `int AddPair(int a, int b)` that
returns `a + b`. It imports nothing. Follow the [Console library
example](../../examples/learn/ConsoleLibrary/README.md) for the caller.

```give
namespace Calc.App;
import Give.Console;
import Calc.Arithmetic;

public serial int main() {
    Console.Write("First? ");
    int a = ParseInt(Console.ReadLine());
    Console.Write("Second? ");
    int b = ParseInt(Console.ReadLine());
    Console.WriteLine(AddPair(a, b));
    return 0;
}
```

[confirm] The author should select destinations in the project or build.
Keep these imports and this entry unchanged for a desktop terminal, a pipe
or a browser pane. Moving from a text pane to a grid of calculator buttons
changes the interaction. Give that application a different entry using the
same arithmetic library. Making buttons pretend to be lines buys little.

Count builds by the artifact the recipient needs. For three desktop OSes
at one architecture each, compare three native publishes plus a browser
package with one compatible managed package plus a browser package. Both
can start from one verified model. Redirecting the native program to a pipe
requires no rebuild. A single Wasm image could serve all four hosts only
if each supplies the same binary interface and execution behavior.

### Can the same Wasm file wait in a browser?

Use the [compiled Console image](../../Experiments/Library/ConsoleWasm.cs)
with `give` imports. The [desktop host](../../Experiments/ConsolePortable/GiveConsole.mjs)
supplies `literal`, `Write`, `ReadLine`, `ParseInt`, `FormatInt` and `WriteLine`
for this calculator. The image owns the checked addition and the order of
the calls. The [browser plan runner](../../Experiments/ConsolePortable/console.js)
and [WASI command](../../Experiments/ConsolePortable/README.md#standalone-console-commands)
use different interfaces. Neither can load this image as it stands.

Give determines which operations can run. The host and execution engine
determine how to wait. On the second read the first number is already
available. The addition needs the second number. The prompt has already
completed and must never be replayed. Two ways to satisfy the same import
are a desktop read that returns a line immediately or after blocking, and
a browser read that resumes when the form supplies a line.

[confirm] For the existing synchronous image, try JavaScript Promise
Integration (JSPI) on engines that support it.
Bind `give.ReadLine` with
[`WebAssembly.Suspending`](https://developer.mozilla.org/en-US/docs/WebAssembly/Reference/JavaScript_interface/Suspending).
Wrap the instance's `run` export with
[`WebAssembly.promising`](https://developer.mozilla.org/en-US/docs/WebAssembly/Reference/JavaScript_interface/promising_static).
Call it once. Resolve each outstanding read with the same status and text
the synchronous host would supply. Translate device failures to the agreed
status before returning to Wasm. Check the imports, memory and entry signature
before starting. Use one instance per active session. Share the compiled
module across sessions.

This suspends one Wasm call stack. It leaves the page free to handle events.
It doesn't schedule another ready operation inside that invocation.
Putting a blocking adapter in a worker may preserve the same image on other
engines, but consumes a worker and requires a suitable communication channel.

Keep the second input unavailable until the second prompt is visible.
Verify that browser events run during both waits, each prompt appears once,
and a failed prompt prevents the read. Recheck the same image digest on
desktop. Compare the exact transcript separately from input echoed by the UI.

### Can Give own the wait?

[confirm] For general asynchronous I/O, try the scheduling rules of the
[existing asynchronous runner](../../Experiments/MapExecution/EntryRunner.Async.cs)
in compiled Wasm. The host can report a pending operation without keeping
the Wasm call stack alive. This requires a versioned interface and a new
build for both hosts. Both hosts could run the same new image.

1. Start a demanded operation once its guards, prerequisites, resource
   order and admission limits permit. Accept a completed value, a failure
   or a pending request ID. Keep pending state out of the Give value type.
2. Retain the request's consumers and outstanding obligations. Keep the
   resource claim until settlement. Run other eligible work within budget.
3. When no work can advance, return control to the host with the invocation
   still open. A browser can now process input. A desktop host can service
   other requests. Neither needs to poll the module.
4. Deliver a completion to the owning invocation after it yields. Validate
   it once, wake the dependent work and continue. Reject stale or duplicate
   replies. Settle outstanding obligations even on failure or cancellation.

The two-prompt calculator uses a single ordered console and a `serial`
entry. Its two prompts cannot demonstrate overlap. The
[price calculator](../../Experiments/PendingWasm/README.md) imports
Give.Console and Give.Http and opts into separate input and output at
build time. Withhold quantity until the same Wasm image has processed an
HTTP response and printed the discounted price on each host. Compare
with shared Console ordering, where a pending read blocks the write.
Keep the prompt-before-read guarantee for existing programs. A future
independent input profile needs a rule for prompts and interactive editing.

Use the [suspension checks](../../Experiments/SuspensionChecks/README.md)
as a second control. Hold two independent required reads with capacity for
both. Both must start before either completes. Release the second first,
check that its independent consumer can proceed, and keep a write requiring
both blocked. Guard one read off and verify it never starts. Compare
failure order and cancellation with the [async contract](../../Experiments/DeveloperPreview/Async.md).

### What does a caller need to know about I/O?

[ADR 0003](../decisions/0003-execution.md) separates readiness, permission
and completion. A value can be ready before the program has permission to
print it. A required write still has to finish even if nobody uses its
receipt. A read can consume a line. A write can wait for space in a pipe.
Direction alone tells us neither the ordering nor how long the call takes.

[confirm] Keep resource use visible in the verified contract. Derive the
requirements of helpers from their callees and show them in tools. A cached
answer and a delayed answer under the same provider contract should have
the same callers. Adding a network request to a pure calculation changes
what it can observe and what the host must grant. Check that change at the
purity and application boundaries. Neither case needs a second family of
functions for calls that might wait.

### How does compiled Wasm preserve prompt order?

[confirm] Use [Prompt.gv](../../Experiments/PendingWasm/Prompt.gv) as a
compatibility test for a duplex host. Order reads on each cursor and
writes on each destination. Use an existing statement boundary where a
successful write must precede the read.

```gv
serial prompt {
    Console.WriteLine("Quantity?");
    var quantity = ParseInt(Console.ReadLine());
}
var response = GetText("price", 16);
```

The region name is local to the program. The [reference checks](../../Experiments/PendingWasm/README.md#order-a-prompt-without-stalling-the-price)
and [compiled variants](../../Experiments/PendingWasm/variants.mjs) change
the region to `par` to expose an early read and make the whole entry
`serial` to expose an unnecessary wait. An adapter that recognizes
the prompt text or always holds reads until the first write would mask
the difference.

1. **Preserve the verified order.** Carry the read's success prerequisites,
   each write's preceding operation on its destination and the final
   completion obligations through target compilation. Exercise both reply
   orders and failed writes. A failed prompt must leave buffered input alone.
2. **Distinguish successive operations.** Give each pending occurrence an
   identity within its invocation. Replaying the prompt receipt while the
   price write is pending must leave the price write pending. A single
   request bit per operation kind can't distinguish the three writes.
3. **Qualify the adapter.** Run the same image with a held input pipe and
   a browser pane. Acknowledge the price while the quantity is outstanding.
   Keep a partially edited line intact or decline concurrent display updates.
   Recheck existing shared Console programs under their original profile.

The [experimental emitter](../../Experiments/Library/Duplex/Emitter.cs)
can use a verified activity ID because each occurrence in its straight-line
caller runs at most once. The instance supplies the invocation boundary.
Separate the operation's receipt from the consumer's conversion result.
For example, a successful GET with nonnumeric content can release the HTTP
receiver while the consumer fails to parse the price. A transport failure
instead fails the ordered predecessor of a second GET.

[confirm] Before supporting repeated visits to the same activity, include
the visit in the request identity or allocate a fresh token per dispatch.
Replay a receipt from an earlier iteration while the next visit waits.
If the host multiplexes instances, route replies by invocation as well.

The [private helper experiment](../../Experiments/PendingWasm/Helper.gv)
moves the two Console calls into an ordinary function. The caller can use
`ParseInt(Ask("Quantity?"))`. The result carries its outstanding obligations
through the call. A failed prompt prevents the read. A malformed line fails
at conversion. Keep the standard profile's main-only restriction until the
helper boundary has been reviewed separately.

### What does the application know about its host?

[confirm] A Give program names the operations and resources it needs. The
framework supplies standard bindings for a deployment. Embedders can
replace those bindings under the same contracts. Choosing a browser pane
instead of a terminal, or a single worker instead of several, should
require no edits to an ordinary method. A deployment still needs to offer
what that method uses. A read-only device can't fulfill a required write.

The [versioned Wasm experiment](../../Experiments/PendingWasm/README.md#reuse-the-host)
separates three decisions.

* The compiler records the entry and its live host operations inside the
  module. Omit the HTTP decoder from a write-only program.
* The embedding supplies grants for an invocation. A logical name such as
  `stock` can map to a service or a local provider. A `price` grant cannot
  satisfy it. Check the whole set before the first effect.
* The compiled computation decides which work may start. The driver routes
  batches and completions. The adapters supply the data and receipts.
  They have no knowledge of which prompt, price or total should come next.

The experiment uses one ID per occurrence, a fixed set of operation
contracts and a versioned byte layout. Treat the layout as a Wasm hosting
choice. Compare portable observations across targets without requiring
the same memory layout or calling convention on CIL and AOT.

The [three-target calculator](../../Experiments/PendingWasm/README.md#run-one-model-on-three-targets)
uses one saved model for the private prompt helper, the GET and the
calculation. Its managed build can park a console read on a worker.
Its Wasm build returns to the embedding loop between replies. Both must
finish the prompt before consuming input, allow the price to print during
the read and wait for the final write before returning. Compare those
observations and failure prefixes in both reply orders. Thread counts,
task types and event loops stay with each implementation.

The checkout compiler selects this experiment explicitly with `--duplex`.
Both source and saved models use the [same profile](../../Experiments/Library/Duplex/DuplexProfile.cs).
Keep three decisions separate. Imports make operations available to the
caller. A build can allow one named GET and still reject an incompatible
request. The host binds the name to a destination at launch. Reopening
a saved model must never recreate a grant or switch a shared Console
receiver to independent streams.

### Who waits for the next request?

Distinguish [starting an entry](../../Experiments/Computation/ApplicationBoundaries.md)
from completing one of its operations. In a [hosted service](../../Experiments/Web/README.md)
the listener can outlive every invocation. An admitted request starts a
fresh entry with its own arguments, grants and lifetime. A response to
an outgoing GET completes an operation in an existing entry. An idle
service can have a live listener and no Give computations at all.

[confirm] Keep the choice of callback, readiness notification or completion
queue in the host. A Give-owned accept loop could instead request the next
arrival through a library. In that case, arrival completes the accept.
Waiting for the whole handler before accepting again would serialize
the service. Either design needs bounded admission, a policy at capacity
and an owner to stop intake and settle outstanding work on shutdown.
Shared resources still need common arbitration across invocations.

The [two-request check](../../Experiments/PendingWasm/README.md#start-another-request-during-a-wait)
withholds A's body until B returns. This separates a new arrival from
a completion without a race against the clock. A long calculation that
never yields can still delay B on one worker. Test bounded execution turns
separately before promising responsiveness under CPU load.

### What should be standard?

[confirm] Standardize the behavior of small sets of operations. Give each
deployment a list of the sets it implements. Use the actual calls in the
verified program to decide whether it fits. Importing a namespace alone
should neither pull in all its implementations nor request access.

| What the author needs | What appears in source | What the deployment promises |
| --- | --- | --- |
| Pure arithmetic | An ordinary library call | Checked arithmetic, including failure on overflow. No console dependency. |
| A transcript | `Give.Console` with writes | Ordered text and completion. An output-only sink can qualify. |
| A conversation | Same import, add line reads | A supplied input cursor, framing, EOF and prompt order. No keyboard required. |
| Visual emphasis | Same import, use a styled write | Validate the request. Preserve the text even when all decoration is dropped. |
| An actual key event | [confirm] A separate interface such as `Give.Terminal` | A defined event stream. A line reader alone cannot qualify. |

The proposed sets give authors names for compatibility guarantees and hosts
reusable tests. Keep the exact operation checks for smaller embeddings.
An editor could show “works on all selected destinations” for `ReadLine`
and identify the missing event interface at a key read. A general API
for a Windows-only feature would be misleading. Use an explicit extension
when the program really depends on that platform.

There are two different questions even for optional features. Can this
device deliver keys? Will this host let this application take over input?
Keep the platform's permission dialogue in the adapter. If the host needs a
user gesture, request access at an explicit point in the interaction. A
capability query must never open a prompt. A calculator can offer a line
menu when keys are unavailable. A program that measures key timing can't.

### Where the boundary falls

| Layer | Responsibility | Example |
| --- | --- | --- |
| Give library | Typed operations, portable algorithms, validation and explicit alternatives | Format a receipt and choose a plain layout |
| Source compiler | Resolve declarations, types, permissions and dependencies | Reject an input effect in a pure formatter |
| Verified model | Preserve qualified calls, signatures, effects, resource identities, guards and completion | One read used twice consumes one line |
| Target compiler | Check the selected deployment and bind or import the required implementation | Include the specified Unicode data or report the unsupported operation |
| Host | Grant actual resources, limits and lifetime for this invocation | Supply an input cursor and a destination, or refuse the session |
| Device adapter | Translate the agreed operations and report actual progress | Flush a stream or finish appending a styled text span |

This builds on [ADR 0001](../decisions/0001-compilation.md).
A saved model has to work without its source. Derive requirements from the
verified closure, including library calls. A package's list can help tools
explain the requirements. It cannot authorize a device or replace verification.
Keep OS handles, terminal names and current settings out of portable calls.

### Trade-offs

| Approach | Benefit | Cost and recommendation |
| --- | --- | --- |
| Build every device into the compiler and runtime | One installation and direct calls | Every new transport can require compiler work. Reserve compiler knowledge for checked semantics and lowering. |
| Require external packages or host callbacks for everything | Embedders choose dependencies and policy | A first prompt needs setup. Providers can disagree on framing, errors and Unicode. Offer replacements against the same conformance tests. |
| Ship a provider per runtime identifier (RID) | Small native dependency set and direct OS access | More artifacts to build and test. A Windows RID still can't distinguish a console from a pipe. Use this for native dependencies. |
| Ship defaults behind contracts | A usable first program and an explicit embedding boundary | Requires version checks, shared fixtures and an owner for each adapter. Prefer this where two independent hosts can demonstrate the same semantics. |

### What one binary means

[confirm] Aim for one program and verified model across compatible deployments,
then one artifact per selected deployment where practical. Within an artifact
choose among bundled adapters using the actual handles and host grants.

For example, a third party could supply a kiosk display. A native publisher
can link that provider instead of the desktop renderer. An embedding host
can supply a callback when it creates the session. Neither requires Give
code to discover plug-ins. Trim providers unreachable in that deployment.
Keep both terminal and pipe handling if the same executable promises both.
Test the resulting image with redirected output as well as a real terminal.

* **CIL.** A portable assembly can dispatch to managed adapters on each supported
  .NET host. The [Console publisher](../../Experiments/Library/ModelCompiler.cs)
  ships `GiveConsole.dll`, `Monad.Runtime.dll`, runtime configuration and
  metadata. For one launchable file, evaluate a separate
  [.NET single-file publish](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview)
  per RID. A framework-dependent bundle still requires .NET. A self-contained
  bundle carries that runtime. Check for extracted native files, measure size
  and startup, and keep the portable DLL usable by existing hosts.
* **Native AOT.** Link the same CIL for each supported OS, architecture and
  CPU baseline. Include the adapters that binary can use. Keep console and
  redirection handling together. Plan for static registration and trimming.
  [Native AOT](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)
  rules out loading new managed assemblies at run time. Ship `GiveApp` alone
  for a compatible machine and retain the build manifest for inspection.
* **Wasm.** A module travels among hosts implementing its exact imports, memory
  and entry conventions. The synchronous `give` imports with managed text,
  the browser's checked plan with a Wasm helper and the Preview 1 command with
  linear memory have different contracts. Supporting a common module would
  require a shared ABI, including how a pending read resumes, or host shims.
  Measure the added runtime and test burden before promising that.
  With `--target wasm --wasi`, copy just `GiveConsole.wasm` to a compatible
  runtime. Ordinary compiled Console Wasm also ships `GiveConsole.mjs` and
  `api.json`. An offline HTML page can embed the browser adapter and assets
  in one file, but still needs the browser.

Keep [direct C parked](008-direct-c.md). A missing provider doesn't select a
different target, a different Wasm host or a packaged evaluator.

### How negotiation would work

1. **Before publication**, check every retained requirement against the chosen
   deployment, even behind a guard. Report the target, host profile, required
   operation, incompatible signature or missing support and source site when
   available. Check source and reopened model builds alike.
2. **Before execution**, check the supplied bindings and grants without
   consuming input or writing a probe. A host able to write but lacking
   `WriteStyled` must refuse that call contract. A host implementing it with
   validation and plain output can accept it. Check limits again at use.
3. **At session creation**, derive a conservative snapshot from the adapter,
   the actual endpoints, host policy and user preferences. A preference may
   disable color. It can't grant input. Keep capabilities independent so a
   monochrome interactive terminal and a styled output-only pane both work.
4. **At use**, let the application choose among available behaviors. Treat
   capability observations as descriptions. A pipe can close after a successful
   query. Fail the affected operation and preserve the completed prefix.

A guard such as `if (Console.IsInteractive())` can skip a read. It cannot
make a missing binding legal. For an optional feature such as raw input,
compare two designs. Separate entry points keep each closure small but require
the launcher to choose. A universally implemented request that can return
“unavailable” lets one entry pick line input before consuming anything. It
adds a result contract, a session lifetime and verification work. [confirm]
Try the latter for raw input only after a second caller needs it. An absent
request operation still fails linking. A denied grant stays distinguishable
from an unsupported device.

### Console as the first contract

The [operation table](../../Experiments/MapExecution/ConsoleOperations.cs)
and [linker](../../Experiments/MapExecution/ConsoleHost.cs) already separate
measurement from observation. Preserve the following for existing callers.

* In the [standalone source profile](../../Experiments/DeveloperPreview/Language.md#console-applications-and-static-helpers),
  only main performs Console effects. A whole-input parameter excludes stream
  reads. An output-only entry needs no input cursor.
* Reads, queries and writes share the ordered `stdout` resource. The name
  doesn't grant stdin. Splitting resources could start a read before a failed
  prompt flush. Keep that order across [compiled calls](../../Experiments/Library/ConsoleTarget.cs).
  Use `serial` for a separate earlier validation that must also succeed.
* [One cursor](../../Experiments/Runtime/ConsoleInput.cs) handles UTF-8, scalar
  reads and lines. `HasLine` can block and preserves lookahead. CR submits
  immediately. Skip a following LF on the next demand. Preserve the empty
  line, final unterminated line, scalar EOF of −1 and failing line read at EOF.
  Keep [invalid input and the 1 MiB line limit](../../Experiments/ConsoleChecks/README.md#source-and-bytes)
  distinct from device failures.
* `GraphemeCount`, `GraphemeAt` and `DisplayWidth` use the same
  [Unicode 17 data and rules](../../Experiments/ConsolePortable/README.md#unicode-17)
  without I/O. A decomposed e plus acute accent followed by 界 has three
  scalars, two clusters and an estimated three cells. Preserve original text,
  ambiguous width one and rejection of controls for width. A font can render
  differently. A future cursor measurement would be an effect. Keep table
  upgrades explicit and carry the data license.

[confirm] Treat decoration as optional within validated styled calls. Keep
invalid styles and C0/C1 controls in styled messages invalid on plain devices.
Plain `Write` and `WriteLine` pass controls through today. Avoid those paths
for untrusted terminal content. A plain transcript drops decoration alone.
For an ASCII display, allow the application to choose `[OK]` instead of a
check mark and escape unsupported scalars for a human preview. Measure the
resulting display string. Never rewrite a name, protocol payload or redirected
UTF-8 stream silently. If exact text is required and the endpoint can't carry
it, report failure. Unknown glyph coverage warrants a simpler layout.

### Trace one prompt through the boundary

Take `Console.WriteStyled("Name? ", "bold cyan")` followed by
`Console.HasLine()` in Welcome. Check the qualified owner and these two
contracts before the first byte. The integer receipt stays hidden in source.

| Member | Model signature | Effect and resource | Required completion |
| --- | --- | --- | --- |
| `Console.WriteStyled` | `(text, text) -> int` | Ordered on `stdout` | Validate, render and finish the write, including flush on a stream |
| `Console.HasLine` | `() -> bool` | Ordered on `stdout` | Wait for the prior write, then look ahead on the granted input cursor |

On a plain pipe the expected prefix is exactly six UTF-8 bytes, including
the space and no LF. On a browser pane wait for the append callback to
complete before accepting the answer. If the host has no read binding,
expect no prompt. If the flush fails, expect no read even if the prompt
is visible. Run the same checks after reopening the model without source.

### What the host can infer

Start with [Details.gv](../../Experiments/ConsoleChecks/Details.gv). The
[terminal fixture](../../Experiments/ConsolePortable/terminal.py) gives four
useful controls for the same program. These are expected results for the
fixture's explicit input path, in the order the program prints them.

| Input and output | Style | Color | Interactive | Rendering of 42 |
| --- | --- | --- | --- | --- |
| Two terminals, xterm-256color, nonempty NO_COLOR | Yes | No | Yes | Bold and underlined |
| Two terminals, TERM=dumb | No | No | Yes | Plain |
| Piped input, xterm-256color output | Yes | Yes | No | Bold, underlined, red on white |
| Terminal input, piped output | No | No | No | Plain |

The last two cases have the same interactivity answer. Using that answer
to select a renderer loses information. On POSIX, [isatty](https://man7.org/linux/man-pages/man3/isatty.3p.html)
identifies a terminal device without proving that a person is waiting.
On Windows, [ConPTY](https://learn.microsoft.com/en-us/windows/console/pseudoconsoles)
uses UTF-8 on the host channel while the attached client can use another
encoding. Check [VT processing](https://learn.microsoft.com/en-us/windows/console/console-virtual-terminal-sequences)
on the applicable console output handle. A pipe carrying ordinary application
data gets no special treatment just because a pseudoconsole also uses pipes.

### Device choices to test

These are candidate policies. The [.NET terminal heuristic](../../Experiments/Runtime/ConsoleStyle.cs)
currently uses output terminal status and a nonempty, non-dumb `TERM`.
Nonempty `NO_COLOR` suppresses color while retaining emphasis. A change to
query results or emitted bytes needs compatibility review.

| Endpoint | Adapter and evidence to request | Conservative behavior |
| --- | --- | --- |
| Browser pane | Host supplies input events and appends isolated text spans. Complete the prompt before awaiting submission. | Use text content, no interpreted markup. Separate blank submit from end input. Offer key events only with focused input and explicit support. |
| Windows Console | Check each handle. Follow the [runtime's wide terminal and UTF-8 stream split](../../Experiments/Runtime/ConsoleProgram.cs). Confirm virtual terminal processing before sending escapes. | Use proven console attributes or plain text. Restore changed modes and attributes on exit. |
| Windows ConPTY | Distinguish the attached application from a host managing the pseudoconsole's transport pipes. Test both sides and redirection. | Treat an ordinary pipe as data unless its owner declares the terminal protocol. |
| POSIX terminal or PTY | Check input and output separately. Compare terminal descriptions with a small bundled profile. | Use cooked line input and plain output when details are missing. Avoid unsolicited terminal queries that could consume an answer. |
| PuTTY or xterm session | Test the negotiated terminal description through the actual remote session, including a mismatched description. | Enable only known attributes. A client name alone promises neither color depth nor key sequences. |
| VT100, dumb or unknown | Exercise a limited attribute set on a verified VT100 profile and plain text on dumb or unknown terminals. | Assume no color or cursor addressing by default. Keep line interaction independent of style. |
| Pipes, files and editor capture | Check exact UTF-8, LF and flush, including mixed terminal and redirected handles. | No generated escapes or keyboard assumptions. A supplied pipe can still answer a prompt. |
| WASI Preview 1 | Use [fd_read and fd_write](../../Experiments/ConsolePortable/wasi.ts) on supplied descriptors. Test short transfers and errors. | Keep capabilities false for the plain command. Descriptor access alone offers no terminal negotiation. |

A terminal description database covers more devices but brings a deployment
dependency and version differences. A bundled subset is reproducible but
will miss features. [confirm] Start with a small tested subset and allow
a host that knows its pane or terminal to supply a richer implementation.

### Raw input, failure and cleanup

`Read` already returns a Unicode scalar. It cannot promise a keystroke,
an arrow key or an immediate reply. [confirm] Model raw bytes, decoded key
events and line editing separately. A browser key event need never have a
corresponding byte sequence. A terminal escape sequence can span reads.
Define the ambiguity between Escape and a sequence, paste handling, echo,
interrupts and timeouts before advertising key support.

Try an exclusive mode lease on the same session. Acquire before any buffered
line lookahead, save existing state and restore it on success, fault or
cancellation before returning the endpoint. Refuse conflicting readers.
If acquisition fails cleanly, a menu can accept numbered lines. If echo
control is required for private input, refuse before prompting. After partial
input or a failed restore, stop and report the state. Never reread consumed
input as a line.

For a short write continue only from the acknowledged offset. Fail on zero
progress for a nonempty write. A failed flush can leave visible bytes.
Keep failed writes, cancellation and unknown outcomes outside ordinary value
recovery. No automatic replay. Preserve the primary failure and record any
cleanup failure separately. A synchronous blocked read may need to drain.
Test that distinction separately from prompt cancellation in a browser.
See [application boundaries](../../Experiments/Computation/ApplicationBoundaries.md).

### Does the split hold beyond Console?

[confirm] Compare these boundaries before introducing a common provider API.
Each service needs its own authority and failure rules.

| Service | Portable work | Granted operation and counterexample |
| --- | --- | --- |
| Filesystem | Parse a documented logical path and decode bytes explicitly. Keep native names and case rules with the host. | Start with reading a file relative to a granted directory. A string prefix check cannot contain a link traversal. Refuse when the host can't enforce containment. |
| Clock | Compare instants, compute durations and format supplied values. Check conversions against the [Instant example](../../examples/periods/Instants.gv). | Observe wall time and monotonic elapsed time separately. A wall clock step backwards mustn't extend a monotonic deadline. Report precision and range. |
| Time zones | Convert an instant using explicit, versioned rules. Return both candidates for a repeated local time and identify a skipped time. | Obtaining the local zone or updated rules is an observation. Missing rules can't silently mean UTC. Compare bundled reproducibility and size against host updates and drift. |
| Arguments | Parse an immutable supplied vector with documented encoding and indexing. Preserve empty elements and ordering. | The launcher supplies values. Keep the existing single main argument and its stdin convention intact. A browser needs no simulated shell. |
| Environment | Search an explicitly supplied snapshot with declared name comparison. Distinguish missing from empty. | Grant only named entries. Live reads require a separate effect. A denied lookup can't masquerade as a missing key and trigger an unsafe default. Keep values out of diagnostics. |

For files, compare a host-provided immutable blob with an open stream. A blob
avoids cursor aliasing and works for browser-selected content. A stream bounds
memory but needs close, short-read and cancellation rules. Try both on the
same importer. Track conflicts by actual resource, including aliases through
different paths. Serialize conservatively when independence is unknown.
Test independent roots for unnecessary waits. Defer replacement and durable
writes until partial progress, acknowledgment and uncertain commit can be
reported. A successful Console flush proves nothing about file durability.

For clocks, run a deadline twice with scripted observations. Reusing one
sample must share the value. Two requested observations must remain distinct.
For other devices, test a printer that accepted a job before disconnecting
and a sensor with no fresh sample. Neither “retry the write” nor “return zero”
is a general fallback. Give each a separate operation contract before sharing
plumbing for binding, limits and diagnostics.

For HTTP, bind an allowed destination and a bounded response stream.
Redirects require a fresh destination check. A disconnect after sending a
request may leave its outcome unknown. For graphics and audio, grant a
surface or output stream with negotiated formats and queue limits. Distinguish
accepting a frame or buffer from displaying or playing it. A lost device
ends that session. Any switch to another output needs its own grant.

## Open questions

These choices need maintainer review before changing behavior. Each proposed
experiment could narrow the recommendation.

| Decision for review | Recommendation [confirm] | Cost or reason to reconsider |
| --- | --- | --- |
| What must every deployment include? | Publish portable contracts and a per-deployment support list. Require exact behavior for each advertised operation. | Some programs will fail to build for smaller hosts. Measure embedding the Unicode tables in the synchronous Wasm path before mandating a baseline. |
| Who supplies adapters? | Ship defaults with opt-in host replacements under exact contracts. Start with static binding for AOT. | If two real embedders need runtime discovery, compare a versioned external interface with rebuilding the host. |
| How much can the device change? | Preserve UTF-8 and pure measurements. Allow plain styling and application-chosen ASCII layouts. | Existing programs can branch on the three booleans. Version any revised detection policy and compare old transcripts. |
| How should optional authority work? | Keep required calls checked up front. Trial an explicit request for optional modes with distinct unavailable and denied outcomes. | New result types and lifetime rules affect the verifier, hosts and tools. Prefer separate entries if there is no shared use case. |
| How should a duplex program order a prompt? | Keep existing programs on shared Console order. Use a scoped `serial` region as the baseline for a separate duplex profile. | Compare an ordinary library convenience with the explicit region. Check buffered input, failed flush, concurrent output during editing and cancellation. |

## Graduation criteria

[confirm] Advance in independently testable phases. Record any new rule in
an ADR and connect the spec, compatibility cases and user guide before
depending on it.

1. **Capture the baseline.** Run the calculator with a library call, the
   same addition inline and a control that just prints the second number.
   Check 5 and 8 for 13, then 2147483647 and 1 for overflow after both
   prompts. The control isolates Console from helper calls and arithmetic.
   Distinguish a [browser plan restriction](../../Experiments/ConsolePortable/console.js)
   from a missing stream. Repeat with a delayed second line.
   Use [Legacy](../../Experiments/ConsoleChecks/Legacy.json),
   [Prompt](../../Experiments/ConsoleChecks/Prompt.gv), Welcome,
   [Details](../../Experiments/ConsoleChecks/Details.gv) and
   [Measure](../../Experiments/ConsoleChecks/Measure.gv). Record required
   bindings, exact output, observed effects, failures and expected refusals
   for source and reopened models. A missing binding behind a guard must
   fail without I/O. Measure needs no streams.
2. **Compare providers.** Exercise the checked runner, compiled CIL, AOT,
   browser plan, synchronous Wasm and standalone WASI separately. Substitute
   a recording host and a deliberately mismatched host. Compare empty input,
   bare CR with the pipe held open, split UTF-8, invalid style on a plain
   sink, a failed prompt flush and a late device failure. Require the same
   ordered prefix where supported. Report differences in available diagnostics.
3. **Qualify devices and packaging.** Run the device matrix with both real
   endpoints and controlled fixtures. Record host versions, profile, redirects,
   imports, required files, cold start and bytes shipped. Reopen the delivered
   artifact in a clean environment. Keep simulated transcripts, actual screen
   checks and installed tools separate. Recheck older hosts against new callers.
4. **Trial optional interaction.** Compare a menu and a private prompt under
   line-only, raw-capable, denied, canceled and interrupted sessions. Verify
   restoration and no double read. Reject the design if it needs ambient
   authority or changes an existing transcript without an explicit transition.
5. **Try independent services.** Read a scoped file, run the scripted clock
   through a zone transition and parse supplied arguments with a filtered
   environment. Repeat with missing grants, aliases, resource exhaustion and
   stale data. Promote only the shared mechanisms demonstrated by two services.
   Keep unsupported operations explicit in the [delivery checks](../specs/execution.md#target-selection).
