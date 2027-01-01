# Publish a price schedule once

[BuildRules.gv](BuildRules.gv) computes two tiers. [Pricing.gv](Pricing.gv)
declares the types, validators and quote operation. The bulk price starts
at 125 cents and falls by five cents in each of three iterations. The
public constant contains the currency and two checked `Tier` records.

From the repository root, run

```sh
mkdir -p tmp
./give package --entry Shop.Quote --record-entry Shop.Rules \
  --const-iterations 3 --const-output 19 \
  examples/pricing/Pricing.gv examples/pricing/BuildRules.gv > tmp/pricing.json
printf '%s\n' '{"id":"tier","entry":"Shop.Rules","args":[]}' \
  '{"id":"quote","entry":"Shop.Quote","args":["10"]}' \
  | ./give serve tmp/pricing.json --checked
```

The first request publishes the complete schedule. The second returns
`1100 USD`. Nine units cost `1125 USD`. Four 32-bit integers and the
three UTF-8 bytes in `USD` account for 19 output bytes. The package
contains the public value, `Quote` and the `Total` operation. The private
discount loop has finished before the first request.

Change `--const-iterations` to 2 to see the budget diagnostic. Changing
the bulk threshold to 1 violates the outer validator. Using a negative
unit price violates an inner validator. Neither edit can be hidden by
selecting only the quote route. The constant publishes the entire record.

A narrower initializer can behave differently. With an ordinary record
`Pair` holding two integers, `const int First = Pair(4, 1 / 0).first;`
evaluates to 4 when no validator needs the second field. Declaring
`const Pair Both = Pair(4, 1 / 0);` requires both values and fails the build.
The [executable checks](../../Experiments/ExpressionChecks/build_constants.py)
cover both package encodings, the budget boundary and changed inputs.
