# MonadSharp preview

Keep `LICENSE`, `NOTICE` and `Unicode-LICENSE.txt` with the .NET tools and runtime.
Publishing the Host project copies them to the output folder. The standalone
conversation page has its own **License and notices** section.

## Explore a computation without executing it

Open **Plans/Latency.html** and follow the transform back to its guard, or open **Plans/Cursors.html** and follow the two groups required by Snapshot. **Plans/Dialogue.html** shows why a read can still be required when its result is unused. Each page works offline. Its adjacent inspection JSON contains the full source snapshots.

To inspect a changed rule, use .NET 10 and Python 3.10 or newer from the extracted folder.

```sh
dotnet Tools/Monad.Library.dll inspect StreamPilot/Rules/Latency.msproj.json --stream Route > route.json
python3 Viewer/build.py route.json -o route.html
```

The same builder accepts the output of the source-free `plan` command. The viewer shows constraints and compiler decisions. Actual task starts and completions require a runtime trace.

## Watch a conversation offline

Extract the ZIP and open **Conversation.html** in a modern browser. Enter a name and a city. The live display follows calls in the embedded plan. The simulated greeting lookup takes two seconds and can finish while the terminal is waiting. Turn on **Hold lookup**, press **Restart**, enter both answers and release the lookup to see which write depends on it. Expand **View source** for the original rule.

This page needs no .NET installation. Its JavaScript host runs the text operations and schedules the plan. The packaged WebAssembly emitter handles integer operations. This particular conversation has no integer arithmetic. The page embeds a snapshot, so editing the separate source files will only affect subsequent builds.

## Run the same conversation with .NET 10

```sh
dotnet run -c Release --project Dialogue -- --trace
dotnet run -c Release --project Dialogue -- --test
dotnet Tools/Monad.Library.dll plan Dialogue/Rules/Dialogue.msproj.json
dotnet Tools/PlanRunner.dll run Plans/dialogue.json Meet 'What is your name?' 'Which city are you in?' stdin en ' from '
```

The first command calls the compiled library from C#. The last runs the shipped plan in a separate interpreter. Look for the common terminal resource in **Dialogue/Rules/Dialogue.msproj.json**. In Pause the unused read still takes a line before the confirmation can appear. Ordering applies within each invocation.

## Run a bounded stream with .NET 10

```sh
dotnet run -c Release --project StreamPilot
dotnet run -c Release --project StreamPilot -- --test
dotnet Tools/Monad.Library.dll plan StreamPilot/Rules/Latency.msproj.json
```

Open **StreamPilot/Rules/Latency.msf**. A service's second consecutive slow batch selects the detailed payload. Seven packets produce two incidents and five summaries across four windows. The host supplies the history, measurements and output. The stream runtime owns iteration, worker admission and the two ordered stages. Change the complementary tags in Category to reverse the decision. Restore the rule before running the tests.

## Share state between callers

```sh
dotnet run -c Release --project ResourcePilot
dotnet Tools/Monad.Library.dll plan ResourcePilot/Rules/Cursors.msproj.json
```

In **ResourcePilot/Rules/Cursors.msf**, the left and right moves have no data dependency. The provider object owns two independent positions. The last call needs both positions, although its arguments are only labels. Check that slot 7 takes values from 3 and 4 and waits for 5 and 6. Open **ResourcePilot/CursorPair.cs** to see the instance bindings. The tests hold the moves open, release them in both orders, and reject methods from different pairs before starting either one.

## Edit a rule and run a C# batch

Extract the ZIP, open a terminal here and use the .NET 10 SDK. The local C# providers use a fixed grocery catalog. No external service, package feed or installation of a compiler is required.

```sh
dotnet run -c Release --project Host
```

The initial command runs the checks and four orders. It prints one JSON object per order, then a summary of 14,475 cents. The C# host reads CSV and limits concurrency. Open **Rules/Orders.msf** to see how the generated library chooses discounts and delivery charges.

Follow `CasePrice` into **Rules/Discounts.msf**. In the preview VS Code extension you can use Go to Definition here. Try renaming the helper in that file without saving. Its caller in Orders.msf should report the missing function. Undo the rename before continuing.

## Watch parallel and serial reads

```sh
dotnet run -c Release --project Stock
```

Open **Stock/Rules/Stock.msf** beside the terminal. In the first run the shelf and basket reads overlap. Eight items are enough, so the overflow supplier never starts. A basket of nine needs a second round to count overflow. The final run uses `serial` with a basket of eight. All three calls must finish in order even though the extra count will be discarded.

The C# host releases each group of pending reads after one second. For fast JSON lines with the actual callback slots and transitions, append `-- --json`. The example checks the observed groupings and counts. Update the checks in Stock/Program.cs if you change the policy.

## Try the typed C# caller

```sh
dotnet run -c Release --project Typed/Consumer
```

Open **Typed/Consumer/Program.cs**. The C# caller uses distinct OrderId and CustomerId types. The compiled library requests a price only when the override is absent. Look for 375 cents with one supplier call, zero cents with an explicit zero override, and a typed rejection for a quote over the limit.

The example references the included DispatchRules.dll. To regenerate a wrapper from the compiled API in a fresh file, run

```sh
dotnet Tools/Generator.dll generate Typed/lib/api.json Typed/Delivery/adapter.json Copy.g.cs
dotnet Tools/Generator.dll verify Typed/lib/api.json Typed/Delivery/adapter.json Typed/Consumer/Delivery.g.cs
```

The schema describes how the C# records map to the library's primitive arguments and its versioned response. The generator refuses to overwrite an existing file. Typed/Guide.md explains the schema and the full repository test suite. Only the grocery project automatically recompiles its rules in this kit.

## See what actually ran

```sh
dotnet run -c Release --project Host -- fixtures/orders.csv --trace
```

Look at G101. You should see FetchQuote and UnitCents but no DeliveryCents. Each row has a separate trace of the callbacks it used. The slot numbers match the expanded nodes in Compiled/api.json for the original program. After edits use the current api.json under Host/obj.

## Try a change

In Shipping, change `subtotal < 5000` to `subtotal < 6000`. Save and run the following command to price the same rows without the checks for the original policy.

```sh
dotnet run -c Release --project Host -- fixtures/orders.csv --jobs 2
```

Repeat with `--trace` to see DeliveryCents start for G101. Order G101 now pays 899 cents for rural delivery. The batch total becomes 15,374 cents. Restore 5000 before running the default checks. Try `FetchQuote(sku, sku)` in place of `FetchQuote(sku, quantity)` to see the compiler reject a text value at the integer argument.

## Try your own rows

Use the header from fixtures/orders.csv. Valid items are APPLES, OATS, RICE and MILK. Zones are pickup, local and rural. Keep each order on one line. Use fixtures/mixed.csv to see independent rejected rows. The host returns exit code 2 if any row was rejected. No orders are persisted or sent.

## Call the library

Host/OrderBatch.cs passes typed C# methods to Acme.Grocery.TotalCents. Each invocation gets its own providers and cancellation token. The delivery lookup appears before the conditional but only runs below the threshold. A declared read must be safe to omit or overlap. The compiler trusts that contract.

Host/Preview.csproj imports Tools/MonadSharp.targets. Each normal build checks the rule files and compiles changes to CIL. Compiled/ contains the original pair of DLLs, XML and api.json for direct reference. Changes build under Host/obj and leave Compiled/ alone. Publish with `dotnet publish Host -c Release -o output` and launch with `dotnet output/Preview.dll`. The deployed application needs the .NET 10 runtime.

## Review another assembly

```sh
dotnet Tools/Monad.ClrDiscovery.dll scan Compiled/Monad.Runtime.dll > candidates.json
```

The scanner reads metadata. A matching signature is only a candidate. Review the actual behavior before supplying any method as a provider. The tool never edits your project. CallbackGuide.md covers the report format. Its repository build instructions apply to the research checkout.

This is an experimental preview. Use trusted local libraries and copies of sample data. The rule language currently uses signed 32-bit arithmetic, fixed graph limits and one or two typed arguments per callback.
