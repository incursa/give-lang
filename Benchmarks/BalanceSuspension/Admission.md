# Slot 30 · Balance deployment admission

All four deployments passed 37 cold launches apiece. Each matched 120 prior policy outcomes and 18 instrumented plus 18 uninstrumented checks. The [protocol](Protocol.md) selects asset-held and both-held for separate analysis. No measured rows appear in this admission.

The .36 runtime matches the prior join03 runtime byte for byte. The async03 change affects untraced admission and provider invocation. Both AOT builds and both JIT callers use the same managed JoinRun.dll. We disabled managed PDB output for this build to avoid embedding different paths in linker inputs. The code region before CLR metadata matches the Slot 25 caller. The native images are different. The JIT directories differ only in Monad.Runtime.dll.

| SHA-256 | Pin |
|---|---|
| .36 archive | `6cf12589406f6a65ccae9f6c2400196d772ddcbc7bb2acd7e4c3c3d2bb188295` |
| async03 patch | `b3cd40663085a84c4c8ba06df7e544886b163beb12b0733bc6bb91a657d13524` |
| .36 runtime | `c935db77185d7ef15a3594dff70bd9243627f47b45e6b2db8f915555fb0134d8` |
| async03 runtime | `bf79f784866a05dfdc431902c816b4fb74d113ca835643a4f91fc9dc59b49830` |
| MatchedFlows.dll | `490c5db90f7336b64558e80e1ae29dfb1a0263d2dfb5708a648856c9051605a8` |
| Caller IL | `ce2f47ae0233e5a70779a7d10205f1f798c6de81b1116beac655d5431cd04a9f` |
| .36 native | `cd23ef8f575a99f647544d443daa47cbdc4ce1c60b9b3fa2d29544d1431e8460` |
| async03 native | `c0ae1ececdecab44930b03943c5b91d427fa8f466793990101165e58880bd71f` |
| 288 launch order | `f8e272246d18243cdde9fa98b87818540c9ad3d672e2a1f98589db789825488b` |
| Compact cold evidence | `19996638ad08de5c000ad1dd219f03e8167c2ebab1afaccb63522b8f257745ff` |
| Expanded canonical payload | `d3be04d6dc8b93a4a23016f08aa1f3858449b9aec30e3b642f75664bad8a00b6` |

## Offline verification

Use Python 3.10+ from the integrated checkout with the designated external reservation path absent. The [compact archive](cold30.json.gz) stores identical stdout once per digest. Replay restores each record, checks the complete payload digest and compares every outcome with the archived Slot 25 reference and the event oracle. It needs neither .36 runtime sources nor private build outputs. The historical source checks in plan.py are for rebuilding the original pair.

```sh
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 96; }
gate() { guard; "$@"; }
H=Benchmarks/BalanceSuspension
gate python3 -B "$H/cold30.py"
gate python3 -B "$H/test_cold30.py"
```

## Private reproduction with separate build authorization

Use the [Slot 25 production recipe](../ServiceJoinCases/Protocol.md) with the same SDK, pinned seven-package offline feed, local package cache and environment. Start with a fresh W containing the verified .36 archive in src and trial. Apply async03.patch in trial only after git apply --check --whitespace=error. Add this harness in src. Keep the verified patch at W/async03.patch. Use the unchanged two-side production loop ending at flows.json, with outputs under tmp/prod27. Supply the approved local OpenSSL and Brotli linker paths. Do not run the old deployment or measurement steps. From W/src, with H and gate as above, run once in a new workspace.

```sh
gate python3 -B "$H/plan.py" --trial "$W/trial" --patch "$W/async03.patch"
gate python3 -B "$H/deploy.py"
gate python3 -B "$H/admission30.py" "$W/locked"
gate python3 -B "$H/slot30.py" freeze "$W/locked"
```

Use the exact reviewed deployment PIN. Native images and linker response files may depend on absolute build paths. Historical digests bind these specific builds. Changed builds require new review. Verification runs no service.

```sh
gate python3 -B "$H/slot30.py" verify "$W/locked" "$PIN"
```

## Reservation

The deployment manifest records cold checks and deployment identity only. Before authorization the lead must independently clear the actual runtime pair including cancellation, callback isolation and settlement, and review the deployment pin. Keep the formal receipt separately with the approved reservation. Approval sets GIVE_BALANCE_APPROVED to PIN and specifies the external GIVE_LAB_LOCK, GIVE_LAB_HOLD and GIVE_LAB_RESERVATION (SHA-256 of HOLD). Only that reservation permits the following one-shot command. The collector requires a new capture directory, takes a nonblocking exclusive lock and keeps all process and load records including failures. Preserve HOLD for the lead and stop after release.

```sh
python3 -B "$H/slot30.py" collect "$W/locked" "$PIN"
```
