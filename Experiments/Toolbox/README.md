# Offline Toolbox

From the repository root with the .NET 10 SDK and Node.js, run

```sh
sh Experiments/Toolbox/build.sh
```

Open `tmp/toolbox/index.html` directly. The file is portable. It contains the four [Computed Cloud programs](../ComputedCloud/README.md) as WebAssembly, their graphs and manifests, the [Apps scheduler](../Apps/browser.js), and all styles and controls. No server, account, remote fonts or network requests are needed. A different directory of the same four source and manifest pairs can be passed as the first argument to the build script.

## Try it

- Edit either color field. `#abc` expands to `#aabbcc` and gives `170, 187, 204`. You can also pick a color or use a swatch.
- Enter `0755` or `drwxr-xr-x`, then toggle **Others execute** to get `754`. Only the nine ordinary permission bits are supported. The file type prefix and optional leading zero are display syntax. Special mode bits and malformed values are rejected. The tool never changes file permissions.
- Press Enter or leave a valid field to normalize its spelling. Copy buttons try the system clipboard, then select the text for manual copying if clipboard access is unavailable.

The host parses and formats strings. It passes a packed color, three byte candidates, three octal digits carried as a decimal integer, or nine flags to the appropriate compiled program. It reads named writes after drain. The packer checks each module's SHA-256 digest and app interface before replacing the page. The browser verifies all four embedded modules again before enabling conversions. Use a browser with WebAssembly and Web Crypto enabled for local files. If a module is missing, malformed or mismatched, the tools stay disabled and the page reports why. Rebuild the page from the matching trusted packages.

## Verify

With Playwright and its Chromium binary available, run

```sh
node Experiments/Toolbox/browser-test.cjs
```

Playwright is a test-only dependency. If your Node setup keeps it outside the normal module path, set `NODE_PATH` to the containing `node_modules` directory. Set `CHROMIUM` to use an existing Chromium executable. Set `SCREENSHOTS` to an existing directory to capture the tested widths.

The test loads the file offline, flags unexpected requests and console errors, counts calls to all four Wasm exports, checks every ordinary permission mode and 96 representative colors both ways, and exercises the keyboard, color picker input, presets, resets, invalid edits and copy fallback. It intercepts clipboard writes to leave your clipboard unchanged. It also checks that a bad package leaves a previous page intact and that browser startup failures run no conversions.
