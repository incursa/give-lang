# Browser compiler parity on macOS

At `d2ca7db` with backend `430f66c`, WebKit and Chromium each executed
all 636 calls across 50 programs on the intercepted page. The compiler
refused all 51 invalid sources in this corpus. The two out-of-range
integers still gave different reference positions. Separate checks found
unexpected acceptances in [open helper calls](EditParity.md) and
[generic arguments and public signatures](OptionalParity.md).

## Reproduce the comparison

Run in the repository root. The [runner](README.md#run) takes the compiler
and backend from `HEAD` and the reference and driver from the working tree.
The recorded revisions predate the public history. These commands run
the same checks on the current commit, so the results may differ.
The browser install uses the versions pinned by this project's lockfile.

```sh
export DOTNET_PROCESSOR_COUNT=1
export DOTNET_gcConcurrent=0 DOTNET_TieredCompilation=0
export PLAYWRIGHT_BROWSERS_PATH="$PWD/tmp/parity/browsers"
export NODE_OPTIONS=--v8-pool-size=1 UV_THREADPOOL_SIZE=1
export JSC_numberOfWasmCompilerThreads=1
export JSC_numberOfDFGCompilerThreads=1 JSC_numberOfFTLCompilerThreads=1
dir=Experiments/BrowserCompilerVerification
nice -n 15 npm ci --prefix "$dir" --ignore-scripts --no-audit --no-fund
nice -n 15 node "$dir/node_modules/playwright-core/cli.js" install webkit chromium-headless-shell
nice -n 15 dotnet restore "$dir/BrowserCompilerVerification.csproj" --disable-parallel -m:1 -nr:false
nice -n 15 node --test --test-concurrency=1 "$dir/parity.test.mjs"
nice -n 15 pwsh -NoProfile -File "$dir/check.ps1" -Filter parity -Browser both -InterceptPage
```

Add `-RequireParity` to require complete reference agreement. Omit
`-InterceptPage` to check the local file. Each run prints an evidence
directory. Look under `results` for the compiler, HTML, `cases.json` and
per-browser JSON. The offsets in each report follow the refusal order in
`cases.json`. A failed worker does not prevent the direct comparison or the
second browser from running. No server listens on a port.

## Recorded runs

The reference checkout was `71931d2bd88965a6ad5cadf8607c2731f2e0c7ec`.
The host was arm64 macOS 27.2.1 (26B131) with .NET SDK 10.0.302,
PowerShell 7.5.2, Node 25.2.1 and Playwright Core 1.65.2. WebKit 27.2
(2388) and Chromium Headless Shell 159.0.8154.6 (1255) ran sequentially
with separate offline profiles. These are checkout tests. The Playwright
WebKit run does not establish a Safari release result.

The [corpus](ParityCases.cs) adds five bounded tail-call programs with
31 calls and seven nested record programs with 27 calls, including the
[original nested record](Corpus.cs). Both checked and prepared reference
execution ran all 636 calls, including the 20 optional calls outside the
subset at `4eddef7`. Each accepted image must match byte for byte.
Each call checks both exports, including a trap and zero payload on faults.

| Give compiler | BrowserWasm backend | Compiler bytes | WebKit worker programs / calls | WebKit refusals / carets | Chromium worker programs / calls |
| --- | --- | ---: | ---: | ---: | ---: |
| `71931d2` | `71931d2` | 2,516,549 | 28/32, 557/574 | 66/69, 64/69 | 32/32, 574/574 |
| `4e44314` | `bb76fd5` | 2,755,332 | 32/39, 570/601 | 62/62, 60/62 | 39/39, 601/601 |
| `4e44314` | `d8a8ca5` | 2,755,333 | 39/39, 601/601 | 62/62, 62/62 | 39/39, 601/601 |
| `4e44314` | `0c7da2f` | 3,535,876 | 39/39, 601/601 | 62/62, 62/62 | 39/39, 601/601 |
| `329a41b` | `587fdea` | 1,916,743 | 32/32, 574/574 | 69/69, 69/69 | 32/32, 574/574 |
| `0f05159` | `587fdea` | 2,039,176 | 39/39, 601/601 | 62/62, 62/62 | 39/39, 601/601 |
| `20e9c4b` | `587fdea` | 2,099,141 | 45/45, 621/621 | 56/56, 56/56 | 45/45, 621/621 |
| `4eddef7` | `587fdea` | 2,212,221 | 44/44, 616/616 | 57/57, 57/57 | 44/44, 616/616 |
| `d2ca7db` | `430f66c` | 2,362,945 | 50/50, 636/636 | 51/51, 51/51 | 50/50, 636/636 |

All rows used the intercepted document. Both browsers' direct
standalone exports and Node matched all images, calls and Give refusals
on each row. Chromium matched every worker refusal and caret. The final
row had 470 values, 129 overflows, 24 divisions by zero and 13 bounds
failures per path. The standalone compiler SHA-256 was
`2879230f0619c167378b523047270268aea9969d6fa34f154ac31d4271a3b6f9`.
The 601 calls at `4e44314` also passed both workers with `-Engine wasm`
and backend `d8a8ca5`, using a JavaScript value host.

The 636-call run used compiler `d2ca7db59a75989655da5e5068865e77f4cad343`
and backend `430f66c07fa5e9c8d7aa5ffe568ffc72972f50f9`.
The older backend is `bb76fd57fd0d47e985752f99f043f1cff01c227b`.
The separate Mac backend is `d8a8ca5f6c691fb0e1f96fef137957126a8a3f80`.
The three runs with compiler `4e443149f0c2e7ad8fd5f993288de12eea815395`
had identical case files. With backend `0c7da2fb8309414fe7ca1b44dd2b0564f0c36663`
the standalone compiler SHA-256 was `0a08be4ea87a6e692b12e85bcd7c89dd36815c759a026263c466f82764fc73dc`.
The Mac compiler snapshots are `329a41b5a401b1683c0a07a48106d6ce88d6d45e`,
`0f051591f853531e29649a71c03046fda4f3380d` and `20e9c4bf460e487794d2ccc30dcd40a900b197b8`.
The generic helper revision was `4eddef7ec4e95f4137305990482d9b796fadc661`.
The shared backend for these four comparisons was `587fdeae1c276304c92a9042b28453efe8df96b1`.
The generic compiler SHA-256 was `822c204065310cc853959a87840f80697c587b4582cb72f690f49f09652b9915`.

At `20e9c4b` all 20 optional calls ran, including both demanded divisions
by zero. Each path had 456 values, 128 overflows, 24 divisions by zero and
13 bounds faults. The five generic helper programs still stopped at 18.
The compiler SHA-256 was `a5c85d3cae3de487e60cb7e7c083a19fc69434f199e9900e157b28db009f9128`.

## Refusal positions

Each source starts with `namespace Trial;\r\n` using actual CRLF.
Offsets count UTF-16 code units from zero. The reference supplies the first
diagnostic code and position. The browser supplies only an offset. Of the
51 invalid programs, `71931d2` and `329a41b` matched 29 positions, `0f05159`
matched 37, `20e9c4b` matched 40, `4e44314` matched 43, `4eddef7` matched 46
and `d2ca7db` matched 49.
The three `optional-missing` offsets matched at `20e9c4b`.
At `4e44314` Give located the two nested record errors and two bad escapes
with all three prefixes, the wrong result type and the nominal argument error.

| Remaining case at `4e44314` | Reference | Give | What the comparison establishes |
| --- | --- | --- | --- |
| `return n + 2147483648;` and `return n + -2147483649;` | MS5109 at 48 | 52 | The reference reports the expression, Give reports the literal or minus sign. |
| `generic-conflict` with plain, Unicode and mixed prefixes | GV2084 at 73, 81, 88 | 18, 26, 33 | Give stops at the generic declaration before checking the conflicting arguments. |
| `optional-missing` with the same prefixes | MS5100 at 60, 68, 75 | 43, 51, 58 | Give stops at the optional operation before checking the field. |

At `4e44314` five valid generic helpers stopped at 18. At `4eddef7` all
15 calls ran and all three `generic-conflict` offsets matched. Four optional
expressions still stopped at 48, the private helper at 22 and the recovery
case at 56. The optional refusals do not establish member checking. The markers
in [ParityCases.cs](ParityCases.cs) give the complete sources, expected
arguments, results, fault categories and prefix variants. A valid program
that starts compiling automatically enters the execution checks.

## Isolated WebKit failures

**Local file.** Open [worker-blob.html](worker-blob.html) directly. It
uses one byte and no compiler. WebKit reported `NotReadableError` with
`The I/O read operation failed.` for the Blob stream. Reading the same
byte via `new Response(bytes).body` produced 42. The system WKWebView
build 22625.2.8.11.9 also reproduced both results and displayed
`Stopped` for the local compiler page. Both reads returned 42 on the
intercepted origin and in Chromium on both origins. On the local file for
`4e44314` and `0c7da2f` the WebKit worker failed all 101 requests. Its direct exports
still passed all 601 calls and 62 refusals. Chromium passed both paths.

**Worker stack.** With `4e44314` and `bb76fd5`, the worker reported
`Maximum call stack size exceeded.` on `fault-order`, `two-records`,
`record-result`, `rotate-demand`, `nested-demand`, `nested-swap` and
`nested-path-8`. The editor separately failed both `fault-order` edits,
`generic-two-types` and `generic-choice`. These failures depended on the
request sequence. Use the ordered corpus in a new profile. A short input
that exposed the failure in a fresh worker was

```give
namespace T;record R{int x;}R F(int x){return R(x);}public int main(int x){return F(x).x;}
```

The same source produced a 110-byte program on the page thread. A later
successful request does not repair a failed earlier observation.
