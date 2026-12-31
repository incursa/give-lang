# One public bound, exact operation paths

This experiment uses the existing FrozenEffects checker. All notation here is exploratory. It introduces no production signatures, permissions, package formats or new category of callable function.

```sh
dotnet build Experiments/ScopedEffects -c Release -m:2 -nr:false --artifacts-path tmp/scoped
dotnet tmp/scoped/bin/ScopedEffects/release/ScopedEffects.dll
dotnet tmp/scoped/bin/ScopedEffects/release/ScopedEffects.dll --explain
```

## Compress the display, keep the checks

A possible public signature is `int Price(int key) uses Orders.Pricing`. The short name expands under a separately pinned digest of the domain name and sorted, typed host contracts, including ordered resources and groups. Changing declaration order preserves the digest. Renaming, widening, downgrading an ordered operation or changing its groups requires review. The digest detects drift relative to a trusted reference. It cannot authenticate the registry by itself.

The fixture generates a real Give entry with 15 nonescaping helper layers, 15 alternative reads and one ordered journal operation. The generator also produces matching pre-inlining call facts for the checker. The public bound expands once. Private helpers inherit no authority and need no repeated annotations. Adding Admin in the deepest helper fails even with Admin present in the host catalog.

Use `--explain` to see a witness path to each exact operation. The generated call paths precede inlining. The checked package independently corroborates the full operation set, types, order claims and groups. General recovery of source paths would need compiler provenance. The compact study supports only unary integer reads and ordered operations. It does not infer arbitrary effectful retained helper bodies.

The entry linker still enforces its own application-specific bindings and scopes, including dormant reads. Excess providers are filtered. An unused allowance in a reviewed larger domain adds no provider requirement. Both runners observe one selected read and one ordered append per key, even though the scalar result ignores the append.

## Which storage changes?

The storage fixture checks and interprets the same closed call and write facts on three-element buffers. The write targets parameter 1 of Store. Append passes its receiver into both positions, so a write through the second position reaches the receiver of Add. The proposed receiver-only `mut` marker belongs on Add. A separate parameter marker belongs on the destination of Into. Names do not determine these results.

| Body | Where the write lands | Observable consequence |
| --- | --- | --- |
| Squares | Fresh local builder | Freezing revokes its writer. Caller storage is unchanged. |
| Into | Argument 1 | A retained reader sees the change even when the method returns a frozen copy. |
| Alias | Caller receiver passed twice | The argument write maps back to the receiver. |
| Copy after filling | Separate frozen storage | The original writer still works. Its next edit leaves the copy intact. |

Escapes are separate bounds. A live read projection observes writes and cannot escape under the borrowed read contract. A retained writer requires explicit mutation and escape bounds. A frozen reference can be retained without write access. Unchecked aliases and escaping local builders cannot discharge a write.

The storage fixture models a finite straight-line subset and assumes complete typed facts. The public domain controls host names independently of the receiver and parameter bounds. Real storage-root extraction across captures, branches and external implementations remains a compiler and host obligation.
