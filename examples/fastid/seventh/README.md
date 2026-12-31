# FastId with a user-defined collection

For a reusable version of the same decoder, see [the imported library example](../shared/README.md). This page keeps all the collection code in the decoder file for comparison.

[Alphabet.gv](Alphabet.gv) defines an immutable eight-field `Page<T>` and two private generic functions. `At<T>` returns the chosen field or a fallback. `With<T>` returns a new page with one field changed. An out-of-range update preserves all fields. Neither function knows about FastId.

Four `Page<int>` constants hold the 32 positions of the encoding alphabet. Letters occupy the first 22 addresses and digits the last ten. During constant evaluation, `Position` searches the input alphabet for each address. `Build` fills a page with successive `With<int>` calls. A missing symbol, a duplicate displacing a symbol, an excluded letter or a wrong length fails the build. The stored values are derived positions. Changing the alphabet changes them.

At runtime the parser uppercases each input scalar, applies the existing whitespace rules and calls `Digit`. The decoder maps O to 0 and I or L to 1 before looking up the normalized symbol. U and other misses yield −1. The checked model retains the four pages and `At<int>`. The position searches and page updates are absent.

## Run

From the checkout root with .NET 10, Python 3 and the sibling Incursa Types checkout, run

```sh
python3 -B Experiments/FastId/seventh.py --types ../types
```

The [check](../../../Experiments/FastId/seventh.py) reads the reference implementation at revision `d6ce1c8392aa76149374b08d9cdb97c66d5f2084` with `git show`. It builds the C# oracle in temporary storage. No service or deployment is required.

To try the decoder alone, run

```sh
mkdir -p tmp
./give package examples/fastid/seventh/Alphabet.gv > tmp/seventh.json
printf '%s\n' '{"id":"z","entry":"Incursa.FastDigits.Digit","args":["Z"]}' |
    ./give serve tmp/seventh.json --checked
```

The response contains value `"31"`. Direct calls expect uppercase letters.

## What the checks cover

- Both checked execution and four-worker execution compare 4,609 full-service replies and 3,888 typed replies each with the C# oracle. The typed set includes 792 additional digit and boundary cases.
- Source and SHA-256-pinned versions of the parsing, binary and character libraries must yield identical package bytes. Each wrong dependency pin is rejected. JSON, model listing, compact model and restored JSON must round-trip exactly. Both services run from those restored packages.
- The script checks all 32 stored values, then repeats with the entire alphabet reversed. Each order has 130 direct probes per mode. Another 100 per mode instantiate the same helpers with `char`, including negative and out-of-range reads and updates.
- Searching for the 32 symbols consumes 1 + 2 + … + 32 = 528 build iterations. The check rejects a 527-iteration budget. Separate runtime visit checks include an early punctuation failure, an alias, an overlong input and a maximal 13-digit code.

## Boundaries

This example has fixed capacity. Record locals cannot be reassigned in this loop profile, so each build step uses a fresh value. Each generic namespace uses a single source file without imports. The encoder's alphabet is private to [Codec.gv](../library/Codec.gv), so the decoder has a local copy of the input string. The check rejects drift. [Parse.gv](Parse.gv) differs from the [scalar parser](../scalars/Parse.gv) only by its import of `Incursa.FastDigits`. The encoder, generation code and external API are unchanged. The decoder itself is supplied as source in both dependency comparisons.
