#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/.."
if [ "${1:-}" = --give101 ]; then
    dotnet build ../Library -c Release -m:2 -nr:false -v:q
    dotnet build ../RecordRunner -c Release -m:2 -nr:false -v:q
    export MONAD_HOST_GIVE101_ONLY=1
elif [ "${1:-}" = --project ]; then
    export MONAD_HOST_PROJECT_ONLY=1
elif [ "${1:-}" = --frozen ]; then
    export MONAD_HOST_FROZEN_ONLY=1
elif [ "${1:-}" = --dictionary ]; then
    dotnet build ../Library -c Release -m:2 -nr:false -v:q
    export MONAD_HOST_DICTIONARY_ONLY=1
elif [ "${1:-}" = --collections ]; then
    export MONAD_HOST_COLLECTIONS_ONLY=1
elif [ "${1:-}" = --division ]; then
    export MONAD_HOST_DIVISION_ONLY=1
else
    dotnet run -c Release --project ../Bcl -- build ../Bcl/sample/brightness.msf ../../tmp/editor-debug/brightness.msf
fi
mkdir -p ../../tmp
# The VS Code IPC socket lives under the profile. A nested checkout
# can already be longer than the platform's Unix socket path limit.
profile=$(mktemp -d /tmp/give-code.XXXXXXXX)
trap 'rm -rf "$profile"' EXIT
export MONAD_HOST_PASS="$profile/result"
if [ -z "${CODE:-}" ] && [ -x "/Applications/Visual Studio Code.app/Contents/MacOS/Code" ]; then
    CODE="/Applications/Visual Studio Code.app/Contents/MacOS/Code"
fi
"${CODE:-code}" --disable-extensions --user-data-dir="$profile" --extensions-dir="$profile/extensions" \
    --extensionDevelopmentPath="$PWD/client" --extensionTestsPath="$PWD/tests/host.cjs" \
    --skip-welcome --skip-release-notes --disable-updates > "$profile/test.log" 2>&1 || {
    cat "$profile/test.log"
    grep -riE 'monadsharp|error:|unknown method' "$profile/logs" | tail -25
    exit 1
}
cat "$profile/test.log"
test -f "$MONAD_HOST_PASS"
# Both Run and Replay must reach the frozen preflight on a clean project.
if [ "${1:-}" != --give101 ] && [ "${1:-}" != --project ] && [ "${1:-}" != --division ] && [ "${1:-}" != --collections ] && [ "${1:-}" != --dictionary ]; then
    test "$(grep -c 'Error: Frozen tables require an explicit build' "$profile/test.log")" -ge 2
fi
echo 'PASS VS Code host assertions'
