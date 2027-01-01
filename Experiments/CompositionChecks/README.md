# Reusable scalar parts and application entries

An application embeds a checked scalar plan once per named part. Each entry lists
calls in execution order. Multiple entries may refer to the same part, and the
same part can occur repeatedly in one entry. Parts have their own slot spaces,
fold helpers and local proofs. They cannot name entries or call other parts.
The application supplies the connections.

[Record inputs and module pins](../RecordInputChecks/) extend the original scalar application with typed connections. For lazy calls and explicit host hooks see [the package example](../../examples/service/).

## Complete example

Run from the repository root with .NET 10 and a POSIX shell.

```sh
set -eu
d=$(mktemp -d)
echo 'int main(text value) { return ParseInt(value); }' > "$d/Parse.gv"
echo 'int main(int n) { return n + 1; }' > "$d/Step.gv"
echo 'text main(int n) { return FormatInt(n); }' > "$d/Format.gv"
for name in Parse Step Format; do
    printf '{"schema":"give.project.v3","source":"%s.gv"}\n' "$name" > "$d/$name.gv.json"
done
cat > "$d/app.json" <<'JSON'
{
  "schema": "give.application.v1",
  "parts": [
    { "name": "Codec.Parse", "source": "Parse.gv" },
    { "name": "Math.Step", "source": "Step.gv" },
    { "name": "Codec.Format", "source": "Format.gv" }
  ],
  "entries": [
    { "name": "Api.Once", "calls": ["Codec.Parse", "Math.Step", "Codec.Format"] },
    { "name": "Api.Twice", "calls": ["Codec.Parse", "Math.Step", "Math.Step", "Codec.Format"] }
  ]
}
JSON
./give compose "$d/app.json" > "$d/app.plan"
./give inspect-entry "$d/app.plan" Api.Twice
printf 40 | ./give run-entry "$d/app.plan" Api.Once -
printf 40 | ./give run-entry "$d/app.plan" Api.Twice -
```

The two calls return `"41"` and `"42"`. Each script here is a separate Give
project. The dots qualify names in the application manifest. They do not change
source-level lookup inside a project. The first entry executes one increment.
The second does it twice using the same three-slot definition and fresh values.
If the input to Api.Twice is 2147483646, call 2 (zero-based) overflows and
nothing is published.

## Link and inspect

[ScalarComposition](../Computation/ScalarComposition.cs) accepts independently
constructed ScalarPlans without requiring a compiler or source. Create takes
immutable arrays of named ScalarPart and ScalarEntry records. The input of
the first part determines the entry input. Only the first part may be nullary.
Subsequent inputs require an exact match with the previous owned output.
Use explicit conversions. Views, fold state and arbitrary host objects cannot
cross these boundaries. Typed scalar results and options can be published at
the end. Checking a byte edge establishes a byte type, leaving format and
domain constraints to the receiving program.

All parts and all entry signatures are validated before use. Names are ordinal,
case-sensitive sequences of one or more dot-separated ASCII identifiers,
up to 200 characters total. Each identifier starts with a letter or underscore.
Later characters can also be digits. Part and entry names use separate tables.
Each table accepts 1 through 256 names. Entries contain 1 through 64 calls.
A part keeps the existing 256-slot limit per scalar graph, including each
separate fold body.

The source-free `give.composition.v1` document contains `schema`, `parts` and
`entries`. Each part contains a `name` and embedded scalar document under
`plan`. Entry objects have the same form as in the manifest. Write sorts both
tables by ordinal name and preserves call order. Read applies the existing
scalar reader to each body. The composition wire limit is 16 MiB. Each part
also has the scalar reader's own size limit. No analysis results, file paths,
runtime providers or request values are loaded from the wire.

Summary forces a part's lazy local [proof](../Computation/ScalarProof.md).
The slot count includes each fold body once. Checks and proven count analyzed
sites rather than dynamic occurrences. In the example the increment still
needs its overflow check when analyzed over all signed int inputs. The
entry-specific analysis transfers bounds between calls. Inspect the specialized
counts for each occurrence separately from the generic part summaries. A host can retain
the immutable composition, inspect individual entry paths and share part proofs
between requests. Each CLI invocation starts a new process.

## Execute and test

[CompositionRunner](../MapExecution/CompositionRunner.cs) executes one named
path. Each admitted call must succeed even when the next part ignores its
argument. The ordinary demand rules apply inside each scalar graph. An
unselected entry never executes. Mutable host arrays are snapshotted when
entering each part. A new invocation starts with fresh values and failures.
RunChecked requests the fully checked scalar interpreter for every call.

A value or argument failure raises CompositionException with Entry, Part,
zero-based Ordinal and the original InnerException. An invalid entry name
fails before a call is admitted. Cancellation is cooperative before each call
and before returning the final result. It cannot preempt an executing part.
The host owns request routing, admission and effects. This model executes
only pure linear chains with one input or less per call.

```sh
dotnet run -c Release --project Experiments/CompositionChecks
```

The [source-free tests](Program.cs) exercise 100 entries sharing a full-size
part, repeated calls, concurrent requests, proof and checked execution,
byte and line ownership, a failing call followed by an unused argument,
caller cancellation, wire mutations and invalid dormant entry paths.
