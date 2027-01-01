# Payment contracts and relinking

This isolated study compiles Give source and rereads its verified entry packages. It uses the compiler project reference. The retained advisory and scoped domain checker are internal to their executables, so the project links those two original files directly. No production syntax or authority changes.

From the repository root with .NET 10, run

```sh
dotnet build Experiments/PaymentEffects -c Release -p:NuGetAudit=false
study=Experiments/PaymentEffects/bin/Release/net10.0/PaymentEffects.dll
dotnet "$study"
dotnet "$study" --contract
dotnet "$study" --manifest
```

## Public contract

`--contract` emits compact UTF-8 JSON without a trailing newline. It needs only the concrete package and export. Version 1 lists the verified entry, input and output ports and exact external operations in ordinal name order. Each operation includes its signature, effect, logical resource, sorted groups and conservative possible-demand flag. False still requires a binding. True promises neither execution nor a count.

Sixteen private calls survive as checked edges. The compiler expands a separate sixteen-layer local lambda chain ending at the quote operation. No helper needs a repeated list. An arithmetic edit at the deepest retained helper leaves the public surface unchanged and changes the application pin. An additional operation in the deepest local lambda becomes a public requirement. The retained package cannot reconstruct erased source paths.

A written uses ceiling checks an upper bound. Unused allowances add no operations or grants. The proposed pure promise checks for zero external link obligations, including dormant sites. A checked division may still fail. This experiment does not prove termination, internal mutation safety or constant eligibility.

## Specialization and approval

An abstract service and a read callback each need an independently reviewed typed upper bound when substituting bodies. The fixture binds the Quote operation to a checked Fees.Compute package. It admits only read dependencies there and host-free leaf implementations. Callback replacement changes the specialized operation set even when the caller package stays identical. An optional ceiling on this specialization covers both packages.

`--manifest` emits the exact proposed relink document. It binds the two inferred surfaces, reviewed bounds, application digest, target and sorted operations with scopes, routes and implementation digests. Package pins cover canonical EntryPackage.Write bytes. Document pins are uppercase SHA-256 over the exact UTF-8 document. The executable contains separate fixed approvals for baseline, logging, dormant read and callback replacement. These are local test vectors. A real host must authenticate and select current approval independently.

Relink compares the supplied bytes with both the trusted digest and a fresh derivation. It checks explicit grants through the package linker and dispatches only the verified implementations. The mock host supplies receiver configuration and can revoke an old scope even under the same pin. Give code has no target or endpoint policy. These in-memory simulations contact no payment service.

| Change | Review outcome |
| --- | --- |
| Logging or dormant backup read | New exact obligation. Review before linking. The backup never runs. |
| Callback switches from Rate to Discount | Recheck callback and service bounds and replace the grant and pin. |
| Logging removed | No new use. Drop the excess grant and approve the narrower deployment explicitly. |
| Changed private body, provider code, scope or target | Previous manifest cannot authorize the change, even with an identical inferred contract. |
| Reordered provider list or allowed domain members | Canonical identity is stable. |

The tests exercise both runners, precondition failure before dispatch, ordered logging with an unused result, missing grants, stale or tampered metadata, and host revocation. This fixture covers one unary integer export per package and one explicit callback layer. It does not model arbitrary higher-order Give calls, concurrent real receivers, untrusted native code or a general-purpose manifest reader.
