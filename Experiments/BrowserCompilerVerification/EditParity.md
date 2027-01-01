# Browser compiler edits and repairs

The Give compilers at `4eddef7`, `2ffc796` and `d2ca7db` emitted programs
for two inputs rejected by the reference compiler. WebKit and Chromium
agreed with each other. The failure also occurred before browser emission
in the checked and prepared Give application.

## Implicit forwarding

Start each program with `namespace Trial;\r\n` using a real CRLF. Keep the
rest on one line. The [reference open helper check](../../Compiler/GiveGenericOperations.cs)
reports `GV2082` at the call to `K` in both programs. Change only that
call from `K(x)` to `K<T>(x)` for the passing control.

```give
T K<T>(T x){return x;}T F<T>(T x){return K(x);}public int main(){return F(1);}
```

```give
T F<T>(T x){return K(x);}T K<T>(T x){return x;}public int main(){return 1;}
```

| Source | Reference location | Give offset | Image bytes | SHA-256 |
| --- | --- | ---: | ---: | --- |
| Called | (2,42), offset 59 | -1 | 118 | `ad2ac769ee5c4927db7458e919d94e03a511d3b3385ac53d7e3a5e443dddb637` |
| Unused | (2,20), offset 37 | -1 | 116 | `ea917d5735d47e66059c7bcdea7fa9e6466490ec02b8f03098e76da424f255bc` |

Each worker returned 1 and offered a download for the invalid input.
Each direct export returned the same image as its worker. In each pair
the invalid and repaired images were byte-identical. Both valid repairs
passed the editor, download, loader and execution checks. The regression
requires a refusal on the original input, including in the unused body.

The Mac compiler at `3793e0ce31e982eb28fa0b091ef1925a10108849` with
backend `430f66c` refused both inputs at 59 and 37. Both browsers placed
both carets, then compiled, executed and downloaded each repair. The
2,626,923-byte compiler had SHA-256
`10f212073f9bdb37559e6526f0d7ccf177ab94ab09ea4609e1d5d0567a6df5f0`.
Its separate edit run executed all 47 calls across 12 supported programs.
The two unused-body length diagnostics moved to 37. This brought the
number of matching offsets to 17/31. The open helper, typed local and
two optional repairs remained unsupported on that branch.

## Run the checks

Use the [macOS setup](MacParity.md#reproduce-the-comparison) to run these
checks on `HEAD`. The recorded runs used compiler `d2ca7db`, backend
`430f66c` and the offline intercepted page.
The separate compiler `2ffc796a65218525317371351ddfc680d89e161f` also used
`430f66c` for the forwarding check. The first run used compiler
`4eddef7ec4e95f4137305990482d9b796fadc661` and backend
`587fdeae1c276304c92a9042b28453efe8df96b1`.

```sh
dir=Experiments/BrowserCompilerVerification
nice -n 15 pwsh -NoProfile -File "$dir/check.ps1" -Filter edits -Browser both -InterceptPage
nice -n 15 pwsh -NoProfile -File "$dir/check.ps1" -Filter forwarding -Browser both -InterceptPage
```

The second command exited 1 at `d2ca7db`. Each browser report records
`unexpectedImages` under the worker and direct paths, including the size,
digest and comparison with the repaired image. The first command also
fails with `-RequireParity` while positions differ or repairs are unsupported.
The Mac fix was in compiler `3793e0ce31e982eb28fa0b091ef1925a10108849`.

## Paired edits

[EditCases.cs](EditCases.cs) changes one span in each reference-valid source.
At `d2ca7db` the two valid optional programs compiled. Node and both paths
in each browser passed 55 calls across 14 programs (48 values, four
overflows, one division by zero and two bounds faults). Both editors
verified 33/33 carets and executed and downloaded 28 repairs. The three
edits to the open helper and typed local still had unsupported repairs.
All 19 matching offsets out of 31 had working repairs. The four optional
differences in the table below were resolved.

At `4eddef7` 12 programs compiled and four were unsupported. Node and both
paths in each browser reproduced all 12 images and 47 calls (40 values,
four overflows, one division by zero and two bounds faults). The editor
placed 35/35 carets in each browser, including the four unsupported sources.

Of 31 invalid edits, 15 matched the reference offset. Both editors executed
and downloaded the repair after 23 edits. Of those, 14 matched the reference
offset before repair. Eight other edits shared four unsupported repairs.
One such edit, `option-access-payload`, matched offset 48 even though the
valid optional also stopped there. That match gives no evidence that the
payload type was checked.

| Invalid edits | Reference code and offset | Give offset at `4eddef7` |
| --- | --- | --- |
| `recursive-choice-conflict` | MS5110 at 110, the recursive call | 116, the nested generic call |
| `type-application-unknown` and `type-application-arity` | GV2084 at 89, the outer type | 91, the inner argument |
| Both `type-application-mixed` edits | GV2084 at 89 | 108 |
| `unused-body-length` and `unused-body-length-mixed` | GV2082 at 37, the operation | 44 and 61, the argument |
| `range-mixed-high` and `range-mixed-low` | MS5109 at 48, the expression | 67 |
| `open-helper-field` | GV2082 at 59 | 37, as on the valid helper |
| `typed-local-field` and `typed-local-argument` | MS5100 at 86 and MS5108 at 74 | 58, as on the valid declaration |
| `option-access-member` and `option-access-predicate` | MS5100 at 68 and MS5108 at 57 | 48, as on the valid expression |
| `option-function-member` and `option-function-payload` | MS5100 at 46 and MS3058 at 85 | 22, as on the valid helper |

For the mixed cases the inserted text is `/*🚲é*/\r\n\t/*日*/\r` with a
combining acute accent and real line endings. It adds 17 UTF-16 units between
the two positions. The outer position stays fixed. The editor compares the
actual textarea value and its selection after newline normalization.
