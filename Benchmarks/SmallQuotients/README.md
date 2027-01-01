# Calendar and Alpha admission

[Decision protocol](Protocol.md) · [Pinned preflight and all commands](manifest.json)

The SHA-256 of manifest.json is `7bc526aeedad986c362df88cc1d2ee7e53fd2609e24d4564da2717d7ff29e129`. Its command list hashes to `5c49ebd03b71a0e43020ac036c67b7f11534259e7120e91cf1ee351e6db1f3fe` with the canonical JSON encoding from Matched/report.py. Every command uses relative paths in the private lab. The archive holds evidence, without executable files. To validate the preflight, independent ordered labels, schedule, numerical rules and synthetic failure cases offline with Python 3.10+ from the repository root, run

```sh
python3 -B Benchmarks/SmallQuotients/test_review.py
```

All 24 admissions passed with empty stderr, 18 managed headers `10.0.16,False,1` and six native headers. The existing callers compare both status and payload on each ordered row and exit on mismatch. No trial, warm-up or clock read occurs with arguments 1024 0. The answer hashes in the receipt identify the independently regenerated expected columns. The callers report success by exit code and header. The scheduled batch totals follow.

| Domain | Valid payload | Mixed payload | Mixed status sum | Mixed failures | Boundary failures in 2,048 |
|---|---:|---:|---:|---:|---:|
| Calendar | 5500721694729216 | 5132217062854656 | 524288 | 131072 | 953 |
| Alpha | 267806720 | 250303488 | 524288 | 131072 | 183 |

## Provenance and private verification

Use the [Slot 29 build recipe](../CalendarFollowup/Admission.md) in isolated scratch for any separately reviewed reconstruction. The source and patch pins are in Protocol.md. Use full.patch, change civil.gv.json to alpha.gv.json for Alpha and set the output directory to lab/alpha/new. The Calendar link came from an independent build of the same patched sources. Both private compiler binaries are pinned separately. The old directories are the archived Calendar candidate and b43f9c7 Alpha. The two reference executables per domain and all valid, mixed and challenge files are byte copies of Matched inputs. Keep challenge as boundary.csv. All plans, kernel API records, linked host IL, generated inputs, binaries and symbols are pinned in inputs.files.

For each Give link keep the .37 or .38 lowering report as lowering.json. Copy Measure.runtimeconfig.json as runtime.json. Normalize only the arm path and package root preceding /packages/ to @arm and @root in Measure.ilc.rsp, stored as ilc.rsp. The canonical refs.json maps each package-relative path starting with packages/ in the response file to its SHA-256. All four response hashes, all 175 references and all four runtime configurations matched. The compiler and link output directories are distinct. Calendar executable and dSYM share UUID 9115E0EF-47B4-3039-AD0B-5A4B27D5B784, Alpha C5A805F1-58C0-3E18-B87F-6505A01B7AF6 for the two new arms.

With the original private LAB, SDK and feed present, the following verifies the deployed files and existing admission without invoking a workload. Set GIVE_LAB_HOLD to the designated absent external reservation path.

```sh
H=Benchmarks/SmallQuotients
PIN=7bc526aeedad986c362df88cc1d2ee7e53fd2609e24d4564da2717d7ff29e129
test ! -e "${GIVE_LAB_HOLD:?}" || exit 96
python3 -B "$H/slot31.py" verify "$LAB" "$PIN"
```

## Separate reservation

The admit command has already run once. Never repeat it against this lab. Only a separate exclusive grant permits collect. It requires GIVE_QUOTIENT_APPROVED equal to PIN, the lead's active external GIVE_LAB_HOLD, its SHA-256 as GIVE_LAB_RESERVATION and an existing external GIVE_LAB_LOCK. The collector refuses an existing capture directory. It takes one nonblocking exclusive lock and leaves the reservation intact.

```sh
python3 -B "$H/slot31.py" collect "$LAB" "$PIN"
```

After release, retain the approved reservation digest in RESERVATION. Seal once to a fresh output. Use the printed SHA-256 as ARCHIVE_SHA for binary-free replay.

```sh
python3 -B "$H/review.py" "$OUT" "$PIN" "$RESERVATION" --seal "$LAB"
python3 -B "$H/review.py" "$OUT" "$PIN" "$RESERVATION" --sha256 "$ARCHIVE_SHA"
```
