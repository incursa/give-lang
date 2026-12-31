# Calendar membership admission

[Measured results and decision](Results.md) · [Replay the original data](replay32.py)

The sections below record the admission checks and the protocol used before measurement. The collection is complete. Use the offline replay to check it.

[Protocol and decision rule](Protocol.md) · [Frozen inputs, checks and schedule](manifest.json)

All 12 zero-trial processes passed with empty stderr and exact headers. Each verified 2,048 ordered (status, payload) pairs, for 24,576 comparisons. No warm-up or timing occurred. The managed callers returned `10.0.16,False,1` and C returned `native`. The admission digest covers the exact command list, every check result and the input record frozen before the first check.

| SHA-256 | Record |
|---|---|
| `2812b5d7d9e86fb795b85e1bd6f12503cb4e334171e6f66d89cfbf8aa92b091b` | Input freeze |
| `7cf63eb222b21cadf6a6aea7c5db39bb3351d614794c49e2d443fe379236ba60` | 64 ordered commands |
| `d6d58f10b03ad5e2a09165bab7c2d30b1ed9ebd918247b05d830323a1547f43b` | Admission manifest |

The valid corpus contains 718 dates in 30-day months, 1,184 in 31-day months and 146 in February. Mixed has 671, 1,115 and 134 successful rows respectively, plus 128 contract faults. Boundary includes 953 faults. These counts describe inputs. They cannot establish how many machine branches execute.

## Source and deployment checks

The baseline is the exact [Slot 31](../SmallQuotients/README.md) Calendar candidate. Both binaries came from existing builds. The .39 Calendar executable and dSYM share UUID F4858725-1E27-3B7A-9A2B-C6E44E00008C. The checked plan, proof, generated API, Wasm and lowering record match .38 apart from the CIL assembly hash. The retained Library source differences were confined to Cil.Numeric.cs, NumericInstructions.cs and NumericTarget.Membership.cs. The compiler binaries have separate pins.

The private lab mirrors Slot 31's civil directory with its new arm copied to old and the supplied candidate in new. Keep normalized ILC responses, runtime files, symbols, analysis and linked inputs at the relative paths in the manifest. The original build directories were compared using the [Slot 31 normalization](../SmallQuotients/README.md). Both used the same host IL, all 175 package references matched byte-for-byte and both feeds and extracted packages matched the seven offline pins. The sibling production directory is the strictly patched candidate. The sibling provenance directory retains compiler inputs, compiler assemblies and build scripts for verification. The archive contains no executable workloads.

## Offline verification

From the repository root with Python 3.10 or later, verify the real manifest and baseline, regenerated label digests, balanced schedule and synthetic replay including adverse and order-sensitive outcomes.

```sh
H=Benchmarks/CalendarMembership
python3 -B "$H/test_membership.py"
```

In the original private scratch only, with the external reservation absent and LAB pointing to the lab directory, verify the deployed bytes without invoking callers. The single-use freeze and admit steps already completed. Leave those receipts intact.

```sh
PIN=d6d58f10b03ad5e2a09165bab7c2d30b1ed9ebd918247b05d830323a1547f43b
test ! -e "${GIVE_LAB_HOLD:?}" || exit 96
python3 -B "$H/slot32.py" verify "$LAB" "$PIN"
```

## Later grant only

The exclusive collector requires GIVE_MEMBERSHIP_APPROVED equal to PIN, an existing external GIVE_LAB_LOCK, the lead's external GIVE_LAB_HOLD and its approved SHA-256 in GIVE_LAB_RESERVATION. It takes a single nonblocking lock and refuses an existing capture. Preserve the reservation and all evidence on exit. Do not retry.

```sh
python3 -B "$H/slot32.py" collect "$LAB" "$PIN"
```

Only after release, use the approved reservation digest in RESERVATION and a new archive destination. Supply the printed digest as ARCHIVE_SHA for independent replay. Inspect absoluteByBlock, flagged processes, first-arm medians, all four repeat ratios and snapshots before making a recommendation.

```sh
python3 -B "$H/report32.py" "$OUT" "$PIN" "$RESERVATION" --seal "$LAB"
python3 -B "$H/report32.py" "$OUT" "$PIN" "$RESERVATION" --sha256 "$ARCHIVE_SHA"
```
