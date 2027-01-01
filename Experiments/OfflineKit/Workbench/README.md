# Assemble Give for Mac

For a user, unpack **Give for Mac.zip**, keep the folder intact and open **Start.md**. Double-click **Check this Mac.command** for a temporary project and **Try the shop.command** to run the prebuilt native Console program. **Shop builds/aot/GiveApp** runs on its own. Include the [native notices](../Native.md#build-a-standalone-console-app) when sharing it. **Compare prices.html** runs two locally compiled WebAssembly modules without a server. **Open Give.command** starts a private VS Code window if VS Code is in Applications.

## Run a local Wasm build

Open **Run in Browser.html** and choose **Run a different Give program**. Select `api.json` and `GiveNumeric.wasm` from the same directory. For example, from the kit's Units directory, build the caller and library together.

```sh
"$GIVE_HOME/give" compile --target wasm --source Length.gv Bench.gv BrowserBuild
```

The page accepts the numeric Wasm output of `give.compilation.v1` and the paired outputs of `give.numeric.v1` and `give.numeric.v2`. The entry must be a pure `int main(int)`. Console applications, record arguments, other numeric signatures and CIL-only builds need their own hosts. The browser executes only the Wasm image.

The [browser host](assets/numeric.js) reads up to 32 KiB of UTF-8 manifest data and an 8 MiB module. It checks the image digest, the single `run(i64) -> (i32, i64)` function, and the absence of imports, start code or additional state. A private byte table uses fixed pages and one active segment at zero. Select trusted builds. The digest checks that files match and cannot identify the author or verify the calculation.

Each calculation uses a fresh instance. A Give failure has a status from 1 through 5 and a zero payload. Traps, invalid results, worker errors and the five-second timeout appear as browser errors. Editing the input or restoring the example discards a pending run. The two embedded images in **Compare prices.html** use the same checks before either price appears.

### Check the browser host

Run the independent module and manifest fixtures from the repository root with Node.js 20 or later. For the offline page tests, build Library and NumericHost in Release first. Use a local Playwright installation, Chromium and Python 3.10 or later. Set `NODE_PATH`, `CHROMIUM` and `PYTHON` if the tools are outside the usual paths.

```sh
node Experiments/OfflineKit/Workbench/browser-contracts.cjs
node Experiments/OfflineKit/Workbench/browser-test.cjs --cil
```

The browser test uses the page assembler and real compiler output, exercises the file picker and workers offline and compares the answers with the checked plans. The optional `--cil` check builds one isolated CIL consumer for the paired images. These checks run independently of the macOS packaging steps.

## Rebuild the preview

Assembly checks the [kit notices](../README.md#licenses-and-notices) and the notices inside the VSIX before combining the two packages. The distribution also carries the editor host's `LICENSE.txt` and `ThirdPartyNotices.txt` in `editor/runtime`. Verification repeats these checks on the extracted ZIP.

These commands are for maintainers on Apple silicon. Use Python 3.10 or later and matching, trusted inputs. Start with an extracted **Give Native** kit that includes the CIL, Native AOT and WebAssembly targets, Apple Command Line Tools or Xcode, the verified Give extension with bundled execution tools, and the matching Microsoft .NET 10 macOS arm64 distribution with ASP.NET Core. This assembler compiles the split shop and checks its system imports. It copies the runtime files and accepts a prebuilt extension. It doesn't download packages or install software.

Set `repo` to the source checkout containing Experiments, `source` to the folder with this guide, `native` to the unpacked Give Native folder and `vsix` to the tested VSIX. Use the independently reviewed package digest for `vsix_hash`. Pick an existing parent on a local disk for the new output.

```sh
work=$(mktemp -d /private/tmp/give-workbench.XXXXXXXX)
mkdir "$work/tmp"
TMPDIR="$work/tmp" TEMP="$work/tmp" TMP="$work/tmp" \
  python3 -IB "$source/assemble_workbench.py" "$repo" "$native" "$vsix" "$work/result" \
  --vsix-sha256 "$vsix_hash" --dotnet /usr/local/share/dotnet
TMPDIR="$work/tmp" TEMP="$work/tmp" TMP="$work/tmp" \
  python3 -IB "$source/verify.py" "$work/result" --native
```

The output is **Give for Mac**, **Give for Mac.zip** and **SHA256SUMS**. The assembler reads the kit's runtime configuration, checks the VSIX and its execution tool payload, compares the four core libraries in those tools with the CLI and checks the client scripts. The language server is a separate build. A relative link shares the kit's core runtime with the editor host. Preserve it when moving the folder. Use Archive Utility or `/usr/bin/ditto -x -k` to unpack the archive.

The verification script uses a fresh extraction. It checks every file, link, permission and guide destination, runs the starter and examples, checks the original and edited library, verifies both embedded shop modules and checks that an earlier build retains its old price. With `--native` it rebuilds the shop, checks all day pass and invoice cases on Native AOT binaries and compiles the numeric caller with the same target. Pass `--compare "/path/to/earlier/Give for Mac"` to compare extracted files, modes and symlink targets. ZIP timestamps may change between builds. Keep the checksum for the exact archive you share and the content manifest digest from verification.

## Editor acceptance

Use the real packaged launcher with a fresh folder in each test. Restricted Mode must create no files or debug sessions. In a separate folder you control, follow **Shop.md** and **Units.md**. Verify a held HTTP request at the multiplication, its response after Continue, an overflow, a later success and listener shutdown on Stop or editing. Review **Inventory.md** for the multi-library replay check. The terminal test above does not launch VS Code or exercise its UI.

The developer workflow needs no separate .NET install. The compiler and checked player still depend on their bundled runtimes. Only producing a native executable needs Apple developer tools. The tested distribution is a local preview. Public distribution still needs maintained runtime packs, review of notices and licenses, signing, notarization and validation from a fresh download on a clean Mac.
