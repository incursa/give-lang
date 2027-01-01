#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Invoked by the optional launcher.
set -eu
here=$(CDPATH= cd -P "$(dirname "$0")" && pwd -P)
kit=$(CDPATH= cd -P "$here/.." && pwd -P)
fail() { echo "$1" >&2; exit 1; }
[ "$(uname -sm)" = 'Darwin arm64' ] || fail 'Native output needs an Apple silicon Mac.'
xcode-select -p >/dev/null 2>&1 || fail 'Native output needs Apple Command Line Tools. Use give build for a folder instead.'
link_image() {
    ln -s "$kit/native-tools" profile
    unset SDKROOT LIBRARY_PATH CPATH C_INCLUDE_PATH CPLUS_INCLUDE_PATH DYLD_LIBRARY_PATH
    export DOTNET_PROCESSOR_COUNT=1
    if [ "$prepare" = prepare-player ]; then
        response=profile/console.rsp
    elif [ -f GiveConsole.dll ]; then
        profile/ilc @profile/application.rsp
        response=profile/link.rsp
    elif [ -f GiveNumeric.dll ]; then
        profile/ilc @profile/compile.rsp
        response=profile/link.rsp
    else
        fail 'Missing CIL image for Native AOT.'
    fi
    # Link ILCompiler's object with the Apple SDK. No C compilation step.
    sdk=$(/usr/bin/xcrun --sdk macosx --show-sdk-path)
    version=$(/usr/bin/xcrun --sdk macosx --show-sdk-version)
    /usr/bin/xcrun --sdk macosx ld -arch arm64 -platform_version macos 12.0 "$version" \
        -syslibroot "$sdk" -L"$sdk/usr/lib/swift" @"$response" -lSystem
    # Reject unexpected architecture or dynamic dependencies before publication.
    [ "$(lipo -archs app)" = arm64 ] || fail 'Unexpected native architecture.'
    otool -L app >deps
    awk 'NR>1 && $1 !~ /^\/usr\/lib\// && $1 !~ /^\/System\/Library\// {exit 1} END {if(NR<2) exit 1}' deps ||
        fail 'Unexpected native dependency.'
}
prepare=prepare-image
if [ "$#" = 1 ] && [ "$1" = link ]; then
    link_image
    exit
fi
[ "${1-}" = native ] || fail 'Use give native from the Native AOT kit.'
if [ "${2-}" = --player ]; then
    prepare=prepare-player
    shift
fi
# Rotate the final path to the front without splitting, globbing, or
# interpreting any of the arguments. At most 63 three-argument pins.
usage() { fail 'Usage: give native [--source LIBRARY.gv | --module FILE SHA256]... PROGRAM.gv NEW_EXECUTABLE'; }
validate_inputs() {
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --source) [ "$#" -ge 4 ] || usage; shift 2 ;;
            --module) [ "$#" -ge 5 ] || usage; shift 3 ;;
            *) break ;;
        esac
    done
    [ "$#" -eq 2 ] || usage
}
[ "$#" -ge 3 ] && [ "$#" -le 192 ] || usage
shift
validate_inputs "$@"
remaining=$(($# - 1))
while [ "$remaining" -gt 0 ]; do
    set -- "$@" "$1"
    shift
    remaining=$((remaining - 1))
done
name=$1
shift
case "$name" in
    ''|*/) fail 'Supply a new executable file name.' ;;
    /*) target=$name ;;
    *) target=$PWD/$name ;;
esac
[ ! -e "$target" ] && [ ! -L "$target" ] || fail 'Choose a new file name. Nothing was overwritten.'
[ -d "${target%/*}/" ] || fail 'Choose a file in an existing folder.'
# All compiler and linker inputs have fixed names relative to this private
# directory. No user paths are interpolated into a response file.
work=$(mktemp -d "${target%/*}/.give-native.XXXXXXXX")
trap 'rm -r "$work"' EXIT
trap 'exit 1' HUP INT TERM
"$kit/libexec/give" "$prepare" "$@" "$work" >/dev/null
(cd "$work" && link_image)
# The new name is on the same volume as the staging directory.
ln -h "$work/app" "$target"
if [ -f "$work/program.json" ]; then
    echo "Built $target with the Native AOT player and its embedded checked Console plan."
elif [ -f "$work/GiveConsole.dll" ]; then
    echo "Built $target from compiled Console CIL with Native AOT."
else
    echo "Built $target. Send one signed decimal per line on stdin. Output is status,value."
fi
