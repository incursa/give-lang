#!/bin/zsh -f
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Check the bundled tools in their own disposable project. Never install anything.
emulate -R zsh
set -euo pipefail
export PATH=/usr/bin:/bin:/usr/sbin:/sbin
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_PROCESSOR_COUNT=1
unset CDPATH DOTNET_ROOT DOTNET_ROOT_ARM64 DOTNET_ADDITIONAL_DEPS DOTNET_SHARED_STORE DOTNET_STARTUP_HOOKS
umask 077
kit=${0:A:h}
version=$(/usr/bin/sw_vers -productVersion)
architecture=$(uname -m)
scratch=''
tag=''
finish_give_check() {
    local result=$?
    if [[ -n "$tag" && -d "$scratch" && ! -L "$scratch" && ${scratch:t} == GiveCheck.???????? && $(/usr/bin/stat -f '%d.%i' "$scratch") == "$tag" ]]; then
        cd /
        /usr/bin/find -x "$scratch" -depth -delete || print -ru2 -- "Temporary files remain in $scratch"
    fi
    if [[ -t 0 && -t 1 ]]; then
        print -r -- 'Press Return to finish.'
        IFS= read -r answer || true
    fi
    return "$result"
}
trap finish_give_check EXIT
give_check_error() { print -ru2 -- "$1"; exit 1; }
print -r -- "Give on macOS $version · $architecture"
if (( $# > 1 )) || [[ $# == 1 && $1 != --native ]]; then
    give_check_error 'Usage: "Check this Mac.command" [--native]'
fi
[[ "$architecture" == arm64 ]] || give_check_error 'This preview needs an Apple silicon Mac running a native terminal.'
[[ -x "$kit/give" && -x "$kit/libexec/give" ]] || give_check_error 'Extract the whole Give for Mac folder before running the check.'
scratch=$(mktemp -d "${TMPDIR:-/tmp}/GiveCheck.XXXXXXXX")
scratch=${scratch:A}
tag=$(/usr/bin/stat -f '%d.%i' "$scratch")
mkdir "$scratch/temp" "$scratch/first"
export TMPDIR="$scratch/temp/" TMP="$scratch/temp" TEMP="$scratch/temp"
cd "$scratch/first"
"$kit/give" new . >/dev/null || give_check_error 'Could not create a disposable project.'
"$kit/give" test Hello.gv >/dev/null || give_check_error 'Hello failed. Check the files in the extracted kit.'
"$kit/give" test Price.gv >/dev/null || give_check_error 'The price cases failed. Check the files in the extracted kit.'
[[ $("$kit/give" run Price.gv 4) == 100 ]] || give_check_error 'Price(4) should return 100.'
print -r -- 'Ready    Create, test and run Give programs. Four prints cost 100 cents.'
"$kit/give" targets --source "$kit/Units/Length.gv" "$kit/Units/Bench.gv" Export >/dev/null ||
    give_check_error 'Check the Units folder and the packaged compiler.'
[[ -s Export/GiveNumeric.dll && -s Export/GiveNumeric.wasm && -s Export/api.json ]] ||
    give_check_error 'The CIL and Wasm files are incomplete.'
print -r -- 'Ready    Export a library to .NET or WebAssembly.'
if [[ -x '/Applications/Visual Studio Code.app/Contents/MacOS/Code' && -x "$kit/editor/runtime/dotnet" &&
      -f "$kit/editor/Give.vsix" && -x "$kit/Open Give.command" ]]; then
    print -r -- 'Found    VS Code and Give editor files. Use Open Give.command.'
else
    print -r -- 'Optional    To use Open Give.command, put VS Code in Applications and extract the complete kit.'
fi
if [[ ${1-} == --native ]]; then
    "$kit/give" compile --target aot Hello.gv Hello >/dev/null || give_check_error 'Native build failed. You can still use give build to create a folder.'
    [[ $(./Hello/GiveApp) == "Hello, Give!" ]] || give_check_error 'The generated executable did not greet us.'
    print -r -- 'Ready    Built and ran one stand-alone Console executable.'
elif [[ -x "$kit/native-tools/compile" ]] && /usr/bin/xcode-select -p >/dev/null 2>&1; then
    print -r -- 'Found    An Apple developer directory. Use --native to test the linker.'
else
    print -r -- 'Optional    Making one executable needs Apple Command Line Tools or Xcode. Use give build for a folder.'
fi
print -r -- 'Next     Double-click Try the shop.command or open Start.md.'
