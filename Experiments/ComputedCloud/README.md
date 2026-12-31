# Computed Cloud conversions

For line transformations and byte codecs, see the [text programs](../Text/README.md) and [offline Text Lab](../TextLab/README.md). The inventory here describes the integer profile. The text profile uses ordinal ordering, so locale-sensitive tools may give different results.

Four standalone MonadSharp programs cover both directions of the local Computed Cloud color and permission tools. Each source has its own adjacent manifest. The same source builds a .NET console package and a browser package with an embedded WebAssembly module. All inputs are immediate integers. No files, accounts or system permissions are changed by the conversions.

## Run from the repository root

With the .NET 10 SDK, build the Apps host and try either direction. Omit the arguments after the source name for interactive prompts.

```sh
dotnet build Experiments/Apps -c Release
host=Experiments/Apps/bin/Release/net10.0/Apps.dll
src=Experiments/ComputedCloud
dotnet "$host" run "$src/rgb-pack.msf" red=14 green=165 blue=233
dotnet "$host" run "$src/rgb-unpack.msf" packed=959977
dotnet "$host" run "$src/permissions-pack.msf" ownerExecute=1 groupExecute=1 otherExecute=1
dotnet "$host" run "$src/permissions-unpack.msf" mode=755
dotnet "$host" gallery tmp/computed-cloud/index.html "$src"/*.msf
```

Open `tmp/computed-cloud/index.html` locally to run all four in the standard Apps gallery. For a single standalone package, run `dotnet "$host" build "$src/rgb-pack.msf" tmp/rgb-pack`, then launch `dotnet tmp/rgb-pack/Apps.dll` or open `tmp/rgb-pack/index.html`.

## Host boundary

| Source | Integer inputs | Named writes | Scalar result |
| --- | --- | --- | --- |
| `rgb-pack.msf` | `red`, `green`, `blue` in 0–255 | `packed` | Packed color |
| `rgb-unpack.msf` | `packed` in 0–16777215 | `red`, `green`, `blue` | Validated packed color |
| `permissions-pack.msf` | Nine flags, each 0 or 1 | `mode` | Three octal digits carried as a decimal integer |
| `permissions-unpack.msf` | `mode`, each digit 0–7 | Nine flags | Validated mode |

The flags, in display order, are `ownerRead`, `ownerWrite`, `ownerExecute`, `groupRead`, `groupWrite`, `groupExecute`, `otherRead`, `otherWrite`, `otherExecute`. Collect successful writes by resource name from events with kind `ok` and a key in the manifest outputs. The scalar can be ready before all writes finish. A failed write leaves independent channels or flags available. Invalid numeric inputs fail before any write starts.

The source models are `src/components/tools/HexRgbTool.astro` and `UnixPermissionsTool.astro` in Computed Cloud (local revision `f6dd82b`). The programs preserve the conversions on valid integer inputs. A text host owns these details.

- Expand short hex digits (`#abc` becomes `#aabbcc`), parse six hex digits, and format a packed value with six lowercase hex digits. The default `#0ea5e9` is decimal 959977 and RGB 14, 165, 233.
- Pass the displayed permission digits as a decimal integer. For `rwxr-xr-x`, supply 755. Pad a returned 7 to `007`. A host supporting the original longer strings takes the last three octal digits or strips the file-type prefix from a ten-character symbolic string. Only the nine ordinary permission bits are represented.
- The integer API excludes fractional channels and malformed text. The original inline scripts can accept partial hex parses, remove non-octal characters, or silently treat an unexpected symbolic character as an unset bit. These permissive text behaviors are outside the graph contract. Raw numeric mode 4755 fails unless the text host first selects the last three digits.

## Verification

Run `node Experiments/ComputedCloud/test.cjs` with Node.js and the .NET 10 SDK. The test builds all four packages under an isolated temporary directory in `tmp/`, runs the packaged CIL console and executes the generated Wasm using the Apps browser scheduler in Node. It checks results and successful writes against independent hexadecimal and symbolic lookup examples, then compares the event multisets across hosts for shared cases. Independent writes may settle in different orders.

The suite covers all 512 ordinary permission combinations both ways and rejects the other 488 three-digit inputs in Wasm. The CIL subset covers representative modes, every flag outside its domain, channel limits, signed integer extremes, injected input failure, and preservation of sibling writes after an output failure. This suite exercises the host contract below the DOM. It requires no copy of Computed Cloud.

## Other tools and library gaps

The local `src/components/tools` directory contains 43 Astro components including the two covered here. The following inventory groups the remaining 41 by the work needed to move their logic into MonadSharp. Names omit the `Tool.astro` suffix.

| Components | Feasible next step or missing capability |
| --- | --- |
| CronParser, DateToTimestamp, TimestampToDate | A bounded field-range or step predicate fits integer arithmetic. Full conversion needs parsing, a clock, time zones, calendar rules, iteration and wider timestamps. |
| PortHelper | Integer range tests fit today. The actual component filters a service table by text and needs sequence filtering and case handling. |
| Base32, Base64Decode, Base64Encode, HexBase64 | Small fixed groups of digits fit arithmetic. General codecs require UTF-8, byte buffers, iteration, padding and error reporting. |
| CaseConverter, EscapeUnescape, HtmlEntity, Slugify, SortLines, WhitespaceCleaner | String slicing and joining, Unicode handling, replacement, collections and sorting. |
| Querystring, UrlDecode, UrlEncode, UrlParts | URL parsing, percent encoding and ordered repeated keys. |
| CsvToJson, JsonDiff, JsonFormatter, JsonMinifier, JsonToCsv, JsonValidator, YamlJson | Structured values, parsing with locations, traversal, escaping and serialization. |
| DiffViewer, HtmlFormatter, HtmlMinifier, XmlFormatter | Sequence comparison or markup tokenization, nesting and whitespace handling. |
| Guid, Ulid, UuidV7 | Host randomness, byte arrays and formatting. Time-ordered identifiers also need a clock and wider integer values. |
| HashGenerator, HmacGenerator, JwtDecode, JwtVerify | Byte and text codecs, JSON and host cryptography where required. Keep secrets at the host boundary. |
| DnsLookup, HttpPing, Ipify | Live network effects need a separate host contract with explicit permission and failure semantics. No network requests are part of this experiment. |
| CloudInit, LogViewerLink | These two components link to other pages. Inspect the destination implementations before scoping a port. |

Checked range helpers and byte extraction are the immediate library candidates. These four files stay standalone so the normal Apps build and source locations work directly. Revisit sharing helpers when the compiler can resolve library calls in both packaging paths.
