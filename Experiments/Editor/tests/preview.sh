#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Requires build.sh and a local VS Code desktop. Isolate both the profile and the new app.
set -eu
cd "$(dirname "$0")/../../.."
mkdir -p tmp
# Keep the profile short for the Unix socket, even in a deeply nested copy.
# The app stays in this checkout so it finds the matching Give launcher.
profile=$(mktemp -d /tmp/give-code.XXXXXXXX)
trap 'rm -rf "$profile"' EXIT
work=$(mktemp -d "$PWD/tmp/preview-editor.XXXXXXXX")
trap 'rm -rf "$work" "$profile"' EXIT
export GIVE_PREVIEW_APP="$work/app/Booklet.gv"
export GIVE_PREVIEW_RESULT="$work/result"
./give new "$work/app"
if [ -z "${CODE:-}" ] && [ -x "/Applications/Visual Studio Code.app/Contents/MacOS/Code" ]; then
    CODE="/Applications/Visual Studio Code.app/Contents/MacOS/Code"
fi
"${CODE:-code}" --disable-extensions --user-data-dir="$profile/data" --extensions-dir="$profile/extensions" \
    --extensionDevelopmentPath="$PWD/Experiments/Editor/client" \
    --extensionTestsPath="$PWD/Experiments/Editor/tests/preview.cjs" \
    --skip-welcome --skip-release-notes --disable-updates || {
    grep -riE 'monadsharp|Error:|unknown method' "$profile/data/logs" | tail -25
    exit 1
}
test -s "$GIVE_PREVIEW_RESULT"
cat "$GIVE_PREVIEW_RESULT"
