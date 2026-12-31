# Incursa VirtualPath compatibility

[VirtualPath.gv](VirtualPath.gv) translates the default slash-separated path
API and Unix file-name operations. [Caller.gv](Caller.gv) imports that library
from a second namespace. Run the offline acceptance test from the Give root
with Python 3.10+ and the .NET 10 SDK on Unix.

```sh
python3 -B Experiments/IncursaCompatibility/check.py
```

The test builds Release with two MSBuild nodes, node reuse off and an empty
local package source. It compares executable bytes for the [character
helpers](../TypesBcl/Characters/) supplied directly and as a SHA-256-pinned
module, and checks rejection of a wrong pin. It copies the entry package and
.NET RequestHost runtime files into a fresh directory, removes the build
binaries and launches the interpreter there in checked and prepared modes.

| Caller | Cases per mode | Observable behavior |
| --- | ---: | --- |
| Built | 1 | An imported parser produces a constant record at build time. |
| Describe | 280 | Parse and TryParse, segment count, custom rendering, leaf, stem, extension, presence, replacement and removal appear in a typed reply. |
| Join | 1,600 | Each of 40 paths occupies both argument positions against all 40 paths. The reply includes combination, equality and comparison sign. |
| Choose | 80 | A conditional uses the constant alone or combines it with a runtime parse. |
| FoldPaths | 40 | Two loop visits carry a record across successive parse and combine calls. |

Four more requests set the iteration limit to zero. Reading the constant
and skipping the child succeed, parsing a live child fails with
`IterationLimit`, and the next request can still read the constant.

## Source and independent oracle

The reference is Samuel McAravey's Apache-2.0
`Incursa.Types/VirtualPath.cs` from the local Incursa.Types repository.

- Commit `d6ce1c8392aa76149374b08d9cdb97c66d5f2084`
- Original file SHA-256 `8e3fde5b1b37c2f84d95782dd0ae5548ea09f25afe0adcba55ed0599331fe9a9`
- Reference JSON lines SHA-256 `413e40271458fc1fd78f643ea31bb14c31742f17e5508fe2210de176418d3c23`

For the initial comparison, the unchanged original file was compiled separately
with its global imports and the [same input generator](Cases.cs). A local
adapter called the original public methods, including both Combine overloads,
and took the sign of CompareTo. Its 2,001 request and result lines matched
[the independent BCL oracle](Oracle.cs) byte for byte. [The test](check.py)
pins both the oracle source and this original corpus digest. Ordinary replay
requires no Incursa checkout. Recheck against the original before changing
either pin.

## Semantics and limits

The spelling `/` parses successfully to an empty path. Whitespace alone
also gives an empty path through Parse but fails TryParse. Empty segments
disappear and each remaining segment is trimmed. Dots remain literal.
`a/b` and `a¦b` compare as tied because CompareTo renders both with the
broken bar separator. Their segments remain unequal. The ordering key
preserves UTF-16 ordinal order across supplementary characters and the
upper BMP. No filesystem access or traversal checks occur.

The first language gap on Give `b100aeb` is a string range. In a v3 project
`string main(string name) { return name[0..1]; }` reports `GV2031`. The
translation uses scalar loops and concatenation. Long strings can require
repeated copying and scanning. This finite study covers non-null Unicode
scalar strings, default input separators, BMP output separators and Unix
Path behavior. It omits arbitrary segment constructors, object comparison,
hashes and JSON converters. Deployment evidence covers local interpreted
entry packages only.

## Compare the scalar range translation

On a build supporting string ranges, compound addition and increment, run

```sh
python3 -B Experiments/IncursaCompatibility/check.py --compare
```

The original translation and [range reader](Ranges/VirtualPath.gv) share
[one caller](Caller.gv) and the original C# oracle. Each receives all 2,001
requests and the same four quota controls, with both checked and prepared
execution. Each is also rebuilt with a pinned character module. Omitting
`--compare` keeps the original run.

The new reader counts Unicode scalars while scanning the input. It stores
only the first non-space position and the position after the last non-space
character of a pending segment. At a separator it takes `input[first..end]`.
For file names it finds the final dot, takes the stem and extension as ranges
and removes the leaf using `path.canonical[..^size]`. A supplementary
character occupies one position in each of these operations.

[Range controls](Ranges/Checks.gv) check forward, mixed and end-relative
bounds on empty text, supplementary characters, a combining accent, NUL
and U+10FFFF. The driver validates both endpoints before comparing a
successful slice with Python scalar indexing. Negative distances, out-of-range
positions and reversed intervals must fail with Bounds. Equal endpoints
return an empty string. A skipped invalid range must stay dormant.
