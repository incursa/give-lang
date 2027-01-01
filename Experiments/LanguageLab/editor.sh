#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# A disposable development host. Keep the socket path short in deep archives.
set -eu
cd "$(dirname "$0")"
dotnet build LanguageLab.csproj -c Release -m:2 -nr:false -v:q -p:NuGetAudit=false
profile=$(mktemp -d /tmp/give-lab.XXXXXXXX)
trap 'rm -rf "$profile"' EXIT
if [ -z "${CODE:-}" ] && [ -x "/Applications/Visual Studio Code.app/Contents/MacOS/Code" ]; then
    CODE="/Applications/Visual Studio Code.app/Contents/MacOS/Code"
fi
host() {
    "${CODE:-code}" --disable-extensions --user-data-dir="$profile/data" --extensions-dir="$profile/extensions" \
        --extensionDevelopmentPath="$PWD/editor" --skip-welcome --skip-release-notes --disable-updates "$@"
}
case "$#" in
    0) host --wait "$PWD/examples/Invoice.gvx" ;;
    1)
        test "$1" = --test || exit 2
        export GIVE_LAB_TEST="$profile/session"
        mkdir "$GIVE_LAB_TEST"
        cp examples/*.gvx "$GIVE_LAB_TEST"
        host --extensionTestsPath="$PWD/editor/host.cjs" || {
            grep -riE 'give-language-lab|Error:|AssertionError' "$profile/data/logs" | tail -15
            exit 1
        }
        test -s "$GIVE_LAB_TEST/result"
        cat "$GIVE_LAB_TEST/result" ;;
    *) exit 2 ;;
esac
