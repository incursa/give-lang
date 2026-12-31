# Offline Text Lab

From the repository root with the .NET 10 SDK and Node.js, run

```sh
sh Experiments/TextLab/build.sh
```

Open `tmp/text-lab/index.html` directly in a browser with WebAssembly enabled. The file works on its own, including offline. It embeds eleven [MonadSharp examples](../Text/examples), their compiled Wasm modules and the [browser runtime](../Text/browser.js). Wasm calls the runtime's typed text, byte and line operations. **View source** shows the exact program and its compiled operation sequence. Edit the corresponding `.msf` file and rebuild to change a program.

## Try it

- Choose **Sort & deduplicate** and press **Load sample**. Seven input lines become five, beginning with Café. Edit the input for live results. Switching programs keeps the input.
- **Clean lines** trims each line and drops blanks. **Keep unique lines** also removes duplicates in first-seen order. **Sort all lines** sorts cleaned lines while retaining duplicates. **Reverse lines** preserves spaces and blank lines, including a final empty line. All joins use LF. Sorting follows UTF-16 ordinal order and matching is case-sensitive. There is no Unicode normalization.
- Choose **Text → Hex**, enter `🚀` and get `f09f9a80`. **Use as input** replaces the input and, for codecs, switches to the inverse conversion. Text conversions require valid UTF-8 and preserve an initial byte order mark. Trimming treats that mark as whitespace.
- To work with arbitrary bytes, choose **Hex → Base64**. The input `00ff80` gives `AP+A`. Decoding those bytes as text would fail. Use pairs of hex digits or standard Base64 with canonical padding. Whitespace and nonzero unused padding bits are rejected.
- **Copy** sends the exact result to the browser clipboard API. If access is denied the displayed text is selected for manual copying. Text areas display and edit line breaks as LF. **Use as input** retains decoded CR and CRLF until you edit. For exact raw stdin and stdout, use the CLI.

```sh
printf 'Hello 🌍' | dotnet Experiments/Text/bin/Release/net10.0/Monad.Text.dll run Experiments/Text/examples/hex.msf
```

Each text value is limited to 1,048,576 UTF-16 units, each byte buffer to 1,048,576 bytes, and each line list to 65,536 entries with the same aggregate text limit. Intermediate values must fit too. The byte counts refer to UTF-8 for the displayed input and output strings, including original line endings. The lab processes edits synchronously and clears stale results on errors.

## Verify

After building, with Playwright and Chromium available, run

```sh
dotnet Experiments/Text/bin/Release/net10.0/Monad.Text.dll test
node Experiments/TextLab/browser-test.cjs
```

Playwright is a test-only dependency. Set `NODE_PATH` to the containing `node_modules` directory if needed. Set `CHROMIUM` to an existing Chromium executable or use Playwright's default. Set `SCREENSHOTS` to an existing directory to capture desktop, source and mobile views.

The test opens the file offline, checks every sample against fixed expected output and the .NET CLI, counts calls to the real Wasm export, checks source fidelity, and intercepts clipboard writes. It also exercises malformed input, Unicode ordering, size limits, error recovery, disabled WebAssembly, and layouts from 320 to 1280 pixels wide. Unexpected requests, console warnings and page errors fail the test.
