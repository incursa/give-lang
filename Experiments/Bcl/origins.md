# BCL source origins v1

Run from the checkout root with .NET 10. The BCL build now writes a third file beside the generated application and its manifest.

```sh
dotnet build Experiments/Bcl -c Release
dotnet Experiments/Bcl/bin/Release/net10.0/Bcl.dll build Experiments/Bcl/sample/brightness.msf tmp/bcl/brightness.msf
node Experiments/Bcl/origins.cjs
node Experiments/Bcl/test.cjs
```

The output set is `brightness.msf`, `brightness.app.json` and `brightness.origins.json`. The third file helps a compatible debugger relate a generated call or helper body to the two original documents. It includes the **absolute local application path and complete source snapshots**, including comments. Keep it with local development artifacts. Execution requires no origin data.

## Snapshot contract

The origin filename comes from `Path.ChangeExtension(output, ".origins.json")`. JSON uses the following fields.

| Field | Meaning |
| --- | --- |
| `version` | Integer 1 |
| `generatedHash` | Uppercase hexadecimal SHA-256 of the exact generated UTF-8 bytes without a BOM |
| `appPath` | Absolute application input path as resolved at build time |
| `appSource` | Application text after decoding, with original line endings and trailing trivia |
| `librarySource` | Original embedded Core.msf text, before local renames |
| `edits` | Array of objects with `start`, `length` and `replacement`, empty when no renaming was necessary |

Every edit replaces a whole identifier at the half-open interval [start, start + length) in the **original library**, counted in zero-based UTF-16 code units. A supplementary scalar occupies two units. Entries are sorted and disjoint. Copy original slices between edits, inserting each replacement instead of the old identifier. Applying replacements back to front also works. The same compiler text changes drive both composition and serialization.

The generated text is exactly `appSource + "\n\n" + editedLibrary`, with two LF characters between the snapshots. No filename, marker, timestamp or generated entry point is inserted. App offsets are unchanged. If the application declares a function called `red`, the library's local `red` and its uses can become `__bcl_red`. An existing declaration with that spelling forces a fresh name. Comments and unrelated identifiers retain their text.

## Debugger handoff

The compiler and debugger own graph-specific origins. A compatible debugger follows the call sites from outermost caller to leaf and maps both ends of each span back to its document. For a library span, subtract the app length and two separator units, then undo preceding edit length changes. A replacement's two boundaries correspond to the original identifier's two boundaries. An interior endpoint has no unique mapping. Two invocations on one line require different caller columns even when their leaf source is identical.

A reader should verify the version, hash, edit spans, complete reconstruction and both snapshots against trusted local checkout files. Discard the entire original mapping on any mismatch and keep generated locations. The digest checks consistency only. The path in a sidecar grants no file access. The writer uses the input explicitly supplied to it, the adjacent manifest and the embedded library. It never opens a path taken from an old map.

## Rebuilds and limits

Use a dedicated output stem under a real directory. In-place builds, directory collisions, symbolic links at output paths and redirected output directories are rejected. The same input path may rebuild the same set with changed source or manifest when the prior v1 map matches that input path and the previous generated file still has its recorded hash. The generated manifest belongs to the set and is replaced during a rebuild. Edit the original manifest. If no sidecar exists, each existing output must already match the intended bytes. This allows an identical legacy build to acquire origins. Choose a fresh destination if outputs are unrelated or were edited manually.

All three files are staged after validation. The source is published last. Use a single writer. The renames do not form a filesystem transaction. After an interruption, use a fresh destination if the set is inconsistent. The sidecar is deterministic for fixed decoded snapshots and the same absolute input path. Copying a checkout can change that path.

The focused test checks unrenamed and renamed builds, BOM input, mixed line endings, same-line calls, exact snapshot replay, stale output rejection, legacy upgrade, changed-source rebuilds and collisions. Link tests are skipped on Windows. The companion package suite exercises CIL and WebAssembly execution independently of origin metadata.
