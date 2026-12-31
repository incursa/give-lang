# Print-shop applications

[Create a copy of the booklet application](../../Experiments/DeveloperPreview/) to test a 12-copy quote and debug its contracts. A separate application handles dispatch. Each positive queue entry is an order in sheets. A box holds up to 500 sheets and costs 75 cents to handle. Zero and negative entries are inactive. The next truck has room for three active orders.

[Press.gv](Press.gv) declares the public predicate and price calculation. The box count is private. [Dispatch.gv](Dispatch.gv) imports those functions as stages in an ordered collection. From the repository root with .NET 10, Python 3 and Node, run the following.

```sh
mkdir -p tmp
d=examples/print
./give pack Print.Press "$d/Press.gv" >tmp/press.json
pin=$(python3 -c 'import hashlib; print(hashlib.sha256(open("tmp/press.json","rb").read()).hexdigest())')
./give link tmp/press.json "$pin" "$d/Dispatch.gv" >tmp/dispatch.json
./give run-plan tmp/dispatch.json "$d/queue.txt" 4
node Experiments/PipelineJS/run.cjs tmp/dispatch.json "$d/queue.txt"
node Experiments/PipelineJS/run.cjs --wasm tmp/dispatch.json "$d/queue.txt"
./give compile-plan --target cil tmp/dispatch.json tmp/DispatchLibrary
```

The [queue](queue.txt) needs three boxes for 1,200 sheets, one for 500 and two for 501. Expect `["450"]` in each run. The last malformed line is outside the prefix. Move it before the third active order and decoding fails. Try `printf '500\nbad\n' | ./give run-plan tmp/dispatch.json - 4` to see the byte offset.

The first run uses the .NET pipeline evaluator. Node implements framing and reduction independently and can run the stage operations in WebAssembly. The last command builds a [CIL pipeline library](../../Experiments/RecordRunner/) in a new directory. The three-job limit is global across partitions. It bounds the selected results, while the input adapter may read a bounded amount of data ahead.
