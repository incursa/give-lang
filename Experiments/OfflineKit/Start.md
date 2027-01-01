# Your first Give app

This local preview runs on a Mac with Apple silicon. It includes its own runtime.
You can work offline. Keep the `give` launcher and `libexec` together. Use a
plain text editor or VS Code. You don't need an extension, a Give checkout,
Homebrew, Xcode or a separate .NET installation.

The supplied binaries target macOS 12.0 on arm64. We exercised them on
macOS 27.2.1. Earlier systems haven't been tested. Use a local folder where
you can create files and run programs.

## Start in an empty folder

Open Terminal, type `cd ` (including the space), drag the unpacked **Give Mac**
folder into the window and press Return. Then paste these lines into that shell.

```sh
GIVE="$PWD/give"
"$GIVE" --help
mkdir "$HOME/My Give App" && cd "$HOME/My Give App"
"$GIVE" new .
"$GIVE" check Hello.gv
"$GIVE" run Hello.gv
"$GIVE" test Hello.gv
```

If you already have a folder, use `cd` to enter it in place of the `mkdir` line.
Choose an empty folder for `new`. You'll see `Hello, Give!` and a passing test.
The `GIVE` variable lasts only in this shell. You can also drag the `give`
launcher into another Terminal window to insert its full path.

Open your app folder in your editor. In **Hello.gv** change the greeting to
`Hello, Sam!` and save. Run the last two commands again. The program prints
the new text and the saved test reports the difference. Update the expected
text in **Hello.gv.tests.json** too. Keep the `\n` at the end for the newline.

## Calculate a price

**Price.gv** is a pure function. It takes a print count and returns cents.
The helper supplies a price per print. `Require` rejects negative counts.
Checked multiplication reports `Overflow` if the result won't fit an integer.

```sh
"$GIVE" check Price.gv
"$GIVE" test Price.gv
"$GIVE" run Price.gv 4
"$GIVE" build Price.gv MyPrice
./MyPrice/run 4
```

Both runs print `100`. Move the **whole MyPrice folder** to another location
and run `./run 4` from inside it. The folder carries the compiled Give plan,
a player and the runtime. It needs neither source files nor the developer kit.

Change `return 25;` to `return 30;` in Price.gv. Save and run
`"$GIVE" run Price.gv 4` for `120`. The existing app still returns `100`.
Update the saved expectation and build into a new folder to ship the change.
Use `"$GIVE" build Hello.gv MyHello` for a Console app.

In **Give Native**, you can also run the greeting as one file. Try
`"$GIVE" compile --target aot Hello.gv Hello` followed by `./Hello/GiveApp`.
See Native.md for all three compilation targets and a two-file shop.

## Write your own

Save this as **Twice.gv** in the same folder. A single .gv file is enough.

```text
namespace Practice;

public int main(int n) {
    return n * 2;
}
```

Run `"$GIVE" run Twice.gv 21` for `42`. Copy Price.gv.tests.json to
Twice.gv.tests.json and replace the cases with your own. Decimal inputs and
expected values are strings. A case can specify a failure instead of a value.
The optional .gv.json sidecar names the matching file for other Give tools.

For interactive input, save **Ask.gv** and run `"$GIVE" run Ask.gv`.

```text
namespace Practice;
import Give.Console;

public int main() {
    Console.WriteLine("Your name?");
    var name = Console.ReadLine();
    Console.WriteLine("Hello, " + name + "!");
    return 0;
}
```

## Put the price calculation in a library

Start from the same project folder. Copy **Split** to a new folder. The
shop reads a label count and prints a price. **Rates.gv** contains the
price calculation, and **Kiosk.gv** imports Rates and Give.Console.

```sh
mkdir PrintShop
cp "$(dirname "$GIVE")"/Split/* PrintShop/
cd PrintShop
"$GIVE" check --source Rates.gv Kiosk.gv
"$GIVE" test --source Rates.gv Kiosk.gv
"$GIVE" run --source Rates.gv Kiosk.gv
```

At the prompt type `13` and press Return. Thirteen labels need two
sheets at 80 cents each. Expect `Price 160 cents`. Keep the library first
and the caller second. The seven saved cases live beside the caller.

```sh
"$GIVE" build --source Rates.gv Kiosk.gv ShopFolder
printf '13\n' | ./ShopFolder/run
```

In **Give Native**, you can instead build one executable. Run these commands
from PrintShop before changing the price.

```sh
"$GIVE" compile --target aot --source Rates.gv Kiosk.gv Shop
printf '13\n' | ./Shop/GiveApp
```

The executable includes both files compiled through CIL and Native AOT.
It runs without the Give kit or an installed .NET runtime. You can also
request `compile --target cil` for a managed application or
`compile --target wasm` for a module with a Node host. Each compilation
needs its own output directory.

Now change `CentsPerSheet` in Rates.gv from 80 to 90 and save. Run
`"$GIVE" run --source Rates.gv Kiosk.gv` again for 13. Expect 180. The
saved tests still expect the original price and will fail on case 2.
Review the expected prices and overflow boundary before updating them.
Earlier builds keep charging 160 until you build again with a new name.
Use `cd ..` to return to the project folder.

Keep Kiosk.gv.json next to Kiosk.gv. A library .gv.json is optional. If
present, it must name the selected file. Only the caller can use Give.Console.
The compiler reads the files you name. It doesn't search your folder.

## Give two libraries to the shop

Start with a fresh copy of **Chain** from your project folder. Kiosk.gv
uses Rates.gv for the price. Rates.gv now asks Layout.gv how many sheets
the order needs. The caller and its seven tests are unchanged.

```sh
cp -R "$(dirname "$GIVE")/Chain" .
cd Chain
"$GIVE" test --source Layout.gv --source Rates.gv Kiosk.gv
printf '13\n' | "$GIVE" run --source Layout.gv --source Rates.gv Kiosk.gv
```

Expect seven passing cases and 160 cents. To keep a tested version, pack
the libraries in dependency order and record each file's SHA-256 digest.

```sh
"$GIVE" pack Layout Layout.gv > layout.json
layout=$(shasum -a 256 layout.json | cut -d' ' -f1)
"$GIVE" pack --module layout.json "$layout" Rates Rates.gv > rates.json
rates=$(shasum -a 256 rates.json | cut -d' ' -f1)
"$GIVE" test --module rates.json "$rates" --module layout.json "$layout" Kiosk.gv
"$GIVE" build --module rates.json "$rates" --module layout.json "$layout" ShopFolder
printf '13\n' | ./ShopFolder/run
```

In **Give Native**, build the same order desk as one executable.

```sh
"$GIVE" compile --target aot --module rates.json "$rates" --module layout.json "$layout" Kiosk.gv Shop
printf '13\n' | ./Shop/GiveApp
```

Change `LabelsPerSheet` from 12 to 16 in Layout.gv. Save it and try
the commands below. The edited sources charge 80 cents for
13 labels. The saved copy of Layout still charges 160 cents.

```sh
printf '13\n' | "$GIVE" run --source Layout.gv --source Rates.gv Kiosk.gv
printf '13\n' | "$GIVE" run --module layout.json "$layout" --source Rates.gv Kiosk.gv
cd ..
```

When you're ready to update the saved libraries, pack Layout again, then
repack Rates against it. The old Rates pin rejects a changed Layout.
Recheck the price and overflow examples before changing any saved tests.

## Export the program you debugged

If you've saved **Length.gv** and **Bench.gv** in the Give editor, save all
your changes and work from that folder. Otherwise start with a fresh copy
of the same example in your current project.

```sh
mkdir Units
cp "$(dirname "$GIVE")"/Units/* Units/
cd Units
```

Run this in the folder with the two files. Pick a new directory name for
each build.

```sh
"$GIVE" targets --source Length.gv Bench.gv Export
ls Export
cat Export/api.json
```

The library converts whole inches to tenths of a millimetre. The caller
labels its input as inches. For 12 expect 3048. A negative input fails
the contract and 8454661 overflows. The six saved cases include a final 12.

Use **GiveNumeric.dll** with a compatible .NET host, or **GiveNumeric.wasm**
with a WebAssembly host. **api.json** identifies the entry points, types,
checked plan and file hashes. These are libraries. Neither starts a server.
The optional Give Native kit can also produce a directly runnable file.
Run `"$GIVE" --help` to see which commands are available.

Use a pure `public int main(int n)` with one pure imported library. Keep
Bench.gv.json next to the caller. A library project is optional and must
match when present. These commands read the files on disk each time.
If you've changed a file since debugging, check it again before handing
off the output. Matching plan hashes alone don't prove identical source.

## Reserve a seat with a 64-bit mask

From a new working directory, copy the sample and try a seat near the end
of the row. Every run starts with seats 0 and 63 reserved.

```sh
cp -R "$(dirname "$GIVE")/Seats" .
cd Seats
"$GIVE" test --source BitOperations.gv Seats.gv
printf '62\n' | "$GIVE" run --source BitOperations.gv Seats.gv
```

The eight cases check the first and last seats, available seats, bad numbers
and out-of-range positions. Seat 62 gives this output.

```text
Seat (0 to 63)?
Reserved 3 of 64
Mask 13835058055282163713
```

Open **Seats.gv**. `reserved[seat]` reads one bit. `WithBit` produces a new
value, leaving the original reservation intact. `PopCount64` in
**BitOperations.gv** counts the occupied seats using an ordinary loop.
Run the saved cases on the checked host. You can also build a checked
folder from the same two files with `"$GIVE" build --source BitOperations.gv Seats.gv SeatApp`.

## Count bits with two source files

Back in your project folder, copy the included bitset example into a new
subfolder. Keep the same shell and `GIVE` variable. The second source is a
Give library with routines for examining individual bits.

```sh
mkdir Sets
cp "$(dirname "$GIVE")"/Bitsets/* Sets/
"$GIVE" package --entry Sets.main Sets/Bitsets.gv Sets/BitOperations.gv > sets.json
"$GIVE" run-columns sets.json
```

Expect `2502005`. The program creates two sets of 10 million bits each and
checks the intersection count in Give. Read `Joint` and `main` in Bitsets.gv.
This example follows Anomaly's BVR-41 fixture. See Sets/LICENSE-Anomaly.txt.

Try the first two words both ways. Both commands print `27`.

```sh
"$GIVE" package --entry Sets.PageCount Sets/Bitsets.gv Sets/BitOperations.gv > page.json
"$GIVE" run-columns page.json 0 2 999
"$GIVE" run-columns --interpret page.json 0 2 999
```

This separate experimental route accepts a closed, pure numeric entry with
counted loops and private integer arrays. It compiles to CIL in memory.
The last command uses the ordinary checked interpreter.

## Pass a bill of parts between two libraries

Go back to the folder where you ran `give new .`. Keep the same
`GIVE` variable. Copy the seven files for the bill of parts, including
the project descriptions beside the three source files.

```sh
mkdir Assembly
cp "$(dirname "$GIVE")"/Assembly/* Assembly/
cd Assembly
"$GIVE" inspect --component Parts.Sample Parts.gv > sample-shape.json
cat sample-shape.json
"$GIVE" check --component Parts.Sample --against sample-shape.json Parts.gv
"$GIVE" test --component Estimate.main --source Parts.gv --source Assembly.gv Estimate.gv
printf '"12"\n' | "$GIVE" run --component Estimate.main --source Parts.gv --source Assembly.gv Estimate.gv -
```

Expect eight passing cases and `"46"`. A kit contains one 12-cent piece,
a two-pack of that same piece and a 10-cent label. Parts.gv stores each
part once. A pair or pack points to previous parts by `PartId`.
The saved shape describes the public types of Parts.Sample. Keep it to
check the next version of the library. A renamed field, a changed type
or a reordered alternative fails the check. The saved tests also check
behavior when those types stay the same.

Assembly.gv computes each price once. Estimate.gv passes the bill from
one Give library to the other in memory. The command line uses JSON for
the outside input and result. Quote integers to keep all their digits.

To see the bill, run the first function on its own. Select a public
function by namespace and name, followed by its source file. The final
`-` reads a single JSON value from standard input.

```sh
printf '"12"\n' | "$GIVE" run --component Parts.Sample Parts.gv -
```

You can also fix each library at the revision you tested. The following
commands create two files in a new temporary directory. Use the full
SHA-256 digest from the exact module file.

```sh
pins=$(mktemp -d)
"$GIVE" pack Parts Parts.gv > "$pins/parts.json"
parts=$(shasum -a 256 "$pins/parts.json" | cut -d' ' -f1)
"$GIVE" pack --module "$pins/parts.json" "$parts" Assembly Assembly.gv > "$pins/assembly.json"
assembly=$(shasum -a 256 "$pins/assembly.json" | cut -d' ' -f1)
"$GIVE" test --component Estimate.main --module "$pins/assembly.json" "$assembly" --module "$pins/parts.json" "$parts" Estimate.gv
cd ..
```

All eight cases should still pass. Changing `Part.Piece(10)` to
`Part.Piece(11)` in your copy of Parts.gv changes the source result
to `"47"`. The old pins still give `"46"`. Pack both libraries again
to use the change. Mixing a new producer with its old consumer fails.

Component commands accept pure, single-input functions. They don't run
Console or supplier calls. The default limits are 100,000 loop visits
and 65,536 calls. To see the visit limit, pass `--iteration-limit 4`
before Estimate.gv. The five-row calculation stops without a result.
A component runs in the bundled tools. Native export remains limited to
the program shapes described below.

## Route tickets with notes

Return to your project folder. Copy both examples so you can edit them.

```sh
cp -R "$(dirname "$GIVE")/Queues" .
cp -R "$(dirname "$GIVE")/Labels" .
cd Queues
"$GIVE" test --component Sorter.Route --source Buckets.gv Sorter.gv
"$GIVE" test --component Dispatch.main --source Buckets.gv --source Sorter.gv Dispatch.gv
printf '"2"\n' | "$GIVE" run --component Dispatch.main --source Buckets.gv --source Sorter.gv Dispatch.gv -
```

Expect seven passing cases, five passing cases and `"2"`. Station 2 gets
tickets 17 and 19. Each ticket keeps its own notes. Try changing the last
ticket's destination in Dispatch.gv and running the tests again. Open
Sorter.gv.tests.json to see the full queues for each input.

## Measure a label in three units

Start in a fresh folder. The label reader removes one enclosing character
from each end. It uses the same Give library that converts text positions.

```sh
cp -R "$(dirname "$GIVE")/Text" .
cd Text
"$GIVE" test --source Units.gv Window.gv
printf '<Aé𝄞>\n' | "$GIVE" run --source Units.gv Window.gv
```

You should see the following output.

```text
Scalars 3, UTF-16 4, UTF-8 7
[A][é][𝄞]
```

A musical clef is one Unicode scalar, two UTF-16 units and four UTF-8
bytes. `line[1..^1]` uses scalar positions, as does `foreach`. `Length`
counts UTF-16 units and the library function `Utf8ByteCount` counts the
encoded bytes. Try `<>` and a single character. The first gives an empty
label. The second fails with `Bounds` because the endpoints cross.

To share this checked reader, run `"$GIVE" build --source Units.gv Window.gv Scan`
and copy the entire Scan folder.

## Place the cursor at an editor offset

Stay in the Text folder. `Caret.gv` accepts one line of text and an offset
measured in UTF-16 code units. Positions start at zero.

```sh
"$GIVE" test --source Units.gv Caret.gv
printf 'Aé𝄞B\n4\n' | "$GIVE" run --source Units.gv Caret.gv
```

```text
Scalar 3, byte 7
Aé𝄞|B
```

Change 4 to 3. That lands between the two UTF-16 units of 𝄞. The library
reports `Contract`, so the application never prints a partial character.
Try 2 and 5 for the position just before the clef and the end of the line.
The calculations use ordinary loops with two running totals in Units.gv.

To run a copy of the checked reader from its own folder, use

```sh
"$GIVE" build --source Units.gv Caret.gv Place
printf 'Aé𝄞B\n4\n' | ./Place/run
```

## Read a Unicode label

From Queues, switch to the Labels example. The parser reads one quoted
JSON string. The formatter writes an identifier as 16 hexadecimal digits.

```sh
cd ../Labels
"$GIVE" test --component LabelLine.main --source Radix.gv --source Hex.gv --source JsonStrings.gv LabelLine.gv
printf '%s\n' '"\"west \\uD83D\\uDEB2\""' | "$GIVE" run --component LabelLine.main --source Radix.gv --source Hex.gv --source JsonStrings.gv LabelLine.gv -
```

All 16 cases should pass. The outside quotes belong to the component
command. The inside quotes delimit the label. The two Unicode escapes
form a single bicycle character. The label gets the ID `000000000000002a`.
Remove the second escape and the malformed label fails with `Contract`.

## Limits of this preview

For Console projects, name each pure library with `--source FILE.gv`
or `--module FILE SHA256` before the caller. The whole project can use
up to 64 source files including the caller. Numeric programs support one
file or a caller with one editable library. A Console main takes zero or
one integer argument and returns an integer. Interactive input requires
zero arguments. A pure pair uses `int main(int n)`.
`Give.Console` provides standard input and output. A Console program returns
an exit status from 0 to 125. A pure program prints its integer result. Pass
`-` in place of an integer to read a decimal number through the end of stdin.
A Give fault prints its category to stderr and exits 1.

`build` packages checked execution with the runtime. To compile, choose
`compile --target cil`, `compile --target aot` or `compile --target wasm`.
For example, run `"$GIVE" compile --target cil Price.gv Portable`.
An unsupported choice fails before publication. The AOT kit includes the
optional native tools. The compiler uses C# and the .NET runtime.

This is a local development build without Developer ID signing or notarization.

## Share a build

The kit includes Give's `LICENSE` and `NOTICE`. A folder made by `give build`
keeps copies in `libexec` alongside `Unicode-LICENSE.txt` and the .NET
`LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT`. Send the entire folder.

When distributing a separate program that includes Give code or Unicode
tables, include the applicable notices with it or in its documentation.
For native apps, see the copying instructions in Native.md. Keep
`Bitsets/LICENSE-Anomaly.txt` with the bitset example.
