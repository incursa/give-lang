# FastId with an imported collection

[Alphabet.gv](Alphabet.gv) imports [Give.Collections](../../collections/Page.gv). The library owns the generic page, lookup and immutable update. The decoder owns character aliases, address mapping, alphabet validation and construction of the four pages. It exports only `Incursa.FastDigits.Digit`.

The [parser](../seventh/Parse.gv) and the [encoder](../library/Codec.gv) are unchanged. The input alphabet is local because the encoder constant is private. The check compares the strings before compiling and also reverses the decoder input to verify that stored positions follow its order.

From the repository root, build a package from both source units and call the uppercase decoder.

```sh
mkdir -p tmp
./give package examples/collections/Page.gv examples/fastid/shared/Alphabet.gv > tmp/digits.json
printf '%s\n' '{"id":"z","entry":"Incursa.FastDigits.Digit","args":["Z"]}' |
    ./give serve tmp/digits.json --checked
```

The response includes value `"31"`. For a sealed dependency, keep the [project file](../../collections/Page.gv.json) beside the library source. Pack it and use the reviewed SHA-256 of this exact v12 module.

```sh
./give pack Give.Collections examples/collections/Page.gv > tmp/collections.json
pin=8f4d8a3282b6fe8b110ccec41ffa3bf550458a291fd47718b352858f77cb883a
./give package --module tmp/collections.json "$pin" examples/fastid/shared/Alphabet.gv > tmp/sealed.json
cmp tmp/digits.json tmp/sealed.json
```

The pin covers the packed source, including whitespace. Review edits before accepting a new pin. The sealed namespace cannot be extended by supplying another source file.

To compare against the pinned C# implementation, use Python 3, .NET 10 and a sibling Incursa Types checkout.

```sh
python3 -B Experiments/FastId/shared.py --types ../types
```

The [acceptance script](../../../Experiments/FastId/shared.py) checks the same full and typed cases as the [local version](../seventh/README.md). It requires identical executable bytes from source dependencies and four pinned modules covering collections, parsing, binary operations and characters. It then runs the restored compact models in checked and four-worker modes.

The standalone decoder must match the local version byte for byte. The script checks for a single shared lookup body and four frozen pages containing the 32 derived positions. The runtime decoder needs no builder. It exercises a second element type, edits lookup and update bodies at a fixed library path, rejects stale pins, rebuilds in fresh CLI processes and requires restoration of the original pin and model bytes. Missing and duplicate sources must fail. This checks a fixed-capacity collection and a finite input corpus.
