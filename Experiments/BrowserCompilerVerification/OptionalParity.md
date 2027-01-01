# Options and results in the browser

The combined compiler at `d2ca7db` emitted 14 programs that the reference
rejected. Seven edits passed an option or result as a generic argument.
Seven exposed a private type in a public signature. Both WebKit and Chromium
ran all 14 and returned 7. Each invalid edit produced the exact bytes of
its valid repair.

## Reproduce an unexpected acceptance

Use `namespace Trial;\r\n` with an actual CRLF before each one-line source.
Count UTF-16 units from zero, including that prefix. The reference reports
`GV2084` at 65 in the first source and `GV4011` at 25 in the second.

```give
T K<T>(T x){return x;}public int main(){return K(Optional(true,7)).value;}
```

```give
public IntOption F(){return Optional(true,7);}public int main(){return F().value;}
```

Move `.value` inside the call, `K(Optional(true,7).value)`, to pass a
scalar. In the second source change `public IntOption` to `private IntOption`.
Both repairs compile with the reference. See the [open helper rules](../DeveloperPreview/Language.md)
and [result visibility](../DeveloperPreview/Language.md#recover-a-record).

[WrapperCases.cs](WrapperCases.cs) supplies the full matrix. Each cell
below gives the reference offset followed by the emitted program size in
bytes. The first two columns of results use `GV2084` and the last two use
`GV4011`. The direct Wasm export returned -1 for all 14 invalid edits.

| Type | Inferred call | Explicit type | Public return | Public parameter |
| --- | ---: | ---: | ---: | ---: |
| `IntOption` | 65 / 130 | 67 / 130 | 25 / 163 | 31 / 161 |
| `IntResult` | 65 / 120 | 67 / 120 | 25 / 142 | 31 / 139 |
| `LResult` for `record L{int x;}` | 81 / 138 | 83 / 138 | 41 / 160 | 47 / 157 |

The shifted explicit `IntOption` call gave `GV2084` at 84 and emitted 130
bytes. The unused public helper with a shifted `IntOption` parameter gave
`GV4011` at 48 and emitted 103 bytes. Both browser workers, their direct
Wasm exports and Node reproduced the unexpected acceptances. Each editor
then compiled and downloaded all 14 repaired images. The per-browser
`unexpectedImages` arrays include the SHA-256 digests, worker results and
comparison with the repair.

## Run the comparison

Start with the [macOS setup](MacParity.md#reproduce-the-comparison) to run
these cases on `HEAD`. The recorded runs used the same offline page and
browser builds. The wrapper regression used compiler
`d2ca7db59a75989655da5e5068865e77f4cad343`.
The optional checks used `42f3282ec4a64b00d395b910fe229d98a5471917` for
its named `Resolve` handlers and checked conversion to `char`. Both used
backend `430f66c07fa5e9c8d7aa5ffe568ffc72972f50f9`.

```sh
dir=Experiments/BrowserCompilerVerification
nice -n 15 pwsh -NoProfile -File "$dir/check.ps1" -Filter optionals -Browser both -InterceptPage
nice -n 15 pwsh -NoProfile -File "$dir/check.ps1" -Filter wrappers -Browser both -InterceptPage
```

The wrapper command exits 1 at `d2ca7db`. Matching browser output cannot
override an unexpected acceptance. Rebuilding the reference driver with
the compiler, model and runtime sources from `d2ca7db` produced byte-identical
`cases.json` and `browser.json` to the `71931d2` checkout in the `parity`,
`edits`, `forwarding` and `wrappers` comparisons.

## Optional demand and fault order

[OptionalCases.cs](OptionalCases.cs) pairs 31 invalid edits with 16 valid
programs. One pair of success handlers accepts the same payload. At 1,
reading it divides by zero and ignoring it returns 10. A second test
captures a nested record. The first fault in declaration order determines
`error`. Accessing a field of a failed capture raises `Contract` even if
that field alone would have succeeded.

On both rows, Node, each browser worker and each direct browser path matched
all 16 images, 77 calls and 31 Give refusals. Each path returned 59 values,
three overflows, two divisions by zero, two bounds faults, six contract
faults and five invalid values. Both editors placed 31/31 carets, ran
31/31 repairs and verified the downloads. They displayed all five fault
labels and retained the correct image when only the arguments changed.

| Compiler and backend | Compiler bytes | Matching reference offsets | Compiler SHA-256 |
| --- | ---: | ---: | --- |
| `20e9c4b` and `587fdea` | 2,099,141 | 19/31 | `a5c85d3cae3de487e60cb7e7c083a19fc69434f199e9900e157b28db009f9128` |
| `42f3282` and `430f66c` | 2,304,052 | 21/31 | `84903cc28ea366638c272a9ea43625513bfa494c00e361d7a4c7307286b4a7a6` |

The [macOS report](MacParity.md#recorded-runs) lists the full IDs for
the earlier comparison. The two attempted method
calls, `.hasValue()` and `.value()`, moved from 48 to 62 and 55 to 84
respectively. Both now match `GV2011`.

| Outstanding edits at `42f3282` | Reference code and position | Give position |
| --- | --- | --- |
| `option-visibility-internal` | GV4011 at 27 | 18 |
| `option-cycle-mutual` | MS5110 at 93, the closing call | 44, the first call |
| `option-text-length-type` and `attempt-text-type` | MS5108 at 55 | 48 |
| `option-text-position-type` and `option-text-position-mixed` | MS5108 at 60 and 77 | 48 |
| `option-guard-nested` | MS5108 at 62 | 74 |
| `option-recursion-field` and `option-recursion-type` | MS5110 at 63 | 94 and 69 |
| `option-nested-member` | MS5108 at 113 | 172 |

The browser API supplies one offset. Only the reference supplies a code.
Use `-RequireParity` to make these location differences fail the check.
