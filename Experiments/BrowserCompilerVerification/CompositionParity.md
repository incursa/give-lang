# Generic calls, records and options in one program

WebKit and Chromium both ran 79 calls across 18 programs on the combined
Mac compiler `0db620f`. Both refused 32 invalid edits and pointed to the
reference position on 26. Each editor placed all 32 carets at the reported
positions, then executed the repaired programs and verified their downloads.

## Reproduce the comparison

Use the [macOS setup](MacParity.md#reproduce-the-comparison) to run the
[composition filter](CompositionCases.cs) on `HEAD`. The recorded runs
used the same reference checkout, Playwright builds and offline intercepted
document with compiler
`0db620f98a1f54ea7b44ff8395b4fb3bec6bdb79` and backend
`430f66c07fa5e9c8d7aa5ffe568ffc72972f50f9`.

```sh
dir=Experiments/BrowserCompilerVerification
nice -n 15 pwsh -NoProfile -File "$dir/check.ps1" -Filter composition -Browser both -InterceptPage
```

The import-free compiler was 2,765,963 bytes, SHA-256
`5e5d60fc592509ff1a18a49a4453b886e076e46ce556fc8ee9f276f58c173355`.
Node, each browser worker and each direct Wasm path matched all program
images, calls and Give offsets. Per path there were 66 values, four
overflows, one division by zero, three bounds faults and five contract
faults. All four fault labels and the corresponding downloads were
checked in each editor.

## Two diagnostic differences

Start each source with `namespace Trial;\r\n` and a real CRLF. The
positions below count UTF-16 units from zero. Only the reference supplies
a code.

```give
int F(int n,int s){if(n<=0){return s;}return F(n-1,s+Optional(true,n));}public int main(){return F(1,0);}
```

The reference reports `MS5110` at 63 on `F`. Give reports 71 on `Optional`.
Replacing the option with `false` gives the same positions. Replacing it
with `1` makes both compilers accept the program and return 1. The longer
`tail-option-wrapper` puts the expression inside `Last` and gives 94 and 109.

```give
record B{int x;}public int main(){return Attempt(B(1).z).value;}
```

The reference reports `MS5108` at 67 on `B`. Give reports 72 on `z`.
Insert `/*🚲é*/\r\n\t/*日*/\r` before `z` with a combining accent and
real line endings. The reference still gives 67 and Give moves to 89.
Replace `z` with `x` to get 1. The longer `capture-after-field-member`
puts the construction inside a generic helper and gives 95 and 127.

Playwright's text insertion preserved the original line endings on
all 32 WebKit edits. Chromium normalized all 32 to LF. On the shorter
example the WebKit selections were [72, 72] and [89, 89]. Chromium
selected [71, 71] and [87, 87]. These selections point to the same
field in the respective textareas. The normalized reference positions
were 66 in Chromium and 67 in WebKit.

Projection order also matters on valid input. In `capture-before-field`
the record contains `7/n`. At zero the failed record has no payload, so
accessing its field raises `Contract`. Moving the field access inside
`Attempt` in `capture-after-field` captures a scalar and returns its
default value of zero.

## Existing comparisons on the merged compiler

Replace `composition` with each filter below to run it on `HEAD`.
Each recorded row ran in Node, both browser workers and both direct paths.

| Filter | Programs / calls | Matching reference positions | Result |
| --- | ---: | ---: | --- |
| `parity` | 50 / 636 | 49/51 | Only the [range cases](MacParity.md#refusal-positions) differed. |
| `edits` | 14 / 55 | 21/31 | The two unused helper diagnostics now matched. Three edits still had unsupported repairs. |
| `forwarding` | 2 / 2 | 2/2 | [Both implicit calls](EditParity.md#implicit-forwarding) were refused. The strict check passed. |
| `wrappers` | 14 / 14 | 7/14 | All seven generic arguments were refused. The seven [public signatures](OptionalParity.md) still emitted images. |

The preceding compiler `f7dcc89cef2e3f49659da5d6d1471c60ee7776c8` on
the same backend emitted images for all 14 invalid wrapper edits. At
`0db620f` both editors placed the seven generic argument carets, then
executed and downloaded all 14 valid repairs. The seven public signatures
still make the check exit 1. Each emitted the same bytes as its private
repair and returned 7 in both workers.

## WebKit worker stack with the value host

The recorded test used the same compiler and page with backend
`b656c8cc8db9037e8b6e34e8ba1d9c83b23da893`. Select the two-entry Wasm
engine to check the current compiler.

```sh
nice -n 15 pwsh -NoProfile -File "$dir/check.ps1" -Filter composition -Browser both -InterceptPage -Engine wasm
```

The recorded run exited 1. Node, both direct page threads and Chromium's
worker passed all 79 calls and all 32 refusals. The WebKit worker matched
14/18 images, 56/79 calls and 24/32 refusals. The editor verified 16/32
carets and 19/32 repairs. Every reported issue included
`Maximum call stack size exceeded.` The valid cases hit were
`forward-pair`, `tail-option`, `tail-pair` and `loop-box`. The failures
depended on request order. The browser report preserves the individual
responses even when other calls succeed.

The hosted compiler was 3,756,116 bytes with SHA-256
`42ad176e13c2a5ff09ee46d79a54317063ff60b9afc630c2898eb645d8eb1066`.
The separate diagnostic module was 3,755,971 bytes with SHA-256
`6108c6d6430d2e72eb251cae3ff9b63a2b4f22d1d3fb3c5c5fb44076b7e796b9`.
The second run used backend `430f66c`, the default at the time.
The modules, value host, page, case file and both browser reports were
byte-identical across the two runs.

The last two cases each start a fresh worker and repeat the same request
six times. Use the usual CRLF prefix, an empty argument list for the
first program and the input 1 for the second.

```give
public int main(){return Optional(true,1).value;}
```

```give
public int main(int n){return Optional(true,n).value;}
```

The constant produced the same 115 bytes on all six requests in both
browsers. WebKit returned 122 bytes and the value 1 on the first
parameterized request. Requests two through six all failed with the
stack error. Chromium matched all six 122-byte images. See `repeats` in
`wasm-webkit.json` and `wasm-chromium.json`. The ordinary source and
editor comparisons use their own workers. Repeated requests are separate
from the 79 execution checks.

With `-Engine standalone` the two backends produced byte-identical
compilers and case files. Both browsers matched all 79 calls, 32
refusals, 32 repairs and both six-request sequences on each backend.
