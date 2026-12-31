# Review a Give entry's effects

When a service changes, find out whether the new version might call a provider that used to stay dormant. [Try this with the reminder service](../../examples/reminders/README.md#check-a-rebuilt-service) or run the self-contained example below.

## Infer a contract

`EntryEffects.Infer(package, export, ceiling: null)` reads one public name from a verified `EntryPackage`. The result belongs to `Monad.Computation`.

* `Export`, `Inputs` and `Output` are the exact public signature.
* `Operations` contains one `EntryEffectOperation` per checked host name. Each has a `HostRequirement Requirement`, a conservative `Possible` flag and an immutable array of `EntryEffectSite` values. A site names its `Body`, one-based `Slot`, local signed `Guards` and `Possible`.
* `Write()` returns a fresh canonical contract byte array. `ContractSha256` and `PackageSha256` use uppercase hexadecimal. Package identity covers the entire package, including unrelated exports and linked scalar code.
* The optional `ImmutableArray<HostRequirement>?` ceiling is a typed upper bound. `CheckCeiling(allowed)` performs the same check on an existing report. An explicit empty array permits zero host operations. An absent ceiling makes no assertion. Missing or mismatched declarations throw `InvalidDataException`.

## Use

```csharp
var package = EntryPackage.Read(packageBytes);
var report = EntryEffects.Infer(package, "Shop.Pay");
report.CheckCeiling([
    new("host.Shop.Quote", ["int"], "int", Effect.Read),
    new("host.Shop.Charge", ["int"], "int", Effect.Ordered, "bank", ["post", "audit"])
]);
byte[] publicContract = report.Write();
```

The package supplies the checked dependency closure. Each host declaration in a retained definition contributes exactly one site, even when several callers share the definition. Iteration summaries lead to the body that owns the host slot. They add no separate site. Unrelated exports are outside the closure.

`Possible` follows conservative slot demand through calls and iteration bodies. Both sides of a selection can be possible. A site can be dormant when a callee ignores an argument. Ordered completion roots and their predecessors still count. Guards refer only to the site's own body. A shared body is marked possible if any demanding route reaches it. This gives no per-path guarantee, execution count or proof of feasibility.

A ceiling requires distinct, well-formed host names. Matching requires exact case, ordered argument types, result type, mode, symbolic receiver and group set. A grouped receiver cannot also be ungrouped. Unused allowances are validated. Every retained host needs coverage, including pure, guarded and dormant sites. No provider is selected, no target policy or receiver identity is inferred and no access is granted. The API never executes a plan.

## Compare relinks

`Write()` uses compact UTF-8 JSON without BOM or final newline. The golden example in `Program.cs` fixes the `give.effects.v1` property order and spelling. Operations sort by name and groups sort as sets, both ordinal. Absent resources and groups are JSON null. The operation's `possible` is true when any of its sites is possible. Policy allowances, private names, locations and occurrence counts stay outside the contract.

Compare `ContractSha256` for changes in this surface. Compare `PackageSha256` separately for changes in the canonical `EntryPackage.Write()` bytes. Inference serializes the full package once per call and inherits its 16 MiB limit. A matching public pin can coexist with different arithmetic, guards, failure behavior, site counts or ordering. Consult the sites on the matching package for attribution.

## Reproduce

From the repository root with the .NET 10 SDK, run

```sh
dotnet build Experiments/EffectChecks -c Release -m:2 -nr:false
dotnet Experiments/EffectChecks/bin/Release/net10.0/EffectChecks.dll
```

The checks compile in-memory Give examples, round-trip package bytes and exercise retained plans including a shared dependency and an incremental relink. They print both pins for the baseline payment example.

## Command line

The helper below ignores its second argument. Both reads need a binding. Only Quote can run. Inspect the report before accepting the initial contract. The commands assume a trusted checkout.

```sh
mkdir -p tmp
work=$(mktemp -d tmp/effect-review.XXXXXXXX)
cat > "$work/Shop.gv" <<'GIVE'
namespace Shop;
read int Quote(int n);
read int Backup(int n);
private int First(int a, int b) { return a; }
public int Pay(int n) { return First(Quote(n), Backup(n)); }
GIVE
./give package "$work/Shop.gv" > "$work/shop.json"
./give inspect-effects "$work/shop.json" Shop.Pay
./give inspect-effects "$work/shop.json" Shop.Pay --contract > "$work/previous.json"
sed 's/return a;/return a+1;/' "$work/Shop.gv" > "$work/Changed.gv"
./give package "$work/Changed.gv" > "$work/updated.json"
./give inspect-effects "$work/updated.json" Shop.Pay --ceiling "$work/previous.json"
```

The package digest changes and the public ceiling still holds. Try changing `return a;` to `return b;` instead. The signature still matches but the review rejects the newly possible Backup read. Run `--contract` only after comparing the evidence to your intended policy. It prints the canonical `give.effects.v1` bytes. In production keep reviewed files independent of the service being checked.

By default the command emits one `give.inspect-effects.v1` JSON object followed by a newline. Only the bare contract omits the newline.

- `packageSha256` identifies canonical package bytes. Whitespace in the input file does not change this pin.
- `contract` contains the reusable `give.effects.v1` object. `contractSha256` covers the canonical bytes produced by the model. Formatting a JSON file in another tool may change its file digest.
- `evidence` groups concrete sites by host name. Each site carries its body, slot, local guards and conservative possible flag. No path, scope identity or provider binding is required.

Supply only the previous report's `contract` object as a ceiling. Save it from a trusted review. The comparison checks compatibility and cannot authenticate the supplied file. No ceiling is required for inspection. The entry name and public signature must match. Each retained operation must satisfy the typed ceiling, including all dormant operations. Both the CLI and the reviewed linker reject a change from dormant to possible. Removing an operation, reducing possible demand, changing private arithmetic and reordering group names are allowed. All fields are required, including explicit nulls for absent resources and groups. Unknown or duplicate fields and malformed unused allowances fail. Each input file must fit a host byte buffer. A rejected inspection returns nonzero and writes diagnostics to stderr with no success document.

## Enforce the review at startup

For one package, repeat `--ceiling FILE` on [the request host](../RequestHost/README.md) once per public export. Order does not matter. The command checks exact coverage, recalculates the requirements and links the actual supplied package before reading input. Catalog and standalone scalar modes reject review files. Without a ceiling the ordinary binding checks still apply.

Use the same operation in a .NET host.

```csharp
var ceiling = EntryEffectContract.Read(reviewedBytes);
var package = EntryPackage.Read(incomingBytes);
var routes = EntryEffectContract.Link(package, [ceiling], bindings);
```

The model API selects exactly the names in the review array. The service adds its full-export coverage rule. Review files must come from a trusted source. Checks neither authenticate the file nor identify the provider behind a binding. The ordinary linker still checks the supplied names, group sets and scopes. The host retains responsibility for destinations, credentials and publication. Review cannot establish the equivalence of two implementations.

Run `python3 -B Experiments/EffectChecks/serve.py` to exercise real service startup. A rejected review leaves the request stream untouched. Run `python3 -B Experiments/EffectChecks/check-cli.py` for independent command acceptance. It builds via the checkout launcher, compiles throwaway packages, compares pins and evidence, checks both successful and rejected relinks and exercises malformed ceilings against the same Library executable.
