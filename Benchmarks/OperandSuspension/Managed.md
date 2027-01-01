# Slot 33 · managed pair

[Results and offline replay](Slot33.md) cover the completed experiment. The candidate reduced allocation by about 56 bytes per suspended request. The paired measurements left the elapsed time change unresolved. The preparation steps below record how we made the original builds. Use the archived observations for verification.

[Protocol](Protocol.md) · [Production recipe](Build.md) · [Managed receipt](managed.json)

Both isolated managed builds succeeded without warnings. MatchedFlows.dll and flows.json matched each other byte for byte across builds and matched the Slot 30 pins. The runtime beside each compiler matched its emitted copy. The .38b runtime also matched Slot 30's async03 runtime. The .39 runtime differs. The API binding changes only the runtime digest. The inspection and API independently identify Asset at slot 2 and Offset at slot 3, both reading the input from slot 1, followed by the addition in slot 4. The compiler selected two asynchronous independent reads and one join.

| Input | SHA-256 |
|---|---|
| Canonical managed receipt | `d7609eb371905056292c0449e71b8c68e607b6e7715c6b6dac38e82158fe4c4b` |
| base38b runtime | `bf79f784866a05dfdc431902c816b4fb74d113ca835643a4f91fc9dc59b49830` |
| balance39c runtime | `c8887711f9afe0ee4b4c769c005da05c2e8f8366004876363b1ac2eb9a20a243` |
| MatchedFlows.dll | `490c5db90f7336b64558e80e1ae29dfb1a0263d2dfb5708a648856c9051605a8` |
| flows.json | `5c514f028987861a238c6f52b06a614de2c61503dee044488438d91296091e8e` |

With GIVE_LAB_HOLD pointing to the designated absent reservation and the guard from Build.md, run the offline tests. They validate static evidence, control admission and the replay arithmetic against historical records. They do not execute a service or validate a new caller.

```sh
H=Benchmarks/OperandSuspension
gate python3 -B "$H/test_plan33.py"
gate python3 -B "$H/test_stage33.py"
```

## Separate later stages

Only use the private tree at W/source with the environment from Build.md. The verifier expects W/candidate, W/balance39c.patch and the two tmp/prod27 directories. The prior lab paths and inputs remain untouched. No deployment or collection is authorized by this document.

1. Run `gate python3 -B "$H/stage33.py" managed` to verify the actual managed pair, seven packages and host.
2. Only under a build grant, set GIVE_OPERAND_BUILD to the approved managed digest and supply the original approved offline linker paths. Run `gate python3 -B "$H/stage33.py" publish` once. The script creates W/locked, regenerates pinned inputs and publishes one JIT caller and two serial native images. It verifies the original normalized ILC flags and 175 reference digests. Review deployment.json before any launch. If pins differ, retain the files and stop.
3. Only with cold permission, set GIVE_OPERAND_COLD to the approved deployment SHA-256. Run `gate python3 -B "$H/stage33.py" cold "$GIVE_OPERAND_COLD"` once. Preserve the 148 records, cold33.json.gz and manifest.json. Set PIN to the approved manifest digest. For offline checks, `gate python3 -B "$H/stage33.py" verify "$FOLDER" "$PIN"` needs only the latter two files in FOLDER and the archived repository evidence.
4. The independent lead supplies a UTF-8 JSON receipt with fields manifest, order, utc and pair. Use base38b and balance39c as pair keys. Each entry carries caller, native, flows/MatchedFlows.dll, flows/Monad.Runtime.dll and flows.json digests in Slot 30 format. Include the separate semantic evidence in the receipt for manual review. The machine check binds the receipt to the actual deployments and order. It does not replace review of the individual semantic cases. With RECEIPT as its path and APPROVAL as its approved SHA-256, run `gate python3 -B "$H/slot33.py" check "$PIN" "$RECEIPT" "$APPROVAL"` before a reservation.
5. Only under a separate exclusive grant, set GIVE_OPERAND_APPROVED to PIN, with the existing external GIVE_LAB_LOCK, GIVE_LAB_HOLD and GIVE_LAB_RESERVATION digest from the lead. The one-shot command is `python3 -B "$H/slot33.py" collect "$PIN" "$RECEIPT" "$APPROVAL"`. Keep the reservation intact on exit. Do not retry.
6. After release, retain RESERVATION as the approved HOLD digest. Seal once to a new ARCHIVE. For later replay supply the reviewed archive SHA-256. Replay needs the corresponding cold archive and no live deployments.

```sh
gate python3 -B "$H/replay33.py" "$ARCHIVE" "$W/locked/cold33.json.gz" \
  "$PIN" "$RESERVATION" "$APPROVAL" --seal "$W/locked" "$RECEIPT"
gate python3 -B "$H/replay33.py" "$ARCHIVE" "$COLD" \
  "$PIN" "$RESERVATION" "$APPROVAL" --sha256 "$ARCHIVE_SHA"
```
