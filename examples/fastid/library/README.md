# FastId using shared Give libraries

This third implementation depends on the primitive compiler, scalar string indexing and record returns from loops. The [original](../README.md) and [primitive rewrite](../primitives/README.md) remain independent comparison points.

The decimal policy now takes three statements in [Parse.gv](Parse.gv).

```gv
public ParsedId TryParse(string input) {
    var n = TryParseInt64(input);
    if (n.ok) { return ParsedId(true, n.value, Encode(n.value)); }
    return TryDecode(input);
}
```

The [integer library](../../../Experiments/TypesBcl/Parsing/README.md) handles signs, bounds, padding and trailing NULs. `TryParseInt64Strict` would break compatibility for padded and signed inputs. The application chooses decimal first and retains a separate encoded-only route. With input `"80"`, those two policies produce 80 and 2.

[Character helpers](../../../Experiments/TypesBcl/Characters/README.md) handle ASCII case, spaces and ordinary digits. FastId supplies its own spelling and alphabet rules. [Codec.gv](Codec.gv) reads a digit using `Alphabet[digit]`. The decoder reads `input[i]` and returns an invalid record immediately on the first bad digit. [Generation.gv](Generation.gv) calls [Read64LE](../../../Experiments/TypesBcl/Binary/Endian.gv) to load both GUID halves.

## Try the two routes

Run from the checkout root on the combined compiler.

```sh
d=$(mktemp -d)
b=Experiments/TypesBcl
./give package --record-entry Incursa.Ids.TryParse --record-entry Incursa.Ids.TryDecode \
  "$b"/Parsing/Integers.gv "$b"/Characters/Characters.gv "$b"/Binary/Endian.gv \
  examples/fastid/library/*.gv > "$d/ids.json"
./give serve "$d/ids.json" --checked <<'REQUESTS'
{"id":"auto","entry":"Incursa.Ids.TryParse","args":["80"]}
{"id":"known","entry":"Incursa.Ids.TryDecode","args":["80"]}
{"id":"alias","entry":"Incursa.Ids.TryDecode","args":["a\n"]}
{"id":"bad","entry":"Incursa.Ids.TryDecode","args":["!ZZZ"]}
REQUESTS
```

The third record preserves the newline in `"A\n"`. The fourth has `ok=false` and a zero value. This is a domain result, so the service request itself succeeds.

## What the library removed

| Nonblank code lines | Original | Primitives | Shared libraries |
| --- | ---: | ---: | ---: |
| Codec | 25 | 20 | 20 |
| Parsing | 89 | 81 | 47 |
| Generation | 23 | 23 | 17 |
| Total application | 137 | 124 | 84 |

The counts exclude whole-line comments, adapters and shared libraries. The 40-line reduction since the primitive rewrite measures code the application author maintains. The parser and endian work still execute. In the first combined trial, the complete compact package occupied 8,232 bytes. No throughput or latency conclusion follows from source size.

Run `python3 -B Experiments/FastId/library.py` with the sibling Incursa.Types checkout or pass `--types /path/to/types`. [The comparison](../../../Experiments/FastId/library.py) uses the same pinned C# cases as the earlier versions. It builds the three dependencies from source and again as separately pinned modules, restricts exposure to requested routes and checks for byte-identical packages. It restores both packages through readable and compact models before executing them in both modes. It also rejects each stale pin and checks that decoding an invalid first digit needs only one loop visit.

The final application still needs a package. A standalone library module cannot itself import the other three modules. Record returns apply to concrete records that fit the checked block state. One return flag, all carried locals and the returned scalar leaves share the block state and count toward the operand budget.

## Single-pass decoders

Start with [Parse.gv](../scalars/Parse.gv) and [Direct.gv](../scalars/Direct.gv). The new parser walks the input with `foreach`, so it can reject a bad digit without counting the suffix or repeatedly indexing from the front. The encoder, bit transpose, generation and public contracts are unchanged.

### Run the direct version

From the checkout root, run the following commands.

```sh
d=$(mktemp -d)
b=Experiments/TypesBcl
f=examples/fastid
./give package --record-entry Incursa.Ids.TryParse --record-entry Incursa.Ids.TryDecode \
  "$b"/Parsing/Integers.gv "$b"/Characters/Characters.gv "$b"/Binary/Endian.gv \
  "$f"/library/Codec.gv "$f"/library/Generation.gv "$f"/scalars/*.gv > "$d/ids.json"
./give serve "$d/ids.json" --checked <<'REQUESTS'
{"id":"auto","entry":"Incursa.Ids.TryParse","args":["80"]}
{"id":"known","entry":"Incursa.Ids.TryDecode","args":["80"]}
{"id":"alias","entry":"Incursa.Ids.TryDecode","args":["a\n"]}
{"id":"bits","entry":"Incursa.Ids.TryDecode","args":["FZZZZZZZZZZZZ"]}
REQUESTS
```

Expect decimal 80, encoded 2, a spelling of `"A\n"` including its newline, and −1. In VS Code, open the seven input files in the command and use **Give: Bind Open Package**. Choose only one parser and one digit implementation at a time.

### What changed

| Implementation | Application lines | Model activities | Compact bytes | Visits for `Z` | Visits for `FZZZZZZZZZZZZ` |
| --- | ---: | ---: | ---: | ---: | ---: |
| [Indexed baseline](Parse.gv) | 84 | 846 | 8,184 | 65 | 77 |
| [Direct arithmetic](../scalars/Direct.gv) | 84 | 833 | 8,048 | 65 | 77 |
| [Search the encoder alphabet](../scalars/search/Alphabet.gv) | 80 | 827 | 7,952 | 97 | 477 |
| [Captured byte table](../scalars/table/Parse.gv) | 78 | 781 | 7,569 | 65 | 77 |

Measured with Give `32ab532` and the same shared libraries. Application lines include imports and braces, excluding blanks and standalone comments. Activities and bytes cover the full service, including the adapter and selected library dependencies. Visits count admitted loop iterations for `TryDecode`, including 64 for the transpose on success. They exclude indexing, allocation and other operations. These numbers cannot establish elapsed time.

- **Direct** keeps the arithmetic from the prior version. It avoids both a search and a runtime table construction. Splitting the digit helper into a separate file adds two lines for namespace and import.
- **Alphabet** replaces `Direct.gv` with `scalars/search/Alphabet.gv` and adds `Characters/Search.gv` from the library. The alphabet has a single definition. A leading F and twelve Zs add 16 + 12 × 32 visits to search it. Digits, aliases and out-of-range characters bypass the search.
- **Table** replaces both `scalars/*.gv` inputs with `scalars/table/Parse.gv`. A local function captures 26 bytes. The model has a single `Unhex` producer in `TryDecode`, outside the loop. It can run once per request that needs the table. The hex literal duplicates information from the encoder, so the comparison reconstructs it from the alphabet and checks every byte.

### Immutable byte table

The [fifth decoder](../scalars/frozen/Alphabet.gv) uses `const bytes Letters` and ordinary indexing. The service contains one 26-byte table and no hex decoder or builder for it. A named constant can still cost a call in the retained model. The source keeps the alphabet and its reverse table in separate places. The [build experiment](../../../Experiments/ConstantCollections/README.md) also verifies the table by deriving it from the alphabet.

The fifth application has 80 lines, 779 activities and 7,578 compact bytes. The smaller typed service has 622 activities and 6,117 compact bytes. Both checked and guided modes matched the reference on 4,609 full and 3,888 typed requests. Visits stayed at 65 for `Z` and 77 for `FZZZZZZZZZZZZ`. The comparison tests all five applications and both model representations.

### Derive the lookup at build time

The [sixth variant](../scalars/built/Alphabet.gv) derives the inverse mapping
from the existing encoder alphabet. It rejects repeated digits, fills the
aliases and stores a 26-byte table. Swapping A and B in the encoder changes
two table entries. The whole build needs 107 iterations. At 106 the compiler
rejects the initializer. The deployed model matches the literal-table version
and contains no table-building loop. The full service has 779 activities and
7,578 compact bytes. The [comparison](../../../Experiments/FastId/library.py)
checks both restored representations against the original client.

### Findings on 32ab532

1. `const bytes Letters = Unhex("0A0B0C");` failed with GV2015. The fifth decoder uses this form. The sixth decoder now derives that table from a user function in the same compilation.
2. `spelling + c` failed with MS5108 for a `char`. String and character concatenation now works in both orders. It still builds an intermediate string on each iteration. The 13-unit cap bounds that cost here.
3. `Trim` removes U+FEFF and keeps U+0085. The C# decoder does the reverse. FastId also preserves surrounding whitespace in the uppercase display spelling. The parser checks whitespace while reading and still needs the distinction between leading and trailing whitespace. The initial `Length` check intentionally counts UTF-16 units before trimming, while the loop reads Unicode scalars.

Run `python3 -B Experiments/FastId/library.py` with the sibling Types checkout. The [replay](../../../Experiments/FastId/library.py) checks all four versions against 4,609 full-service and 3,096 typed replies plus 792 additional typed replies per execution mode. The new cases exercise every ASCII character alone and at the ends of a 13-unit word, Unicode boundaries, aliases and padding. Both execution modes must succeed at the listed visit limits and report `IterationLimit` one visit below. A bad first punctuation mark consumes just one visit in all four implementations.
