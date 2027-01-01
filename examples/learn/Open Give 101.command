#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
here=$(CDPATH= cd -- "$(dirname "$0")" && pwd)
code="/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code"
if [ ! -x "$code" ]; then code=$(command -v code); fi
set -- "$here/Give 101.code-workspace" "$here/Hello.gv"
lesson="$here/../../tmp/Give101/FastId.gv"
if [ -f "$lesson" ]; then set -- "$@" "$lesson"; fi
exec "$code" --new-window --skip-welcome --skip-release-notes "$@" "$here/Welcome.gv" "$here/Language 101.md"
