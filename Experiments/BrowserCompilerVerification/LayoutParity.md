# Inferred calls returning applied records

WebKit and Chromium emitted programs for all 12 [edits](LayoutCases.cs)
that the reference rejected. The two Mac compiler revisions gave the same
results. This is a disagreement between compilers. Both browsers agreed
on the emitted bytes and results.

## Smallest cases

Use `namespace Trial;\r\n` before each body with a real CRLF. Offsets count
UTF-16 units from zero. Keep the body on one line.

```give
record B<T>{T x;}B<T> W<T>(T x){return B<T>(x);}public int main(){return W(Recover(1,2)).x;}
```

The reference gives `GV2084` at 91 on `W` with the message
`No matching closed layout for this private call.` Both workers returned
1 and published 120 bytes. Change `W(Recover(1,2))` to
`W<int>(Recover(1,2))`. The reference accepts the edit and returns 1.
The browser image stays identical.

```give
record B<T>{T x;}B<T> W<T>(T x){return B<T>(x);}int F(int n,int s){if(n<=0){return s;}return F(n-1,W(Attempt(7).value).x);}public int main(){return F(1,0);}
```

Here the reference gives `MS5110` at 111 on the recursive call to `F`.
Writing `W<int>` in the recursive argument makes the reference return 7.
Both workers returned 7 and the same 278 bytes for either spelling.

## Reproduce the failures

Use the [macOS setup](MacParity.md#reproduce-the-comparison) to check
the standalone compiler on `HEAD`. The two recorded compiler revisions
were `fb36abc0d4b6df15bc2b1ab05477a8bf98fb3826` and
`ba5e8b1882852485af5b6a4c5df80da7ba77769a`. Both used backend
`d9323e1264abb08a43ebedb321da3a22f60d1010`.

```sh
dir=Experiments/BrowserCompilerVerification
nice -n 15 pwsh -NoProfile -File "$dir/check.ps1" -Filter layouts -Browser both -InterceptPage
```

Both recorded runs exited 1. Node, both page threads and both workers
accepted all 12 reference-invalid edits. Both editors showed values
and download links on those edits. They then ran all 12 repairs and
verified each download. The case files were identical. The browser
reports differed only in the elapsed times shown in the editor.

| Compiler | Bytes | SHA-256 of `give-compiler.wasm` |
| --- | ---: | --- |
| `fb36abc` | 2,949,915 | `60f521a7880520815d6675ccbef01f1a5f969acc0c1cbb73fa132c6e9b2e7d0a` |
| `ba5e8b1` | 2,981,507 | `00a04fda308585fa4580b3508ecefe567d8159e59cf6171375bba75e6d446abe` |

| Edit after `layout-` | Reference code and offset | Bytes | Value |
| --- | --- | ---: | ---: |
| `recover-inferred` | GV2084 at 91 | 120 | 1 |
| `option-inferred` | GV2084 at 91 | 130 | 7 |
| `attempt-inferred` | GV2084 at 91 | 120 | 7 |
| `error-inferred` | GV2084 at 91 | 180 | 2 |
| `absent-inferred` | GV2084 at 91 | 203 | 0 |
| `bool-inferred` | GV2084 at 94 | 157 | 1 |
| `text-inferred` | GV2084 at 98 | 185 | 2 |
| `pair-inferred` | GV2084 at 109 | 205 | 7 |
| `local-var` | GV2084 at 120 | 134 | 7 |
| `later-removed` | GV2084 at 108 | 130 | 7 |
| `tail-attempt-inferred` | MS5110 at 111 | 278 | 7 |
| `tail-option-inferred` | MS5110 at 111 | 288 | 7 |

Eleven images matched their repairs byte for byte. In `local-var` the
repair changes `var y` to `int y` and keeps `W(y)` implicit. In
`later-removed` it appends `B<int> U(B<int> x){return x;}` after `main`.
This is the only repair that changed the image, from 130 to 143 bytes.
Both returned 7. Each path records size, SHA-256 and `sameAsRepair`
under `unexpectedImages` in the browser report.

## Paired edits on the same backend

Use `-Filter edits` for the paired edits. On `fb36abc` both browsers ran 15 programs
and 58 calls. The [applied helper](EditCases.cs) compiled, but the typed
local still stopped at 58. Both editors verified 32 carets and 29 repairs.
Of 31 invalid edits, 22 matched the reference offset.

On `ba5e8b1` both browsers ran all 16 programs and 61 calls. Both editors
verified 31 carets and 31 repairs. Now 28 of 31 invalid edits matched.
The two edits to the typed local and four malformed type applications
account for the six additional matches. The remaining differences were
`recursive-choice-conflict` (110 versus 116) and the two mixed-line
integer limits (48 versus 67). The reference position comes first.
