#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Run only the extension under development. Keep VS Code's profile, extensions,
# settings and all edited inputs in directories owned by this invocation.
set -eu
cd "$(dirname "$0")/../../.."
mkdir -p tmp
profile=$(mktemp -d /tmp/give-held.XXXXXXXX)
trap 'rm -rf "$profile"' EXIT
work=$(mktemp -d "$PWD/tmp/held-editor.XXXXXXXX")
trap 'rm -rf "$profile" "$work"' EXIT
export GIVE_HELD_WORK="$work"
node -e "require('./Experiments/Editor/tests/localRequestProject.cjs').desktopFixtures(process.env.GIVE_HELD_WORK)"
if [ -z "${CODE:-}" ] && [ -x "/Applications/Visual Studio Code.app/Contents/MacOS/Code" ]; then
    CODE="/Applications/Visual Studio Code.app/Contents/MacOS/Code"
fi
"${CODE:-code}" --disable-extensions --user-data-dir="$profile/data" --extensions-dir="$profile/extensions" \
    --extensionDevelopmentPath="$PWD/Experiments/Editor/client" \
    --extensionTestsPath="$PWD/Experiments/Editor/tests/localRequestDesktop.cjs" \
    --skip-welcome --skip-release-notes --disable-updates || {
    grep -riE 'monadsharp|[fF]ulfillment|Counter|[Qq]uote|Error:|unknown method' "$profile/data/logs" | cut -c1-300 | tail -24
    exit 1
}
test -s "$work/result"
cat "$work/result"
