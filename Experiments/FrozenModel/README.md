# Frozen owned records

This isolated .NET 10 study asks whether a checked Give result can be stored and used again without losing its declared type. It adds no activity, syntax, package version or production reader.

From the repository root run

```sh
dotnet build Experiments/FrozenModel -c Release -m:2 -nr:false --artifacts-path tmp/frozen
dotnet tmp/frozen/bin/FrozenModel/release/FrozenModel.dll
```

The executable constructs plans directly, round-trips the checked package, composition and scalar readers, and compares fixed SHA-256 vectors. It also tries changed validators, wrong owners, borrowed buffers, alias mutations, invalid Unicode, duplicate and reordered fields, altered scalar domains, dormant oversized leaves and the 32-level nesting limit.

## Identity and storage

The host chooses a trusted checked producer. Capture runs it with `RunChecked`. Package capture links without providers. A bare `PublishedRecord` carries no authenticated origin, so it cannot be imported directly. The checked result port supplies the layout for every nested field.

The proposed **32-byte type ID** is SHA-256 of these UTF-8 components joined by single zero bytes, without BOM or final separator.

1. `give.frozen.type.v1`
2. `owned-record-json.v1`
3. Scope
4. Exact qualified record output port

For a scalar composition, scope is `module`. The port ends in `@` and the 64 lowercase hexadecimal characters of the module pin. For package-local `@unit.Name` records, scope is `package.` followed by uppercase hexadecimal SHA-256 of `EntryPackage.Write()`. The latter conservatively invalidates local snapshots on any package change, including a changed validator with identical field types. Checked descriptors bind nested names, declaration order and exact leaf domains. All components exclude NUL. A compact binary codec would get its own representation ID.

The separate **payload hash** is SHA-256 of the stored bytes. The payload uses compact UTF-8 JSON with `type` then `fields` at each record, in layout order, using .NET 10 default JSON escaping and Give's ScalarJson leaf representations. Integer widths and bits use decimal strings. A character is one Unicode scalar, a boolean is a JSON boolean, bytes use standard padded Base64, and lines are an array of strings. Equal payload bytes across owners are intentional.

An enclosing authenticated manifest must bind type ID, payload hash and any storage offset and length together. The loader is responsible for trusted package and module selection. Checked readers verify structure and linkage. Hashes alone cannot establish authorship or validate arbitrary predicates.

## Validation boundary

Read copies the bytes, checks both pins, decodes against the external layout, validates all scalar domains and runtime limits, then requires exact canonical re-encoding. Each materialization returns fresh dictionaries and arrays. `RunChecked` checks the destination port before passing a detached value through normal consumer validation. An existing module pin never suppresses a consumer's `Require` check.

Only owned record trees with the current 14 scalar domains are supported. Existing record limits apply, including 256 leaves and depth 32. This study caps one encoded payload at 8 MiB. It uses memory for the whole payload and temporary decoded values. File-backed storage, streaming validation, executable validator certificates, compiler staging and backend emission are outside this increment.
