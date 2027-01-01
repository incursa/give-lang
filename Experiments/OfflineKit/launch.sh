#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Resolve only shipped tools and macOS system utilities.
set -eu
PATH=/usr/bin:/bin:/usr/sbin:/sbin
export PATH
kit=$(CDPATH= cd -P "$(dirname "$0")" && pwd -P)
if [ ! -f "$kit/libexec/libhostfxr.dylib" ]; then
    echo 'Missing the bundled runtime. Unpack the whole Give folder.' >&2
    exit 1
fi
case "${1-}" in
    ''|--help|help)
        "$kit/libexec/give" "$@"
        echo '  give inspect --component NAME [--source LIB.gv | --module FILE SHA256]... CALLER.gv'
        echo '  give check --component NAME [LIBRARIES...] [--against SIGNATURE.json] CALLER.gv'
        echo '  give test --component NAME [LIBRARIES...] [--cases FILE] [LIMITS...] CALLER.gv'
        echo '  give run --component NAME [LIBRARIES...] [LIMITS...] CALLER.gv INPUT.json|-'
        echo '  Optional bounds are --iteration-limit N and --call-limit N.'
        echo '  give pack [--module FILE SHA256]... NAMESPACE LIB.gv'
        echo '  give package --entry NAMESPACE.NAME FILE.gv [MORE.gv ...]'
        echo '  give run-columns [--interpret | --immutable] PACKAGE.json [INTEGER ...]'
        echo '  give targets --source LIBRARY.gv CALLER.gv NEW_DIRECTORY   (numeric cil,wasm)'
        if [ -x "$kit/native-tools/compile" ]; then
            echo '  give native [LIBRARIES...] FILE.gv NEW_EXECUTABLE   (CIL to Native AOT)'
            echo '  give native --player [LIBRARIES...] PROGRAM.gv NEW_EXECUTABLE   (checked Console player)'
        fi ;;
    emit-c)
        echo 'Direct C compilation is disabled. Use give compile --target cil|aot|wasm PROGRAM.gv NEW_DIRECTORY.' >&2
        exit 2 ;;
    inspect|check|test|run)
        if [ "${2-}" = --component ]; then
            action=$1
            shift 2
            exec "$kit/libexec/Monad.Library" component "$action" "$@"
        fi
        exec "$kit/libexec/give" "$@" ;;
    pack|package|run-columns) exec "$kit/libexec/Monad.Library" "$@" ;;
    targets)
        if [ "$#" -ne 5 ] || [ "$2" != --source ]; then
            echo 'Usage: give targets --source LIBRARY.gv CALLER.gv NEW_DIRECTORY' >&2
            exit 2
        fi
        if [ -z "$5" ] || [ -e "$5" ] || [ -L "$5" ]; then
            echo 'Choose a new directory. Nothing was overwritten.' >&2
            exit 1
        fi
        # Use the same saved-pair validator as the local HTTP publisher.
        # Its stdout is the exact plan hashed in api.json. No server starts.
        work=$(mktemp -d "${TMPDIR:-/tmp}/give-targets.XXXXXXXX")
        trap 'rm -r "$work"' EXIT
        trap 'exit 1' HUP INT TERM
        "$kit/libexec/Monad.Library" http-plan --source "$3" "$4" > "$work/plan.json"
        "$kit/libexec/give" compile-plan --target cil,wasm "$work/plan.json" "$5" ;;
    native)
        if [ ! -x "$kit/native-tools/compile" ]; then
            echo 'Use the optional Give Native kit, or give build for a runnable folder.' >&2
            exit 1
        fi
        exec "$kit/native-tools/compile" "$@" ;;
    *) exec "$kit/libexec/give" "$@" ;;
esac
